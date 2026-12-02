// Switchboard's main window: devices, games and settings, in the overlay's colours.
// It exists only while open; closed, the tray app runs exactly as it does without it.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// A flat button without the white focus and default-button outline, which looks like a stray box on a dark window.
class FlatBtn : Button
{
    public FlatBtn() { FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; Cursor = Cursors.Hand; }
    protected override bool ShowFocusCues { get { return false; } }
    public override void NotifyDefault(bool value) { base.NotifyDefault(false); }
}

// An on/off switch: a pill with a knob, green when on. The owner sets Checked; a click only raises Click.
class ToggleSwitch : Control
{
    bool on;
    public bool Checked { get { return on; } set { if (on != value) { on = value; Invalidate(); } } }

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
        Size = new Size(40, 22); Cursor = Cursors.Hand; TabStop = true;
    }

    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space) OnClick(EventArgs.Empty); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        using (GraphicsPath gp = Ui.RoundRect(r, r.Height / 2)) using (var b = new SolidBrush(on ? Ui.Accent : Color.FromArgb(70, 72, 84))) g.FillPath(b, gp);
        int d = r.Height - 6;
        using (var knob = new SolidBrush(on ? Color.White : Color.FromArgb(200, 200, 208))) g.FillEllipse(knob, on ? r.Right - 3 - d : 3, 3, d, d);
    }
}

// A segmented control: one rounded track with an equal-width segment per item, the chosen one a green pill.
// Many items wrap onto further rows of up to four. The owner sets the selection; a click only raises Picked.
class Segmented : Control
{
    const int RowGap = 6, PerRow = 4;
    public int RowH = 32;   // height of a row of segments
    string[] items = new string[0];
    int selected = -1, hover = -1;
    public event Action<int> Picked;
    public Color Track = Color.FromArgb(40, 41, 49);

    public Segmented()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
    }

    public void SetItems(string[] names, int sel)
    {
        bool same = names.Length == items.Length && sel == selected;
        for (int i = 0; same && i < names.Length; i++) same = names[i] == items[i];
        if (same) return;
        items = names; selected = sel; Invalidate();
    }

    int Rows { get { return Math.Max(1, (items.Length + PerRow - 1) / PerRow); } }
    public int HeightFor() { return Rows * RowH + (Rows - 1) * RowGap; }

    // Items are shared out evenly over the rows (5 items: 3 and 2), each row filling the full width.
    Rectangle ItemRect(int i)
    {
        int rows = Rows, perRow = (items.Length + rows - 1) / rows, row = i / perRow;
        int inRow = Math.Min(perRow, items.Length - row * perRow), col = i - row * perRow;
        int inner = Width - 6, x0 = 3 + inner * col / inRow, x1 = 3 + inner * (col + 1) / inRow;
        return new Rectangle(x0, row * (RowH + RowGap) + 3, x1 - x0, RowH - 6);
    }

    int ItemAt(Point p) { for (int i = 0; i < items.Length; i++) if (ItemRect(i).Contains(p)) return i; return -1; }

    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int h = ItemAt(e.Location); if (h != hover) { hover = h; Invalidate(); } }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hover != -1) { hover = -1; Invalidate(); } }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        int i = ItemAt(e.Location);
        if (e.Button == MouseButtons.Left && i >= 0 && Picked != null) Picked(i);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        for (int row = 0; row < Rows; row++)
            using (GraphicsPath gp = Ui.RoundRect(new Rectangle(0, row * (RowH + RowGap), Width - 1, RowH - 1), 8)) using (var b = new SolidBrush(Track)) g.FillPath(b, gp);
        for (int i = 0; i < items.Length; i++)
        {
            Rectangle r = ItemRect(i); bool on = i == selected;
            if (on || i == hover)
                using (GraphicsPath gp = Ui.RoundRect(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), 6)) using (var b = new SolidBrush(on ? Ui.Accent : Color.FromArgb(58, 60, 70))) g.FillPath(b, gp);
            Font f = on ? Ui.F9b : Ui.F9;
            Size sz = Ui.Measure(g, items[i], f);
            Ui.Text(g, items[i], f, on ? Ui.Bg : Color.FromArgb(222, 222, 228), r.X + (r.Width - sz.Width) / 2, r.Y + (r.Height - sz.Height) / 2);
        }
    }
}

// A drop-down that the mouse wheel cannot change unless its list is open. Left alone, a drop-down that still has the focus after a
// choice is spun to another value by scrolling the page it sits on. The wheel is passed to the scrolling panel instead.
class SteadyCombo : ComboBox
{
    [DllImport("user32.dll")] protected static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x020A && !DroppedDown)   // WM_MOUSEWHEEL
        {
            for (Control p = Parent; p != null; p = p.Parent)
            {
                var scroller = p as ScrollableControl;
                if (scroller != null && scroller.AutoScroll) { SendMessage(scroller.Handle, m.Msg, m.WParam, m.LParam); break; }
            }
            return;
        }
        base.WndProc(ref m);
    }

    // Windows slides the list open, drawing it half-painted with a white strip at the bottom and a jump at the end. Open it at once
    // instead: the slide is a system setting only, so it is switched off for this opening (in memory, not saved or broadcast) and
    // restored as soon as the list is shown.
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(int action, int param, ref bool value, int winIni);
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(int action, int param, IntPtr value, int winIni);

    protected override void OnDropDown(EventArgs e)
    {
        bool slide = false;
        if (SystemParametersInfo(0x1004, 0, ref slide, 0) && slide)   // SPI_GETCOMBOBOXANIMATION
        {
            SystemParametersInfo(0x1005, 0, IntPtr.Zero, 0);          // SPI_SETCOMBOBOXANIMATION off
            BeginInvoke((Action)delegate { SystemParametersInfo(0x1005, 0, (IntPtr)1, 0); });
        }
        base.OnDropDown(e);
    }
}

// A drop-down whose open list shows a second, dimmer line of detail under each choice that has one. The closed box shows the choice alone.
class DetailCombo : SteadyCombo
{
    public Func<int, string> Detail;   // list index -> detail text, "" for none
    static readonly Color Faint = Color.FromArgb(150, 150, 160);

    public DetailCombo() { DrawMode = DrawMode.OwnerDrawVariable; IntegralHeight = false; DropDownHeight = 260; }   // room for six two-line choices: no scroll bar over the detail text

    string DetailAt(int i) { string d = Detail != null && i >= 0 ? Detail(i) : ""; return d ?? ""; }

    protected override void OnDropDown(EventArgs e)
    {
        int w = Width;
        for (int i = 0; i < Items.Count; i++)
            w = Math.Max(w, Math.Max(TextRenderer.MeasureText(Items[i].ToString(), Font).Width, TextRenderer.MeasureText(DetailAt(i), Ui.F85).Width) + 18);
        DropDownWidth = w;
        base.OnDropDown(e);
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);

    // Windows sizes the open list by a row count of its own; make it tall enough for every choice, so no scroll bar covers the detail text.
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0x0134 || !DroppedDown) return;   // WM_CTLCOLORLISTBOX: lParam is the list's window
        int want = 2; for (int i = 0; i < Items.Count; i++) want += DetailAt(i).Length > 0 ? 38 : 22;
        RECT r;
        if (GetWindowRect(m.LParam, out r) && r.Bottom - r.Top != want && r.Top + want <= Screen.FromControl(this).WorkingArea.Bottom)
            SetWindowPos(m.LParam, IntPtr.Zero, 0, 0, r.Right - r.Left, want, 0x0002 | 0x0004 | 0x0010);   // no move, no z-order change, no activation
    }

    protected override void OnMeasureItem(MeasureItemEventArgs e)
    {
        e.ItemHeight = DetailAt(e.Index).Length > 0 ? 38 : 22;
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        bool box = (e.State & DrawItemState.ComboBoxEdit) != 0, picked = (e.State & DrawItemState.Selected) != 0 && !box;
        using (var b = new SolidBrush(picked ? Ui.Hover : Ui.FieldBg)) e.Graphics.FillRectangle(b, e.Bounds);
        string text = Items[e.Index].ToString(), detail = box ? "" : DetailAt(e.Index);
        TextFormatFlags f = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        if (detail.Length == 0) { TextRenderer.DrawText(e.Graphics, text, Font, new Rectangle(e.Bounds.X + 3, e.Bounds.Y, e.Bounds.Width - 4, e.Bounds.Height), Color.White, f | TextFormatFlags.VerticalCenter); return; }
        TextRenderer.DrawText(e.Graphics, text, Font, new Rectangle(e.Bounds.X + 3, e.Bounds.Y + 2, e.Bounds.Width - 4, 18), Color.White, f);
        TextRenderer.DrawText(e.Graphics, detail, Ui.F85, new Rectangle(e.Bounds.X + 3, e.Bounds.Y + 19, e.Bounds.Width - 4, 17), Faint, f);
    }
}

