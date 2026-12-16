package main

import (
	"context"
	"encoding/binary"
	"github.com/Alia5/VIIPER/device/dualsense"
	"github.com/Alia5/VIIPER/usbip"
	"testing"
	"time"
	"unsafe"
)

func TestLayouts(t *testing.T) {
	if unsafe.Sizeof(exchange{}) != 800 || unsafe.Sizeof(request{}) != 1124 || unsafe.Sizeof(registration{}) != 1132 {
		t.Fatal(unsafe.Sizeof(exchange{}), unsafe.Sizeof(request{}), unsafe.Sizeof(registration{}))
	}
}
func TestAxesAndButtons(t *testing.T) {
	a := sonyState(report{Buttons: 0xf3ff, LX: -32768, LY: -32768, RX: 32767, RY: 32767, LT: 31, RT: 255})
	if a.LX != -128 || a.LY != 127 || a.RX != 127 || a.RY != -128 || a.DPad != 15 || a.Buttons != 0xfff0 || a.L2 != 31 || a.R2 != 255 {
		t.Fatalf("%+v", a)
	}
	if *sonyState(report{}) != *dualsense.NewInputState() {
		t.Fatal("bad neutral")
	}
}
func TestOrderedEdges(t *testing.T) {
	for _, kind := range []uint32{2, 3} {
		ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
		x := &exchange{Kind: kind}
		p, err := newPad(ctx, x)
		if err != nil {
			t.Fatal(err)
		}
		read := func() bool {
			data := p.HandleTransfer(ctx, p.endpoint, usbip.DirIn, nil)
			if kind == 2 && len(data) == 20 {
				return binary.LittleEndian.Uint16(data[2:]) == 0x1000
			}
			if kind == 3 && len(data) == 64 {
				return data[8]&0x20 != 0
			}
			t.Fatalf("unexpected report %d for %d", len(data), kind)
			return false
		}
		if read() {
			t.Fatal("initial state")
		}
		for range 5000 {
			x.Reports[x.Write%64] = report{Buttons: 0x1000}
			x.Write++
			x.Reports[x.Write%64] = report{}
			x.Write++
			if !read() || read() || x.Read != x.Write {
				t.Fatal("missed press/release pair", x.Read)
			}
		}
		if kind == 2 {
			wakes := 0
			p.feedbackSignal = func() { wakes++ }
			p.HandleTransfer(ctx, 1, usbip.DirOut, []byte{0, 8, 0, 19, 42, 0, 0, 0})
			if wakes != 1 || x.Feedback != 0x1132a {
				t.Fatal("lost rumble")
			}
		}
		cancel()
	}
}

func TestDeadlineWithPendingInput(t *testing.T) {
	for _, kind := range []uint32{2, 3} {
		x := &exchange{Kind: kind}
		p, err := newPad(context.Background(), x)
		if err != nil {
			t.Fatal(err)
		}
		p.HandleTransfer(context.Background(), p.endpoint, usbip.DirIn, nil)
		x.Reports[0] = report{Buttons: 0x1000}
		x.Write = 1
		cancelled, cancel := context.WithCancel(context.Background())
		cancel()
		if p.HandleTransfer(cancelled, p.endpoint, usbip.DirIn, nil) != nil || x.Read != 0 {
			t.Fatal("cancelled read consumed input")
		}
		expired, closePoll := context.WithDeadline(context.Background(), time.Now().Add(-time.Second))
		data := p.HandleTransfer(expired, p.endpoint, usbip.DirIn, nil)
		closePoll()
		if x.Read != 1 || len(data) < 9 || kind == 3 && data[8]&0x20 == 0 || kind == 2 && data[3]&0x10 == 0 {
			t.Fatal("idle deadline replayed stale state")
		}
	}
}
