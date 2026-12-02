// Switchboard (first called K10Tray): tray tool for a Keychron K10 HE running the custom "host status" firmware.
// - Switches mode when a configured game starts or exits. A mode sets the keyboard's HE profile
//   and the mouse's onboard profile slot together.
// - Shows the active mode and battery levels in the tray, and a brief overlay on a switch.
// - Warns when the battery is low.
// - The mouse is a Logitech one with the HID++ unified battery and onboard profiles features.
// - Also shows the battery of a SteelSeries Arctis Nova 7 Gen 2 headset (read-only).
// Build: build.cmd (uses the C# compiler that ships with Windows; no dependencies).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid guid; public int flags; public IntPtr reserved; }

    [StructLayout(LayoutKind.Sequential)]
    public struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort a, b, c, d, e, f, g, h, i, j;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    public struct PROCESSENTRY32
    {
        public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID; public int pcPriClassBase; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll")] public static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
    [DllImport("hid.dll")] public static extern bool HidD_FreePreparsedData(IntPtr p);
    [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr p, out HIDP_CAPS caps);
    [DllImport("setupapi.dll", CharSet = CharSet.Auto)] public static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr h, int flags);
    [DllImport("setupapi.dll")] public static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int idx, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Auto, SetLastError = true)] public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, IntPtr devInfo);
    [DllImport("setupapi.dll")] public static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)] public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Auto)] public static extern bool Process32First(IntPtr snap, ref PROCESSENTRY32 pe);
    [DllImport("kernel32.dll", CharSet = CharSet.Auto)] public static extern bool Process32Next(IntPtr snap, ref PROCESSENTRY32 pe);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);

    public static List<string> HidPaths()
    {
        var list = new List<string>();
        Guid g; HidD_GetHidGuid(out g);
        IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12);
        var data = new SP_DEVICE_INTERFACE_DATA(); data.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
        for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref data); i++)
        {
            int need; SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out need, IntPtr.Zero);
            IntPtr buf = Marshal.AllocHGlobal(need);
            Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
            if (SetupDiGetDeviceInterfaceDetail(set, ref data, buf, need, out need, IntPtr.Zero))
                list.Add(Marshal.PtrToStringAuto(new IntPtr(buf.ToInt64() + 4)));
            Marshal.FreeHGlobal(buf);
        }
        SetupDiDestroyDeviceInfoList(set);
        return list;
    }

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    // Program names of processes that currently own a visible, titled window.
    public static List<string> WindowedExeNames()
    {
        var byPid = new Dictionary<uint, string>();
        IntPtr snap = CreateToolhelp32Snapshot(2, 0);
        if (snap != new IntPtr(-1))
        {
            var pe = new PROCESSENTRY32(); pe.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
            if (Process32First(snap, ref pe))
                do { byPid[pe.th32ProcessID] = pe.szExeFile; } while (Process32Next(snap, ref pe));
            CloseHandle(snap);
        }
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            if (IsWindowVisible(h) && GetWindowTextLength(h) > 0)
            {
                uint pid; GetWindowThreadProcessId(h, out pid);
                string n; if (byPid.TryGetValue(pid, out n)) names.Add(n);
            }
            return true;
        }, IntPtr.Zero);
        return new List<string>(names);
    }

    public static HashSet<string> RunningExeNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IntPtr snap = CreateToolhelp32Snapshot(2, 0);
        if (snap == new IntPtr(-1)) return names;
        var pe = new PROCESSENTRY32(); pe.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
        if (Process32First(snap, ref pe))
            do { names.Add(pe.szExeFile); } while (Process32Next(snap, ref pe));
        CloseHandle(snap);
        return names;
    }
}

// One open raw-HID interface (the 2.4 GHz receiver, or the keyboard itself on a cable).
class Link
{
    public string Path;
    public bool Dead;
    public bool IsCable;                      // the keyboard itself on USB, as opposed to the 2.4 GHz receiver
    public bool Hidpp;                        // a Logitech HID++ long-report interface: reports keep their id byte
    public byte Dev, Feat, ProfFeat;          // HID++ device index, battery and onboard-profiles feature indexes, once found (0 = not yet)
    public byte RateFeat; public bool RateExt; // report-rate feature index, and whether it is the extended one (0x8061, rates above 1000 Hz)
    public DateTime ProbeAt = DateTime.MinValue, LastStatus = DateTime.MinValue, LastVia = DateTime.MinValue;
    FileStream fs;
    int inLen, outLen;
    Action<Link, byte[]> onPacket;

    public static Link TryOpen(string path, Action<Link, byte[]> onPacket, bool hidpp = false, int usagePage = 0xFF60, int usage = 0x61)
    {
        var caps = new Native.HIDP_CAPS();
        using (SafeFileHandle h0 = Native.CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
        {
            if (h0.IsInvalid) return null;
            IntPtr pp; if (!Native.HidD_GetPreparsedData(h0, out pp)) return null;
            Native.HidP_GetCaps(pp, out caps); Native.HidD_FreePreparsedData(pp);
        }
        if (hidpp) { if (caps.UsagePage < 0xFF00 || caps.InputReportByteLength != 20 || caps.OutputReportByteLength != 20) return null; }
        else if (caps.UsagePage != usagePage || caps.Usage != usage || caps.InputReportByteLength < 33 || caps.OutputReportByteLength < 33) return null;
        SafeFileHandle h = Native.CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
        if (h.IsInvalid) return null;
        var l = new Link();
        l.Path = path; l.Hidpp = hidpp; l.IsCable = path.IndexOf("pid_d030", StringComparison.OrdinalIgnoreCase) < 0; l.inLen = caps.InputReportByteLength; l.outLen = caps.OutputReportByteLength; l.onPacket = onPacket;
        l.fs = new FileStream(h, FileAccess.ReadWrite, l.inLen, true);
        l.BeginRead();
        return l;
    }

    void BeginRead()
    {
        byte[] buf = new byte[inLen];
        try
        {
            fs.BeginRead(buf, 0, buf.Length, delegate(IAsyncResult ar)
            {
                try
                {
                    int n = fs.EndRead(ar);
                    if (n <= 1) { Dead = true; return; }
                    int skip = Hidpp ? 0 : 1;            // drop the report id (HID++ packets keep it)
                    byte[] pkt = new byte[n - skip];
                    Array.Copy(buf, skip, pkt, 0, n - skip);
                    onPacket(this, pkt);
                    BeginRead();
                }
                catch { Dead = true; }
            }, null);
        }
        catch { Dead = true; }
    }

    public void Send(params byte[] cmd)
    {
        if (Dead) return;
        byte[] o = new byte[outLen];
        Array.Copy(cmd, 0, o, Hidpp ? 0 : 1, cmd.Length);
        try { fs.Write(o, 0, o.Length); fs.Flush(); } catch { Dead = true; }
    }

    public void Close() { Dead = true; try { fs.Dispose(); } catch { } }
}

// A named set of settings switched together: keyboard HE profile 1-3 and mouse onboard slot 1-5 (0 = leave that device alone),
// and the keyboard backlight: -1 = leave it alone, 0 = off, 1-100 = on at that brightness in percent.
class Mode { public string Name; public int Kb, Mouse, Light = -1; }

class Config
{
    public int DefaultMode = -1;                         // index into Modes; -1 = leave the devices alone when no game runs
    public double OverlaySeconds = 2.5;
    public string OverlayPosition = "bottom-right";      // corner of the screen for the on-screen note
    public double KeepAwakeMinutes = 20;                 // 0 = off
    public bool ChargedNotice = true;
    public int ChargedLevel = 100;                       // percent at which a charging device counts as charged
    public double ChargePulseSeconds = 3;               // 0 = a steady charging cap
    public int WinLockMask = 0;                          // bit n = lock the Windows key while keyboard profile n+1 is active
    public List<Mode> Modes = new List<Mode>();
    public string[] KbNames = new string[] { "Profile 1", "Profile 2", "Profile 3" };   // the keyboard's own profiles, as named in Keychron Launcher
    public List<int> LowBattery = new List<int>();
    public List<KeyValuePair<string, int>> Games = new List<KeyValuePair<string, int>>();   // program name, mode number (1 = first mode)
    // Games whose mode name matches no mode (a typo, or a mode renamed by hand). Kept and written back, so the line is not lost; they switch nothing.
    public List<KeyValuePair<string, string>> LostGames = new List<KeyValuePair<string, string>>();

    // By name, or by number (1 = the first mode listed). -1 if there is no such mode.
    public int ModeIndex(string s)
    {
        int at = Modes.FindIndex(delegate(Mode m) { return string.Equals(m.Name, s, StringComparison.OrdinalIgnoreCase); });
        int n;
        if (at < 0 && int.TryParse(s, out n) && n >= 1 && n <= Modes.Count) at = n - 1;
        return at;
    }

    // The first mode that uses this keyboard profile (1-3), or -1.
    public int ModeForKeyboard(int kb) { return Modes.FindIndex(delegate(Mode m) { return m.Kb == kb; }); }

    // Name of keyboard profile 1-3.
    public string KbName(int kb) { return kb >= 1 && kb <= 3 ? KbNames[kb - 1] : "Profile " + kb; }

    public const string Template =
@"# Switchboard settings. After editing by hand, choose 'Reload from file' on the Settings page.

# Mode to return to when no listed game is running: a name from [modes] below.
# Leave empty to leave the keyboard and mouse as they are.
default = Desktop

# Battery percentages that trigger a low-battery notification (while not charging).
low_battery = 20, 10

# How long the on-screen note stays visible after a mode switch, in seconds. 0 turns it off (battery notes still show).
overlay_seconds = 2.5

# Where on the screen notes appear: top-left, top-center, top-right, bottom-left, bottom-center or bottom-right.
overlay_position = bottom-right

# While a listed game is running, stop the keyboard from going to sleep by sending it
# a small message this often, in minutes (it sleeps after the Auto-Sleep Timeout set in Keychron Launcher). 0 turns this off.
keep_awake_minutes = 20

# Notify when a charging keyboard, mouse or headset is charged (on or off).
charged_notice = on

# The battery percentage that counts as charged, for unplugging early to spare the battery (for example 90).
# At 100 the keyboard and mouse notify when they report that charging has finished.
# The keyboard's reading is approximate while charging, and it has none in cable mode, where it notifies when charging finishes.
charged_level = 100

# The white cap on a charging battery's gauge fades in and out; one full cycle takes this many seconds. 0 keeps it steady.
charge_pulse_seconds = 3

# Keyboard profiles (1, 2, 3) on which the Windows key is disabled, separated by commas. Leave empty for none.
# Also on the Settings page. Needs custom firmware v5 or later.
win_lock =

# Names of the keyboard's three profiles, as shown in the tray. Use the names from Keychron Launcher.
name1 = Profile 1
name2 = Profile 2
name3 = Profile 3

[modes]
# One line per mode:  name = keyboard <profile 1-3>, mouse <onboard slot 1-5>, light <off, or brightness 20-100>
# A mode sets these together. Leave one out to leave it alone. The light needs custom firmware v6 or later.
# The mouse slots are profiles stored on the mouse itself (set up in G HUB under Settings, Onboard Mode);
# G HUB must not be running in software mode.
# Switching the keyboard profile with its Fn keys selects the first mode listed that uses that profile.
Desktop = keyboard 1
Gaming = keyboard 2
Gamepad = keyboard 3

[games]
# One line per game:  program name = mode name
# The program name is what Task Manager shows on its Details tab.
# If several listed games are running, the one listed first wins.
# example.exe = Gaming
";

    // Rewrites the [games] section with the current list, keeping everything else (comments included).
    public void SaveGames(string path)
    {
        var gameLines = new List<string>();
        foreach (KeyValuePair<string, int> g in Games) gameLines.Add(g.Key + " = " + Modes[g.Value - 1].Name);
        foreach (KeyValuePair<string, string> g in LostGames) gameLines.Add(g.Key + " = " + g.Value);
        SaveSection(path, "games", gameLines);
    }

    // Rewrites the [modes] section with the current list, keeping everything else (comments included).
    public void SaveModes(string path)
    {
        var modeLines = new List<string>();
        foreach (Mode m in Modes)
        {
            var parts = new List<string>();
            if (m.Kb > 0) parts.Add("keyboard " + m.Kb);
            if (m.Mouse > 0) parts.Add("mouse " + m.Mouse);
            if (m.Light >= 0) parts.Add(m.Light == 0 ? "light off" : "light " + m.Light);
            modeLines.Add(m.Name + " = " + string.Join(", ", parts.ToArray()));
        }
        SaveSection(path, "modes", modeLines);
    }

