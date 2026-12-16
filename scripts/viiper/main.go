// Local opt-in validation helper built against VIIPER v0.10.0.
// No HTTP server, command listener, driver installation or persistent imports.
package main

import (
	"context"
	"crypto/rand"
	"encoding/hex"
	"errors"
	"log/slog"
	"net"
	"os"
	"strconv"
	"sync/atomic"
	"time"
	"unsafe"

	server "github.com/Alia5/VIIPER/internal/server/usb"
	"github.com/Alia5/VIIPER/virtualbus"
	"golang.org/x/sys/windows"
)

// usbip-win2 0.9.8.1 x64, vhci.h. No fallback to PATH or earlier layouts.
type location struct {
	Port         int32
	Hash         uint32
	Bus, Service [32]byte
	Host         [1025]byte
}
type request struct {
	Size       uint32
	Location   location
	Serial     [16]byte
	LowLatency byte
}
type registration struct {
	Location          location
	Device, Speed     uint32
	Vendor, Product   uint16
	Serial            [16]byte
	Index, LowLatency byte
}

func driver() (windows.Handle, error) {
	id, err := windows.GUIDFromString("{B4030C06-DC5F-4FCC-87EB-E5515A0935C0}")
	if err != nil {
		return 0, err
	}
	paths, err := windows.CM_Get_Device_Interface_List("", &id, 0)
	if err != nil || len(paths) != 1 {
		return 0, errors.New("missing or ambiguous transport")
	}
	name, err := windows.UTF16PtrFromString(paths[0])
	if err != nil {
		return 0, err
	}
	return windows.CreateFile(name, windows.GENERIC_READ|windows.GENERIC_WRITE, windows.FILE_SHARE_READ|windows.FILE_SHARE_WRITE, nil, windows.OPEN_EXISTING, 0, 0)
}
func (r *request) verify(h windows.Handle, kind uint32) bool {
	var inventory struct {
		Size    uint32
		Records [256]registration
	}
	const stride = uint32(unsafe.Sizeof(registration{}))
	inventory.Size = 4 + stride
	var n uint32
	ptr := (*byte)(unsafe.Pointer(&inventory))
	if windows.DeviceIoControl(h, 0x22e008, ptr, 4, ptr, uint32(unsafe.Sizeof(inventory)), &n, nil) != nil || n < 4 || n > uint32(unsafe.Sizeof(inventory)) || (n-4)%stride != 0 {
		return false
	}
	for _, d := range inventory.Records[:(n-4)/stride] {
		l := d.Location
		if l.Port != r.Location.Port {
			continue
		}
		return l.Bus == r.Location.Bus && l.Host == r.Location.Host && l.Service == r.Location.Service && d.Serial == r.Serial &&
			(kind == 2 && d.Vendor == 0x045e && d.Product == 0x028e || kind == 3 && d.Vendor == 0x054c && d.Product == 0x0ce6)
	}
	return false
}
func attach(h windows.Handle, address *net.TCPAddr, kind uint32) uint32 {
	var r request
	r.Size = uint32(unsafe.Sizeof(r))
	copy(r.Location.Host[:], "127.0.0.1")
	copy(r.Location.Service[:], strconv.Itoa(address.Port))
	copy(r.Location.Bus[:], "1-1")
	r.LowLatency = 1
	var nonce [6]byte
	rand.Read(nonce[:])
	copy(r.Serial[:], "WR"+hex.EncodeToString(nonce[:]))
	var n uint32
	ptr := (*byte)(unsafe.Pointer(&r))
	// PLUGIN_HARDWARE_ONCE. Closing this one connection retires only our import.
	if windows.DeviceIoControl(h, 0x22e018, ptr, r.Size, ptr, 8, &n, nil) != nil || n != 8 || r.Location.Port <= 0 {
		return 0
	}
	for range 40 {
		if r.verify(h, kind) {
			return uint32(r.Location.Port)
		}
		time.Sleep(25 * time.Millisecond)
	}
	return 0
}
func serveOne(ln *net.TCPListener, s *server.Server) error {
	ln.SetDeadline(time.Now().Add(4 * time.Second))
	c, err := ln.AcceptTCP()
	ln.Close()
	if err != nil {
		return err
	}
	defer c.Close()
	return s.ServeOnce(c)
}
func run(x *exchange, event, feedback windows.Handle) int {
	if x.Version != 1 || (x.Kind != 2 && x.Kind != 3) || x.Read != 0 || x.Write != 0 {
		return 2
	}
	h, err := driver()
	if err != nil {
		return 3
	}
	defer windows.CloseHandle(h)
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	p, err := newPad(ctx, x)
	if err != nil {
		return 4
	}
	if feedback != 0 {
		p.feedbackSignal = func() { _ = windows.SetEvent(feedback) }
	}
	s := server.New(server.ServerConfig{ConnectionTimeout: 3 * time.Second, BusCleanupTimeout: time.Second}, slog.New(slog.DiscardHandler), nil)
	bus := virtualbus.New(1)
	if s.AddBus(bus) != nil {
		return 5
	}
	if _, err = bus.Add(p, cancel); err != nil {
		return 6
	}
	ln, err := net.ListenTCP("tcp4", &net.TCPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		return 7
	}
	addr := ln.Addr().(*net.TCPAddr)
	go func() {
		_ = serveOne(ln, s)
		// Loss of the only connection invalidates this output generation.
		os.Exit(8)
	}()
	port := attach(h, addr, x.Kind)
	if port == 0 {
		return 9
	}
	x.Port = port
	atomic.StoreUint32(&x.Ready, 1)
	for atomic.LoadUint32(&x.Stop) == 0 {
		if r, err := windows.WaitForSingleObject(event, windows.INFINITE); err != nil || r != windows.WAIT_OBJECT_0 {
			return 10
		}
		select {
		case p.wake <- struct{}{}:
		default:
		}
	}
	return 0
}
