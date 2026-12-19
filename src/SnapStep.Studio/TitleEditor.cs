using System.Windows;
using Microsoft.Win32;
using SnapStep.Core;

namespace SnapStep.Studio;

public partial class MainWindow
{
    private TitleDesign draftDesign = TitleDesign.Default;
    private bool loadingDesign;
    private bool invalidDesign;

    private void LoadDesign(TitleDesign style)
    {
        loadingDesign = true;
        draftDesign = style;
        invalidDesign = false;
        CoverColors.Text = style.Background;
        CoverBadge.Text = style.Badge;
        bool custom = style.Artwork.StartsWith("Draw|", StringComparison.Ordinal);
        CoverArt.ItemsSource = custom ? new[] { "Screens", "Rings", "None", "Custom illustration" } :
            new[] { "Screens", "Rings", "None" };
        CoverArt.SelectedItem = custom ? "Custom illustration" : style.Artwork;
        loadingDesign = false;
    }

    private void CoverChanged(object sender, RoutedEventArgs e)
    {
        if (loadingDesign || loadingCue || !HasProject || !Active.IsTitleCard) return;
        var artwork = (string)CoverArt.SelectedItem;
        if (artwork == "Custom illustration") artwork = Active.Design!.Artwork;
        var next = draftDesign with { Background = CoverColors.Text.Trim(), Artwork = artwork, Badge = CoverBadge.Text.Trim() };
        if (next.Background != "Photo") next = next with { Photo = null };
        try { next.Validate(); }
        catch (StudioException) { invalidDesign = true; UpdateGuidedDraft(); return; }
        invalidDesign = false;
        draftDesign = next;
        PreviewCue();
    }

    private void ResetTitleDesign(object sender, RoutedEventArgs e)
    {
        LoadDesign(TitleDesign.Default);
        PreviewCue();
    }

    private void ImportTitlePhoto(object sender, RoutedEventArgs e)
    {
        if (!HasProject || !Active.IsTitleCard || busy != null || reviewing) return;
        var picker = new OpenFileDialog { Title = "Choose a title background", Filter = "PNG or JPEG|*.png;*.jpg;*.jpeg" };
        reviewing = true;
        try
        {
            if (picker.ShowDialog(this) != true) return;
            using var stream = picker.OpenFile();
            SetTitlePhoto(stream);
            Show("Previewing your image. Save changes to embed it in this guide.");
        }
        catch (Exception ex) when (ProjectFailure(ex) || ex is ArgumentException or FormatException or OverflowException)
        { Show(TitlePhoto.Invalid().Message, true); }
        finally { reviewing = false; }
    }

    internal void SetTitlePhoto(System.IO.Stream stream)
    {
        var photo = TitlePhoto.Import(stream);
        LoadDesign(new("Photo", "None", CoverBadge.Text.Trim()) { Photo = photo });
        PreviewCue();
    }

    private IEnumerable<StepCommand> DesignChanges()
    {
        if (!Active.IsTitleCard) yield break;
        if (invalidDesign) throw TitleDesign.Invalid();
        var saved = Active.Design ?? TitleDesign.Default;
        if (draftDesign.Background != saved.Background || draftDesign.Photo != saved.Photo)
            yield return new DesignEdit(selected, Active.Evidence, "titleBackground", draftDesign.Background)
                { ImportedPhoto = draftDesign.Photo };
        if (draftDesign.Artwork != saved.Artwork)
            yield return new DesignEdit(selected, Active.Evidence, "titleArtwork", draftDesign.Artwork);
        if (draftDesign.Badge != saved.Badge)
            yield return new DesignEdit(selected, Active.Evidence, "titleBadge", draftDesign.Badge);
    }

    private void ExampleDesign(object sender, RoutedEventArgs e) => Run(() =>
    {
        StopPlayback();
        timeline.Stage(timeline.Prepare(timeline.Current.Revision, Origin.LocalExample,
            [Field("titleBackground", "#082E36|#136458"), Field("titleBadge", "QUICK GUIDE"),
             Field("titleArtwork", "Draw|circle #197A72 50 50 48|circle #22A994 50 50 39|rect #F3FFF9 24 16 52 68|rect #A5F7DC 35 11 30 12|rect #B5E8DD 33 35 34 4|rect #B5E8DD 33 45 24 4|poly #067B71 33 62 38 57 46 65 61 50 66 55 46 75")],
            "A local illustration example. No model was called."));
        Refresh();
    });
}