// A thin brightness slider in the app's colours. Drag it or use the arrow keys; Released fires when the mouse button or key is let go.
class LightSlider : Control
{
    public int Min = 20, Max = 100, Step = 5;
    public event EventHandler ValueChanged, Released;
    int val = 60; bool drag;
    const int Pad = 8;

    public LightSlider()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
        Size = new Size(170, 20); BackColor = Ui.Bg; TabStop = true; Cursor = Cursors.Hand;
    }

    public int Value
    {
        get { return val; }
        set
        {
            int v = Math.Max(Min, Math.Min(Max, (value + Step / 2) / Step * Step));
            if (v == val) return;
            val = v; Invalidate();
            if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
        }
    }

    void FromX(int x) { Value = Min + (int)Math.Round((Max - Min) * Math.Max(0.0, Math.Min(1.0, (x - Pad) / (double)(Width - 2 * Pad)))); }
    void Let() { if (Released != null) Released(this, EventArgs.Empty); }

    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button != MouseButtons.Left) return; Focus(); drag = true; FromX(e.X); }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (drag) FromX(e.X); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (!drag) return; drag = false; Let(); }
    protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Left) Value = val - Step; else if (e.KeyCode == Keys.Right) Value = val + Step; }
    protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right) Let(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        int y = Height / 2, x = Pad + (int)Math.Round((Width - 2 * Pad) * (val - Min) / (double)(Max - Min));
        using (var track = new Pen(Ui.Edge, 4f)) { track.StartCap = track.EndCap = System.Drawing.Drawing2D.LineCap.Round; g.DrawLine(track, Pad, y, Width - Pad, y); }
        using (var fill = new Pen(Enabled ? Ui.Accent : Ui.Dim, 4f)) { fill.StartCap = fill.EndCap = System.Drawing.Drawing2D.LineCap.Round; if (x > Pad) g.DrawLine(fill, Pad, y, x, y); }
        using (var knob = new SolidBrush(Color.White)) g.FillEllipse(knob, x - 6, y - 6, 12, 12);
        if (Focused) using (var ring = new Pen(Ui.Accent, 1.5f)) g.DrawEllipse(ring, x - 8, y - 8, 16, 16);
    }
}

// Shared colours, fonts and dark-styled controls.
static class Ui
{
    public static readonly Color Bg = Color.FromArgb(24, 24, 28), Card = Color.FromArgb(34, 35, 42), FieldBg = Color.FromArgb(38, 39, 46),
        Raised = Color.FromArgb(52, 54, 63), Hover = Color.FromArgb(56, 58, 68), Edge = Color.FromArgb(64, 66, 76), Dim = Color.FromArgb(170, 170, 180),
        Accent = Color.FromArgb(90, 200, 110), Amber = Color.FromArgb(235, 180, 50), Danger = Color.FromArgb(230, 70, 60);
    public const int RowW = 500;
    public static readonly Font F9 = new Font("Segoe UI", 9f), F85 = new Font("Segoe UI", 8.5f), F9b = new Font("Segoe UI", 9f, FontStyle.Bold),
        F11b = new Font("Segoe UI", 11f, FontStyle.Bold), F14b = new Font("Segoe UI Semibold", 14.5f), F16b = new Font("Segoe UI", 16f, FontStyle.Bold);

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

    public static void DarkTitleBar(Form f)
    {
        int on = 1, caption = Bg.R | Bg.G << 8 | Bg.B << 16, white = 0xFFFFFF;
        DwmSetWindowAttribute(f.Handle, 20, ref on, 4);          // dark title bar
        DwmSetWindowAttribute(f.Handle, 35, ref caption, 4);     // caption colour (Windows 11)
        DwmSetWindowAttribute(f.Handle, 36, ref white, 4);       // caption text colour (Windows 11)
    }

    // Rounded corners and a thin border for a borderless window (Windows 11).
    public static void RoundCorners(Form f)
    {
        int round = 2, edge = Edge.R | Edge.G << 8 | Edge.B << 16;   // DWMWCP_ROUND
        DwmSetWindowAttribute(f.Handle, 33, ref round, 4);
        DwmSetWindowAttribute(f.Handle, 34, ref edge, 4);
    }

    // Dark scroll bars on a scrolling panel, once it has a window handle.
    public static void DarkScroll(Control c)
    {
        if (c.IsHandleCreated) SetWindowTheme(c.Handle, "DarkMode_Explorer", null);
        c.HandleCreated += delegate { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); };
    }

    public static Label MakeLabel(string text, bool dim, Font font)
    {
        var l = new Label(); l.Text = text; l.AutoSize = true; l.ForeColor = dim ? Dim : Color.White; l.BackColor = Color.Transparent; l.Font = font;
        return l;
    }

    public static TextBox MakeText(string value, int width)
    {
        var t = new TextBox(); t.Text = value; t.Width = width; t.BorderStyle = BorderStyle.FixedSingle; t.BackColor = FieldBg; t.ForeColor = Color.White;
        return t;
    }

    public static ComboBox MakeCombo(int width) { return MakeCombo(width, null); }

    // With a detail function, the open list shows a second line under each choice.
    public static ComboBox MakeCombo(int width, Func<int, string> detail)
    {
        SteadyCombo c; if (detail != null) { var d = new DetailCombo(); d.Detail = detail; c = d; } else c = new SteadyCombo();
        c.DropDownStyle = ComboBoxStyle.DropDownList; c.Width = width; c.BackColor = FieldBg; c.ForeColor = Color.White;
        c.HandleCreated += delegate { SetWindowTheme(c.Handle, "DarkMode_CFD", null); };   // Windows' dark drop-down, arrow included
        return c;
    }

    public static CheckBox MakeCheck(string text, bool on)
    {
        var c = new CheckBox(); c.Text = text; c.Checked = on; c.AutoSize = true; c.FlatStyle = FlatStyle.Flat; c.ForeColor = Color.White;
        c.FlatAppearance.BorderColor = Dim; c.FlatAppearance.CheckedBackColor = FieldBg;
        return c;
    }

    public static Button MakeButton(string text, int width, bool accent)
    {
        var b = new FlatBtn(); b.Text = text; b.Size = new Size(width, 30);
        SetAccent(b, accent, FieldBg);
        return b;
    }

    public static void SetAccent(Button b, bool accent, Color normal)
    {
        b.BackColor = accent ? Accent : normal; b.ForeColor = accent ? Bg : Color.White; b.Font = accent ? F9b : F9;
        b.FlatAppearance.MouseOverBackColor = accent ? Color.FromArgb(120, 215, 135) : Color.FromArgb(70, 72, 84);
    }

    // A fixed-height strip with controls at given x positions, centred vertically. Arguments are pairs: control, x.
    public static Panel MakeRow(int height, params object[] controlsAndX)
    {
        var p = new Panel(); p.Size = new Size(RowW, height); p.BackColor = Bg;
        for (int i = 0; i + 1 < controlsAndX.Length; i += 2)
        {
            var c = (Control)controlsAndX[i]; int x = (int)controlsAndX[i + 1];
            var tb = c as TextBox;
            if (tb != null && tb.BorderStyle == BorderStyle.FixedSingle)
            {
                // A text box on its own is shorter than a drop-down and starts its text at the very edge. Put it in a frame the height of a
                // drop-down, with the same space before the text.
                var frame = new Panel(); frame.BackColor = tb.BackColor; frame.BorderStyle = BorderStyle.FixedSingle; frame.Size = new Size(tb.Width, 24); frame.Cursor = Cursors.IBeam;
                tb.BorderStyle = BorderStyle.None; tb.Width = frame.Width - 12;
                tb.Location = new Point(5, Math.Max(0, (frame.ClientSize.Height - tb.Height) / 2));
                frame.Controls.Add(tb);
                frame.Click += delegate { tb.Focus(); };
                c = frame;
            }
            int h = c.AutoSize && !(c is TextBox) ? c.PreferredSize.Height : c.Height;
            c.Location = new Point(x, Math.Max(0, (height - h) / 2));
            p.Controls.Add(c);
        }
        return p;
    }

    public static Panel Heading(string text, string note)
    {
        var p = new Panel(); p.Size = new Size(RowW, note == null ? 40 : 58); p.BackColor = Bg;
        Label h = MakeLabel(text, false, F11b); h.Location = new Point(14, 14); p.Controls.Add(h);
        if (note != null) { Label n = MakeLabel(note, true, F85); n.Location = new Point(16, 38); p.Controls.Add(n); }
        return p;
    }

    // Painted text goes through GDI (as the controls' own text does), which is crisper on a dark background than GDI+'s DrawString.
    const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping;
    public static void Text(Graphics g, string s, Font f, Color c, int x, int y) { TextRenderer.DrawText(g, s, f, new Point(x, y), c, Flags); }
    public static Size Measure(Graphics g, string s, Font f) { return TextRenderer.MeasureText(g, s, f, new Size(int.MaxValue, int.MaxValue), Flags); }

    public static GraphicsPath RoundRect(Rectangle b, int radius)
    {
        int d = radius * 2; var gp = new GraphicsPath();
        gp.AddArc(b.X, b.Y, d, d, 180, 90); gp.AddArc(b.Right - d, b.Y, d, d, 270, 90);
        gp.AddArc(b.Right - d, b.Bottom - d, d, d, 0, 90); gp.AddArc(b.X, b.Bottom - d, d, d, 90, 90); gp.CloseFigure();
        return gp;
    }

    // Removes and disposes every child, so rebuilt pages do not pile up window handles.
    public static void ClearAndDispose(Control parent)
    {
        var old = new List<Control>(); foreach (Control c in parent.Controls) old.Add(c);
        parent.Controls.Clear();
        foreach (Control c in old) c.Dispose();
    }
}

