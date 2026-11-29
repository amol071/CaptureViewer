using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace CaptureViewer;

/// <summary>A complete colour set. All UI colours come from the active palette.</summary>
internal sealed record ThemePalette(
    string Name, bool IsDark,
    Color Background, Color Surface, Color SurfaceRaised, Color Hover, Color Pressed, Color Border,
    Color Text, Color TextDim, Color Accent, Color AccentHover, Color AccentPressed, Color Bar)
{
    public Color Live { get; init; } = Color.FromArgb(244, 63, 94);
    public Color Warning { get; init; } = Color.FromArgb(251, 191, 36);
    public Color Meter { get; init; } = Color.FromArgb(52, 211, 153);

    static Color C(int r, int g, int b) => Color.FromArgb(r, g, b);

    public static readonly ThemePalette Midnight = new("Midnight", true,
        C(11, 11, 13), C(24, 24, 28), C(34, 34, 40), C(46, 46, 54), C(60, 60, 70), C(52, 52, 60),
        C(242, 242, 246), C(146, 146, 158), C(108, 99, 255), C(128, 120, 255), C(88, 80, 230), C(19, 19, 23));

    public static readonly ThemePalette Ocean = new("Ocean", true,
        C(8, 13, 20), C(17, 26, 38), C(25, 37, 53), C(34, 50, 70), C(45, 64, 88), C(40, 58, 80),
        C(236, 244, 252), C(138, 160, 184), C(14, 165, 233), C(56, 189, 248), C(2, 132, 199), C(13, 20, 30));

    public static readonly ThemePalette Emerald = new("Emerald", true,
        C(9, 13, 11), C(19, 27, 23), C(27, 38, 32), C(37, 51, 43), C(48, 66, 56), C(43, 60, 50),
        C(236, 248, 241), C(140, 166, 152), C(16, 185, 129), C(52, 211, 153), C(5, 150, 105), C(14, 20, 17));

    public static readonly ThemePalette Sunset = new("Sunset", true,
        C(16, 10, 12), C(30, 20, 24), C(42, 28, 33), C(56, 38, 44), C(72, 48, 56), C(66, 44, 51),
        C(250, 240, 242), C(176, 150, 156), C(249, 115, 22), C(251, 146, 60), C(234, 88, 12), C(23, 15, 18));

    public static readonly ThemePalette Rose = new("Rose", true,
        C(14, 10, 14), C(28, 21, 28), C(39, 29, 39), C(53, 40, 53), C(68, 52, 68), C(62, 46, 62),
        C(250, 240, 248), C(172, 150, 168), C(236, 72, 153), C(244, 114, 182), C(219, 39, 119), C(21, 15, 21));

    public static readonly ThemePalette Graphite = new("Graphite", true,
        C(12, 12, 12), C(26, 26, 26), C(36, 36, 36), C(48, 48, 48), C(62, 62, 62), C(54, 54, 54),
        C(240, 240, 240), C(150, 150, 150), C(120, 120, 128), C(150, 150, 158), C(96, 96, 104), C(20, 20, 20));

    public static readonly ThemePalette Light = new("Light", false,
        C(243, 244, 247), C(255, 255, 255), C(236, 237, 242), C(226, 228, 235), C(212, 215, 224), C(214, 217, 225),
        C(20, 22, 28), C(100, 106, 120), C(99, 102, 241), C(79, 70, 229), C(67, 56, 202), C(255, 255, 255));

    public static readonly ThemePalette[] All = { Midnight, Ocean, Emerald, Sunset, Rose, Graphite, Light };

    public static ThemePalette Find(string? name) =>
        All.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? Midnight;
}

internal static class Theme
{
    public static ThemePalette Current { get; private set; } = ThemePalette.Midnight;

    public static bool IsDark => Current.IsDark;
    public static Color Background => Current.Background;
    public static Color Surface => Current.Surface;
    public static Color SurfaceRaised => Current.SurfaceRaised;
    public static Color Hover => Current.Hover;
    public static Color Pressed => Current.Pressed;
    public static Color Border => Current.Border;
    public static Color Text => Current.Text;
    public static Color TextDim => Current.TextDim;
    public static Color Accent => Current.Accent;
    public static Color AccentHover => Current.AccentHover;
    public static Color AccentPressed => Current.AccentPressed;
    public static Color Bar => Current.Bar;
    public static Color Live => Current.Live;
    public static Color Warning => Current.Warning;
    public static Color Meter => Current.Meter;

    public static void Apply(ThemePalette palette) => Current = palette;

