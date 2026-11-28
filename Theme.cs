using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace CaptureViewer;

internal static class Theme
{
    public static readonly Color Background    = Color.FromArgb(11, 11, 13);
    public static readonly Color Surface       = Color.FromArgb(24, 24, 28);
    public static readonly Color SurfaceRaised = Color.FromArgb(34, 34, 40);
    public static readonly Color Hover         = Color.FromArgb(46, 46, 54);
    public static readonly Color Pressed       = Color.FromArgb(60, 60, 70);
    public static readonly Color Border        = Color.FromArgb(52, 52, 60);
    public static readonly Color Text          = Color.FromArgb(242, 242, 246);
    public static readonly Color TextDim       = Color.FromArgb(146, 146, 158);
    public static readonly Color Accent        = Color.FromArgb(108, 99, 255);
    public static readonly Color AccentHover   = Color.FromArgb(128, 120, 255);
    public static readonly Color AccentPressed = Color.FromArgb(88, 80, 230);
    public static readonly Color Live          = Color.FromArgb(244, 63, 94);
    public static readonly Color Warning       = Color.FromArgb(251, 191, 36);
    public static readonly Color Meter         = Color.FromArgb(52, 211, 153);

    static readonly string UiFamily   = Pick("Segoe UI Variable Text", "Segoe UI");
    static readonly string BoldFamily = Pick("Segoe UI Semibold", "Segoe UI");
    static readonly string IconFamily = Pick("Segoe Fluent Icons", "Segoe MDL2 Assets");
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

internal static class Glyphs
{
    public const string Play = "";
    public const string Stop = "";
    public const string Settings = "";
    public const string FullScreen = "";
    public const string BackToWindow = "";
    public const string Volume = "";
    public const string Mute = "";
    public const string Refresh = "";
    public const string Minus = "";
    public const string Plus = "";
    public const string Video = "";
}

internal static class Native
{
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    static extern int SetWindowTheme(IntPtr hwnd, string? appName, string? idList);

    public static void DarkTitleBar(IntPtr h)
    {
        int on = 1;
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

    public static void DarkControl(IntPtr h, string theme = "DarkMode_Explorer") => SetWindowTheme(h, theme, null);
}
