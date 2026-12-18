namespace CaptureViewer;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        Log.Init();

        // Log every crash instead of losing it
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            Log.Error("Unhandled UI exception", e.Exception);
            // An "always on top" window would cover this message and make the app look frozen
            var pinned = Application.OpenForms.Cast<Form>().Where(f => f.TopMost).ToList();
            foreach (var f in pinned) f.TopMost = false;
            MessageBox.Show("Something went wrong:\n\n" + e.Exception.Message + "\n\nDetails were written to the log folder:\n" + Log.Folder,
                AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            foreach (var f in pinned) if (!f.IsDisposed) f.TopMost = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Error("Fatal unhandled exception" + (e.IsTerminating ? " (app terminating)" : ""), e.ExceptionObject as Exception);
            if (e.IsTerminating) Log.Shutdown();
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("Unobserved task exception", e.Exception);
            e.SetObserved();
        };

        try
        {
            ApplicationConfiguration.Initialize();

            var settings = AppSettings.Load();
            Theme.Apply(ThemePalette.Find(settings.ThemeName));
            Log.Info($"Theme: {Theme.Current.Name}");

            SplashForm? splash = null;
            if (settings.ShowSplash)
            {
                splash = new SplashForm();
                splash.Show();
                splash.Refresh();
            }

            Application.Run(new MainForm(settings, splash));
        }
        catch (Exception ex)
        {
            Log.Error("Startup failed", ex);
            MessageBox.Show("Capture Viewer could not start:\n\n" + ex.Message + "\n\nDetails are in:\n" + Log.Folder,
                AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            Log.Shutdown();
        }
    }
}
