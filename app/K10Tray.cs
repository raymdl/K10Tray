// K10Tray: tray tool for a Keychron K10 HE running the custom "host status" firmware.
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

// A named pair of settings switched together: keyboard HE profile 1-3 and mouse onboard slot 1-5. 0 = leave that device alone.
class Mode { public string Name; public int Kb, Mouse; }

class Config
{
    public int DefaultMode = -1;                         // index into Modes; -1 = leave the devices alone when no game runs
    public double OverlaySeconds = 2.5;
    public double KeepAwakeMinutes = 20;                 // 0 = off
    public bool ChargedNotice = true;
    public int WinLockMask = 0;                          // bit n = lock the Windows key while keyboard profile n+1 is active
    public List<Mode> Modes = new List<Mode>();
    public string[] KbNames = new string[] { "Profile 1", "Profile 2", "Profile 3" };   // the keyboard's own profiles, as named in Keychron Launcher
    public List<int> LowBattery = new List<int>();
    public List<KeyValuePair<string, int>> Games = new List<KeyValuePair<string, int>>();   // program name, mode number (1 = first mode)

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
@"# K10Tray settings. Save the file, then choose 'Reload settings' from the tray icon.

# Mode to return to when no listed game is running: a name from [modes] below.
# Leave empty to leave the keyboard and mouse as they are.
default = Desktop

# Battery percentages that trigger a low-battery notification (while not charging).
low_battery = 20, 10

# How long the on-screen note stays visible after a switch, in seconds. 0 turns it off.
overlay_seconds = 2.5

# While a listed game is running, stop the keyboard from going to sleep by sending it
# a small message this often, in minutes (it sleeps after the Auto-Sleep Timeout set in Keychron Launcher). 0 turns this off.
keep_awake_minutes = 20

# Notify when the battery has read full for ten minutes on the cable (on or off).
# The reading is approximate while charging.
charged_notice = on

# Keyboard profiles (1, 2, 3) on which the Windows key is disabled, separated by commas. Leave empty for none.
# Also settable from the tray icon. Needs custom firmware v5 or later.
win_lock =

# Names of the keyboard's three profiles, as shown in the tray. Use the names from Keychron Launcher.
name1 = Profile 1
name2 = Profile 2
name3 = Profile 3

[modes]
# One line per mode:  name = keyboard <profile 1-3>, mouse <onboard slot 1-5>
# A mode sets both devices together. Leave a device out to leave it alone.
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
        var lines = new List<string>(File.Exists(path) ? File.ReadAllLines(path) : Template.Replace("\r", "").Split('\n'));
        var kept = new List<string>();
        bool inGames = false, sawGames = false;
        int insertAt = -1;
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.StartsWith("["))
            {
                if (inGames && insertAt < 0) insertAt = kept.Count;
                inGames = line.ToLowerInvariant().StartsWith("[games");
                if (inGames) sawGames = true;
            }
            else if (inGames && line.Length > 0 && line[0] != '#' && line[0] != ';') continue;   // old game line
            kept.Add(raw);
        }
        if (!sawGames) { kept.Add(""); kept.Add("[games]"); }
        if (insertAt < 0)
        {
            insertAt = kept.Count;
            while (insertAt > 0 && kept[insertAt - 1].Trim().Length == 0) insertAt--;   // before trailing blank lines
        }
        var gameLines = new List<string>();
        foreach (KeyValuePair<string, int> g in Games) gameLines.Add(g.Key + " = " + Modes[g.Value - 1].Name);
        kept.InsertRange(insertAt, gameLines);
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
            if (at >= 0) c.Games.Add(new KeyValuePair<string, int>(g.Key, at + 1));
        }
        return c;
    }
}

// Click-through, never-focused note in the bottom-right corner.
class Overlay : Form
{
    string title = "", detail = "";
    System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    DateTime hideAt;