    // Replaces the entry lines of one [section] with entries, keeping its comments and the rest of the file. Adds the section if missing.
    static void SaveSection(string path, string name, List<string> entries)
    {
        var lines = new List<string>(File.Exists(path) ? File.ReadAllLines(path) : Template.Replace("\r", "").Split('\n'));
        var kept = new List<string>();
        bool inSection = false, sawSection = false;
        int insertAt = -1;
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.StartsWith("["))
            {
                if (inSection && insertAt < 0) insertAt = kept.Count;
                inSection = line.ToLowerInvariant().StartsWith("[" + name);
                if (inSection) sawSection = true;
            }
            else if (inSection && line.Length > 0 && line[0] != '#' && line[0] != ';') continue;   // old entry line
            kept.Add(raw);
        }
        if (!sawSection) { kept.Add(""); kept.Add("[" + name + "]"); }
        if (insertAt < 0)
        {
            insertAt = kept.Count;
            while (insertAt > 0 && kept[insertAt - 1].Trim().Length == 0) insertAt--;   // before trailing blank lines
        }
        else while (insertAt > 0 && kept[insertAt - 1].Trim().Length == 0) insertAt--;   // keep the blank line before the next section
        kept.InsertRange(insertAt, entries);
        File.WriteAllLines(path, kept.ToArray());
    }

    // Replaces the value of one "key = value" line in the settings part of the file, or adds it before the first section.
    public static void SaveSetting(string path, string key, string value)
    {
        var lines = new List<string>(File.ReadAllLines(path));
        int section = lines.FindIndex(delegate(string l) { return l.Trim().StartsWith("["); });
        if (section < 0) section = lines.Count;
        string text = key + " = " + value;
        for (int i = 0; i < section; i++)
        {
            string line = lines[i].Trim();
            int eq = line.IndexOf('=');
            if (eq > 0 && line[0] != '#' && line[0] != ';' && string.Equals(line.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = text;
                File.WriteAllLines(path, lines.ToArray());
                return;
            }
        }
        lines.Insert(section, text);
        lines.Insert(section + 1, "");
        File.WriteAllLines(path, lines.ToArray());
    }

    public static Config Load(string path)
    {
        var c = new Config();
        if (!File.Exists(path)) File.WriteAllText(path, Template);
        int section = 0;   // 0 = settings, 1 = [modes], 2 = [games], 3 = unknown
        string defaultName = "";
        var gameLines = new List<KeyValuePair<string, string>>();   // resolved at the end: [games] and default refer to modes by name
        foreach (string raw in File.ReadAllLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
            if (line[0] == '[') { string sec = line.ToLowerInvariant(); section = sec.StartsWith("[games") ? 2 : sec.StartsWith("[modes") ? 1 : 3; continue; }
            int eq = line.LastIndexOf('=');
            if (eq <= 0) continue;
            string key = line.Substring(0, eq).Trim(), val = line.Substring(eq + 1).Trim();
            int n; double d;
            if (section == 2) { gameLines.Add(new KeyValuePair<string, string>(key, val)); continue; }
            if (section == 1)
            {
                var m = new Mode(); m.Name = key;
                foreach (string part in val.ToLowerInvariant().Split(','))
                {
                    string t = part.Trim();
                    if (t.StartsWith("keyboard") && int.TryParse(t.Substring(8).Trim(), out n) && n >= 1 && n <= 3) m.Kb = n;
                    else if (t.StartsWith("mouse") && int.TryParse(t.Substring(5).Trim(), out n) && n >= 1 && n <= 5) m.Mouse = n;
                    else if (t.StartsWith("light") && t.Substring(5).Trim() == "off") m.Light = 0;
                    else if (t.StartsWith("light") && int.TryParse(t.Substring(5).Trim(), out n) && n >= 1 && n <= 100) m.Light = n;
                }
                if (c.Modes.Count < 9 && c.ModeIndex(key) < 0) c.Modes.Add(m);   // the tray icon shows the mode number as one digit
                continue;
            }
            if (section != 0) continue;
            switch (key.ToLowerInvariant())
            {
                case "default": defaultName = val; break;
                case "keep_awake_minutes": if (double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d) && d >= 0) c.KeepAwakeMinutes = d; break;
                case "win_lock":
                    foreach (string part in val.Split(',')) if (int.TryParse(part.Trim(), out n) && n >= 1 && n <= 3) c.WinLockMask |= 1 << (n - 1);
                    break;
                case "charged_notice": c.ChargedNotice = val.ToLowerInvariant() != "off" && val != "0"; break;
                case "charged_level": if (int.TryParse(val, out n) && n >= 1 && n <= 100) c.ChargedLevel = n; break;
                case "charge_pulse_seconds": if (double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d) && d >= 0) c.ChargePulseSeconds = d; break;
                case "overlay_position": { string pos = val.ToLowerInvariant(); if (Array.IndexOf(new string[] { "top-left", "top-center", "top-right", "bottom-left", "bottom-center", "bottom-right" }, pos) >= 0) c.OverlayPosition = pos; break; }
                case "overlay_seconds": if (double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) c.OverlaySeconds = d; break;
                case "low_battery":
                    foreach (string part in val.Split(',')) if (int.TryParse(part.Trim(), out n) && n > 0 && n < 100) c.LowBattery.Add(n);
                    c.LowBattery.Sort(); c.LowBattery.Reverse();
                    break;
                case "name1": if (val.Length > 0) c.KbNames[0] = val; break;
                case "name2": if (val.Length > 0) c.KbNames[1] = val; break;
                case "name3": if (val.Length > 0) c.KbNames[2] = val; break;
            }
        }
        // A settings file from before modes existed: one mode per keyboard profile, referred to by number.
        if (c.Modes.Count == 0)
            for (int i = 1; i <= 3; i++) { var m = new Mode(); m.Name = c.KbNames[i - 1]; m.Kb = i; c.Modes.Add(m); }
        c.DefaultMode = c.ModeIndex(defaultName);
        foreach (KeyValuePair<string, string> g in gameLines)
        {
            int at = c.ModeIndex(g.Value);
            if (at >= 0) c.Games.Add(new KeyValuePair<string, int>(g.Key, at + 1)); else c.LostGames.Add(g);
        }
        return c;
    }
}

// One on-screen note: a title, an optional reason after it, an optional second line, and an optional battery bar at the right.
class Note
{
    public string Title = "", Reason = "", Detail = "";
    public int Percent = -1;        // 0-100 draws a battery bar and the figure
    public bool Problem;            // title in red
    public bool IsMode;             // a mode switch: a newer one replaces it at once, where other notes wait their turn
    public double Seconds = 6;
}

// Click-through, never-focused notes at an edge of the screen: mode switches, low and charged batteries, and problems.
// They are the app's only notifications, so one that arrives while another is showing waits its turn (a mode switch replaces a mode switch).
class Overlay : Form
{
    const double FadeIn = 0.15, FadeOut = 0.4, Full = 0.94;
    static readonly Font TitleFont = new Font("Segoe UI Semibold", 11.5f);
    Note note = new Note();
    List<Note> waiting = new List<Note>();
    System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    DateTime shownAt, hideAt;
    public string Corner = "bottom-right";   // top-left, top-center, top-right, bottom-left, bottom-center or bottom-right

    public Overlay()
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(24, 24, 28); DoubleBuffered = true;
        timer.Interval = 30;
        timer.Tick += delegate
        {
            double left = (hideAt - DateTime.Now).TotalSeconds, shown = (DateTime.Now - shownAt).TotalSeconds;
            if (left <= 0)
            {
                if (waiting.Count > 0) { Note next = waiting[0]; waiting.RemoveAt(0); Present(next); }
                else { timer.Stop(); Hide(); }
            }
            else Opacity = Full * Math.Min(1, Math.Min(shown / FadeIn, left / FadeOut));
        };
    }

    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams
    {
        get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x20 | 0x08000000 | 0x80 | 0x8; return cp; }  // layered, transparent, noactivate, toolwindow, topmost
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Ui.RoundCorners(this); }

    public void Post(Note n)
    {
        if (n.Seconds <= 0) return;
        bool busy = Visible && hideAt > DateTime.Now;
        if (busy && !(note.IsMode && n.IsMode))
        {
            if (n.IsMode) waiting.RemoveAll(delegate(Note w) { return w.IsMode; });   // only the latest switch is worth showing
            waiting.Add(n);
            return;
        }
        Present(n);
    }

    void Present(Note n)
    {
        note = n;
        // Only as large as the text needs.
        Size title = TextRenderer.MeasureText(n.Title, TitleFont), reason = n.Reason.Length > 0 ? TextRenderer.MeasureText("  ·  " + n.Reason, Ui.F9) : Size.Empty;
        Size detail = n.Detail.Length > 0 ? TextRenderer.MeasureText(n.Detail, Ui.F9) : Size.Empty;
        int text = Math.Max(title.Width + reason.Width, detail.Width);
        Size = new Size(16 + text + (n.Percent >= 0 ? 18 + 44 + 8 + 34 : 0) + 16, n.Detail.Length > 0 ? 58 : 42);
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        int x = Corner.EndsWith("left") ? wa.Left + 16 : Corner.EndsWith("center") ? wa.Left + (wa.Width - Width) / 2 : wa.Right - Width - 16;
        int y = Corner.StartsWith("top") ? wa.Top + 44 : wa.Bottom - Height - 16;   // at the top, clear of a maximised window's title-bar buttons
        Location = new Point(x, y);
        shownAt = DateTime.Now; hideAt = shownAt.AddSeconds(n.Seconds);
        Opacity = 0;
        if (!Visible) Show();
        Invalidate(); timer.Start();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        bool two = note.Detail.Length > 0;
        Size title = Ui.Measure(g, note.Title, TitleFont);
        int ty = two ? 9 : (Height - title.Height) / 2;
        Ui.Text(g, note.Title, TitleFont, note.Problem ? Color.FromArgb(244, 130, 122) : Color.White, 16, ty);
        if (note.Reason.Length > 0) Ui.Text(g, "  ·  " + note.Reason, Ui.F9, Ui.Dim, 16 + title.Width, ty + title.Height - Ui.Measure(g, "x", Ui.F9).Height - 1);
        if (two) Ui.Text(g, note.Detail, Ui.F9, Ui.Dim, 16, ty + title.Height + 2);
        if (note.Percent < 0) return;
        // The same slim bar as the tray panel, in the level's colour.
        string pct = note.Percent + "%";
        Size ps = Ui.Measure(g, pct, Ui.F9);
        Color level = Hub.LevelColor(note.Percent, false);
        int right = Width - 16, mid = Height / 2;
        Ui.Text(g, pct, Ui.F9, note.Percent <= 20 ? level : Color.FromArgb(225, 225, 230), right - ps.Width, mid - ps.Height / 2);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var bar = new Rectangle(right - 42 - 44, mid - 2, 44, 4);
        using (GraphicsPath gp = Ui.RoundRect(bar, 2)) using (var track = new SolidBrush(Color.FromArgb(52, 54, 63))) g.FillPath(track, gp);
        using (GraphicsPath gp = Ui.RoundRect(new Rectangle(bar.X, bar.Y, Math.Max(4, bar.Width * note.Percent / 100), bar.Height), 2)) using (var fill = new SolidBrush(level)) g.FillPath(fill, gp);
    }
}

