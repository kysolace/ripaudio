using System.Windows;
using Velopack;
using Velopack.Sources;

namespace ripAudio;

public partial class App : Application
{
    private const string RepositoryUrl =
        "https://github.com/kysolace/ripaudio";

    [STAThread]
    private static void Main(string[] args)
    {
        // Handle Velopack installation and update hooks first.
        VelopackApp.Build().Run();

        // Start the WPF application.
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var window = new MainWindow();
        MainWindow = window;
        window.Show();

        // Check for application updates in the background.
        _ = CheckForUpdatesAsync();
    }

    private async Task CheckForUpdatesAsync()
    {
        try
        {
            var manager = new UpdateManager(
                new GithubSource(RepositoryUrl, null, false));

            // Don't attempt updates when running outside
            // a Velopack installation.
            if (!manager.IsInstalled)
                return;

            var update = await manager.CheckForUpdatesAsync();

            if (update is null)
                return;

            // "ripAudio." is needed: MainWindow alone means the property here.
            if (MainWindow is not ripAudio.MainWindow window)
                return;

            var install = await window.ShowDialogAsync(
                "Update available",
                "A new version of ripAudio is available. Would you like to download and install it now?",
                primary: "Update",
                secondary: "Later");

            if (!install)
                return;

            await window.ShowDialogAsync(
                "Updating ripAudio",
                "The update will download after you press OK. ripAudio will restart automatically when it is ready.");

            await manager.DownloadUpdatesAsync(update);

            manager.ApplyUpdatesAndRestart(update);
        }
        catch
        {
            // An unavailable update server should not prevent
            // ripAudio from launching or downloading media.
        }
    }
}
