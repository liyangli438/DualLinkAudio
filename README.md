# DualLinkAudio

**Bring seamless dual-device (multipoint) audio to headphones, earbuds, and speakers that don't natively support multipoint connections.**

`DualLinkAudio` is an ultra-lightweight (~32 KB), zero-dependency Windows 10/11 system tray utility that turns your PC into a silent Bluetooth audio bridge. Keep your wired, USB, 2.4 GHz wireless, or desktop audio gear connected to your PC while wirelessly routing your phone's or tablet's audio straight into your Windows audio mixer — letting you hear **both your PC and your mobile device simultaneously** with zero window clutter.

```text
[Phone / Tablet] ──(Bluetooth A2DP)──▶ [Windows PC + DualLinkAudio] ──▶ [Your Headphones / Speakers]
                                                 ▲
                                         [PC Audio & Games]
```

## Why DualLinkAudio?

Many great headphones, studio monitors, gaming headsets, and earbuds only support connecting to a single audio source at a time. Meanwhile, existing Microsoft Store UWP audio sink apps force you to keep an open window on your taskbar (because Windows suspends hidden UWP apps) and require manually clicking "Connect" every reboot.

`DualLinkAudio` solves this cleanly using Windows' native `AudioPlaybackConnection` WinRT API inside a standard Win32 background tray app:

- **Instant Dual-Device Audio**: Hear notifications, calls, podcasts, or music from your phone through your PC-connected headphones/speakers at the same time as your PC audio.
- **Truly Silent Startup**: No main window, no console flash, no taskbar icon, and hidden from `Alt+Tab`. Runs quietly in the system tray with single-instance protection.
- **User-Selected Device Lock**: Pick your target phone or tablet once from the tray menu. `DualLinkAudio` remembers it (matching by Bluetooth MAC address so renaming your device never breaks it) and auto-connects on startup.
- **Smart 30-Second Auto-Connect Timeout**: Automatically retries on startup, disconnect, or wake-from-sleep for up to 30 seconds (configurable), then stops cleanly instead of draining resources or hijacking audio indefinitely.
- **Automatic Output Switch Re-Routing**: Listens for Windows default audio output changes (e.g., switching between speakers and headphones) and silently re-establishes the audio bridge so sound follows your active output device.
- **Clear Status Feedback**: Color-coded tray icon (**Blue + Green dot** = Connected, **Amber** = Waiting/Connecting, **Gray with slash** = Paused/Timed out) plus lightweight toast notifications on connect, disconnect, or timeout.
- **Zero External Dependencies**: Single-file C# source compiled with the `.NET Framework 4` compiler (`csc.exe`) already built into Windows — no Visual Studio or .NET SDK required. Automatically adapts UI language between English and Chinese based on your Windows display language.

## Requirements

- **OS**: Windows 10 (version 2004 / Build 19041 or later) or Windows 11 (x64)
- **Bluetooth**: A PC Bluetooth adapter paired with your phone/tablet in **Windows Settings → Bluetooth & devices**

## Quick Start

### Option 1: Download Prebuilt Release (Recommended)
1. Download `DualLinkAudio.exe` from the [Releases](../../releases) page.
2. Place it in a permanent folder (e.g. `D:\DualLinkAudio\`) and double-click to run.
3. Pair your phone with your Windows PC via Windows Settings if you haven't already.
4. Right-click the `DualLinkAudio` icon in the system tray (or the `^` overflow tray):
   - Go to **Select Locked Device** and choose your phone/tablet. It saves automatically and connects immediately.
   - Check **Start with Windows** to launch silently on every boot.

### Option 2: Build Locally from Source (No SDK Needed)
Run in PowerShell from the repository folder:
```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```
This compiles `DualLinkAudio.exe` directly using Windows' built-in `.NET Framework 4` `csc.exe` and `WinMetadata`.

## Tray Controls

| Action | Description |
| --- | --- |
| **Double-click tray icon** | Quickly toggle **Pause / Resume Auto-Connect** (great when temporarily switching your phone to standalone earbuds) |
| **Reconnect Now** | Immediately start a fresh 30-second connection attempt |
| **Pause / Resume Auto-Connect** | Disconnect and pause automatic reconnecting, or resume |
| **Select Locked Device** | Scan paired Bluetooth audio sources and lock/switch your target device |
| **Start with Windows** | Toggle current-user startup entry (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`) |
| **View Log** | Open `DualLinkAudio.log` to inspect connection events |
| **Exit** | Cleanly release the Bluetooth audio session and exit |

## Configuration (`config.ini`)

Created automatically next to `DualLinkAudio.exe`:

```ini
# DualLinkAudio Configuration
DeviceName=My Phone
DeviceMac=AABBCCDDEEFF
DeviceId=\\?\BTHENUM#...
RetryIntervalMs=5000
MaxRetrySeconds=30
```

- `RetryIntervalMs`: Delay between reconnect attempts in milliseconds (default `5000`, range `2000`–`60000`).
- `MaxRetrySeconds`: Maximum duration to keep retrying before stopping automatically (default `30`, range `5`–`3600`).

## Notes & Limitations

- **Using Bluetooth headphones on the same PC**: Routing Bluetooth audio *in* from a phone (A2DP Sink) while simultaneously streaming Bluetooth audio *out* to Bluetooth headphones (A2DP Source) on a single PC Bluetooth radio depends on your adapter's firmware/driver bandwidth. Wired, USB, 2.4 GHz wireless dongles, and built-in speakers work seamlessly without Bluetooth radio contention. If using Bluetooth headphones, make sure Windows output is set to the **Stereo** profile rather than **Hands-Free**.

## License

Released under the [MIT License](LICENSE).
