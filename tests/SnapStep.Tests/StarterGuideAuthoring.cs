using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    // Opt-in authoring harness. Operate the temporary Studio window, then stop
    // the real recorder to save the captured events and frames as a demo project.
    [Fact, Trait("Category", "Desktop")]
    public Task RecordStarterGuideForPackaging() => Sta(async () =>
    {
        if (Environment.GetEnvironmentVariable("SNAPSTEP_STARTER_GUIDE") is not { Length: > 0 } output) return;
        var folder = Directory.CreateTempSubdirectory("SnapStep_demo_capture_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var studio = new MainWindow(profile, false) { Width = 1350, Height = 850, Topmost = true };
            try
            {
                studio.SwitchTo(null);
                studio.InspectorTabs.SelectedItem = studio.Guided;
                if (studio.Narrate.IsChecked == true) Push(studio.Narrate);
                if (studio.MusicToggle.IsChecked == true) Push(studio.MusicToggle);
                studio.Title = "SnapStep demo capture";
                StudioTheme.Apply(studio, dark: true);
                studio.Show();
                var target = new WindowTarget(new WindowInteropHelper(studio).Handle, (uint)Environment.ProcessId,
                    GetCurrentThreadId(), studio.Title);
                var bar = new RecordingBar(target, new(true, true, true)) { ShowActivated = false, Left = 12 };
                bar.Show();
                try
                {
                    for (int i = 0; i < 2100 && bar.IsVisible; i++) await Task.Delay(100);
                }
                finally { bar.Close(); }
                var captured = await bar.FinishAsync();
                Assert.True(captured.Events.Length >= 4, "Record at least four actions in the SnapStep editor.");
                Assert.Equal(captured.Events.Length, bar.Images.Count);
                var draft = captured.WithTitleCard("Getting started with SnapStep");
                var opening = draft.Timeline.Steps[0] with
                {
                    Instruction = "Choose New recording and pick a screen, window, or region. Click through a short task, then choose Stop. This demo shows how to refine the captured guide and preview it."
                };
                draft = draft with { Timeline = draft.Timeline with { Steps = draft.Timeline.Steps.SetItem(0, opening) } };
                var voice = new EdgeVoice("en-US-AvaNeural", "Microsoft Ava Online (Natural)", "en-US");
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                using var guide = ProjectFile.Create(output, draft, new(bar.Images), MusicSelection.NewGuide, voice);
            }
            finally { studio.Close(); }
        }
        finally { folder.Delete(true); }
    }, timeoutSeconds: 240);

    [Fact, Trait("Category", "Desktop")]
    public Task FinalizeStarterGuideForPackaging() => Sta(async () =>
    {
        if (Environment.GetEnvironmentVariable("SNAPSTEP_CAPTURED_GUIDE") is not { Length: > 0 } input ||
            Environment.GetEnvironmentVariable("SNAPSTEP_STARTER_GUIDE") is not { Length: > 0 } output) return;
        using var source = ProjectFile.Open(input);
        var recording = source.Recording;
        Assert.Equal(new[] { Gesture.Click, Gesture.Click, Gesture.Click, Gesture.TypeText,
            Gesture.Click, Gesture.Click, Gesture.Click, Gesture.Click }, recording.Events.Select(frame => frame.Gesture));
        Assert.Equal("Open the Class list, then choose Server.", recording.Timeline.Steps[4].Demo?.Input);
        var steps = recording.Timeline.Steps.ToBuilder();
        void Caption(int index, string title, string instruction) =>
            steps[index] = steps[index] with { Title = title, Instruction = instruction, Seconds = 6 };
        Caption(1, "Select a step", "In the Steps list, select the action you want to improve. This demo uses Choose a class.");
        Caption(2, "Open the instruction field", "In Guided, click On-screen instruction. The same direction appears beside the target on the canvas.");
        Caption(4, "Make the instruction specific", "Name the control and the option. Here, tell the viewer to open the Class list and choose Server.");
        Caption(5, "Save your edit", "Choose Save changes. If you need the earlier wording, use Undo in the toolbar.");
        Caption(6, "Play the walkthrough", "Press Play to see the action as a viewer would. Check that the instruction gives a beginner enough time to follow.");
        Caption(7, "Jump to another step", "Click or drag on the screenshot timeline to inspect another point in the walkthrough.");
        Caption(8, "Export a copy to share", "Choose Export, then pick a format. Select Offline replay for an interactive guide or MP4 for video. Review the images and text before exporting.");
        steps.RemoveAt(3); // A repeated click on the same instruction field.
        recording = recording with { Timeline = recording.Timeline with { Steps = steps.ToImmutable() } };
        var audio = new Dictionary<string, byte[]>();
        if (Environment.GetEnvironmentVariable("SNAPSTEP_STARTER_EDGE_SPEECH") is { Length: > 0 } support)
        {
            using var narrator = new EdgeNarrator(support);
            foreach (var step in recording.Timeline.Steps)
            {
                string script = SlideNarration.Script(step);
                audio.Add(NarrationCache.Key(source.Voice, script), await narrator.SynthesizeAsync(source.Voice, script, 1, default));
            }
        }
        using var project = ProjectFile.Create(output, recording, source.Images, source.Music, source.Voice, audio);
    }, timeoutSeconds: 150);
}
