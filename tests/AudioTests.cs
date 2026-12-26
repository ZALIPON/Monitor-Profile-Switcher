using System;
using System.Collections.Generic;
using System.IO;
using MonitorSwitcherGUI;

// Compile with AudioSwitcher.cs. All endpoint changes go to a fake setter.
internal static class AudioTests
{
    static void Check(bool ok, string scenario)
    {
        if (!ok) throw new Exception(scenario);
    }

    static void Main()
    {
        var chat = new AudioDevice { Id = "chat", Name = "Headset", IsCommunicationsDefault = true };
        var tv = new AudioDevice { Id = "hdmi", Name = "TV" };
        var devices = new List<AudioDevice> { chat };
        var profile = new ProfileAudio {
            Enabled = true, DeviceId = "HDMI", DeviceName = "TV",
            CommunicationsId = "chat", CommunicationsName = "Headset"
        };
        var writes = new List<string>();
        Func<string, bool, bool> select = (id, calls) => {
            writes.Add((calls ? "calls:" : "main:") + id);
            return true;
        };

        Check(AudioSwitcher.ApplyToDevices(new ProfileAudio(), devices, select) == null && writes.Count == 0,
            "Unconfigured profile must not touch audio");
        Check(AudioSwitcher.ApplyToDevices(profile, devices, select) != null && writes.Count == 0,
            "Missing HDMI should request a retry without changing chat");
        devices.Add(tv);
        Check(AudioSwitcher.ApplyToDevices(profile, devices, select) == null && writes.Count == 1
            && writes[0] == "main:hdmi", "Late HDMI should switch only main playback");

        writes.Clear();
        tv.IsDefault = tv.IsConsoleDefault = true;
        chat.IsCommunicationsDefault = false;
        Check(AudioSwitcher.ApplyToDevices(profile, devices, select) == null && writes.Count == 1
            && writes[0] == "calls:chat", "Correct main playback must not skip chat");
        tv.IsConsoleDefault = false;
        Check(AudioSwitcher.ApplyToDevices(profile, devices, (id, calls) => calls) != null,
            "Refused console change must fail even when multimedia is correct");
        profile.Enabled = false;
        Check(AudioSwitcher.ApplyToDevices(profile, devices, (id, calls) => calls && id == "chat") == null,
            "Calls-only profile should leave main playback unchanged");
        Check(AudioSwitcher.ApplyToDevices(profile, devices, (id, calls) => false) != null,
            "Refused chat change must fail");

        Check(AudioSwitcher.FindDevice(devices, "old-id", "TV") == tv, "Unique name fallback");
        devices.Insert(0, new AudioDevice { Id = "other", Name = "TV" });
        Check(AudioSwitcher.FindDevice(devices, "old-id", "TV") == null, "Ambiguous name");
        Check(AudioSwitcher.FindDevice(devices, "HDMI", "TV") == tv, "Exact ID beats duplicate names");

        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            File.WriteAllText(AudioSwitcher.AudioFileForProfile(path), "enabled=1\nid=hdmi\nname=TV\n");
            writes.Clear();
            Check(AudioSwitcher.ApplyToDevices(AudioSwitcher.ReadProfileAudio(path), devices, select) == null
                && writes.Count == 1 && writes[0] == "main:hdmi", "Legacy profile must preserve chat");
            AudioSwitcher.WriteProfileAudio(path, profile);
            var saved = AudioSwitcher.ReadProfileAudio(path);
            Check(!saved.Enabled && saved.CommunicationsId == "chat" && saved.CommunicationsName == "Headset",
                "Calls-only profile round trip");
        }
        finally { AudioSwitcher.DeleteProfileAudio(path); }
        Console.WriteLine("Audio tests passed.");
    }
}
