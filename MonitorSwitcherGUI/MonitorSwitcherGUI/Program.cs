/* This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/. */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using System.ComponentModel;
using System.IO;
using System.Xml;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Diagnostics;

namespace MonitorSwitcherGUI
{
    public class MonitorSwitcherGUI : Form
    {
        [STAThread]
        public static void Main(string[] args)
        {
            // Parse command line
            string customSettingsDirectory = "";
            foreach (string iArg in args)
            {
                string[] argElements = iArg.Split(new char[] { ':' }, 2);

                switch (argElements[0].ToLower())
                {
                    case "-settings":
                        customSettingsDirectory = argElements[1];
                        break;
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MonitorSwitcherGUI(customSettingsDirectory));
        }

        private NotifyIcon trayIcon;
        private ContextMenuStrip trayMenu;
        private String settingsDirectory;
        private String settingsDirectoryProfiles;
        private List<Hotkey> Hotkeys;
        private readonly Timer audioRetry = new Timer { Interval = AudioSwitcher.RetryIntervalMs };
        private readonly Stopwatch audioWait = new Stopwatch();
        private ProfileAudio pendingAudio;
        //private GlobalKeyboardHook KeyHook; 

        public MonitorSwitcherGUI(string CustomSettingsDirectory)
        {
            // Initialize settings directory
            settingsDirectory = GetSettingsDirectory(CustomSettingsDirectory);
            settingsDirectoryProfiles = GetSettingsProfielDirectotry(settingsDirectory);

            if (!Directory.Exists(settingsDirectory))
                Directory.CreateDirectory(settingsDirectory);
            if (!Directory.Exists(settingsDirectoryProfiles))
                Directory.CreateDirectory(settingsDirectoryProfiles);

            // Initialize Hotkey list before loading settings
            Hotkeys = new List<Hotkey>();

            // Load all settings
            LoadSettings();

            // Inizialize globa keyboard hook or hotkeys
            //KeyHook = new GlobalKeyboardHook();
            //KeyHook.KeyDown += new KeyEventHandler(KeyHook_KeyDown);
            //KeyHook.KeyUp += new KeyEventHandler(KeyHook_KeyUp);

            audioRetry.Tick += TryProfileAudio;

            // Build up context menu
            trayMenu = new ContextMenuStrip();
            trayMenu.ShowItemToolTips = true;
            trayMenu.ImageList = new ImageList();
            trayMenu.ImageList.Images.Add(new Icon(GetType(), "MainIcon.ico"));
            trayMenu.ImageList.Images.Add(new Icon(GetType(), "DeleteProfile.ico"));
            trayMenu.ImageList.Images.Add(new Icon(GetType(), "Exit.ico"));
            trayMenu.ImageList.Images.Add(new Icon(GetType(), "Profile.ico"));
            trayMenu.ImageList.Images.Add(new Icon(GetType(), "SaveProfile.ico"));
            trayMenu.ImageList.Images.Add(new Icon(GetType(), "NewProfile.ico"));
            trayMenu.ImageList.Images.Add(new Icon(GetType(), "About.ico"));
            trayMenu.ImageList.Images.Add(new Icon(GetType(), "Hotkey.ico"));
            trayMenu.ImageList.Images.Add(new Icon(GetType(), "Speaker.ico")); // index 8

            // add paypal png logo
            Assembly myAssembly = Assembly.GetExecutingAssembly();
            Stream myStream = myAssembly.GetManifestResourceStream("MonitorSwitcherGUI.PayPal.png");
            trayMenu.ImageList.Images.Add(Image.FromStream(myStream));

            // finally build tray menu
            BuildTrayMenu();            

            // Create tray icon
            trayIcon = new NotifyIcon();
#if TEST_BUILD
            trayIcon.Text = "Monitor Profile Switcher + Audio (TEST)";
            trayIcon.Icon = new Icon(GetType(), "Speaker.ico");
#else
            trayIcon.Text = "Monitor Profile Switcher + Audio";
            trayIcon.Icon = new Icon(GetType(), "MainIcon.ico");
#endif
            trayIcon.ContextMenuStrip = trayMenu;
            trayIcon.Visible = true;
            trayIcon.MouseUp += OnTrayClick;
        }

        public static String GetSettingsDirectory(string customSettingsDirectory)
        {
            String dir = "";
            if (string.IsNullOrEmpty(customSettingsDirectory))
            {
#if TEST_BUILD
                dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Settings");
#else
                dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MonitorSwitcher");
#endif
            }
            else
            {
                dir = customSettingsDirectory;
            }
            return dir;
        }

        public static String GetSettingsProfielDirectotry(string settingsDirectory)
        {
            return Path.Combine(settingsDirectory, "Profiles");
        }

        private void KeyHooksRefresh()
        {
            List<Hotkey> removeList = new List<Hotkey>();
            // check which hooks are still valid
            foreach (Hotkey hotkey in Hotkeys)
            {
                if (!File.Exists(ProfileFileFromName(hotkey.profileName)))
                {
                    hotkey.UnregisterHotkey();
                    removeList.Add(hotkey);
                }
            }
            if (removeList.Count > 0)
            {
                foreach (Hotkey hotkey in removeList)
                {
                    Hotkeys.Remove(hotkey);                    
                }
                removeList.Clear();
                SaveSettings();
            }

            // register the valid hooks
            foreach (Hotkey hotkey in Hotkeys)
            {
                hotkey.UnregisterHotkey();
                hotkey.RegisterHotkey(this);
            }           
        }

        public void KeyHook_KeyUp(object sender, HandledEventArgs e)
        {
            HotkeyCtrl hotkeyCtrl = (sender as HotkeyCtrl);   
            Hotkey hotkey = FindHotkey(hotkeyCtrl);
            LoadProfile(hotkey.profileName);
            e.Handled = true;
        }

        public void KeyHook_KeyDown(object sender, HandledEventArgs e)
        {            
            e.Handled = true;
        } 

        public void LoadSettings()
        {
            // Unregister and clear all existing hotkeys
            foreach (Hotkey hotkey in Hotkeys) {
                hotkey.UnregisterHotkey();
            }
            Hotkeys.Clear();

            // Loading the xml file
            if (!File.Exists(SettingsFileFromName("Hotkeys")))
                return;

            System.Xml.Serialization.XmlSerializer readerHotkey = new System.Xml.Serialization.XmlSerializer(typeof(Hotkey));           

            try
            {
                XmlReader xml = XmlReader.Create(SettingsFileFromName("Hotkeys"));
                xml.Read();
                while (true)
                {
                    if ((xml.Name.CompareTo("Hotkey") == 0) && (xml.IsStartElement()))
                    {
                        Hotkey hotkey = (Hotkey)readerHotkey.Deserialize(xml);
                        Hotkeys.Add(hotkey);
                        continue;
                    }

                    if (!xml.Read())
                    {
                        break;
                    }
                }
                xml.Close();
            }
            catch
            {
            }
        }

        public void SaveSettings()
        {
            System.Xml.Serialization.XmlSerializer writerHotkey = new System.Xml.Serialization.XmlSerializer(typeof(Hotkey));

            XmlWriterSettings xmlSettings = new XmlWriterSettings();
            xmlSettings.CloseOutput = true;

            try
            {
                using (FileStream fileStream = new FileStream(SettingsFileFromName("Hotkeys"), FileMode.Create))
                {
                    XmlWriter xml = XmlWriter.Create(fileStream, xmlSettings);
                    xml.WriteStartDocument();
                    xml.WriteStartElement("hotkeys");
                    foreach (Hotkey hotkey in Hotkeys)
                    {
                        writerHotkey.Serialize(xml, hotkey);
                    }
                    xml.WriteEndElement();
                    xml.WriteEndDocument();
                    xml.Flush();
                    xml.Close();

                    fileStream.Close();
                }
            }
            catch
            {
            }
        }

        public Hotkey FindHotkey(HotkeyCtrl ctrl)
        {
            foreach (Hotkey hotkey in Hotkeys)
            {
                if (hotkey.hotkeyCtrl == ctrl)
                    return hotkey;
            }

            return null;
        }

        public Hotkey FindHotkey(String name)
        {
            foreach (Hotkey hotkey in Hotkeys)
            {
                if (hotkey.profileName.CompareTo(name) == 0)
                    return hotkey;
            }

            return null;
        }

        public void BuildTrayMenu()
        {
            ToolStripItem newMenuItem;

            trayMenu.Items.Clear();

#if TEST_BUILD
            trayMenu.Items.Add("Load Profile (TEST)").Enabled = false;
#else
            trayMenu.Items.Add("Load Profile").Enabled = false;
#endif
            trayMenu.Items.Add("-");

            // Find all profile files
            string[] profiles = Directory.GetFiles(settingsDirectoryProfiles, "*.xml");

            // Add to load menu
            foreach (string profile in profiles)
            {
                string itemCaption = Path.GetFileNameWithoutExtension(profile);
                newMenuItem = trayMenu.Items.Add(itemCaption);
                newMenuItem.Click += OnMenuLoad;
                newMenuItem.ImageIndex = 3;
                ProfileAudio pa = AudioSwitcher.ReadProfileAudio(profile);
                newMenuItem.ToolTipText = "Playback: " + (pa.Enabled ? pa.DeviceName : "unchanged")
                    + "\nCommunications: " + (pa.HasCommunications ? pa.CommunicationsName : "unchanged");
            }

            // Audio menus
            trayMenu.Items.Add("-");
            List<AudioDevice> audioDevices = new List<AudioDevice>();
            try { audioDevices = AudioSwitcher.GetPlaybackDevices(); } catch { }

            ToolStripMenuItem audioNowMenu = new ToolStripMenuItem("Audio Output");
            audioNowMenu.ImageIndex = 8;
            audioNowMenu.DropDown = new ToolStripDropDownMenu();
            trayMenu.Items.Add(audioNowMenu);
            foreach (AudioDevice dev in audioDevices)
            {
                ToolStripMenuItem devItem = new ToolStripMenuItem(dev.Name);
                devItem.Checked = dev.IsDefault;
                devItem.Tag = dev.Id;
                devItem.Click += OnMenuAudioNow;
                audioNowMenu.DropDownItems.Add(devItem);
            }
            if (audioDevices.Count == 0)
                audioNowMenu.DropDownItems.Add("(no playback devices found)").Enabled = false;

            ToolStripMenuItem profileAudioMenu = new ToolStripMenuItem("Set Profile Audio");
            profileAudioMenu.ImageIndex = 8;
            profileAudioMenu.DropDown = new ToolStripDropDownMenu();
            profileAudioMenu.DropDown.ImageList = trayMenu.ImageList;
            trayMenu.Items.Add(profileAudioMenu);
            foreach (string profile in profiles)
            {
                string profileName = Path.GetFileNameWithoutExtension(profile);
                ProfileAudio pa = AudioSwitcher.ReadProfileAudio(profile);
                ToolStripMenuItem pItem = new ToolStripMenuItem(profileName);
                pItem.ImageIndex = 3;
                pItem.DropDownItems.Add(ProfileOutputMenu(profile, pa, audioDevices, false));
                pItem.DropDownItems.Add(ProfileOutputMenu(profile, pa, audioDevices, true));
                profileAudioMenu.DropDownItems.Add(pItem);
            }
            if (profiles.Length == 0)
                profileAudioMenu.DropDownItems.Add("(save a profile first)").Enabled = false;

            // Menu for saving items
            trayMenu.Items.Add("-");
            ToolStripMenuItem saveMenu = new ToolStripMenuItem("Save Profile");
            saveMenu.ImageIndex = 4;
            saveMenu.DropDown = new ToolStripDropDownMenu();
            saveMenu.DropDown.ImageList = trayMenu.ImageList;
            trayMenu.Items.Add(saveMenu);            

            newMenuItem = saveMenu.DropDownItems.Add("New Profile...");
            newMenuItem.Click += OnMenuSaveAs;
            newMenuItem.ImageIndex = 5;
            saveMenu.DropDownItems.Add("-");

            // Menu for deleting items
            ToolStripMenuItem deleteMenu = new ToolStripMenuItem("Delete Profile");
            deleteMenu.ImageIndex = 1;
            deleteMenu.DropDown = new ToolStripDropDownMenu();
            deleteMenu.DropDown.ImageList = trayMenu.ImageList;
            trayMenu.Items.Add(deleteMenu);

            // Menu for hotkeys
            ToolStripMenuItem hotkeyMenu = new ToolStripMenuItem("Set Hotkeys");
            hotkeyMenu.ImageIndex = 7;
            hotkeyMenu.DropDown = new ToolStripDropDownMenu();
            hotkeyMenu.DropDown.ImageList = trayMenu.ImageList;
            trayMenu.Items.Add(hotkeyMenu);

            // Add to delete, save and hotkey menus
            foreach (string profile in profiles)
            {
                string itemCaption = Path.GetFileNameWithoutExtension(profile);
                newMenuItem = saveMenu.DropDownItems.Add(itemCaption);
                newMenuItem.Click += OnMenuSave;
                newMenuItem.ImageIndex = 3;

                newMenuItem = deleteMenu.DropDownItems.Add(itemCaption);
                newMenuItem.Click += OnMenuDelete;
                newMenuItem.ImageIndex = 3;

                string hotkeyString = "(No Hotkey)";
                // check if a hotkey is assigned
                Hotkey hotkey = FindHotkey(Path.GetFileNameWithoutExtension(profile));
                if (hotkey != null)
                {
                    hotkeyString = "(" + hotkey.ToString() + ")";
                }

                newMenuItem = hotkeyMenu.DropDownItems.Add(itemCaption + " " + hotkeyString);
                newMenuItem.Tag = itemCaption;
                newMenuItem.Click += OnHotkeySet;
                newMenuItem.ImageIndex = 3;                
            }

            trayMenu.Items.Add("-");
            newMenuItem = trayMenu.Items.Add("Turn Off All Monitors");
            newMenuItem.Click += OnEnergySaving;
            newMenuItem.ImageIndex = 0;

            trayMenu.Items.Add("-");
            newMenuItem = trayMenu.Items.Add("About");
            newMenuItem.Click += OnMenuAbout;
            newMenuItem.ImageIndex = 6;
            
            newMenuItem = trayMenu.Items.Add("Donate");
            newMenuItem.Click += OnMenuDonate;
            newMenuItem.ImageIndex = 9;

            newMenuItem = trayMenu.Items.Add("Exit");
            newMenuItem.Click += OnMenuExit;
            newMenuItem.ImageIndex = 2;
        }

        public string ProfileFileFromName(string name)
        {
            string fileName = name + ".xml";
            string filePath = Path.Combine(settingsDirectoryProfiles, fileName);

            return filePath;
        }

        public string SettingsFileFromName(string name)
        {
            string fileName = name + ".xml";
            string filePath = Path.Combine(settingsDirectory, fileName);

            return filePath;
        }

        public void OnEnergySaving(object sender, EventArgs e)
        {
            System.Threading.Thread.Sleep(500); // wait for 500 milliseconds to give the user the chance to leave the mouse alone
            SendMessageAPI.PostMessage(new IntPtr(SendMessageAPI.HWND_BROADCAST), SendMessageAPI.WM_SYSCOMMAND, new IntPtr(SendMessageAPI.SC_MONITORPOWER), new IntPtr(SendMessageAPI.MONITOR_OFF));
        }

        public void OnMenuAbout(object sender, EventArgs e)
        { 
            MessageBox.Show("Monitor Profile Switcher by Martin Krämer \n(MartinKraemer84@gmail.com)\nVersion 0.8.0.0\nCopyright 2013-2017 \n\nhttps://sourceforge.net/projects/monitorswitcher/\n\nModified version with audio output switching.\nSource of this version is included with the download (MPL 2.0).", "About Monitor Profile Switcher + Audio", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        public void OnMenuDonate(object sender, EventArgs e)
        {
            System.Diagnostics.Process.Start("https://www.paypal.com/cgi-bin/webscr?cmd=_s-xclick&hosted_button_id=Y329BPYNKDTLC");
        }

        public void OnMenuSaveAs(object sender, EventArgs e)
        {
            string profileName = "New Profile";
            if (InputBox("Save as new profile", "Enter name of new profile", ref profileName) == DialogResult.OK)
            {
                string invalidChars = new string(Path.GetInvalidFileNameChars()) + new string(Path.GetInvalidPathChars());
                foreach (char invalidChar in invalidChars)
                {
                    profileName = profileName.Replace(invalidChar.ToString(), "");
                }

                if (profileName.Trim().Length > 0)
                {
                    if (!MonitorSwitcher.SaveDisplaySettings(ProfileFileFromName(profileName)))
                    {
                        trayIcon.BalloonTipTitle = "Failed to save Multi Monitor profile";
                        trayIcon.BalloonTipText = "MonitorSwitcher was unable to save the current profile to a new profile with name\"" + profileName + "\"";
                        trayIcon.BalloonTipIcon = ToolTipIcon.Error;
                        trayIcon.ShowBalloonTip(5000);
                    }
                    else
                    {
                        SaveProfileAudio(profileName);
                    }
                }
            }
        }

        public void OnHotkeySet(object sender, EventArgs e)
        {
            string profileName = (((ToolStripMenuItem)sender).Tag as string);
            Hotkey hotkey = FindHotkey(profileName);
            Boolean isNewHotkey = false;
            if (hotkey == null)
                isNewHotkey = true;
            if (HotkeySetting("Set Hotkey for Monitor Profile '" + profileName + "'", "Enter name of new profile", ref hotkey) == DialogResult.OK)
            {
                if ((isNewHotkey) && (hotkey != null))
                {
                    if (!hotkey.RemoveKey)
                    {
                        hotkey.profileName = profileName;
                        Hotkeys.Add(hotkey);
                    }
                }
                else if (hotkey != null)
                {
                    if (hotkey.RemoveKey)
                    {
                        hotkey.UnregisterHotkey();
                        Hotkeys.Remove(hotkey);
                    }
                }

                KeyHooksRefresh();
                SaveSettings();
            }
        }

        public void LoadProfile(string name)
        {
            // Display changes and audio retries run on the same UI thread. A newer
            // request supersedes the old one even if this display change fails.
            audioRetry.Stop();
            pendingAudio = null;
            string profileFile = ProfileFileFromName(name);
            if (!MonitorSwitcher.LoadDisplaySettings(profileFile))
            {
                trayIcon.BalloonTipTitle = "Failed to load Multi Monitor profile";
                trayIcon.BalloonTipText = "MonitorSwitcher was unable to load the previously saved profile \"" + name + "\"";
                trayIcon.BalloonTipIcon = ToolTipIcon.Error;
                trayIcon.ShowBalloonTip(5000);
                return;
            }

            pendingAudio = AudioSwitcher.ReadProfileAudio(profileFile);
            audioWait.Restart();
            TryProfileAudio(null, EventArgs.Empty);
        }

        private void TryProfileAudio(object sender, EventArgs args)
        {
            if (pendingAudio == null) return;
            string error = AudioSwitcher.TryApplyProfileAudio(pendingAudio);
            if (error != null && audioWait.ElapsedMilliseconds < AudioSwitcher.TimeoutMs)
            {
                audioRetry.Start();
                return;
            }
            audioRetry.Stop();
            pendingAudio = null;
            if (error != null)
                trayIcon.ShowBalloonTip(5000, "Could not switch audio", error, ToolTipIcon.Warning);
        }

        private void SaveProfileAudio(string profileName)
        {
            try { AudioSwitcher.SaveCurrentAudioToProfile(ProfileFileFromName(profileName)); }
            catch (Exception ex) { trayIcon.ShowBalloonTip(5000, "Could not save audio", ex.Message, ToolTipIcon.Warning); }
        }

        public void OnMenuAudioNow(object sender, EventArgs e)
        {
            audioRetry.Stop();
            pendingAudio = null;
            string id = ((ToolStripMenuItem)sender).Tag as string;
            bool ok = false;
            try { ok = AudioSwitcher.SetDefaultPlaybackDevice(id); } catch { }
            if (!ok)
            {
                trayIcon.BalloonTipTitle = "Could not switch audio";
                trayIcon.BalloonTipText = "Windows refused to change the default playback device.";
                trayIcon.BalloonTipIcon = ToolTipIcon.Warning;
                trayIcon.ShowBalloonTip(5000);
            }
        }

        private ToolStripMenuItem ProfileOutputMenu(string profile, ProfileAudio pa, List<AudioDevice> devices, bool communications)
        {
            bool change = communications ? pa.HasCommunications : pa.Enabled;
            string id = communications ? pa.CommunicationsId : pa.DeviceId;
            string name = communications ? pa.CommunicationsName : pa.DeviceName;
            AudioDevice selected = change ? AudioSwitcher.FindDevice(devices, id, name) : null;
            var menu = new ToolStripMenuItem(communications ? "Communications" : "Playback");
            var none = new ToolStripMenuItem("Don't change") { Checked = !change };
            none.Click += (s, e) => SetProfileOutput(profile, communications, null);
            menu.DropDownItems.Add(none);
            menu.DropDownItems.Add("-");
            foreach (AudioDevice entry in devices)
            {
                AudioDevice device = entry;
                var item = new ToolStripMenuItem(device.Name) { Checked = device == selected };
                item.Click += (s, e) => SetProfileOutput(profile, communications, device);
                menu.DropDownItems.Add(item);
            }
            if (change && selected == null)
                menu.DropDownItems.Add(new ToolStripMenuItem(name + " (unavailable)") { Checked = true, Enabled = false });
            return menu;
        }

        private void SetProfileOutput(string profile, bool communications, AudioDevice device)
        {
            ProfileAudio pa = AudioSwitcher.ReadProfileAudio(profile);
            string id = device == null ? null : device.Id;
            string name = device == null ? null : device.Name;
            if (communications)
            {
                pa.CommunicationsId = id;
                pa.CommunicationsName = name;
            }
            else
            {
                pa.Enabled = device != null;
                pa.DeviceId = id;
                pa.DeviceName = name;
            }
            try { AudioSwitcher.WriteProfileAudio(profile, pa); }
            catch (Exception ex) { trayIcon.ShowBalloonTip(5000, "Could not save audio", ex.Message, ToolTipIcon.Warning); }
        }

        public void OnMenuLoad(object sender, EventArgs e)
        {
            LoadProfile(((ToolStripMenuItem)sender).Text);
        }

        public void OnMenuSave(object sender, EventArgs e)
        {
            if (MonitorSwitcher.SaveDisplaySettings(ProfileFileFromName(((ToolStripMenuItem)sender).Text)))
            {
                SaveProfileAudio(((ToolStripMenuItem)sender).Text);
            }
            else
            {
                trayIcon.BalloonTipTitle = "Failed to save Multi Monitor profile";
                trayIcon.BalloonTipText = "MonitorSwitcher was unable to save the current profile to name\"" + ((ToolStripMenuItem)sender).Text + "\"";
                trayIcon.BalloonTipIcon = ToolTipIcon.Error;
                trayIcon.ShowBalloonTip(5000);
            }
        }

        public void OnMenuDelete(object sender, EventArgs e)
        {
            File.Delete(ProfileFileFromName(((ToolStripMenuItem)sender).Text));
            try { AudioSwitcher.DeleteProfileAudio(ProfileFileFromName(((ToolStripMenuItem)sender).Text)); } catch { }
        }

        public void OnTrayClick(object sender, MouseEventArgs e)
        {
            BuildTrayMenu();

            if (e.Button == MouseButtons.Left)
            {
                System.Reflection.MethodInfo mi = typeof(NotifyIcon).GetMethod("ShowContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                mi.Invoke(trayIcon, null);
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);

            KeyHooksRefresh();
        }

        protected override void OnLoad(EventArgs e)
        {
            Visible = false; // Hide form window.
            ShowInTaskbar = false; // Remove from taskbar.
            
            base.OnLoad(e);
        }

        private void OnMenuExit(object sender, EventArgs e)
        {
            Application.Exit();
        }

        protected override void Dispose(bool isDisposing)
        {
            if (isDisposing)
            {
                audioRetry.Dispose();
                foreach (Hotkey hotkey in Hotkeys) hotkey.UnregisterHotkey();
                // Release the icon resource.
                trayIcon.Dispose();
            }

            base.Dispose(isDisposing);
        }

        public static DialogResult HotkeySetting(string title, string promptText, ref Hotkey value)
        {
            Form form = new Form();
            Label label = new Label();
            TextBox textBox = new TextBox();
            Button buttonOk = new Button();
            Button buttonCancel = new Button();
            Button buttonClear = new Button();

            form.Text = title;
            label.Text = "Press hotkey combination or click 'Clear Hotkey' to remove the current hotkey";
            if (value != null)
                textBox.Text = value.ToString();
            textBox.Tag = value;

            buttonClear.Text = "Clear Hotkey";
            buttonOk.Text = "OK";
            buttonCancel.Text = "Cancel";
            buttonOk.DialogResult = DialogResult.OK;
            buttonCancel.DialogResult = DialogResult.Cancel;

            label.SetBounds(9, 10, 372, 13);
            textBox.SetBounds(12, 36, 372 - 75 -8, 20);
            buttonOk.SetBounds(228, 72, 75, 23);
            buttonCancel.SetBounds(309, 72, 75, 23);
            buttonClear.SetBounds(309, 36 - 1, 75, 23);

            buttonClear.Tag = textBox;
            buttonClear.Click += new EventHandler(buttonClear_Click);
            textBox.KeyDown += new KeyEventHandler(textBox_KeyDown);
            textBox.KeyUp += new KeyEventHandler(textBox_KeyUp);

            label.AutoSize = true;
            textBox.Anchor = textBox.Anchor | AnchorStyles.Right;
            buttonOk.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            buttonClear.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            buttonCancel.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;

            form.ClientSize = new Size(396, 107);
            form.Controls.AddRange(new Control[] { label, textBox, buttonOk, buttonCancel, buttonClear });
            form.ClientSize = new Size(Math.Max(300, label.Right + 10), form.ClientSize.Height);
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.StartPosition = FormStartPosition.CenterScreen;
            form.MinimizeBox = false;
            form.MaximizeBox = false;
            form.AcceptButton = buttonOk;
            form.CancelButton = buttonCancel;

            DialogResult dialogResult = form.ShowDialog();
            value = (textBox.Tag as Hotkey);
            return dialogResult;
        }

        static void textBox_KeyUp(object sender, KeyEventArgs e)
        {
            TextBox textBox = (sender as TextBox);

            if (textBox.Tag != null)
            {
                Hotkey hotkey = (textBox.Tag as Hotkey);
                // check if any additional key was pressed, if not don't acceppt hotkey
                if ((hotkey.Key < Keys.D0) || ((!hotkey.Alt) && (!hotkey.Ctrl) && (!hotkey.Shift)))
                    textBox.Text = "";
            }                
        }
        
        static void textBox_KeyDown(object sender, KeyEventArgs e)
        {
            TextBox textBox = (sender as TextBox);
            Hotkey hotkey = (textBox.Tag as Hotkey);
            if (hotkey == null)
                hotkey = new Hotkey();
            hotkey.AssignFromKeyEventArgs(e);            

            e.Handled = true;
            e.SuppressKeyPress = true; // don't add user input to text box, just use custom display

            textBox.Text = hotkey.ToString();
            textBox.Tag = hotkey; // store the current key combination in the textbox tag (for later use)
         }

        static void buttonClear_Click(object sender, EventArgs e)
        {
            TextBox textBox = (sender as Button).Tag as TextBox;

            if (textBox.Tag != null)
            {
                Hotkey hotkey = (textBox.Tag as Hotkey);
                hotkey.RemoveKey = true;
            }
            textBox.Clear();
        }

        public static DialogResult InputBox(string title, string promptText, ref string value)
        {
            Form form = new Form();
            Label label = new Label();
            TextBox textBox = new TextBox();
            Button buttonOk = new Button();
            Button buttonCancel = new Button();

            form.Text = title;
            label.Text = promptText;
            textBox.Text = value;

            buttonOk.Text = "OK";
            buttonCancel.Text = "Cancel";
            buttonOk.DialogResult = DialogResult.OK;
            buttonCancel.DialogResult = DialogResult.Cancel;            

            label.SetBounds(9, 10, 372, 13);
            textBox.SetBounds(12, 36, 372, 20);
            buttonOk.SetBounds(228, 72, 75, 23);
            buttonCancel.SetBounds(309, 72, 75, 23);

            label.AutoSize = true;
            textBox.Anchor = textBox.Anchor | AnchorStyles.Right;
            buttonOk.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            buttonCancel.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;

            form.ClientSize = new Size(396, 107);
            form.Controls.AddRange(new Control[] { label, textBox, buttonOk, buttonCancel });
            form.ClientSize = new Size(Math.Max(300, label.Right + 10), form.ClientSize.Height);
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.StartPosition = FormStartPosition.CenterScreen;
            form.MinimizeBox = false;
            form.MaximizeBox = false;
            form.AcceptButton = buttonOk;
            form.CancelButton = buttonCancel;

            DialogResult dialogResult = form.ShowDialog();
            value = textBox.Text;
            return dialogResult;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public class Hotkey
    {
        public Boolean Ctrl;
        public Boolean Alt;
        public Boolean Shift;
        public Boolean RemoveKey; 
        public Keys Key;
        public String profileName;

        public HotkeyCtrl hotkeyCtrl;

        public Hotkey()
        {
            hotkeyCtrl = new HotkeyCtrl();
            RemoveKey = false;
        }

        public void RegisterHotkey(MonitorSwitcherGUI parent)
        {
            hotkeyCtrl.Alt = Alt;
            hotkeyCtrl.Shift = Shift;
            hotkeyCtrl.Control = Ctrl;
            hotkeyCtrl.KeyCode = Key;
            hotkeyCtrl.Pressed -= parent.KeyHook_KeyUp;
            hotkeyCtrl.Pressed += parent.KeyHook_KeyUp;

            if (!hotkeyCtrl.GetCanRegister(parent))
            {
                // something went wrong, ignore for nw
            }
            else
            {
                hotkeyCtrl.Register(parent);
            }
        }

        public void UnregisterHotkey()
        {
            if (hotkeyCtrl.Registered)
            {
                hotkeyCtrl.Unregister();
            }
        }

        public void AssignFromKeyEventArgs(KeyEventArgs keyEvents)
        {
            Ctrl = keyEvents.Control;
            Alt = keyEvents.Alt;
            Shift = keyEvents.Shift;
            Key = keyEvents.KeyCode;
        }

        public override string ToString()
        {            
            List<string> keys = new List<string>();

            if (Ctrl == true)
            {
                keys.Add("CTRL");
            }

            if (Alt == true)
            {
                keys.Add("ALT");
            }

            if (Shift == true)
            {
                keys.Add("SHIFT");
            }

            switch (Key)
            {
                case Keys.ControlKey:
                case Keys.Alt:
                case Keys.ShiftKey:
                case Keys.Menu:
                    break;
                default:
                    keys.Add(Key.ToString()
                        .Replace("Oem", string.Empty)
                        );
                    break;
            }

            return string.Join(" + ", keys);
        }
    }
}
