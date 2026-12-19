using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using SnapStep.Core;

namespace SnapStep.Studio;

public partial class MainWindow
{
    internal TutorialPage[] ExportPages()
    {
        var original = selected;
        var pages = new List<TutorialPage>();
        long size = 0;
        try
        {
            foreach (var step in timeline.Current.Steps.Where(step => !step.Hidden))
            {
                selected = step.Id;
                if (recording == null) DrawSample();
                var art = step.Visual ?? Screenshot.Original;
                var frame = Frame;
                var underlay = !step.IsTitleCard && art.Kind == ScreenKind.Original ? Underlay() : null;
                var bytes = TutorialExport.Encode(step.IsTitleCard ? TitleArtwork.Render(step) :
                    SlideImage.Render(art, frame.Width, frame.Height, underlay));
                size += bytes.Length;
                if (size > 192L * 1024 * 1024)
                    throw new StudioException("export_size", "This export exceeds 192 MB of images. Hide some steps and export in parts.");
                pages.Add(TutorialExport.Page(step, frame, CurrentDemo, pages.LastOrDefault()?.Route.LastOrDefault(), bytes) with
                    { HasWalkthroughImage = step.IsTitleCard || art.Kind != ScreenKind.Original || underlay != null });
            }
        }
        finally
        {
            selected = original;
            if (recording == null) DrawSample();
        }
        return [.. pages];
    }

    private void ExportClick(object sender, RoutedEventArgs e)
    {
        if (!HasProject || editingImage || recordingWorkflow) return;
        if (Dirty || timeline.Pending != null || busy != null)
        { Show("Finish reviewing and save your edits before exporting.", true); return; }
        StopPlayback();
        CancelPick();
        reviewing = true;
        try
        {
            var pages = ExportPages();
            var revision = timeline.Current.Revision;
            if (CreateExportDialog(pages, revision).ShowDialog() == true)
                Show($"Exported {pages.Length} visible steps from revision {revision}.");
        }
        catch (StudioException ex) { Show(ex.Message, true); }
        catch (Exception ex) when (ProjectFailure(ex) || EdgeNarrator.Unavailable(ex))
        { Show("Could not prepare the export. Check the project images and try again.", true); }
        finally { reviewing = false; }
    }

