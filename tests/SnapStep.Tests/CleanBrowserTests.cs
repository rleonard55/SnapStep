using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    [Theory, Trait("Category", "Browser")]
    [InlineData("Microsoft Edge")]
    [InlineData("Google Chrome")]
    public Task CleanBrowserPickerOpensAndDiscardsAnIsolatedProfile(string name) => Sta(async () =>
    {
        var projectFolder = Directory.CreateTempSubdirectory("SnapStep_browser_picker_test_");
        var choices = new RecordingChoices(new(SourceMode.CleanBrowser)) { ParentFolder = projectFolder.FullName };
        try
        {
            using var profile = new LocalProfile(projectFolder.FullName);
            var studio = new MainWindow(profile, false) { ShowInTaskbar = false };
            try
            {
                studio.Show();
                var interaction = studio.Dispatcher.InvokeAsync(async () =>
                {
                    var dialog = Assert.Single(studio.OwnedWindows.Cast<Window>());
                    try
                    {
                        var root = Assert.IsType<DockPanel>(dialog.Content);
                        var body = Assert.IsType<DockPanel>(root.Children[^1]);
                        var picker = Assert.Single(body.Children.OfType<StackPanel>().SelectMany(panel => panel.Children.OfType<ComboBox>()));
                        Assert.Equal("Browser for this recording", AutomationProperties.GetName(picker));
                        picker.SelectedItem = Assert.Single(picker.Items.OfType<RecordingBrowser>(), browser => browser.Name == name);
                        var start = Assert.Single(root.Children.OfType<StackPanel>().SelectMany(row => row.Children.OfType<Button>()),
                            button => Equals(button.Content, "●  Start recording"));
                        Push(start);
                        Assert.False(start.IsEnabled);
                        for (int attempt = 0; attempt < 155 && dialog.IsVisible && !start.IsEnabled; attempt++)
                            await Task.Delay(100);
                        var feedback = body.Children.OfType<StackPanel>().SelectMany(panel => panel.Children.OfType<TextBlock>())
                            .Select(label => label.Text);
                        Assert.False(dialog.IsVisible, string.Join(" | ", feedback));
                    }
                    finally { if (dialog.IsVisible) dialog.Close(); }
                }, DispatcherPriority.ApplicationIdle);

                var target = studio.ChooseSource(choices);
                await interaction.Task.Unwrap();
                Assert.NotNull(target);
                var session = Assert.IsType<CleanBrowserSession>(choices.BrowserSession);
                Assert.Equal(target, session.Target);
                Assert.Null(target.Area);
                Assert.True(target.Alive);
                Assert.StartsWith("SnapStep clean browser", target.Title);
                Assert.True(File.Exists(Path.Combine(session.ProfilePath, "Local State")));
                Assert.True(Directory.Exists(Path.Combine(session.ProfilePath, "Guest Profile")));
                var guestBadge = await Task.Run(() => AutomationElement.FromHandle(target.Handle).FindFirst(
                    TreeScope.Descendants, new AndCondition(
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                        new OrCondition(new PropertyCondition(AutomationElement.NameProperty, "Guest"),
                            new PropertyCondition(AutomationElement.NameProperty, "Guest profile"),
                            new PropertyCondition(AutomationElement.NameProperty, "Guest mode")))));
                Assert.NotNull(guestBadge);
                Assert.True(await session.CloseAsync());
                Assert.False(target.SameWindow);
                Assert.False(Directory.Exists(session.ProfilePath));
            }
            finally { studio.Close(); }
        }
        finally
        {
            if (choices.BrowserSession is { } session) await session.CloseAsync();
            projectFolder.Delete(true);
        }
    });
}
