using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

[CollectionDefinition("WindowsProviders", DisableParallelization = true)]
public sealed class WindowsProviderCollection { }

[Collection("WindowsProviders")]
public sealed class ExplorerLabelTests
{
    [Fact, Trait("Category", "Desktop")]
    public async Task StartResolvesOnTheSelectedDisplayWithoutTaskbarFocus()
    {
        await Task.Run(async () =>
        {
            var bars = AutomationElement.RootElement.FindAll(TreeScope.Children, new OrCondition(
                new PropertyCondition(AutomationElement.ClassNameProperty, "Shell_TrayWnd"),
                new PropertyCondition(AutomationElement.ClassNameProperty, "Shell_SecondaryTrayWnd")));
            int verified = 0;
            var diagnostics = new List<string>();
            foreach (AutomationElement bar in bars)
            {
                var start = bar.FindFirst(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.NameProperty, "Start")));
                if (start == null || start.Current.IsOffscreen) { diagnostics.Add("Start offscreen"); continue; }
                var bounds = start.Current.BoundingRectangle;
                Assert.False(bounds.IsEmpty);
                int x = (int)(bounds.Left + bounds.Width / 2), y = (int)(bounds.Top + bounds.Height / 2);
                var point = new Point(x, y);
                var display = Assert.Single(CaptureDisplay.Available(),
                    d => new CaptureArea(d, d.Bounds).Contains(new Rect(x, y, 1, 1)));
                var area = new CaptureArea(display, display.Bounds);
                var handle = (nint)bar.Current.NativeWindowHandle;
                Assert.Null(WindowTarget.TaskbarAt(null, handle, x, y));
                Assert.Null(WindowTarget.TaskbarAt(area, handle, display.Bounds.X - 1, y));
                var taskbar = WindowTarget.TaskbarAt(area, handle, x, y);
                Assert.NotNull(taskbar);
                Assert.True(taskbar.IsTaskbar);
                var reader = new ClickedControlReader(taskbar);
                // A floating overlay can cover one taskbar. Never label the overlay as Start.
                if (taskbar.PointerSurfaceAt(point) != handle)
                {
                    var hit = AutomationElement.FromPoint(point).Current;
                    using var process = System.Diagnostics.Process.GetProcessById(hit.ProcessId);
                    diagnostics.Add($"Overlay at {point} is {process.ProcessName} ({hit.BoundingRectangle}).");
                    Assert.Null(reader.Capture(point));
                    continue;
                }
                var label = reader.Capture(point);
                Assert.NotNull(label);
                Assert.Equal(new ClickedControl("Start", ClickedRole.Button), await label);
                verified++;
            }
            Assert.True(verified > 0, "This test needs an unobstructed Start button on an English Windows desktop. " +
                string.Join(" ", diagnostics));
        });
    }

    // Opt in with an Explorer window open to the SnapStep publish folder in Details view.
    // The target HWND and fixed labels keep the check scoped to the test artifact.
    [Fact, Trait("Category", "Explorer")]
    public async Task PublishedFolderResolvesDetailsCellAndToolbarLabels()
    {
        string? configured = Environment.GetEnvironmentVariable("SNAPSTEP_EXPLORER_TEST_WINDOW");
        Assert.True(long.TryParse(configured, CultureInfo.InvariantCulture, out long window),
            "Set SNAPSTEP_EXPLORER_TEST_WINDOW to the handle of the Explorer window showing the SnapStep publish folder.");
        var target = Assert.Single(WindowTarget.Available(), item => item.Handle == (nint)window);
        await Task.Run(() =>
        {
            var root = AutomationElement.FromHandle(target.Handle);
            ClickedControl? Resolve(AutomationElement? element)
            {
                Assert.NotNull(element);
                var bounds = element.Current.BoundingRectangle;
                return ClickedControlReader.Resolve(target, new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2),
                    element, () => target.SameWindow);
            }

            var file = root.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
                new PropertyCondition(AutomationElement.NameProperty, "SnapStep.exe")));
            Assert.NotNull(file);
            var cell = file.FindFirst(TreeScope.Children,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "System.ItemNameDisplay"));
            Assert.Equal(new ClickedControl("SnapStep.exe", ClickedRole.Item), Resolve(cell));

            var view = root.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.NameProperty, "View")));
            Assert.Equal(new ClickedControl("View", ClickedRole.Button), Resolve(view));

            var folder = root.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.SplitButton),
                new PropertyCondition(AutomationElement.NameProperty, "artifacts")));
            Assert.Equal(new ClickedControl("artifacts", ClickedRole.Button), Resolve(folder));

            var search = root.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "FileExplorerSearchBox"));
            Assert.NotNull(search);
            var edit = search.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
            Assert.Equal(new ClickedControl("Search", ClickedRole.Field), Resolve(edit));
            Assert.Equal(new ClickedControl("Search", ClickedRole.Field), Resolve(search));
        });
    }
}
