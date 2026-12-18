using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed class LocalOcrTests
{
    private static readonly Observation Click = new(1, Gesture.Click, 400, 180, 400, 180, 800, 360, 96);

    [Fact]
    public void RequiresAnUnnamedClickAndDoesNotReplaceAuthorText()
    {
        var step = Recording.Create([Click]).Timeline.Steps[0];
        Assert.True(LocalOcr.NeedsLabel(step, Click));
        var suggestion = LocalOcr.Suggest("Search", Click, step);
        Assert.NotNull(suggestion);
        Assert.Equal("Click Search", suggestion.Title);
        Assert.Equal("Click the “Search” field.", suggestion.Instruction);
        Assert.False(LocalOcr.NeedsLabel(step with { Instruction = "Check my edits." }, Click));
        Assert.False(LocalOcr.NeedsLabel(step with { Title = "My step" }, Click));
        Assert.False(LocalOcr.NeedsLabel(step, Click with { Gesture = Gesture.TypeText }));
        Assert.False(LocalOcr.NeedsLabel(step with { Visual = Screenshot.Original with
            { Marks = [new(1, MarkKind.Cover, new(10, 10), new(80, 80), MarkColor.Blue, "")] } }, Click));
        var field = Recording.Create([Click], new Dictionary<int, ClickedControl> { [0] = new(null, ClickedRole.Field) }).Timeline.Steps[0];
        Assert.Null(LocalOcr.Suggest("Entered data", Click, field));
        Assert.NotNull(LocalOcr.Suggest("Filter", Click, field));
    }

    [Fact]
    public void AmbiguousDistantAndSensitiveLookingResultsStayUnlabeled()
    {
        var left = new LocalOcr.Word("Back", new Rect(5, 30, 40, 14), 1);
        var right = new LocalOcr.Word("Close", new Rect(75, 30, 40, 14), 1);
        Assert.Null(LocalOcr.Select([left, right], new(60, 34)));
        Assert.Null(LocalOcr.Select([left, right], new(5, 69)));
        Assert.Null(LocalOcr.Select([left with { Text = "Password" }], new(20, 35)));
        Assert.Null(LocalOcr.Select([left with { Text = "PRIVATE-123456789" }], new(20, 35)));
        Assert.Equal("Close", LocalOcr.Select([left, right], new(95, 35)));
        Assert.Equal("Search", LocalOcr.Select([left with { Text = "Search Training" }], new(20, 35)));
    }

    [Fact, Trait("Category", "LocalOcr")]
    public async Task InstalledWindowsRecognizerReadsOnlyTheSyntheticClickArea()
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 800, 360));
            void Label(string value, double x, double y) => dc.DrawText(new FormattedText(value,
                CultureInfo.GetCultureInfo("en-US"), FlowDirection.LeftToRight, new Typeface("Segoe UI"), 20,
                Brushes.Black, 1), new Point(x, y));
            Label("Search", 368, 166);
            Label("Other", 14, 20);
        }
        var image = new RenderTargetBitmap(800, 360, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        Assert.Equal(new Int32Rect(230, 140, 340, 80), LocalOcr.Crop(image, Click, new(400, 180)));
        Assert.Equal(new Int32Rect(0, 0, 170, 40), LocalOcr.Crop(image, Click, new(0, 0)));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await Task.Run(() => LocalOcr.ReadAsync(image, Click, new(400, 180), timeout.Token));
        Assert.Equal("Search", result);
    }
}
