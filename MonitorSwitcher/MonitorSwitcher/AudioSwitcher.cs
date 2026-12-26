/* This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/. */

// Audio extension for Monitor Profile Switcher.
// Reads the list of playback devices and changes the Windows default
// playback device, using the Core Audio API (MMDevice) and the
// IPolicyConfig interface that the Windows Sound control panel itself uses.

using System;
using System.Collections.Generic;
using System.Diagnostics;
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
        public bool IsConsoleDefault;
        public bool IsCommunicationsDefault;

        public override string ToString() { return Name; }
    }

    /// <summary>Audio setting stored next to a monitor profile (ProfileName.audio).</summary>
    public class ProfileAudio
    {
        public bool Enabled;     // main playback only, as stored in older .audio files
        public string DeviceId;
        public string DeviceName;
        public string CommunicationsId;
        public string CommunicationsName;

        public bool HasCommunications
        {
            get { return !string.IsNullOrEmpty(CommunicationsId) || !string.IsNullOrEmpty(CommunicationsName); }
        }
    }

    public static class AudioSwitcher
    {
        public const int TimeoutMs = 10000;
        public const int RetryIntervalMs = 500;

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

        private static string GetDefaultId(IMMDeviceEnumerator enumerator, ERole role)
        {
            IMMDevice device;
            if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, role, out device) != 0 || device == null)
                return null;
            try
            {
                string id;
                return device.GetId(out id) == 0 ? id : null;
            }
            finally { Marshal.ReleaseComObject(device); }
        }

        /// <summary>Active playback devices, with the defaults for each Windows role marked.</summary>
        public static List<AudioDevice> GetPlaybackDevices()
        {
            List<AudioDevice> result = new List<AudioDevice>();
            IMMDeviceEnumerator enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            try
            {
                string defaultId = GetDefaultId(enumerator, ERole.eMultimedia);
                string consoleId = GetDefaultId(enumerator, ERole.eConsole);
                string communicationsId = GetDefaultId(enumerator, ERole.eCommunications);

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
                    result.Add(new AudioDevice {
                        Id = id, Name = name, IsDefault = id == defaultId,
                        IsConsoleDefault = id == consoleId, IsCommunicationsDefault = id == communicationsId
                    });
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

        public static bool SetDefaultPlaybackDevice(string deviceId, bool communications = false)
        {
            IPolicyConfig policy = (IPolicyConfig)new PolicyConfigCom();
            try
            {
                if (communications)
                    return policy.SetDefaultEndpoint(deviceId, ERole.eCommunications) == 0;
                return policy.SetDefaultEndpoint(deviceId, ERole.eConsole) == 0
                    && policy.SetDefaultEndpoint(deviceId, ERole.eMultimedia) == 0;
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
                if (!string.IsNullOrEmpty(id) && string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase)) return d;
            AudioDevice match = null;
            foreach (AudioDevice d in devices)
            {
                if (string.IsNullOrEmpty(name) || !string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                if (match != null) return null; // Multiple active devices with the same name.
                match = d;
            }
            return match;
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
                    else if (k == "communicationsid") pa.CommunicationsId = v;
                    else if (k == "communicationsname") pa.CommunicationsName = v;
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
                "name=" + (pa.DeviceName ?? ""),
                "communicationsId=" + (pa.CommunicationsId ?? ""),
                "communicationsName=" + (pa.CommunicationsName ?? "")
            }, Encoding.UTF8);
        }

        public static void DeleteProfileAudio(string profileXmlPath)
        {
            string file = AudioFileForProfile(profileXmlPath);
            if (File.Exists(file)) File.Delete(file);
        }

        /// <summary>Capture current outputs, preserving "Don't change" separately for each role.</summary>
        public static AudioDevice SaveCurrentAudioToProfile(string profileXmlPath)
        {
            bool isNew = !File.Exists(AudioFileForProfile(profileXmlPath));
            ProfileAudio pa = ReadProfileAudio(profileXmlPath);
            List<AudioDevice> devices = GetPlaybackDevices();
            AudioDevice main = devices.Find(d => d.IsDefault);
            AudioDevice calls = devices.Find(d => d.IsCommunicationsDefault);
            if (main != null && (isNew || pa.Enabled))
            {
                pa.Enabled = true;
                pa.DeviceId = main.Id;
                pa.DeviceName = main.Name;
            }
            if (calls != null && (isNew || pa.HasCommunications))
            {
                pa.CommunicationsId = calls.Id;
                pa.CommunicationsName = calls.Name;
            }
            WriteProfileAudio(profileXmlPath, pa);
            return pa.Enabled ? main : null;
        }

        internal static string ApplyToDevices(ProfileAudio pa, List<AudioDevice> devices, Func<string, bool, bool> setDefault)
        {
            string error = null;
            if (pa.Enabled)
            {
                AudioDevice main = FindDevice(devices, pa.DeviceId, pa.DeviceName);
                if (main == null)
                    error = "Playback device unavailable: " + pa.DeviceName;
                else if ((!main.IsDefault || !main.IsConsoleDefault) && !setDefault(main.Id, false))
                    error = "Could not select playback device: " + main.Name;
            }
            if (pa.HasCommunications)
            {
                AudioDevice calls = FindDevice(devices, pa.CommunicationsId, pa.CommunicationsName);
                if (calls == null)
                    return "Communications device unavailable: " + pa.CommunicationsName;
                if (!calls.IsCommunicationsDefault && !setDefault(calls.Id, true))
                    return "Could not select communications device: " + calls.Name;
            }
            return error;
        }

        // One attempt. The GUI schedules retries on its message loop so a new hotkey can stop them.
        public static string TryApplyProfileAudio(ProfileAudio pa)
        {
            if (!pa.Enabled && !pa.HasCommunications) return null;
            try { return ApplyToDevices(pa, GetPlaybackDevices(), SetDefaultPlaybackDevice); }
            catch (Exception ex) { return "Audio error: " + ex.Message; }
        }

        public static string ApplyProfileAudio(string profileXmlPath)
        {
            ProfileAudio pa = ReadProfileAudio(profileXmlPath);
            Stopwatch wait = Stopwatch.StartNew();
            while (true)
            {
                string error = TryApplyProfileAudio(pa);
                if (error == null || wait.ElapsedMilliseconds >= TimeoutMs) return error;
                Thread.Sleep(RetryIntervalMs);
            }
        }

        #endregion
    }
}
