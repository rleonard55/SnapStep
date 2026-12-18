using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SnapStep.Studio;

internal static class DocumentExport
{
    internal static BitmapSource Decode(byte[] png)
    {
        using var stream = new MemoryStream(png);
        var image = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        image.Freeze();
        return image;
    }

    internal static void Word(string path, TutorialExport book, CancellationToken ct)
    {
        using var file = File.Create(path);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create);
        void Write(string entry, string text)
        {
            using var writer = new StreamWriter(archive.CreateEntry(entry).Open());
            writer.Write(text);
        }
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string relationships = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">";
        Write("[Content_Types].xml", """
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
            <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
            <Default Extension="png" ContentType="image/png"/>
            <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>
            """);
        Write("_rels/.rels", relationships + $"<Relationship Id=\"doc\" Type=\"{rel}/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
        var refs = new StringBuilder(relationships);
        var doc = new StringBuilder("""
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"
             xmlns:wp="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing"
             xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"
             xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"
             xmlns:pic="http://schemas.openxmlformats.org/drawingml/2006/picture"><w:body>
            """);
        void Paragraph(string value, int size, string color = ExportStyle.Navy, string face = ExportStyle.Body,
            bool bold = false, string? fill = null, string border = "", int before = 0, int after = 120,
            bool newPage = false, string? badge = null)
        {
            if (value.Length == 0) return;
            doc.Append("<w:p><w:pPr>");
            if (newPage) doc.Append("<w:pageBreakBefore/>");
            if (border.Length > 0) doc.Append($"<w:pBdr>{border}</w:pBdr>");
            if (fill != null) doc.Append($"<w:shd w:val=\"clear\" w:fill=\"{fill}\"/>");
            doc.Append($"<w:spacing w:before=\"{before}\" w:after=\"{after}\"/></w:pPr>");
            if (badge != null)
                doc.Append($"""
                    <w:r><w:rPr><w:rFonts w:ascii="Segoe UI" w:hAnsi="Segoe UI"/><w:b/><w:color w:val="ffffff"/>
                    <w:sz w:val="23"/><w:shd w:val="clear" w:fill="{ExportStyle.Blue}"/></w:rPr>
                    <w:t xml:space="preserve"> {badge} </w:t></w:r><w:r><w:t xml:space="preserve">   </w:t></w:r>
                    """);
            doc.Append($"<w:r><w:rPr><w:rFonts w:ascii=\"{face}\" w:hAnsi=\"{face}\"/>{(bold ? "<w:b/>" : "")}<w:color w:val=\"{color}\"/><w:sz w:val=\"{size}\"/></w:rPr><w:t xml:space=\"preserve\">{SecurityElement.Escape(value)}</w:t></w:r></w:p>");
        }

        var topRule = $"<w:top w:val=\"single\" w:sz=\"20\" w:space=\"9\" w:color=\"{ExportStyle.Blue}\"/>";
        var sideRule = $"<w:left w:val=\"single\" w:sz=\"14\" w:space=\"8\" w:color=\"{ExportStyle.Sky}\"/>";
        int n = 0, action = 0;
        foreach (var page in book.Pages)
        {
            ct.ThrowIfCancellationRequested();
            n++;
            Paragraph(book.GuideLabel.ToUpperInvariant(), 19, ExportStyle.Blue, bold: true, fill: ExportStyle.Mist,
                border: topRule, newPage: n > 1, after: 60);
            Paragraph(book.Title, n == 1 ? 46 : 32, face: ExportStyle.Serif, fill: ExportStyle.Mist);
            if (n == 1)
            {
                Paragraph(book.Introduction, 23, fill: ExportStyle.Mist);
                if (book.Requirements.Length > 0)
                {
                    Paragraph(ExportStyle.Prerequisites, 22, bold: true, border: sideRule, before: 140, after: 50);
                    Paragraph(book.Requirements, 22, border: sideRule);
                }
            }
            if (!page.IsTitleCard)
            {
                Paragraph(page.Heading, 30, bold: true, before: 190, badge: page.IsAction ? (++action).ToString("00") : "✓");
                Paragraph(page.Body, 23);
                if (page.Cue.Length > 0)
                    Paragraph($"{page.CueLabel}   {page.Cue}", 21, ExportStyle.Navy, "Consolas", fill: ExportStyle.Mist);
            }
            string imagePath = $"media/step{n}.png";
            using (var stream = archive.CreateEntry("word/" + imagePath, CompressionLevel.NoCompression).Open()) stream.Write(page.Image);
            refs.Append($"<Relationship Id=\"r{n}\" Type=\"{rel}/image\" Target=\"{imagePath}\"/>");
            var image = Decode(page.Image);
            double factor = Math.Min(6220000d / image.PixelWidth, (n == 1 ? 4180000d : 5350000d) / image.PixelHeight);
            int w = (int)(image.PixelWidth * factor), h = (int)(image.PixelHeight * factor);
            doc.Append($"""
                <w:p><w:pPr><w:spacing w:before="100" w:after="0"/><w:jc w:val="center"/></w:pPr><w:r><w:drawing><wp:inline><wp:extent cx="{w}" cy="{h}"/>
                <wp:docPr id="{n}" name="Step {n}" descr="{SecurityElement.Escape(page.ImageDescription)}"/>
                <a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/picture"><pic:pic>
                <pic:nvPicPr><pic:cNvPr id="{n}" name="Step {n}"/><pic:cNvPicPr/></pic:nvPicPr>
                <pic:blipFill><a:blip r:embed="r{n}"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>
                <pic:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="{w}" cy="{h}"/></a:xfrm>
                <a:prstGeom prst="rect"><a:avLst/></a:prstGeom><a:ln w="9525"><a:solidFill><a:srgbClr val="{ExportStyle.Line}"/></a:solidFill></a:ln></pic:spPr></pic:pic>
                </a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>
                """);
        }
        Write("word/_rels/document.xml.rels", refs.Append("</Relationships>").ToString());
        Write("word/document.xml", doc.Append("""
            <w:sectPr><w:pgSz w:w="12240" w:h="15840"/><w:pgMar w:top="1080" w:right="1080" w:bottom="1080" w:left="1080" w:header="540" w:footer="540" w:gutter="0"/></w:sectPr>
            </w:body></w:document>
            """).ToString());
    }