    public static readonly string UiFamily   = Pick("Segoe UI Variable Text", "Segoe UI");
    public static readonly string BoldFamily = Pick("Segoe UI Semibold", "Segoe UI");
    public static readonly string IconFamily = Pick("Segoe Fluent Icons", "Segoe MDL2 Assets");
    static readonly float DpiScale = GetDpiScale();

    public static Font Ui(float size) => new(UiFamily, size);
    public static Font UiBold(float size) => new(BoldFamily, size);
    public static Font Icons(float size) => new(IconFamily, size);

    /// <summary>Scale a 96-dpi pixel value to the current display.</summary>
    public static int S(int px) => (int)Math.Round(px * DpiScale);

    public static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    static string Pick(params string[] names)
    {
        using var fonts = new InstalledFontCollection();
        foreach (var n in names)
            if (fonts.Families.Any(f => f.Name.Equals(n, StringComparison.OrdinalIgnoreCase))) return n;
        return names[^1];
    }

    static float GetDpiScale()
    {
        try { using var g = Graphics.FromHwnd(IntPtr.Zero); return g.DpiX / 96f; }
        catch { return 1f; }
    }
}

/// <summary>Segoe Fluent Icons / Segoe MDL2 Assets code points.</summary>
internal static class Glyphs
{
    public const string Play = "\uE768";
    public const string Stop = "\uE71A";
    public const string Settings = "\uE713";
    public const string FullScreen = "\uE740";
    public const string BackToWindow = "\uE73F";
    public const string Volume = "\uE767";
    public const string Mute = "\uE74F";
    public const string Refresh = "\uE72C";
    public const string Minus = "\uE738";
    public const string Plus = "\uE710";
    public const string Video = "\uE714";
    public const string Pin = "\uE718";
    public const string Info = "\uE946";
    public const string Audio = "\uE8D6";
    public const string Display = "\uE7F4";
    public const string Power = "\uE7E8";
    public const string Link = "\uE71B";
    public const string Copy = "\uE8C8";
    public const string Close = "\uE711";
    public const string Check = "\uE73E";
    public const string Folder = "\uE8B7";
    public const string Camera = "\uE722";
    public const string Record = "\uE7C8";
    public const string Keyboard = "\uE765";
    public const string Palette = "\uE790";
    public const string Download = "\uE896";
    public const string Save = "\uE74E";
}

internal static class ColorUtil
{
    public static Color Blend(Color a, Color b, float t) => Color.FromArgb(
        (int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t),
        (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
}

internal static class Native
{
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    static extern int SetWindowTheme(IntPtr hwnd, string? appName, string? idList);

    /// <summary>Dark or light title bar to match the active theme.</summary>
    public static void DarkTitleBar(IntPtr h)
    {
        int on = Theme.IsDark ? 1 : 0;
        if (DwmSetWindowAttribute(h, 20, ref on, 4) != 0) // DWMWA_USE_IMMERSIVE_DARK_MODE
            DwmSetWindowAttribute(h, 19, ref on, 4);      // older Windows 10 builds
    }

    /// <summary>Windows 11 rounded corners. Returns false on Windows 10.</summary>
    public static bool RoundCorners(IntPtr h)
    {
        int round = 2; // DWMWCP_ROUND
        return DwmSetWindowAttribute(h, 33, ref round, 4) == 0;
    }

    public static void BorderColor(IntPtr h, Color c)
    {
        int v = c.R | (c.G << 8) | (c.B << 16);
        DwmSetWindowAttribute(h, 34, ref v, 4); // DWMWA_BORDER_COLOR (Win11)
    }

    public static void CaptionColor(IntPtr h, Color c)
    {
        int v = c.R | (c.G << 8) | (c.B << 16);
        DwmSetWindowAttribute(h, 35, ref v, 4); // DWMWA_CAPTION_COLOR (Win11)
    }

    /// <summary>Dark scrollbars/dropdowns for dark themes; normal visuals for light themes.</summary>
    public static void DarkControl(IntPtr h, string theme = "DarkMode_Explorer") =>
        SetWindowTheme(h, Theme.IsDark ? theme : "Explorer", null);

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [DllImport("user32.dll")]
    static extern IntPtr WindowFromPoint(POINT p);

    [DllImport("user32.dll")]
    static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    /// <summary>Top-level window under a screen point (child windows such as the video resolve to their root).</summary>
    public static IntPtr RootWindowAt(Point screenPoint)
    {
        var h = WindowFromPoint(new POINT { X = screenPoint.X, Y = screenPoint.Y });
        return h == IntPtr.Zero ? IntPtr.Zero : GetAncestor(h, 2); // GA_ROOT
    }
}
