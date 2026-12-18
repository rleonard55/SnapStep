using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SnapStep.Core;

namespace SnapStep.Studio;

public partial class MainWindow
{
    private bool awaitingChat;
    private string ExternalClient => preferences.Provider == AssistantProvider.Gemini ? "Antigravity" : "Claude Code";

    private void UpdateChatLayout()
    {
        bool assistantPane = mode == Mode.Assistant;
        bool pending = openTimeline?.Pending != null;
        bool chatGpt = preferences.Provider == AssistantProvider.ChatGpt;
        ChatHeader.Visibility = AssistantPanel.Visibility = Visible(assistantPane);
        AccountControls.Visibility = Visible(!pending);
        ConnectionOptions.IsEnabled = !pending;
        if (pending) ConnectionOptions.IsExpanded = false;
        ChatFooter.Visibility = Visible(assistantPane && !pending && !ConnectionOptions.IsExpanded);
        ChatScope.Visibility = RequestActions.Visibility = Visible(assistantPane && chatGpt && !pending);
        ExternalRequestActions.Visibility = Visible(assistantPane && !chatGpt && !pending);
        ChatWaiting.Visibility = Visible(awaitingChat && !pending);
        ChatWelcome.Visibility = Examples.Visibility = Visible(ChatMessages.Children.Count == 0 && !pending);
        CopyMessage.IsEnabled = !string.IsNullOrWhiteSpace(Prompt.Text);

        string provider = preferences.Provider switch
        {
            AssistantProvider.Gemini => "Gemini",
            AssistantProvider.Claude => "Claude",
            _ => "ChatGPT"
        };
        var model = (chatGpt ? Models : ExternalModel).SelectedItem as ModelChoice;
        string label = model == null ? provider : $"{provider} · {model.DisplayName}";
        ConnectionOptions.Header = label;
        ConnectionOptions.ToolTip = label;
        ExternalDelivery.Text = $"Paste into {ExternalClient}";
        bool connected = chatGpt && account?.Connected == true;
        WelcomeText.Text = chatGpt
            ? connected ? "What would you like to change in this tutorial?" : "Connect ChatGPT to ask for edits, or try a quick edit below."
            : $"Use {ExternalClient} to edit this guide through MCP. Draft a message below and copy it to the client.";
        WelcomeSetup.Content = chatGpt ? "Connect ChatGPT" : $"Set up {ExternalClient}";
        WelcomeSetup.Visibility = Visible(!connected);
    }

    private async void WelcomeSetupClick(object sender, RoutedEventArgs e)
    {
        if (preferences.Provider == AssistantProvider.ChatGpt && account is { Connected: false })
        {
            await LoadModelsAsync();
            return;
        }
        ConnectionOptions.IsExpanded = true;
    }

    private void ComposerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        if (e.IsRepeat) return;
        if (preferences.Provider == AssistantProvider.ChatGpt)
        {
            if (Send.IsEnabled && !string.IsNullOrWhiteSpace(Prompt.Text)) SendClick(Send, e);
        }
        else if (CopyMessage.IsEnabled) CopyMessageClick(CopyMessage, e);
    }

    private void CopyMessageClick(object sender, RoutedEventArgs e)
    {
        string draft = Prompt.Text.Trim();
        if (preferences.Provider == AssistantProvider.ChatGpt || draft.Length == 0) return;
        try { Clipboard.SetText(draft); }
        catch (ExternalException) { Show("Could not copy the message. Try again.", true); return; }
        AddChatMessage(draft, fromUser: true);
        AddChatMessage($"Copied. Paste the message into {ExternalClient} to send it.");
        Prompt.Clear();
    }

    private void AddChatMessage(string message, bool fromUser = false)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        var sender = Text(fromUser ? "You" : "Assistant", 12, true);
        sender.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var content = Text(message, 14);
        content.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        content.Margin = new(0, 4, 0, 0);
        var box = new Border
        {
            Style = (Style)FindResource("ChatBubble"),
            Margin = fromUser ? new(28, 0, 0, 10) : new(0, 0, 16, 10),
            HorizontalAlignment = fromUser ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Child = new StackPanel { Children = { sender, content } }
        };
        if (fromUser) box.SetResourceReference(Border.BackgroundProperty, "Tint");
        ChatMessages.Children.Add(box);
        if (ChatMessages.Children.Count > 48) ChatMessages.Children.RemoveAt(0);
        UpdateChatLayout();
        ScrollChatToLatest();
    }

    private void ScrollChatToLatest() => Dispatcher.InvokeAsync(() =>
    {
        if (!closed && HasProject && mode == Mode.Assistant) PaneScroll.ScrollToEnd();
    }, DispatcherPriority.Loaded);

    private void ClearAssistantChat()
    {
        ChatMessages.Children.Clear();
        Prompt.Clear();
        ConnectionOptions.IsExpanded = ChatScope.IsExpanded = false;
    }
}
