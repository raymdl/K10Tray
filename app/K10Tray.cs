// K10Tray: tray tool for a Keychron K10 HE running the custom "host status" firmware.
// - Switches the keyboard's HE profile when a configured game starts or exits.
// - Shows the active profile and battery level in the tray, and a brief overlay on a switch.
// - Warns when the battery is low.
// Build: build.cmd (uses the C# compiler that ships with Windows; no dependencies).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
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
    public DateTime ProbeAt = DateTime.MinValue, LastStatus = DateTime.MinValue, LastVia = DateTime.MinValue;
    FileStream fs;
    int inLen, outLen;
    Action<Link, byte[]> onPacket;

    public static Link TryOpen(string path, Action<Link, byte[]> onPacket)
    {
        var caps = new Native.HIDP_CAPS();
        using (SafeFileHandle h0 = Native.CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
        {
            if (h0.IsInvalid) return null;
            IntPtr pp; if (!Native.HidD_GetPreparsedData(h0, out pp)) return null;
            Native.HidP_GetCaps(pp, out caps); Native.HidD_FreePreparsedData(pp);
        }
        if (caps.UsagePage != 0xFF60 || caps.Usage != 0x61 || caps.InputReportByteLength < 33 || caps.OutputReportByteLength < 33) return null;
        SafeFileHandle h = Native.CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
        if (h.IsInvalid) return null;
        var l = new Link();
        l.Path = path; l.IsCable = path.IndexOf("pid_d030", StringComparison.OrdinalIgnoreCase) < 0; l.inLen = caps.InputReportByteLength; l.outLen = caps.OutputReportByteLength; l.onPacket = onPacket;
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
                    byte[] pkt = new byte[n - 1];
                    Array.Copy(buf, 1, pkt, 0, n - 1);   // drop the report id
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
        Array.Copy(cmd, 0, o, 1, cmd.Length);
        try { fs.Write(o, 0, o.Length); fs.Flush(); } catch { Dead = true; }
    }

    public void Close() { Dead = true; try { fs.Dispose(); } catch { } }
}

class Config
{
    public int DefaultProfile = 0;                       // 1-3, 0 = leave the keyboard alone when no game runs
    public double OverlaySeconds = 2.5;
    public double KeepAwakeMinutes = 20;                 // 0 = off
    public bool ChargedNotice = true;
    public int WinLockMask = 0;                          // bit n = lock the Windows key while profile n+1 is active
    public List<int> LowBattery = new List<int>();
    public List<KeyValuePair<string, int>> Games = new List<KeyValuePair<string, int>>();
    public string[] ProfileNames = new string[] { "Profile 1", "Profile 2", "Profile 3" };

