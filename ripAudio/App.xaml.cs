using System.Windows;
using Velopack;

namespace ripAudio;

public partial class App : Application
{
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

        // Initialize the in-app updater.
        window.InitializeUpdater();
    }
}
