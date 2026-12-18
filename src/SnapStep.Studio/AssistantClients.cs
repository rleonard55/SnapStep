using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using SnapStep.Core;

namespace SnapStep.Studio;

internal enum AssistantProvider { ChatGpt, Gemini, Claude }

internal static class AssistantClients
{
    internal static ModelChoice[] ModelChoices(AssistantProvider provider) => provider switch
    {
        AssistantProvider.Gemini =>
        [
            new("", "Client default"),
            new("Gemini 4 Hydrogen", "Gemini 4 Hydrogen"),
            new("Gemini 4 Carbon", "Gemini 4 Carbon"),
            new("Gemini 4 Neon", "Gemini 4 Neon")
        ],
        AssistantProvider.Claude =>
        [
            new("", "Client default"),
            new("sonnet", "Claude Sonnet"),
            new("opus", "Claude Opus"),
            new("haiku", "Claude Haiku")
        ],
        _ => []
    };

    internal static string PrepareLaunch(AssistantProvider provider, string model, string root, string executable)
    {
        if (model.Length > 120 || model.StartsWith('-') ||
            model.Any(c => !char.IsLetterOrDigit(c) && !" -._:/[]+".Contains(c)))
            throw new ArgumentException("Enter a model name or ID as listed by the client.", nameof(model));
        // The provider works in an app-owned folder without the recording, even when it indexes its workspace.
        string workspace = Path.GetFullPath(Path.Combine(root, provider.ToString()));
        string config = provider switch
        {
            AssistantProvider.Gemini => Path.Combine(workspace, ".agents", "mcp_config.json"),
            AssistantProvider.Claude => Path.Combine(workspace, "mcp.json"),
            _ => throw new ArgumentOutOfRangeException(nameof(provider))
        };
        Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        string json = JsonSerializer.Serialize(new
        {
            mcpServers = new { snapstep = new { command = executable, args = new[] { "--mcp" } } }
        });
        if (!File.Exists(config) || File.ReadAllText(config) != json)
            File.WriteAllText(config, json);

        string modelArgument = model.Length == 0 ? "" : " --model " + Quote(model);
        string command = provider == AssistantProvider.Gemini
            ? "agy --mode=default --sandbox" + modelArgument
            : "claude --permission-mode default --strict-mcp-config --mcp-config " + Quote(config) + modelArgument;
        return "Push-Location -LiteralPath " + Quote(workspace) + "; try { " + command + " } finally { Pop-Location }";
    }

    private static string Quote(string value) => "'" + value.Replace("'", "''")
        .Replace("‘", "‘‘").Replace("’", "’’").Replace("‚", "‚‚").Replace("‛", "‛‛") + "'";
}

public partial class MainWindow
{
    private void ProviderChanged()
    {
        if (Providers.SelectedIndex < 0 || Providers.SelectedIndex == (int)preferences.Provider) return;
        SavePreferences(preferences with { Provider = (AssistantProvider)Providers.SelectedIndex });
        ShowProvider();
        RestoreAssistant();
    }

    private void ShowProvider()
    {
        bool gemini = preferences.Provider == AssistantProvider.Gemini;
        var models = AssistantClients.ModelChoices(preferences.Provider);
        if (models.Length == 0)
        {
            ExternalModel.ItemsSource = null;
            return;
        }
        string saved = (gemini ? preferences.GeminiModel : preferences.ClaudeModel) ?? "";
        var selection = Array.Find(models, model => string.Equals(model.Slug, saved, StringComparison.OrdinalIgnoreCase));
        if (selection == null)
        {
            // Retain a specific model entered in a previous release, even if it is outside the presets.
            selection = new ModelChoice(saved, saved);
            models = [.. models, selection];
        }
        ExternalModel.ItemsSource = models;
        ExternalModel.SelectedItem = selection;
        ProviderSetup.Text = gemini
            ? "Install the Google Antigravity CLI and sign in with your Google AI plan inside it."
            : "Install Claude Code and sign in with your Claude subscription inside it.";
    }

    private void SaveExternalModel()
    {
        if (preferences.Provider == AssistantProvider.ChatGpt ||
            ExternalModel.SelectedItem is not ModelChoice choice) return;
        string? model = choice.Slug.Length == 0 ? null : choice.Slug;
        var next = preferences.Provider == AssistantProvider.Gemini
            ? preferences with { GeminiModel = model }
            : preferences with { ClaudeModel = model };
        if (next != preferences) SavePreferences(next);
        UpdateChatLayout();
    }

    private void CopyProviderLaunchClick(object sender, RoutedEventArgs e)
    {
        if (ExternalModel.SelectedItem is not ModelChoice choice) return;
        try
        {
            string executable = Environment.ProcessPath ??
                throw new InvalidOperationException("SnapStep could not locate its executable.");
            string command = AssistantClients.PrepareLaunch(preferences.Provider, choice.Slug,
                profile.AssistantWorkspaces, executable);
            Clipboard.SetText(command);
            Show("Launch command copied. Close SnapStep, then paste the command into PowerShell.");
        }
        catch (ArgumentException ex) { Show(ex.Message, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException or InvalidOperationException)
        { Show("Could not prepare or copy the launch command. Check local folder and clipboard access.", true); }
    }

    private void ProviderHelpClick(object sender, RoutedEventArgs e)
    {
        string url = preferences.Provider == AssistantProvider.Gemini
            ? "https://antigravity.google/docs/"
            : "https://code.claude.com/docs/en/quickstart";
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Win32Exception) { Show("Windows could not open a browser.", true); }
    }
}
