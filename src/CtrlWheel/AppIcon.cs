using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace CtrlWheel;

/// <summary>
/// The tray icon and the exe icon, both taken from CtrlWheel.png. The flat black around the disk
/// is cleared so the mark sits on the tray; the black lettering on the disk stays.
/// </summary>
internal static class AppIcon
{
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);

    public static string Version =>
        typeof(AppIcon).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "";

    public static Bitmap Draw(int size)
    {
        using var raw = LoadPng();
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            g.DrawImage(raw, 0, 0, size, size);
        }
        KnockOutBackground(bmp);
        return bmp;
    }

    static Bitmap LoadPng()
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("CtrlWheel.png")
            ?? throw new InvalidOperationException("CtrlWheel.png is not in the assembly.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        copy.Position = 0;
        using var loaded = new Bitmap(copy);
        return new Bitmap(loaded);
    }

    /// <summary>Clears near-black pixels that touch the edge. Black inside the disk is left alone.</summary>
    static void KnockOutBackground(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int stride = data.Stride;
            var bytes = new byte[stride * h];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            bool Dark(int i) => bytes[i] < 22 && bytes[i + 1] < 22 && bytes[i + 2] < 22;
            var seen = new bool[w * h];
            var q = new Queue<int>();
            void Try(int x, int y)
            {
                if ((uint)x >= (uint)w || (uint)y >= (uint)h) return;
                int p = y * w + x;
                if (seen[p]) return;
                int i = y * stride + x * 4;
                if (!Dark(i)) return;
                seen[p] = true;
                bytes[i + 3] = 0;
                q.Enqueue(p);
            }
            for (int x = 0; x < w; x++) { Try(x, 0); Try(x, h - 1); }
            for (int y = 0; y < h; y++) { Try(0, y); Try(w - 1, y); }
            while (q.Count > 0)
            {
                int p = q.Dequeue();
                int x = p % w, y = p / w;
                Try(x + 1, y); Try(x - 1, y); Try(x, y + 1); Try(x, y - 1);
            }
            Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
        }
        finally { bmp.UnlockBits(data); }
    }

    /// <summary>The tray icon at the size Windows wants for this screen's scaling.</summary>
    public static Icon Tray()
    {
        int size = Math.Max(16, System.Windows.Forms.SystemInformation.SmallIconSize.Width);
        using var bmp = Draw(size);
        var handle = bmp.GetHicon();
        using var temp = Icon.FromHandle(handle);
        var icon = (Icon)temp.Clone();
        DestroyIcon(handle);
        return icon;
    }

    /// <summary>Writes a multi-size .ico (PNG-compressed entries, Vista and later).</summary>
    public static void Export(string path)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
        var pngs = sizes.Select(s =>
        {
            using var bmp = Draw(s);
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }).ToArray();
        using var f = File.Create(path);
        using var w = new BinaryWriter(f);
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
            w.Write(pngs[i].Length); w.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
    }
}
