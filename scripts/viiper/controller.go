package main

import (
	"context"
	"sync"
	"sync/atomic"

	"github.com/Alia5/VIIPER/device"
	"github.com/Alia5/VIIPER/device/dualsense"
	"github.com/Alia5/VIIPER/device/xbox360"
	"github.com/Alia5/VIIPER/usb"
	"github.com/Alia5/VIIPER/usbip"
)

// Wire layout matches the native owner. This is an inherited anonymous mapping.
type report struct {
	Buttons        uint16
	LT, RT         byte
	LX, LY, RX, RY int16
}
type exchange struct {
	Version, Kind, Ready, Port, Stop, Feedback, Read, Write uint32
	Reports                                                 [64]report
}

func sonyState(r report) *dualsense.InputState {
	s := dualsense.NewInputState()
	s.LX, s.RX = int8(r.LX>>8), int8(r.RX>>8)
	// The signed axes have one extra negative value. Preserve the centre.
	invert := func(v int16) int8 {
		if v == -32768 {
			return 127
		}
		return int8((-v) >> 8)
	}
	s.LY, s.RY = invert(r.LY), invert(r.RY)
	s.L2, s.R2 = r.LT, r.RT
	s.DPad = uint8(r.Buttons & 15)
	for bit, dst := range [...]uint32{
		dualsense.ButtonOptions, dualsense.ButtonCreate, dualsense.ButtonL3, dualsense.ButtonR3,
		dualsense.ButtonL1, dualsense.ButtonR1, dualsense.ButtonPS, 0,
		dualsense.ButtonCross, dualsense.ButtonCircle, dualsense.ButtonSquare, dualsense.ButtonTriangle,
	} {
		if r.Buttons&(16<<bit) != 0 {
			s.Buttons |= dst
		}
	}
	if r.LT > 30 {
		s.Buttons |= dualsense.ButtonL2
	}
	if r.RT > 30 {
		s.Buttons |= dualsense.ButtonR2
	}
	return s
}

// Feed one state per USB read. Consecutive submissions must not replace a
// button edge in the upstream latest-state mailbox before it is consumed.
type pad struct {
	usb.Device
	shared         *exchange
	endpoint       uint32
	input          sync.Mutex
	apply          func(report)
	wake           chan struct{}
	initialized    bool
	feedbackSignal func()
}

func newPad(ctx context.Context, x *exchange) (*pad, error) {
	p := &pad{shared: x, wake: make(chan struct{}, 1)}
	feedback := func(lo, hi byte) {
		atomic.StoreUint32(&x.Feedback, 1<<16|uint32(lo)<<8|uint32(hi))
		if p.feedbackSignal != nil {
			p.feedbackSignal()
		}
	}
	if x.Kind == 3 {
		d, err := dualsense.New(ctx, &device.CreateOptions{})
		if err != nil {
			return nil, err
		}
		d.SetOutputCallback(func(s dualsense.OutputState) { feedback(s.RumbleLarge, s.RumbleSmall) })
		p.Device, p.endpoint = d, 4
		p.apply = func(r report) { d.UpdateInputState(sonyState(r)) }
	} else {
		d, err := xbox360.New(ctx, &device.CreateOptions{})
		if err != nil {
			return nil, err
		}
		d.SetRumbleCallback(func(s xbox360.XRumbleState) { feedback(s.LeftMotor, s.RightMotor) })
		p.Device, p.endpoint = d, 1
		p.apply = func(r report) {
			d.UpdateInputState(xbox360.InputState{
				Buttons: uint32(r.Buttons), LT: r.LT, RT: r.RT, LX: r.LX, LY: r.LY, RX: r.RX, RY: r.RY,
			})
		}
	}
	return p, nil
}
func (p *pad) HandleControl(a, b uint8, c, d, e uint16, data []byte) ([]byte, bool) {
	if cd, ok := p.Device.(usb.ControlDevice); ok {
		return cd.HandleControl(a, b, c, d, e, data)
	}
	return nil, false
}
func (p *pad) HandleTransfer(ctx context.Context, ep, dir uint32, out []byte) []byte {
	if ep != p.endpoint || dir != usbip.DirIn {
		return p.Device.HandleTransfer(ctx, ep, dir, out)
	}
	p.input.Lock()
	defer p.input.Unlock()
	if ctx.Err() == context.Canceled {
		return nil
	}
	if !p.initialized {
		p.initialized = true
		p.apply(report{})
		return p.Device.HandleTransfer(context.WithoutCancel(ctx), ep, dir, nil)
	}
	x := p.shared
	cursor := atomic.LoadUint32(&x.Read)
	for cursor == atomic.LoadUint32(&x.Write) {
		select {
		case <-ctx.Done():
			if cursor == atomic.LoadUint32(&x.Write) {
				return p.Device.HandleTransfer(ctx, ep, dir, nil)
			}
		case <-p.wake:
		}
	}
	if ctx.Err() == context.Canceled {
		return nil
	}
	p.apply(x.Reports[cursor%64])
	// The USB server uses a per-poll deadline to repeat the last report
	// on idle. A queued report is already in the device mailbox and this
	// serialized read cannot block. Do not let an expired idle deadline
	// replace a real edge with that cached report.
	data := p.Device.HandleTransfer(context.WithoutCancel(ctx), ep, dir, nil)
	if len(data) > 0 {
		atomic.StoreUint32(&x.Read, cursor+1)
	}
	return data
}