    internal static BitmapSource Frame(TutorialExport book, int index, int action)
    {
        var page = book.Pages[index];
        const int width = 1500, height = 1940;
        var image = Decode(page.Image);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            const double margin = 104, content = width - 2 * margin;
            double y = margin;
            FormattedText Text(string value, double size, string family = ExportStyle.Body, Brush? color = null,
                double maxWidth = content) => new(value.ReplaceLineEndings(" "), CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, new Typeface(family), size, color ?? ExportStyle.Ink, 1) { MaxTextWidth = maxWidth };

            var label = Text(book.GuideLabel.ToUpperInvariant(), 24, ExportStyle.Strong, ExportStyle.Accent);
            var title = Text(book.Title, index == 0 ? 64 : 44, ExportStyle.Serif, maxWidth: content - 96);
            var intro = index == 0 && book.Introduction.Length > 0 ? Text(book.Introduction, 32, maxWidth: content - 96) : null;
            double band = 96 + label.Height + title.Height + (intro == null ? 0 : 14 + intro.Height);
            dc.DrawRectangle(ExportStyle.Background, null, new(margin, y, content, band));
            dc.DrawRectangle(ExportStyle.Accent, null, new(margin, y, content, 9));
            dc.DrawText(label, new(margin + 48, y + 36));
            dc.DrawText(title, new(margin + 48, y + 56 + label.Height));
            if (intro != null) dc.DrawText(intro, new(margin + 48, y + 70 + label.Height + title.Height));
            y += band + 46;
            if (index == 0 && book.Requirements.Length > 0)
            {
                var heading = Text(ExportStyle.Prerequisites, 31, ExportStyle.Strong);
                var requirement = Text(book.Requirements, 30, maxWidth: content - 38);
                var total = heading.Height + 10 + requirement.Height;
                dc.DrawRectangle(ExportStyle.Highlight, null, new(margin, y, 7, total));
                dc.DrawText(heading, new(margin + 38, y));
                dc.DrawText(requirement, new(margin + 38, y + heading.Height + 10));
                y += total + 48;
            }
            if (!page.IsTitleCard)
            {
                dc.DrawRectangle(ExportStyle.Divider, null, new(margin, y, content, 2));
                y += 42;
                var badge = Text(page.IsAction ? action.ToString("00") : "✓", 30, ExportStyle.Strong, Brushes.White);
                dc.DrawEllipse(ExportStyle.Accent, null, new(margin + 36, y + 36), 36, 36);
                dc.DrawText(badge, new(margin + 36 - badge.Width / 2, y + 36 - badge.Height / 2));
                var heading = Text(page.Heading, 43, ExportStyle.Strong, maxWidth: content - 98);
                dc.DrawText(heading, new(margin + 98, y + 6));
                y += Math.Max(72, heading.Height + 6) + 18;
                if (page.Body.Length > 0)
                {
                    var body = Text(page.Body, 32);
                    dc.DrawText(body, new(margin, y));
                    y += body.Height + 22;
                }
                if (page.Cue.Length > 0)
                {
                    var key = Text(page.CueLabel, 30, ExportStyle.Strong);
                    var value = Text(page.Cue, 30, "Consolas", maxWidth: content - key.Width - 64);
                    dc.DrawText(key, new(margin, y + 8));
                    dc.DrawRoundedRectangle(ExportStyle.Background, null,
                        new(margin + key.Width + 24, y, value.WidthIncludingTrailingWhitespace + 38, value.Height + 18), 7, 7);
                    dc.DrawText(value, new(margin + key.Width + 43, y + 8));
                    y += value.Height + 40;
                }
                y += 12;
            }
            double scale = Math.Min((width - margin * 2) / image.PixelWidth, (height - margin - y) / image.PixelHeight);
            if (scale <= 0) throw new InvalidDataException("Shorten the text for this layout.");
            var box = new Rect((width - image.PixelWidth * scale) / 2, y, image.PixelWidth * scale, image.PixelHeight * scale);
            dc.DrawImage(image, box);
            dc.DrawRectangle(null, new Pen(ExportStyle.Divider, 2), box);
            if (page.MeasuredControl && page.Outline is { } area)
                FocusOutline.Draw(dc, FocusOutline.Project(box, area), 1.8);
            else if (page.IsAction && page.Route.Length > 0)
            {
                var target = page.Route[^1];
                var point = new Point(box.Left + box.Width * target[0], box.Top + box.Height * target[1]);
                dc.DrawEllipse(null, new Pen(Brushes.White, 9), point, 20, 20);
                dc.DrawEllipse(null, new Pen(ExportStyle.Accent, 5), point, 20, 20);
            }
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    // One raster page per step preserves the WPF font shaping without relying on Office or printer drivers.
    internal static async Task PdfAsync(string path, TutorialExport book, CancellationToken ct)
    {
        using var stream = File.Create(path);
        var offsets = new List<long>();
        void Write(string data) => stream.Write(Encoding.ASCII.GetBytes(data));
        void Start()
        {
            offsets.Add(stream.Position);
            Write($"{offsets.Count} 0 obj\n");
        }
        Write("%PDF-1.4\n");
        Start();
        Write("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Start();
        string kids = string.Join(" ", Enumerable.Range(0, book.Pages.Length).Select(i => $"{3 + i * 3} 0 R"));
        Write($"<< /Type /Pages /Count {book.Pages.Length} /Kids [{kids}] >>\nendobj\n");
        int action = 0;
        for (int i = 0; i < book.Pages.Length; i++)
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            ct.ThrowIfCancellationRequested();
            if (book.Pages[i].IsAction) action++;
            var frame = Frame(book, i, action);
            var jpg = TutorialExport.Encode(frame, true);
            int id = offsets.Count + 1;
            Start();
            Write($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /XObject << /Im {id + 1} 0 R >> >> /Contents {id + 2} 0 R >>\nendobj\n");
            Start();
            Write($"<< /Type /XObject /Subtype /Image /Width {frame.PixelWidth} /Height {frame.PixelHeight} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpg.Length} >>\nstream\n");
            stream.Write(jpg);
            Write("\nendstream\nendobj\n");
            Start();
            const string content = "q 612 0 0 792 0 0 cm /Im Do Q";
            Write($"<< /Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n");
        }
        long start = stream.Position;
        Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) Write($"{offset:0000000000} 00000 n \n");
        Write($"trailer\n<< /Root 1 0 R /Size {offsets.Count + 1} >>\nstartxref\n{start}\n%%EOF\n");
    }
}
