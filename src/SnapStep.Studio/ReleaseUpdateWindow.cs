using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;

namespace SnapStep.Studio;

public partial class MainWindow
{
    private static readonly Assembly StudioAssembly = typeof(MainWindow).Assembly;
    private static readonly string CurrentRelease = StudioAssembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
        .InformationalVersion.Split('+')[0];
    private static readonly HttpClient ReleaseClient = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        DefaultRequestHeaders = { { "User-Agent", "SnapStep/" + CurrentRelease } }
    };
    private static readonly ReleaseUpdates Updates = new(ReleaseClient);
    private ReleaseUpdate? availableRelease;
    private bool checkingRelease;
    private bool downloadingRelease;

    private void OpenUpdatesClick(object sender, RoutedEventArgs e)
    {
        SettingsClick(sender, e);
        SettingsTabs.SelectedItem = UpdatesTab;
    }

    private async void CheckUpdateClick(object sender, RoutedEventArgs e) => await CheckForReleaseAsync();

    private void CopyVersionClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(CurrentRelease);
            ShowReleaseAction("Version copied.");
        }
        catch (ExternalException) { ShowReleaseAction("Could not copy the version. Try again."); }
    }

    private void ReleaseNotesClick(object sender, RoutedEventArgs e)
    {
        const string releases = "https://github.com/rleonard55/SnapStep/releases";
        string address = CurrentRelease.Contains('-') ? releases : $"{releases}/tag/v{CurrentRelease}";
        try { using var process = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
        catch (Win32Exception) { ShowReleaseAction("Windows could not open the release notes."); }
    }

    private void ShowReleaseAction(string message)
    {
        ReleaseActionStatus.Text = message;
        ReleaseActionStatus.Visibility = Visible(message.Length != 0);
    }

    internal async Task CheckForReleaseAsync()
    {
        if (closed || checkingRelease || downloadingRelease) return;
        checkingRelease = true;
        availableRelease = null;
        CheckUpdate.IsEnabled = false;
        ShowRelease("Checking GitHub for updates…");
        try
        {
            var installed = Version.Parse(CurrentRelease.Split('-')[0]);
            availableRelease = await Updates.CheckAsync(installed, lifetime.Token, allowSameVersion: CurrentRelease.Contains('-'));
            ShowRelease(availableRelease is { } update ? $"SnapStep {update.Version} is available." : "You have the latest stable version.");
        }
        catch (Exception ex) when (ReleaseFailure(ex))
        {
            ShowRelease(ex is InvalidDataException ? "GitHub did not provide a verifiable update." :
                "Could not check for updates. Try again later from Settings.");
        }
        finally
        {
            checkingRelease = false;
            if (!closed) CheckUpdate.IsEnabled = true;
        }
    }

    private async void InstallUpdateClick(object sender, RoutedEventArgs e)
    {
        if (closed || checkingRelease || downloadingRelease || availableRelease is not { } update) return;
        if (UpdateWouldInterruptWork()) return;
        downloadingRelease = true;
        CheckUpdate.IsEnabled = InstallUpdate.IsEnabled = false;
        ShowRelease($"Downloading and verifying SnapStep {update.Version}…");
        try
        {
            var path = await Updates.DownloadAsync(update, profile.UpdatesDirectory, lifetime.Token);
            if (closed || UpdateWouldInterruptWork()) return;
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe")) { UseShellExecute = false };
            start.ArgumentList.Add("/i");
            start.ArgumentList.Add(path);
            ShowRelease($"SnapStep {update.Version} was verified. Follow the Windows Installer prompts.");
            CloseSettings();
            using var process = Process.Start(start);
        }
        catch (Exception ex) when (ReleaseFailure(ex) || ex is Win32Exception)
        {
            ShowRelease(ex is InvalidDataException ? "The installer failed verification. Check for updates and try again." :
                "Could not download or start the installer. Try again from Settings.");
        }
        finally
        {
            downloadingRelease = false;
            if (!closed) CheckUpdate.IsEnabled = InstallUpdate.IsEnabled = true;
        }
    }

    private bool UpdateWouldInterruptWork()
    {
        if (!Dirty && !editingImage && !recordingWorkflow && !reviewing && busy == null && openTimeline?.Pending == null)
            return false;
        ShowRelease("Finish recording or reviewing changes and save any edits before starting the update.");
        return true;
    }

    private void ShowRelease(string status)
    {
        if (closed) return;
        UpdateStatus.Text = status;
        UpdateAvailable.Visibility = InstallUpdate.Visibility = Visible(availableRelease != null);
    }

    private static bool ReleaseFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException or JsonException or InvalidDataException;
}