// The tray icon's right-click panel: each device's battery, the modes and the auto-switch toggle, like a small Devices page.
// It stays open while it is used, so a switch shows its effect, and closes on a click elsewhere or Esc.
class Flyout : Form
{
    const int Pad = 12, RowH = 28, AutoH = 26, HeadY = 4, HeadH = 26, MinW = 236, MaxW = 320;
    int W = MinW;

    // What follows a device's name: the profile or slot in effect, then any state worth saying.
    static string SubText(DeviceInfo d)
    {
        bool known = d.Percent >= 0 && d.Percent <= 100;
        return d.Short + (d.State != "Connected" || !known ? (d.Short.Length > 0 ? "  ·  " : "") + d.State : "");
    }
    HubActions a;
    HubStatus st = new HubStatus();
    List<DeviceInfo> shown = new List<DeviceInfo>();
    Segmented seg = new Segmented();
    ToggleSwitch auto = new ToggleSwitch();
    Button open, exit;
    int hover = -1, sep1, autoY, sep2, devTop;

    public Flyout(HubActions a, HubStatus s)
    {
        this.a = a;
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
        BackColor = Ui.Bg; ForeColor = Color.White; Font = Ui.F9; DoubleBuffered = true;
        auto.BackColor = Ui.Bg; auto.Click += delegate { a.TogglePause(); };
        auto.Size = new Size(30, 16); seg.RowH = 30;   // compact, to sit with the thin battery bars
        open = Ui.MakeButton("Open", 50, false); open.Height = 24;
        open.Click += delegate { a.OpenWindow(0); Close(); };
        exit = Ui.MakeButton("Exit", 44, false); exit.Height = 24; exit.ForeColor = Ui.Dim; exit.Click += delegate { a.Exit(); };
        foreach (Button b in new Button[] { open, exit }) { b.BackColor = Ui.Bg; b.FlatAppearance.MouseOverBackColor = Color.FromArgb(46, 48, 57); b.FlatAppearance.MouseDownBackColor = Color.FromArgb(46, 48, 57); }
        seg.BackColor = Ui.Bg; seg.Picked += delegate(int i) { a.SetMode(i); };
        Controls.AddRange(new Control[] { seg, auto, open, exit });
        SetStatus(s);
    }

    protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80; return cp; } }   // tool window: not in Alt+Tab
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Ui.RoundCorners(this); }
    // Closes when another program (or another of our windows) takes over. Checked a moment later, so that a passing loss of focus
    // while a mode is being switched does not close it.
    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!IsHandleCreated || IsDisposed) return;
        BeginInvoke((MethodInvoker)delegate
        {
            if (IsDisposed || Form.ActiveForm == this) return;
            if (Form.ActiveForm is Overlay) { Activate(); return; }
            Close();
        });
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) { if (keyData == Keys.Escape) { Close(); return true; } return base.ProcessCmdKey(ref msg, keyData); }

    // Above the tray icon (or wherever the mouse is), kept on the screen.
    public void PlaceNear(Point cursor)
    {
        Rectangle wa = Screen.FromPoint(cursor).WorkingArea;
        int x = Math.Max(wa.Left + 8, Math.Min(cursor.X - Width / 2, wa.Right - Width - 8));
        int y = Math.Max(wa.Top + 8, Math.Min(cursor.Y - Height - 14, wa.Bottom - Height - 8));
        Location = new Point(x, y);
    }

    public void SetStatus(HubStatus s)
    {
        st = s;
        shown.Clear(); foreach (DeviceInfo d in s.Devices) if (d.Present) shown.Add(d);
        seg.SetItems(s.ModeNames, s.CurMode);
        // As wide as the longest device line needs (name, profile and state, bar, percentage), within limits: narrow when all is quiet,
        // a little wider while something is charging.
        int need = Math.Max(MinW, 2 * Pad + Math.Min(4, s.ModeNames.Length) * 76);
        foreach (DeviceInfo d in shown)
        {
            string sub = SubText(d); bool known = d.Percent >= 0 && d.Percent <= 100;
            int text = TextRenderer.MeasureText(d.Title, Ui.F9).Width + (sub.Length > 0 ? 8 + TextRenderer.MeasureText(sub, Ui.F85).Width : 0);
            need = Math.Max(need, Pad + 2 + text + (known ? 14 + 40 + 40 : 0) + Pad + 2);
        }
        W = Math.Min(MaxW, need);
        auto.Checked = !s.Paused;
        Arrange();
        Invalidate();
    }

    void Arrange()
    {
        // Top to bottom: name with Open and Exit (as far from the mouse as the panel gets), the mode control and auto-switch, then the devices.
        open.Location = new Point(W - 8 - exit.Width - 4 - open.Width, HeadY + (HeadH - open.Height) / 2);
        exit.Location = new Point(W - 8 - exit.Width, open.Top);
        int y = HeadY + HeadH + 2;
        sep1 = y; y += 7;
        seg.SetBounds(Pad, y, W - 2 * Pad, seg.HeightFor());
        y += seg.Height + 3;
        autoY = y; auto.Location = new Point(W - Pad - auto.Width, y + (AutoH - auto.Height) / 2); y += AutoH + 3;
        sep2 = y; y += 6;
        devTop = y;
        y += shown.Count * RowH + 5;
        int bottom = Bottom;
        ClientSize = new Size(W, y);
        if (Visible)
        {
            Top = bottom - Height;   // a change in height grows upwards, away from the taskbar
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            if (Right > wa.Right - 8) Left = wa.Right - 8 - Width;   // and a change in width stays on the screen
        }
    }

    Rectangle RowRect(int i) { return new Rectangle(5, devTop + i * RowH, W - 10, RowH); }
    int RowAt(Point p) { for (int i = 0; i < shown.Count; i++) if (RowRect(i).Contains(p)) return i; return -1; }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int h = RowAt(e.Location);
        if (h != hover) { hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
    }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hover != -1) { hover = -1; Invalidate(); } }
    protected override void OnMouseClick(MouseEventArgs e) { base.OnMouseClick(e); if (RowAt(e.Location) >= 0) { a.OpenWindow(0); Close(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        for (int i = 0; i < shown.Count; i++)
        {
            DeviceInfo d = shown[i]; Rectangle r = RowRect(i);
            if (i == hover) using (GraphicsPath gp = Ui.RoundRect(r, 5)) using (var b = new SolidBrush(Color.FromArgb(46, 48, 57))) g.FillPath(b, gp);
            int left = Pad + 2, right = W - Pad - 2, mid = r.Y + r.Height / 2;
            bool known = d.Percent >= 0 && d.Percent <= 100;
            Size nameSize = Ui.Measure(g, d.Title, Ui.F9);
            Ui.Text(g, d.Title, Ui.F9, Color.White, left, mid - nameSize.Height / 2);
            // After the name, dimmer: the profile or slot in effect, then any state worth saying. Cut short with an ellipsis before it reaches the bar.
            string sub = SubText(d);
            int subX = left + nameSize.Width + 8, subRight = known ? right - 40 - 40 - 10 : right;
            if (sub.Length > 0 && subRight > subX) TextRenderer.DrawText(g, sub, Ui.F85, new Rectangle(subX, r.Y, subRight - subX, r.Height), Ui.Dim, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            if (!known) continue;
            string pct = d.Percent + "%";
            Size ps = Ui.Measure(g, pct, Ui.F9);
            Ui.Text(g, pct, Ui.F9, d.Grey ? Ui.Dim : d.Percent <= 20 ? Hub.LevelColor(d.Percent, false) : Color.FromArgb(225, 225, 230), right - ps.Width, mid - ps.Height / 2);
            // A slim pill for the level; while charging its tip is white, as on the tray icon.
            var bar = new Rectangle(right - 40 - 40, mid - 2, 40, 4);
            int fillW = Math.Max(4, bar.Width * d.Percent / 100);
            using (GraphicsPath gp = Ui.RoundRect(bar, 2)) using (var track = new SolidBrush(Color.FromArgb(52, 54, 63))) g.FillPath(track, gp);
            using (GraphicsPath gp = Ui.RoundRect(new Rectangle(bar.X, bar.Y, fillW, bar.Height), 2)) using (var fill = new SolidBrush(Hub.LevelColor(d.Percent, d.Grey))) g.FillPath(fill, gp);
            if (d.Charging) using (GraphicsPath gp = Ui.RoundRect(new Rectangle(Math.Min(bar.X + fillW - 2, bar.Right - 6), bar.Y, 6, bar.Height), 2)) g.FillPath(Brushes.White, gp);
        }
        g.SmoothingMode = SmoothingMode.None;
        using (var line = new Pen(Color.FromArgb(44, 46, 54)))
        {
            g.DrawLine(line, Pad, sep1, W - Pad - 1, sep1);
            g.DrawLine(line, Pad, sep2, W - Pad - 1, sep2);
        }
        Size titleSize = Ui.Measure(g, "Switchboard", Ui.F9b);
        Ui.Text(g, "Switchboard", Ui.F9b, Color.White, Pad + 2, HeadY + (HeadH - titleSize.Height) / 2);
        Size autoSize = Ui.Measure(g, "Auto-switch", Ui.F9);
        Ui.Text(g, "Auto-switch", Ui.F9, st.Paused ? Ui.Dim : Color.White, Pad + 2, autoY + (AutoH - autoSize.Height) / 2);
    }
}

// One device as the window shows it. Percent is -1 when there is no reading to draw.
class DeviceInfo
{
    public bool Present = true;      // false: nothing of it was found (no receiver, dongle or cable)
    public string Title = "", Sub = "", State = "";
    public string Short = "";         // the profile or slot in effect, for the tray panel
    public int StateKind;            // 0 = neutral, 1 = good, 2 = charging, 3 = problem
    public int Percent = -1;
    public bool Charging, Grey;      // Grey: an old reading (asleep or off)
    public List<KeyValuePair<string, string>> Lines = new List<KeyValuePair<string, string>>();
    public void Add(string label, string value) { Lines.Add(new KeyValuePair<string, string>(label, value)); }
}

// What the tray app knows right now, handed to the window whenever the tray icon is refreshed.
class HubStatus
{
    public int CurMode = -1;
    public string ModeTitle = "?", Why = "";
    public bool Paused;
    public double PulseSeconds = 3;
    public string[] ModeNames = new string[0];
    public DeviceInfo[] Devices = new DeviceInfo[0];
}

// What the window and the tray panel can ask the tray app to do.
class HubActions
{
    public Action<int> OpenWindow;              // page: 0 devices, 1 games, 2 modes, 3 settings
    public Action Exit;
    public string ConfigPath;
    public Func<Config> Cfg;
    public Action<int> SetMode;                 // mode index
    public Action TogglePause;
    public Action<string, int> SetGame;         // program name, mode number (1 = first mode; 0 removes the game)
    public Func<List<string>> RunningPrograms;  // windowed programs that could be added as games
    public Func<bool> CanLock, CanLight, GetAutoStart;
    public Action<int> PreviewLight;                   // puts the backlight at 0 = off or 1-100 percent now, to show what a setting looks like
    public Func<int, bool> NameFromKeyboard;
    public Func<int, bool> SlotInUse;                  // false when the mouse has that slot switched off
    public Func<int, string> KbDetail, MouseDetail;   // what keyboard profile 1-3 / mouse slot 1-5 is set to, "" when not known
    public Action<bool> SetAutoStart;
    public Action SettingsSaved;
}

class MainWindow : Form
{
    public const int W = Ui.RowW + 24, NavH = 46, PageH = 668;
    static readonly string[] PageNames = { "Devices", "Games", "Modes", "Settings" };

    Panel nav = new Panel();
    Button[] navButtons = new Button[4];
    Control[] pages = new Control[4];
    HomePage home; GamesPage games; SettingsPage modesPage, settings;
    int page = -1;

    public MainWindow(HubActions a, HubStatus status, int startPage)
    {
        Text = "Switchboard"; Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.Manual;   // placed in OnLoad
        BackColor = Ui.Bg; ForeColor = Color.White; Font = Ui.F9;
        int pageH = Math.Min(PageH, WorkArea().Height * 85 / 100 - NavH - (Height - ClientSize.Height));
        ClientSize = new Size(W, NavH + pageH);

        nav.SetBounds(0, 0, W, NavH); nav.BackColor = Ui.Bg;
        nav.Paint += delegate(object s, PaintEventArgs e)
        {
            using (var line = new Pen(Ui.Hover)) e.Graphics.DrawLine(line, 0, NavH - 1, W, NavH - 1);
            if (page >= 0) using (var on = new SolidBrush(Ui.Accent)) e.Graphics.FillRectangle(on, navButtons[page].Left + 10, NavH - 3, navButtons[page].Width - 20, 3);
        };
        for (int i = 0; i < PageNames.Length; i++)
        {
            int idx = i;
            var b = new FlatBtn(); b.Text = PageNames[i]; b.BackColor = Ui.Bg; b.TabStop = false;
            b.FlatAppearance.MouseOverBackColor = Ui.FieldBg; b.FlatAppearance.MouseDownBackColor = Ui.FieldBg;
            b.Font = new Font("Segoe UI", 10f); b.SetBounds(8 + i * 96, 6, 92, NavH - 10);
            b.Click += delegate { ShowPage(idx); };
            navButtons[i] = b; nav.Controls.Add(b);
        }
        Controls.Add(nav);

        pages[0] = home = new HomePage(a);
        pages[1] = games = new GamesPage(a);
        // Saving one of these two rebuilds the other from the file: the Settings page lists the modes by name.
        pages[2] = modesPage = new SettingsPage(a, true, delegate { ConfigChanged(false); settings.Rebuild(); });
        pages[3] = settings = new SettingsPage(a, false, delegate { ConfigChanged(false); modesPage.Rebuild(); });
        foreach (Control p in pages) { p.SetBounds(0, NavH, W, pageH); p.Visible = false; Controls.Add(p); }
        SetStatus(status);
        ShowPage(startPage);
    }

    static Rectangle WorkArea() { return Screen.FromPoint(Cursor.Position).WorkingArea; }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Rectangle wa = WorkArea();   // the screen under the mouse, where the tray icon was clicked
        Location = new Point(wa.X + Math.Max(0, (wa.Width - Width) / 2), wa.Y + Math.Max(0, (wa.Height - Height) / 2));
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Ui.DarkTitleBar(this); }

    public void ShowPage(int i)
    {
        if (i == page) return;
        page = i;
        for (int k = 0; k < pages.Length; k++) { pages[k].Visible = k == i; navButtons[k].ForeColor = k == i ? Color.White : Ui.Dim; }
        if (i == 1) games.Reload();
        nav.Invalidate();
    }

    public void SetStatus(HubStatus s) { home.SetStatus(s); }

    // The settings file changed (a game added from the tray menu, settings saved or reloaded). Deferred, because the
    // change may have come from one of the controls that is about to be rebuilt.
    public void ConfigChanged(bool settingsToo)
    {
        if (!IsHandleCreated || IsDisposed) return;
        BeginInvoke((MethodInvoker)delegate
        {
            if (IsDisposed) return;
            if (page == 1) games.Reload();
            if (settingsToo) { modesPage.Rebuild(); settings.Rebuild(); }
        });
    }
}

// Devices page: the mode in effect with buttons to switch, then one card per device.
class HomePage : Panel
{
    const int Pad = 16, CardH = 173, Gap = 12, Ring = 88;
    HubActions a;
    HubStatus st = new HubStatus();
    Segmented seg = new Segmented();
    ToggleSwitch pause;   // on = automatic switching on (not paused)
    Rectangle modeCard;
    System.Windows.Forms.Timer pulse = new System.Windows.Forms.Timer();
    int pulseStart, capAlpha = 255;

    public HomePage(HubActions a)
    {
        this.a = a; BackColor = Ui.Bg; DoubleBuffered = true; AutoScroll = true; Ui.DarkScroll(this);
        pause = new ToggleSwitch(); pause.BackColor = Ui.Card; pause.Size = new Size(30, 16);
        pause.Click += delegate { a.TogglePause(); };
        seg.BackColor = Ui.Card; seg.Track = Color.FromArgb(46, 47, 56); seg.Picked += delegate(int i) { a.SetMode(i); };
        Controls.Add(pause); Controls.Add(seg);
        pulse.Interval = 160;
        pulse.Tick += delegate
        {
            double phase = (Environment.TickCount - pulseStart) / (st.PulseSeconds * 1000.0) * 2 * Math.PI;
            capAlpha = (int)(255 * (0.3 + 0.7 * (0.5 + 0.5 * Math.Cos(phase))));
            for (int i = 0; i < st.Devices.Length; i++) if (st.Devices[i].Charging) Invalidate(Scrolled(RingRect(i)));
        };
    }

    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); UpdatePulse(); }
    protected override void Dispose(bool disposing) { if (disposing) pulse.Dispose(); base.Dispose(disposing); }

    public void SetStatus(HubStatus s)
    {
        st = s;
        seg.SetItems(s.ModeNames, s.CurMode);
        pause.Checked = !s.Paused;
        Arrange();
        UpdatePulse();
        Invalidate();
    }

    void UpdatePulse()
    {
        bool want = Visible && st.PulseSeconds > 0 && Array.Exists(st.Devices, delegate(DeviceInfo d) { return d.Charging; });
        if (want && !pulse.Enabled) { pulseStart = Environment.TickCount; pulse.Start(); }
        else if (!want) { pulse.Stop(); capAlpha = 255; }
    }

    // The mode panel is one row: "Mode", the mode control (which shows the current mode, so there is no separate title) and the
    // auto-switch toggle. A line under it says which game is holding the mode, when one is.
    // The mode control grows by a row when there are many modes; the card and everything below make room.
    const int ModeLabelW = 46, AutoW = 124;   // room for the word "Mode", and for "Auto-switch" with its toggle
    void Arrange()
    {
        Point scroll = AutoScrollPosition;
        int bottom = 0;
        for (int pass = 0; pass < 2; pass++)   // second pass only if the content turned out to need a scroll bar, which narrows the cards
        {
            int cardW = MainWindow.W - 2 * Pad - (pass == 1 ? SystemInformation.VerticalScrollBarWidth : 0);
            // The mode control takes the width its modes need, up to the space between the label and the toggle.
            int segW = Math.Min(cardW - 28 - ModeLabelW - AutoW, Math.Max(2, Math.Min(4, st.ModeNames.Length)) * 116);
            seg.SetBounds(Pad + 14 + ModeLabelW, Pad + 12 + scroll.Y, segW, seg.HeightFor());
            modeCard = new Rectangle(Pad, Pad, cardW, 12 + seg.Height + (st.Why.Length > 0 ? 24 : 0) + 12);
            bottom = modeCard.Bottom + st.Devices.Length * (CardH + Gap) + Pad;
            if (bottom <= Height) break;
        }
        pause.Location = new Point(modeCard.Right - 14 - pause.Width, modeCard.Y + 12 + (seg.RowH - pause.Height) / 2 + scroll.Y);
        AutoScrollMinSize = new Size(0, bottom > Height ? bottom : 0);
    }

    Rectangle CardRect(int i) { return new Rectangle(modeCard.X, modeCard.Bottom + Gap + i * (CardH + Gap), modeCard.Width, CardH); }
    Rectangle RingRect(int i) { Rectangle c = CardRect(i); return new Rectangle(c.X + 18, c.Y + (CardH - Ring) / 2, Ring, Ring); }
    Rectangle Scrolled(Rectangle r) { r.Offset(0, AutoScrollPosition.Y); return r; }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.TranslateTransform(0, AutoScrollPosition.Y);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var card = new SolidBrush(Ui.Card))
        {
            using (GraphicsPath gp = Ui.RoundRect(modeCard, 10)) g.FillPath(card, gp);
            int rowY = modeCard.Y + 12;   // top of the row the label, the mode control and the toggle share
            Size modeSize = Ui.Measure(g, "Mode", Ui.F9);
            Ui.Text(g, "Mode", Ui.F9, Ui.Dim, modeCard.X + 16, rowY + (seg.RowH - modeSize.Height) / 2);
            // What the switch turns on and off, named beside it.
            string auto = "Auto-switch";
            Size autoSize = Ui.Measure(g, auto, Ui.F9);
            Ui.Text(g, auto, Ui.F9, st.Paused ? Ui.Dim : Color.White, modeCard.Right - 14 - pause.Width - 8 - autoSize.Width, rowY + (seg.RowH - autoSize.Height) / 2);
            if (st.Why.Length > 0) Ui.Text(g, st.Why, Ui.F85, Ui.Dim, modeCard.X + 16, modeCard.Bottom - 12 - 17);

            for (int i = 0; i < st.Devices.Length; i++)
            {
                DeviceInfo d = st.Devices[i]; Rectangle c = CardRect(i);
                using (GraphicsPath gp = Ui.RoundRect(c, 10)) g.FillPath(card, gp);
                DrawRing(g, RingRect(i), d);
                int tx = c.X + 126;
                Ui.Text(g, d.Title, Ui.F11b, Color.White, tx, c.Y + 13);
                Ui.Text(g, d.Sub, Ui.F85, Ui.Dim, tx, c.Y + 37);
                DrawPill(g, d, c.Right - 14, c.Y + 15);
                for (int k = 0; k < d.Lines.Count && k < 5; k++)
                {
                    Ui.Text(g, d.Lines[k].Key, Ui.F9, Ui.Dim, tx, c.Y + 63 + k * 21);
                    Ui.Text(g, d.Lines[k].Value, Ui.F9, Color.White, tx + 92, c.Y + 63 + k * 21);
                }
            }
        }
    }

    // The same reading as the tray icon: level in its colour, and a white cap past it that pulses while charging.
    void DrawRing(Graphics g, Rectangle r, DeviceInfo d)
    {
        const float Thick = 8f, Cap = 18f;
        var arc = new RectangleF(r.X + Thick / 2, r.Y + Thick / 2, r.Width - Thick, r.Height - Thick);
        using (var track = new Pen(Ui.Edge, Thick)) g.DrawEllipse(track, arc);
        bool known = d.Percent >= 0 && d.Percent <= 100;
        if (known)
        {
            float sweep = Math.Max(8f, 360f * d.Percent / 100f);
            using (var pen = new Pen(Hub.LevelColor(d.Percent, d.Grey), Thick)) g.DrawArc(pen, arc, -90f, sweep);
            // The cap starts a little inside the level (two arcs that only touch leave a dark hairline), and is drawn as one solid colour,
            // white faded towards what lies under it, so that the overlap does not show brighter as it pulses.
            if (d.Charging) using (var cap = new Pen(Hub.Fade(Color.White, sweep > 360f - Cap ? Hub.LevelColor(d.Percent, d.Grey) : Ui.Edge, capAlpha), Thick)) g.DrawArc(cap, arc, -90f + Math.Min(sweep, 360f - Cap) - 2f, Cap + 2f);
        }
        string text = known ? d.Percent + "%" : "–";
        Size sz = Ui.Measure(g, text, Ui.F14b);
        Ui.Text(g, text, Ui.F14b, known && !d.Grey ? Color.White : Ui.Dim, r.X + (r.Width - sz.Width) / 2 + 1, r.Y + (r.Height - sz.Height) / 2);
    }

    static void DrawPill(Graphics g, DeviceInfo d, int right, int top)
    {
        Color back = d.StateKind == 1 ? Color.FromArgb(31, 59, 39) : d.StateKind == 2 ? Color.FromArgb(61, 52, 32) : d.StateKind == 3 ? Color.FromArgb(72, 32, 30) : Ui.Hover;
        Color fore = d.StateKind == 1 ? Color.FromArgb(127, 220, 147) : d.StateKind == 2 ? Ui.Amber : d.StateKind == 3 ? Color.FromArgb(244, 130, 120) : Color.FromArgb(215, 215, 222);
        Size sz = Ui.Measure(g, d.State, Ui.F85);
        var r = new Rectangle(right - sz.Width - 20, top, sz.Width + 20, 22);
        using (GraphicsPath gp = Ui.RoundRect(r, 11)) using (var b = new SolidBrush(back)) g.FillPath(b, gp);
        Ui.Text(g, d.State, Ui.F85, fore, r.X + 10, r.Y + (r.Height - sz.Height) / 2);
    }
}

