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

    static readonly Assembly Asm = typeof(AppInfo).Assembly;

    public static string Version
    {
        get
        {
            var v = Asm.GetName().Version;
            return v == null ? "1.0.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
    }

    // Filled in at build time by the AddBuildMetadata target in CaptureViewer.csproj
    public static string GitCommit => Metadata("GitCommit");
    public static string GitBranch => Metadata("GitBranch");
    public static string BuildDate => Metadata("BuildDate");

    static string Metadata(string key)
    {
        var value = Asm.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value;
        return string.IsNullOrWhiteSpace(value) ? "n/a" : value.Trim();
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
