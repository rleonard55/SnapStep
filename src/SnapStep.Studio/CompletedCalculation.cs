using SnapStep.Core;

namespace SnapStep.Studio;

// A keypad can repaint with the answer between the last digit and the next UIA
// sample. Use the displayed operands only, never the answer or a stream of keys.
internal sealed record CompletedCalculation(Observation Display, string Left, string Operator, string Right, string? Baseline)
{
    internal static IReadOnlyList<Observation> Reconcile(IReadOnlyList<Observation> source,
        IReadOnlyDictionary<int, (int Start, CompletedCalculation Calculation)> completions,
        Dictionary<int, ClickedControl> labels, Dictionary<int, string> entries, Dictionary<int, byte[]> images)
    {
        if (completions.Count == 0) return source;
        var events = source.ToList();
        int availableBytes = 16_000_000 - images.Values.Sum(b => b.Length);
        // Walk backwards so any insertions preserve the original earlier indices.
        foreach (var (end, (start, formula)) in completions.OrderByDescending(pair => pair.Key))
        {
            if (end < start || end >= source.Count || source[end].Gesture != Gesture.Click ||
                labels.GetValueOrDefault(end) is not { Role: ClickedRole.Button, Name: "Equals" or "=" } ||
                !SameFrame(source[end])) continue;

            bool SameFrame(Observation p) => p.Width == formula.Display.Width && p.Height == formula.Display.Height &&
                p.Dpi == formula.Display.Dpi;
            bool Typed(int i) => i >= start && source[i].Gesture == Gesture.TypeText && SameFrame(source[i]) &&
                labels.GetValueOrDefault(i) is { Role: ClickedRole.Field, Name: "expression" };
            bool typedRight = Typed(end - 1);
            int op = end - (typedRight ? 2 : 1);
            if (op < start || source[op].Gesture != Gesture.Click || !SameFrame(source[op]) ||
                ArithmeticDisplay.Operator(labels.GetValueOrDefault(op)) != formula.Operator)
            {
                // An entirely keyboard-entered expression stays one editable step.
                if (typedRight && op < start && formula.Baseline != null && formula.Left != formula.Baseline &&
                    formula.Left != formula.Right)
                    Update(end - 1, $"{formula.Left} {formula.Operator} {formula.Right}");
                continue;
            }

            // With no second input some calculators reuse the first operand.
            if (typedRight) Update(end - 1, formula.Right);
            else if (formula.Right != formula.Left) InsertBefore(end, formula.Right);
            if (Typed(op - 1)) Update(op - 1, formula.Left);
            else if (op == start && formula.Baseline != null && formula.Left != formula.Baseline)
                InsertBefore(op, formula.Left);

            void Update(int index, string value)
            {
                entries[index] = value;
                // Fast typing may finish before the delayed typing frame refresh.
                // The following button's pre-click frame is the nearest view of the operand.
                int previous = images.GetValueOrDefault(index)?.Length ?? 0;
                if (images.TryGetValue(index + 1, out var frame) && frame.Length <= availableBytes + previous)
                {
                    images[index] = frame;
                    availableBytes += previous - frame.Length;
                }
            }

            void InsertBefore(int index, string value)
            {
                int count = events.Count - (events[^1].Gesture == Gesture.Result ? 1 : 0);
                if (count >= PointerRecorder.MaxActions) return;
                var click = events[index];
                events.Insert(index, formula.Display with { Milliseconds = click.Milliseconds });
                Shift(labels);
                Shift(entries);
                Shift(images);
                labels[index] = new("expression", ClickedRole.Field);
                Update(index, value);

                void Shift<T>(Dictionary<int, T> items)
                {
                    for (int i = events.Count - 2; i >= index; --i)
                        if (items.Remove(i, out var item)) items[i + 1] = item;
                }
            }
        }
        return events;
    }
}
