using System.Globalization;
using System.IO;
using System.Windows.Media;
using SnapStep.Core;

namespace SnapStep.Studio;

internal sealed record SoundCue(string File, double At, double Volume)
{
    internal string AssetPath
    {
        get
        {
            var local = Path.Combine(AppContext.BaseDirectory, "Assets", "Sounds", File);
            // Keep existing override filenames while the bundled recordings use lossless WAV.
            return System.IO.File.Exists(local) ? local :
                Path.Combine(AppContext.BaseDirectory, "Assets", "ActionSounds", Path.ChangeExtension(File, ".wav"));
        }
    }

    internal bool Available => System.IO.File.Exists(AssetPath);
}

internal static class ActionSounds
{
    internal static readonly SoundCue Completion = new("Complete.mp3", 0, .35);
    internal const double StrokeFraction = .42;
    internal const double RippleSeconds = .36;

    // Offsets use the action clock in seconds. Narration holds that clock at zero.
    internal static double Reach(int seconds) => Math.Min(.3 * seconds, .65);
    internal static double InputStart(Demonstration demo, int seconds) =>
        Reach(seconds) + (demo.HasDestination ? StrokeFraction * seconds : 0);

    // Only shorten the idle tail of standard recording timings. A typed example
    // uses most of the remaining time, and explicit longer or shorter holds matter.
    internal static double? FastHoldAt(Demonstration? demo, int seconds)
    {
        if (demo == null || demo.Action is Gesture.Result or Gesture.TypeText ||
            demo.Action != Gesture.Shortcut && demo.Input.Length > 0) return null;
        if (seconds != (demo.Action.Label() == null ? 4 : 3)) return null;
        return demo.Action switch
        {
            Gesture.Click or Gesture.RightClick => Reach(seconds) + RippleSeconds,
            Gesture.DoubleClick => Reach(seconds) + 2 * RippleSeconds,
            _ => InputStart(demo, seconds)
        };
    }

    internal static double Duration(Demonstration? demo, int seconds) =>
        FastHoldAt(demo, seconds) is double hold ? (seconds + hold) / 2 : seconds;

    internal static SoundCue[] Schedule(Demonstration demo, int seconds)
    {
        if (demo.Action == Gesture.Result) return [];
        var reach = Reach(seconds);
        if (demo.Action == Gesture.Shortcut)
            return demo.Input.Length == 0 ? [] : [new("keyboard-click.mp3", reach, .35)];
        SoundCue? pointer = demo.Action switch
        {
            Gesture.Click or Gesture.RightClick => new("MouseClick.mp3", reach, .65),
            Gesture.DoubleClick => new("mouse_double_click.wav", reach, .4),
            Gesture.ScrollUp or Gesture.ScrollDown or Gesture.ScrollLeft or Gesture.ScrollRight =>
                new("mouse_scroll.wav", reach, 1),
            Gesture.Drag => new("Drag.mp3", reach, .55),
            _ => null
        };
        if (demo.Input.Length == 0)
            return pointer == null ? [] : [pointer];

        var start = InputStart(demo, seconds);
        var characters = StringInfo.ParseCombiningCharacters(demo.Input).Length;
        var firstKey = start + (seconds - start) * .8 / characters;
        // For a one-character example the first key can be very near the cut.
        var typing = new SoundCue("short_clean_typing.wav", Math.Min(firstKey, seconds - .2), .55);
        return pointer == null ? [typing] : [pointer, typing];
    }
}

// Each effect gets its own preloaded player so typing can follow a click closely.
internal sealed class EffectPlayer(Action unavailable, Func<MediaPlayer>? createPlayer = null) : IDisposable
{
    private readonly Dictionary<string, (MediaPlayer Player, double Volume)> players = [];
    private double masterGain = 1;

    internal double MasterGain
    {
        get => masterGain;
        set
        {
            masterGain = Math.Clamp(value, 0, 1);
            foreach (var sound in players.Values) sound.Player.Volume = sound.Volume * masterGain;
        }
    }

    internal void Prepare(IEnumerable<SoundCue> cues)
    {
        foreach (var cue in cues)
        {
            if (players.ContainsKey(cue.File) || !cue.Available) continue;
            var player = createPlayer?.Invoke() ?? new MediaPlayer();
            player.Volume = cue.Volume * masterGain;
            players.Add(cue.File, (player, cue.Volume));
            player.MediaFailed += (_, _) => unavailable();
            player.Open(new Uri(cue.AssetPath));
        }
    }

    internal void Play(SoundCue cue, double rate)
    {
        if (!players.TryGetValue(cue.File, out var sound)) return;
        var player = sound.Player;
        player.Position = TimeSpan.Zero;
        player.SpeedRatio = rate;
        player.Play();
    }

    internal void Stop()
    {
        foreach (var sound in players.Values) sound.Player.Stop();
    }

    public void Dispose()
    {
        foreach (var sound in players.Values) sound.Player.Close();
        players.Clear();
    }
}