// Games page. Changes are written to config.ini and take effect straight away, as they do from the tray menu.
class GamesPage : Panel
{
    HubActions a;

    public GamesPage(HubActions a) { this.a = a; BackColor = Ui.Bg; AutoScroll = true; Ui.DarkScroll(this); }

    public void Reload()
    {
        Config cfg = a.Cfg();
        HashSet<string> running = Native.RunningExeNames();
        SuspendLayout();
        AutoScrollPosition = new Point(0, 0);
        Ui.ClearAndDispose(this);
        var rows = new List<Control>();
        rows.Add(Ui.Heading("Games", "While a listed program runs, its mode is switched on. If several run, the first listed wins."));
        if (cfg.Games.Count + cfg.LostGames.Count == 0) rows.Add(Ui.MakeRow(34, Ui.MakeLabel("No games yet.", true, Ui.F9), 16));
        else rows.Add(Ui.MakeRow(22, Ui.MakeLabel("Program", true, Ui.F85), 16, Ui.MakeLabel("Mode", true, Ui.F85), 276));
        foreach (KeyValuePair<string, int> g in cfg.Games)
        {
            string exe = g.Key;
            var name = new Label(); name.AutoSize = false; name.AutoEllipsis = true; name.Size = new Size(250, 20); name.ForeColor = Color.White; name.Font = Ui.F9;
            name.Text = exe + (running.Contains(exe) ? "  (running now)" : "");
            ComboBox mode = Ui.MakeCombo(180);
            foreach (Mode m in cfg.Modes) mode.Items.Add(m.Name);
            mode.SelectedIndex = g.Value - 1;
            mode.SelectedIndexChanged += delegate { a.SetGame(exe, mode.SelectedIndex + 1); };
            Button remove = Ui.MakeButton("×", 28, false); remove.Font = new Font("Segoe UI", 11f);
            remove.Click += delegate { a.SetGame(exe, 0); };
            rows.Add(Ui.MakeRow(34, name, 18, mode, 276, remove, 466));
        }

        // A game whose mode name matches no mode (a typo, or a mode renamed by hand): shown so that it can be given a mode or removed.
        foreach (KeyValuePair<string, string> g in cfg.LostGames)
        {
            string exe = g.Key;
            var name = new Label(); name.AutoSize = false; name.AutoEllipsis = true; name.Size = new Size(250, 20); name.ForeColor = Ui.Amber; name.Font = Ui.F9;
            name.Text = exe + "  (no mode \"" + g.Value + "\")";
            ComboBox mode = Ui.MakeCombo(180);
            foreach (Mode m in cfg.Modes) mode.Items.Add(m.Name);
            mode.SelectedIndexChanged += delegate { a.SetGame(exe, mode.SelectedIndex + 1); };
            Button remove = Ui.MakeButton("×", 28, false); remove.Font = new Font("Segoe UI", 11f);
            remove.Click += delegate { a.SetGame(exe, 0); };
            rows.Add(Ui.MakeRow(34, name, 18, mode, 276, remove, 466));
        }

        // Both ways of adding ask for the mode first, so adding a program that is running does not switch modes by surprise.
        Button addFile = Ui.MakeButton("Add program...", 120, false);
        addFile.Click += delegate
        {
            var menu = new ContextMenuStrip();
            for (int i = 0; i < cfg.Modes.Count; i++)
            {
                int number = i + 1; string modeName = cfg.Modes[i].Name;
                menu.Items.Add("Use " + modeName + "...", null, delegate
                {
                    using (var dlg = new OpenFileDialog())
                    {
                        dlg.Title = "Choose the game's .exe (" + modeName + ")"; dlg.Filter = "Programs (*.exe)|*.exe";
                        if (dlg.ShowDialog(FindForm()) == DialogResult.OK) a.SetGame(Path.GetFileName(dlg.FileName), number);
                    }
                });
            }
            menu.Show(addFile, new Point(0, addFile.Height));
        };
        Button addRunning = Ui.MakeButton("Add running program", 160, false);
        addRunning.Click += delegate
        {
            var menu = new ContextMenuStrip();
            foreach (string exe in a.RunningPrograms())
            {
                string name = exe;
                if (cfg.Games.Exists(delegate(KeyValuePair<string, int> g) { return string.Equals(g.Key, name, StringComparison.OrdinalIgnoreCase); })) continue;
                var item = new ToolStripMenuItem(name);
                for (int i = 0; i < cfg.Modes.Count; i++)
                {
                    int number = i + 1;
                    item.DropDownItems.Add(cfg.Modes[i].Name, null, delegate { a.SetGame(name, number); });
                }
                menu.Items.Add(item);
            }
            if (menu.Items.Count == 0) { var none = new ToolStripMenuItem("(no other programs running)"); none.Enabled = false; menu.Items.Add(none); }
            menu.Show(addRunning, new Point(0, addRunning.Height));
        };
        rows.Add(Ui.MakeRow(52, addFile, 16, addRunning, 144));

        int y = 0;
        foreach (Control r in rows) { r.Location = new Point(0, y); y += r.Height; Controls.Add(r); }
        ResumeLayout();
    }
}

