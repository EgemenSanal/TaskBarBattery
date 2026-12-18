using System.Runtime.InteropServices;
using TaskBarBattery.Devices;
using static TaskBarBattery.Interop.Native;

namespace TaskBarBattery.Tray;

/// <summary>Everything that determines how an icon looks. Equal visuals = no re-render.</summary>
internal readonly record struct IconVisual(DeviceKind Kind, int? Percent, IconStyle Style, int Size, bool LightTaskbar, bool IsAppIcon);

/// <summary>
/// Draws tray icons in memory with GDI. Text is rendered 4x oversized without
/// anti-aliasing and box-filtered down, which gives clean grayscale coverage
/// independent of ClearType / font hinting settings.
/// </summary>
internal static class IconRenderer
{
    private const int S = 4; // supersampling factor

    private static readonly string GlyphFont =
        Environment.OSVersion.Version.Build >= 22000 ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    private readonly record struct Rgb(float R, float G, float B)
    {
        public static Rgb Hex(int v) => new(((v >> 16) & 0xFF) / 255f, ((v >> 8) & 0xFF) / 255f, (v & 0xFF) / 255f);
    }

    private readonly record struct Box(int X0, int Y0, int X1, int Y1)
    {
        public int W => X1 - X0;
        public int H => Y1 - Y0;
        public bool Empty => X1 <= X0 || Y1 <= Y0;
    }

    /// <summary>Green 70-100, yellow 30-69, red 0-29. Darker shades on a light taskbar for contrast.</summary>
    private static Rgb LevelColor(int percent, bool light) =>
        percent >= 70 ? Rgb.Hex(light ? 0x0F7B0F : 0x4CD964) :
        percent >= 30 ? Rgb.Hex(light ? 0x9D5D00 : 0xFFC83D) :
                        Rgb.Hex(light ? 0xC42B1C : 0xFF5F52);

    private static Rgb Foreground(bool light) => light ? Rgb.Hex(0x1F1F1F) : Rgb.Hex(0xFFFFFF);

    public static string Glyph(DeviceKind kind) => kind switch
    {
        DeviceKind.Mouse => "\uE962",
        DeviceKind.Keyboard => "\uE765",
        DeviceKind.Headphones => "\uE7F6",
        DeviceKind.Headset => "\uE95B",
        DeviceKind.Controller => "\uE7FC",
        DeviceKind.Speaker => "\uE7F5",
        DeviceKind.Pen => "\uEDC6",
        DeviceKind.Phone => "\uE8EA",
        _ => "\uE702", // Bluetooth
    };

    /// <summary>Returns an HICON the caller must DestroyIcon.</summary>
    public static IntPtr Render(IconVisual v)
    {
        int n = Math.Max(16, v.Size);
        var px = new float[n * n * 4]; // premultiplied RGBA
        var fg = Foreground(v.LightTaskbar);

        if (v.IsAppIcon)
            DrawAppIcon(px, n, fg);
        else if (v.Style == IconStyle.Percentage && v.Percent is int p)
            DrawPercentage(px, n, p, v.LightTaskbar);
        else
            DrawDevicePicture(px, n, v.Kind, v.Percent, v.LightTaskbar, fg);

        return CreateIcon(px, n);
    }

    // ---- Layouts -----------------------------------------------------------

    private static void DrawPercentage(float[] px, int n, int percent, bool light)
    {
        int pad = Math.Max(1, (int)MathF.Round(n * 0.10f));
        var cov = FitText(percent.ToString(), "Segoe UI", 700, n, 0, pad, n, n - 2 * pad, squeeze: true);
        Paint(px, cov, LevelColor(percent, light), 1f);
    }

    private static void DrawDevicePicture(float[] px, int n, DeviceKind kind, int? percent, bool light, Rgb fg)
    {
        int barH = Math.Max(2, (int)MathF.Round(n / 8f));
        int gap = Math.Max(1, (int)MathF.Round(n / 16f));
        int glyphH = n - barH - gap;

        var cov = FitText(Glyph(kind), GlyphFont, 400, n, 0, 0, n, glyphH, squeeze: false);
        Paint(px, cov, fg, 1f);

        int y0 = n - barH;
        FillRect(px, n, 0, y0, n, n, fg, 0.30f); // track
        if (percent is int p && p > 0)
        {
            int w = Math.Max(1, (int)MathF.Round(n * p / 100f));
            FillRect(px, n, 0, y0, w, n, LevelColor(p, light), 1f);
        }
    }

