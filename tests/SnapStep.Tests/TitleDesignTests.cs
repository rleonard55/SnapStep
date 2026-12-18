using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    private const string CalculatorArt = "Draw|circle #116B78 50 50 49|circle #128591 50 50 41|rect #DDFFF8 22 9 56 82|rect #063844 28 16 44 18|rect #6EE6CC 33 23 12 4|rect #168389 29 41 10 10|rect #168389 45 41 10 10|rect #168389 61 41 10 10|rect #168389 29 57 10 10|rect #168389 45 57 10 10|rect #168389 29 73 26 10|rect #F69945 61 57 10 26|line #FFFFFF 63 68 69 68|line #FFFFFF 63 73 69 73";

    [Fact]
    public Task TitleCardAssistantReviewsArtworkThenAppliesOneReversibleRevision() => Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_art_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var recording = Calculation().WithTitleCard("Learn Calculator");
            profile.SaveRecording(recording, []);
            profile.SaveTranscript(recording.Id, "Explain addition with a diagram.");
            var first = recording.Timeline.Steps[0];
            profile.SaveAccount(new Registration
            {
                ClientId = "synthetic", NoticeSeen = true,
                Session = new Credentials { Access = Guid.NewGuid().ToString("N"), Refresh = Guid.NewGuid().ToString("N"),
                    Scope = "resource.invoke chatgpt.tokens.use.direct", Expires = DateTimeOffset.UtcNow.AddHours(1) }
            });
            string? payload = null;
            async Task<HttpResponseMessage> Respond(HttpRequestMessage request, CancellationToken token)
            {
                await Task.Yield();
                if (request.Method == HttpMethod.Get)
                    return new(HttpStatusCode.OK) { Content = new StringContent("""{"models":[{"slug":"demo","visibility":"list"}]}""") };
                var body = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(token));
                payload = body.GetProperty("input")[0].GetProperty("content").GetString();
                Assert.Contains("titleBackground", body.GetProperty("text").GetRawText());
                Assert.Contains("titleArtwork", body.GetProperty("instructions").GetString());
                Assert.DoesNotContain("tools", body.EnumerateObject().Select(p => p.Name));
                Edit Change(string field, string value) => new(first.Id, first.Evidence, field, value);
                var delta = JsonSerializer.Serialize(new Suggestion("A custom illustration for the lesson.",
                    [Change("titleBackground", "#062732|#064951"), Change("titleArtwork", CalculatorArt),
                     Change("titleBadge", "QUICK GUIDE"), Change("title", "Add numbers in Calculator")]), Contract.Json);
                var data = "data: " + JsonSerializer.Serialize(new { type = "response.output_text.delta", delta }) +
                    "\n\ndata: {\"type\":\"response.completed\"}\n\n";
                return new(HttpStatusCode.OK) { Content = new StringContent(data, Encoding.UTF8, "text/event-stream") };
            }
            var studio = new MainWindow(profile, false, new(null, TimeProvider.System), new SimulatedHttp(Respond));
            studio.SwitchTo(recording.Id);
            Push(studio.Narrate);
            var original = studio.ExportPages()[0].Image;
            studio.AssistantTab.IsSelected = true;
            Assert.True(studio.IncludeActions.IsChecked);
            Assert.True(studio.IncludeScreens.IsChecked);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!studio.Send.IsEnabled) await Task.Delay(10, timeout.Token);
            studio.Prompt.Text = "Use a deep teal gradient and draw a calculator illustration.";
            Assert.False(studio.IncludeTranscript.IsChecked);
            studio.IncludeTranscript.IsChecked = true;
            Push(studio.Send);
            while (studio.ReviewPanel.Visibility != Visibility.Visible) await Task.Delay(10, timeout.Token);
            Assert.Contains("titleBackground", payload);
            Assert.Contains("Explain addition with a diagram.", payload);
            Assert.False(studio.IncludeTranscript.IsChecked);
            Assert.DoesNotContain("\"123\"", payload);
            Assert.DoesNotContain("\"actions\"", payload);
            Assert.DoesNotContain("\"screens\"", payload);
            Assert.Equal(first, profile.ReadRecording(recording.Id).Timeline.Steps[0]);
            Assert.Single(studio.Differences.Children.OfType<Image>());
            RenderStudio(studio, "title-review");
            Push(studio.ApplyButton);
            var saved = profile.ReadRecording(recording.Id).Timeline;
            Assert.Equal(2, saved.Revision);
            Assert.Equal(CalculatorArt, saved.Steps[0].Design!.Artwork);
            Assert.DoesNotContain("circle", saved.History.Single().Fields);
            var updated = studio.ExportPages()[0];
            Assert.False(original.SequenceEqual(updated.Image));
            Assert.Equal(TutorialExport.Encode(TitleArtwork.Render(saved.Steps[0])), updated.Image);
            Push(studio.PlayButton);
            Push(studio.PlayButton);
            Push(studio.UndoButton);
            Assert.Equal(first, profile.ReadRecording(recording.Id).Timeline.Steps[0]);
            Push(studio.RedoButton);
            studio.SwitchTo(recording.Id);
            Assert.Equal(updated.Image, studio.ExportPages()[0].Image);
            Assert.Equal("Custom illustration", studio.CoverArt.SelectedItem);
            RenderStudio(studio, "title-applied");
            if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is { } output)
                File.WriteAllBytes(Path.Combine(output, "calculator.png"), updated.Image);
            studio.Close();
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task TitleCardLocalImageSurvivesReopenWithoutSendingPixelsToEitherAssistant() => Sta(() =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_title_photo_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var recording = Calculation().WithTitleCard("Photo");
            profile.SaveRecording(recording, []);
            var studio = new MainWindow(profile, false);
            studio.SwitchTo(recording.Id);
            Push(studio.Narrate);
            var step = recording.Timeline.Steps[0];
            var sample = step with { Design = new("#134E68|#C18637", "Rings", ""), Title = "", Instruction = "" };
            using var png = new MemoryStream(TutorialExport.Encode(TitleArtwork.Render(sample)));
            studio.SetTitlePhoto(png);
            Push(studio.SaveButton);
            studio.SwitchTo(recording.Id);
            var opened = profile.OpenRecording(recording.Id);
            var card = opened.Editor.Current.Get(step.Id);
            Assert.Equal("Photo", card.Design!.Background);
            var bytes = Convert.FromBase64String(card.Design.Photo!);
            Assert.Equal(1600, TitlePhoto.Read(card.Design.Photo!).PixelWidth);
            using var jpeg = new MemoryStream(bytes);
            Assert.NotEmpty(TitlePhoto.Import(jpeg));
            Assert.Equal(TutorialExport.Encode(TitleArtwork.Render(card)), studio.ExportPages()[0].Image);
            var request = RequestPreview.Create(opened.Editor.Current, step.Id, true, "demo", "Change it", true, recording, true);
            Assert.DoesNotContain(card.Design.Photo![..64], request.Content);
            Assert.DoesNotContain("\"456\"", request.Content);
            var session = new StudioMcp(opened.Editor, TimeProvider.System);
            session.Authorize(Grant.EditGuide);
            var guide = session.Call("snapstep_project_get", JsonSerializer.SerializeToElement(new { })).StructuredContent!.Value;
            Assert.DoesNotContain(card.Design.Photo![..64], guide.GetRawText());
            var projectId = guide.GetProperty("projectId").GetString();
            var result = session.Call("snapstep_step_apply_edits", JsonSerializer.SerializeToElement(new
            {
                projectId, expectedRevision = 2, requestId = Guid.NewGuid(),
                edits = new[] { new Edit(step.Id, step.Evidence, "titleBackground", "#112233") }
            }, Contract.Json));
            Assert.False(result.IsError);
            Assert.Null(profile.ReadRecording(recording.Id).Timeline.Steps[0].Design!.Photo);
            var undo = session.Call("snapstep_step_undo", JsonSerializer.SerializeToElement(new
                { projectId, expectedRevision = 3, requestId = Guid.NewGuid() }));
            Assert.False(undo.IsError);
            Assert.Equal(card, profile.ReadRecording(recording.Id).Timeline.Steps[0]);
            studio.Close();
        }
        finally { folder.Delete(true); }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("titleBackground", "file:///example.png")]
    [InlineData("titleBackground", "Photo")]
    [InlineData("titleBackground", "#12345Z")]
    [InlineData("titleArtwork", "Draw|rect #FFFFFF 50 50 1 101")]
    [InlineData("titleArtwork", "Draw|line #000000 50 50 50 50")]
    [InlineData("titleArtwork", "<svg/>")]
    [InlineData("titleBadge", "Too long for the small eyebrow on the card")]
    public void TitleCardInvalidDesignRejectsWholeBatch(string field, string value)
    {
        var source = Calculation().WithTitleCard("Example");
        var guide = new Timeline(source, _ => Assert.Fail("Unexpected save"));
        var card = guide.Current.Steps[0];
        var request = RequestPreview.Create(guide.Current, card.Id, true, "demo", "Change it", true, source, true);
        Assert.Throws<StudioException>(() => guide.PrepareAssistant(request, new("Design",
            [new(card.Id, card.Evidence, "title", "Edited"), new(card.Id, card.Evidence, field, value)])));
        var action = guide.Current.Steps[1];
        Assert.Throws<StudioException>(() => guide.PrepareAssistant(request, new("Design",
            [new(action.Id, action.Evidence, "titleBackground", "#123456")])));
        Assert.Same(source.Timeline, guide.Current);
        Assert.Null(guide.Pending);
    }
}
