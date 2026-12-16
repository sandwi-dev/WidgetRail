package main

import (
	"context"
	"encoding/binary"
	"golang.org/x/sys/windows"
	"io"
	"log/slog"
	"net"
	"sort"
	"sync/atomic"
	"testing"
	"time"
	"unsafe"

	server "github.com/Alia5/VIIPER/internal/server/usb"
	"github.com/Alia5/VIIPER/virtualbus"
)

// A private loopback observer exercises the actual USB server without a Windows
// import. Each pair enters the ring before either report is requested.
func TestLoopback(t *testing.T) {
	dll := windows.NewLazySystemDLL("kernel32.dll")
	counter := dll.NewProc("QueryPerformanceCounter")
	var frequency int64
	dll.NewProc("QueryPerformanceFrequency").Call(uintptr(unsafe.Pointer(&frequency)))
	clock := func() int64 {
		var ticks int64
		counter.Call(uintptr(unsafe.Pointer(&ticks)))
		return ticks
	}
	since := func(start int64) time.Duration {
		return time.Duration((clock() - start) * int64(time.Second) / frequency)
	}
	for _, kind := range []uint32{2, 3} {
		ctx, cancel := context.WithCancel(context.Background())
		x := &exchange{Kind: kind}
		p, err := newPad(ctx, x)
		if err != nil {
			t.Fatal(err)
		}
		s := server.New(server.ServerConfig{ConnectionTimeout: time.Second, BusCleanupTimeout: time.Second},
			slog.New(slog.DiscardHandler), nil)
		b := virtualbus.New(1)
		if err = s.AddBus(b); err != nil {
			t.Fatal(err)
		}
		if _, err = b.Add(p, cancel); err != nil {
			t.Fatal(err)
		}
		ln, err := net.ListenTCP("tcp4", &net.TCPAddr{IP: net.IPv4(127, 0, 0, 1)})
		if err != nil {
			t.Fatal(err)
		}
		addr := ln.Addr().String()
		done := make(chan error, 1)
		go func() { done <- serveOne(ln, s) }()
		c, err := net.DialTimeout("tcp4", addr, time.Second)
		if err != nil {
			t.Fatal(err)
		}
		c.SetDeadline(time.Now().Add(15 * time.Second))
		send := func(data []byte) {
			if n, err := c.Write(data); err != nil || n != len(data) {
				t.Fatal(n, err)
			}
		}
		read := func(data []byte) {
			if _, err := io.ReadFull(c, data); err != nil {
				t.Fatal(err)
			}
		}
		var req [40]byte
		copy(req[:], []byte{1, 17, 128, 3})
		copy(req[8:], "1-1")
		send(req[:])
		var header [320]byte
		read(header[:])
		if header[3] != 3 || header[7] != 0 {
			t.Fatal("import failed")
		}
		if other, err := net.DialTimeout("tcp4", addr, 500*time.Millisecond); err == nil {
			other.Close()
			t.Fatal("listener did not retire after import")
		}
		size := uint32(20)
		if kind == 3 {
			size = 64
		}
		var seq uint32
		observe := func() bool {
			seq++
			var msg [48]byte
			for i, v := range []uint32{1, seq, 65537, 1, p.endpoint, 0, size} {
				binary.BigEndian.PutUint32(msg[i*4:], v)
			}
			send(msg[:])
			read(msg[:])
			if binary.BigEndian.Uint32(msg[:]) != 3 || binary.BigEndian.Uint32(msg[4:]) != seq ||
				binary.BigEndian.Uint32(msg[20:]) != 0 || binary.BigEndian.Uint32(msg[24:]) != size {
				t.Fatal("unexpected USB report", seq)
			}
			var data [64]byte
			read(data[:size])
			if kind == 2 {
				return binary.LittleEndian.Uint16(data[2:])&0x1000 != 0
			}
			return data[8]&0x20 != 0
		}
		if observe() {
			t.Fatal("initial output not neutral")
		}
		elapsed := make([]time.Duration, 10000)
		for i := 0; i < len(elapsed); i += 2 {
			a := atomic.LoadUint32(&x.Write)
			x.Reports[a%64] = report{Buttons: 0x1000}
			x.Reports[(a+1)%64] = report{}
			start := clock()
			atomic.StoreUint32(&x.Write, a+2)
			select {
			case p.wake <- struct{}{}:
			default:
			}
			if !observe() {
				t.Fatal("missing press", i, "read", atomic.LoadUint32(&x.Read), "write", atomic.LoadUint32(&x.Write))
			}
			elapsed[i] = since(start)
			start = clock()
			if observe() {
				t.Fatal("missing release", i, "read", atomic.LoadUint32(&x.Read), "write", atomic.LoadUint32(&x.Write))
			}
			elapsed[i+1] = since(start)
		}
		sort.Slice(elapsed, func(i, j int) bool { return elapsed[i] < elapsed[j] })
		t.Logf("kind=%d synthetic report round-trip p50=%v p95=%v p99=%v max=%v", kind, elapsed[5000], elapsed[9500], elapsed[9900], elapsed[9999])
		c.Close()
		cancel()
		select {
		case <-done:
		case <-time.After(2 * time.Second):
			t.Fatal("server did not retire")
		}
	}
}
