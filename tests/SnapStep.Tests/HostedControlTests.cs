using System.Windows;
using System.Windows.Automation;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

[Collection("WindowsProviders")]
public sealed class HostedControlTests
{
    [Fact, Trait("Category", "Keypad")]
    public async Task HostedKeypadHasNamedControls()
    {
        var targets = WindowTarget.Available().Where(w => w.Title == "Calculator").ToArray();
        Assert.NotEmpty(targets);
        await Task.Run(() =>
        {
            var root = AutomationElement.FromHandle(targets[0].Handle);
            var buttons = root.FindAll(TreeScope.Descendants, new PropertyCondition(
                AutomationElement.ControlTypeProperty, ControlType.Button)).Cast<AutomationElement>().ToArray();
            Assert.NotNull(ArithmeticDisplay.Find(targets[0]));
            var button = buttons.FirstOrDefault(e => e.Current.AutomationId == "equalButton" || e.Current.Name == "Equals");
            Assert.True(button != null, $"No equals button. Buttons {buttons.Length}, surface {root.Current.ClassName}.");
            var rect = button.Current.BoundingRectangle;
            var point = new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
            var control = ClickedControlReader.Resolve(targets[0], point, button, () => targets[0].SameWindow);
            Assert.Equal(new ClickedControl("Equals", ClickedRole.Button), control);
            Assert.Null(ClickedControlReader.Resolve(targets[0], point, button, () => false));
            Assert.False(targets[0].OwnsProvider(Environment.ProcessId));
        }).WaitAsync(TimeSpan.FromSeconds(12));
    }
}
