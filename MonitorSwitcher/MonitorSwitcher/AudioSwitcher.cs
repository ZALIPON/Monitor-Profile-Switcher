/* This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/. */

// Audio extension for Monitor Profile Switcher.
// Reads the list of playback devices and changes the Windows default
// playback device, using the Core Audio API (MMDevice) and the
// IPolicyConfig interface that the Windows Sound control panel itself uses.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace MonitorSwitcherGUI
{
    public class AudioDevice
    {
        public string Id;
        public string Name;
        public bool IsDefault;

        public override string ToString() { return Name; }
    }

    /// <summary>Audio setting stored next to a monitor profile (ProfileName.audio).</summary>
    public class ProfileAudio
    {
        public bool Enabled;     // false = profile does not touch audio
        public string DeviceId;
        public string DeviceName;
    }

    public static class AudioSwitcher
    {
        #region COM interop

        private enum EDataFlow { eRender = 0, eCapture = 1, eAll = 2 }
        private enum ERole { eConsole = 0, eMultimedia = 1, eCommunications = 2 }
        private const uint DEVICE_STATE_ACTIVE = 0x1;
        private const uint STGM_READ = 0x0;

        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey
        {
            public Guid fmtid;
            public uint pid;
            public PropertyKey(Guid f, uint p) { fmtid = f; pid = p; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropVariant
        {
            public ushort vt;
            public ushort r1, r2, r3;
            public IntPtr p1;
            public IntPtr p2;
        }

        private static readonly PropertyKey PKEY_Device_FriendlyName =
            new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorCom { }

        [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
        private class PolicyConfigCom { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, uint stateMask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice device);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
            [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, out IntPtr iface);
            [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IPropertyStore properties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out uint state);
        }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
            [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
            [PreserveSig] int Commit();
        }

        // Undocumented but stable since Windows 7; used by the Sound control panel.
        [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPolicyConfig
        {
            [PreserveSig] int GetMixFormat(IntPtr a, IntPtr b);
            [PreserveSig] int GetDeviceFormat(IntPtr a, int b, IntPtr c);
            [PreserveSig] int ResetDeviceFormat(IntPtr a);
            [PreserveSig] int SetDeviceFormat(IntPtr a, IntPtr b, IntPtr c);
            [PreserveSig] int GetProcessingPeriod(IntPtr a, int b, IntPtr c, IntPtr d);
            [PreserveSig] int SetProcessingPeriod(IntPtr a, IntPtr b);
            [PreserveSig] int GetShareMode(IntPtr a, IntPtr b);
            [PreserveSig] int SetShareMode(IntPtr a, IntPtr b);
            [PreserveSig] int GetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
            [PreserveSig] int SetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, ERole role);
            [PreserveSig] int SetEndpointVisibility(IntPtr a, int b);
        }

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PropVariant pvar);

        #endregion

        private static string GetFriendlyName(IMMDevice device)
        {
            IPropertyStore store;
            if (device.OpenPropertyStore(STGM_READ, out store) != 0 || store == null)
                return null;
            try
            {
                PropertyKey key = PKEY_Device_FriendlyName;
                PropVariant value;
                if (store.GetValue(ref key, out value) != 0)
                    return null;
                string name = null;
                if (value.vt == 31 /* VT_LPWSTR */ && value.p1 != IntPtr.Zero)
                    name = Marshal.PtrToStringUni(value.p1);
                PropVariantClear(ref value);
                return name;
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }

        /// <summary>Active playback devices, with the current default marked.</summary>
        public static List<AudioDevice> GetPlaybackDevices()
        {
            List<AudioDevice> result = new List<AudioDevice>();
            IMMDeviceEnumerator enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            try
            {
                string defaultId = null;
                IMMDevice def;
                if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out def) == 0 && def != null)
                {
                    def.GetId(out defaultId);
                    Marshal.ReleaseComObject(def);
                }

                IMMDeviceCollection collection;
                if (enumerator.EnumAudioEndpoints(EDataFlow.eRender, DEVICE_STATE_ACTIVE, out collection) != 0 || collection == null)
                    return result;

                uint count;
                collection.GetCount(out count);
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice device;
                    if (collection.Item(i, out device) != 0 || device == null)
                        continue;
                    string id;
                    device.GetId(out id);
                    string name = GetFriendlyName(device) ?? id;
                    result.Add(new AudioDevice { Id = id, Name = name, IsDefault = (id == defaultId) });
                    Marshal.ReleaseComObject(device);
                }
                Marshal.ReleaseComObject(collection);
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
            result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            return result;
        }

        public static AudioDevice GetDefaultPlaybackDevice()
        {
            foreach (AudioDevice d in GetPlaybackDevices())
                if (d.IsDefault) return d;
            return null;
        }

        /// <summary>Make a device the default for all roles (console, multimedia, communications).</summary>
        public static bool SetDefaultPlaybackDevice(string deviceId)
        {
            IPolicyConfig policy = (IPolicyConfig)new PolicyConfigCom();
            try
            {
                int hr1 = policy.SetDefaultEndpoint(deviceId, ERole.eConsole);
                int hr2 = policy.SetDefaultEndpoint(deviceId, ERole.eMultimedia);
                int hr3 = policy.SetDefaultEndpoint(deviceId, ERole.eCommunications);
                return hr1 == 0 && hr2 == 0 && hr3 == 0;
            }
            finally
            {
                Marshal.ReleaseComObject(policy);
            }
        }

        /// <summary>Find a device by id, falling back to its name (ids can change after driver reinstalls).</summary>
        public static AudioDevice FindDevice(List<AudioDevice> devices, string id, string name)
        {
            foreach (AudioDevice d in devices)
                if (!string.IsNullOrEmpty(id) && d.Id == id) return d;
            foreach (AudioDevice d in devices)
                if (!string.IsNullOrEmpty(name) && string.Equals(d.Name, name, StringComparison.CurrentCultureIgnoreCase)) return d;
            return null;
        }

        #region Profile audio files

        public static string AudioFileForProfile(string profileXmlPath)
        {
            return Path.ChangeExtension(profileXmlPath, ".audio");
        }

        public static ProfileAudio ReadProfileAudio(string profileXmlPath)
        {
            ProfileAudio pa = new ProfileAudio();
            string file = AudioFileForProfile(profileXmlPath);
            if (!File.Exists(file))
                return pa;
            try
            {
                foreach (string line in File.ReadAllLines(file, Encoding.UTF8))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = line.Substring(eq + 1).Trim();
                    if (k == "enabled") pa.Enabled = (v == "1" || v.ToLowerInvariant() == "true");
                    else if (k == "id") pa.DeviceId = v;
                    else if (k == "name") pa.DeviceName = v;
                }
            }
            catch { }
            return pa;
        }

        public static void WriteProfileAudio(string profileXmlPath, ProfileAudio pa)
        {
            string file = AudioFileForProfile(profileXmlPath);
            File.WriteAllLines(file, new string[] {
                "enabled=" + (pa.Enabled ? "1" : "0"),
                "id=" + (pa.DeviceId ?? ""),
                "name=" + (pa.DeviceName ?? "")
            }, Encoding.UTF8);
        }

        public static void DeleteProfileAudio(string profileXmlPath)
        {
            string file = AudioFileForProfile(profileXmlPath);
            if (File.Exists(file)) File.Delete(file);
        }

        /// <summary>Remember the current default playback device in the profile.</summary>
        public static AudioDevice SaveCurrentAudioToProfile(string profileXmlPath)
        {
            AudioDevice def = GetDefaultPlaybackDevice();
            if (def == null) return null;
            WriteProfileAudio(profileXmlPath, new ProfileAudio { Enabled = true, DeviceId = def.Id, DeviceName = def.Name });
            return def;
        }

        /// <summary>
        /// Apply the audio device stored in a profile. HDMI/DisplayPort audio (a TV's speakers)
        /// only appears a moment after its display is switched on, so this waits for the device
        /// to show up for up to timeoutMs. Returns null on success or when the profile has no
        /// audio setting, otherwise an error message.
        /// </summary>
        public static string ApplyProfileAudio(string profileXmlPath, int timeoutMs)
        {
            ProfileAudio pa = ReadProfileAudio(profileXmlPath);
            if (!pa.Enabled)
                return null;

            DateTime until = DateTime.Now.AddMilliseconds(timeoutMs);
            while (true)
            {
                try
                {
                    AudioDevice dev = FindDevice(GetPlaybackDevices(), pa.DeviceId, pa.DeviceName);
                    if (dev != null)
                    {
                        if (dev.IsDefault) return null;
                        if (SetDefaultPlaybackDevice(dev.Id)) return null;
                    }
                }
                catch (Exception ex)
                {
                    if (DateTime.Now >= until) return "Audio error: " + ex.Message;
                }

                if (DateTime.Now >= until)
                    return "Audio device \"" + pa.DeviceName + "\" was not found. Is it connected and turned on?";
                Thread.Sleep(500);
            }
        }

        #endregion
    }
}