    /// <summary>A plain battery outline, used when no device icons are shown.</summary>
    private static void DrawAppIcon(float[] px, int n, Rgb fg)
    {
        int t = Math.Max(1, n / 16);
        int x0 = 1, x1 = n - 1 - Math.Max(2, n / 8);
        int y0 = (int)(n * 0.28f), y1 = n - y0;
        FillRect(px, n, x0, y0, x1, y0 + t, fg, 1);          // top
        FillRect(px, n, x0, y1 - t, x1, y1, fg, 1);          // bottom
        FillRect(px, n, x0, y0, x0 + t, y1, fg, 1);          // left
        FillRect(px, n, x1 - t, y0, x1, y1, fg, 1);          // right
        int ny0 = y0 + (y1 - y0) / 3, ny1 = y1 - (y1 - y0) / 3;
        FillRect(px, n, x1, ny0, n - 1, ny1, fg, 1);         // terminal
        int inset = t + Math.Max(1, n / 16);
        FillRect(px, n, x0 + inset, y0 + inset, x0 + inset + (x1 - x0 - 2 * inset) * 6 / 10, y1 - inset, fg, 0.85f);
    }

    // ---- Compositing -------------------------------------------------------

    private static void Paint(float[] px, float[] cov, Rgb c, float opacity)
    {
        for (int i = 0; i < cov.Length; i++)
        {
            float a = cov[i] * opacity;
            if (a <= 0f) continue;
            int k = i * 4;
            float inv = 1f - a;
            px[k] = c.R * a + px[k] * inv;
            px[k + 1] = c.G * a + px[k + 1] * inv;
            px[k + 2] = c.B * a + px[k + 2] * inv;
            px[k + 3] = a + px[k + 3] * inv;
        }
    }

