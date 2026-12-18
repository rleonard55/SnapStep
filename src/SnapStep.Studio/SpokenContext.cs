using System.IO;
using System.Runtime.InteropServices;
using System.Speech.Recognition;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using SnapStep.Core;

namespace SnapStep.Studio;

// The in-process Windows recognizer consumes the input stream. Only accepted text leaves this object.
internal sealed class SpokenContext : IDisposable
{
    private readonly StringBuilder words = new();
    private SpeechRecognitionEngine? engine;
    private bool stopping;
    private TaskCompletionSource? finished;
    internal bool Failed { get; private set; }
    internal bool Full { get; private set; }
    internal string? Text => words.Length == 0 ? null : words.ToString();
    internal string Status => Failed ? "Mic unavailable" : Full ? "Transcript full" :
        engine != null ? "Mic on" : "Mic off";

    private static bool Unavailable(Exception ex) => ex is NotSupportedException or InvalidOperationException
        or UnauthorizedAccessException or ExternalException or IOException or ArgumentException;

    internal void Start(Stream? testWave = null)
    {
        if (stopping || engine != null || Failed || Full) return;
        try
        {
            var source = engine = new SpeechRecognitionEngine();
            source.LoadGrammar(new DictationGrammar());
            source.SpeechRecognized += (_, e) =>
            {
                if (engine != source) return;
                Append(e.Result.Text);
                if (Full || Failed) Release();
            };
            source.RecognizeCompleted += (_, e) =>
            {
                if (engine != source) return;
                if (e.Error != null || !stopping && testWave == null) Failed = true;
                Release();
            };
            if (testWave == null) source.SetInputToDefaultAudioDevice();
            else source.SetInputToWaveStream(testWave);
            source.RecognizeAsync(RecognizeMode.Multiple);
        }
        catch (Exception ex) when (Unavailable(ex)) { Failed = true; Release(); }
    }

    internal void Append(string phrase)
    {
        if (Full || string.IsNullOrWhiteSpace(phrase)) return;
        try { phrase = Contract.Clean(phrase, RequestPreview.TranscriptLimit); }
        catch (StudioException) { Failed = true; return; }
        if (words.Length + phrase.Length + (words.Length > 0 ? 1 : 0) > RequestPreview.TranscriptLimit)
        {
            Full = true;
            return;
        }
        if (words.Length != 0) words.Append(' ');
        words.Append(phrase);
    }

    // Pause releases the microphone immediately and invalidates events from the old recognizer.
    internal void Pause() => Release();

    internal async Task StopAsync()
    {
        stopping = true;
        if (engine == null) return;
        finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            engine.RecognizeAsyncStop();
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex) when (ex is TimeoutException || Unavailable(ex)) { Failed = true; }
        finally { Release(); }
    }

    private void Release()
    {
        var current = engine;
        engine = null;
        try { current?.Dispose(); }
        catch (Exception ex) when (Unavailable(ex)) { Failed = true; }
        finished?.TrySetResult();
    }

    public void Dispose() { stopping = true; Release(); }
}

public partial class MainWindow
{
    private string? spokenContext;

    private void TranscriptScopeChanged(object sender, RoutedEventArgs e)
    {
        if (initialized && HasProject) UpdateRequestAction();
    }

    internal void SetTranscript(string? text)
    {
        spokenContext = string.IsNullOrWhiteSpace(text) ? null : text;
        IncludeTranscript.IsChecked = false;
        TranscriptPanel.Visibility = Visible(spokenContext != null);
    }

    internal void SaveTranscript(string text)
    {
        if (recording == null) throw new InvalidOperationException();
        string? clean = string.IsNullOrWhiteSpace(text) ? null : Contract.Clean(text, RequestPreview.TranscriptLimit);
        if (projectFile != null) projectFile.SaveTranscript(clean);
        else (folderStore ?? profile).SaveTranscript(recording.Id, clean);
        SetTranscript(clean);
    }

    private void EditTranscriptClick(object sender, RoutedEventArgs e)
    {
        if (spokenContext == null || recording == null || busy != null || reviewing) return;
        var dialog = PanelWindow("Microphone transcript", 580, 420, out var panel);
        DockChild(panel, Text("Recording context", 20, true));
        var note = Text("Correct recognition errors and remove sensitive details. The transcript travels with this project. Select Send transcript to include it in one ChatGPT request.", 13, false, Muted);
        note.Margin = new(0, 8, 0, 12);
        DockChild(panel, note);
        var cancel = ActionButton("Cancel");
        cancel.IsCancel = true;
        var save = ActionButton("Save transcript", true);
        var remove = ActionButton("Delete transcript");
        Actions(panel, remove, cancel, save);
        var box = StudioTheme.Styled(new TextBox { Text = spokenContext, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MaxLength = RequestPreview.TranscriptLimit, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        System.Windows.Automation.AutomationProperties.SetName(box, "Microphone transcript");
        panel.Children.Add(box);
        void Commit(string value)
        {
            if (string.IsNullOrWhiteSpace(value) && MessageBox.Show(dialog, "Remove this transcript from the project? This cannot be undone.",
                "Delete transcript", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try { SaveTranscript(value); dialog.DialogResult = true; }
            catch (Exception ex) when (ProjectFailure(ex))
            { note.Text = "Could not save. Check the text and project file access, then retry."; }
        }
        save.Click += (_, _) => Commit(box.Text);
        remove.Click += (_, _) => Commit("");
        reviewing = true;
        try { dialog.ShowDialog(); }
        finally { reviewing = false; }
    }
}