// Menus in the overlay's colours: set once as ToolStripManager.Renderer, so the tray menu, its submenus and the settings window's pop-up all use it.
class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    internal static readonly Color Bg = Color.FromArgb(24, 24, 28), HoverBg = Color.FromArgb(56, 58, 68), Edge = Color.FromArgb(64, 66, 76),
        Dim = Color.FromArgb(150, 150, 160);

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    class Colors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Bg; } }
        public override Color ImageMarginGradientBegin { get { return Bg; } }
        public override Color ImageMarginGradientMiddle { get { return Bg; } }
        public override Color ImageMarginGradientEnd { get { return Bg; } }
        public override Color MenuBorder { get { return Edge; } }
        public override Color MenuItemBorder { get { return HoverBg; } }
        public override Color MenuItemSelected { get { return HoverBg; } }
        public override Color MenuItemSelectedGradientBegin { get { return HoverBg; } }
        public override Color MenuItemSelectedGradientEnd { get { return HoverBg; } }
        public override Color MenuItemPressedGradientBegin { get { return HoverBg; } }
        public override Color MenuItemPressedGradientMiddle { get { return HoverBg; } }
        public override Color MenuItemPressedGradientEnd { get { return HoverBg; } }
        public override Color SeparatorDark { get { return Edge; } }
        public override Color SeparatorLight { get { return Bg; } }
        public override Color CheckBackground { get { return Bg; } }
        public override Color CheckSelectedBackground { get { return HoverBg; } }
        public override Color CheckPressedBackground { get { return HoverBg; } }
    }

    public DarkMenuRenderer() : base(new Colors()) { RoundedEdges = false; }

    // No tick or image column: a ticked item shows its tick at the right instead, so every line starts at the same left edge.
    protected override void Initialize(ToolStrip toolStrip)
    {
        base.Initialize(toolStrip);
        var menu = toolStrip as ToolStripDropDownMenu;
        if (menu != null) { menu.ShowImageMargin = false; menu.ShowCheckMargin = false; }
        // Windows 11 rounds the menu's corners and draws its border, as it does for its own menus.
        if (toolStrip is ToolStripDropDown) toolStrip.HandleCreated += delegate
        {
            int round = 2, edge = Edge.R | Edge.G << 8 | Edge.B << 16;   // DWMWCP_ROUND
            DwmSetWindowAttribute(toolStrip.Handle, 33, ref round, 4);
            DwmSetWindowAttribute(toolStrip.Handle, 34, ref edge, 4);
        };
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }   // Windows draws the rounded border

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        var item = e.Item as ToolStripMenuItem; if (item == null) return;
        Graphics g = e.Graphics; var old = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(4, 0, item.Width - 9, item.Height - 1);   // highlight held clear of the menu's edges
        if (item.Enabled && (item.Selected || item.Pressed))
            using (GraphicsPath gp = Ui.RoundRect(r, 5)) using (var b = new SolidBrush(Color.FromArgb(46, 48, 57))) g.FillPath(b, gp);
        if (item.Checked)
        {
            float x = r.Right - 20, y = r.Height / 2f;
            using (var p = new Pen(Color.FromArgb(90, 200, 110), 1.8f))
                g.DrawLines(p, new PointF[] { new PointF(x, y), new PointF(x + 4, y + 4), new PointF(x + 11, y - 4) });
        }
        g.SmoothingMode = old;
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using (var p = new Pen(Color.FromArgb(44, 46, 54))) e.Graphics.DrawLine(p, 6, e.Item.Height / 2, e.Item.Width - 7, e.Item.Height / 2);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, e.Item.Enabled ? Color.White : Dim, e.TextFormat);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item == null || e.Item.Enabled ? Color.FromArgb(200, 200, 208) : Dim;
        base.OnRenderArrow(e);
    }
}

// Battery levels over time for each device (0 = keyboard, 1 = mouse, 2 = headset), kept in battery-history.csv beside the exe,
// so that the window can say roughly how long a charge lasts. A line is added only when a level or the cable state changes.
class BatteryHistory
{
    struct Sample { public DateTime T; public int Pct; public bool Plugged; }
    const string Stamp = "yyyy-MM-ddTHH:mm:ss";
    List<Sample>[] dev = { new List<Sample>(), new List<Sample>(), new List<Sample>() };
    string path;

    public BatteryHistory(string path)
    {
        this.path = path;
        try
        {
            if (!File.Exists(path)) return;
            DateTime keepFrom = DateTime.Now.AddDays(-30);
            var kept = new List<string>();
            foreach (string line in File.ReadAllLines(path))
            {
                string[] f = line.Split(',');
                int d, pct; DateTime t;
                if (f.Length != 4 || !int.TryParse(f[0], out d) || d < 0 || d > 2 || !int.TryParse(f[2], out pct)) continue;
                if (!DateTime.TryParseExact(f[1], Stamp, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out t) || t < keepFrom) continue;
                var s = new Sample(); s.T = t; s.Pct = pct; s.Plugged = f[3] == "1";
                dev[d].Add(s); kept.Add(line);
            }
            File.WriteAllLines(path, kept.ToArray());   // drops anything older than a month
        }
        catch { }
    }

    public void Record(int d, int pct, bool plugged)
    {
        if (pct < 0 || pct > 100) return;
        List<Sample> list = dev[d];
        if (list.Count > 0 && list[list.Count - 1].Pct == pct && list[list.Count - 1].Plugged == plugged) return;
        var s = new Sample(); s.T = DateTime.Now; s.Pct = pct; s.Plugged = plugged;
        list.Add(s);
        try { File.AppendAllText(path, d + "," + s.T.ToString(Stamp) + "," + pct + "," + (plugged ? "1" : "0") + Environment.NewLine); } catch { }
    }

    // When the device's level or cable state last changed, as far as the file goes back; DateTime.MinValue if never.
    public DateTime LastSample(int d) { return dev[d].Count > 0 ? dev[d][dev[d].Count - 1].T : DateTime.MinValue; }
    public int LastLevel(int d) { return dev[d].Count > 0 ? dev[d][dev[d].Count - 1].Pct : -1; }

    // Percent lost per day on battery over the last two weeks, by the clock (so nights and time switched off count too).
    // 0 when there is too little to go on. Each stretch on battery counts from start to end, so a reading that wobbles
    // by a percent is not mistaken for drain. The first twenty minutes off the cable are left out: a level read while
    // charging runs high and settles afterwards.
    public double DrainPerDay(int d, bool pluggedNow)
    {
        DateTime now = DateTime.Now, cutoff = now.AddDays(-14), settle = DateTime.MinValue;
        double drop = 0, hours = 0;
        bool open = false, wasPlugged = false; int startPct = 0, lastPct = 0, held = -1; DateTime startT = now, lastT = now;
        foreach (Sample s in dev[d])
        {
            if (s.Plugged || (open && s.Pct >= lastPct + 3))   // on the cable, or it rose without our seeing a cable: the stretch ends
            {
                if (open && lastT > startT && startPct >= lastPct) { drop += startPct - lastPct; hours += (lastT - startT).TotalHours; }
                open = false; held = -1;
                if (s.Plugged) { wasPlugged = true; continue; }
            }
            if (wasPlugged) { settle = s.T.AddMinutes(20); wasPlugged = false; }
            if (s.T < cutoff) continue;
            if (s.T < settle) { held = s.Pct; continue; }
            if (!open) { open = true; startPct = held >= 0 ? held : s.Pct; startT = held >= 0 ? settle : s.T; held = -1; }
            lastPct = s.Pct; lastT = s.T;
        }
        if (!pluggedNow && !wasPlugged)   // still on battery: the current stretch runs up to now
        {
            if (!open && held >= 0 && now >= settle) { open = true; startPct = lastPct = held; startT = settle; }
            if (open) lastT = now;
        }
        if (open && lastT > startT && startPct >= lastPct) { drop += startPct - lastPct; hours += (lastT - startT).TotalHours; }
        return drop >= 2 && hours >= 8 ? drop / hours * 24 : 0;
    }
}

class Hub : Form
{
    // Run with --log to write a diagnostic log next to the exe.
    public static string LogPath;
    public static void Log(string msg)
    {
        if (LogPath == null) return;
        try { File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss.fff ") + msg + Environment.NewLine); } catch { }
    }

    const byte CMD = 0xAF, GET = 0x01, SELECT = 0x02, SETLOCK = 0x03, GETNAME = 0x04, LIGHT = 0x05, VIA_VERSION = 0x01;
    static readonly string NL = Environment.NewLine;
    const int ScanSeconds = 3;

    string configPath;
    Config cfg;
    NotifyIcon tray = new NotifyIcon();
    Overlay overlay = new Overlay();
    List<Link> links = new List<Link>();
    System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer();
    System.Windows.Forms.Timer rescan = new System.Windows.Forms.Timer();

    // Keyboard state as last reported (profile is 0-based; -1 = unknown)
    int kbProfile = -1, battery = -1; bool usbPower; DateTime lastStatus = DateTime.MinValue;
    // From status protocol version 3 (custom firmware v6): the firmware build, the battery voltage before the backlight correction, and the profile names as set in Keychron Launcher.
    // From version 4 (firmware v7): the most common actuation point of the active profile's keys (0.1 mm) and how many keys use rapid trigger.
    int kbActuation, kbRapidKeys, fwBuild, rawMillivolts; string[] kbDetail = new string[] { "", "", "" };  /* per profile, as last seen active */ string[] fwNames = new string[3]; DateTime namesAsked = DateTime.MinValue;
    int fwVersion, chargeState, millivolts, kbLockMask;   // from status protocol version 2 (custom firmware v5); chargeState 1 = charging, 2 = complete
    // The keyboard's firmware works its level out from the battery voltage alone (a straight line: 3.5 V = 20%, 4.1 V = 100%, and 100%
    // for anything above), and a charger pushes that voltage up: on the cable it read 4.02 V (89%) a moment after 3.91 V (74%) on battery.
    // While it charges, the level shown is worked out here from the voltage less that lift, which is measured afresh at each plug-in.
    // Working from the voltage also carries the estimate past the point where the firmware's own figure sticks at 100.
    // kbChargeOffset is the same idea in percentage points, for firmware too old to report the voltage.
    int kbLiftMv = 110, kbChargeOffset = 15, plugBase = -1, plugBaseMv = -1; DateTime plugAt = DateTime.MinValue;

    static int PercentFromMv(int mv)
    {
        if (mv > 4100) return 100;
        if (mv > 3500) return (mv - 3500) * 80 / 600 + 20;
        return mv > 3300 ? (mv - 3300) * 20 / 200 : 0;
    }

    int KbLevel
    {
        get
        {
            if (chargeState != 1 || !usbPower || onCable || battery < 0 || battery > 100) return battery;
            int est = fwVersion >= 2 && millivolts > 0 ? PercentFromMv(millivolts - kbLiftMv) : Math.Max(0, battery - kbChargeOffset);
            if (plugBase >= 0 && plugBase <= 100) est = Math.Max(est, plugBase);   // charging does not lower it below where it was when plugged in
            return Math.Min(est, battery);                                          // nor is the estimate ever above the raw reading
        }
    }
    bool paused, stockFirmware, onCable;DateTime firstLinkAt = DateTime.MinValue, lastLockSend = DateTime.MinValue;

    // Logitech mouse over HID++ 2.0 (through its receiver, or the mouse itself on a cable): battery, and onboard profile slot.
    // G HUB uses software ids 0x05 and 0x0A (seen on the wire); a different one keeps its feature lookups apart from ours.
    const byte HPP = 0x11, SW = 0x0D, SWP = 0x0E;   // SWP marks our lookup of the onboard-profiles feature (a lookup reply does not say which feature it was for)
    const byte SWM = 0x0A;                          // marks our reads of the mouse's stored slots
    const byte SWX = 0x0C, SWR = 0x0B;              // likewise for the report-rate features: extended (0x8061) and plain (0x8060)
    int mouseRateHz;                                // polling rate of the active slot, 0 = not known
    BatteryHistory history;
    List<Link> mice = new List<Link>();
    int mouseBattery = -1, mouseCharge, mouseWarn = 101;   // mouseCharge: 0 = on battery, 1/2 = charging, 3 = charged
    DateTime lastMouse = DateTime.MinValue, lastMousePoll = DateTime.MinValue, lastMouseSet = DateTime.MinValue;
    // SteelSeries Arctis Nova 7 Gen 2 headset, through its USB dongle. Status query B0 is answered with
    // B0 <?> <battery percent> <state: 0 = headset off (battery is then the last known), 1 = charging, 3 = on>. SteelSeries GG polls the same way, and we see its replies too.
    const string HeadsetId = "vid_1038&pid_227e";
    List<Link> headsets = new List<Link>();
    int hsBattery = -1, hsState = -1, hsWarn = 101; DateTime lastHs = DateTime.MinValue, lastHsPoll = DateTime.MinValue;
    DateTime lastHsOn = DateTime.MinValue;   // the last report that had the headset switched on

    int mouseSlot, mouseWant, mouseTries;   // active onboard slot as last reported (0 = unknown), the slot we want (0 = none), sends since it last matched

    // What we want. ruleMode is the mode the game list last asked for (-1 = none, -2 = ask again); curMode is the mode in effect
    // (-1 = unknown), which differs after a manual switch. desired is curMode's keyboard profile, 0-based (-1 = none).
    int ruleMode = -2, curMode = -1; string modeWhy = ""; DateTime startedAt = DateTime.Now;
    int desired = -1; string reason = ""; bool pendingApply; int retries; DateTime lastSend = DateTime.MinValue;
    int ticksSinceScan; bool started;

    public Hub()
    {
        configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.ini");
        history = new BatteryHistory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "battery-history.csv"));
        Reload();
        IntPtr unused = Handle;   // create the window so device-change broadcasts arrive
        unused = overlay.Handle;

