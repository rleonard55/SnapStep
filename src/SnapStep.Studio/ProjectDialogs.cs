using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SnapStep.Core;

namespace SnapStep.Studio;

public partial class MainWindow
{
    private const string ProjectFilter = "SnapStep project (*.snapstep)|*.snapstep";
    internal const string GettingStartedFile = "Getting started with SnapStep.snapstep";

    private void OpenGettingStartedClick(object sender, RoutedEventArgs e)
    {
        CloseSettings();
        if (!CanSwitch()) return;
        try
        {
            string folder = Path.Combine(profile.ProjectsDirectory, "Examples");
            Directory.CreateDirectory(folder);
            ProjectFolders.CheckLocation(folder);
            string path = Path.Combine(folder, GettingStartedFile);
            if (!File.Exists(path))
            {
                string template = Path.Combine(AppContext.BaseDirectory, "Assets", "Guides", GettingStartedFile);
                var staged = Path.Combine(folder, $".example-{Guid.NewGuid():N}.tmp");
                try
                {
                    File.Copy(template, staged);
                    File.Move(staged, path, overwrite: false);
                }
                finally { File.Delete(staged); }
            }
            if (string.Equals(projectFile?.FilePath, path, StringComparison.OrdinalIgnoreCase)) return;
            OpenPortable(ProjectFile.Open(path));
            Show("Getting started guide opened. Press Play to watch or edit this copy to practice.");
        }
        catch (Exception ex) when (ProjectFailure(ex))
        { Show("Could not open Getting started. Check access to the local Projects folder and that the walkthrough was included with SnapStep.", true); }
    }

    private void OpenProjectClick(object sender, RoutedEventArgs e)
    {
        CloseSettings();
        if (!CanSwitch()) return;
        try
        {
            Directory.CreateDirectory(profile.ProjectsDirectory);
            var picker = new OpenFileDialog
            {
                Title = "Open SnapStep project", Filter = ProjectFilter, InitialDirectory = profile.ProjectsDirectory
            };
            if (picker.ShowDialog(this) == true) TryOpenProjectFile(picker.FileName);
        }
        catch (Exception ex) when (ProjectFailure(ex))
        { Show("Could not access the projects folder. Check local storage.", true); }
    }

