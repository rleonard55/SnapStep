using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

[Collection("WindowsProviders")]
public sealed class BrowserLabelTests
{
    [Fact, Trait("Category", "Browser")]
    public async Task OpenNavigationMenuResolvesTheLinkUnderAContextClick()
    {
        string? configured = Environment.GetEnvironmentVariable("SNAPSTEP_BROWSER_TEST_WINDOW");
        Assert.True(long.TryParse(configured, CultureInfo.InvariantCulture, out long window),
            "Set SNAPSTEP_BROWSER_TEST_WINDOW and expand All > Self-Service in the developer window.");
        var target = Assert.Single(WindowTarget.Available(), item => item.Handle == (nint)window);
        Assert.Contains("ServiceNow", target.Title, StringComparison.OrdinalIgnoreCase);
        await Task.Run(() =>
        {
            var root = AutomationElement.FromHandle(target.Handle);
            var links = root.FindAll(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
            var article = Assert.Single(links.Cast<AutomationElement>(), item =>
                item.Current.Name.StartsWith("Knowledge ", StringComparison.Ordinal) &&
                item.Current.Name.Contains(" of ", StringComparison.Ordinal));
            var box = article.Current.BoundingRectangle;
            var center = new Point(box.Left + box.Width / 2, box.Top + box.Height / 2);
            Assert.Null(ClickedControlReader.ActionAt(target, center, () => false));
            Assert.Equal(new ClickedControl("Knowledge", ClickedRole.Link),
                ClickedControlReader.ActionAt(target, center, () => target.SameWindow));
            var toggle = root.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.NameProperty, "Self-Service"),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
            Assert.NotNull(toggle);
            var bounds = toggle.Current.BoundingRectangle;
            Assert.Equal(new ClickedControl("Self-Service", ClickedRole.Button),
                ClickedControlReader.ActionAt(target, new Point(bounds.Left + bounds.Width / 2,
                    bounds.Top + bounds.Height / 2), () => target.SameWindow));
        });
    }

    [Fact, Trait("Category", "Browser")]
    public async Task ServiceNowDeveloperWindowExposesNamedNavigation()
    {
        string? configured = Environment.GetEnvironmentVariable("SNAPSTEP_BROWSER_TEST_WINDOW");
        Assert.True(long.TryParse(configured, CultureInfo.InvariantCulture, out long window),
            "Set SNAPSTEP_BROWSER_TEST_WINDOW to the ServiceNow developer browser window handle.");
        var target = Assert.Single(WindowTarget.Available(), item => item.Handle == (nint)window);
        Assert.Contains("ServiceNow", target.Title, StringComparison.OrdinalIgnoreCase);
        await Task.Run(() =>
        {
            var root = AutomationElement.FromHandle(target.Handle);
            void Check(ControlType type, string name, ClickedRole role)
            {
                var element = root.FindFirst(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.NameProperty, name),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, type),
                    new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
                Assert.NotNull(element);
                var box = element.Current.BoundingRectangle;
                var point = new Point(box.Left + box.Width / 2, box.Top + box.Height / 2);
                var result = ClickedControlReader.Resolve(target, point, element, () => target.SameWindow, target.Handle);
                Assert.Equal(new ClickedControl(name, role), result);
            }

            Check(ControlType.MenuItem, "All", ClickedRole.MenuItem);
            Check(ControlType.MenuItem, "Favorites", ClickedRole.MenuItem);
            Check(ControlType.Button, "Search", ClickedRole.Button);
        });
    }
}