        tray.Visible = true;
        tray.MouseUp += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Right) ShowFlyout(); };
        tray.MouseDoubleClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowWindow(0); };
        UpdateTray();

        rescan.Interval = 1500; rescan.Tick += delegate { rescan.Stop(); ScanLinks(); };
        tick.Interval = ScanSeconds * 1000; tick.Tick += delegate { Tick(); };
        ScanLinks();
        Tick();
        tick.Start();
    }

    protected override void SetVisibleCore(bool value) { base.SetVisibleCore(false); }

    void Reload() { cfg = Config.Load(configPath); ApplyNames(); if (curMode >= cfg.Modes.Count) curMode = -1; overlay.Corner = cfg.OverlayPosition; }

    // "actuation 0.8 mm  .  rapid trigger on 4 keys": what the active profile's keys use. Firmware v6 reported the profile-wide actuation point instead,
    // which Launcher leaves at its default while setting every key separately, so only v7's figures are shown.
    string TravelText()
    {
        if (fwVersion < 4 || kbActuation <= 0) return "";
        return "actuation " + (kbActuation / 10.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " mm" + (kbRapidKeys > 0 ? "  ·  rapid trigger on " + kbRapidKeys + (kbRapidKeys == 1 ? " key" : " keys") : "");
    }

    // The backlight a mode asks for (see Mode.Light). The keyboard refuses a change while one of its indicators is blinking (it blinks one
    // at every profile change), so the request is repeated every two seconds, a few times at most: each packet restarts the keyboard's
    // sleep countdown, and after its low-battery blink it can go on refusing for a long while.
    int lightWant = -1, lightTries; DateTime lastLightSend = DateTime.MinValue; Link kbLink;
    // The backlight as the keyboard last reported it: -1 unknown, 0 off, 1 on; brightness in percent. It is asked for when Switchboard
    // first hears from the keyboard and whenever the window is opened, and every reply to a change carries it. A change made with the
    // Fn keys in between is not noticed, and not asked after on a timer: each packet restarts the keyboard's sleep countdown.
    int lightOn = -1, lightPercent;

    void AskLight() { if (fwVersion >= 3 && kbLink != null && !kbLink.Dead) kbLink.Send(CMD, LIGHT, 0x00); }

    void SetLight(int light) { lightWant = light; lightTries = light >= 0 ? 5 : 0; SendLight(); }

    void SendLight()
    {
        if (lightTries <= 0 || lightWant < 0 || fwVersion < 3 || kbLink == null || kbLink.Dead) return;   // not yet possible: the timer comes back to it
        lightTries--; lastLightSend = DateTime.Now;
        Log("light " + (lightWant == 0 ? "off" : lightWant + "%"));
        // AF 05 <fields: 01 on/off, 10 brightness> <on> <effect> <hue> <saturation> <brightness>
        if (lightWant == 0) kbLink.Send(CMD, LIGHT, 0x01, 0x00);
        else kbLink.Send(CMD, LIGHT, 0x11, 0x01, 0x00, 0x00, 0x00, (byte)Math.Round(lightWant * 2.55));
    }

    void ApplyNames() { for (int i = 0; i < 3; i++) if (fwNames[i] != null) cfg.KbNames[i] = fwNames[i]; }

    string ModeTitle() { return curMode >= 0 ? cfg.Modes[curMode].Name : kbProfile >= 0 ? cfg.KbName(kbProfile + 1) : "?"; }

    // Puts a mode into effect. A device the mode does not name is left alone.
    void SetMode(int m, string why)
    {
        Mode md = cfg.Modes[m];
        curMode = m; modeWhy = why;
        Log("mode " + md.Name + " (" + why + ")");
        mouseWant = md.Mouse; mouseTries = 0; ApplyMouse();
        SetLight(md.Light);   // before the profile change, whose indicator would hold the light change up
        desired = md.Kb - 1;
        if (desired >= 0) { pendingApply = true; retries = 3; Apply(); }
        else { pendingApply = false; NoteMode(why); }
        UpdateTray();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0219 && m.WParam.ToInt32() == 0x0007) { rescan.Stop(); rescan.Start(); }   // WM_DEVICECHANGE / DBT_DEVNODES_CHANGED
        base.WndProc(ref m);
    }

    void ScanLinks()
    {
        ticksSinceScan = 0;
        links.RemoveAll(delegate(Link l) { if (l.Dead) { l.Close(); return true; } return false; });
        mice.RemoveAll(delegate(Link l) { if (l.Dead) { l.Close(); return true; } return false; });
        headsets.RemoveAll(delegate(Link l) { if (l.Dead) { l.Close(); return true; } return false; });
        foreach (string path in Native.HidPaths())
        {
            if (path.IndexOf(HeadsetId, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (headsets.Exists(delegate(Link l) { return string.Equals(l.Path, path, StringComparison.OrdinalIgnoreCase); })) continue;
                Link hs = Link.TryOpen(path, delegate(Link l, byte[] p) { try { BeginInvoke(new Action<Link, byte[]>(OnHeadsetPacket), l, p); } catch { } }, false, 0xFFC0, 0x01);
                if (hs != null) { headsets.Add(hs); Log("opened headset link " + path); lastHsPoll = DateTime.Now; hs.Send(0xB0); }
                continue;
            }
            if (path.IndexOf("vid_046d", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (mice.Exists(delegate(Link l) { return string.Equals(l.Path, path, StringComparison.OrdinalIgnoreCase); })) continue;
                Link mouse = Link.TryOpen(path, delegate(Link l, byte[] p) { try { BeginInvoke(new Action<Link, byte[]>(OnMousePacket), l, p); } catch { } }, true);
                if (mouse != null) { mice.Add(mouse); mouseTries = 0; Log("opened mouse link " + path); }
                continue;
            }
            if (path.IndexOf("vid_3434", StringComparison.OrdinalIgnoreCase) < 0) continue;
            if (links.Exists(delegate(Link l) { return string.Equals(l.Path, path, StringComparison.OrdinalIgnoreCase); })) continue;
            Link link = Link.TryOpen(path, delegate(Link l, byte[] p) { try { BeginInvoke(new Action<Link, byte[]>(OnPacket), l, p); } catch { } });
            if (link != null)
            {
                links.Add(link); Log("opened " + path);
                if (firstLinkAt == DateTime.MinValue) firstLinkAt = DateTime.Now;
                link.Send(CMD, GET);
                if (link.IsCable) Probe(link);
            }
        }
        // Plugging or unplugging the mouse's cable moves it between links, so ask them all again.
        lastMousePoll = DateTime.Now;
        foreach (Link l in mice) PollMouse(l);
        UpdateTray();
    }

    void PollMouse(Link l)
    {
        // Device 1 is the mouse behind the receiver, FF the mouse on a cable; ask both where a feature lives until one answers.
        if (l.Feat != 0) l.Send(HPP, l.Dev, l.Feat, 0x10 | SW);   // battery status
        else { l.Send(HPP, 0x01, 0x00, SW, 0x10, 0x04); l.Send(HPP, 0xFF, 0x00, SW, 0x10, 0x04); }      // unified battery (0x1004)
        if (l.ProfFeat != 0) l.Send(HPP, l.Dev, l.ProfFeat, 0x40 | SW);   // which onboard profile is active
        else { l.Send(HPP, 0x01, 0x00, SWP, 0x81, 0x00); l.Send(HPP, 0xFF, 0x00, SWP, 0x81, 0x00); }    // onboard profiles (0x8100)
        if (l.RateFeat != 0) AskRate(l);
        else if (l.Feat != 0) { l.Send(HPP, l.Dev, 0x00, SWX, 0x80, 0x61); l.Send(HPP, l.Dev, 0x00, SWR, 0x80, 0x60); }   // report rate: extended (0x8061), else plain (0x8060)
    }

    // Reads the polling rate in effect. It belongs to the onboard slot, so it is asked again whenever the slot changes.
    // What the mouse has stored in each onboard slot, read once when the mouse is found: 16 bytes at a time from its slot directory (sector 0)
    // and then from each slot that is switched on. Layout as seen on the PRO X3 Superstrike and checked against G HUB: byte 0 polling-rate
    // index, byte 2 the default DPI step, five-byte DPI steps from byte 4, and from byte 38 three bytes per main button (left, right):
    // actuation x 4, rapid-trigger sensitivity x 4 plus 1 when on, click haptics x 4.
    class MouseSlot { public bool Enabled, Known, Clicks; public int Hz, Dpi; public int[] Act = new int[2], Haptic = new int[2], Rapid = new int[2]; }   // Rapid: the rapid-trigger sensitivity, 0 = off
    MouseSlot[] slots = new MouseSlot[6];   // 1 to 5
    byte[][] slotRaw = new byte[6][];
    List<int> slotQueue = new List<int>();   // sector * 256 + offset still to read; the first is the one asked for
    Link slotLink; DateTime slotAsked = DateTime.MinValue;

    void ReadSlots(Link l)
    {
        slotLink = l; slotQueue.Clear(); slotQueue.Add(0); slotQueue.Add(16);
        for (int i = 1; i <= 5; i++) { slots[i] = new MouseSlot(); slotRaw[i] = new byte[48]; }
        AskSlot();
    }

    void AskSlot()
    {
        if (slotQueue.Count == 0 || slotLink == null) return;
        slotAsked = DateTime.Now;
        slotLink.Send(HPP, slotLink.Dev, slotLink.ProfFeat, 0x50 | SWM, 0x00, (byte)(slotQueue[0] >> 8), 0x00, (byte)slotQueue[0]);
    }

    void OnSlotData(byte[] p)
    {
        if (slotQueue.Count == 0 || p.Length < 20) return;
        int sector = slotQueue[0] >> 8, offset = slotQueue[0] & 0xFF;
        slotQueue.RemoveAt(0);
        if (sector == 0)
        {
            // Directory entries: <sector high> <sector low> <1 = switched on> FF, ended by FF FF.
            for (int i = 0; i < 4; i++)
            {
                int hi = p[4 + i * 4], lo = p[5 + i * 4];
                if (hi != 0 || lo < 1 || lo > 5) continue;
                slots[lo].Enabled = p[6 + i * 4] == 1;
                if (slots[lo].Enabled) { slotQueue.Add(lo << 8); slotQueue.Add(lo << 8 | 16); slotQueue.Add(lo << 8 | 32); }
            }
        }
        else
        {
            Array.Copy(p, 4, slotRaw[sector], offset, 16);
            if (offset == 32) ParseSlot(sector);
        }
        if (slotQueue.Count > 0) AskSlot(); else UpdateTray();
    }

    void ParseSlot(int n)
    {
        byte[] r = slotRaw[n]; MouseSlot s = slots[n];
        s.Hz = slotLink.RateExt ? (r[0] <= 6 ? 125 << r[0] : 0) : (r[0] >= 1 && r[0] <= 8 ? 1000 / r[0] : 0);
        int step = r[2] <= 4 ? r[2] : 0;
        s.Dpi = r[4 + step * 5] | r[5 + step * 5] << 8;
        if (s.Dpi == 0xFFFF) s.Dpi = 0;
        s.Clicks = true;
        for (int b = 0; b < 2; b++)
        {
            int act = r[38 + b * 3], rapid = r[39 + b * 3], haptic = r[40 + b * 3];
            if (act == 0 || act > 40 || act % 4 != 0 || rapid > 41 || haptic > 40 || haptic % 4 != 0) s.Clicks = false;   // not this layout: say nothing about clicks
            s.Act[b] = act / 4; s.Rapid[b] = (rapid & 1) != 0 ? rapid / 4 : 0; s.Haptic[b] = haptic / 4;
        }
        s.Known = true;
        Log("mouse slot " + n + ": " + SlotText(n, true));
    }

    // "Actuation 2 / 3  .  rapid trigger 1 / 0  .  haptics 2 / 2" (left / right button, rapid trigger 0 = off), or "Actuation 5  .  rapid trigger off  .  haptics 3".
    // "" when the slot's click settings are not known.
    string ClickText(int n)
    {
        MouseSlot s = n >= 1 && n <= 5 ? slots[n] : null;
        if (s == null || !s.Known || !s.Clicks) return "";
        // Buttons set independently show every value as a pair; buttons set alike show each value once.
        if (s.Act[0] != s.Act[1] || s.Rapid[0] != s.Rapid[1] || s.Haptic[0] != s.Haptic[1])
            return "Actuation " + s.Act[0] + " / " + s.Act[1] + "  ·  rapid trigger " + s.Rapid[0] + " / " + s.Rapid[1] + "  ·  haptics " + s.Haptic[0] + " / " + s.Haptic[1];
        return "Actuation " + s.Act[0] + "  ·  rapid trigger " + (s.Rapid[0] > 0 ? s.Rapid[0].ToString() : "off") + "  ·  haptics " + s.Haptic[0];
    }

    // "2000 Hz  .  1200 DPI", with the click settings after it when asked for.
    string SlotText(int n, bool clicks)
    {
        MouseSlot s = n >= 1 && n <= 5 ? slots[n] : null;
        if (s == null) return "";
        if (!s.Known) return slotQueue.Count == 0 && slotLink != null && !s.Enabled ? "Not in use on the mouse" : "";
        string t = (s.Hz > 0 ? s.Hz + " Hz" : "") + (s.Hz > 0 && s.Dpi > 0 ? "  ·  " : "") + (s.Dpi > 0 ? s.Dpi + " DPI" : "");
        string c = clicks ? ClickText(n) : "";
        return c.Length > 0 ? t + (t.Length > 0 ? "  ·  " : "") + "a" + c.Substring(1) : t;
    }

    void AskRate(Link l) { if (l.RateFeat != 0) l.Send(HPP, l.Dev, l.RateFeat, (byte)((l.RateExt ? 0x20 : 0x10) | (l.RateExt ? SWX : SWR))); }

    // Switches the mouse to the slot we want. After three sends that did not take (the mouse is asleep, or the slot is disabled)
    // it slows to one try every thirty seconds, so a mouse that was asleep when the mode changed still gets its slot when it wakes.
    void ApplyMouse()
    {
        double since = (DateTime.Now - lastMouseSet).TotalSeconds;
        if (mouseWant <= 0 || mouseSlot <= 0 || mouseSlot == mouseWant || since < (mouseTries >= 3 ? 30 : 2)) return;
        if (mouseTries < 3) mouseTries++;
        lastMouseSet = DateTime.Now;
        Log("mouse slot " + mouseSlot + " -> " + mouseWant);
        foreach (Link l in mice) if (l.ProfFeat != 0) l.Send(HPP, l.Dev, l.ProfFeat, 0x30 | SW, 0x00, (byte)mouseWant);
    }

    void OnMousePacket(Link l, byte[] p)
    {
        if (p.Length < 8 || p[0] != HPP) return;
        if (p[2] == 0x00 && p[3] == SW)   // reply to our feature lookup; index 0 = this device has no such feature
        {
            if (p[4] != 0 && l.Feat == 0) { l.Dev = p[1]; l.Feat = p[4]; Log("mouse battery feature at index " + p[4] + " on device " + p[1].ToString("X2")); PollMouse(l); }
            return;
        }
        if (p[2] == 0x00 && p[3] == SWP)
        {
            if (p[4] != 0 && l.ProfFeat == 0) { l.Dev = p[1]; l.ProfFeat = p[4]; mouseTries = 0; Log("mouse profile feature at index " + p[4] + " on device " + p[1].ToString("X2")); l.Send(HPP, l.Dev, l.ProfFeat, 0x40 | SW); ReadSlots(l); }
            return;
        }
        if (p[2] == 0x00 && (p[3] == SWX || p[3] == SWR))   // reply to a report-rate feature lookup; the extended feature wins if both exist
        {
            bool ext = p[3] == SWX;
            if (p[4] != 0 && p[1] == l.Dev && (l.RateFeat == 0 || (ext && !l.RateExt)))
            { l.RateFeat = p[4]; l.RateExt = ext; Log("mouse report-rate feature (" + (ext ? "8061" : "8060") + ") at index " + p[4]); AskRate(l); }
            return;
        }
        if (l.RateFeat != 0 && p[1] == l.Dev && p[2] == l.RateFeat)
        {
            // Extended: a rate index, 0 = 125 Hz doubling up to 6 = 8000 Hz. Plain: the report interval in milliseconds.
            int hz = 0;
            if (l.RateExt && p[3] == (0x20 | SWX) && p[4] <= 6) hz = 125 << p[4];
            else if (!l.RateExt && p[3] == (0x10 | SWR) && p[4] >= 1 && p[4] <= 8) hz = 1000 / p[4];
            if (hz > 0 && hz != mouseRateHz) { mouseRateHz = hz; Log("mouse report rate " + hz + " Hz"); UpdateTray(); }
            return;
        }
        if (l.ProfFeat != 0 && p[1] == l.Dev && p[2] == l.ProfFeat)
        {
            if (p[3] == (0x50 | SWM)) { if (l == slotLink) OnSlotData(p); return; }
            if ((p[3] & 0xF0) == 0x40)   // the active slot: 00 <slot>
            {
                if (slotQueue.Count > 0 && l == slotLink && (DateTime.Now - slotAsked).TotalSeconds > 3) AskSlot();   // a read went unanswered: ask again
                if (p[5] != mouseSlot) mouseRateHz = 0;   // the rate goes with the slot: unknown until read again
                mouseSlot = p[5]; lastMouse = DateTime.Now;
                if (mouseSlot == mouseWant) mouseTries = 0;
                Log("mouse on slot " + mouseSlot);
                AskRate(l);
                ApplyMouse(); UpdateTray();
            }
            else if (p[3] == (0x30 | SW) || p[3] == 0x00) l.Send(HPP, l.Dev, l.ProfFeat, 0x40 | SW);   // our switch was accepted, or the mouse reports a change: read the slot back
            return;
        }
        // A status reply (to us or to G HUB), or the mouse's own unprompted battery event: <percent> <level> <charging> <external power>
        if (l.Feat == 0 || p[1] != l.Dev || p[2] != l.Feat || ((p[3] & 0xF0) != 0x10 && p[3] != 0x00)) return;
        Log("mouse " + BitConverter.ToString(p, 0, 8));
        int chargeBefore = mouseCharge;
        mouseBattery = p[4]; mouseCharge = p[6]; lastMouse = DateTime.Now;
        if (cfg.ChargedNotice && (chargeBefore == 1 || chargeBefore == 2) && mouseCharge == 3 && !levelShown[1])
            NoteCharged("Mouse", 100, false);
        CheckChargeLevel(1, "Mouse", mouseCharge != 0, mouseCharge == 1 || mouseCharge == 2, mouseBattery);
        if (cfg.LowBattery.Count > 0)
        {
            if (mouseCharge != 0 || mouseBattery > cfg.LowBattery[0] + 5) mouseWarn = 101;
            else
            {
                int hit = 101;
                foreach (int t in cfg.LowBattery) if (mouseBattery <= t) hit = t;
                if (hit < mouseWarn) { mouseWarn = hit; NoteLow("Mouse", mouseBattery); }
            }
        }
        UpdateTray();
    }

    void OnHeadsetPacket(Link l, byte[] p)
    {
        if (p.Length < 4 || p[0] != 0xB0) return;
        lastHs = DateTime.Now;
        if (p[3] != 0) lastHsOn = DateTime.Now;   // state 0 is the dongle answering for a headset that is off
        if (p[2] == hsBattery && p[3] == hsState) return;   // GG's polling repeats the same report every few seconds
        Log("headset " + BitConverter.ToString(p, 0, 6));
        hsBattery = p[2]; hsState = p[3];
        CheckChargeLevel(2, "Headset", hsState == 1, hsState == 1, hsBattery);   // the headset has no "charged" state of its own that we know of
        if (cfg.LowBattery.Count > 0 && hsBattery <= 100)
        {
            if (hsState != 3 || hsBattery > cfg.LowBattery[0] + 5) { if (hsState != 0) hsWarn = 101; }   // switching the headset off does not re-arm the warning
            else
            {
                int hit = 101;
                foreach (int t in cfg.LowBattery) if (hsBattery <= t) hit = t;
                if (hit < hsWarn) { hsWarn = hit; NoteLow("Headset", hsBattery); }
            }
        }
        UpdateTray();
    }

    // Over USB, stock firmware answers the standard version query but not ours; that tells the two apart.
    void Probe(Link l) { l.ProbeAt = DateTime.Now; l.Send(VIA_VERSION); }

    void CheckProbes()
    {
        foreach (Link l in links)
        {
            if (l.ProbeAt == DateTime.MinValue || (DateTime.Now - l.ProbeAt).TotalSeconds < 3) continue;
            bool via = l.LastVia >= l.ProbeAt, ours = l.LastStatus >= l.ProbeAt;
            l.ProbeAt = DateTime.MinValue;
            if (via && !ours && !stockFirmware)
            {
                stockFirmware = true;
                Log("stock firmware detected on " + l.Path);
                NoteProblem("Keyboard is on stock firmware", "Profile switching and battery need the custom firmware flashed again");
            }
        }
    }

    void SendAll(params byte[] cmd) { Log("send " + BitConverter.ToString(cmd) + " to " + links.Count + " link(s)"); foreach (Link l in links) l.Send(cmd); lastSend = DateTime.Now; }

    void Tick()
    {
        CheckProbes();
        if (paused) { pendingApply = false; started = true; ApplyMouse(); KeepAlive(); UpdateTray(); return; }

        // Which listed game, if any, is running?
        int want = cfg.DefaultMode; string why = "";
        if (cfg.Games.Count > 0)
        {
            HashSet<string> running = Native.RunningExeNames();
            foreach (KeyValuePair<string, int> g in cfg.Games)
                if (running.Contains(g.Key)) { want = g.Value - 1; why = g.Key; break; }
        }

        if (want != ruleMode || why != reason)
        {
            bool idleStartup = !started && why.Length == 0;   // on startup with no game running, leave the devices as they are; the mode is read off the keyboard
            ruleMode = want; reason = why;
            Log("want mode index " + want + " reason '" + why + "' kb=" + kbProfile + " idleStartup=" + idleStartup);
            if (want < 0 || idleStartup) pendingApply = false;
            else SetMode(want, why.Length > 0 ? why : "No game running");
        }
        else if (pendingApply && retries > 0 && (DateTime.Now - lastSend).TotalSeconds >= 2) { retries--; Apply(); }
        if (lightTries > 0 && (DateTime.Now - lastLightSend).TotalSeconds >= 2) SendLight();
        started = true;
        // No keyboard to read the mode off (off, asleep or absent): go by the game list, so that the mouse is still set.
        if (curMode < 0 && ruleMode >= 0 && lastStatus == DateTime.MinValue && (DateTime.Now - startedAt).TotalSeconds >= 10)
        {
            curMode = ruleMode; modeWhy = reason.Length > 0 ? reason : "No game running";
            mouseWant = cfg.Modes[curMode].Mouse; mouseTries = 0;
            Log("mode " + cfg.Modes[curMode].Name + " (no keyboard)");
        }
        ApplyMouse();
        KeepAlive();
        UpdateTray();
    }

    void KeepAlive()
    {
        // Any command from the PC restarts the keyboard's sleep timer, so this keeps it awake while a listed game runs.
        if (!paused && reason.Length > 0 && cfg.KeepAwakeMinutes > 0 && links.Count > 0 && (DateTime.Now - lastSend).TotalMinutes >= cfg.KeepAwakeMinutes) SendAll(CMD, GET);

        // On a cable the keyboard does not report on its own, so ask it now and then (USB only; no radio traffic).
        if ((DateTime.Now - lastStatus).TotalMinutes >= 5 && (DateTime.Now - lastCablePoll).TotalMinutes >= 5)
        {
            lastCablePoll = DateTime.Now;
            foreach (Link l in links) if (l.IsCable) { l.Send(CMD, GET); Probe(l); }
        }

        // The mouse reports changes on its own; this finds it after it was off or asleep, and refreshes a reading older than five minutes.
        if (mice.Count > 0 && (DateTime.Now - lastMousePoll).TotalSeconds >= 60)
        {
            lastMousePoll = DateTime.Now;
            foreach (Link l in mice) if (l.Feat == 0 || (DateTime.Now - lastMouse).TotalMinutes >= 5) PollMouse(l);
        }

        // With SteelSeries GG running and the headset on, GG's polling keeps the reading fresh. GG stops polling when the headset
        // is off, and may not be running at all, so otherwise ask the dongle ourselves (USB only; it answers for a switched-off headset).
        if (headsets.Count > 0 && (DateTime.Now - lastHs).TotalSeconds >= 20 && (DateTime.Now - lastHsPoll).TotalSeconds >= 20)
        {
            lastHsPoll = DateTime.Now;
            foreach (Link l in headsets) l.Send(0xB0);
        }

        if (links.Exists(delegate(Link l) { return l.Dead; }) || mice.Exists(delegate(Link l) { return l.Dead; }) || headsets.Exists(delegate(Link l) { return l.Dead; }) || (links.Count == 0 && ++ticksSinceScan >= 10)) ScanLinks();
    }

    void Apply()
    {
        if (desired < 0) { pendingApply = false; return; }
        if (kbProfile == desired) { Confirmed(); return; }
        SendAll(CMD, SELECT, (byte)desired);
    }

    void Confirmed()
    {
        bool announce = pendingApply;
        pendingApply = false;
        if (announce) NoteMode(modeWhy);
    }

    void OnPacket(Link from, byte[] p)
    {
        if (p.Length >= 3 && p[0] == VIA_VERSION && p[1] == 0x00) { from.LastVia = DateTime.Now; return; }   // standard version reply

        // AF <81|82|83> <result> <version> <battery> <flags> <profile> <count> <transport> [<charge> <mV lo> <mV hi> <lock mask>]
        if (p.Length < 13 || p[0] != CMD || (p[1] & 0x80) == 0) return;
        if (p[1] == (GETNAME | 0x80))   // AF 84 <result> <index> <name, 28 bytes, zero padded>; Launcher stores it as 16-bit characters, high byte first
        {
            if (p.Length < 32 || p[2] != 0 || p[3] >= 3) return;
            int len = 0; while (len < 28 && (p[4 + len] != 0 || p[5 + len] != 0)) len += 2;
            string name = System.Text.Encoding.BigEndianUnicode.GetString(p, 4, len).Trim();
            if (name.Length > 0 && name != fwNames[p[3]]) { Log("profile " + (p[3] + 1) + " is named " + name); fwNames[p[3]] = name; ApplyNames(); UpdateTray(); }
            return;
        }
        if (p[1] == (LIGHT | 0x80))   // AF 85 <result> <on> <effect> <hue> <saturation> <brightness> ...: result 1 = refused for now
        {
            Log("light reply " + (p[2] == 0 ? "ok" : "refused") + ", on " + p[3] + ", brightness " + p[7]);
            if (p[2] == 0) lightTries = 0;
            // A refusal means an indicator has the light on for a moment: what it reports then is not the setting.
            if (p[2] == 0 && p.Length >= 8) { lightOn = p[3] != 0 ? 1 : 0; lightPercent = (int)Math.Round(p[7] / 2.55); UpdateTray(); }
            return;
        }
        if (p[1] > 0x83 && p[1] != 0x86 && p[1] != 0x87) return;   // not a status packet
        Log("recv " + BitConverter.ToString(p, 0, 13));
        int before = kbProfile, chargeBefore = chargeState, batteryBefore = battery, mvBefore = millivolts; bool powerBefore = usbPower;
        usbPower = (p[5] & 1) != 0; kbProfile = p[6]; lastStatus = from.LastStatus = DateTime.Now;
        // In cable mode the keyboard does not measure its battery, so keep the last wireless reading instead.
        onCable = p[8] == 1;
        if (!onCable) battery = p[4];
        else if (battery < 0) battery = history.LastLevel(0);   // started while in cable mode: go by the last level on record
        fwVersion = p[3]; stockFirmware = false; kbLink = from;
        if (fwVersion >= 2)
        {
            chargeState = p[9]; millivolts = p[10] | (p[11] << 8); kbLockMask = p[12];
            if (fwVersion >= 3 && p.Length >= 22)
            {
                if (fwVersion >= 4) { kbActuation = p[13]; kbRapidKeys = p[14]; if (kbProfile >= 0 && kbProfile < 3) kbDetail[kbProfile] = TravelText(); } fwBuild = p[17]; rawMillivolts = p[18] | (p[19] << 8);
                Log("raw " + rawMillivolts + " mV, corrected " + millivolts + " mV");
                // Names only change in Keychron Launcher, so they are asked for once and again at each profile change. Not on a timer:
                // every packet the keyboard receives restarts its sleep countdown.
                if (namesAsked == DateTime.MinValue) from.Send(CMD, LIGHT, 0x00);   // the backlight, once
                if (namesAsked == DateTime.MinValue || before != kbProfile)
                {
                    namesAsked = DateTime.Now;
                    for (byte i = 0; i < 3; i++) from.Send(CMD, GETNAME, i);   // only over the link the keyboard just answered on
                }
            }
            // The keyboard keeps the lock choice in memory only, so send it again whenever it differs (e.g. after a restart).
            if (kbLockMask != cfg.WinLockMask && (DateTime.Now - lastLockSend).TotalSeconds >= 2) SendLock();
            if (cfg.ChargedNotice && chargeBefore == 1 && chargeState == 2 && !levelShown[0])
                NoteCharged("Keyboard", 100, false);
        }
        else chargeState = usbPower ? 1 : 0;
        // Plugging in shows how far the charger lifts the reading: the same battery, read just before and in the first minute and a half after.
        if (!powerBefore && usbPower) { plugAt = DateTime.Now; plugBase = batteryBefore; plugBaseMv = mvBefore; }
        if (powerBefore && !usbPower) { plugBase = -1; plugBaseMv = -1; }
        if (usbPower && chargeState == 1 && !onCable && plugBase >= 0 && (DateTime.Now - plugAt).TotalSeconds <= 90)
        {
            bool first = (DateTime.Now - plugAt).TotalSeconds < 3;   // the first reading replaces the last plug-in's figure; later ones only raise it
            int lift = plugBaseMv > 0 && millivolts > 0 ? millivolts - plugBaseMv : 0, jump = battery < 100 ? battery - plugBase : 0;
            if (lift > 0 && lift <= 300 && (lift > kbLiftMv || first)) kbLiftMv = lift;
            if (jump > 0 && jump <= 30 && (jump > kbChargeOffset || first)) kbChargeOffset = jump;
        }
        // No battery reading in cable mode: the notice above covers that. Without a voltage to go by, a reading of 100 while still charging
        // is as high as the estimate goes, so it counts as the level being reached.
        bool byVoltage = fwVersion >= 2 && millivolts > 0;
        CheckChargeLevel(0, "Keyboard", usbPower, chargeState == 1 && !onCable, !byVoltage && battery >= 100 && cfg.ChargedLevel < 100 ? Math.Max(KbLevel, cfg.ChargedLevel) : KbLevel);

        if (pendingApply)
        {
            if (kbProfile == desired) Confirmed();
            else if ((DateTime.Now - lastSend).TotalSeconds >= 1) SendAll(CMD, SELECT, (byte)desired);   // e.g. keyboard just woke up
        }
        else
        {
            // The keyboard is on a profile the current mode does not use: Fn+P+Z/X/C on the keyboard, or it was that way
            // when we started. Move to the first mode that uses that profile, so that the mouse follows.
            if (curMode < 0 || (cfg.Modes[curMode].Kb > 0 && cfg.Modes[curMode].Kb != kbProfile + 1))
            {
                int m = cfg.ModeForKeyboard(kbProfile + 1);
                if (m != curMode)
                {
                    curMode = m;
                    if (m >= 0) { modeWhy = "Follows the keyboard"; mouseWant = cfg.Modes[m].Mouse; mouseTries = 0; Log("mode " + cfg.Modes[m].Name + " (follows keyboard)"); ApplyMouse(); SetLight(cfg.Modes[m].Light); }
                }
            }
            if (before >= 0 && kbProfile != before && kbProfile < 3)
            {
                Log("manual switch to index " + kbProfile);
                NoteMode(p[1] == 0x81 ? "Switched on the keyboard" : "Switched manually");
            }
        }
        CheckBattery();
        if (fwVersion < 2) CheckCharged();
        UpdateTray();
    }

    void CheckBattery()
    {
        if (battery < 0 || battery > 100 || cfg.LowBattery.Count == 0) return;
        if (usbPower || battery > cfg.LowBattery[0] + 5) { shownWarn = 101; return; }
        int hit = 101;
        foreach (int t in cfg.LowBattery) if (battery <= t) hit = t;   // list is highest first, so this ends on the lowest threshold reached
        if (hit < shownWarn)
        {
            shownWarn = hit;
            NoteLow("Keyboard", battery);
        }
    }
    int shownWarn = 101;

    void SendLock() { lastLockSend = DateTime.Now; SendAll(CMD, SETLOCK, (byte)cfg.WinLockMask); }

    DateTime lastCablePoll = DateTime.MinValue, fullSince = DateTime.MinValue; bool chargedShown;
    void CheckCharged()
    {
        if (!usbPower) { fullSince = DateTime.MinValue; chargedShown = false; return; }
        if (battery < 100) { fullSince = DateTime.MinValue; return; }
        if (fullSince == DateTime.MinValue) fullSince = DateTime.Now;
        if (cfg.ChargedNotice && !chargedShown && !levelShown[0] && (DateTime.Now - fullSince).TotalMinutes >= 10)
        {
            chargedShown = true;
            NoteCharged("Keyboard", 100, false);
        }
    }

    // One notice per time on the cable (0 = keyboard, 1 = mouse, 2 = headset), when a charging device climbs to charged_level.
    // It must have been seen below the level first, so plugging in a device that is already above it says nothing.
    // Once shown, the device's own "finished charging" notices are skipped until it is unplugged.
    bool[] levelShown = new bool[3], belowLevel = new bool[3];
    void CheckChargeLevel(int dev, string name, bool plugged, bool charging, int percent)
    {
        if (!plugged) { levelShown[dev] = belowLevel[dev] = false; return; }
        if (!charging || percent < 0 || percent > 100) return;
        if (percent < cfg.ChargedLevel) { belowLevel[dev] = true; return; }
        if (!cfg.ChargedNotice || levelShown[dev] || !belowLevel[dev]) return;
        levelShown[dev] = true;
        NoteCharged(name, percent, true);
    }

    void UpdateTray()
    {
        // Battery history for the time-left estimate. A headset that is off only repeats its last level, so it is left out.
        if (lastStatus != DateTime.MinValue) history.Record(0, battery, usbPower);
        history.Record(1, mouseBattery, mouseCharge != 0);
        if (hsState > 0) history.Record(2, hsBattery, hsState == 1);
        bool stale = lastStatus == DateTime.MinValue || (DateTime.Now - lastStatus).TotalMinutes > 7;
        string text;
        if (links.Count == 0) text = "K10 HE: receiver not found";
        else if (stockFirmware) text = "K10 HE: stock firmware" + NL + "Custom firmware needed";
        else if (lastStatus == DateTime.MinValue)
            text = (DateTime.Now - firstLinkAt).TotalSeconds < 10 ? "K10 HE: waiting for keyboard" : "K10 HE: no reply" + NL + "Off, asleep or on stock firmware";
        else
        {
            string charge = chargeState == 2 ? "charged" : chargeState == 1 ? "charging" : "";
            text = "Mode: " + ModeTitle() + NL + "Keyboard: "
                 + (onCable ? (charge.Length > 0 ? charge : "on cable") + " (cable mode)" : (KbLevel != battery ? "about " : "") + KbLevel + "%" + (charge.Length > 0 ? " (" + charge + ")" : "")) + ", " + cfg.KbName(kbProfile + 1);
            if (pendingApply) text += NL + "Switching mode";
            else if (paused) text += NL + "Auto-switch paused";
            else if (stale) text += NL + "Keyboard asleep";
        }
        if (!text.StartsWith("Mode: ") && curMode >= 0) text = "Mode: " + ModeTitle() + NL + text;   // keyboard missing, mouse still follows the mode
        bool mouseSeen = mouseBattery >= 0 && mouseBattery <= 100;
        bool mouseStale = (DateTime.Now - lastMouse).TotalMinutes > 11;
        if (mouseSeen)
            text += NL + "Mouse: " + mouseBattery + "%" + (mouseCharge == 3 ? " (charged)" : mouseCharge != 0 ? " (charging)" : mouseStale ? " (asleep or off)" : "") + (mouseSlot > 0 ? ", Slot " + mouseSlot : "");
        bool ring = headsets.Count > 0 && hsState >= 0;   // with a headset there are three batteries: draw them as a ring in thirds
        bool hsOff = hsState == 0, hsKnown = hsBattery >= 0 && hsBattery <= 100;
        if (ring)
            text += NL + "Headset: " + (!hsKnown ? (hsOff ? "off" : "?") : hsBattery + "%" + (hsOff ? " (off)" : hsState == 1 ? " (charging)" : ""));
        SetTrayText(text);
        iRing = ring; iMouseSeen = mouseSeen; iMouseStale = mouseStale; iHsOff = hsOff; iStale = stale;
        DrawIcon();
        if ((window != null && !window.IsDisposed) || (flyout != null && !flyout.IsDisposed))   // the open window and tray panel follow the tray icon
        {
            HubStatus now = BuildStatus();
            if (window != null && !window.IsDisposed) window.SetStatus(now);
            if (flyout != null && !flyout.IsDisposed) flyout.SetStatus(now);
        }
    }

    // What the icon last showed, so the pulse timer can redraw it without rebuilding the tooltip.
    bool iRing, iMouseSeen, iMouseStale, iHsOff, iStale;
    System.Windows.Forms.Timer pulse; int pulseStart;

    void DrawIcon()
    {
        bool ring = iRing, mouseSeen = iMouseSeen, mouseStale = iMouseStale, hsOff = iHsOff, stale = iStale;
        bool kbCharging = chargeState == 1, mouseCharging = mouseCharge == 1 || mouseCharge == 2, hsCharging = hsState == 1;
        bool anyCharging = ring ? kbCharging || mouseCharging || hsCharging : mouseSeen && (kbCharging || mouseCharging);
        // A charging cap fades between full and 30% brightness, starting at full, so it never vanishes; about 6 redraws a second.
        int capAlpha = 255;
        if (anyCharging && cfg.ChargePulseSeconds > 0)
        {
            if (pulse == null) { pulse = new System.Windows.Forms.Timer(); pulse.Interval = 160; pulse.Tick += delegate { DrawIcon(); }; }
            if (!pulse.Enabled) { pulseStart = Environment.TickCount; pulse.Start(); }
            double phase = (Environment.TickCount - pulseStart) / (cfg.ChargePulseSeconds * 1000.0) * 2 * Math.PI;
            capAlpha = (int)(255 * (0.3 + 0.7 * (0.5 + 0.5 * Math.Cos(phase))));
        }
        else if (pulse != null) pulse.Stop();

        using (var bmp = new Bitmap(32, 32))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using (var bg = new SolidBrush(Color.FromArgb(32, 34, 40)))
                {
                    if (ring) g.FillEllipse(bg, 0, 0, 32, 32);   // a round badge, so the ring has no square corners around it
                    else g.FillRectangle(bg, 0, 0, 32, 32);
                }
                string digit = curMode >= 0 ? (curMode + 1).ToString() : "?";
                using (var f = new Font("Segoe UI", 17f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var fg = new SolidBrush(stale ? Color.FromArgb(140, 140, 150) : Color.White))
                {
                    SizeF sz = g.MeasureString(digit, f);
                    if (!mouseSeen && !ring) g.DrawString(digit, f, fg, (32 - sz.Width) / 2f, 1f);
                    else using (var big = new Font("Segoe UI", ring ? 17f : 21f, FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        sz = g.MeasureString(digit, big);
                        g.DrawString(digit, big, fg, (32 - sz.Width) / 2f, (32 - sz.Height) / 2f);
                    }
                }
                g.SmoothingMode = SmoothingMode.None;   // crisp edges for the straight gauges
                if (ring)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    // Headset over the top, filling left to right; keyboard lower left and mouse lower right, both filling upwards from the bottom.
                    DrawArcGauge(g, 218f, 1, hsBattery, hsCharging, capAlpha, hsOff && hsBattery > 20);   // off: the last known level, greyed unless it is low (a reminder to charge it)
                    DrawArcGauge(g, 98f, 1, KbLevel, kbCharging, capAlpha, false);
                    DrawArcGauge(g, 82f, -1, mouseSeen ? mouseBattery : -1, mouseCharging, capAlpha, mouseStale && mouseCharge == 0 && mouseBattery > 20);   // asleep: greyed unless low (a reminder to charge it)
                }
                else if (mouseSeen)
                {
                    // Keyboard on the left, mouse on the right, as they sit on the desk. A white cap on the level marks charging.
                    DrawGauge(g, new Rectangle(0, 2, 6, 28), true, KbLevel, kbCharging, capAlpha, false);
                    DrawGauge(g, new Rectangle(26, 2, 6, 28), true, mouseBattery, mouseCharging, capAlpha, mouseStale && mouseCharge == 0 && mouseBattery > 20);   // asleep: greyed unless low (a reminder to charge it)
                }
                else DrawGauge(g, new Rectangle(3, 25, 26, 4), false, KbLevel, false, 255, false);
            }
            IntPtr h = bmp.GetHicon();
            Icon old = tray.Icon;
            tray.Icon = (Icon)Icon.FromHandle(h).Clone();
            Native.DestroyIcon(h);
            if (old != null) old.Dispose();
        }
    }

    // top at the given strength (0-255) over under, as one opaque colour.
    internal static Color Fade(Color top, Color under, int alpha)
    {
        return Color.FromArgb((top.R * alpha + under.R * (255 - alpha)) / 255, (top.G * alpha + under.G * (255 - alpha)) / 255, (top.B * alpha + under.B * (255 - alpha)) / 255);
    }

    internal static Color LevelColor(int percent, bool dim)
    {
        return dim ? Color.FromArgb(140, 140, 150)
             : percent <= 10 ? Color.FromArgb(230, 70, 60) : percent <= 20 ? Color.FromArgb(235, 180, 50) : Color.FromArgb(90, 200, 110);
    }

    // One third of a ring around the mode digit. start is where the fill begins, in degrees clockwise from 3 o'clock;
    // dir is +1 to fill clockwise, -1 anticlockwise. A percent outside 0-100 leaves the track empty (device off or unknown).
    static void DrawArcGauge(Graphics g, float start, int dir, int percent, bool charging, int capAlpha, bool dim)
    {
        const float Thick = 4f, Span = 104f, Cap = 16f, Inset = 2f + Thick / 2;   // 120 degrees less a gap at each end; 2 px clear of the badge edge
        var r = new RectangleF(Inset, Inset, 32 - 2 * Inset, 32 - 2 * Inset);
        using (var track = new Pen(Color.FromArgb(84, 86, 96), Thick)) g.DrawArc(track, r, start, dir * Span);
        if (percent < 0 || percent > 100) return;
        float sweep = Math.Max(10f, Span * percent / 100f);
        using (var pen = new Pen(LevelColor(percent, dim), Thick)) g.DrawArc(pen, r, start, dir * sweep);
        // The cap starts a little inside the level, so no dark hairline shows where the two arcs meet.
        // Drawn as one solid colour (white faded towards what lies under the cap), so the part that overlaps the level does not show brighter.
        if (charging) using (var cap = new Pen(Fade(Color.White, sweep > Span - Cap ? LevelColor(percent, dim) : Color.FromArgb(84, 86, 96), capAlpha), Thick)) g.DrawArc(cap, r, start + dir * (Math.Min(sweep, Span - Cap) - 2f), dir * (Cap + 2f));
    }

    static void DrawGauge(Graphics g, Rectangle r, bool vertical, int percent, bool charging, int capAlpha, bool dim)
    {
        using (var track = new SolidBrush(Color.FromArgb(70, 72, 80))) g.FillRectangle(track, r);
        if (percent < 0 || percent > 100) return;
        using (var bar = new SolidBrush(LevelColor(percent, dim)))
        {
            if (vertical)
            {
                int h = Math.Max(2, r.Height * percent / 100);
                g.FillRectangle(bar, r.X, r.Bottom - h, r.Width, h);
                // Charging: a white cap on top of the level (inside it when the gauge is full). Brightness reads at 16 px where a hue change does not.
                if (charging) using (var cap = new SolidBrush(Color.FromArgb(capAlpha, Color.White))) g.FillRectangle(cap, r.X, Math.Max(r.Y, r.Bottom - h - 4), r.Width, 4);
            }
            else g.FillRectangle(bar, r.X, r.Y, Math.Max(2, r.Width * percent / 100), r.Height);
        }
    }

    // NotifyIcon.Text refuses more than 63 characters although Windows shows up to 127; setting the field directly gets the rest.
    void SetTrayText(string text)
    {
        if (text.Length <= 63) { tray.Text = text; return; }
        if (text.Length > 127) text = text.Substring(0, 127);
        try
        {
            BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
            typeof(NotifyIcon).GetField("text", hidden).SetValue(tray, text);
            if ((bool)typeof(NotifyIcon).GetField("added", hidden).GetValue(tray))
                typeof(NotifyIcon).GetMethod("UpdateIcon", hidden).Invoke(tray, new object[] { true });
        }
        catch { tray.Text = text.Substring(0, 63); }
    }

    // ---- on-screen notes (the app's only notifications) ----

    string lastGame = "";   // the game that last set the mode, so the note can name it when it closes

    // A mode switch: what the mode set on each device, with a reason only when the switch was not made by hand.
    void NoteMode(string why)
    {
        var n = new Note(); n.IsMode = true; n.Seconds = cfg.OverlaySeconds; n.Title = ModeTitle();
        if (cfg.Games.Exists(delegate(KeyValuePair<string, int> g) { return string.Equals(g.Key, why, StringComparison.OrdinalIgnoreCase); })) { n.Reason = why + " started"; lastGame = why; }
        else if (why == "No game running") { if (lastGame.Length > 0) n.Reason = lastGame + " closed"; lastGame = ""; }
        else if (why == "Switched on the keyboard") n.Reason = "switched on the keyboard";
        if (curMode >= 0 && curMode < cfg.Modes.Count)
        {
            Mode md = cfg.Modes[curMode]; var parts = new List<string>();
            if (md.Kb > 0) parts.Add("Keyboard " + cfg.KbName(md.Kb));
            if (md.Mouse > 0) parts.Add("Mouse Slot " + md.Mouse);
            n.Detail = string.Join("  ·  ", parts.ToArray());
        }
        else n.Detail = "No mode uses this keyboard profile";
        overlay.Post(n);
    }

    void NoteLow(string device, int percent)
    {
        var n = new Note(); n.Title = device + " battery low"; n.Detail = percent <= 10 ? "Plug it in now" : "Plug it in soon"; n.Percent = percent;
        overlay.Post(n);
    }

    // toLevel: it reached the "charged at" level the user set, as opposed to the device reporting that charging has finished.
    void NoteCharged(string device, int percent, bool toLevel)
    {
        var n = new Note(); n.Title = device + (toLevel ? " charged to " + percent + "%" : " charged"); n.Detail = "You can unplug the cable"; n.Percent = percent;
        overlay.Post(n);
    }

    void NoteProblem(string title, string detail)
    {
        var n = new Note(); n.Title = title; n.Detail = detail; n.Problem = true; n.Seconds = 10;
        overlay.Post(n);
    }

    // ---- tray panel ----

    // Right-click on the tray icon: a small panel with each device's battery, the modes and the auto-switch toggle. Everything else is in the window.
    Flyout flyout; DateTime flyoutClosed = DateTime.MinValue;
    void ShowFlyout()
    {
        if (flyout != null && !flyout.IsDisposed) { flyout.Close(); return; }
        if ((DateTime.Now - flyoutClosed).TotalMilliseconds < 250) return;   // this click already closed it, by taking the focus away
        flyout = new Flyout(MakeActions(), BuildStatus());
        flyout.FormClosed += delegate { flyoutClosed = DateTime.Now; };
        flyout.PlaceNear(Cursor.Position);
        flyout.Show();
        flyout.Activate();
    }

    void TogglePause() { paused = !paused; if (!paused) ruleMode = -2; Tick(); }

    HubActions MakeActions()
    {
        var a = new HubActions();
        a.ConfigPath = configPath;
        a.Cfg = delegate { return cfg; };
        a.OpenWindow = delegate(int page) { ShowWindow(page); };
        a.Exit = delegate { tray.Visible = false; Application.Exit(); };
        a.SetMode = delegate(int m) { if (m >= 0 && m < cfg.Modes.Count) SetMode(m, "Switched manually"); };
        a.TogglePause = delegate { TogglePause(); };
        a.SetGame = delegate(string exe, int mode) { SetGame(exe, mode); };
        a.RunningPrograms = delegate
        {
            var list = new List<string>();
            foreach (string exe in Native.WindowedExeNames()) if (Array.IndexOf(NotGames, exe.ToLowerInvariant()) < 0) list.Add(exe);
            return list;
        };
        a.CanLock = delegate { return fwVersion >= 2; };
        a.CanLight = delegate { return fwVersion >= 3; };
        a.PreviewLight = delegate(int light) { SetLight(light); };
        a.KbDetail = delegate(int kb) { return kb >= 1 && kb <= 3 ? kbDetail[kb - 1] : ""; };
        a.MouseDetail = delegate(int slot) { return SlotText(slot, true); };
        // False only once the mouse has said the slot is switched off; until its slots have been read, every slot counts as usable.
        a.SlotInUse = delegate(int slot) { return !(slotLink != null && slotQueue.Count == 0 && slot >= 1 && slot <= 5 && slots[slot] != null && !slots[slot].Enabled); };
        a.NameFromKeyboard = delegate(int i) { return fwNames[i] != null; };
        a.GetAutoStart = delegate { return AutoStart; };
        a.SetAutoStart = delegate(bool on) { AutoStart = on; };
        a.SettingsSaved = delegate { Reload(); ruleMode = -2; if (fwVersion >= 2) SendLock(); Tick(); };
        return a;
    }

    // ---- main window ----

    MainWindow window;
    void ShowWindow(int page)
    {
        AskLight();
        if (window != null && !window.IsDisposed) { window.WindowState = FormWindowState.Normal; window.ShowPage(page); window.Activate(); return; }
        window = new MainWindow(MakeActions(), BuildStatus(), page);
        window.Show();
        window.Activate();
    }

    // How long the charge should last at the drain seen over the last two weeks, with that drain.
    string TimeLeft(int dev, int percent, bool plugged)
    {
        if (plugged) return "On the cable";
        double perDay = history.DrainPerDay(dev, plugged);
        if (perDay <= 0) return "Not enough history yet";
        double days = percent / perDay;
        return "About " + (days >= 2 ? Math.Round(days) + " days" : Math.Max(1, Math.Round(days * 24)) + " h") + "  ·  " + perDay.ToString(perDay < 10 ? "0.#" : "0", System.Globalization.CultureInfo.InvariantCulture) + "% a day";
    }

    static string Ago(DateTime t)
    {
        if (t == DateTime.MinValue) return "never";
        double s = (DateTime.Now - t).TotalSeconds;
        return s < 60 ? "just now" : s < 3600 ? (int)(s / 60) + " min ago" : s < 172800 ? (int)(s / 3600) + " h ago" : (int)(s / 86400) + " days ago";
    }

    // Everything the window and the tray menu show, from the same readings as the tray icon.
    HubStatus BuildStatus()
    {
        var s = new HubStatus();
        s.CurMode = curMode; s.ModeTitle = ModeTitle(); s.Paused = paused; s.PulseSeconds = cfg.ChargePulseSeconds;
        bool byGame = cfg.Games.Exists(delegate(KeyValuePair<string, int> g) { return string.Equals(g.Key, modeWhy, StringComparison.OrdinalIgnoreCase); });
        // Only a reason worth reading: a game holding the mode. "Follows the keyboard" and the like add nothing, and the window says when switching is paused.
        s.Why = curMode >= 0 && byGame ? modeWhy + " is running" : "";
        s.ModeNames = cfg.Modes.ConvertAll(delegate(Mode m) { return m.Name; }).ToArray();

        var kb = new DeviceInfo(); kb.Title = "Keyboard"; kb.Sub = "Keychron K10 HE" + (fwBuild > 0 && !stockFirmware ? "  ·  custom v" + fwBuild : "");
        if (links.Count == 0) { kb.State = "Not found"; kb.Add("Connection", "Receiver or cable not found"); }
        else if (stockFirmware) { kb.State = "Stock firmware"; kb.StateKind = 3; kb.Add("Firmware", "Stock. Custom firmware is needed."); }
        else if (lastStatus == DateTime.MinValue) { kb.State = "No reply"; kb.Add("Connection", "Off, asleep or on stock firmware"); }
        else
        {
            bool asleep = (DateTime.Now - lastStatus).TotalMinutes > 7, hasLevel = battery >= 0 && battery <= 100;
            kb.Percent = hasLevel ? KbLevel : -1; kb.Charging = chargeState == 1;
            kb.Short = kbProfile >= 0 ? cfg.KbName(kbProfile + 1) : "";
            if (chargeState == 1) { kb.State = "Charging"; kb.StateKind = 2; }
            else if (chargeState == 2) { kb.State = "Charged"; kb.StateKind = 1; }
            else if (asleep) { kb.State = "Asleep"; kb.Grey = battery > 20; }
            else { kb.State = "Connected"; kb.StateKind = 1; }
            // In cable mode the keyboard does not measure its battery; the level is the last wireless reading.
            if (hasLevel && KbLevel != battery) kb.Add("Battery", "About " + KbLevel + "%  ·  reads " + battery + "% on the cable");
            else kb.Add("Battery", (hasLevel ? battery + "%" : "Unknown") + (onCable ? (hasLevel ? " before the cable" : "") + "  ·  cable mode" : "  ·  " + (usbPower ? "on the cable" : "on battery")
                + (fwVersion >= 2 && millivolts > 0 ? "  ·  " + (millivolts / 1000.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " V" : "")));
            bool locked = fwVersion >= 2 && kbProfile >= 0 && (kbLockMask >> kbProfile & 1) != 0;
            string keys = TravelText(), left = hasLevel ? TimeLeft(0, battery, usbPower) : "";
            kb.Add("Profile", cfg.KbName(kbProfile + 1) + (locked ? "  ·  Windows key locked" : ""));
            if (keys.Length > 0) kb.Add("Keys", "A" + keys.Substring(1));
            if (lightOn >= 0) kb.Add("Backlight", lightOn == 1 ? "On  ·  " + lightPercent + "%" : "Off");
            // A card holds five lines. With both of the above showing there is room for one more: the time left once there is one to give,
            // and until then when the keyboard last reported.
            bool room = kb.Lines.Count < 4, noEstimate = left.Length == 0 || left.StartsWith("Not enough");
            if (hasLevel && (room || !noEstimate)) kb.Add("Time left", left);
            if (room || noEstimate) kb.Add("Last report", Ago(lastStatus));
        }

        var ms = new DeviceInfo(); ms.Title = "Mouse"; ms.Sub = "Logitech PRO X3 Superstrike";
        if (mouseBattery < 0 || mouseBattery > 100)
        {
            ms.Present = mice.Count > 0; ms.State = ms.Present ? "No reply" : "Not found";
            ms.Add("Connection", ms.Present ? "Waiting for the mouse (asleep or off?)" : "Receiver or cable not found");
        }
        else
        {
            bool asleep = (DateTime.Now - lastMouse).TotalMinutes > 11;
            ms.Percent = mouseBattery; ms.Charging = mouseCharge == 1 || mouseCharge == 2;
            ms.Short = mouseSlot > 0 ? "Slot " + mouseSlot : "";
            if (mouseCharge == 3) { ms.State = "Charged"; ms.StateKind = 1; }
            else if (ms.Charging) { ms.State = "Charging"; ms.StateKind = 2; }
            else if (asleep) { ms.State = "Asleep or off"; ms.Grey = mouseBattery > 20; }
            else { ms.State = "Connected"; ms.StateKind = 1; }
            ms.Add("Battery", mouseBattery + "%  ·  " + (mouseCharge == 3 ? "full, on the cable" : ms.Charging ? "charging" : "on battery"));
            MouseSlot cur = mouseSlot >= 1 && mouseSlot <= 5 ? slots[mouseSlot] : null;
            ms.Add("Onboard slot", (mouseSlot > 0 ? "Slot " + mouseSlot : "Unknown") + (mouseRateHz > 0 ? "  ·  " + mouseRateHz + " Hz" : "") + (cur != null && cur.Known && cur.Dpi > 0 ? "  ·  " + cur.Dpi + " DPI" : ""));
            string clicks = ClickText(mouseSlot);
            if (clicks.Length > 0) ms.Add("Clicks", clicks);
            ms.Add("Time left", TimeLeft(1, mouseBattery, mouseCharge != 0));
            ms.Add("Last report", Ago(lastMouse));
        }

        var hs = new DeviceInfo(); hs.Title = "Headset"; hs.Sub = "SteelSeries Arctis Nova 7 Gen 2";
        if (headsets.Count == 0) { hs.Present = false; hs.State = "Not found"; hs.Add("Connection", "USB dongle not found"); }
        else if (hsState < 0) { hs.State = "No reply"; hs.Add("Connection", "Dongle found, waiting for a report"); }
        else
        {
            bool hasLevel = hsBattery >= 0 && hsBattery <= 100, off = hsState == 0;
            hs.Percent = hasLevel ? hsBattery : -1; hs.Charging = hsState == 1;
            if (off) { hs.State = "Off"; hs.Grey = hsBattery > 20; }
            else if (hsState == 1) { hs.State = "Charging"; hs.StateKind = 2; }
            else if (hsState == 3) { hs.State = "Connected"; hs.StateKind = 1; }
            else hs.State = "State " + hsState;
            hs.Add("Battery", !hasLevel ? "Unknown" : hsBattery + "%  ·  " + (off ? "when last on" : hsState == 1 ? "charging" : "on battery"));
            if (hasLevel) hs.Add("Time left", TimeLeft(2, hsBattery, hsState == 1));
            // The dongle answers for a headset that is switched off, so the time of its last reply says nothing about the headset itself.
            if (!off) hs.Add("Last report", Ago(lastHs));
            else
            {
                DateTime on = lastHsOn != DateTime.MinValue ? lastHsOn : history.LastSample(2);
                if (on != DateTime.MinValue) hs.Add("Last on", Ago(on));
            }
        }
        s.Devices = new DeviceInfo[] { kb, ms, hs };
        return s;
    }

    // Windows' own windowed programs, left out of the "Add running program" list.
    static readonly string[] NotGames = { "switchboard.exe", "k10tray.exe", "explorer.exe", "applicationframehost.exe", "textinputhost.exe", "systemsettings.exe", "shellexperiencehost.exe", "startmenuexperiencehost.exe", "searchhost.exe", "lockapp.exe" };

    // profile is a mode number (1 = first mode): adds or changes the rule for exe; 0 removes it. Saved to config.ini straight away.
    void SetGame(string exe, int profile)
    {
        Reload();   // pick up any hand edits before rewriting the games list
        int at = cfg.Games.FindIndex(delegate(KeyValuePair<string, int> g) { return string.Equals(g.Key, exe, StringComparison.OrdinalIgnoreCase); });
        if (at >= 0) cfg.Games.RemoveAt(at);
        cfg.LostGames.RemoveAll(delegate(KeyValuePair<string, string> g) { return string.Equals(g.Key, exe, StringComparison.OrdinalIgnoreCase); });   // given a mode or removed: no longer lost
        if (profile >= 1 && profile <= cfg.Modes.Count) cfg.Games.Insert(at >= 0 ? at : cfg.Games.Count, new KeyValuePair<string, int>(exe, profile));
        cfg.SaveGames(configPath);
        ruleMode = -2; Tick();
        if (window != null && !window.IsDisposed) window.ConfigChanged(false);
    }

    const string RunKey =@"Software\Microsoft\Windows\CurrentVersion\Run";
    bool AutoStart
    {
        get { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("Switchboard") != null; }
        set
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (k == null) return;
                if (value) k.SetValue("Switchboard", "\"" + Application.ExecutablePath + "\""); else k.DeleteValue("Switchboard", false);
            }
        }
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        bool created;
        using (var mutex = new Mutex(true, "Switchboard.SingleInstance", out created))
        {
            if (!created) return;
            if (Array.IndexOf(args, "--log") >= 0) Hub.LogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Switchboard.log");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);   // buttons and labels draw their text with GDI: far cleaner on the dark window than the GDI+ default
            ToolStripManager.Renderer = new DarkMenuRenderer();
            Application.Run(new Hub());
        }
    }
}
