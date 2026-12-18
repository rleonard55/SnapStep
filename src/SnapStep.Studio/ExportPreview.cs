using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapStep.Studio;

// Native layout estimates keep project content in-process without launching Office
// or running a document's HTML. PDF and MP4 use the actual output renderers.
internal static class ExportPreview
{
    internal static BitmapSource Document(TutorialExport book, int index, ExportKind kind)
    {
        var page = book.Pages[index];
        int action = book.Pages.Take(index + 1).Count(p => p.IsAction);
        if (kind == ExportKind.Pdf) return DocumentExport.Frame(book, index, action);
        bool word = kind == ExportKind.Word;
        int width = word ? 816 : 940;
        double margin = word ? 72 : 40;
        var sheet = new StackPanel { Background = Brushes.White, Width = width };
        var body = new StackPanel { Margin = new(margin) };
        sheet.Children.Add(body);
        TextBlock Line(string value, double size, bool bold = false, Brush? brush = null,
            string family = ExportStyle.Body) => new()
        {
            Text = value, TextWrapping = TextWrapping.Wrap, FontFamily = new(family), FontSize = size,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = brush ?? ExportStyle.Ink
        };
        if (word || index == 0)
        {
            var banner = new StackPanel();
            body.Children.Add(new Border { Background = ExportStyle.Background, BorderBrush = ExportStyle.Accent,
                BorderThickness = new(0, word ? 3 : 5, 0, 0), Padding = new(word ? 10 : 32), Child = banner });
            banner.Children.Add(Line(book.GuideLabel.ToUpperInvariant(), 13, true, ExportStyle.Accent));
            var title = Line(book.Title, word ? index == 0 ? 31 : 21 : 46, family: ExportStyle.Serif);
            title.Margin = new(0, 8, 0, 6);
            banner.Children.Add(title);
            if (index == 0 && book.Introduction.Length > 0)
                banner.Children.Add(Line(book.Introduction, word ? 15 : 19));
        }
        if (index == 0 && book.Requirements.Length > 0)
        {
            var intro = new StackPanel();
            intro.Children.Add(Line(ExportStyle.Prerequisites, word ? 15 : 18, true));
            intro.Children.Add(Line(book.Requirements, word ? 15 : 17));
            body.Children.Add(new Border { Margin = new(0, 18, 0, 0), Padding = new(16, 0, 0, 0),
                BorderBrush = ExportStyle.Highlight, BorderThickness = new(4, 0, 0, 0), Child = intro });
        }
        if (!page.IsTitleCard)
        {
            var row = new DockPanel { Margin = new(0, 20, 0, 12) };
            var badge = Line(page.IsAction ? action.ToString("00") : "✓", 16, true, Brushes.White);
            badge.HorizontalAlignment = HorizontalAlignment.Center;
            badge.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(new Border { Background = ExportStyle.Accent, CornerRadius = new(word ? 0 : 21),
                Width = word ? 34 : 42, Height = word ? 24 : 42, Margin = new(0, 0, 12, 0), Child = badge });
            var heading = Line(page.Heading, word ? 20 : 24, true);
            heading.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(heading);
            body.Children.Add(row);
            if (page.Body.Length > 0) body.Children.Add(Line(page.Body, word ? 15 : 17));
            if (page.Cue.Length > 0)
                body.Children.Add(new Border { Margin = new(0, 10, 0, 0), Padding = new(8, 5, 8, 5),
                    HorizontalAlignment = word ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
                    Background = ExportStyle.Background, Child = Line($"{page.CueLabel}   {page.Cue}", 16, family: "Consolas") });
        }
        var image = DocumentExport.Decode(page.Image);
        double maxHeight = word ? (index == 0 ? 439 : 562) : 1800;
        double scale = Math.Min((width - margin * 2 - 2) / image.PixelWidth, maxHeight / image.PixelHeight);
        body.Children.Add(new Border { Margin = new(0, 20, 0, 0), BorderBrush = ExportStyle.Divider,
            BorderThickness = new(1), HorizontalAlignment = HorizontalAlignment.Center,
            Child = new Image { Source = image, Width = image.PixelWidth * scale, Height = image.PixelHeight * scale } });
        sheet.Measure(new Size(width, double.PositiveInfinity));
        int height = Math.Max(word ? 1056 : 1, (int)Math.Ceiling(sheet.DesiredSize.Height));
        sheet.Arrange(new Rect(0, 0, width, height));
        sheet.UpdateLayout();
        var result = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        result.Render(sheet);
        result.Freeze();
        return result;
    }
}
