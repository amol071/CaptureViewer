using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace CaptureViewer;

/// <summary>
/// Thread-safe file logger. Writes to a "log" folder next to the app
/// (falls back to %LocalAppData%\CaptureViewer\log if that folder is not writable).
/// One file per day: CaptureViewer_yyyy-MM-dd.log. Files older than 14 days are removed.
/// Logging never blocks the caller: lines are queued and written on a background thread.
/// </summary>
internal static class Log
{
    static readonly BlockingCollection<string> Queue = new(50_000);
    static Thread? writer;
    static int dropped;

    public static string Folder { get; private set; } = "";

    public static void Init()
    {
        Folder = ResolveFolder();
        CleanupOldFiles();
        writer = new Thread(WriterLoop) { IsBackground = true, Name = "Log writer", Priority = ThreadPriority.BelowNormal };
        writer.Start();

        Info("==================================================================");
        Info($"{AppInfo.Name} {AppInfo.Version} starting");
        Info($"OS: {RuntimeInformation.OSDescription}  |  Runtime: {RuntimeInformation.FrameworkDescription}  |  Arch: {RuntimeInformation.ProcessArchitecture}");
        Info($"App folder: {AppContext.BaseDirectory}");
        Info($"Log folder: {Folder}");
        Info($"Settings file: {AppSettings.FilePath}");
    }

    public static void Debug(string message) => Write("DEBUG", message, null);
    public static void Info(string message) => Write("INFO ", message, null);
    public static void Warn(string message, Exception? ex = null) => Write("WARN ", message, ex);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    static void Write(string level, string message, Exception? ex)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] [T{Environment.CurrentManagedThreadId,2}] {message}";
        if (ex != null) line += Environment.NewLine + "    " + ex.ToString().Replace(Environment.NewLine, Environment.NewLine + "    ");
        if (Queue.IsAddingCompleted || !Queue.TryAdd(line)) Interlocked.Increment(ref dropped);
    }

    /// <summary>Path for a separate log file, e.g. the full FFmpeg output of one recording.</summary>
    public static string NewFilePath(string prefix) =>
        Path.Combine(Folder, $"{prefix}_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.log");

    public static void Shutdown()
    {
        Info("Shutting down");
        Queue.CompleteAdding();
        writer?.Join(3000);
    }

    static void WriterLoop()
    {
        StreamWriter? w = null;
        string? day = null;
        try
        {
            foreach (var line in Queue.GetConsumingEnumerable())
            {
                try
                {
                    string today = DateTime.Now.ToString("yyyy-MM-dd");
                    if (today != day || w == null)
                    {
                        w?.Dispose();
                        var stream = new FileStream(Path.Combine(Folder, $"CaptureViewer_{today}.log"),
                            FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                        w = new StreamWriter(stream) { AutoFlush = false };
                        day = today;
                    }

                    int lost = Interlocked.Exchange(ref dropped, 0);
                    if (lost > 0) w.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [WARN ] {lost} log lines were dropped (queue full)");
                    w.WriteLine(line);
                    if (Queue.Count == 0) w.Flush();
                }
                catch
                {
                    try { w?.Dispose(); } catch { }
                    w = null;
                }
            }
        }
        finally
        {
            try { w?.Flush(); w?.Dispose(); } catch { }
        }
    }

    static string ResolveFolder()
    {
        string local = Path.Combine(AppContext.BaseDirectory, "log");
        try
        {
            Directory.CreateDirectory(local);
            string probe = Path.Combine(local, ".write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return local;
        }
        catch
        {
            string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CaptureViewer", "log");
            try { Directory.CreateDirectory(fallback); } catch { }
            return fallback;
        }
    }

    static void CleanupOldFiles()
    {
        try
        {
            foreach (var f in Directory.GetFiles(Folder, "*.log"))
                if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-14)) File.Delete(f);
        }
        catch { }
    }
}
