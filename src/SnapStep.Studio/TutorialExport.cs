using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using SnapStep.Core;

namespace SnapStep.Studio;

internal enum ExportKind { Replay, Article, Word, Pdf, Video, Skill, Walkthrough }

internal sealed record TutorialPage(string Title, string Instruction, string Action, string Input, string Script,
    int Seconds, double[][] Route, byte[] Image)
{
    internal string Placement { get; init; } = "left";
    internal double[]? Focus { get; init; }
    internal double[]? Outline { get; init; }
    internal string? ControlRole { get; init; }
    internal bool MeasuredControl { get; init; }
    internal bool IsTitleCard { get; init; }
    internal SoundCue[] Sounds { get; init; } = [];
    internal double InputStart { get; init; }
    internal double[]? TypingSize { get; init; }
    internal double[]? WalkthroughField { get; init; }
    internal bool HasWalkthroughImage { get; init; } = true;
    internal CameraShot Camera { get; init; } = CameraShot.Wide;
    internal StepQuestion? Question { get; init; }
    internal double? ShortenedDuration { get; init; }
    // Video already counts speech inside the still frame. Only trim excess dwell.
    internal double VideoSeconds(double speech) => TypingSize != null ? speech + Seconds :
        IsTitleCard ? TitleCard.Duration(Seconds, speech) :
        speech > Seconds ? speech + .2 : Math.Min(Seconds, speech + (ShortenedDuration ?? Seconds));
    internal string ImageDescription => IsTitleCard ? $"{Title} — {Instruction}" : Title;
    internal string Direction => IsTitleCard || Route.Length == 0 && Instruction == Recording.ResultInstruction ? "" : Instruction;
    internal string Cue => Action == "Shortcut" && Instruction.Contains(Input, StringComparison.OrdinalIgnoreCase) ? "" : Input;
    internal string Detail => string.IsNullOrEmpty(Input) ? Action : $"{Action}   ·   {Input}";
    internal bool IsAction => !IsTitleCard && Action.Length > 0;
    internal string Heading => !IsAction && !IsTitleCard && Title == "Final screen" ? ExportStyle.Result : Title;
    internal string Body => Direction.Equals(Heading, StringComparison.OrdinalIgnoreCase) ? "" : Direction;
    internal string CueLabel => Action == "Shortcut" ? "Shortcut" : "Enter";
}

internal sealed record TutorialExport(long Revision, string Title, string Purpose, string Requirements, TutorialPage[] Pages)
{
    internal VideoPreset Video { get; init; } = VideoPreset.Default;
    internal bool IncludeSounds { get; init; } = true;
    internal MusicSelection Music { get; init; } = MusicSelection.Default;
    internal string StartingScreen { get; init; } = "";
    internal string ExpectedResult { get; init; } = "";
    internal WalkthroughOptions[]? Walkthrough { get; init; }
    internal WalkthroughModes LearnerModes { get; init; } = WalkthroughModes.Both;
    internal CameraShot CameraAt(int index) => Pages[index].Camera.Between(
        index > 0 ? Pages[index - 1].Camera : null, index + 1 < Pages.Length ? Pages[index + 1].Camera : null);
    internal string Introduction => Purpose.Length > 0 ? Purpose : Pages[0].IsTitleCard ? Pages[0].Instruction : "";
    internal string GuideLabel
    {
        get
        {
            int count = Pages.Count(p => p.IsAction);
            return count == 0 ? "How-to guide" : $"How-to guide   /   {count} {(count == 1 ? "step" : "steps")}";
        }
    }

    internal static string Extension(ExportKind kind) => kind switch
    {
        ExportKind.Word => ".docx", ExportKind.Pdf => ".pdf", ExportKind.Video => ".mp4", ExportKind.Skill => ".md", _ => ".html"
    };