    public const string Template =
@"# K10Tray settings. Save the file, then choose 'Reload settings' from the tray icon.

# Profile to return to when no listed game is running (1, 2 or 3).
# Use 0 to leave the keyboard on whatever profile it was last set to.
default = 1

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

# Profiles (1, 2, 3) on which the Windows key is disabled, separated by commas. Leave empty for none.
# Also settable from the tray icon. Needs custom firmware v5 or later.
win_lock =

# Optional display names for the three profiles.
name1 = Profile 1
name2 = Profile 2
name3 = Profile 3

[games]
# One line per game:  program name = profile number
# The program name is what Task Manager shows on its Details tab.
# If several listed games are running, the one listed first wins.
# example.exe = 2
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
        foreach (KeyValuePair<string, int> g in Games) gameLines.Add(g.Key + " = " + g.Value);
        kept.InsertRange(insertAt, gameLines);
        File.WriteAllLines(path, kept.ToArray());
    }

    // Replaces the value of one "key = value" line in the settings part of the file, or adds it before [games].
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
        bool games = false;
        foreach (string raw in File.ReadAllLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
            if (line[0] == '[') { games = line.ToLowerInvariant().StartsWith("[games"); continue; }
            int eq = line.LastIndexOf('=');
            if (eq <= 0) continue;
            string key = line.Substring(0, eq).Trim(), val = line.Substring(eq + 1).Trim();
            int n; double d;
            if (games)
            {
                if (int.TryParse(val, out n) && n >= 1 && n <= 3) c.Games.Add(new KeyValuePair<string, int>(key, n));
                continue;
            }
            switch (key.ToLowerInvariant())
            {
                case "default": if (int.TryParse(val, out n) && n >= 0 && n <= 3) c.DefaultProfile = n; break;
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
                case "name1": if (val.Length > 0) c.ProfileNames[0] = val; break;
                case "name2": if (val.Length > 0) c.ProfileNames[1] = val; break;
                case "name3": if (val.Length > 0) c.ProfileNames[2] = val; break;
            }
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

    // What we want
    int desired = -1; string reason = ""; bool pendingApply; int retries; DateTime lastSend = DateTime.MinValue;
    int ticksSinceScan; bool started;

    public Hub()
    {
        configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.ini");
        cfg = Config.Load(configPath);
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

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0219 && m.WParam.ToInt32() == 0x0007) { rescan.Stop(); rescan.Start(); }   // WM_DEVICECHANGE / DBT_DEVNODES_CHANGED
        base.WndProc(ref m);
    }

    void ScanLinks()
    {
        ticksSinceScan = 0;
        links.RemoveAll(delegate(Link l) { if (l.Dead) { l.Close(); return true; } return false; });
        foreach (string path in Native.HidPaths())
        {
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
        if (paused) { pendingApply = false; started = true; KeepAlive(); UpdateTray(); return; }

        // Which listed game, if any, is running?
        int want = cfg.DefaultProfile - 1; string why = "";
        if (cfg.Games.Count > 0)
        {
            HashSet<string> running = Native.RunningExeNames();
            foreach (KeyValuePair<string, int> g in cfg.Games)
                if (running.Contains(g.Key)) { want = g.Value - 1; why = g.Key; break; }
        }

        if (want != desired || why != reason)
        {
            bool idleStartup = !started && why.Length == 0;   // on startup with no game running, leave the keyboard as it is
            desired = want; reason = why;
            Log("want profile index " + want + " reason '" + why + "' kb=" + kbProfile + " idleStartup=" + idleStartup);
            if (desired < 0 || idleStartup) pendingApply = false;
            else { pendingApply = true; retries = 3; Apply(); }
        }
        else if (pendingApply && retries > 0 && (DateTime.Now - lastSend).TotalSeconds >= 2) { retries--; Apply(); }
        started = true;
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

        if (links.Exists(delegate(Link l) { return l.Dead; }) || (links.Count == 0 && ++ticksSinceScan >= 10)) ScanLinks();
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
        if (announce) overlay.Flash(cfg.ProfileNames[desired], reason.Length > 0 ? reason : "No game running", cfg.OverlaySeconds);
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
        else if (before >= 0 && kbProfile != before && kbProfile < 3)
        {
            // A switch we did not start for a game: Fn+P+Z/X/C on the keyboard (unprompted report) or the tray menu (reply).
            Log("manual switch to index " + kbProfile);
            overlay.Flash(cfg.ProfileNames[kbProfile], p[1] == 0x81 ? "Switched on the keyboard" : "Switched manually", cfg.OverlaySeconds);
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
            text = "Profile: " + cfg.ProfileNames[Math.Min(kbProfile, 2)] + NL + "Battery: "
                 + (onCable ? (charge.Length > 0 ? charge : "on cable") + " (cable mode)" : battery + "%" + (charge.Length > 0 ? " (" + charge + ")" : ""));
            if (pendingApply) text += NL + "Switching profile";
            else if (paused) text += NL + "Auto-switch paused";
            else if (stale) text += NL + "Keyboard asleep";
        }
        if (text.Length > 63) text = text.Substring(0, 63);
        tray.Text = text;

        using (var bmp = new Bitmap(32, 32))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using (var bg = new SolidBrush(Color.FromArgb(32, 34, 40))) g.FillRectangle(bg, 0, 0, 32, 32);
                string digit = kbProfile >= 0 ? (kbProfile + 1).ToString() : "?";
                using (var f = new Font("Segoe UI", 17f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var fg = new SolidBrush(stale ? Color.FromArgb(140, 140, 150) : Color.White))
                {
                    SizeF sz = g.MeasureString(digit, f);
                    g.DrawString(digit, f, fg, (32 - sz.Width) / 2f, 1f);
                }
                using (var track = new SolidBrush(Color.FromArgb(70, 72, 80))) g.FillRectangle(track, 3, 25, 26, 4);
                if (battery >= 0 && battery <= 100)
                {
                    Color c = battery <= 10 ? Color.FromArgb(230, 70, 60) : battery <= 20 ? Color.FromArgb(235, 180, 50) : Color.FromArgb(90, 200, 110);
                    using (var bar = new SolidBrush(c)) g.FillRectangle(bar, 3, 25, Math.Max(2, 26 * battery / 100), 4);
                }
            }
            IntPtr h = bmp.GetHicon();
            Icon old = tray.Icon;
            tray.Icon = (Icon)Icon.FromHandle(h).Clone();
            Native.DestroyIcon(h);
            if (old != null) old.Dispose();
        }
    }

    void BuildMenu()
    {
        ContextMenuStrip m = tray.ContextMenuStrip;
        m.Items.Clear();
        var head = new ToolStripMenuItem(tray.Text.Replace(NL, "   ")); head.Enabled = false; m.Items.Add(head);
        m.Items.Add(new ToolStripSeparator());
        for (int i = 0; i < 3; i++)
        {
            int idx = i;
            var it = new ToolStripMenuItem(cfg.ProfileNames[i]); it.Checked = kbProfile == i;
            it.Click += delegate { pendingApply = false; SendAll(CMD, SELECT, (byte)idx); };
            m.Items.Add(it);
        }
        m.Items.Add(new ToolStripSeparator());

        // Games: change or remove existing rules, or add one for a program that is running now.
        var games = new ToolStripMenuItem("Games");
        foreach (KeyValuePair<string, int> g in cfg.Games)
        {
            string name = g.Key;
            var item = new ToolStripMenuItem(name + "  →  " + cfg.ProfileNames[g.Value - 1]);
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

        // Pick the profile first, then the .exe from disk; the program does not need to be running.
        var browse = new ToolStripMenuItem("Add program from disk");
        for (int i = 1; i <= 3; i++)
        {
            int profile = i;
            browse.DropDownItems.Add(cfg.ProfileNames[i - 1] + "...", null, delegate
            {
                using (var dlg = new OpenFileDialog())
                {
                    dlg.Title = "Choose the game's .exe (" + cfg.ProfileNames[profile - 1] + ")";
                    dlg.Filter = "Programs (*.exe)|*.exe";
                    if (dlg.ShowDialog() == DialogResult.OK) SetGame(Path.GetFileName(dlg.FileName), profile);
                }
            });
        }
        games.DropDownItems.Add(browse);
        m.Items.Add(games);

        var pause = new ToolStripMenuItem("Pause automatic switching"); pause.Checked = paused;
        pause.Click += delegate { paused = !paused; if (!paused) desired = -2; Tick(); };
        m.Items.Add(pause);

        var lockMenu = new ToolStripMenuItem("Lock Windows key on");
        if (fwVersion >= 2)
        {
            for (int i = 0; i < 3; i++)
            {
                int bit = 1 << i;
                var it = new ToolStripMenuItem(cfg.ProfileNames[i]); it.Checked = (cfg.WinLockMask & bit) != 0;
                it.Click += delegate
                {
                    cfg = Config.Load(configPath);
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
        m.Items.Add("Reload settings", null, delegate { cfg = Config.Load(configPath); desired = -2; Tick(); });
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
        for (int i = 1; i <= 3; i++)
        {
            int profile = i;
            var choice = new ToolStripMenuItem(cfg.ProfileNames[i - 1]); choice.Checked = current == i;
            choice.Click += delegate { SetGame(exe, profile); };
            parent.DropDownItems.Add(choice);
        }
    }

    // profile 1-3 adds or changes the rule for exe; 0 removes it. Saved to config.ini straight away.
    void SetGame(string exe, int profile)
    {
        cfg = Config.Load(configPath);   // pick up any hand edits before rewriting the games list
        int at = cfg.Games.FindIndex(delegate(KeyValuePair<string, int> g) { return string.Equals(g.Key, exe, StringComparison.OrdinalIgnoreCase); });
        if (at >= 0) cfg.Games.RemoveAt(at);
        if (profile >= 1 && profile <= 3) cfg.Games.Insert(at >= 0 ? at : cfg.Games.Count, new KeyValuePair<string, int>(exe, profile));
        cfg.SaveGames(configPath);
        desired = -2; Tick();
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
