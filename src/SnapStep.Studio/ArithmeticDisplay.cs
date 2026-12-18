using System.Text.RegularExpressions;
using System.Windows.Automation;
using SnapStep.Core;

namespace SnapStep.Studio;

// A keypad can expose two read-only displays instead of a focused edit. Only consider
// an explicit arithmetic expression / result pair. Never treat arbitrary live text as input.
internal sealed class ArithmeticDisplay
{
    private readonly AutomationElement expression;
    private readonly AutomationElement result;
    private readonly ArithmeticChanges changes = new();
    private static readonly Regex Number = new(@"^-?[0-9]+(?:\.[0-9]*)?$", RegexOptions.CultureInvariant);
    private static readonly Regex Prefix = new(@"^(-?[0-9]+(?:\.[0-9]+)?)\s*([+\-*/])$", RegexOptions.CultureInvariant);
    private static readonly Regex Complete = new(@"^(-?[0-9]+(?:\.[0-9]+)?)\s*([+\-*/])\s*(-?[0-9]+(?:\.[0-9]+)?)\s*=$", RegexOptions.CultureInvariant);

    private ArithmeticDisplay(AutomationElement expression, AutomationElement result)
    {
        this.expression = expression;
        this.result = result;
    }

    internal static ArithmeticDisplay? Find(WindowTarget target)
    {
        if (!target.SameWindow) return null;
        var root = AutomationElement.FromHandle(target.Handle);
        var ids = new[] { "CalculatorExpression", "CalculatorResults", "Expression", "Result", "Results" };
        var filter = new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
            new OrCondition(ids.Select(id => (Condition)new PropertyCondition(AutomationElement.AutomationIdProperty, id)).ToArray()));
        var elements = root.FindAll(TreeScope.Descendants, filter);
        if (elements.Count != 2) return null;
        var left = elements[0];
        var right = elements[1];
        if (right.Current.AutomationId.EndsWith("Expression", StringComparison.Ordinal)) (left, right) = (right, left);
        if (!left.Current.AutomationId.EndsWith("Expression", StringComparison.Ordinal) ||
            !right.Current.AutomationId.Contains("Result", StringComparison.Ordinal) ||
            left.Current.ProcessId != right.Current.ProcessId || !target.OwnsProvider(right.Current.ProcessId)) return null;
        return new(left, right);
    }

    private static string Strip(string value, string prefix)
    {
        value = value.Trim().Replace('−', '-').Replace('×', '*').Replace('÷', '/');
        return value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? value[prefix.Length..].Trim() : value;
    }

    internal static string? Format(string formula, string display)
    {
        if (formula.Length > 96 || display.Length > 80) return null;
        string number = Strip(display, "Display is ");
        if (!Number.IsMatch(number)) return null;
        string text = Strip(formula, "Expression is ");
        // Windows can leave only the accessible name of the empty expression line.
        if (text.Length == 0 || text.Equals("Expression is", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("Expression", StringComparison.OrdinalIgnoreCase)) return number;
        var match = Prefix.Match(text.Replace("plus", "+", StringComparison.OrdinalIgnoreCase)
            .Replace("minus", "-", StringComparison.OrdinalIgnoreCase)
            .Replace("multiplied by", "*", StringComparison.OrdinalIgnoreCase)
            .Replace("divided by", "/", StringComparison.OrdinalIgnoreCase));
        // A completed equation describes output and must never replace what was typed.
        return match.Success ? $"{match.Groups[1].Value} {match.Groups[2].Value} {number}" : null;
    }

    internal static (string Left, string Operator, string Right)? Operands(string formula)
    {
        if (formula.Length > 96) return null;
        var match = Complete.Match(Strip(formula, "Expression is "));
        return match.Success ? (match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value) : null;
    }

    internal static string? Operator(ClickedControl? control)
    {
        if (control is not { Role: ClickedRole.Button, Name: { } name }) return null;
        return name.ToLowerInvariant() switch
        {
            "plus" or "add" or "+" => "+",
            "minus" or "subtract" or "-" or "−" => "-",
            "multiply" or "multiply by" or "×" or "*" => "*",
            "divide" or "divide by" or "÷" or "/" => "/",
            _ => null
        };
    }

    internal static string AfterClick(string value, ClickedControl? control)
    {
        var op = Operator(control);
        var parts = value.Split(' ');
        return op != null && parts is [var left, var symbol, var right] && symbol == op &&
            Number.IsMatch(left) && Number.IsMatch(right) ? right : value;
    }

    private static bool Trusted(AutomationElement element, WindowTarget target)
    {
        var info = element.Current;
        return target.OwnsProvider(info.ProcessId) && info.ControlType == ControlType.Text &&
            element.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true) is false;
    }

    internal bool TryRead(WindowTarget target, long ms, out (Observation Point, string Value)? update,
        Action<CompletedCalculation>? completed)
    {
        update = null;
        if (!target.InFocus || !Trusted(result, target) || !Trusted(expression, target) || result.Current.IsOffscreen ||
            target.KeyboardPoint(ms, Gesture.TypeText, null, result.Current.BoundingRectangle) is not { } point)
        {
            return false;
        }
        // The expression line may be collapsed while entering the first operand.
        // Never read a hidden line or a visible line outside the selected region.
        var bounds = expression.Current.BoundingRectangle;
        bool collapsed = expression.Current.IsOffscreen || bounds.IsEmpty || bounds.Width < 1 || bounds.Height < 1;
        if (!collapsed && target.Area?.Contains(bounds) == false)
        {
            return false;
        }
        string formula = collapsed ? "" : expression.Current.Name;
        string number = result.Current.Name;
        if (!target.InFocus) return false;
        if (changes.Observe(formula, number) is { } value) update = (point, value);
        if (changes.Completed is { } equation)
            completed?.Invoke(new(point, equation.Left, equation.Operator, equation.Right, changes.Baseline));
        return true;
    }
}

internal sealed class ArithmeticChanges
{
    private string? previous;
    private bool initialized;
    private bool showingAnswer;
    internal string? Baseline { get; private set; }
    internal (string Left, string Operator, string Right)? Completed { get; private set; }

    internal void Reset() { initialized = showingAnswer = false; previous = Baseline = null; Completed = null; }

    internal string? Observe(string formula, string display)
    {
        var number = ArithmeticDisplay.Format("", display);
        var operands = ArithmeticDisplay.Operands(formula);
        Completed = initialized && !showingAnswer && number != null ? operands : null;
        if (!initialized || showingAnswer && operands == null) Baseline = initialized ? previous : number;
        showingAnswer = operands != null;
        // An operator alone can change the formula while the old number is still displayed.
        // Do not turn that repaint into a second typing action.
        bool changed = initialized && number != previous;
        initialized = true;
        previous = number;
        return changed && number != null ? ArithmeticDisplay.Format(formula, number) : null;
    }
}