    private void OpenOlderRecordingClick(object sender, RoutedEventArgs e)
    {
        if (!CanSwitch()) return;
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var legacy = Path.Combine(documents, "SnapSteps", "Recordings");
        var source = new OpenFileDialog { Title = "Open a SnapSteps 1.x recording", FileName = "session.json",
            Filter = "SnapSteps 1.x recording (session.json)|session.json", InitialDirectory = Directory.Exists(legacy) ? legacy : documents };
        if (source.ShowDialog(this) != true) return;
        recordingWorkflow = true;
        try
        {
            var import = LegacyRecording.Read(source.FileName);
            Directory.CreateDirectory(profile.ProjectsDirectory);
            string name = string.Concat(import.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || char.IsControl(c) ? '_' : c));
            name = name[..Math.Min(name.Length, 60)].TrimEnd(' ', '.');
            var destination = new SaveFileDialog { Title = "Save an editable copy of the older recording",
                Filter = ProjectFilter, DefaultExt = ProjectFile.Extension, InitialDirectory = profile.ProjectsDirectory,
                FileName = $"{name} (imported){ProjectFile.Extension}", OverwritePrompt = false };
            if (destination.ShowDialog(this) != true) return;
            OpenPortable(ProjectFile.Create(destination.FileName, import.Recording, import.Images, MusicSelection.Default, defaultVoice));
            Show(import.OmittedImages == 0 ? "Older recording imported as a new project. Review the steps before sharing." :
                $"Older recording imported with {import.OmittedImages} unavailable screenshots. Review the steps before sharing.", import.OmittedImages != 0);
        }
        catch (StudioException ex) { Show(ex.Message, true); }
        catch (Exception ex) when (ProjectFailure(ex))
        { Show("Could not import the recording. Check the session.json file and choose a new writable .snapstep path.", true); }
        finally { recordingWorkflow = false; UpdateMcp(); }
    }

    internal void TryOpenProjectFile(string path)
    {
        try
        {
            if (string.Equals(projectFile?.FilePath, path, StringComparison.OrdinalIgnoreCase)) return;
            OpenPortable(ProjectFile.Open(path));
        }
        catch (Exception ex) when (ProjectFailure(ex))
        { Show("Could not open the project. Choose a valid local .snapstep file that is writable and closed elsewhere.", true); }
    }

    private void OpenPortable(ProjectFile file)
    {
        try { SwitchTo(file.Recording.Id, file: file); }
        finally { if (projectFile != file) file.Dispose(); }
    }

    private void ShowProjectFileClick(object sender, RoutedEventArgs e)
    {
        CloseSettings();
        if (projectFile == null) return;
        try
        {
            string path = projectFile.FilePath;
            if (!File.Exists(path)) throw new FileNotFoundException();
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            using var process = Process.Start(new ProcessStartInfo(explorer, $"/select,\"{path}\"") { UseShellExecute = false });
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        { Show("Could not locate this file. Hover over the project name to see its original path.", true); }
    }

    private void RenameProjectClick(object sender, RoutedEventArgs e)
    {
        CloseSettings();
        if (projectFile == null || recordingWorkflow || busy != null || reviewing) return;
        var dialog = new Window
        {
            Title = "Rename project", Owner = this, Width = 420, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontFamily = FontFamily, FontSize = 14
        };
        StudioTheme.Watch(dialog);
        var form = new StackPanel { Margin = new(20) };
        var name = StudioTheme.Styled(new TextBox { Text = ProjectName.Text, MaxLength = 80, Margin = new(0, 6, 0, 0) });
        System.Windows.Automation.AutomationProperties.SetName(name, "Project name");
        form.Children.Add(Text("Project name", 14, true));
        form.Children.Add(name);
        var error = Text("", 13);
        error.Visibility = Visibility.Collapsed;
        error.Margin = new(0, 8, 0, 0);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(error, System.Windows.Automation.AutomationLiveSetting.Polite);
        form.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new(0, 16, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new(0, 0, 8, 0), Style = (Style)FindResource(typeof(Button)) };
        var rename = new Button { Content = "Rename", IsDefault = true, Style = (Style)FindResource("Primary") };
        buttons.Children.Add(cancel);
        buttons.Children.Add(rename);
        form.Children.Add(buttons);
        rename.Click += (_, _) =>
        {
            try
            {
                RenameOpenProject(name.Text.Trim());
                dialog.DialogResult = true;
            }
            catch (InvalidDataException ex) { error.Text = ex.Message; error.Visibility = Visibility.Visible; }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 80 or 183)
            { error.Text = "A file with that name already exists in this folder."; error.Visibility = Visibility.Visible; }
            catch (Exception ex) when (ProjectFailure(ex))
            { error.Text = "Could not rename the project. Check folder access and close any apps using the file."; error.Visibility = Visibility.Visible; }
        };
        dialog.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        dialog.Content = form;
        if (dialog.ShowDialog() == true) Show("Project renamed.");
    }

    internal void RenameOpenProject(string name)
    {
        if (projectFile == null) throw new InvalidDataException("Open a .snapstep project to rename it.");
        projectFile.Rename(name);
        UpdateProjectName();
        UpdateMcp();
    }

    private void SaveCopyClick(object sender, RoutedEventArgs e)
    {
        CloseSettings();
        if (recording == null || recordingWorkflow || busy != null || reviewing) return;
        if (Dirty || timeline.Pending != null)
        {
            Show("Save step edits and finish reviewing changes before making a copy.", true);
            return;
        }
        StopPlayback();
        try
        {
            Directory.CreateDirectory(profile.ProjectsDirectory);
            var name = recording.Created.LocalDateTime.ToString("'Recording 'yyyy-MM-dd HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture);
            if (projectFile != null || folderStore != null) name = ProjectName.Text;
            var picker = new SaveFileDialog
            {
                Title = "Save a new project copy", Filter = ProjectFilter, DefaultExt = ProjectFile.Extension,
                InitialDirectory = profile.ProjectsDirectory, OverwritePrompt = false,
                FileName = name[..Math.Min(75, name.Length)] + " copy" + ProjectFile.Extension
            };
            if (picker.ShowDialog(this) != true) return;
            SaveProjectCopy(picker.FileName);
            Show("Copy saved. You’re still editing the original.");
        }
        catch (Exception ex) when (ProjectFailure(ex))
        { Show("Could not save a copy. Choose a new .snapstep name in a writable local folder.", true); }
    }

    internal void SaveProjectCopy(string path)
    {
        if (recording == null || Dirty || timeline.Pending != null) throw new InvalidDataException();
        var current = recording with { Timeline = timeline.Current };
        using var copy = ProjectFile.Create(path, current, localImages, Music.Selection, preferredVoice,
            audioCache!.Available(preferredVoice, current.Timeline), spokenContext);
    }
}