    // Project state, source events, original image files, identifiers and history never enter a renderer.
    internal static TutorialPage Page(Step step, Observation frame, Demonstration demo, double[]? prior,
        byte[] flattened, bool includeInput = true)
    {
        if (step.Hidden) throw new InvalidDataException("Hidden step.");
        var motion = demo.Motion;
        Pixel start = frame.Approach is { Length: > 0 } trace ? trace[0] : demo.Target;
        if (prior != null && (motion != CursorMotion.Recorded || frame.Approach == null))
            start = new((int)(prior[0] * frame.Width), (int)(prior[1] * frame.Height));
        var path = new CursorPath(start, demo.Target, motion, motion == CursorMotion.Recorded ? frame.Approach ?? [] : [],
            demo.HasDestination ? null : demo.Bend);
        var stroke = new CursorPath(demo.Target, demo.End, motion, frame.Stroke ?? [], demo.HasDestination ? demo.Bend : null);
        var route = new List<double[]>();
        if (demo.Action != Gesture.Result)
        {
            for (int i = 0; i <= 40; i++)
            {
                double t = motion == CursorMotion.Instant ? 1 : i / 40d;
                double reach = ActionSounds.Reach(step.Seconds) / step.Seconds;
                var (x, y) = t < reach ? path.Position(t / reach, motion != CursorMotion.Recorded)
                    : demo.HasDestination ? stroke.Position((t - reach) / ActionSounds.StrokeFraction, motion != CursorMotion.Recorded)
                    : (demo.Target.X, demo.Target.Y);
                route.Add([Math.Round(x / frame.Width, 5), Math.Round(y / frame.Height, 5)]);
            }
        }
        string action = demo.Action switch
        {
            Gesture.RightClick => "Right-click", Gesture.DoubleClick => "Double-click",
            Gesture.TypeText => "Type", Gesture.Result => "", _ => demo.Action.Label() ?? demo.Action.ToString()
        };
        var input = includeInput || demo.Action == Gesture.Shortcut ? demo.Input : "";
        var exported = demo with { Input = input };
        double duration = ActionSounds.Duration(exported, step.Seconds);
        var field = demo.Action == Gesture.TypeText && input.Length > 0 ? TypingPlayback.Size(frame) : null;
        var typingBounds = demo.Action == Gesture.TypeText ||
            (demo.Action is Gesture.Click or Gesture.RightClick or Gesture.DoubleClick && input.Length > 0)
            ? TypingPlayback.Field(new(0, 0, frame.Width, frame.Height), new(demo.Target.X, demo.Target.Y), TypingPlayback.Size(frame))
            : Rect.Empty;
        var measured = FocusOutline.Measured(frame, demo);
        var area = measured ?? FocusOutline.Area(new(0, 0, frame.Width, frame.Height), new(demo.Target.X, demo.Target.Y), field);
        return new(step.Title, step.Instruction, action, input,
            SlideNarration.Script(step), step.Seconds, [.. route], flattened)
        {
            IsTitleCard = step.IsTitleCard,
            Question = step.Question,
            Camera = CameraShot.Plan(step, frame, exported),
            Sounds = step.IsTitleCard ? [] : ActionSounds.Schedule(exported, step.Seconds),
            InputStart = ActionSounds.InputStart(demo, step.Seconds),
            TypingSize = field,
            WalkthroughField = typingBounds.IsEmpty ? null : [typingBounds.X / frame.Width, typingBounds.Y / frame.Height,
                typingBounds.Width / frame.Width, typingBounds.Height / frame.Height],
            MeasuredControl = measured != null,
            ControlRole = measured != null || demo.Target == new Pixel(frame.X, frame.Y) && demo.Action == frame.Gesture
                ? frame.ControlRole : null,
            Outline = route.Count == 0 ? null : [area.X / frame.Width, area.Y / frame.Height,
                area.Width / frame.Width, area.Height / frame.Height],
            ShortenedDuration = duration < step.Seconds ? duration : null,
            Placement = step.Placement,
            Focus = route.Count == 0 ? null : [(double)demo.Target.X / frame.Width, (double)demo.Target.Y / frame.Height]
        };
    }