// The two pages that edit config.ini: Settings (general options) and Modes (keyboard profile names and the modes), split so that
// neither needs scrolling. Each has its own Save and writes only its own part. Nothing is written until Save.
class SettingsPage : Panel
{
    class ModeRow { public Panel Row; public TextBox Name; public ComboBox Kb, Mouse; public Label KbInfo, MouseInfo; public int OrigIndex = -1;
        public ComboBox LightMode; public LightSlider Bright; public Label BrightText;
        public int Light { get { return LightMode.SelectedIndex <= 0 ? -1 : LightMode.SelectedIndex == 1 ? 0 : Bright.Value; } }
        public List<int> Slots = new List<int>();   // the mouse slot behind each choice in Mouse; 0 = don't change
        public int Slot { get { return Mouse.SelectedIndex >= 0 ? Slots[Mouse.SelectedIndex] : 0; } } }

    HubActions a;
    Action afterSave;
    bool modesTab;
    Panel body = new Panel();
    Label status = new Label();
    List<Control> top = new List<Control>();
    Panel addModeRow;
    List<ModeRow> modes = new List<ModeRow>();
    ComboBox defaultMode;
    TextBox lowBattery, overlaySec, keepAwake, pulseSec, chargedLevel;
    ComboBox overlayPos;
    static readonly string[] Corners = { "bottom-right", "bottom-center", "bottom-left", "top-right", "top-center", "top-left" };
    CheckBox chargedNotice, autoStart;
    TextBox[] kbNames = new TextBox[3];
    CheckBox[] winLock = new CheckBox[3];
    bool autoStartWas;

    public SettingsPage(HubActions a, bool modesTab, Action afterSave)
    {
        this.a = a; this.modesTab = modesTab; this.afterSave = afterSave; BackColor = Ui.Bg;
        var footer = new Panel(); footer.Dock = DockStyle.Bottom; footer.Height = 80; footer.BackColor = Ui.Bg;
        footer.Paint += delegate(object s, PaintEventArgs e) { using (var p = new Pen(Ui.Hover)) e.Graphics.DrawLine(p, 0, 0, footer.Width, 0); };
        status.AutoSize = false; status.SetBounds(16, 8, 492, 22); status.TextAlign = ContentAlignment.MiddleLeft; status.ForeColor = Ui.Dim;
        status.Text = "Nothing changes until you save.";
        Button openIni = Ui.MakeButton("Open config.ini", 120, false); openIni.Location = new Point(16, 38);
        openIni.Click += delegate { System.Diagnostics.Process.Start("notepad.exe", "\"" + a.ConfigPath + "\""); };
        // For edits made in the file by hand: put them into effect and show them here.
        Button reload = Ui.MakeButton("Reload from file", 130, false); reload.Location = new Point(144, 38);
        reload.Click += delegate { a.SettingsSaved(); Rebuild(); afterSave(); ShowStatus("Reloaded from config.ini", false); };
        Button save = Ui.MakeButton("Save", 100, true); save.Location = new Point(408, 38); save.Click += delegate { Save(); };
        footer.Controls.AddRange(new Control[] { status, openIni, reload, save });
        body.Dock = DockStyle.Fill; body.AutoScroll = true; body.BackColor = Ui.Bg; Ui.DarkScroll(body);
        Controls.Add(footer); Controls.Add(body); body.BringToFront();
        Rebuild();
    }

    // Reads config.ini again and shows what it holds, dropping unsaved edits.
    public void Rebuild()
    {
        body.SuspendLayout();
        body.AutoScrollPosition = new Point(0, 0);
        Ui.ClearAndDispose(body);
        top.Clear(); modes.Clear(); addModeRow = null;
        Config c = Config.Load(a.ConfigPath);
        if (modesTab) BuildModes(c); else BuildGeneral(c);
        body.ResumeLayout();
        Restack();
    }

