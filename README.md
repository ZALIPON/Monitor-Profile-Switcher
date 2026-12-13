# Monitor Profile Switcher + Audio

A fork of [Monitor Profile Switcher](https://sourceforge.net/projects/monitorswitcher/) by Martin Krämer that also **switches the Windows default playback device** with each monitor profile.

Example: a **Desk** profile with two monitors and your headset, and a **TV** profile with the TV screen and the TV speakers. One click (or hotkey) from the tray switches both the screens and the sound.

This repository is forked from [tbmc/Monitor-Profile-Switcher](https://github.com/tbmc/Monitor-Profile-Switcher), a GitHub mirror of the original SourceForge project (version 0.8.0.0).

## What's new

- **Profiles remember a sound device.** When you save a profile, the current default playback device is saved with it. Loading the profile switches the screens first, then the sound. The app waits up to 10 seconds for HDMI/DisplayPort audio, which only shows up after the TV turns on.
- **Audio Output** menu: switch the sound device right away, without changing the screens.
- **Set Profile Audio** menu: pick a different sound device for a profile, or choose "Don't change audio".
- Hover over a profile in the tray menu to see its sound device.
- Command line: `-save` and `-load` include audio, `-noaudio` skips it, and `-audiolist` lists the sound devices.

Each profile is stored as `Name.xml` (screens) plus `Name.audio` (sound device) in `%APPDATA%\MonitorSwitcher\Profiles`. Profiles from the original version still work and simply leave the sound alone.

## Usage

1. Run `MonitorSwitcherGUI.exe`. A monitor icon appears in the system tray. Keep `MonitorSwitcher.exe` in the same folder.
2. Set up your screens and sound for one setup (e.g. both monitors plus the headset), then choose **Save Profile → New Profile...** from the tray menu.
3. Do the same for your other setup (e.g. TV plus TV speakers).
4. Click the tray icon and choose a profile. You can also set hotkeys under **Set Hotkeys**.

Windows 10/11 already includes the required .NET Framework 4.

## Command line

```
MonitorSwitcher.exe -save:"C:\path\TV.xml"     save screens + current sound device
MonitorSwitcher.exe -load:"C:\path\TV.xml"     apply screens + sound device
MonitorSwitcher.exe -noaudio -load:"..."       screens only
MonitorSwitcher.exe -audiolist                 list sound devices (* = default)
```

## How audio switching works

`MonitorSwitcher/MonitorSwitcher/AudioSwitcher.cs` lists playback devices with the Windows Core Audio API (`IMMDeviceEnumerator`). It sets the default device for the console, multimedia and communications roles through `IPolicyConfig`, the same interface the Windows Sound control panel uses. It doesn't need any extra libraries or NuGet packages. Devices are matched by their endpoint ID first and their name second.

## Building

- **Visual Studio:** open `MonitorSwitcherGUI/MonitorSwitcherGUI.sln` and build.
- **Without Visual Studio:** run `build.sh` with Mono installed (`mono-devel`). It writes both executables to `bin/`.

## License

Mozilla Public License 2.0, the same license as the original. See `MonitorSwitcherGUI/MonitorSwitcherGUI/Licence.txt`. All credit for the original application goes to Martin Krämer.
