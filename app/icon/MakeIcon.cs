// Draws the Switchboard icon (a ring in thirds on a dark tile) at each size and writes a multi-size .ico plus a preview PNG.
// Usage: MakeIcon.exe <out.ico> <preview.png>
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

static class MakeIcon
{
    static GraphicsPath Round(RectangleF b, float r)
    {
        float d = r * 2; var gp = new GraphicsPath();
        gp.AddArc(b.X, b.Y, d, d, 180, 90); gp.AddArc(b.Right - d, b.Y, d, d, 270, 90);
        gp.AddArc(b.Right - d, b.Bottom - d, d, d, 0, 90); gp.AddArc(b.X, b.Bottom - d, d, d, 90, 90); gp.CloseFigure();
        return gp;
    }

    static Bitmap Draw(int s)
    {
        var bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            float inset = s >= 48 ? s * 0.03f : 0f;
            var tile = new RectangleF(inset, inset, s - 2 * inset, s - 2 * inset);
            using (GraphicsPath gp = Round(tile, s * 0.22f))
            {
                using (var b = new SolidBrush(Color.FromArgb(28, 29, 35))) g.FillPath(b, gp);
                if (s >= 32) using (var p = new Pen(Color.FromArgb(70, 72, 84), Math.Max(1f, s / 64f))) g.DrawPath(p, gp);
            }
            // A ring in thirds with rounded ends, placed as on the tray icon (headset top, mouse lower right, keyboard lower left):
            // two arcs green and one grey, around a white centre dot.
            float r = s * 0.30f, t = Math.Max(2f, s * 0.115f), dot = s * 0.075f;
            var box = new RectangleF(s / 2f - r, s / 2f - r, 2 * r, 2 * r);
            float[] centres = { 270f, 30f, 150f };
            for (int i = 0; i < 3; i++)
                using (var p = new Pen(i == 2 ? Color.FromArgb(88, 90, 102) : Color.FromArgb(90, 200, 110), t))
                { p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; g.DrawArc(p, box, centres[i] - 34f, 68f); }
            g.FillEllipse(Brushes.White, s / 2f - dot, s / 2f - dot, 2 * dot, 2 * dot);
        }
        return bmp;
    }

    static byte[] Png(Bitmap b) { using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); return ms.ToArray(); } }

    // A classic icon image: 40-byte header, 32-bit pixels bottom-up, then an (empty) 1-bit mask.
    static byte[] Dib(Bitmap b)
    {
        int s = b.Width, maskRow = ((s + 31) / 32) * 4;
        using (var ms = new MemoryStream()) using (var w = new BinaryWriter(ms))
        {
            w.Write(40); w.Write(s); w.Write(s * 2); w.Write((short)1); w.Write((short)32); w.Write(0); w.Write(s * s * 4 + maskRow * s);
            w.Write(0); w.Write(0); w.Write(0); w.Write(0);
            BitmapData d = b.LockBits(new Rectangle(0, 0, s, s), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var row = new byte[s * 4];
            for (int y = s - 1; y >= 0; y--) { Marshal.Copy(new IntPtr(d.Scan0.ToInt64() + y * d.Stride), row, 0, row.Length); w.Write(row); }
            b.UnlockBits(d);
            w.Write(new byte[maskRow * s]);
            return ms.ToArray();
        }
    }

    static void Main(string[] a)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 256 };
        var images = new List<byte[]>();
        foreach (int s in sizes) using (Bitmap b = Draw(s)) images.Add(s == 256 ? Png(b) : Dib(b));
        using (var fs = File.Create(a[0])) using (var w = new BinaryWriter(fs))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] == 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] == 256 ? 0 : sizes[i])); w.Write((byte)0); w.Write((byte)0);
                w.Write((short)1); w.Write((short)32); w.Write(images[i].Length); w.Write(offset);
                offset += images[i].Length;
            }
            foreach (byte[] img in images) w.Write(img);
        }
        // Preview: the large icon, then the small sizes at true size on a light and a dark strip (the two taskbar colours).
        using (var sheet = new Bitmap(560, 300)) using (Graphics g = Graphics.FromImage(sheet))
        {
            g.Clear(Color.FromArgb(243, 243, 243));
            g.FillRectangle(new SolidBrush(Color.FromArgb(32, 32, 32)), 280, 0, 280, 300);
            using (Bitmap big = Draw(256)) { g.DrawImage(big, 12, 22, 256, 256); }
            int[] small = { 48, 32, 24, 16 }; int y = 30;
            foreach (int s in small) using (Bitmap b = Draw(s)) { g.DrawImage(b, 320, y, s, s); g.FillRectangle(new SolidBrush(Color.FromArgb(243, 243, 243)), 420, y - 6, s + 12, s + 12); g.DrawImage(b, 426, y, s, s); y += s + 24; }
            sheet.Save(a[1], ImageFormat.Png);
        }
    }
}
