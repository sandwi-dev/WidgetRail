# Windows compatibility boundaries

## Native ownership

- Exclusive control drains pending controller I/O and joins the notification
  reader before releasing the virtual target and client. Test disconnect while
  rumble feedback is active and repeat enable, disable and shutdown.
- Overlay, dimmer and pin backdrops release window DCs and delete temporary
  DWM regions. Check GDI object counts across repeated window creation.
- Foreground acquisition may temporarily attach to the foreground input queue.
  A hung foreground process can delay activation. Exercise refusal and a hung
  peer with the native foreground fixture and verify detachment.
- Pin placement uses destination monitor scale and the placed window's DPI.
  Check movement and restoration on displays with different scale factors.

## Undocumented Windows interfaces used by shipping features

| Feature | Dependency and consequence | Existing safeguards and disposition |
| --- | --- | --- |
| Xbox Guide-button compatibility | The host resolves ordinal 100 from system `xinput1_4.dll` and interprets button bit `0x0400`. Neither the extended function nor that button mapping appears in the Windows 10.0.26100 SDK XInput contract. A Windows change could break Guide activation for controllers relying on this fallback. Both normal input and controller isolation use it. | The loader restricts the DLL to the system directory. The normal path also tries the documented GameInput Guide callback. Named `XInputGetState` can supply ordinary buttons, and the code reads the reserved bit only on the extended path. Retain as an explicit compatibility exception until hardware tests establish equivalent coverage. [Resolution and bit test](../../src/OverlayPlatformInterop/GuideInputCompatibility.cpp) · [Normal input](../../src/OverlayPlatformInterop/OverlayPlatformInterop.cpp) · [Isolation](../../src/OverlayPlatformInterop/ControllerIsolationHostSession.cpp) · [Documented XInput bits](https://learn.microsoft.com/en-us/windows/win32/api/xinput/ns-xinput-xinput_gamepad) |
| Change Windows default output or microphone | Audio Mixer calls the private COM interface `IPolicyConfig.SetDefaultEndpoint` through a hand-declared vtable. The public Core Audio enumerator provides default-device readback. The reviewed SDK has no declaration for this setter. A missing class, changed interface or ABI incompatibility can disable the operation. | The optional device-control permission gates the operation. The provider writes Console and Multimedia roles, reads both back and attempts to undo partial changes it still owns. The unsupported call is isolated in the provider. Windows Sound Settings is the supported fallback if the private interface is unavailable. [Implementation](../../src/WindowsAudioProvider/WindowsDefaultAudioDevicePolicy.cs) · [Provider contract](../reference/audio-device-selection.md) · [Public Core Audio interface](https://learn.microsoft.com/en-us/windows/win32/api/mmdeviceapi/nn-mmdeviceapi-immdeviceenumerator) |

## Windows implementation details used as hints

- **Startup status.** Settings interprets a 12-byte Explorer `StartupApproved\Run` record and four byte values. Microsoft documents the separate `Run` registration mechanism. I found no published contract for this approval encoding. The code reads the approval record, writes only its own Run value and reports an unknown format conservatively. The risk is an inaccurate status after a Windows change. [Source](../../src/PlatformSettings/StartupRegistration.cs) · [Run-key documentation](https://learn.microsoft.com/en-us/windows/win32/setupapi/run-and-runonce-registry-keys)
- **Monitor identity.** The display provider splits a monitor interface path on `#` and constructs an `Enum\DISPLAY` registry path to find EDID. Microsoft explicitly says to treat the device-interface symbolic name as opaque. Returning no identity on an unfamiliar layout avoids a crash but can prevent a monitor profile from matching. Resolve the device through SetupAPI before reading its device key. [Source](../../src/WindowsDisplayProvider/MonitorHardwareIdentity.cs) · [Device-path contract](https://learn.microsoft.com/en-us/windows/win32/api/setupapi/nf-setupapi-setupdigetdeviceinterfacedetailw)
- **Shell window classes.** The running-app and activity filters recognize Explorer implementation names such as `WorkerW` and `Shell_SecondaryTrayWnd`. They supplement visibility, ownership and style checks. Changes can cause an unwanted shell surface to appear among eligible applications. [Running-window filter](../../src/WindowsAppLibraryProvider/WindowsRunningWindowPolicy.cs) · [Activity filter](../../src/WindowsActivityProvider/WindowsActivityNativeAdapter.cs)
