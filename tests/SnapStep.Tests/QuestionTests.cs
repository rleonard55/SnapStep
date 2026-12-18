using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    [Fact, Trait("Category", "Desktop")]
    public Task GuidedCanSaveAndRemoveAQuestion() => Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_question_editor_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var studio = new MainWindow(profile, false) { ShowInTaskbar = false };
            try
            {
                studio.Show();
                studio.SwitchTo(null);
                studio.Guided.IsSelected = true;
                async Task UseDialog(string action, Action<StackPanel>? fill = null)
                {
                    var apply = studio.Dispatcher.InvokeAsync(() =>
                    {
                        var dialog = Assert.Single(studio.OwnedWindows.Cast<Window>(), window => window.Title == "Question after this step");
                        try
                        {
                            var root = (DockPanel)dialog.Content;
                            var fields = (StackPanel)root.Children.OfType<ScrollViewer>().Single().Content;
                            fill?.Invoke(fields);
                            var submit = root.Children.OfType<StackPanel>().SelectMany(row => row.Children.OfType<Button>())
                                .Single(button => Equals(button.Content, action));
                            Push(submit);
                        }
                        finally { if (dialog.IsVisible) dialog.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    Push(studio.QuestionButton);
                    await apply;
                }
                await UseDialog("Save question", fields =>
                {
                    fields.Children.OfType<TextBox>().Single().Text = "What finishes this step?";
                    var rows = fields.Children.OfType<DockPanel>().ToArray();
                    rows[0].Children.OfType<TextBox>().Single().Text = "Save";
                    rows[1].Children.OfType<TextBox>().Single().Text = "Cancel";
                    rows[0].Children.OfType<RadioButton>().Single().IsChecked = true;
                });
                Assert.Equal("Edit question…", studio.QuestionButton.Content);
                Assert.Equal("What finishes this step?", studio.QuestionSummary.Text);
                Assert.Equal(Visibility.Visible, studio.QuestionSummary.Visibility);
                Assert.Equal(0, profile.OpenTimeline().Current.Get("step-4").Question?.Correct);
                await UseDialog("Remove question");
                Assert.Equal(Visibility.Collapsed, studio.QuestionSummary.Visibility);
                Assert.Null(profile.OpenTimeline().Current.Get("step-4").Question);
                Push(studio.UndoButton);
                Assert.NotNull(profile.OpenTimeline().Current.Get("step-4").Question);
            }
            finally { studio.Close(); }
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task QuestionEditsPersistAndExportOnlyToReplay() => Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_questions_");
        try
        {
            var first = new Observation(10, Gesture.Click, 30, 48, 30, 48, 450, 300, 96);
            var capture = Recording.Create([first, first with { Milliseconds = 900 }]);
            var firstStep = capture.Timeline.Steps[0];
            var lastStep = capture.Timeline.Steps[^1];
            var question = new StepQuestion("Which label is &lt;test&gt;? </script>", ["Retry", "Save"], 1);
            var finalQuestion = new StepQuestion("Ready to finish?", ["Yes", "No"], 0);
            var path = Path.Combine(folder.FullName, "Question demo.snapstep");
            using (var file = ProjectFile.Create(path, capture, [], MusicSelection.Default,
                new("en-US-AvaNeural", "Ava", "en-US")))
            {
                var editor = file.Editor;
                var revision = editor.Current.Revision;
                Assert.Throws<StudioException>(() => editor.EditQuestion(revision, firstStep.Id, question with { Correct = 2 }));
                Assert.Throws<StudioException>(() => editor.EditQuestion(revision, firstStep.Id, question with { Choices = ["Same", "same"] }));
                Assert.Equal(revision, editor.Current.Revision);
                editor.EditQuestion(revision, firstStep.Id, question);
                editor.Undo(editor.Current.Revision);
                Assert.Null(editor.Current.Get(firstStep.Id).Question);
                editor.Redo(editor.Current.Revision);
                editor.EditQuestion(editor.Current.Revision, lastStep.Id, finalQuestion);
            }

            using var reopened = ProjectFile.Open(path);
            var saved = reopened.Editor.Current;
            var restored = saved.Get(firstStep.Id).Question!;
            Assert.Equal(question.Prompt, restored.Prompt);
            Assert.Equal(question.Choices.AsEnumerable(), restored.Choices.AsEnumerable());
            Assert.Equal(question.Correct, restored.Correct);
            Assert.DoesNotContain("Which label", JsonSerializer.Serialize(saved.History));
            var image = TutorialExport.Encode(SlideImage.Render(Screenshot.Original, first.Width, first.Height, null));
            var pages = saved.Steps.Select(step => TutorialExport.Page(step, reopened.Recording.At(step),
                Demonstration.DefaultFor(step, reopened.Recording.At(step)), null, image)).ToArray();
            var export = new TutorialExport(saved.Revision, "Question demo", "", "", pages) { IncludeSounds = false };
            var replayPath = Path.Combine(folder.FullName, "Replay.html");
            await export.SaveAsync(replayPath, ExportKind.Replay, null, new Progress<string>(), default);
            var html = File.ReadAllText(replayPath);
            Assert.Contains("\"Correct\":1", html);
            Assert.Contains("quiz-check", html);
            Assert.Single(html.Split("</script>").Skip(1));
            var articlePath = Path.Combine(folder.FullName, "Article.html");
            await export.SaveAsync(articlePath, ExportKind.Article, null, new Progress<string>(), default);
            Assert.DoesNotContain(finalQuestion.Prompt, File.ReadAllText(articlePath));
            if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is { } output)
                File.Copy(replayPath, Path.Combine(output, "Question replay.html"), overwrite: true);
        }
        finally { folder.Delete(true); }
    });
}