    private static void FillRect(float[] px, int n, int x0, int y0, int x1, int y1, Rgb c, float opacity)
    {
        x0 = Math.Clamp(x0, 0, n); x1 = Math.Clamp(x1, 0, n);
        y0 = Math.Clamp(y0, 0, n); y1 = Math.Clamp(y1, 0, n);
        float inv = 1f - opacity;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int k = (y * n + x) * 4;
                px[k] = c.R * opacity + px[k] * inv;
                px[k + 1] = c.G * opacity + px[k + 1] * inv;
                px[k + 2] = c.B * opacity + px[k + 2] * inv;
                px[k + 3] = opacity + px[k + 3] * inv;
            }
    }

    // ---- Text --------------------------------------------------------------

    /// <summary>
    /// Renders text so its ink fits inside (tx, ty, tw, th) of an n-by-n icon, centered.
    /// squeeze: narrow the font horizontally instead of shrinking it (for "100").
    /// </summary>
    private static float[] FitText(string text, string face, int weight, int n, int tx, int ty, int tw, int th, bool squeeze)
    {
        int canvas = n * S * 2;
        int tW = tw * S, tH = th * S;
        int h = (int)(tH * 1.5f);
        int w = squeeze ? h / 2 : 0;

        byte[] mask = Array.Empty<byte>();
        Box box = default;
        for (int i = 0; i < 16; i++)
        {
            mask = RenderMask(text, face, weight, h, w, canvas);
            box = InkBox(mask, canvas);
            if (box.Empty) return new float[n * n];

            bool tooTall = box.H > tH, tooWide = box.W > tW;
            if (!tooTall && !tooWide) break;

            if (tooTall)
            {
                if (squeeze) w = Math.Max(1, w * tH / box.H);
                h = Math.Max(1, Math.Min(h * tH / box.H, h - 1));
            }
            else if (squeeze)
                w = Math.Max(1, Math.Min(w * tW / box.W, w - 1));
            else
                h = Math.Max(1, Math.Min(h * tW / box.W, h - 1));
        }

        // Center the ink box in the target rect, then box-filter down by S.
        int shiftX = tx * S + (tW - box.W) / 2 - box.X0;
        int shiftY = ty * S + (tH - box.H) / 2 - box.Y0;
        var cov = new float[n * n];
        const float norm = 1f / (255f * S * S);
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                int sum = 0;
                for (int sy = 0; sy < S; sy++)
                {
                    int hy = y * S + sy - shiftY;
                    if ((uint)hy >= (uint)canvas) continue;
                    for (int sx = 0; sx < S; sx++)
                    {
                        int hx = x * S + sx - shiftX;
                        if ((uint)hx >= (uint)canvas) continue;
                        sum += mask[hy * canvas + hx];
                    }
                }
                cov[y * n + x] = sum * norm;
            }
        return cov;
    }

    /// <summary>White text on black in a 32bpp DIB; returns one byte of coverage per pixel.</summary>
    private static byte[] RenderMask(string text, string face, int weight, int height, int width, int canvas)
    {
        var bmi = DibHeader(canvas);
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        IntPtr dib = CreateDIBSection(dc, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
        IntPtr oldBmp = SelectObject(dc, dib);
        IntPtr font = CreateFontW(-height, width, 0, 0, weight, 0, 0, 0, DEFAULT_CHARSET, OUT_TT_PRECIS, 0, NONANTIALIASED_QUALITY, 0, face);
        IntPtr oldFont = SelectObject(dc, font);
        try
        {
            SetTextColor(dc, 0x00FFFFFF);
            SetBkMode(dc, TRANSPARENT);
            var rect = new RECT { Left = 0, Top = 0, Right = canvas, Bottom = canvas };
            DrawTextW(dc, text, text.Length, ref rect, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX | DT_NOCLIP);
            GdiFlush();

            var raw = new byte[canvas * canvas * 4];
            Marshal.Copy(bits, raw, 0, raw.Length);
            var mask = new byte[canvas * canvas];
            for (int i = 0; i < mask.Length; i++) mask[i] = raw[i * 4 + 1]; // green channel
            return mask;
        }
        finally
        {
            SelectObject(dc, oldFont);
            DeleteObject(font);
            SelectObject(dc, oldBmp);
            DeleteObject(dib);
            DeleteDC(dc);
        }
    }

    private static Box InkBox(byte[] m, int c)
    {
        int x0 = c, y0 = c, x1 = 0, y1 = 0;
        for (int y = 0; y < c; y++)
        {
            int row = y * c;
            for (int x = 0; x < c; x++)
            {
                if (m[row + x] < 128) continue;
                if (x < x0) x0 = x;
                if (x >= x1) x1 = x + 1;
                if (y < y0) y0 = y;
                y1 = y + 1;
            }
        }
        return new Box(x0, y0, x1, y1);
    }

    // ---- HICON -------------------------------------------------------------

    private static BITMAPINFO DibHeader(int n) => new()
    {
        bmiHeader = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = n,
            biHeight = -n, // top-down
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0, // BI_RGB
        },
    };

    private static IntPtr CreateIcon(float[] px, int n)
    {
        // Icons use straight (non-premultiplied) BGRA.
        var bytes = new byte[n * n * 4];
        for (int i = 0; i < n * n; i++)
        {
            float a = px[i * 4 + 3];
            if (a <= 0f) continue;
            float inv = 1f / a;
            bytes[i * 4 + 0] = ToByte(px[i * 4 + 2] * inv);
            bytes[i * 4 + 1] = ToByte(px[i * 4 + 1] * inv);
            bytes[i * 4 + 2] = ToByte(px[i * 4 + 0] * inv);
            bytes[i * 4 + 3] = ToByte(a);
        }

        var bmi = DibHeader(n);
        IntPtr color = CreateDIBSection(IntPtr.Zero, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
        Marshal.Copy(bytes, 0, bits, bytes.Length);
        IntPtr mask = CreateBitmap(n, n, 1, 1, new byte[(n + 15) / 16 * 2 * n]);
        try
        {
            var info = new ICONINFO { fIcon = 1, hbmMask = mask, hbmColor = color };
            return CreateIconIndirect(ref info);
        }
        finally
        {
            DeleteObject(mask);
            DeleteObject(color);
        }
    }

    private static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
}
