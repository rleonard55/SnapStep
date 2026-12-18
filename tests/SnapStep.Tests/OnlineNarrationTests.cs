using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed class OnlineNarrationTests
{
    [Fact]
    public async Task MissingCompanionReportsThatThePackageIsIncomplete()
    {
        using var narrator = new EdgeNarrator(Guid.NewGuid().ToString("N"));
        await Assert.ThrowsAsync<System.IO.FileNotFoundException>(() => narrator.LoadVoicesAsync());
    }

    // Run on a Windows desktop with the packaged companion and access to Edge's online service.
    [Fact, Trait("Category", "OnlineNarration")]
    public async Task AvaNeuralGeneratesAndPlaysASyntheticSlide()
    {
        var companion = Environment.GetEnvironmentVariable("SNAPSTEP_TEST_ONLINE_VOICES");
        if (string.IsNullOrWhiteSpace(companion)) return;
        using var narrator = new EdgeNarrator(companion);
        var catalog = await narrator.LoadVoicesAsync();
        var ava = Assert.Single(catalog, v => v.Id == "en-US-AvaNeural");
        Assert.InRange(catalog.Length, 10, 1000);
        Assert.True(await narrator.SpeakAsync(ava, "Select Save.", 1.25, volume: 0));
    }
}
