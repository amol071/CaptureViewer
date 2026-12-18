using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace CaptureViewer;

/// <summary>A newer release published on the update website.</summary>
internal sealed record UpdateInfo(
    Version Version,
    string Tag,
    string Name,
    string Notes,
    string PageUrl,
    string? InstallerUrl,
    string? InstallerName,
    long InstallerSize,
    string? Sha256,
    DateTimeOffset? Published,
    bool Critical);

/// <summary>
/// Checks GitHub Releases for a newer version, downloads the installer and runs it.
/// Publish a release with a tag like "v1.3.0" and attach CaptureViewer-Setup-1.3.0.exe to it.
/// Put [critical] anywhere in the release notes (or title) to show the update popup on top;
/// otherwise users only get a quiet in-app notice.
/// </summary>
internal static class Updater
{
    static readonly HttpClient Http = CreateClient();
    public const string CriticalMarker = "[critical]";

    static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("CaptureViewer", AppInfo.Version));
        return http;
    }

    public static Version CurrentVersion => ParseVersion(AppInfo.Version) ?? new Version(0, 0, 0);

    /// <summary>"v1.2.3", "1.2.3" or "1.2" to a Version (missing parts become 0). Null if it is not a version.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text.Trim().TrimStart('v', 'V');
        int cut = s.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut > 0) s = s[..cut];
        if (!Version.TryParse(s.Contains('.') ? s : s + ".0", out var v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    /// <summary>Returns the latest release if it is newer than this build, otherwise null. Throws on network errors.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        // CAPTUREVIEWER_UPDATE_URL lets you test against a fake release feed
        string api = Environment.GetEnvironmentVariable("CAPTUREVIEWER_UPDATE_URL") is { Length: > 0 } over ? over : AppInfo.UpdateApiUrl;
        using var req = new HttpRequestMessage(HttpMethod.Get, api);
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        using var resp = await Http.SendAsync(req, timeout.Token).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            Log.Info("Update check: no releases published yet");
            return null;
        }
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
        var root = doc.RootElement;

        string tag = Str(root, "tag_name") ?? "";
        var latest = ParseVersion(tag);
        if (latest == null)
        {
            Log.Warn($"Update check: latest release tag '{tag}' is not a version number");
            return null;
        }
        Log.Info($"Update check: latest {latest}, running {CurrentVersion}");
        if (latest <= CurrentVersion) return null;

        string? url = null, name = null, sha = null;
        long size = 0;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            // Prefer an asset named like the installer, otherwise any .exe
            var exes = assets.EnumerateArray()
                .Where(a => (Str(a, "name") ?? "").EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                .OrderBy(a => (Str(a, "name") ?? "").Contains("setup", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ToList();
            if (exes.Count > 0)
            {
                var a = exes[0];
                url = Str(a, "browser_download_url");
                name = Str(a, "name");
                size = a.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var n) ? n : 0;
                var digest = Str(a, "digest");
                if (digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) sha = digest[7..];
            }
        }
        if (url != null && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) url = null;

        DateTimeOffset? published = DateTimeOffset.TryParse(Str(root, "published_at"), out var p) ? p : null;
        string page = Str(root, "html_url") ?? AppInfo.DownloadPageUrl;
        if (!page.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) page = AppInfo.DownloadPageUrl;

        string title = Str(root, "name") is { Length: > 0 } n2 ? n2 : "Version " + latest;
        string body = Str(root, "body") ?? "";
        bool critical = body.Contains(CriticalMarker, StringComparison.OrdinalIgnoreCase) ||
                        title.Contains(CriticalMarker, StringComparison.OrdinalIgnoreCase);
        body = System.Text.RegularExpressions.Regex.Replace(body, System.Text.RegularExpressions.Regex.Escape(CriticalMarker), "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        title = System.Text.RegularExpressions.Regex.Replace(title, System.Text.RegularExpressions.Regex.Escape(CriticalMarker), "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        Log.Info($"Update {latest} found" + (critical ? " (critical)" : ""));

        return new UpdateInfo(latest, tag, title, body, page, url, name, size, sha, published, critical);
    }

    static string? Str(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Downloads the installer to a temp folder, reporting 0..1 progress, and verifies its SHA-256 when known.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double> progress, CancellationToken ct)
    {
        if (info.InstallerUrl == null) throw new InvalidOperationException("This release has no installer attached.");

        string dir = Path.Combine(Path.GetTempPath(), "CaptureViewer-Update");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, SafeName(info.InstallerName ?? $"CaptureViewer-Setup-{info.Version}.exe"));
        string part = file + ".part";

        Log.Info($"Downloading update {info.Version} from {info.InstallerUrl}");
        using (var resp = await Http.GetAsync(info.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? info.InstallerSize;
            await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true);
            var buffer = new byte[1 << 16];
            long read = 0;
            int n;
            while ((n = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                read += n;
                if (total > 0) progress.Report(Math.Min(1.0, (double)read / total));
            }
        }

        if (info.Sha256 != null)
        {
            string actual;
            await using (var fs = File.OpenRead(part))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false));
            if (!actual.Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(part);
                throw new InvalidDataException("The downloaded file is damaged (checksum mismatch). Please try again.");
            }
        }

        File.Move(part, file, overwrite: true);
        Log.Info($"Update downloaded: {file}");
        return file;
    }

    static string SafeName(string name)
    {
        name = Path.GetFileName(name);
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : name + ".exe";
    }

    /// <summary>Starts the installer. It upgrades in place and reopens the app when done; the caller must exit.</summary>
    public static void RunInstaller(string path)
    {
        Log.Info($"Starting installer: {path}");
        Process.Start(new ProcessStartInfo(path)
        {
            // Inno Setup: progress window only, close the running app, reopen it afterwards
            Arguments = "/SILENT /SP- /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS",
            UseShellExecute = true
        });
    }

    public static void OpenPage(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn("Could not open " + url, ex); }
    }

    /// <summary>Turns GitHub markdown release notes into readable plain text.</summary>
    public static string PlainNotes(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "No release notes were provided.";
        var lines = markdown.Replace("\r\n", "\n").Split('\n').Select(l =>
        {
            var t = l.TrimEnd();
            var trimmed = t.TrimStart();
            if (trimmed.StartsWith('#')) t = trimmed.TrimStart('#').Trim();
            else if (trimmed.StartsWith("- ") || trimmed.StartsWith("* "))
                t = new string(' ', t.Length - trimmed.Length) + "• " + trimmed[2..];
            return t.Replace("**", "").Replace("__", "").Replace("`", "");
        });
        return string.Join("\r\n", lines).Trim();
    }
}