    public Overlay()
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
        Size = new Size(280, 64); BackColor = Color.FromArgb(24, 24, 28); DoubleBuffered = true;
        timer.Interval = 40;
        timer.Tick += delegate
        {
            double left = (hideAt - DateTime.Now).TotalSeconds;
            if (left <= 0) { timer.Stop(); Hide(); }
            else Opacity = Math.Min(0.92, left / 0.4 * 0.92);
        };
    }

    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams
    {
        get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x20 | 0x08000000 | 0x80 | 0x8; return cp; }  // layered, transparent, noactivate, toolwindow, topmost
    }

    public void Flash(string title, string detail, double seconds)
    {
        if (seconds <= 0) return;
        this.title = title; this.detail = detail;
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        Location = new Point(wa.Right - Width - 16, wa.Bottom - Height - 16);
        using (var gp = new GraphicsPath())
        {
            int r = 14; var b = new Rectangle(0, 0, Width, Height);
            gp.AddArc(b.X, b.Y, r, r, 180, 90); gp.AddArc(b.Right - r, b.Y, r, r, 270, 90);
            gp.AddArc(b.Right - r, b.Bottom - r, r, r, 0, 90); gp.AddArc(b.X, b.Bottom - r, r, r, 90, 90); gp.CloseFigure();
            Region = new Region(gp);
        }
        Opacity = 0.92; hideAt = DateTime.Now.AddSeconds(seconds);
        if (!Visible) Show();
        Invalidate(); timer.Start();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using (var f1 = new Font("Segoe UI", 12f, FontStyle.Bold)) using (var f2 = new Font("Segoe UI", 9f))
        using (var dim = new SolidBrush(Color.FromArgb(170, 170, 180)))
        {
            e.Graphics.DrawString(title, f1, Brushes.White, 16, 10);
            e.Graphics.DrawString(detail, f2, dim, 17, 36);
        }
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

    const byte CMD = 0xAF, GET = 0x01, SELECT = 0x02, SETLOCK = 0x03, VIA_VERSION = 0x01;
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
    int fwVersion, chargeState, millivolts, kbLockMask;   // from status protocol version 2 (custom firmware v5); chargeState 1 = charging, 2 = complete
    bool paused, stockFirmware, onCable;DateTime firstLinkAt = DateTime.MinValue, lastLockSend = DateTime.MinValue;

    // Logitech mouse over HID++ 2.0 (through its receiver, or the mouse itself on a cable): battery, and onboard profile slot.
    // G HUB uses software ids 0x05 and 0x0A (seen on the wire); a different one keeps its feature lookups apart from ours.
    const byte HPP = 0x11, SW = 0x0D, SWP = 0x0E;   // SWP marks our lookup of the onboard-profiles feature (a lookup reply does not say which feature it was for)
    List<Link> mice = new List<Link>();
    int mouseBattery = -1, mouseCharge, mouseWarn = 101;   // mouseCharge: 0 = on battery, 1/2 = charging, 3 = charged
    DateTime lastMouse = DateTime.MinValue, lastMousePoll = DateTime.MinValue, lastMouseSet = DateTime.MinValue;
    // SteelSeries Arctis Nova 7 Gen 2 headset, through its USB dongle. Status query B0 is answered with
    // B0 <?> <battery percent> <state: 0 = headset off (battery is then the last known), 1 = charging, 3 = on>. SteelSeries GG polls the same way, and we see its replies too.
    const string HeadsetId = "vid_1038&pid_227e";
    List<Link> headsets = new List<Link>();
    int hsBattery = -1, hsState = -1, hsWarn = 101; DateTime lastHs = DateTime.MinValue, lastHsPoll = DateTime.MinValue;

    int mouseSlot, mouseWant, mouseTries;   // active onboard slot as last reported (0 = unknown), the slot we want (0 = none), sends since it last matched

    // What we want. ruleMode is the mode the game list last asked for (-1 = none, -2 = ask again); curMode is the mode in effect
    // (-1 = unknown), which differs after a manual switch. desired is curMode's keyboard profile, 0-based (-1 = none).
    int ruleMode = -2, curMode = -1; string modeWhy = ""; DateTime startedAt = DateTime.Now;
    int desired = -1; string reason = ""; bool pendingApply; int retries; DateTime lastSend = DateTime.MinValue;
    int ticksSinceScan; bool started;

    public Hub()
    {
        configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.ini");
        Reload();
        IntPtr unused = Handle;   // create the window so device-change broadcasts arrive
        unused = overlay.Handle;

        tray.Visible = true;
        tray.ContextMenuStrip = new ContextMenuStrip();
        tray.ContextMenuStrip.Opening += delegate { BuildMenu(); };
        UpdateTray();

        rescan.Interval = 1500; rescan.Tick += delegate { rescan.Stop(); ScanLinks(); };
        tick.Interval = ScanSeconds * 1000; tick.Tick += delegate { Tick(); };
        ScanLinks();
        Tick();
        tick.Start();
    }

    protected override void SetVisibleCore(bool value) { base.SetVisibleCore(false); }

    void Reload() { cfg = Config.Load(configPath); if (curMode >= cfg.Modes.Count) curMode = -1; }

    string ModeTitle() { return curMode >= 0 ? cfg.Modes[curMode].Name : kbProfile >= 0 ? cfg.KbName(kbProfile + 1) : "?"; }

    // Puts a mode into effect. A device the mode does not name is left alone.
    void SetMode(int m, string why)
    {
        Mode md = cfg.Modes[m];
        curMode = m; modeWhy = why;
        Log("mode " + md.Name + " (" + why + ")");
        mouseWant = md.Mouse; mouseTries = 0; ApplyMouse();
        desired = md.Kb - 1;
        if (desired >= 0) { pendingApply = true; retries = 3; Apply(); }
        else { pendingApply = false; overlay.Flash(md.Name, why, cfg.OverlaySeconds); }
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
    }

    // Switches the mouse to the slot we want. Gives up after three sends that did not take (e.g. the slot is disabled),
    // until the wanted slot changes or the mouse reconnects.
    void ApplyMouse()
    {
        if (mouseWant <= 0 || mouseSlot <= 0 || mouseSlot == mouseWant || mouseTries >= 3 || (DateTime.Now - lastMouseSet).TotalSeconds < 2) return;
        mouseTries++; lastMouseSet = DateTime.Now;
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
            if (p[4] != 0 && l.ProfFeat == 0) { l.Dev = p[1]; l.ProfFeat = p[4]; mouseTries = 0; Log("mouse profile feature at index " + p[4] + " on device " + p[1].ToString("X2")); l.Send(HPP, l.Dev, l.ProfFeat, 0x40 | SW); }
            return;
        }
        if (l.ProfFeat != 0 && p[1] == l.Dev && p[2] == l.ProfFeat)
        {
            if ((p[3] & 0xF0) == 0x40)   // the active slot: 00 <slot>
            {
                mouseSlot = p[5]; lastMouse = DateTime.Now;
                if (mouseSlot == mouseWant) mouseTries = 0;
                Log("mouse on slot " + mouseSlot);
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
        if (cfg.ChargedNotice && (chargeBefore == 1 || chargeBefore == 2) && mouseCharge == 3)
            tray.ShowBalloonTip(8000, "Mouse charged", "The mouse has finished charging. You can unplug the cable.", ToolTipIcon.Info);
        if (cfg.LowBattery.Count > 0)
        {
            if (mouseCharge != 0 || mouseBattery > cfg.LowBattery[0] + 5) mouseWarn = 101;
            else
            {
                int hit = 101;
                foreach (int t in cfg.LowBattery) if (mouseBattery <= t) hit = t;
                if (hit < mouseWarn) { mouseWarn = hit; tray.ShowBalloonTip(8000, "Mouse battery low", "Mouse battery is at " + mouseBattery + "%.", ToolTipIcon.Warning); }
            }
        }
        UpdateTray();
    }

    void OnHeadsetPacket(Link l, byte[] p)
    {
        if (p.Length < 4 || p[0] != 0xB0) return;
        lastHs = DateTime.Now;
        if (p[2] == hsBattery && p[3] == hsState) return;   // GG's polling repeats the same report every few seconds
        Log("headset " + BitConverter.ToString(p, 0, 6));
        hsBattery = p[2]; hsState = p[3];
        if (cfg.LowBattery.Count > 0 && hsBattery <= 100)
        {
            if (hsState != 3 || hsBattery > cfg.LowBattery[0] + 5) { if (hsState != 0) hsWarn = 101; }   // switching the headset off does not re-arm the warning
            else
            {
                int hit = 101;
                foreach (int t in cfg.LowBattery) if (hsBattery <= t) hit = t;
                if (hit < hsWarn) { hsWarn = hit; tray.ShowBalloonTip(8000, "Headset battery low", "Headset battery is at " + hsBattery + "%.", ToolTipIcon.Warning); }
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
                tray.ShowBalloonTip(10000, "Keyboard is on stock firmware", "The K10 HE is not answering K10Tray's commands, so profile switching and battery display are unavailable until the custom firmware is flashed again.", ToolTipIcon.Warning);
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
        if (announce) overlay.Flash(ModeTitle(), modeWhy, cfg.OverlaySeconds);
    }

    void OnPacket(Link from, byte[] p)
    {
        if (p.Length >= 3 && p[0] == VIA_VERSION && p[1] == 0x00) { from.LastVia = DateTime.Now; return; }   // standard version reply

        // AF <81|82|83> <result> <version> <battery> <flags> <profile> <count> <transport> [<charge> <mV lo> <mV hi> <lock mask>]
        if (p.Length < 13 || p[0] != CMD || (p[1] & 0x80) == 0) return;
        Log("recv " + BitConverter.ToString(p, 0, 13));
        int before = kbProfile, chargeBefore = chargeState;
        usbPower = (p[5] & 1) != 0; kbProfile = p[6]; lastStatus = from.LastStatus = DateTime.Now;
        // In cable mode the keyboard does not measure its battery, so keep the last wireless reading instead.
        onCable = p[8] == 1;
        if (!onCable) battery = p[4];
        fwVersion = p[3]; stockFirmware = false;
        if (fwVersion >= 2)
        {
            chargeState = p[9]; millivolts = p[10] | (p[11] << 8); kbLockMask = p[12];
            // The keyboard keeps the lock choice in memory only, so send it again whenever it differs (e.g. after a restart).
            if (kbLockMask != cfg.WinLockMask && (DateTime.Now - lastLockSend).TotalSeconds >= 2) SendLock();
            if (cfg.ChargedNotice && chargeBefore == 1 && chargeState == 2)
                tray.ShowBalloonTip(8000, "Keyboard charged", "The K10 HE has finished charging. You can unplug the cable.", ToolTipIcon.Info);
        }
        else chargeState = usbPower ? 1 : 0;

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
                    if (m >= 0) { modeWhy = "Follows the keyboard"; mouseWant = cfg.Modes[m].Mouse; mouseTries = 0; Log("mode " + cfg.Modes[m].Name + " (follows keyboard)"); ApplyMouse(); }
                }
            }
            if (before >= 0 && kbProfile != before && kbProfile < 3)
            {
                Log("manual switch to index " + kbProfile);
                overlay.Flash(ModeTitle(), p[1] == 0x81 ? "Switched on the keyboard" : "Switched manually", cfg.OverlaySeconds);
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
            tray.ShowBalloonTip(8000, "Keyboard battery low", "K10 HE battery is at " + battery + "%.", ToolTipIcon.Warning);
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
        if (cfg.ChargedNotice && !chargedShown && (DateTime.Now - fullSince).TotalMinutes >= 10)
        {
            chargedShown = true;
            tray.ShowBalloonTip(8000, "Keyboard charged", "K10 HE battery reads full. You can unplug the cable.", ToolTipIcon.Info);
        }
    }

    void UpdateTray()
    {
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
                 + (onCable ? (charge.Length > 0 ? charge : "on cable") + " (cable mode)" : battery + "%" + (charge.Length > 0 ? " (" + charge + ")" : "")) + ", " + cfg.KbName(kbProfile + 1);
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
                    DrawArcGauge(g, 218f, 1, hsBattery, hsState == 1, hsOff && hsBattery > 20);   // off: the last known level, greyed unless it is low (a reminder to charge it)
                    DrawArcGauge(g, 98f, 1, battery, chargeState == 1, false);
                    DrawArcGauge(g, 82f, -1, mouseSeen ? mouseBattery : -1, mouseCharge == 1 || mouseCharge == 2, mouseStale && mouseCharge == 0 && mouseBattery > 20);   // asleep: greyed unless low (a reminder to charge it)
                }
                else if (mouseSeen)
                {
                    // Keyboard on the left, mouse on the right, as they sit on the desk. A white cap on the level marks charging.
                    DrawGauge(g, new Rectangle(0, 2, 6, 28), true, battery, chargeState == 1, false);
                    DrawGauge(g, new Rectangle(26, 2, 6, 28), true, mouseBattery, mouseCharge == 1 || mouseCharge == 2, mouseStale && mouseCharge == 0 && mouseBattery > 20);   // asleep: greyed unless low (a reminder to charge it)
                }
                else DrawGauge(g, new Rectangle(3, 25, 26, 4), false, battery, false, false);
            }
            IntPtr h = bmp.GetHicon();
            Icon old = tray.Icon;
            tray.Icon = (Icon)Icon.FromHandle(h).Clone();
            Native.DestroyIcon(h);
            if (old != null) old.Dispose();
        }
    }

    static Color LevelColor(int percent, bool dim)
    {
        return dim ? Color.FromArgb(140, 140, 150)
             : percent <= 10 ? Color.FromArgb(230, 70, 60) : percent <= 20 ? Color.FromArgb(235, 180, 50) : Color.FromArgb(90, 200, 110);
    }

    // One third of a ring around the mode digit. start is where the fill begins, in degrees clockwise from 3 o'clock;
    // dir is +1 to fill clockwise, -1 anticlockwise. A percent outside 0-100 leaves the track empty (device off or unknown).
    static void DrawArcGauge(Graphics g, float start, int dir, int percent, bool charging, bool dim)
    {
        const float Thick = 4f, Span = 104f, Cap = 16f, Inset = 2f + Thick / 2;   // 120 degrees less a gap at each end; 2 px clear of the badge edge
        var r = new RectangleF(Inset, Inset, 32 - 2 * Inset, 32 - 2 * Inset);
        using (var track = new Pen(Color.FromArgb(84, 86, 96), Thick)) g.DrawArc(track, r, start, dir * Span);
        if (percent < 0 || percent > 100) return;
        float sweep = Math.Max(10f, Span * percent / 100f);
        using (var pen = new Pen(LevelColor(percent, dim), Thick)) g.DrawArc(pen, r, start, dir * sweep);
        if (charging) using (var cap = new Pen(Color.White, Thick)) g.DrawArc(cap, r, start + dir * Math.Min(sweep, Span - Cap), dir * Cap);
    }

    static void DrawGauge(Graphics g, Rectangle r, bool vertical, int percent, bool charging, bool dim)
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
                if (charging) g.FillRectangle(Brushes.White, r.X, Math.Max(r.Y, r.Bottom - h - 4), r.Width, 4);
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

    void BuildMenu()
    {
        ContextMenuStrip m = tray.ContextMenuStrip;
        m.Items.Clear();
        foreach (string line in tray.Text.Split(new string[] { NL }, StringSplitOptions.RemoveEmptyEntries))   // one row per line keeps the menu narrow
        {
            var head = new ToolStripMenuItem(line); head.Enabled = false; m.Items.Add(head);
        }
        m.Items.Add(new ToolStripSeparator());
        for (int i = 0; i < cfg.Modes.Count; i++)
        {
            int idx = i;
            var it = new ToolStripMenuItem(cfg.Modes[i].Name); it.Checked = curMode == i;
            it.Click += delegate { if (idx < cfg.Modes.Count) SetMode(idx, "Switched manually"); };
            m.Items.Add(it);
        }
        m.Items.Add(new ToolStripSeparator());

        // Games: change or remove existing rules, or add one for a program that is running now.
        var games = new ToolStripMenuItem("Games");
        foreach (KeyValuePair<string, int> g in cfg.Games)
        {
            string name = g.Key;
            var item = new ToolStripMenuItem(name + "  →  " + cfg.Modes[g.Value - 1].Name);
            AddProfileChoices(item, name, g.Value);
            item.DropDownItems.Add(new ToolStripSeparator());
            item.DropDownItems.Add("Remove", null, delegate { SetGame(name, 0); });
            games.DropDownItems.Add(item);
        }
        if (cfg.Games.Count > 0) games.DropDownItems.Add(new ToolStripSeparator());
        var add = new ToolStripMenuItem("Add running program");
        foreach (string exe in Native.WindowedExeNames())
        {
            if (Array.IndexOf(NotGames, exe.ToLowerInvariant()) >= 0) continue;
            if (cfg.Games.Exists(delegate(KeyValuePair<string, int> g) { return string.Equals(g.Key, exe, StringComparison.OrdinalIgnoreCase); })) continue;
            var item = new ToolStripMenuItem(exe);
            AddProfileChoices(item, exe, 0);
            add.DropDownItems.Add(item);
        }
        if (add.DropDownItems.Count == 0) { var none = new ToolStripMenuItem("(no other programs running)"); none.Enabled = false; add.DropDownItems.Add(none); }
        games.DropDownItems.Add(add);

        // Pick the mode first, then the .exe from disk; the program does not need to be running.
        var browse = new ToolStripMenuItem("Add program from disk");
        for (int i = 1; i <= cfg.Modes.Count; i++)
        {
            int profile = i; string modeName = cfg.Modes[i - 1].Name;
            browse.DropDownItems.Add(modeName + "...", null, delegate
            {
                using (var dlg = new OpenFileDialog())
                {
                    dlg.Title = "Choose the game's .exe (" + modeName + ")";
                    dlg.Filter = "Programs (*.exe)|*.exe";
                    if (dlg.ShowDialog() == DialogResult.OK) SetGame(Path.GetFileName(dlg.FileName), profile);
                }
            });
        }
        games.DropDownItems.Add(browse);
        m.Items.Add(games);

        var pause = new ToolStripMenuItem("Pause automatic switching"); pause.Checked = paused;
        pause.Click += delegate { paused = !paused; if (!paused) ruleMode = -2; Tick(); };
        m.Items.Add(pause);

        var lockMenu = new ToolStripMenuItem("Lock Windows key on");
        if (fwVersion >= 2)
        {
            for (int i = 0; i < 3; i++)
            {
                int bit = 1 << i;
                var it = new ToolStripMenuItem(cfg.KbName(i + 1)); it.Checked = (cfg.WinLockMask & bit) != 0;
                it.Click += delegate
                {
                    Reload();
                    cfg.WinLockMask ^= bit;
                    var on = new List<string>();
                    for (int k = 0; k < 3; k++) if ((cfg.WinLockMask & (1 << k)) != 0) on.Add((k + 1).ToString());
                    Config.SaveSetting(configPath, "win_lock", string.Join(", ", on.ToArray()));
                    SendLock();
                };
                lockMenu.DropDownItems.Add(it);
            }
        }
        else { var need = new ToolStripMenuItem("(needs custom firmware v5 or later)"); need.Enabled = false; lockMenu.DropDownItems.Add(need); }
        m.Items.Add(lockMenu);
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Edit settings", null, delegate { System.Diagnostics.Process.Start("notepad.exe", "\"" + configPath + "\""); });
        m.Items.Add("Reload settings", null, delegate { Reload(); ruleMode = -2; Tick(); });
        var auto = new ToolStripMenuItem("Start with Windows"); auto.Checked = AutoStart;
        auto.Click += delegate { AutoStart = !AutoStart; };
        m.Items.Add(auto);
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Exit", null, delegate { tray.Visible = false; Application.Exit(); });
    }

    // Windows' own windowed programs, left out of the "Add running program" list.
    static readonly string[] NotGames = { "k10tray.exe", "explorer.exe", "applicationframehost.exe", "textinputhost.exe", "systemsettings.exe", "shellexperiencehost.exe", "startmenuexperiencehost.exe", "searchhost.exe", "lockapp.exe" };

    void AddProfileChoices(ToolStripMenuItem parent, string exe, int current)
    {
        for (int i = 1; i <= cfg.Modes.Count; i++)
        {
            int profile = i;
            var choice = new ToolStripMenuItem(cfg.Modes[i - 1].Name); choice.Checked = current == i;
            choice.Click += delegate { SetGame(exe, profile); };
            parent.DropDownItems.Add(choice);
        }
    }

    // profile is a mode number (1 = first mode): adds or changes the rule for exe; 0 removes it. Saved to config.ini straight away.
    void SetGame(string exe, int profile)
    {
        Reload();   // pick up any hand edits before rewriting the games list
        int at = cfg.Games.FindIndex(delegate(KeyValuePair<string, int> g) { return string.Equals(g.Key, exe, StringComparison.OrdinalIgnoreCase); });
        if (at >= 0) cfg.Games.RemoveAt(at);
        if (profile >= 1 && profile <= cfg.Modes.Count) cfg.Games.Insert(at >= 0 ? at : cfg.Games.Count, new KeyValuePair<string, int>(exe, profile));
        cfg.SaveGames(configPath);
        ruleMode = -2; Tick();
    }

    const string RunKey =@"Software\Microsoft\Windows\CurrentVersion\Run";
    bool AutoStart
    {
        get { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("K10Tray") != null; }
        set
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (k == null) return;
                if (value) k.SetValue("K10Tray", "\"" + Application.ExecutablePath + "\""); else k.DeleteValue("K10Tray", false);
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
        using (var mutex = new Mutex(true, "K10Tray.SingleInstance", out created))
        {
            if (!created) return;
            if (Array.IndexOf(args, "--log") >= 0) Hub.LogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "K10Tray.log");
            Application.EnableVisualStyles();
            Application.Run(new Hub());
        }
    }
}
