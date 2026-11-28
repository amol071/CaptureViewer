namespace CaptureViewer;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();

        var settings = AppSettings.Load();

        SplashForm? splash = null;
        if (settings.ShowSplash)
        {
            splash = new SplashForm();
            splash.Show();
            splash.Refresh();
        }

        Application.Run(new MainForm(settings, splash));
    }
}