    Panel SettingRow(string label, Control field) { return Ui.MakeRow(34, Ui.MakeLabel(label, false, Ui.F9), 16, field, 340); }

    void BuildGeneral(Config c)
    {
        autoStartWas = a.GetAutoStart();
        top.Add(Ui.Heading("Switching", null));
        defaultMode = Ui.MakeCombo(150);
        defaultMode.Items.Add("Leave devices as they are");
        foreach (Mode m in c.Modes) defaultMode.Items.Add(m.Name);
        defaultMode.SelectedIndex = c.DefaultMode + 1;
        top.Add(SettingRow("Mode when no listed game is running", defaultMode));
        overlaySec = Ui.MakeText(Num(c.OverlaySeconds), 150);
        top.Add(SettingRow("Mode switch note on screen (seconds, 0 = off)", overlaySec));
        overlayPos = Ui.MakeCombo(150);
        foreach (string corner in Corners) overlayPos.Items.Add(char.ToUpper(corner[0]) + corner.Substring(1).Replace("-", " "));
        overlayPos.SelectedIndex = Math.Max(0, Array.IndexOf(Corners, c.OverlayPosition));
        top.Add(SettingRow("Where notes appear", overlayPos));
        keepAwake = Ui.MakeText(Num(c.KeepAwakeMinutes), 150);
        top.Add(SettingRow("Keep keyboard awake in games (minutes, 0 = off)", keepAwake));

        top.Add(Ui.Heading("Battery", null));
        lowBattery = Ui.MakeText(string.Join(", ", c.LowBattery.ConvertAll(delegate(int n) { return n.ToString(); }).ToArray()), 150);
        top.Add(SettingRow("Low-battery warnings at (%, comma separated)", lowBattery));
        chargedLevel = Ui.MakeText(c.ChargedLevel.ToString(), 150);
        top.Add(SettingRow("Charged at (%, 100 = when charging finishes)", chargedLevel));
        chargedNotice = Ui.MakeCheck("Show a note when a charging device is charged", c.ChargedNotice);
        top.Add(Ui.MakeRow(30, chargedNotice, 18));
        pulseSec = Ui.MakeText(Num(c.ChargePulseSeconds), 150);
        top.Add(SettingRow("Charging pulse cycle (seconds, 0 = steady)", pulseSec));

        top.Add(Ui.Heading("Startup", null));
        autoStart = Ui.MakeCheck("Start with Windows", autoStartWas);
        top.Add(Ui.MakeRow(30, autoStart, 18));
    }

    void BuildModes(Config c)
    {
        bool canLock = a.CanLock(), fromKb = a.NameFromKeyboard(0) || a.NameFromKeyboard(1) || a.NameFromKeyboard(2);
        top.Add(Ui.Heading("Keyboard profiles", fromKb ? "Names set in Keychron Launcher are read from the keyboard." : canLock ? "Names as in Keychron Launcher." : "Names as in Keychron Launcher. The Windows key lock needs custom firmware v5."));
        for (int i = 0; i < 3; i++)
        {
            kbNames[i] = Ui.MakeText(c.KbNames[i], 220);
            kbNames[i].TextChanged += delegate { RefreshChoices(); }; kbNames[i].ReadOnly = a.NameFromKeyboard(i);
            if (kbNames[i].ReadOnly) { kbNames[i].ForeColor = Ui.Dim; kbNames[i].TabStop = false; }   // read from the keyboard: shown, not edited here
            winLock[i] = Ui.MakeCheck("Lock Windows key", (c.WinLockMask & (1 << i)) != 0); winLock[i].Enabled = canLock;
            top.Add(Ui.MakeRow(34, Ui.MakeLabel("Profile " + (i + 1), true, Ui.F9), 16, kbNames[i], 100, winLock[i], 340));
        }
        top.Add(Ui.Heading("Modes", "A mode sets the keyboard profile and the mouse's onboard slot together."));
        top.Add(Ui.MakeRow(22, Ui.MakeLabel("Name", true, Ui.F85), 16, Ui.MakeLabel("Keyboard", true, Ui.F85), 196, Ui.MakeLabel("Mouse", true, Ui.F85), 336));
        for (int i = 0; i < c.Modes.Count; i++) AddModeRow(c.Modes[i].Name, c.Modes[i].Kb, c.Modes[i].Mouse, c.Modes[i].Light).OrigIndex = i;
        Button addMode = Ui.MakeButton("Add mode", 100, false);
        addMode.Click += delegate
        {
            if (modes.Count >= 9) { ShowStatus("Nine modes at most (the tray icon shows one digit).", true); return; }
            AddModeRow("", 0, 0, -1); RefreshChoices(); Restack(); body.ScrollControlIntoView(addModeRow); modes[modes.Count - 1].Name.Focus();
        };
        addModeRow = Ui.MakeRow(52, addMode, 16);
        RefreshChoices();
    }

    static string Num(double d) { return d.ToString(System.Globalization.CultureInfo.InvariantCulture); }

    ModeRow AddModeRow(string name, int kb, int mouse, int light)
    {
        var r = new ModeRow();
        r.Name = Ui.MakeText(name, 170);
        r.Kb = Ui.MakeCombo(130, delegate(int i) { return i >= 1 ? a.KbDetail(i) : ""; }); r.Mouse = Ui.MakeCombo(120, delegate(int i) { return i >= 1 && i < r.Slots.Count ? a.MouseDetail(r.Slots[i]) : ""; });
        // Slots the mouse has switched off are left out, except the one this mode already uses.
        r.Mouse.Items.Add("Don't change"); r.Slots.Add(0);
        for (int i = 1; i <= 5; i++) if (i == mouse || a.SlotInUse(i)) { r.Mouse.Items.Add("Slot " + i); r.Slots.Add(i); }
        r.Mouse.SelectedIndex = Math.Max(0, r.Slots.IndexOf(mouse));
        r.Kb.Tag = kb;   // filled by RefreshChoices, which knows the profile names
        Button remove = Ui.MakeButton("×", 28, false); remove.Font = new Font("Segoe UI", 11f);
        remove.Click += delegate
        {
            if (modes.Count == 1) { ShowStatus("Keep at least one mode.", true); return; }
            modes.Remove(r); Restack();
        };
        r.Row = Ui.MakeRow(34, r.Name, 16, r.Kb, 196, r.Mouse, 336, remove, 466);
        // Under the row: what the chosen profile and slot are set to.
        r.Row.Height = 108;
        r.KbInfo = Ui.MakeLabel("", true, Ui.F85); r.MouseInfo = Ui.MakeLabel("", true, Ui.F85);
        Label kbTag = Ui.MakeLabel("Keyboard", true, Ui.F85), mouseTag = Ui.MakeLabel("Mouse", true, Ui.F85);
        kbTag.ForeColor = mouseTag.ForeColor = Color.FromArgb(120, 120, 130);
        kbTag.Location = new Point(18, 36); r.KbInfo.Location = new Point(84, 36);
        mouseTag.Location = new Point(18, 54); r.MouseInfo.Location = new Point(84, 54);
        r.Row.Controls.AddRange(new Control[] { kbTag, r.KbInfo, mouseTag, r.MouseInfo });
        // Third line: the backlight this mode sets. The slider shows only with "On", and letting go of it shows that brightness on the keyboard.
        Label lightTag = Ui.MakeLabel("Backlight", true, Ui.F85); lightTag.ForeColor = kbTag.ForeColor; lightTag.Location = new Point(18, 80);
        r.LightMode = Ui.MakeCombo(110, delegate(int i) { return ""; }); r.LightMode.Items.AddRange(new object[] { "Don't change", "Off", "On" });
        r.LightMode.Location = new Point(84, 75); r.LightMode.Enabled = a.CanLight();
        r.Bright = new LightSlider(); r.Bright.Location = new Point(206, 77); r.Bright.Value = light > 0 ? light : 60;
        r.BrightText = Ui.MakeLabel("", true, Ui.F85); r.BrightText.Location = new Point(382, 80);
        r.Row.Controls.AddRange(new Control[] { lightTag, r.LightMode, r.Bright, r.BrightText });
        EventHandler showLight = delegate { bool on = r.LightMode.SelectedIndex == 2; r.Bright.Visible = r.BrightText.Visible = on; r.BrightText.Text = r.Bright.Value + "%"; };
        r.LightMode.SelectedIndexChanged += showLight; r.Bright.ValueChanged += showLight;
        r.Bright.Released += delegate { a.PreviewLight(r.Bright.Value); };
        r.LightMode.SelectedIndex = light < 0 ? 0 : light == 0 ? 1 : 2;
        r.Kb.SelectedIndexChanged += delegate { ShowInfo(r); }; r.Mouse.SelectedIndexChanged += delegate { ShowInfo(r); };
        ShowInfo(r);
        modes.Add(r);
        return r;
    }

