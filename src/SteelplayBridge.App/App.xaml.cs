using System.IO;
using System.Windows;

namespace SteelplayBridge.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "WPF owns Application lifetime; the mutex is disposed in OnExit.")]
public partial class App : Application
{
    private Mutex? instance;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        instance = new Mutex(true, "Local\\NitoControllerStudioPublic", out bool created);
        if (!created) { MessageBox.Show("Nito Controller Studio is already open. Use the existing window.", "Nito Controller Studio"); Shutdown(); return; }
        try
        {
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("Check that your application data folder is writable.\n" + error.Message,
                "Nito Controller Studio", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        base.OnExit(e);
    }
}
