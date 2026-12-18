using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;

namespace SnapStep.Studio;

public partial class App : Application
{
    private LocalProfile? profile;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool mcp = e.Args is ["--mcp"];
        bool project = e.Args.Length == 1 && e.Args[0].EndsWith(ProjectFile.Extension, StringComparison.OrdinalIgnoreCase);
        if ((e.Args.Length != 0 && !mcp && !project) || (mcp && (!Console.IsInputRedirected || !Console.IsOutputRedirected)))
        {
            Shutdown(2);
            return;
        }
        try
        {
#if SNAPSTEP_STARTUP_PROBE
            profile = new LocalProfile(Path.Combine(AppContext.BaseDirectory, "benchmark-profile"));
#else
            profile = new LocalProfile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SnapStep", "AssistantPreview"));
#endif
            var studio = new MainWindow(profile, mcp);
            MainWindow = studio;
#if SNAPSTEP_STARTUP_PROBE
            studio.ShowActivated = studio.ShowInTaskbar = false;
            studio.WindowStartupLocation = WindowStartupLocation.Manual;
            studio.Left = studio.Top = -20000;
            studio.ContentRendered += (_, _) =>
            {
                Console.WriteLine("rendered");
                studio.Close();
            };
#endif
            studio.Show();
            if (project) studio.TryOpenProjectFile(Path.GetFullPath(e.Args[0]));
#if !SNAPSTEP_STARTUP_PROBE
            _ = studio.Dispatcher.InvokeAsync(studio.RefreshVoiceCatalogAsync, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (!mcp)
                _ = studio.Dispatcher.InvokeAsync(studio.CheckForReleaseAsync, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
#endif
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException
            or JsonException or InvalidDataException)
        {
            MessageBox.Show("Close any other SnapStep preview window. If this continues, check access to your protected local profile. No project was reset.",
                "Could not open SnapStep", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        profile?.Dispose();
        base.OnExit(e);
    }
}
