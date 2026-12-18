using System.IO;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace SnapStep.Studio;

internal sealed record MusicSelection(string Track, int Level,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ResumeTrack = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? SpeechLevel = null)
{
    internal static readonly string[] Tracks = ["Off", "Soft Focus", "Silent Horizon", "Professional Learning", "Tech Pulse"];
    internal static readonly MusicSelection NewGuide = new("Professional Learning", 5);
    internal static readonly MusicSelection Default = new("Off", NewGuide.Level);
    internal string TrackToEnable => ResumeTrack is { } name && name != "Off" && Tracks.Contains(name)
        ? name : NewGuide.Track;
    internal bool Enabled => Track != "Off" && Tracks.Contains(Track) && Level is > 0 and <= 100;
    internal double Volume => Enabled ? Level / 100d : 0;
    internal double SpeechVolume => (SpeechLevel ?? 100) / 100d;
    internal string AssetPath => Enabled ? Path.Combine(AppContext.BaseDirectory, "Assets", "Sounds", Track + ".m4a")
        : throw new InvalidOperationException("Select a background track first.");
    internal bool Available => Enabled && File.Exists(AssetPath);
}

internal sealed class MusicPicker : StackPanel
{
    private readonly ComboBox track = new() { ItemsSource = MusicSelection.Tracks, SelectedIndex = 0 };
    private readonly Slider level = new() { Minimum = 1, Maximum = 100, Value = MusicSelection.NewGuide.Level, TickFrequency = 1,
        IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock value = new() { Width = 45, TextAlignment = TextAlignment.Right };
    private readonly DockPanel volume = new() { Margin = new(0, 6, 0, 0) };
    private bool loading;
    private string? resumeTrack;
    private int? speechLevel;
    internal event Action? Changed;

    public MusicPicker()
    {
        Children.Add(new TextBlock { Text = "Background music", FontWeight = FontWeights.SemiBold,
            Margin = new(0, 0, 0, 5) });
        AutomationProperties.SetName(track, "Background music");
        AutomationProperties.SetName(level, "Music volume");
        Children.Add(track);
        DockPanel.SetDock(value, Dock.Right);
        volume.Children.Add(value);
        volume.Children.Add(new TextBlock { Text = "Volume", Margin = new(0, 0, 8, 0) });
        volume.Children.Add(level);
        Children.Add(volume);
        track.SelectionChanged += (_, e) =>
        {
            if (!loading && track.SelectedItem is "Off")
                resumeTrack = e.RemovedItems.OfType<string>().FirstOrDefault();
            Update();
        };
        level.ValueChanged += (_, _) => Update();
        Update();
    }

    internal MusicSelection Selection
    {
        get => new(track.SelectedItem as string ?? "Off", (int)level.Value, track.SelectedItem is "Off" ? resumeTrack : null, speechLevel);
        set
        {
            loading = true;
            resumeTrack = value.ResumeTrack;
            speechLevel = value.SpeechLevel == null ? null : Math.Clamp(value.SpeechLevel.Value, 1, 100);
            track.SelectedItem = MusicSelection.Tracks.Contains(value.Track) ? value.Track : "Off";
            level.Value = Math.Clamp(value.Level, 1, 100);
            loading = false;
            Update();
        }
    }

    internal void SetEnabled(bool enabled) =>
        track.SelectedItem = enabled ? Selection.TrackToEnable : "Off";

    internal void SelectTrack(string name)
    {
        if (MusicSelection.Tracks.Contains(name)) track.SelectedItem = name;
    }

    private void Update()
    {
        value.Text = $"{(int)level.Value}%";
        volume.Visibility = Selection.Enabled ? Visibility.Visible : Visibility.Collapsed;
        if (!loading) Changed?.Invoke();
    }
}

// Music has its own clock. It continues across step boundaries and while speech holds the pointer.
internal sealed class MusicPlayer(Action unavailable, Func<MediaPlayer>? createPlayer = null) : IDisposable
{
    private MediaPlayer? player;
    private string? track;
    private bool running;

    internal void Play(MusicSelection selection, bool restart, double masterGain = 1)
    {
        if (selection.Enabled && !selection.Available)
        {
            Dispose();
            return;
        }
        // A mid-playback mute keeps the same track in time without opening audio for a muted guide.
        if (!selection.Enabled && (player == null || track != selection.ResumeTrack || restart))
        {
            Dispose();
            return;
        }
        if (player == null || (selection.Enabled && track != selection.Track))
        {
            Dispose();
            track = selection.Track;
            var source = createPlayer?.Invoke() ?? new MediaPlayer();
            player = source;
            source.MediaFailed += (_, _) =>
            {
                if (player != source) return;
                Dispose();
                unavailable();
            };
            source.MediaEnded += (_, _) =>
            {
                if (player != source || !running) return;
                source.Position = TimeSpan.Zero;
                source.Play();
            };
            source.Open(new Uri(selection.AssetPath));
        }
        SetVolume(selection.Volume * masterGain);
        if (restart) player.Position = TimeSpan.Zero;
        running = true;
        player.Play();
    }

    internal void SetVolume(double volume)
    {
        if (player != null) player.Volume = Math.Clamp(volume, 0, 1);
    }

    internal void Pause()
    {
        running = false;
        player?.Pause();
    }

    public void Dispose()
    {
        running = false;
        player?.Close();
        player = null;
        track = null;
    }
}
