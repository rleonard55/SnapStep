using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SnapStep.Studio;

public partial class MainWindow
{
    private Window? settingsWindow;

    private void SettingsClick(object sender, RoutedEventArgs e)
    {
        if (settingsWindow != null)
        {
            settingsWindow.Activate();
            return;
        }
        UpdateMcp();
        InstalledVersion.Text = $"SnapStep {CurrentRelease}";
        ShowReleaseAction("");
        var dialog = PanelWindow("SnapStep Settings", 780, 550, out var root);
        dialog.MinWidth = 540;
        dialog.MinHeight = 400;
        dialog.Icon = Icon;
        dialog.ShowInTaskbar = false;
        dialog.Resources.MergedDictionaries.Add(Resources);
        root.Margin = new(0);
        SettingsHost.Content = null;
        root.Children.Add(SettingsTabs);
        dialog.KeyDown += (_, key) =>
        {
            if (key.Key != Key.Escape) return;
            dialog.Close();
            key.Handled = true;
        };
        dialog.Closed += (_, _) =>
        {
            settingsWindow = null;
            root.Children.Remove(SettingsTabs);
            SettingsHost.Content = SettingsTabs;
            SaveMusicSelection();
        };
        settingsWindow = dialog;
        dialog.Show();
    }

    private void CloseSettings() => settingsWindow?.Close();
}
