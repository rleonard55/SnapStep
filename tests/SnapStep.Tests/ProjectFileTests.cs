using System.IO;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    private static readonly EdgeVoice PortableVoice = new("en-US-AvaNeural", "Microsoft Ava Online (Natural)", "en-US");

    [Fact]
    public Task ProjectFileMovesBetweenProfilesWithEditsImagesAndPreparedAudio() => Sta(async () =>
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_move_");
        try
        {
            var source = Calculation().WithTitleCard("Example");
            // Locally generated silent MP3 frames. Both typing steps share a script.
            var clip = new byte[417 * 16];
            for (int offset = 0; offset < clip.Length; offset += 417)
                new byte[] { 0xff, 0xfb, 0x90, 0xc0 }.CopyTo(clip, offset);
            var image = TutorialExport.Encode(TitleArtwork.Render(source.Timeline.Steps[0]), true);
            var path = ProjectFile.NewPath(root.FullName, "Example.snapstep");
            Assert.Equal("Example.snapstep", Path.GetFileName(path));
            using (var file = ProjectFile.Create(path, source, new() { [0] = image }, MusicSelection.NewGuide, PortableVoice))
            {
                Assert.Throws<IOException>(() => ProjectFile.Open(path));
                Assert.Throws<IOException>(() => ProjectFile.Create(path, source, [], MusicSelection.Default, PortableVoice));
            }
            using (var first = new LocalProfile(Path.Combine(root.FullName, "first")))
            {
                var studio = new MainWindow(first, false, new(null, TimeProvider.System),
                    synthesize: (_, _, _) => Task.FromResult(clip));
                try
                {
                    studio.TryOpenProjectFile(path);
                    Assert.Equal("Example", studio.ProjectName.Text);
                    Assert.Equal(path, studio.ProjectName.ToolTip);
                    Assert.Equal(Visibility.Collapsed, studio.LocalProjectStatus.Visibility);
                    Assert.Equal("Project opened.", studio.Notice.Text);
                    Assert.Equal(Visibility.Visible, studio.SaveCopy.Visibility);
                    Assert.Equal(Visibility.Visible, studio.ShowProjectFile.Visibility);
                    Assert.Equal(MusicSelection.NewGuide, studio.Music.Selection);
                    studio.Music.Selection = new("Tech Pulse", 9);
                    studio.SaveMusicSelection();
                    studio.Instruction.Text = "Practice adding two numbers.";
                    Push(studio.SaveButton);
                    await studio.AudioPreparation;
                    Assert.Contains("ready", studio.VoiceDisclosure.Text);
                    Push(studio.UndoButton);
                    Assert.Equal(source.Timeline.Steps[0].Instruction, studio.Instruction.Text);
                    Push(studio.RedoButton);
                    await studio.AudioPreparation;
                }
                finally { studio.Close(); }
            }
            var moved = Path.Combine(root.CreateSubdirectory("destination").FullName, "Renamed.snapstep");
            File.Move(path, moved);
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(moved)!));
            using (var file = ProjectFile.Open(moved))
            {
                Assert.Equal(image, file.Images[0]);
                Assert.Equal(4, file.Editor.Current.Revision);
                Assert.Equal(3, file.Editor.Current.History.Length);
                var cache = new NarrationCache(Path.Combine(root.FullName, "empty"),
                    (_, _, _) => throw new InvalidOperationException("Unexpected synthesis"), file.Audio);
                foreach (var step in file.Editor.Current.Steps)
                    Assert.Equal(clip, await cache.GetAsync(file.Voice, SlideNarration.Script(step), default));
            }
            using var second = new LocalProfile(Path.Combine(root.FullName, "second"));
            var requests = 0;
            var reopened = new MainWindow(second, false, new(null, TimeProvider.System),
                synthesize: (_, _, _) => { requests++; return Task.FromResult(new byte[1800]); });
            try
            {
                reopened.TryOpenProjectFile(moved);
                Assert.Equal("Renamed", reopened.ProjectName.Text);
                Assert.Equal("Practice adding two numbers.", reopened.Instruction.Text);
                Assert.Equal("123", reopened.ExportPages()[1].Input);
                Assert.Equal("456", reopened.ExportPages()[3].Input);
                Assert.Equal(new MusicSelection("Tech Pulse", 9), reopened.Music.Selection);
                Assert.Equal(0, requests);
                Push(reopened.Narrate);
                reopened.Instruction.Text = "Changed on the second PC.";
                Push(reopened.SaveButton);
                await reopened.AudioPreparation;
                Assert.Equal(0, requests);
            }
            finally { reopened.Close(); }
            using var result = ProjectFile.Open(moved);
            Assert.Equal("Changed on the second PC.", result.Recording.Timeline.Steps[0].Instruction);
            Assert.DoesNotContain(NarrationCache.Key(PortableVoice, SlideNarration.Script(result.Editor.Current.Steps[0])), result.Audio.Keys);
            var expected = source.Timeline.Steps.Skip(1).Select(s => NarrationCache.Key(PortableVoice, SlideNarration.Script(s)));
            Assert.True(expected.ToHashSet().SetEquals(result.Audio.Keys));
        }
        finally { root.Delete(true); }
    });

    [Fact]
    public Task ProjectFileCopiesLegacyFolderWithoutTransferringProfileOrGrant() => Sta(async () =>
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_legacy_");
        try
        {
            var original = Calculation().WithTitleCard("Example");
            var image = TutorialExport.Encode(TitleArtwork.Render(original.Timeline.Steps[0]), true);
            var legacy = ProjectFolders.Create(root.FullName, "Older project", original, new() { [1] = image });
            using var profile = new LocalProfile(Path.Combine(root.FullName, "local"));
            var mcp = new StudioMcp(null, TimeProvider.System);
            var studio = new MainWindow(profile, false, mcp, synthesize: (_, _, _) => throw new InvalidOperationException());
            string path = ProjectFile.NewPath(root.FullName, "Portable");
            try
            {
                studio.OpenProjectFolder(legacy);
                Assert.Equal(Visibility.Collapsed, studio.ShowProjectFile.Visibility);
                Push(studio.Narrate);
                studio.Instruction.Text = "Add two numbers.";
                Assert.Throws<InvalidDataException>(() => studio.SaveProjectCopy(path));
                Push(studio.SaveButton);
                await studio.AudioPreparation;
                studio.SaveProjectCopy(path);
                Assert.Equal("Older project", studio.ProjectName.Text);
                Assert.Throws<IOException>(() => studio.SaveProjectCopy(path));
                using (var zip = ZipFile.OpenRead(path))
                    Assert.Equal(["project.json", "images/0001.jpg"], zip.Entries.Select(e => e.FullName));
                mcp.Authorize(Grant.EditGuide);
                studio.TryOpenProjectFile(path);
                Assert.Equal(Grant.None, mcp.Access);
                Assert.Equal("Add two numbers.", studio.Instruction.Text);
                studio.Instruction.Text = "Only in the copy.";
                Push(studio.SaveButton);
                await studio.AudioPreparation;
                var broken = ProjectFile.NewPath(root.FullName, "Broken");
                File.WriteAllText(broken, "invalid");
                studio.TryOpenProjectFile(broken);
                Assert.Equal("Portable", studio.ProjectName.Text);
                Assert.Equal("Only in the copy.", studio.Instruction.Text);
            }
            finally { studio.Close(); }
            using var reopened = ProjectFolders.Open(legacy).Store;
            Assert.Equal("Add two numbers.", reopened.ReadRecording(original.Id).Timeline.Steps[0].Instruction);
            using var copy = ProjectFile.Open(path);
            Assert.Equal("Only in the copy.", copy.Editor.Current.Steps[0].Instruction);
            Assert.Equal(image, copy.Images[1]);
        }
        finally { root.Delete(true); }
    });

    [Fact]
    public Task RecordingWithConflictingPathReopensAsARecoveredProject() => Sta(() =>
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_recovery_");
        try
        {
            using var profile = new LocalProfile(root.CreateSubdirectory("profile").FullName);
            var choices = new RecordingChoices { ParentFolder = root.FullName, ProjectName = "Existing" };
            var original = Calculation();
            var target = ProjectFile.NewPath(choices.ParentFolder, choices.ProjectName);
            using (ProjectFile.Create(target, original, [], MusicSelection.NewGuide, PortableVoice)) { }
            var recording = Calculation().WithTitleCard("Recovered instructions");
            var image = TutorialExport.Encode(TitleArtwork.Render(recording.Timeline.Steps[0]), true);
            const string transcript = "Synthetic context for the recovered guide.";
            var studio = new MainWindow(profile, false);
            string recovered;
            try
            {
                Assert.Contains("recovery .snapstep file", studio.SaveAndOpenRecording(choices, recording, new() { [0] = image }, transcript));
                recovered = Assert.IsType<string>(studio.ProjectName.ToolTip);
                Assert.Equal(profile.ProjectsDirectory, Path.GetDirectoryName(recovered));
                Assert.Equal("Recovered instructions", studio.TitleInput.Text);
                Assert.Empty(profile.Recordings());
            }
            finally { studio.Close(); }

            using var reopened = ProjectFile.Open(recovered);
            Assert.Equal(recording.Id, reopened.Recording.Id);
            Assert.Equal(image, reopened.Images[0]);
            Assert.Equal(transcript, reopened.Transcript);
            using var unchanged = ProjectFile.Open(target);
            Assert.Equal(original.Id, unchanged.Recording.Id);
        }
        finally { root.Delete(true); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task SettingsUsesSeparateWindowAndTimelineShowsAStillWithoutSeeking() => Sta(() =>
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_settings_");
        try
        {
            using var profile = new LocalProfile(root.FullName);
            var recording = Calculation().WithTitleCard("Example guide");
            string path = ProjectFile.NewPath(root.FullName, "Example guide");
            using (ProjectFile.Create(path, recording, [], MusicSelection.NewGuide, PortableVoice)) { }
            var studio = new MainWindow(profile, false);
            studio.Show();
            try
            {
                studio.TryOpenProjectFile(path);
                studio.UpdateLayout();
                Assert.Empty(studio.VoiceDisclosure.Text);
                Push(studio.Settings);
                var settings = Window.GetWindow(studio.SettingsTabs);
                Assert.NotSame(studio, settings);
                Assert.True(settings.IsVisible);
                Assert.Equal(5, studio.SettingsTabs.Items.Count);
                Assert.Same(studio.UpdatesTab, studio.SettingsTabs.Items[4]);
                Assert.Matches(@"^SnapStep \d+\.\d+\.\d+", studio.InstalledVersion.Text);
                Assert.Equal(Dock.Left, studio.SettingsTabs.TabStripPlacement);
                Assert.Equal("Example guide", studio.SettingsProjectName.Text);
                Assert.True(studio.RenameProject.IsVisible);
                var projects = Assert.IsType<StackPanel>(((ScrollViewer)((TabItem)studio.SettingsTabs.Items[0]).Content).Content);
                var demoCard = Assert.Single(projects.Children.OfType<Border>(), card => card != studio.CurrentProjectCard);
                var demoButton = Assert.Single(((DockPanel)demoCard.Child).Children.OfType<Button>());
                Assert.Equal("Open demo project", AutomationProperties.GetName(demoButton));

                void SaveAppearance(string page)
                {
                    if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is not { } folder) return;
                    foreach (bool dark in new[] { false, true })
                    {
                        StudioTheme.Apply(settings, dark);
                        settings.UpdateLayout();
                        var surface = studio.SettingsTabs;
                        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth),
                            (int)Math.Ceiling(surface.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(surface);
                        using var output = File.Create(Path.Combine(folder, $"settings-{page}-{(dark ? "dark" : "light")}.png"));
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        encoder.Save(output);
                    }
                }
                SaveAppearance("projects");
                studio.SettingsTabs.SelectedIndex = 1;
                settings.UpdateLayout();
                Assert.True(studio.PlaybackSounds.IsVisible && studio.Music.IsVisible);
                Assert.Equal("Action sounds", AutomationProperties.GetName(studio.PlaybackSounds));
                Push(studio.PlaybackSounds);
                Assert.False(studio.PlaybackSounds.IsChecked);
                Push(studio.PlaybackSounds);
                SaveAppearance("playback");
                studio.SettingsTabs.SelectedIndex = 2;
                settings.UpdateLayout();
                Assert.True(studio.LocalOcrEnabled.IsVisible);
                Assert.Equal("Local OCR suggestions", AutomationProperties.GetName(studio.LocalOcrEnabled));
                studio.SettingsTabs.SelectedIndex = 3;
                settings.UpdateLayout();
                Assert.Equal("No client connected", studio.McpStatus.Text);
                Assert.False(studio.GrantButton.IsVisible);
                SaveAppearance("mcp");
                settings.Width = settings.MinWidth;
                settings.Height = settings.MinHeight;
                studio.SettingsTabs.SelectedIndex = 0;
                settings.UpdateLayout();
                Assert.True(studio.RenameProject.IsVisible);
                SaveAppearance("compact");
                settings.Close();
                Assert.Same(studio.SettingsHost, LogicalTreeHelper.GetParent(studio.SettingsTabs));

                double playhead = studio.Seek.Value;
                studio.ShowScrubPreview(0, 0);
                Assert.True(studio.ScrubPreview.IsOpen);
                Assert.NotNull(studio.ScrubImage.Source);
                Assert.Contains("Example guide", studio.ScrubCaption.Text);
                studio.ShowScrubPreview(100, studio.Seek.Segments[1].Start);
                Assert.Null(studio.ScrubImage.Source);
                Assert.Equal(Visibility.Visible, studio.ScrubEmpty.Visibility);
                Assert.Equal(playhead, studio.Seek.Value);
                Push(studio.CloseProject);
                Assert.False(studio.ScrubPreview.IsOpen);
            }
            finally { studio.Close(); }
            return Task.CompletedTask;
        }
        finally { root.Delete(true); }
    });

    [Fact]
    public Task RenamingOpenProjectPreservesDraftUndoAndFileContents() => Sta(() =>
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_rename_");
        try
        {
            var path = ProjectFile.NewPath(root.FullName, "Original");
            var source = Calculation().WithTitleCard("Cover title");
            using (ProjectFile.Create(path, source, [], MusicSelection.Default, PortableVoice, transcript: "Test transcript.")) { }
            using var profile = new LocalProfile(Path.Combine(root.FullName, "profile"));
            var studio = new MainWindow(profile, false);
            try
            {
                studio.TryOpenProjectFile(path);
                Assert.Equal(Visibility.Visible, studio.RenameProject.Visibility);
                Push(studio.Narrate);
                studio.Instruction.Text = "A saved change.";
                Push(studio.SaveButton);
                studio.Instruction.Text = "An unsaved change.";

                var occupied = ProjectFile.NewPath(root.FullName, "Occupied");
                File.WriteAllText(occupied, "Leave this alone.");
                Assert.Throws<IOException>(() => studio.RenameOpenProject("Occupied"));
                Assert.Throws<InvalidDataException>(() => studio.RenameOpenProject("../elsewhere"));
                Assert.Equal("Original", studio.ProjectName.Text);
                Assert.True(File.Exists(path));
                Assert.Equal("Leave this alone.", File.ReadAllText(occupied));

                studio.RenameOpenProject("Renamed");
                var renamed = Path.Combine(root.FullName, "Renamed.snapstep");
                Assert.False(File.Exists(path));
                Assert.True(File.Exists(renamed));
                Assert.Equal("Renamed", studio.ProjectName.Text);
                Assert.Equal(renamed, studio.ProjectName.ToolTip);
                Assert.Equal("Cover title", studio.TitleInput.Text);
                Assert.Equal("An unsaved change.", studio.Instruction.Text);

                studio.RenameOpenProject("renamed");
                Assert.Equal("renamed", studio.ProjectName.Text);
                Push(studio.SaveButton);
                Push(studio.UndoButton);
                Assert.Equal("A saved change.", studio.Instruction.Text);
            }
            finally { studio.Close(); }

            string final = Directory.GetFiles(root.FullName, "*.snapstep").Single(file =>
                Path.GetFileName(file).StartsWith("renamed", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("renamed.snapstep", Path.GetFileName(final));
            using var reopened = ProjectFile.Open(final);
            Assert.Equal(source.Id, reopened.Recording.Id);
            Assert.Equal("Cover title", reopened.Editor.Current.Steps[0].Title);
            Assert.Equal("A saved change.", reopened.Editor.Current.Steps[0].Instruction);
            Assert.Equal("Test transcript.", reopened.Transcript);
            return Task.CompletedTask;
        }
        finally { root.Delete(true); }
    });

    [Fact]
    public void ProjectFileRetriesAnEditAfterAReaderBlocksReplacement()
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_retry_");
        try
        {
            var path = ProjectFile.NewPath(root.FullName, "Guide");
            using var file = ProjectFile.Create(path, Calculation(), [], MusicSelection.Default, PortableVoice);
            void Change() => file.Editor.Execute(1, [new("step-1", "evt-0001", "title", "Retried")]);
            using (var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var error = Record.Exception(Change);
                Assert.True(error is IOException or UnauthorizedAccessException);
                Assert.Equal(1, file.Editor.Current.Revision);
                Assert.False(file.Editor.CanUndo);
                Assert.Single(Directory.GetFiles(root.FullName));
            }
            Change();
            Assert.Equal(2, file.Editor.Current.Revision);
            file.Dispose();
            using var verified = ProjectFile.Open(path);
            Assert.Equal("Retried", verified.Editor.Current.Steps[0].Title);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void ProjectFileRejectsUnsafeNamesAndExternalReplacement()
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_conflict_");
        try
        {
            foreach (string name in new[] { "CON", "../other", "name:stream", ".snapstep", " " })
                Assert.Throws<InvalidDataException>(() => ProjectFile.NewPath(root.FullName, name));
            var path = ProjectFile.NewPath(root.FullName, "Guide");
            using var file = ProjectFile.Create(path, Calculation(), [], MusicSelection.Default, PortableVoice);
            var prior = root.CreateSubdirectory("backup");
            File.Move(path, Path.Combine(prior.FullName, "Guide.snapstep"));
            File.WriteAllText(path, "changed");
            Assert.Throws<IOException>(() => file.Rename("Renamed"));
            Assert.Throws<IOException>(() => file.Editor.Execute(1, [new("step-1", "evt-0001", "title", "Edit")]));
            Assert.Equal(1, file.Editor.Current.Revision);
            Assert.False(file.Editor.CanUndo);
            Assert.Equal("changed", File.ReadAllText(path));
            Assert.Single(Directory.GetFiles(root.FullName));
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("unexpected")]
    [InlineData("version")]
    [InlineData("missing")]
    [InlineData("audio")]
    [InlineData("oversized")]
    public void ProjectFileRejectsMalformedPackages(string problem)
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_invalid_");
        try
        {
            var path = ProjectFile.NewPath(root.FullName, "Guide");
            using (ProjectFile.Create(path, Calculation(), [], MusicSelection.Default, PortableVoice)) { }
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                var entry = zip.GetEntry("project.json")!;
                if (problem == "duplicate") zip.CreateEntry("project.json");
                else if (problem == "unexpected") zip.CreateEntry("../unexpected");
                else if (problem == "missing") entry.Delete();
                else
                {
                    using var stream = entry.Open();
                    var data = JsonNode.Parse(stream)!;
                    if (problem == "version") data["version"] = 999;
                    if (problem == "audio") data["audio"] = new JsonArray("unrelated");
                    stream.SetLength(0);
                    stream.Position = 0;
                    if (problem == "oversized") stream.Write(new byte[8_388_609]);
                    else System.Text.Json.JsonSerializer.Serialize(stream, data);
                }
            }
            Assert.Throws<InvalidDataException>(() => ProjectFile.Open(path));
            Assert.Single(Directory.GetFiles(root.FullName));
        }
        finally { root.Delete(true); }
    }
}