    static string LightName(int light) { return light < 0 ? "unchanged" : light == 0 ? "off" : light + "%"; }

    // The two lines under a mode: what its keyboard profile and mouse slot are set to, as far as the devices have said.
    void ShowInfo(ModeRow m)
    {
        int kb = m.Kb.SelectedIndex, mouse = m.Slot;
        string k = kb >= 1 ? a.KbDetail(kb) : "", s = mouse >= 1 ? a.MouseDetail(mouse) : "";
        m.KbInfo.Text = kb < 1 ? "Left as it is" : k.Length > 0 ? k : "Shown once this profile has been active";
        m.MouseInfo.Text = mouse < 1 ? "Left as it is" : s.Length > 0 ? s : "Not read from the mouse yet";
    }

    // Fills each mode's keyboard-profile drop-down from the current profile names, keeping its selection.
    void RefreshChoices()
    {
        foreach (ModeRow m in modes)
        {
            int kb = m.Kb.Items.Count > 0 ? m.Kb.SelectedIndex : (int)m.Kb.Tag;
            m.Kb.Items.Clear(); m.Kb.Items.Add("Don't change");
            for (int i = 0; i < 3; i++) m.Kb.Items.Add(kbNames[i].Text.Trim().Length > 0 ? kbNames[i].Text.Trim() : "Profile " + (i + 1));
            m.Kb.SelectedIndex = Math.Max(0, kb);
        }
    }

    // Stacks the rows top to bottom, keeping the scroll position.
    void Restack()
    {
        body.SuspendLayout();
        var rows = new List<Control>(top);
        foreach (ModeRow m in modes) rows.Add(m.Row);
        if (addModeRow != null) rows.Add(addModeRow);
        int scroll = -body.AutoScrollPosition.Y;
        body.AutoScrollPosition = new Point(0, 0);
        body.Controls.Clear();
        int y = 0;
        foreach (Control r in rows) { r.Location = new Point(0, y); y += r.Height; body.Controls.Add(r); }
        body.ResumeLayout();
        body.AutoScrollPosition = new Point(0, scroll);
    }

    void ShowStatus(string text, bool error) { status.Text = text; status.ForeColor = error ? Ui.Danger : Ui.Accent; }

    bool ReadNumber(TextBox box, string what, out double value)
    {
        if (double.TryParse(box.Text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value) && value >= 0) return true;
        ShowStatus(what + ": enter a number, 0 or more.", true); box.Focus(); return false;
    }

    void Save()
    {
        string done;
        try { done = modesTab ? SaveModes() : SaveGeneral(); }
        catch (Exception ex) { ShowStatus("Couldn't save: " + ex.Message, true); return; }
        if (done == null) return;   // something needs fixing first; the status line says what
        a.SettingsSaved();
        Rebuild();
        afterSave();
        ShowStatus(done, false);
    }

    // Checks and writes the general options. Returns the message to show, or null if an entry needs fixing.
    string SaveGeneral()
    {
        double overlay, awake, pulseS;
        if (!ReadNumber(overlaySec, "Switch note", out overlay) || !ReadNumber(keepAwake, "Keep awake", out awake) || !ReadNumber(pulseSec, "Charging pulse", out pulseS)) return null;
        int level;
        if (!int.TryParse(chargedLevel.Text.Trim(), out level) || level < 1 || level > 100) { ShowStatus("Charged level: a whole number from 1 to 100.", true); chargedLevel.Focus(); return null; }
        var low = new List<int>();
        foreach (string part in lowBattery.Text.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            int n;
            if (!int.TryParse(part.Trim(), out n) || n < 1 || n > 99) { ShowStatus("Low-battery warnings: whole numbers from 1 to 99.", true); lowBattery.Focus(); return null; }
            low.Add(n);
        }
        string path = a.ConfigPath;
        Config.Load(path);   // creates the file if it is missing
        Config.SaveSetting(path, "default", defaultMode.SelectedIndex > 0 ? (string)defaultMode.SelectedItem : "");
        Config.SaveSetting(path, "low_battery", string.Join(", ", low.ConvertAll(delegate(int n) { return n.ToString(); }).ToArray()));
        Config.SaveSetting(path, "overlay_seconds", Num(overlay));
        Config.SaveSetting(path, "overlay_position", Corners[Math.Max(0, overlayPos.SelectedIndex)]);
        Config.SaveSetting(path, "keep_awake_minutes", Num(awake));
        Config.SaveSetting(path, "charge_pulse_seconds", Num(pulseS));
        Config.SaveSetting(path, "charged_notice", chargedNotice.Checked ? "on" : "off");
        Config.SaveSetting(path, "charged_level", level.ToString());
        if (autoStart.Checked != autoStartWas) a.SetAutoStart(autoStart.Checked);
        return "Saved";
    }

    // Checks and writes the profile names, the Windows key lock and the modes. Returns the message to show, or null if an entry needs fixing.
    string SaveModes()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ModeRow m in modes)
        {
            string n = m.Name.Text.Trim();
            if (n.Length == 0 || n.IndexOf('=') >= 0 || "#;[".IndexOf(n[0]) >= 0) { ShowStatus("Each mode needs a name without = (not starting with # ; or [).", true); m.Name.Focus(); return null; }
            if (!names.Add(n)) { ShowStatus("Two modes are called " + n + ".", true); m.Name.Focus(); return null; }
        }
        for (int i = 0; i < 3; i++)
            if (kbNames[i].Text.Trim().Length == 0) { ShowStatus("Each keyboard profile needs a name.", true); kbNames[i].Focus(); return null; }

        string path = a.ConfigPath;
        Config old = Config.Load(path);   // the games and default as they are on disk now; also creates the file if it is missing
        var c = new Config();
        foreach (ModeRow m in modes) { var mode = new Mode(); mode.Name = m.Name.Text.Trim(); mode.Kb = m.Kb.SelectedIndex; mode.Mouse = m.Slot; mode.Light = m.Light; c.Modes.Add(mode); }
        // Games and the default name their mode, so carry each over to its mode's new name or position. A game whose mode was removed goes too.
        int dropped = 0;
        foreach (KeyValuePair<string, int> g in old.Games)
        {
            int was = g.Value - 1;
            int now = modes.FindIndex(delegate(ModeRow r) { return r.OrigIndex == was; });
            if (now >= 0) c.Games.Add(new KeyValuePair<string, int>(g.Key, now + 1)); else dropped++;
        }
        int def = modes.FindIndex(delegate(ModeRow r) { return r.OrigIndex == old.DefaultMode && old.DefaultMode >= 0; });
        Config.SaveSetting(path, "default", def >= 0 ? c.Modes[def].Name : "");
        var locked = new List<string>();
        for (int i = 0; i < 3; i++) if (winLock[i].Checked) locked.Add((i + 1).ToString());
        Config.SaveSetting(path, "win_lock", string.Join(", ", locked.ToArray()));
        for (int i = 0; i < 3; i++) Config.SaveSetting(path, "name" + (i + 1), kbNames[i].Text.Trim());
        c.LostGames = old.LostGames;
        c.SaveModes(path);
        c.SaveGames(path);
        // Say what the save changed in each mode, so that a value that moved by accident is seen at once.
        var changes = new List<string>();
        for (int i = 0; i < modes.Count; i++)
        {
            int was = modes[i].OrigIndex;
            if (was < 0 || was >= old.Modes.Count) continue;
            Mode before = old.Modes[was], after = c.Modes[i];
            if (before.Kb != after.Kb) changes.Add(after.Name + " keyboard " + (before.Kb > 0 ? old.KbName(before.Kb) : "unchanged") + " → " + (after.Kb > 0 ? kbNames[after.Kb - 1].Text.Trim() : "unchanged"));
            if (before.Light != after.Light) changes.Add(after.Name + " backlight " + LightName(before.Light) + " → " + LightName(after.Light));
            if (before.Mouse != after.Mouse) changes.Add(after.Name + " mouse " + (before.Mouse > 0 ? "slot " + before.Mouse : "unchanged") + " → " + (after.Mouse > 0 ? "slot " + after.Mouse : "unchanged"));
        }
        return "Saved" + (changes.Count > 0 ? ": " + string.Join("; ", changes.ToArray()) : "") + (dropped == 0 ? "" : ". Removed " + dropped + (dropped == 1 ? " game" : " games") + " that used a deleted mode.");
    }
}