    internal static byte[] Encode(BitmapSource bitmap, bool jpeg = false)
    {
        BitmapEncoder encoder = jpeg ? new JpegBitmapEncoder { QualityLevel = 92 } : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    internal async Task SaveAsync(string file, ExportKind kind, Func<string, CancellationToken, Task<byte[]>>? speak,
        IProgress<string> progress, CancellationToken ct)
    {
        if (Pages.Length is < 1 or > Timeline.MaxSteps || !string.Equals(Path.GetExtension(file), Extension(kind), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Check the export format.");
        var temp = Path.Combine(Path.GetDirectoryName(file)!, $".snapstep-{Guid.NewGuid():N}{Extension(kind)}");
        using (File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        try
        {
            if (kind == ExportKind.Video)
                await VideoExport.RenderAsync(temp, this, speak, progress, ct);
            else if (kind == ExportKind.Word) DocumentExport.Word(temp, this, ct);
            else if (kind == ExportKind.Pdf) await DocumentExport.PdfAsync(temp, this, ct);
            else
            {
                await using var writer = new StreamWriter(temp, false, new UTF8Encoding(false));
                if (kind == ExportKind.Skill) writer.Write(SkillExport.Render(this, ct));
                else if (kind == ExportKind.Article) Article(writer, ct);
                else if (kind == ExportKind.Walkthrough) await WalkthroughExport.WriteAsync(writer, this, progress, ct);
                else await ReplayAsync(writer, speak, progress, ct);
            }
            ct.ThrowIfCancellationRequested();
            if (new FileInfo(temp).Length == 0) throw new InvalidDataException("Empty export.");
            File.Move(temp, file, true);
        }
        finally { File.Delete(temp); }
    }

    private static string Escape(string text) => WebUtility.HtmlEncode(text);

    private void Article(TextWriter writer, CancellationToken ct)
    {
        // Keep the styles inline so the article can be pasted into rich text knowledge editors.
        const string label = $"color:#{ExportStyle.Blue};font-weight:700;font-size:13px;letter-spacing:1.6px;text-transform:uppercase";

        writer.WriteLine($"""
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>{Escape(Title)}</title></head><body style="margin:0;background:#fff">
            <article style="max-width:860px;margin:0 auto;padding:4% 5%;font:17px/1.6 {ExportStyle.WebFont};color:#{ExportStyle.Navy};overflow-wrap:anywhere">
            <header style="border-top:5px solid #{ExportStyle.Blue};padding:4% 5%;background:#{ExportStyle.Mist}">
            <div style="{label}">{Escape(GuideLabel)}</div>
            <h1 style="margin:12px 0 0;font:normal clamp(30px,5vw,48px)/1.14 {ExportStyle.Serif},serif;color:#{ExportStyle.Navy}">{Escape(Title)}</h1>
            """);
        var purpose = Introduction;
        if (purpose.Length > 0) writer.WriteLine($"<p style=\"margin:16px 0 0;font-size:19px\">{Escape(purpose)}</p>");
        writer.WriteLine("</header>");
        if (Requirements.Length > 0)
            writer.WriteLine($"<section style=\"margin:28px 0;padding:0 20px;border-left:4px solid #{ExportStyle.Sky}\"><h2 style=\"font-size:18px;margin:0\">{ExportStyle.Prerequisites}</h2><p style=\"margin:4px 0 0\">{Escape(Requirements)}</p></section>");

        void Image(TutorialPage p) => writer.WriteLine($"<figure style=\"margin:18px 0 0;break-inside:avoid\"><img alt=\"{Escape(p.ImageDescription)}\" style=\"display:block;box-sizing:border-box;max-width:100%;height:auto;margin:auto;border:1px solid #{ExportStyle.Line};border-radius:8px\" src=\"data:image/png;base64,{Convert.ToBase64String(p.Image)}\"></figure>");

        int number = 0;
        bool list = false;
        foreach (var page in Pages)
        {
            ct.ThrowIfCancellationRequested();
            bool action = page.IsAction;
            if (!action && list) { writer.WriteLine("</ol>"); list = false; }
            if (page.IsTitleCard)
            {
                Image(page);
                continue;
            }
            if (action)
            {
                if (!list) writer.WriteLine($"<ol role=\"list\" start=\"{number + 1}\" style=\"list-style:none;margin:0;padding:0\">");
                list = true;
                writer.WriteLine("<li>");
            }
            var badge = action ? (++number).ToString("00") : "&#10003;";
            var heading = page.Heading;
            writer.WriteLine($"""
                <section style="border-top:1px solid #{ExportStyle.Line};margin-top:32px;padding-top:28px">
                <h2 style="color:#{ExportStyle.Navy};font:600 24px/1.4 {ExportStyle.WebFont};margin:0 0 10px;break-after:avoid">
                <span style="display:inline-block;vertical-align:middle;width:42px;margin-right:10px;border-radius:50%;background:#{ExportStyle.Blue};color:#fff;text-align:center;font:bold 16px/42px Arial,sans-serif">{badge}</span>
                {Escape(heading)}</h2>
                """);
            if (page.Body.Length > 0)
                writer.WriteLine($"<p style=\"margin:0 0 12px\">{Escape(page.Body)}</p>");
            if (page.Cue.Length > 0)
                writer.WriteLine($"<p style=\"margin:12px 0\"><strong>{page.CueLabel}</strong> &nbsp;<code style=\"background:#{ExportStyle.Mist};color:#{ExportStyle.Navy};padding:4px 8px;white-space:pre-wrap\">{Escape(page.Cue)}</code></p>");
            Image(page);
            writer.WriteLine(action ? "</section></li>" : "</section>");
        }
        if (list) writer.WriteLine("</ol>");
        writer.WriteLine("</article></body></html>");
    }

    private async Task ReplayAsync(TextWriter writer, Func<string, CancellationToken, Task<byte[]>>? speak,
        IProgress<string> progress, CancellationToken ct)
    {
        writer.WriteLine(ReplayHeader);
        writer.WriteLine($"<title>{Escape(Title)}</title>");
        writer.WriteLine(ReplayControls);
        var assets = new Dictionary<string, string>();
        if (IncludeSounds)
        {
            foreach (var cue in Pages.SelectMany(p => p.Sounds).Append(ActionSounds.Completion).DistinctBy(c => c.File).Where(c => c.Available))
            {
                var mime = cue.File.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ? "audio/mpeg" : "audio/wav";
                var bytes = await File.ReadAllBytesAsync(cue.AssetPath, ct);
                assets.Add(cue.File, $"data:{mime};base64,{Convert.ToBase64String(bytes)}");
            }
        }
        for (int i = 0; i < Pages.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var p = Pages[i];
            progress.Report($"Preparing step {i + 1} of {Pages.Length}");
            var audio = speak == null ? null : await speak(p.Script, ct);
            // Use the default JSON encoder to escape HTML delimiters inside the script.
            writer.WriteLine(JsonSerializer.Serialize(new { title = p.Title, alt = p.ImageDescription, caption = p.Direction, action = p.Action,
                focus = p.Focus, side = p.Placement, input = p.Cue, inputStart = p.InputStart, route = p.Route,
                field = p.TypingSize, outline = p.Outline, alignRight = TypingPlayback.AlignRight(p.Cue), camera = CameraAt(i),
                clickCount = FocusOutline.ClickCount(p.Action),
                clickTail = FocusOutline.ClickCount(p.Action) * ActionSounds.RippleSeconds,
                sounds = p.Sounds.Where(cue => assets.ContainsKey(cue.File)).ToArray(), seconds = p.Seconds,
                duration = p.IsTitleCard ? TitleCard.MinimumSeconds(p.Seconds) : p.ShortenedDuration ?? p.Seconds,
                titleHold = p.IsTitleCard ? TitleCard.AfterSpeech : 0, question = p.Question,
                speech = audio == null ? 0 : NarrationCache.ClipSeconds(audio.Length), image = p.Image, audio }) + ",");
        }
        writer.WriteLine("];const effects=" + JsonSerializer.Serialize(assets) + ";");
        writer.WriteLine("const finishCue=" + JsonSerializer.Serialize(assets.ContainsKey(ActionSounds.Completion.File) ? ActionSounds.Completion : null) + ";");
        if (Music.Available)
        {
            var bytes = await File.ReadAllBytesAsync(Music.AssetPath, ct);
            writer.WriteLine("const bedUrl='data:audio/mp4;base64," + Convert.ToBase64String(bytes) + "';");
        }
        else writer.WriteLine("const bedUrl=null;");
        writer.WriteLine("const bedLevel=" + JsonSerializer.Serialize(Music.Volume) + ";");
        writer.WriteLine("const speechLevel=" + JsonSerializer.Serialize(Music.SpeechVolume) + ";");
        writer.WriteLine(FormattableString.Invariant($"const cameraSeconds={CameraShot.Transition},cameraFraction={CameraShot.Fraction},cameraContext={CameraShot.Context};"));
        writer.WriteLine(FormattableString.Invariant($"const pulsePeriod={FocusOutline.Period},rest={FocusOutline.Rest},amplitude={FocusOutline.Amplitude};"));
        writer.WriteLine(FormattableString.Invariant($"const clickDuration={FocusOutline.ClickDuration},doubleClickGap={FocusOutline.DoubleClickGap},clickScale={FocusOutline.ClickScale},clickOpacity={FocusOutline.ClickOpacity};"));
        writer.WriteLine(ReplayScript);
    }

    private static readonly string ReplayHeader = $$"""
        <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src data:; media-src data:; base-uri 'none'; form-action 'none'">
        <style>
        *{box-sizing:border-box}
        body{margin:0;background:#{{ExportStyle.Navy}};color:#{{ExportStyle.Navy}};font:15px/1.4 {{ExportStyle.WebFont}};overflow:hidden}
        main{position:fixed;inset:0;overflow:hidden}section{position:absolute;inset:0;margin:auto}
        img{display:block;width:100%;height:100%;object-fit:contain}
        #pointer{position:absolute;width:clamp(16px,1.5vw,29px);filter:drop-shadow(0 1px 2px #333);pointer-events:none}
        #highlight{position:absolute;pointer-events:none;border-radius:clamp(4px,.65vw,12px);
          border:clamp(1.5px,.2vw,4px) solid #{{ExportStyle.Blue}};box-shadow:0 0 0 1px white,inset 0 0 0 1px white,0 0 12px 3px #{{ExportStyle.Sky}};}
        #card{position:absolute;width:max-content;max-width:min(calc(100% - 24px),clamp(300px,36vw,680px));
          padding:.55em .8em;background:#{{ExportStyle.Mist}};border:1px solid #{{ExportStyle.Line}};border-left:.24em solid #{{ExportStyle.Blue}};border-radius:.34em;box-shadow:0 4px 14px #041f4244;
          font-size:clamp(16px,1.8vw,34px);font-weight:600;overflow:auto;overflow-wrap:anywhere}
        #keys{white-space:pre-wrap;color:#{{ExportStyle.Blue}};font-family:Consolas,monospace}#keys:not(:empty){margin-top:.3em}
        #entry{position:absolute;display:flex;align-items:center;white-space:pre;overflow:hidden;
          padding:0 .55em;background:white;color:#{{ExportStyle.Navy}};border:2px solid #{{ExportStyle.Blue}};border-radius:6px;font:600 clamp(15px,1.8vw,34px) Consolas,monospace}
        #entry[hidden],.mix[hidden]{display:none}
        .mix{position:relative;display:flex}.mix label{display:none;position:absolute;bottom:100%;right:0;padding:12px;
          background:white;border:1px solid #{{ExportStyle.Line}};border-radius:9px;width:175px}
        .mix:hover label,.mix:focus-within label{display:block}
        nav.top .mix label{bottom:auto;top:100%}
        nav{position:absolute;bottom:10px;left:50%;transform:translateX(-50%);width:min(840px,calc(100% - 20px));
          display:flex;gap:6px;flex-wrap:wrap;align-items:center;background:#{{ExportStyle.Mist}};border:1px solid #{{ExportStyle.Line}};
          border-radius:14px;padding:8px;box-shadow:0 3px 18px #0004}
        nav.top{bottom:auto;top:10px}nav.idle{opacity:0;pointer-events:none}
        button,select{font:inherit;border:1px solid #{{ExportStyle.Line}};border-radius:7px;background:white;color:#{{ExportStyle.Navy}};cursor:pointer;min-height:34px}
        button{padding:4px 11px}button:hover,select:hover{background:#{{ExportStyle.Line}}}button:disabled{opacity:.45}
        .audio{padding:4px 8px;font-size:14px}
        button[aria-pressed=true]{background:#{{ExportStyle.Blue}};border-color:#{{ExportStyle.Blue}};color:white}
        .audio svg{vertical-align:middle;width:18px;height:18px;margin-right:5px}
        .audio[aria-pressed=true] .slash{display:none}
        .audio[aria-pressed=true]::after{content:' on'}.audio[aria-pressed=false]::after{content:' off'}
        .audio[aria-pressed=true][data-failed=true]::after{content:' unavailable'}
        :focus-visible{outline:2px solid #{{ExportStyle.Blue}};outline-offset:1px}#play{color:white;background:#{{ExportStyle.Blue}};min-width:64px}
        #jump{flex:1;min-width:68px;text-overflow:ellipsis}input{width:100%;margin:0;accent-color:#{{ExportStyle.Blue}};cursor:pointer}
        #seek::-webkit-slider-thumb{box-shadow:0 0 10px #{{ExportStyle.Sky}}bb;border-radius:50%}
        #seek::-moz-range-thumb{box-shadow:0 0 10px #{{ExportStyle.Sky}}bb;border-radius:50%}
        small{font-variant-numeric:tabular-nums;margin:0 4px;color:#{{ExportStyle.Navy}} }
        @media(max-width:680px){nav{gap:4px;font-size:13px}button{padding:3px 6px}small{display:none}#play{min-width:46px} }
        @media(max-width:485px){#jump{order:1;flex:1 0 100%} }
        @media(prefers-reduced-motion:no-preference){nav{transition:opacity .18s} }
        #quiz{color:#{{ExportStyle.Navy}};background:white;border:1px solid #{{ExportStyle.Line}};border-radius:14px;
          width:min(520px,calc(100% - 24px));max-height:calc(100% - 24px);padding:clamp(14px,3vw,28px);box-shadow:0 12px 42px #0005}
        #quiz::backdrop{background:#07182bc4}#quiz h2{font-size:clamp(18px,2vw,24px);margin:0 0 14px;overflow-wrap:anywhere}
        #quiz label{display:flex;align-items:start;gap:9px;padding:9px;margin:6px 0;border:1px solid #{{ExportStyle.Line}};
          border-radius:7px;cursor:pointer;overflow-wrap:anywhere}#quiz label:has(:checked){background:#{{ExportStyle.Mist}};border-color:#{{ExportStyle.Blue}}}
        #quiz input{width:auto;margin:3px 0 0;flex:none}#quiz-feedback{min-height:1.4em;margin:10px 0}
        #quiz-check{background:#{{ExportStyle.Blue}};color:white}#quiz-review{margin-right:6px}
        </style>
        """;

    private static readonly string ReplayControls = $$"""
        <main><section id="stage"><img id="frame" alt=""><div id="entry" hidden></div><div id="highlight" aria-hidden="true" hidden></div>
        <svg id="pointer" aria-hidden="true" viewBox="0 0 24 32"><path fill="#{{ExportStyle.Navy}}" stroke="white" stroke-width="2" d="M1 1L2 26L9 20L14 31L20 28L15 18L23 17Z"/></svg></section>
        <div id="card" hidden><div id="caption" aria-live="polite"></div><div id="keys"></div></div>
        <nav aria-label="Playback" id="controls">
        <input id="seek" type="range" min="0" step=".01" value="0" aria-label="Playback time">
        <button id="prev" aria-label="Previous step" title="Previous step (←)">◀</button><button id="play">Play</button><button id="next" aria-label="Next step" title="Next step (→)">▶</button>
        <select id="jump" aria-label="Go to step"></select><select id="rate" aria-label="Playback speed"><option value=".5">0.5×</option><option selected value="1">1×</option><option value="1.5">1.5×</option><option value="2">2×</option></select>
        <button id="mute" class="audio" aria-label="Voice narration" aria-pressed="true"><svg aria-hidden="true" viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"><path d="M10.5 6 A3.5 3.5 0 1 1 3.5 6 A3.5 3.5 0 1 1 10.5 6 Z M1.25 17.5 V16 C1.25 11.3 12.75 11.3 12.75 16 V17.5 H1.25 Z M14 5.25 Q16.6 8 14 10.75 M16.5 2.75 Q21.5 8 16.5 13.25"/><path class="slash" d="M2 2L18 18"/></svg>Voice</button>
        <button id="fx" aria-pressed="true">Sounds on</button>
        <button id="music" class="audio" aria-label="Background music" aria-pressed="true"><svg aria-hidden="true" viewBox="0 0 20 20" fill="currentColor"><path d="M6 4L17 2V13A3.4 2.7 0 1 1 15 10.5V6L8 7.3V15A3.4 2.7 0 1 1 6 12.5Z"/><path class="slash" d="M2 2L18 18" stroke="currentColor" stroke-width="2"/></svg>Music</button>
        <small id="time"></small><button id="full" aria-label="Full screen" title="Full screen (F)">⛶</button></nav></main>
        <dialog id="quiz" aria-labelledby="quiz-prompt"><form id="quiz-form">
        <h2 id="quiz-prompt"></h2><div id="quiz-choices" role="radiogroup" aria-labelledby="quiz-prompt"></div>
        <p id="quiz-feedback" role="status"></p><button id="quiz-review" type="button">Review step</button>
        <button id="quiz-check" type="submit" disabled>Check answer</button></form></dialog>
        <script>
        "use strict";
        const pages=[
        """;

    private const string ReplayScript = """
        const $=id=>document.getElementById(id), audio=new Audio(), reduced=matchMedia('(prefers-reduced-motion: reduce)').matches;
        const clips=new Map(Object.entries(effects).map(([name,url])=>[name,new Audio(url)]));
        const bed=bedUrl?new Audio(bedUrl):null;
        audio.volume=speechLevel;
        function volume(id,media,name){
          const button=$(id),wrap=document.createElement('div'),label=document.createElement('label'),slider=document.createElement('input');
          wrap.className='mix';button.before(wrap);wrap.append(button,label);label.append(name+' volume',slider);
          slider.type='range';slider.min=1;slider.max=100;slider.value=Math.round(media.volume*100);
          slider.oninput=()=>media.volume=slider.value/100;
        }
        if(pages[0].audio)volume('mute',audio,'Narration');
        $('music').hidden=!bed;
        if(bed){
          bed.loop=true;bed.volume=bedLevel;
          volume('music',bed,'Music');
          $('music').onclick=()=>{
            bed.muted=!bed.muted;
            $('music').setAttribute('aria-pressed',!bed.muted);
          };
        }
        let soundsOn=true;
        $('fx').hidden=!clips.size;
        function stopClips(){for(const clip of clips.values())clip.pause()}
        $('fx').onclick=()=>{
          soundsOn=!soundsOn;if(!soundsOn)stopClips();
          $('fx').textContent=soundsOn?'Sounds on':'Sounds off';$('fx').setAttribute('aria-pressed',soundsOn);
        };
        function playClip(cue,rate){
          const clip=clips.get(cue.File);
          clip.currentTime=0;clip.volume=cue.Volume;clip.playbackRate=rate;
          clip.play().catch(()=>{$('fx').title='Sound unavailable in this browser'});
        }
        function playClips(p,from,to){
          if(!soundsOn)return;
          for(const cue of p.sounds){
            const time=p.start+p.lead+cue.At;
            if(from<time&&to>=time)playClip(cue,+$('rate').value);
          }
        }
        const frame=$('frame'),stage=$('stage'),card=$('card'),controls=$('controls'),highlight=$('highlight');
        const quiz=$('quiz'),answered=new Set(),choices=$('quiz-choices'),check=$('quiz-check'),feedback=$('quiz-feedback');
        let questionIndex=-1,resumeAfterAnswer=false;
        let total=0,at=0,index=-1,running=false,last=0,waiting=false,loop=0,idle,soundId=0;
        let anchor=0,mapped=0,actionTime=0;
        function project(t){
          return t<=anchor&&anchor>0?t*mapped/anchor:mapped+(t-anchor)*(total-mapped)/(total-anchor);
        }
        function unproject(t){
          return t<=mapped&&mapped>0?t*anchor/mapped:anchor+(t-mapped)*(total-anchor)/(total-mapped);
        }
        function plan(reset=false){
          const prior=total&&!reset?project(at)/total:0;
          total=0;
          for(const p of pages){
            if(reset)p.lead=audio.muted?0:p.speech;
            p.start=total;
            total+=p.titleHold?Math.max(p.duration,p.lead+p.titleHold):p.lead+p.duration;
            p.end=total;
          }
          anchor=prior>0&&prior<1&&at<total?at:0;mapped=anchor?prior*total:0;
          $('seek').max=total;
        }
        pages.forEach((p,i)=>$('jump').add(new Option((i+1)+' · '+p.title,i)));
        plan(true);$('mute').hidden=!pages[0].audio;
        function layout(){
          if(index<0||!frame.naturalWidth)return;
          const W=innerWidth,H=innerHeight,s=Math.min(W/frame.naturalWidth,H/frame.naturalHeight);
          const w=frame.naturalWidth*s,h=frame.naturalHeight*s,p=pages[index],end=p.route.at(-1),focus=p.focus||end;
          stage.style.width=w+'px';stage.style.height=h+'px';
          const c=p.camera,d=p.end-p.start,span=Math.min(cameraSeconds,d*cameraFraction);
          const entering=at-p.start<span,from=entering?c.From:null;
          const edge=entering?at-p.start:c.HoldEnd?d:p.end-at;
          const u=reduced||span<=0?0:Math.max(0,Math.min(1,(edge/span-cameraContext)/(1-cameraContext)));
          const mix=(a,b)=>a+(b-a)*u*u*(3-2*u),z=reduced?1:mix(from?.Zoom??1,c.Zoom);
          const ax=mix(from?.X??c.X,c.X),ay=mix(from?.Y??c.Y,c.Y);
          stage.style.transformOrigin=ax*100+'% '+ay*100+'%';
          stage.style.transform='scale('+z+')';
          $('pointer').style.transformOrigin='0 0';
          $('pointer').style.transform='scale('+(1/z)+')';
          const X=v=>(W-w)/2+w*(ax+(v[0]-ax)*z),Y=v=>(H-h)/2+h*(ay+(v[1]-ay)*z);
          const x=focus?X(focus):W/2,y=focus?Y(focus):H/2;
          const radius=p.field?0:Math.min(42,Math.max(18,Math.min(w,h)/27));
          if(p.outline&&!p.field){
            const diameter=2*radius+'px';
            Object.assign(highlight.style,{left:focus[0]*100+'%',top:focus[1]*100+'%',width:diameter,height:diameter,
              borderRadius:'50%',transform:'translate(-50%,-50%) scale(calc(var(--click-scale,1) / '+z+'))'});
          }
          if(p.field){
            const ew=w*p.field[0],eh=h*p.field[1],font=Math.min(eh*.57,Math.max(15,W*.022));
            const left=Math.max(0,Math.min(w-ew,w*focus[0]-ew/2)),up=Math.max(0,Math.min(h-eh,h*focus[1]-eh/2));
            Object.assign($('entry').style,{left:left+'px',top:up+'px',width:ew+'px',height:eh+'px',
              justifyContent:p.alignRight?'safe flex-end':'flex-start',fontSize:font+'px',borderWidth:Math.min(2,font*.12)+'px',
              padding:'0 '+Math.min(ew*.1,font*.45)+'px',borderRadius:font/5+'px'});
          }
          controls.classList.toggle('top',y>H/2&&H-y<controls.offsetHeight+60);
          if(card.hidden)return;
          const gap=Math.max(12,Math.min(32,W/64)),margin=12,bar=controls.offsetHeight+20;
          const top=controls.classList.contains('top')?bar:margin,bottom=H-(top===margin?bar:margin);
          const width=card.offsetWidth,height=card.scrollHeight+2;
          const cx=Math.max(margin,Math.min(W-margin-width,x-width/2));
          const fits=(a,b)=>!end||Math.hypot(X(end)-x,Y(end)-y)<1||X(end)<a-gap||X(end)>a+width+gap||Y(end)<b-gap||Y(end)>b+height+gap;
          let best=null;
          function consider(side,a,b,room){
            if(a<margin||a+width>W-margin||room<=0)return;
            const visible=Math.min(room,height);
            const pos=Math.max(top,Math.min(bottom-visible,b));
            const score=visible*10+(fits(a,pos)?2:0)+(side===p.side?1:0);
            if(!best||score>best.score)best={a,b:pos,visible,score};
          }
          if(p.outline){
            const a=Math.min(X(p.outline),x-radius),b=Math.min(Y(p.outline),y-radius);
            const right=Math.max(X(p.outline)+p.outline[2]*w*z,x+radius),low=Math.max(Y(p.outline)+p.outline[3]*h*z,y+radius);
            consider('left',a-gap-width,y-height/2,bottom-top);
            consider('right',right+gap,y-height/2,bottom-top);
            consider('above',cx,b-gap-height,Math.min(bottom,b-gap)-top);
            consider('below',cx,low+gap,bottom-Math.max(top,low+gap));
          }
          if(!best)consider('center',cx,bottom-height,bottom-top);
          if(best){
            card.style.left=best.a+'px';card.style.top=best.b+'px';card.style.maxHeight=best.visible+'px';
          }
        }
        frame.onload=layout;window.onresize=layout;
        new ResizeObserver(layout).observe(controls);
        function wake(){
          controls.classList.remove('idle');clearTimeout(idle);
          if(running)idle=setTimeout(()=>{if(!controls.querySelector(':focus-visible,.mix:hover'))controls.classList.add('idle')},1800);
        }
        document.onpointermove=document.onpointerdown=controls.onfocusin=wake;
        $('full').hidden=!document.fullscreenEnabled;
        $('full').onclick=async()=>{
          try{if(document.fullscreenElement)await document.exitFullscreen();else await document.documentElement.requestFullscreen()}
          catch{$('full').title='Full screen unavailable in this browser'}
        };
        document.onfullscreenchange=()=>{
          $('full').title=document.fullscreenElement?'Exit full screen (F)':'Full screen (F)';
          $('full').setAttribute('aria-label',$('full').title);layout();
        };
        function sound(){
          const id=++soundId,p=pages[index];waiting=false;audio.pause();
          if(!p.audio||!running||audio.muted||at-actionTime>=p.start+p.lead)return;
          $('mute').setAttribute('data-failed',false);
          waiting=true;audio.currentTime=Math.max(0,at-p.start-actionTime);audio.playbackRate=+$('rate').value;
          function finish(failed){
            if(id!==soundId||!waiting)return;
            waiting=false;p.lead=Math.max(0,at-p.start-actionTime);plan();updatePosition();
            if(failed)$('mute').setAttribute('data-failed',true);
          }
          audio.onended=()=>finish(false);audio.onerror=()=>finish(true);
          audio.play().catch(()=>finish(true));
        }
        function show(t,reset=false){
          at=Math.min(total,Math.max(0,t));let i=pages.findLastIndex(p=>p.start<=at),p=pages[i];
          const blocked=pages.findIndex((step,n)=>step.question&&!answered.has(n)&&(n<i||n===i&&at>=step.end));
          if(blocked>=0){i=blocked;p=pages[i];at=p.end;resumeAfterAnswer=running;pause()}
          const dt=actionTime=Math.max(0,at-p.start-p.lead);
          if(i!==index){
            stopClips();
            index=i;$('frame').src='data:image/png;base64,'+p.image;$('frame').alt=p.alt;
            $('caption').textContent=p.caption;$('keys').textContent='';card.hidden=!p.caption&&!p.input;card.scrollTop=0;
            highlight.hidden=!p.outline;
            $('entry').hidden=!p.field;
            p.chars??=typeof Intl.Segmenter==='function'?Array.from(new Intl.Segmenter().segment(p.input),v=>v.segment):Array.from(p.input);
            if(p.outline&&p.field){
              const [left,top,width,height]=p.outline.map(n=>n*100+'%');
              Object.assign(highlight.style,{left,top,width,height,borderRadius:'',transform:''});
            }
            if(frame.complete)layout();
            $('jump').value=i;$('prev').disabled=!i;$('next').disabled=i===pages.length-1;
            if(p.audio)audio.src='data:audio/mpeg;base64,'+p.audio;sound();
          }else if(reset)sound();
          const reach=p.inputStart,pos=(reduced?1:Math.min(1,dt/p.seconds))*(p.route.length-1);
          const lo=p.route[Math.floor(pos)],hi=p.route[Math.ceil(pos)],u=pos-Math.floor(pos);
          const r=p.action==='Drag'&&dt>=reach?p.route.at(-1):lo&&hi?lo.map((v,j)=>v+(hi[j]-v)*u):null;
          $('pointer').style.display=r&&!p.field?'block':'none';
          $('pointer').style.opacity=p.clickTail?Math.max(0,Math.min(1,(reach+p.clickTail-dt)/.18)):1;
          if(r){$('pointer').style.left=r[0]*100+'%';$('pointer').style.top=r[1]*100+'%'}
          let chars=p.chars,count=dt<reach?0:p.action==='Shortcut'||reduced?chars.length:Math.floor(chars.length*(dt-reach)/((p.seconds-reach)*.8));
          const keys=chars.slice(0,count).join('');
          if(p.field){
            const entry=$('entry'),text=keys.replace(/[\r\n]+/g,' ')+(dt>=reach&&count<chars.length?'▏':'');
            if(entry.textContent!==text){entry.textContent=text;entry.scrollLeft=entry.scrollWidth}
          }else if($('keys').textContent!==keys){$('keys').textContent=keys;layout()}
          updatePosition();
          if(blocked>=0)ask(blocked);
        }
        function ask(i){
          questionIndex=i;const question=pages[i].question;
          $('quiz-prompt').textContent=question.Prompt;feedback.textContent='';choices.replaceChildren();
          check.textContent='Check answer';check.disabled=true;
          question.Choices.forEach((choice,n)=>{
            const label=document.createElement('label'),radio=document.createElement('input');
            radio.type='radio';radio.name='answer';radio.value=n;
            label.append(radio,document.createTextNode(choice));choices.append(label);
          });
          quiz.showModal();
        }
        choices.onchange=()=>{check.disabled=false;feedback.textContent=''};
        quiz.oncancel=e=>{e.preventDefault()};
        $('quiz-review').onclick=()=>{
          const p=pages[questionIndex];quiz.close();show(p.start,true);$('play').focus();
        };
        $('quiz-form').onsubmit=e=>{
          e.preventDefault();const i=questionIndex,p=pages[i];
          if(answered.has(i)){
            quiz.close();show(p.end,true);$('play').focus();
            if(resumeAfterAnswer&&at<total)toggle();
            else if(resumeAfterAnswer&&soundsOn&&finishCue)playClip(finishCue,1);
            return;
          }
          const choice=choices.querySelector('input:checked');
          if(!choice)return;
          if(+choice.value!==p.question.Correct){feedback.textContent='Try again.';return}
          answered.add(i);feedback.textContent='Correct.';
          check.textContent=i===pages.length-1?'Finish':'Continue';
          choices.querySelectorAll('input').forEach(input=>input.disabled=true);
        };
        function updatePosition(){
          if(index>=0&&!highlight.hidden){
            const p=pages[index],pulse=reduced?rest:rest+amplitude*Math.sin(2*Math.PI*(at-p.start)/pulsePeriod);
            let elapsed=actionTime-p.inputStart,click=0;
            if(!reduced&&p.clickCount&&elapsed>=0){
              if(p.clickCount===2&&elapsed>=doubleClickGap)elapsed-=doubleClickGap;
              click=Math.max(0,1-elapsed/clickDuration);
            }
            highlight.style.setProperty('--click-scale',1+clickScale*click);
            highlight.style.opacity=pulse+(1-pulse)*clickOpacity*click;
          }
          if(!reduced&&index>=0&&pages[index].camera.Zoom>1)layout();
          $('seek').value=project(at);$('time').textContent=Math.floor(at)+' / '+Math.floor(total)+' s';
        }
        function pause(){cancelAnimationFrame(loop);running=false;waiting=false;audio.pause();bed?.pause();stopClips();$('play').textContent='Play';wake()}
        function tick(now){
          if(!running)return;let p=pages[index],t=at+(now-last)/1000*$('rate').value;last=now;
          if(waiting){
            const lead=t-p.start-actionTime;
            if(t>=p.end-.05){p.lead=lead+1;plan()}
            at=Math.max(at,t);updatePosition();
          }else{
            const next=Math.max(at,Math.min(t,p.end));playClips(p,at,next);show(next);
          }
          if(!running)return;
          if(at>=total){
            pause();
            if(soundsOn&&finishCue)playClip(finishCue,1);
          }else loop=requestAnimationFrame(tick)
        }
        function toggle(){
          if(running){pause();return}
          stopClips();
          if(at>=total){answered.clear();plan(true);show(0,true)}
          if(bed){
            if(!at)bed.currentTime=0;
            bed.play().then(()=>$('music').setAttribute('data-failed',false),()=>$('music').setAttribute('data-failed',true));
          }
          running=true;wake();last=performance.now();$('play').textContent='Pause';sound();loop=requestAnimationFrame(tick)
        }
        function jump(i){pause();show(pages[Math.max(0,Math.min(pages.length-1,i))].start,true)}
        $('prev').onclick=()=>jump(index-1);$('next').onclick=()=>jump(index+1);$('play').onclick=toggle;
        $('jump').onchange=e=>jump(+e.target.value);$('seek').oninput=e=>{pause();show(unproject(+e.target.value),true)};
        $('rate').onchange=()=>audio.playbackRate=+$('rate').value;
        $('mute').onclick=()=>{
          audio.muted=!audio.muted;$('mute').setAttribute('aria-pressed',!audio.muted);
          const p=pages[index];
          for(const item of pages.slice(index))item.lead=audio.muted?0:item.speech;
          p.lead+=Math.max(0,at-p.start-actionTime);
          plan();updatePosition();sound();
        };
        document.onkeydown=e=>{if(quiz.open)return;wake();if(e.key.toLowerCase()==='f'&&!e.ctrlKey&&!e.altKey&&!e.metaKey&&!$('full').hidden)$('full').click();if(e.target.matches('input,select,button'))return;
          if(e.key===' '){e.preventDefault();toggle()}if(e.key==='ArrowLeft')jump(index-1);if(e.key==='ArrowRight')jump(index+1)};
        show(0);
        </script></html>
        """;
}
