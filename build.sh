#!/bin/sh
# Builds MonitorSwitcher.exe and MonitorSwitcherGUI.exe with Mono (apt install mono-devel).
# The output targets .NET Framework 4 and runs on Windows 10/11.
set -e
ROOT="$(cd "$(dirname "$0")" && pwd)"
OUT="$ROOT/bin"
mkdir -p "$OUT"

cd "$ROOT/MonitorSwitcher/MonitorSwitcher"
mcs -nologo -sdk:4 -target:exe -platform:x86 -optimize+ -out:"$OUT/MonitorSwitcher.exe" \
  -r:System.dll -r:System.Core.dll -r:System.Xml.dll -r:System.Windows.Forms.dll \
  -r:System.Runtime.Serialization.dll -r:System.Data.dll \
  AudioSwitcher.cs CCDWrapper.cs Program.cs Properties/AssemblyInfo.cs

cd "$ROOT/MonitorSwitcherGUI/MonitorSwitcherGUI"
TMP="$(mktemp -d)"
resgen Properties/Resources.resx "$TMP/MonitorSwitcherGUI.Properties.Resources.resources" >/dev/null
resgen Form1.resx "$TMP/MonitorSwitcherGUI.Form1.resources" >/dev/null
RES=""
for f in DeleteProfile.ico Profile.ico Exit.ico MainIcon.ico SaveProfile.ico NewProfile.ico About.ico Hotkey.ico Speaker.ico PayPal.png; do
  RES="$RES -resource:$f,MonitorSwitcherGUI.$f"
done
mcs -nologo -sdk:4 -target:winexe -platform:x86 -optimize+ -out:"$OUT/MonitorSwitcherGUI.exe" -win32icon:MainIcon.ico \
  -r:System.dll -r:System.Core.dll -r:System.Xml.dll -r:System.Drawing.dll -r:System.Windows.Forms.dll -r:System.Data.dll \
  -r:"$OUT/MonitorSwitcher.exe" $RES \
  -resource:"$TMP/MonitorSwitcherGUI.Properties.Resources.resources" -resource:"$TMP/MonitorSwitcherGUI.Form1.resources" \
  Program.cs Form1.cs Form1.Designer.cs GlobalKeyboardHook.cs Hotkey.cs SendMessageAPI.cs \
  Properties/AssemblyInfo.cs Properties/Resources.Designer.cs Properties/Settings.Designer.cs
rm -rf "$TMP"
echo "Built: $OUT/MonitorSwitcher.exe and $OUT/MonitorSwitcherGUI.exe"
