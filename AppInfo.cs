using System.Reflection;

namespace CaptureViewer;

/// <summary>Static app details shown in the splash and About window. Edit the constants to change them.</summary>
internal static class AppInfo
{
    public const string Name = "Capture Viewer";
    public const string Tagline = "Low-latency capture card viewer for Windows";
    public const string Developer = "Amol Vyavaharkar";
    public const string GitHubProfile = "https://github.com/amol071";
    public const string RepositoryUrl = "https://github.com/amol071/CaptureViewer";

    // Updates: the app asks this URL for the newest release and offers to install it.
    // Publish a GitHub release tagged "v1.3.0" (etc.) with the Setup .exe attached.
    public const string UpdateApiUrl = "https://api.github.com/repos/amol071/CaptureViewer/releases/latest";
    public const string DownloadPageUrl = RepositoryUrl + "/releases/latest";

    static readonly Assembly Asm = typeof(AppInfo).Assembly;

    public static string Version
    {
        get
        {
            var v = Asm.GetName().Version;
            return v == null ? "1.0.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
    }

    public static string LibraryVersion(Type t) => t.Assembly.GetName().Version?.ToString(3) ?? "?";

    public static Icon LoadIcon()
    {
        using var s = Asm.GetManifestResourceStream("app.ico");
        return s != null ? new Icon(s) : (Icon)SystemIcons.Application.Clone();
    }

    public static Image? LoadLogo()
    {
        using var s = Asm.GetManifestResourceStream("logo.png");
        if (s == null) return null;
        using var img = Image.FromStream(s);
        return new Bitmap(img);
    }
}
