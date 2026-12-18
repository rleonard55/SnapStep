using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ModelContextProtocol.Protocol;
using SnapStep.Core;

namespace SnapStep.Studio;

public partial class MainWindow
{
    private readonly Func<RequestPreview, bool> reviewRequest;
    private AssistantPreferences preferences = new();
    private bool assistantConfigured;
    private bool loadingCatalog, catalogAttempted, populatingModels, reconnect;
    private string modelNotice = "";

    private void ConfigureAssistant()
    {
        assistantConfigured = true;
        try { preferences = profile.LoadAssistantPreferences(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or CryptographicException or JsonException)
        {
            // A broken preference file must not silently turn a review preference into a direct send.
            preferences = new(ReviewFirst: true);
            modelNotice = "Could not load saved preferences. Review request is selected.";
        }
        if (!Enum.IsDefined(preferences.Provider)) preferences = preferences with { Provider = AssistantProvider.ChatGpt };
        Providers.SelectedIndex = (int)preferences.Provider;
        Providers.SelectionChanged += (_, _) => ProviderChanged();
        ExternalModel.SelectionChanged += (_, _) => SaveExternalModel();
        ShowProvider();
        Models.SelectionChanged += (_, _) =>
        {
            if (preferences.Provider != AssistantProvider.ChatGpt || populatingModels ||
                account?.Connected != true || Models.SelectedItem is not ModelChoice choice) return;
            modelNotice = "";
            SavePreferences(preferences with { ModelSlug = choice.Slug });
            UpdateAccount();
        };
        AllSteps.Checked += (_, _) => UpdateRequestAction();
        AllSteps.Unchecked += (_, _) => UpdateRequestAction();
        Prompt.TextChanged += (_, _) => CopyMessage.IsEnabled = !string.IsNullOrWhiteSpace(Prompt.Text);
        ConnectionOptions.Expanded += (_, _) =>
        {
            ChatScope.IsExpanded = false;
            UpdateChatLayout();
        };
        ConnectionOptions.Collapsed += (_, _) => UpdateChatLayout();
        ChatScope.Expanded += (_, _) => ConnectionOptions.IsExpanded = false;
        UpdateRequestAction();
    }

    private void SavePreferences(AssistantPreferences next)
    {
        preferences = next;
        try { profile.SaveAssistantPreferences(next); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Show("This choice applies now, but SnapStep could not save it for next time.", true);
        }
    }

    private void UpdateRequestAction()
    {
        bool titleOnly = HasProject && Active.IsTitleCard && AllSteps.IsChecked != true;
        IncludeActions.Visibility = IncludeScreens.Visibility = Visible(!titleOnly);
        ScopeHint.Text = titleOnly
            ? "Edit the title, wording, background and illustration. Imported images stay local."
            : "These options share layout details. Images and existing keyboard text stay local.";
        ReviewFirst.IsChecked = preferences.ReviewFirst;
        SendDirect.IsChecked = !preferences.ReviewFirst;
        Send.Content = preferences.ReviewFirst ? "Review request" : "Send request";
        string scope = AllSteps.IsChecked == true ? "all steps, including hidden steps" : "the selected step";
        if (IncludeTranscript.IsChecked == true && spokenContext != null) scope += " and the entire microphone transcript";
        RequestScope.Text = preferences.ReviewFirst
            ? $"Review your prompt and {scope} before sending to OpenAI."
            : $"Sends your prompt and {scope} to OpenAI.";
    }

    private void RequestOptionsClick(object sender, RoutedEventArgs e)
    {
        RequestMenu.PlacementTarget = RequestButtons;
        RequestMenu.MinWidth = RequestButtons.ActualWidth;
        RequestMenu.IsOpen = true;
    }

    private void RequestKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Down) return;
        RequestOptionsClick(sender, e);
        e.Handled = true;
    }

    private void RequestModeClick(object sender, RoutedEventArgs e)
    {
        SavePreferences(preferences with { ReviewFirst = sender == ReviewFirst });
        UpdateRequestAction();
    }

    private void UpdateAccount()
    {
        bool chatGpt = preferences.Provider == AssistantProvider.ChatGpt;
        ChatGptControls.Visibility = Visible(chatGpt);
        ExternalProviderControls.Visibility = Visible(!chatGpt);
        AccountControls.IsEnabled = busy == null && !loadingCatalog;
        Composer.IsEnabled = Examples.IsEnabled = busy == null;
        CancelRequest.Visibility = Visible(busy != null);
        UpdateChatLayout();
        if (!chatGpt)
        {
            RequestButtons.IsEnabled = false;
            return;
        }
        if (account == null) return;
        bool ready = account.Connected && Models.SelectedItem is ModelChoice;
        AccountName.Text = account.AccountLabel ?? "";
        Connect.Visibility = OfflineHint.Visibility = Visible(!account.Connected);
        ConnectedControls.Visibility = Visible(account.Connected);
        Models.Visibility = Visible(ready);
        ModelStatus.Text = loadingCatalog ? "Loading ChatGPT models…" : modelNotice;
        ModelStatus.Visibility = Visible(ModelStatus.Text.Length > 0);
        RetryModels.Visibility = Visible(!ready && !loadingCatalog && busy == null);
        RetryModels.Content = reconnect ? "Sign in again" : "Retry loading models";
        RequestButtons.IsEnabled = ready && busy == null && !loadingCatalog;
    }

    private async Task WithAccountAsync(string status, int seconds, Func<CancellationToken, Task> action,
        bool catalogOnly = false)
    {
        if (busy != null || loadingCatalog || closed) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        request.CancelAfter(TimeSpan.FromSeconds(seconds));
        // Refreshing the catalog does not use project data or block local editing and navigation.
        if (catalogOnly) loadingCatalog = true;
        else busy = request;
        UpdateAccount();
        if (!catalogOnly && !awaitingChat) Show(status);
        void Failed(string message)
        {
            if (closed) return;
            if (catalogOnly)
            {
                modelNotice = message;
                ConnectionOptions.IsExpanded = true;
            }
            else
            {
                if (awaitingChat) AddChatMessage(message);
                else Show(message, true);
            }
        }
        try { await action(request.Token); }
        catch (OperationCanceledException) { Failed(catalogOnly ? "Loading models timed out." : "Request canceled or timed out. No suggestion was applied."); }
        catch (StudioException ex)
        {
            if (account?.Connected == true && ex.Code is "invalid_signin" or "permission" or "plan_denied")
            {
                reconnect = true;
                Models.ItemsSource = null;
            }
            Failed($"{ex.Message}  [{ex.Code}]");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        { Failed("Check access to the local profile. Could not confirm the account update."); }
        catch (Exception ex) when (ex is HttpRequestException or Win32Exception or SocketException)
        { Failed("Connection unavailable. Check your network and try again."); }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
            or FormatException or ArgumentException or Microsoft.IdentityModel.Tokens.SecurityTokenException)
        { Failed("The service response could not be verified. Retry or work offline."); }
        finally
        {
            busy = null;
            loadingCatalog = false;
            if (!closed) UpdateAccount();
        }
    }

    private static void OpenBrowser(Uri address)
    {
        if (address.Scheme != "https" || address.Host is not ("auth.openai.com" or "chatgpt.com"))
            throw new StudioException("invalid_destination", "This destination is not permitted.");
        Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
    }

    private void RestoreAssistant()
    {
        if (!assistantConfigured) ConfigureAssistant();
        if (preferences.Provider != AssistantProvider.ChatGpt)
        {
            UpdateAccount();
            return;
        }
        // Home and Guided can open without reading or creating the protected registration.
        if (account == null)
        {
            try { account = new(http, profile.Account(), profile.SaveAccount); }
            catch (Exception ex) when (ProjectFailure(ex))
            {
                UpdateAccount();
                ChatGptControls.IsEnabled = RequestButtons.IsEnabled = false;
                Connect.Visibility = Visibility.Collapsed;
                ConnectionOptions.IsExpanded = true;
                OfflineHint.Text = "Could not open the protected ChatGPT profile. Check profile access and reopen Assistant.";
                return;
            }
            OfflineHint.Text = "Connect once to use your ChatGPT plan for suggestions.";
            ChatGptControls.IsEnabled = true;
        }
        UpdateAccount();
        if (!account.Connected || catalogAttempted || reconnect || busy != null) return;
        _ = LoadModelsAsync();
    }

    private async void SignInClick(object sender, RoutedEventArgs e) => await LoadModelsAsync();

    private Task LoadModelsAsync()
    {
        if (preferences.Provider != AssistantProvider.ChatGpt || account == null) return Task.CompletedTask;
        bool signIn = !account.Connected || reconnect;
        catalogAttempted = true;
        return WithAccountAsync("Connecting to ChatGPT…", signIn ? 180 : 20, async ct =>
        {
            if (signIn)
            {
                await account.SignInAsync(OpenBrowser, ct);
                reconnect = false;
            }
            if (account.ShowNotice)
            {
                MessageBox.Show(this, "Requests use your ChatGPT plan or credits. Send request shares the selected content immediately. Choose Review request from the dropdown to check it first. Manage usage shows your limits.",
                    "You're using your ChatGPT plan", MessageBoxButton.OK, MessageBoxImage.Information);
                account.Acknowledge();
            }
            var models = await assistant.ModelsAsync(await account.AccessAsync(ct), ct);
            ct.ThrowIfCancellationRequested();
            var saved = models.FirstOrDefault(m => m.Slug == preferences.ModelSlug);
            modelNotice = saved == null && preferences.ModelSlug != null
                ? "Your last model is unavailable. The first available model is selected." : "";
            populatingModels = true;
            try
            {
                Models.ItemsSource = models;
                Models.SelectedItem = saved ?? models[0];
            }
            finally { populatingModels = false; }
            if (signIn)
            {
                ConnectionOptions.IsExpanded = false;
                Show("Connected to ChatGPT. Choose a model and describe your edit.");
            }
        }, catalogOnly: !signIn);
    }

    private async void SignOutClick(object sender, RoutedEventArgs e)
    {
        if (account == null) return;
        await WithAccountAsync("Signing out…", 15, async ct =>
        {
            Models.ItemsSource = null;
            modelNotice = "";
            reconnect = false;
            catalogAttempted = false;
            bool revoked = await account.SignOutAsync(ct);
            Show(revoked ? "Signed out of ChatGPT." :
                "Signed out locally. Remote revocation was not confirmed. Disconnect SnapStep in ChatGPT settings.", !revoked);
        });
    }

    private void UsageClick(object sender, RoutedEventArgs e)
    {
        try { OpenBrowser(new Uri("https://chatgpt.com/settings/usage")); }
        catch (Win32Exception) { Show("Windows could not open a browser.", true); }
    }

    private void CancelClick(object sender, RoutedEventArgs e) => busy?.Cancel();

    private async void SendClick(object sender, RoutedEventArgs e)
    {
        if (preferences.Provider != AssistantProvider.ChatGpt || !HasProject || mode != Mode.Assistant ||
            account?.Connected != true || loadingCatalog || busy != null ||
            reviewing || recordingWorkflow || timeline.Pending != null || Models.SelectedItem is not ModelChoice model) return;
        StopPlayback();
        RequestPreview preview;
        try
        {
            preview = RequestPreview.Create(timeline.Current, selected, AllSteps.IsChecked == true, model.Slug, Prompt.Text,
                IncludeActions.IsChecked == true, recording, IncludeScreens.IsChecked == true,
                IncludeTranscript.IsChecked == true ? spokenContext : null);
            if (preferences.ReviewFirst)
            {
                reviewing = true;
                if (!reviewRequest(preview)) { Show("Canceled. No tutorial data sent."); return; }
            }
        }
        catch (StudioException ex) { Show(ex.Message, true); return; }
        finally { reviewing = false; }
        IncludeTranscript.IsChecked = false;
        Show("");
        awaitingChat = true;
        AddChatMessage(Prompt.Text.Trim(), fromUser: true);
        Prompt.Clear();
        ChatScope.IsExpanded = ConnectionOptions.IsExpanded = false;
        try
        {
            await WithAccountAsync("Waiting for ChatGPT. You can cancel this request.", 90, async ct =>
            {
                var token = await account.AccessAsync(ct);
                var result = await assistant.SendApprovedAsync(preview, timeline.Current.Revision, token, ct);
                ct.ThrowIfCancellationRequested();
                timeline.Check(preview.Revision);
                if (result.Edits.Length == 0)
                {
                    awaitingChat = false;
                    AddChatMessage(result.Note);
                    return;
                }
                if (Dirty) throw new StudioException("unsaved", "There are unsaved changes in Guided. Save them before trying again.");
                var p = timeline.PrepareAssistant(preview, result);
                StopPlayback();
                timeline.Stage(p);
                awaitingChat = false;
                mode = Mode.Assistant;
                Refresh();
            });
        }
        finally
        {
            awaitingChat = false;
            if (!closed) UpdateChatLayout();
        }
    }

    private bool ConfirmTransfer(RequestPreview preview)
    {
        var dialog = new Window
        {
            Title = "Review your ChatGPT request", Owner = this, Width = 600, Height = 586,
            MinHeight = 400, MinWidth = 420, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontFamily = FontFamily, FontSize = 14
        };
        StudioTheme.Watch(dialog);
        var root = new DockPanel { Margin = new(22) };
        var header = Text("Send this text to OpenAI?", 21, true);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        var scope = preview.IncludesActions ? "This includes action labels, dimensions and points." : "No pointer positions are included.";
        if (preview.IncludesScreens) scope += " Screen layout and annotation positions are included.";
        var details = Text($"ChatGPT plan  •  {preview.Model}  •  Revision {preview.Revision}\n\nThe text below goes to api.openai.com. {scope} Images, keyboard values and files stay local. Use approved training content only.", 14);
        details.Margin = new(0, 12, 0, 14);
        DockPanel.SetDock(details, Dock.Top);
        root.Children.Add(details);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 14, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Style = (Style)FindResource(typeof(Button)), Margin = new(0, 0, 10, 0) };
        var send = new Button { Content = "Send once", Style = (Style)FindResource("Primary") };
        send.Click += (_, _) => dialog.DialogResult = true;
        actions.Children.Add(cancel);
        actions.Children.Add(send);
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        root.Children.Add(StudioTheme.Styled(new TextBox
        {
            Text = preview.Content, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new(12)
        }));
        dialog.Content = root;
        return dialog.ShowDialog() == true;
    }

    internal Task<CallToolResult> DispatchMcpAsync(string name, JsonElement arguments, CancellationToken token) =>
        Dispatcher.InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            var revision = openTimeline?.Current.Revision;
            var proposal = openTimeline?.Pending;
            var result = mcp.Call(name, arguments, !Dirty && inlineEditor == null && cueDrag == null && !draggingStep &&
                !reviewing && !recordingWorkflow && busy == null);
            if (HasProject && (timeline.Current.Revision != revision || proposal != timeline.Pending))
            {
                StopPlayback();
                if (timeline.Pending != null) mode = Mode.Assistant;
                Refresh();
                if (timeline.Pending == null && timeline.Current.Revision != revision)
                    AddChatMessage("MCP saved changes to this guide. Use Undo to restore the previous revision.");
                Show(timeline.Pending != null ? "Review the MCP suggestion. No changes applied yet." : "MCP saved changes. Undo restores the previous revision.");
            }
            return result;
        }, DispatcherPriority.Normal, token).Task;

    private async Task StartServerAsync()
    {
        attached = true;
        UpdateMcp();
        try
        {
            await Task.Run(() => StudioMcp.ServeAsync(DispatchMcpAsync, lifetime.Token));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException)
        { if (!closed) Show("MCP disconnected. Reopen the app from your client to reconnect.", true); }
        finally
        {
            attached = false;
            bool pending = openTimeline?.Pending?.Source == Origin.Mcp;
            mcp.Revoke();
            if (!closed)
            {
                if (pending) Refresh();
                UpdateMcp();
            }
        }
    }

    private void UpdateMcp()
    {
        bool granted = mcp.Access != Grant.None;
        McpStatus.Text = granted ? "Access granted" : attached ? "Client connected" : "No client connected";
        McpActions.Visibility = Visible(attached && HasProject);
        GrantButton.IsEnabled = GrantLevel.IsEnabled = attached && HasProject && !granted && !recordingWorkflow;
        RevokeButton.IsEnabled = granted;
        McpDetails.Text = !attached ? "Launch SnapStep.exe with --mcp from your MCP client over standard input and output. Open a project in that window to grant access."
            : !HasProject ? "Open a project to grant access."
            : granted ? $"{ProjectName.Text}  •  Connected until {mcp.Expires.LocalDateTime:t}"
            : $"No access yet. Grant access only to {ProjectName.Text}. Switching projects ends access.";
        Activity.Text = mcp.Audit.Count == 0 ? "No tool calls this session." :
            string.Join("\n", mcp.Audit.Reverse().Take(10).Select(a => $"{a.At.LocalDateTime:T}  {a.Operation.Replace("snapstep_", "")}  ·  {a.Outcome}"));
    }

    private void GrantClick(object sender, RoutedEventArgs e)
    {
        if (!HasProject || !attached || mcp.Access != Grant.None || recordingWorkflow) return;
        var selectedGuide = timeline;
        var grant = GrantLevel.SelectedIndex switch { 0 => Grant.EditGuide, 2 => Grant.EditLayout, _ => Grant.Propose };
        var rights = grant switch
        {
            Grant.EditGuide => "The client can insert, duplicate, delete and reorder steps. Changes to text, timing, visibility, demonstrations, backgrounds and annotations save immediately. Use Undo while the project is open.",
            Grant.EditLayout => "Timing and callout positions can save immediately. Other changes require your review.",
            _ => "All edits require your review."
        };
        if (MessageBox.Show(settingsWindow ?? this, $"Allow the attached MCP client to edit “{ProjectName.Text}” for 30 minutes?\n\n" +
            $"It can read saved titles, instructions and narration for all {selectedGuide.Current.Steps.Length} steps, including hidden ones. " +
            "It may send this text to an external model. Only approve a trusted client and content you can share.\n\n" + rights,
            "Grant access to this project", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes ||
            !attached || !ReferenceEquals(selectedGuide, openTimeline) || recordingWorkflow)
            return;
        mcp.Authorize(grant);
        UpdateMcp();
        Show("Session authorized for this tutorial. Revoke access here at any time.");
    }

    private void RevokeClick(object sender, RoutedEventArgs e)
    {
        bool pending = openTimeline?.Pending?.Source == Origin.Mcp;
        mcp.Revoke();
        if (pending) Refresh();
        else UpdateMcp();
        Show("Access revoked. Unapplied MCP suggestions were removed.");
    }
}