    internal Window CreateExportDialog(TutorialPage[] pages, long revision)
    {
        var dialog = PanelWindow($"Export tutorial   ·   Revision {revision}", 900, 610, out var root);
        dialog.Height = Math.Min(765, SystemParameters.WorkArea.Height - 32);
        dialog.Width = Math.Min(1100, SystemParameters.WorkArea.Width - 32);
        var cancel = ActionButton("Cancel");
        var save = ActionButton("Export…", true);
        save.IsEnabled = false;
        Actions(root, cancel, save);
        const string notice = "Check images, saved typing and shortcuts before sharing.";
        var status = Text(notice, 13, false, Muted);
        status.Margin = new(0, 12, 0, 0);
        DockChild(root, status, Dock.Bottom);
        var controls = new StackPanel { Margin = new(0, 0, 14, 0) };
        DockChild(root, new ScrollViewer { Content = controls, Width = 318, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Dock.Left);
        void Label(string content)
        {
            var label = Text(content, 14, true);
            label.Margin = new(0, 10, 0, 5);
            controls.Children.Add(label);
        }
        TextBox Entry(string label, string content, int limit)
        {
            Label(label);
            var box = StudioTheme.Styled(new TextBox { MaxLength = limit, Text = content, TextWrapping = TextWrapping.Wrap, MaxHeight = 90, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            AutomationProperties.SetName(box, label);
            controls.Children.Add(box);
            return box;
        }
        CheckBox Option(string label, bool initial)
        {
            var box = new CheckBox { Content = Text(label, 13), IsChecked = initial, Margin = new(0, 12, 0, 0) };
            AutomationProperties.SetName(box, label);
            controls.Children.Add(box);
            return box;
        }
        controls.Children.Add(Text("Export tutorial", 22, true));
        Label("Format");
        var format = new ComboBox { Style = (Style)FindResource(typeof(ComboBox)), ItemsSource = new[]
            { "Offline replay (.html)", "Knowledge article (.html)", "Word document (.docx)", "PDF handout (.pdf)",
                "MP4 video (.mp4)", "Agent skill (SKILL.md)", "Interactive walkthrough (.html)" }, SelectedIndex = 0 };
        AutomationProperties.SetName(format, "Export format");
        controls.Children.Add(format);
        var modeOptions = new StackPanel { Margin = new(0, 10, 0, 0) };
        modeOptions.Children.Add(Text("Learner modes", 14, true));
        var learnerModes = new ComboBox
        {
            Style = (Style)FindResource(typeof(ComboBox)), Margin = new(0, 5, 0, 0),
            ItemsSource = new Dictionary<WalkthroughModes, string>
            {
                [WalkthroughModes.Both] = "Both (learner chooses)",
                [WalkthroughModes.Guided] = "Guided practice only",
                [WalkthroughModes.Quiz] = "Quiz only"
            },
            DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = WalkthroughModes.Both
        };
        AutomationProperties.SetName(learnerModes, "Learner modes");
        modeOptions.Children.Add(learnerModes);
        controls.Children.Add(modeOptions);
        var video = new StackPanel { Margin = new(0, 10, 0, 0) };
        video.Children.Add(Text("Resolution", 14, true));
        var resolution = new ComboBox
        {
            Style = (Style)FindResource(typeof(ComboBox)), Margin = new(0, 5, 0, 6),
            ItemsSource = VideoPreset.Options, SelectedItem = VideoPreset.Default
        };
        AutomationProperties.SetName(resolution, "MP4 resolution");
        video.Children.Add(resolution);
        var estimate = Text("", 13, true);
        estimate.ToolTip = "Based on the target bitrate and duration. Compression and speaking speed affect the final size.";
        video.Children.Add(estimate);
        controls.Children.Add(video);
        var title = Entry("Title", pages.FirstOrDefault() is { IsTitleCard: true } cover ? cover.Title : ProjectName.Text, 96);
        var purpose = Entry("Purpose (optional)", "", 180);
        var requirements = Entry("Prerequisites (optional)", "", 180);
        var startScreen = Entry("Starting app and screen (optional)", "", 180);
        var result = Entry("Expected result (optional)", "", 180);
        var sample = Entry("Sample text for this action", "", Demonstration.InputLimit);
        sample.AcceptsReturn = true;
        var join = Option("Join the previous walkthrough step", false);
        var sounds = Option("Include action sounds", PlaybackSounds.IsChecked == true);
        var music = new MusicPicker { Selection = Music.Selection, Margin = new(0, 12, 0, 0) };
        music.Resources[typeof(ComboBox)] = FindResource(typeof(ComboBox));
        controls.Children.Add(music);
        var audio = Option("Include online Edge narration", true);
        var warning = Text($"Export reuses saved audio and sends missing scripts to Microsoft. {preferredVoice.Name} at {Music.Selection.SpeechLevel ?? 100}%.", 13, false, Muted);
        warning.Margin = new(0, 7, 0, 0);
        controls.Children.Add(warning);
        var approved = Option("I reviewed these images and text for sharing.", false);
        var review = new DockPanel { Margin = new(16, 0, 0, 0) };
        root.Children.Add(review);
        var heading = Text("", 18, true);
        DockChild(review, heading);
        var details = Text("", 13, false, Muted);
        details.Margin = new(0, 6, 0, 10);
        var description = new ScrollViewer { Content = details, MaxHeight = 90, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        DockChild(review, description);
        var prev = ActionButton("Previous");
        var next = ActionButton("Next");
        Actions(review, prev, next);
        var transport = new DockPanel { Margin = new(0, 8, 0, 0) };
        DockChild(review, transport, Dock.Bottom);
        var play = ActionButton("Play step");
        play.Margin = new(0, 0, 12, 0);
        DockChild(transport, play, Dock.Left);
        var seek = new Slider { Minimum = 0, Maximum = 1, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(seek, "Preview step position");
        transport.Children.Add(seek);
        var fit = ActionButton("Fit width");
        DockChild(review, fit, Dock.Bottom);
        var picture = new Image { Stretch = Stretch.Uniform };
        var preview = new ScrollViewer { Content = picture, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Background = Palette("Canvas") };
        fit.Click += (_, _) =>
        {
            bool expand = preview.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled;
            preview.VerticalScrollBarVisibility = expand ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            fit.Content = expand ? "Fit page" : "Fit width";
        };
        var markdown = StudioTheme.Styled(new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new(0, 10, 0, 0), Padding = new(12)
        });
        AutomationProperties.SetName(markdown, "Skill file preview");
        review.Children.Add(new Grid { Children = { preview, markdown } });
        int index = 0;
        var walkthrough = pages.Select(p => new WalkthroughOptions(WalkthroughExport.HasSample(p) ? p.Input : "", false)).ToArray();
        bool loadingWalkthroughOptions = false;
        string? walkthroughProblem = null;
        ExportKind Kind() => (ExportKind)format.SelectedIndex;
        VideoPreset Preset() => (VideoPreset)resolution.SelectedItem;
        WalkthroughModes SelectedModes() => learnerModes.SelectedValue is WalkthroughModes selected ? selected : WalkthroughModes.Both;
        bool Narrated() => Kind() is ExportKind.Video or ExportKind.Replay && audio.IsChecked == true;
        bool CanExport() => approved.IsChecked == true && (Kind() == ExportKind.Skill || picture.Source != null)
            && (Kind() == ExportKind.Video || !string.IsNullOrWhiteSpace(title.Text))
            && (Kind() != ExportKind.Skill || markdown.Text.Length != 0)
            && (Kind() != ExportKind.Walkthrough || walkthroughProblem == null);
        TutorialExport Book() => new(revision, Kind() == ExportKind.Video ? "" : Contract.Clean(title.Text, 96),
            purpose.Visibility == Visibility.Visible ? Contract.Clean(purpose.Text, 180, true) : "",
            requirements.Visibility == Visibility.Visible ? Contract.Clean(requirements.Text, 180, true) : "", pages)
            { Video = Preset(), IncludeSounds = sounds.IsChecked == true, Music = music.Selection,
                StartingScreen = Kind() == ExportKind.Skill ? Contract.Clean(startScreen.Text, 180, true) : "",
                ExpectedResult = Kind() == ExportKind.Skill ? Contract.Clean(result.Text, 180, true) : "",
                Walkthrough = Kind() == ExportKind.Walkthrough ? walkthrough : null,
                LearnerModes = Kind() == ExportKind.Walkthrough ? SelectedModes() : WalkthroughModes.Both };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(66) };
        var clock = new System.Diagnostics.Stopwatch();
        double offset = 0, duration = 1;
        BitmapSource? source = null;
        CameraShot camera = CameraShot.Wide;
        void Pause() { timer.Stop(); clock.Stop(); play.Content = "Play step"; }
        void DrawFrame()
        {
            if (source == null) return;
            var p = pages[index];
            double time = seek.Value * duration;
            var pose = SystemParameters.ClientAreaAnimation ? camera.At(time, duration) : new CameraPose(0, 0, 1);
            string? typed = p.TypingSize == null ? null : TypingPlayback.At(p.Input,
                System.Globalization.StringInfo.ParseCombiningCharacters(p.Input), time, p.InputStart, p.Seconds);
            var preset = Kind() == ExportKind.Video ? Preset() : VideoPreset.Default;
            picture.Source = PlaybackFrame.Render(p, preset, typed, pose, source,
                SystemParameters.ClientAreaAnimation ? FocusOutline.Intensity(time) : FocusOutline.Rest,
                Kind() == ExportKind.Replay || p.Action == "Drag" && SystemParameters.ClientAreaAnimation ? time : null,
                SystemParameters.ClientAreaAnimation
                    ? FocusOutline.ClickStrength(FocusOutline.ClickCount(p.Action), time - p.InputStart) : 0);
        }
        timer.Tick += (_, _) =>
        {
            seek.Value = Math.Min(1, offset + clock.Elapsed.TotalSeconds / duration);
            if (seek.Value >= 1) Pause();
        };
        play.Click += (_, _) =>
        {
            if (timer.IsEnabled) { Pause(); return; }
            if (seek.Value >= 1) seek.Value = 0;
            offset = seek.Value;
            play.Content = "Pause";
            clock.Restart();
            timer.Start();
        };
        seek.PreviewMouseLeftButtonDown += (_, _) => Pause();
        seek.ValueChanged += (_, _) => DrawFrame();
        dialog.Closed += (_, _) => Pause();
        void ReviewWalkthrough()
        {
            var page = pages[index];
            details.Text = WalkthroughExport.HasSample(page)
                ? $"{page.Title}\n{page.Direction}\nThe learner must enter the exact sample text."
                : $"{page.Title}\n{page.Direction}";
            if (page.Question is { } question)
                details.Text += $"\nKnowledge check   ·   {question.Prompt}\n{string.Join("  /  ", question.Choices)}";
            walkthroughProblem = WalkthroughExport.Problem(pages, walkthrough);
            var modeDescription = SelectedModes() switch
            {
                WalkthroughModes.Guided => "Learners start in Guided practice with highlights and hints.",
                WalkthroughModes.Quiz => "Learners start in Quiz and locate targets on their own.",
                _ => "Learners choose Guided practice or Quiz."
            };
            status.Text = walkthroughProblem ?? modeDescription + " Review the screenshots and use synthetic sample text.";
        }
        void Display()
        {
            Pause();
            clock.Reset();
            source = null;
            picture.Source = null;
            preview.ScrollToHome();
            bool skill = Kind() == ExportKind.Skill;
            bool media = Kind() is ExportKind.Video or ExportKind.Replay;
            bool practice = Kind() == ExportKind.Walkthrough;
            var p = pages[index];
            loadingWalkthroughOptions = true;
            sample.Visibility = Visible(practice && WalkthroughExport.HasSample(p));
            controls.Children[controls.Children.IndexOf(sample) - 1].Visibility = sample.Visibility;
            join.Visibility = Visible(practice && index > 0 && WalkthroughExport.Supports(p) && WalkthroughExport.Supports(pages[index - 1]));
            sample.Text = walkthrough[index].Sample;
            join.IsChecked = walkthrough[index].JoinPrevious;
            loadingWalkthroughOptions = false;
            transport.Visibility = Visible(media);
            fit.Visibility = Visible(!skill && !media && !practice);
            preview.VerticalScrollBarVisibility = !media && !skill && !practice && fit.Content as string == "Fit page"
                ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            markdown.Visibility = Visible(skill);
            preview.Visibility = picture.Visibility = description.Visibility = prev.Visibility = next.Visibility = Visible(!skill);
            var consent = skill ? "I reviewed the skill for sharing." : "I reviewed these images and text for sharing.";
            ((TextBlock)approved.Content).Text = consent;
            AutomationProperties.SetName(approved, consent);
            status.Text = notice;
            if (skill)
            {
                status.Text = "Choose a parent folder to save this skill. Typed values become placeholders. Check authored text and shortcuts for sensitive details. No screenshots, transcript or audio are included.";
                heading.Text = "Skill preview";
                try
                {
                    var book = Book();
                    markdown.Text = SkillExport.Render(book);
                    markdown.ScrollToHome();
                    heading.Text = SkillExport.Name(SkillExport.SafeTitle(book)) + "/SKILL.md";
                }
                catch (StudioException ex) { markdown.Clear(); status.Text = ex.Message; }
                return;
            }
            string label = Kind() switch
            {
                ExportKind.Word => "Word layout", ExportKind.Pdf => "PDF page", ExportKind.Article => "Article section",
                ExportKind.Replay => "Offline replay", ExportKind.Walkthrough => "Interactive walkthrough", _ => $"MP4 · {Preset().Height}p"
            };
            heading.Text = $"{label}   ·   {index + 1} of {pages.Length}";
            AutomationProperties.SetName(picture, heading.Text);
            details.Text = media ? $"Silent preview   ·   {p.Title}" + (Narrated() ? "\nNarration   " + p.Script : "")
                : Kind() == ExportKind.Pdf ? p.Title : "Layout preview   ·   Spacing may vary in the destination app.";
            if (practice) ReviewWalkthrough();
            else if (Kind() == ExportKind.Replay && p.Question is { } question)
                details.Text += $"\nQuestion after this step   ·   {question.Prompt}\n{string.Join("  /  ", question.Choices)}";
            else if (Kind() != ExportKind.Replay && pages.Any(page => page.Question != null))
                status.Text = "Questions are available in offline replay and interactive walkthrough.";
            prev.IsEnabled = index > 0;
            next.IsEnabled = index < pages.Length - 1;
            try
            {
                var book = Book();
                if (media)
                {
                    camera = book.CameraAt(index);
                    duration = p.VideoSeconds(0);
                    seek.Value = 0;
                    source = DocumentExport.Decode(p.Image);
                    DrawFrame();
                }
                else picture.Source = practice ? DocumentExport.Decode(p.Image) : ExportPreview.Document(book, index, Kind());
            }
            catch (Exception ex) when (ex is StudioException or InvalidDataException)
            {
                source = null;
                status.Text = ex is StudioException ? ex.Message : "Shorten the directions or typing example to fit this layout.";
            }
            play.IsEnabled = seek.IsEnabled = source != null;
        }
        void Reset()
        {
            approved.IsChecked = false;
            save.IsEnabled = false;
            modeOptions.Visibility = Visible(Kind() == ExportKind.Walkthrough);
            video.Visibility = Visible(Kind() == ExportKind.Video);
            if (Kind() == ExportKind.Video)
            {
                double mb = Preset().EstimateMegabytes(pages, Narrated(), sounds.IsChecked == true, music.Selection.Enabled);
                estimate.Text = $"Estimated size   {mb:0.0} MB";
            }
            music.Visibility = sounds.Visibility = audio.Visibility = Visible(Kind() is ExportKind.Replay or ExportKind.Video);
            title.Visibility = Visible(Kind() != ExportKind.Video);
            purpose.Visibility = requirements.Visibility = Visible(Kind() is not (ExportKind.Video or ExportKind.Replay or ExportKind.Walkthrough));
            startScreen.Visibility = result.Visibility = Visible(Kind() == ExportKind.Skill);
            foreach (var box in new[] { title, purpose, requirements, startScreen, result }) controls.Children[controls.Children.IndexOf(box) - 1].Visibility = box.Visibility;
            warning.Visibility = Visible(Narrated());
            Display();
        }
        prev.Click += (_, _) => { index--; Display(); save.IsEnabled = CanExport(); };
        next.Click += (_, _) => { index++; Display(); save.IsEnabled = CanExport(); };
        format.SelectionChanged += (_, _) => Reset();
        resolution.SelectionChanged += (_, _) => Reset();
        learnerModes.SelectionChanged += (_, _) => Reset();
        foreach (var box in new[] { title, purpose, requirements, startScreen, result }) box.TextChanged += (_, _) => Reset();
        void ChangeWalkthroughOptions()
        {
            if (loadingWalkthroughOptions || Kind() != ExportKind.Walkthrough) return;
            walkthrough[index] = new(sample.Text, join.IsChecked == true);
            approved.IsChecked = false;
            save.IsEnabled = false;
            ReviewWalkthrough();
        }
        sample.TextChanged += (_, _) => ChangeWalkthroughOptions();
        join.Checked += (_, _) => ChangeWalkthroughOptions();
        join.Unchecked += (_, _) => ChangeWalkthroughOptions();
        audio.Checked += (_, _) => Reset();
        audio.Unchecked += (_, _) => Reset();
        sounds.Checked += (_, _) => Reset();
        sounds.Unchecked += (_, _) => Reset();
        music.Changed += Reset;
        approved.Checked += (_, _) => save.IsEnabled = CanExport();
        approved.Unchecked += (_, _) => save.IsEnabled = false;
        CancellationTokenSource? job = null;
        dialog.Closing += (_, args) => { if (job != null) { args.Cancel = true; job.Cancel(); } };
        cancel.Click += (_, _) => { if (job != null) job.Cancel(); else dialog.Close(); };
        save.Click += async (_, _) =>
        {
            if (job != null || !CanExport()) return;
            Pause();
            var kind = Kind();
            var ext = TutorialExport.Extension(kind);
            string destination;
            if (kind == ExportKind.Skill)
            {
                var folder = new OpenFolderDialog { Title = "Choose a parent folder for " + heading.Text };
                if (folder.ShowDialog(dialog) != true) return;
                try { destination = SkillExport.Destination(folder.FolderName, SkillExport.SafeTitle(Book())); }
                catch (Exception ex) when (ProjectFailure(ex))
                { status.Text = "Cannot create the skill folder. Choose a writable location."; return; }
                if (File.Exists(destination) && MessageBox.Show(dialog, $"Replace the existing skill?\n\n{destination}",
                    "Replace SKILL.md", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            }
            else
            {
                string suffix = kind == ExportKind.Walkthrough ? SelectedModes() switch
                {
                    WalkthroughModes.Guided => "-Guided",
                    WalkthroughModes.Quiz => "-Quiz",
                    _ => ""
                } : "";
                var picker = new SaveFileDialog { Title = "Export reviewed tutorial", FileName = "Tutorial-" + kind + suffix + ext,
                    Filter = $"{kind} (*{ext})|*{ext}", DefaultExt = ext, OverwritePrompt = true, AddExtension = true };
                if (picker.ShowDialog(dialog) != true) return;
                destination = picker.FileName;
            }
            job = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            job.CancelAfter(TimeSpan.FromMinutes(30));
            save.IsEnabled = controls.IsEnabled = review.IsEnabled = false;
            cancel.Content = "Cancel export";
            bool success = false;
            try
            {
                timeline.Check(revision);
                var book = Book();
                var progress = new Progress<string>(message => { if (job != null) status.Text = message; });
                status.Text = "Creating export…";
                await Dispatcher.Yield(DispatcherPriority.Background);
                await book.SaveAsync(destination, kind, Narrated() ? (script, token) =>
                    audioCache!.GetAsync(preferredVoice, script, token) : null, progress, job.Token);
                success = true;
            }
            catch (OperationCanceledException) { status.Text = "Export cancelled or timed out. Try again or turn off narration."; }
            catch (StudioException ex) { status.Text = ex.Message; }
            catch (Exception ex) when (ProjectFailure(ex) || EdgeNarrator.Unavailable(ex))
            { status.Text = "Export failed. Check the file location, Windows media support and online voice availability."; }
            finally
            {
                job.Dispose();
                job = null;
                cancel.Content = "Cancel";
                controls.IsEnabled = review.IsEnabled = save.IsEnabled = true;
            }
            if (success) dialog.DialogResult = true;
        };
        Reset();
        return dialog;
    }
}
