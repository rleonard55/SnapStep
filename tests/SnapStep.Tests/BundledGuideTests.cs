using System.IO;
using System.Security.Cryptography;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    [Fact]
    public Task BundledGuideOpensFromHomeAndRetainsPracticeEdits() => Sta(() =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_getting_started_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            string name = MainWindow.GettingStartedFile;
            var installed = Path.Combine(AppContext.BaseDirectory, "Assets", "Guides", name);
            var original = File.ReadAllBytes(installed);
            using (var template = ProjectFile.Open(installed))
            {
                Assert.Equal(8, template.Images.Count);
                Assert.Equal(8, template.Audio.Count);
                Assert.Contains(template.Recording.Events, frame => frame.Gesture == SnapStep.Core.Gesture.TypeText);
                Assert.Null(template.Transcript);
            }
            var copy = Path.Combine(profile.ProjectsDirectory, "Examples", name);
            var studio = new MainWindow(profile, false);
            try
            {
                new System.Windows.Interop.WindowInteropHelper(studio).EnsureHandle();
                Assert.False(File.Exists(copy));
                Push(studio.OpenGettingStarted);
                Assert.Equal("Getting started with SnapStep", studio.ProjectName.Text);
                using (var openedCopy = new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    Assert.Equal(SHA256.HashData(original), SHA256.HashData(openedCopy));
                var pages = studio.ExportPages();
                Assert.Equal(8, pages.Length);
                Assert.True(pages[0].IsTitleCard);
                Assert.All(pages, page => Assert.NotEmpty(page.Image));
                Assert.Contains("Export", pages[^1].Title);
                RenderStudio(studio, "getting-started");
                if (studio.Narrate.IsChecked == true) Push(studio.Narrate);
                studio.TitleInput.Text = "My practice walkthrough";
                Push(studio.SaveButton);
            }
            finally { studio.Close(); }

            var reopened = new MainWindow(profile, false);
            try
            {
                new System.Windows.Interop.WindowInteropHelper(reopened).EnsureHandle();
                Push(reopened.OpenGettingStarted);
                Assert.Equal("My practice walkthrough", reopened.TitleInput.Text);
                Assert.Equal(original, File.ReadAllBytes(installed));
            }
            finally { reopened.Close(); }
        }
        finally { folder.Delete(true); }
        return Task.CompletedTask;
    });
}
