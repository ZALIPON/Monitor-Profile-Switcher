# Monitor Profile Switcher + Audio

Switch displays, main playback and voice chat with one hotkey. For example, a desk profile can use two monitors and a headset. A TV profile can move playback to HDMI while keeping calls on the headset.

This fork builds on [lucasma20's audio extension](https://github.com/lucasma20/Monitor-Profile-Switcher-Audio) for version 0.8.0.0 of [Martin Krämer's Monitor Profile Switcher](https://sourceforge.net/projects/monitorswitcher/).

## Profile audio

- **Set Profile Audio → profile → Playback** selects the Windows console and multimedia output. **Communications** selects the output for calls. Each menu has its own **Don't change** option. Microphones are unaffected.
- Saving a new profile captures both current outputs. Saving again refreshes the selected roles and preserves **Don't change**. Hover over a profile to see the assignments.
- The app waits for Windows to accept the display change before selecting audio. It retries unavailable outputs every half second for up to 10 seconds so HDMI audio has time to appear. In the tray app, the next profile selection cancels outstanding retries even if the new display change fails.
- **Audio Output** changes main playback immediately and cancels any pending retry. Apps pinned to a particular output may ignore Windows defaults.

Normal builds use `%APPDATA%\MonitorSwitcher\Profiles`. Each profile has a display file (`Name.xml`) and an optional audio file (`Name.audio`). XML-only profiles leave both outputs alone. Older audio files without a communications device leave calls alone.

## Usage

1. Run `MonitorSwitcherGUI.exe`. A monitor icon appears in the system tray. Keep `MonitorSwitcher.exe` in the same folder.
2. Set up your screens and sound for one setup (e.g. both monitors plus the headset), then choose **Save Profile → New Profile...** from the tray menu.
3. Do the same for your other setup (e.g. TV plus TV speakers).
4. Click the tray icon and choose a profile. You can also set hotkeys under **Set Hotkeys**.

Windows 10/11 already includes the required .NET Framework 4.

## Command line

```
MonitorSwitcher.exe -save:"C:\path\TV.xml"     save screens and default outputs
MonitorSwitcher.exe -load:"C:\path\TV.xml"     apply screens and selected outputs
MonitorSwitcher.exe -noaudio -load:"..."       screens only
MonitorSwitcher.exe -audiolist                 * for playback, + for communications
```

## How audio switching works

`AudioSwitcher.cs` lists active playback devices with Windows Core Audio and uses `IPolicyConfig` to set defaults. It matches the endpoint ID first and falls back to an exact name only if a single active device matches. The CLI returns a nonzero exit code on a failed display load or audio switch. Separate CLI processes do not cancel each other.

## Building

Open `MonitorSwitcherGUI/MonitorSwitcherGUI.sln` in Visual Studio for a normal build. The existing `build.sh` script builds a normal copy with Mono (`mono-devel`) in `bin/`.

For a separate test copy, run this command in Visual Studio Developer PowerShell with the .NET Framework 4 targeting pack installed.

```powershell
msbuild .\MonitorSwitcherGUI\MonitorSwitcherGUI\MonitorSwitcherGUI.csproj /t:Rebuild /p:Configuration=Release /p:Platform=x86 /p:DefineConstants=TEST_BUILD
```

Copy both EXEs from `MonitorSwitcherGUI\MonitorSwitcherGUI\bin\Release` into a separate writable folder. The test GUI has a speaker icon and a **TEST** label. By default it reads `Settings\Hotkeys.xml` and `Settings\Profiles` next to the EXEs. Use copies of your profiles and different hotkeys if the original app is running. An explicit `-settings:` argument overrides this directory. Both apps control the same Windows displays and outputs.

Run the audio regression tests with simulated devices from the repository root.

```powershell
csc /nologo /platform:x86 /warnaserror+ "/out:$env:TEMP\MonitorAudioTests.exe" .\MonitorSwitcher\MonitorSwitcher\AudioSwitcher.cs .\tests\AudioTests.cs
& "$env:TEMP\MonitorAudioTests.exe"
```

For a hardware check, switch to the TV and back, verify playback and calls separately, then switch back while HDMI is still starting. Confirm that delayed HDMI audio cannot take over after returning to the desk.

## License

Mozilla Public License 2.0, the same license as the original. See `MonitorSwitcherGUI/MonitorSwitcherGUI/Licence.txt`. All credit for the original application goes to Martin Krämer.
