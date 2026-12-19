using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SnapStep.Core;

namespace SnapStep.Studio;

// Draw editable shapes directly over the cached background. Handles are never part of an export.
internal sealed class AnnotationSurface : Canvas
{
    private enum Operation { Draw, Move, Resize, Scale }
    private sealed record EditState(Annotation[] Marks, int Selected);
    private sealed record Drag(Operation Action, Point Start, Annotation Original, Pixel Fixed, EditState Before);
    private const int HistoryLimit = 64;
    private Drag? drag;
    private readonly SortedDictionary<int, Annotation> marks = [];
    private readonly List<EditState> undo = [];
    private readonly List<EditState> redo = [];
    private bool editingCaption;
    private double adornmentScale = 1;
    private ImageSource? background;
    private AnnotationLayout layout = new(900, 560);
    internal Action? Changed { get; set; }
    internal MarkKind Tool { get; private set; } = MarkKind.Arrow;
    internal MarkColor Color { get; set; }
    internal bool DrawNext { get; private set; }
    internal int Selected { get; private set; }
    internal Annotation? Active => marks.GetValueOrDefault(Selected);
    internal IEnumerable<Annotation> Layers => marks.Values;
    internal bool CanUndo => undo.Count != 0 && drag == null;
    internal bool CanRedo => redo.Count != 0 && drag == null;
    internal Button DeleteHandle { get; } = new()
    {
        Width = 38, Height = 38, Padding = new(0), Cursor = Cursors.Hand,
        Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(184, 31, 53)), BorderBrush = Brushes.White,
        Foreground = Brushes.White, FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"),
        FontSize = 19, Content = "\uE74D", ToolTip = "Delete annotation (Delete)", Visibility = Visibility.Collapsed
    };

    internal AnnotationSurface(Screenshot initial)
    {
        foreach (var item in initial.Marks) marks.Add(item.Slot, item);
        Selected = marks.Keys.LastOrDefault();
        Cursor = Cursors.Arrow;
        ClipToBounds = true;
        Focusable = true;
        Children.Add(DeleteHandle);
        DeleteHandle.Click += (_, _) => { Focus(); Remove(); };
        System.Windows.Automation.AutomationProperties.SetName(DeleteHandle, "Delete selected annotation");
        System.Windows.Automation.AutomationProperties.SetName(this, "Screenshot annotations");
        System.Windows.Automation.AutomationProperties.SetHelpText(this, "Use arrow keys to nudge the selected annotation. Hold Shift for larger moves.");
    }

    internal void SetBackground(ImageSource source)
    {
        background = source;
        layout = AnnotationLayout.Fit(source.Width, source.Height);
        Width = layout.Width;
        Height = layout.Height;
        PositionDeleteHandle();
        InvalidateVisual();
    }

    internal void SetViewScale(double scale)
    {
        double size = 1 / Math.Max(1, scale);
        if (size == adornmentScale) return;
        adornmentScale = size;
        DeleteHandle.LayoutTransform = size == 1 ? Transform.Identity : new ScaleTransform(size, size);
        PositionDeleteHandle();
        InvalidateVisual();
    }

    internal void Select(int key)
    {
        EndCaptionEdit();
        Selected = key;
        DrawNext = false;
        PositionDeleteHandle();
        InvalidateVisual();
        Changed?.Invoke();
    }

    internal void Arm(MarkKind tool)
    {
        EndCaptionEdit();
        Selected = 0;
        Tool = tool;
        DrawNext = true;
        Cursor = Cursors.Cross;
        PositionDeleteHandle();
        InvalidateVisual();
        Changed?.Invoke();
    }

    internal void SetStyle(MarkColor ink, string text, bool captionEdit = false)
    {
        Color = ink;
        if (Active is not { } mark) return;
        var replacement = mark with { Caption = text, Color = ink };
        if (replacement == mark) return;
        if (!captionEdit || !editingCaption) Remember(Snapshot());
        editingCaption = captionEdit;
        marks[Selected] = replacement;
        PositionDeleteHandle();
        InvalidateVisual();
        Changed?.Invoke();
    }

    internal void EndCaptionEdit() => editingCaption = false;

    internal void Remove()
    {
        if (drag != null || Active == null) return;
        Remember(Snapshot());
        marks.Remove(Selected);
        Select(marks.Keys.LastOrDefault());
    }

    private EditState Snapshot() => new([.. marks.Values], Selected);

    private void Remember(EditState before)
    {
        if (undo.Count == HistoryLimit) undo.RemoveAt(0);
        undo.Add(before);
        redo.Clear();
        EndCaptionEdit();
    }

    private void Restore(EditState state)
    {
        marks.Clear();
        foreach (var mark in state.Marks) marks.Add(mark.Slot, mark);
        Select(state.Selected);
    }

    internal void ChangeHistory(bool forward)
    {
        if (forward ? !CanRedo : !CanUndo) return;
        var from = forward ? redo : undo;
        var to = forward ? undo : redo;
        var state = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(Snapshot());
        Restore(state);
    }

    private void PositionDeleteHandle()
    {
        DeleteHandle.Visibility = Visibility.Collapsed;
        if (background == null || Active is not { } mark || DrawNext || drag != null) return;
        var bounds = Bounds(mark);
        double size = DeleteHandle.Width * adornmentScale;
        double right = bounds.Right, top = bounds.Top;
        var handles = Handles(mark);
        foreach (var pos in new Point[]
        {
            new(right + 18 * adornmentScale, top - size / 2), new(right - size, top - size - 20 * adornmentScale),
            new(right - size - 20 * adornmentScale, top + 18 * adornmentScale), new(bounds.Left - size - 18 * adornmentScale, top),
            new(right - size, bounds.Bottom + 20 * adornmentScale), new(right - size - 70 * adornmentScale, top)
        })
        {
            double x = Math.Clamp(pos.X, 1, Math.Max(1, Width - size - 1));
            double y = Math.Clamp(pos.Y, 1, Math.Max(1, Height - size - 1));
            var occupied = new Rect(x, y, size, size);
            occupied.Inflate(16 * adornmentScale, 16 * adornmentScale);
            if (handles.Any(occupied.Contains)) continue;
            SetLeft(DeleteHandle, x);
            SetTop(DeleteHandle, y);
            DeleteHandle.Visibility = Visibility.Visible;
            return;
        }
    }

    internal void Reorder(int direction)
    {
        if (drag != null || Active is not { } item) return;
        var keys = marks.Keys.ToList();
        int other = keys.IndexOf(Selected) + direction;
        if (other < 0 || other >= keys.Count) return;
        int key = keys[other];
        Remember(Snapshot());
        marks[Selected] = marks[key] with { Slot = Selected };
        marks[key] = item with { Slot = key };
        Select(key);
    }

    private Rect Bounds(Annotation mark)
    {
        var a = layout.Coord(mark.Start);
        var r = new Rect(a, layout.Coord(mark.End));
        if (mark.Kind == MarkKind.Text && mark.Caption.Length > 0) return layout.CaptionBounds(mark);
        if (mark.Kind == MarkKind.Underline) return new Rect(r.BottomLeft, r.BottomRight);
        if (mark.Kind != MarkKind.Number) return r;
        double radius = AnnotationLayout.Radius(mark);
        return new(a.X - radius, a.Y - radius, radius * 2, radius * 2);
    }

    private Point[] Handles(Annotation mark)
    {
        var r = Bounds(mark);
        return mark.Kind switch
        {
            MarkKind.Text or MarkKind.Number => [r.BottomRight],
            MarkKind.Arrow => [layout.Coord(mark.Start), layout.Coord(mark.End)],
            MarkKind.Underline => [r.BottomLeft, r.BottomRight],
            _ => [r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft]
        };
    }

    private bool Hit(Annotation mark, Point p)
    {
        if (layout.CaptionBounds(mark).Contains(p)) return true;
        if (mark.Kind == MarkKind.Arrow)
            return new LineGeometry(layout.Coord(mark.Start), layout.Coord(mark.End)).StrokeContains(new Pen(Brushes.Black, 28), p);
        var r = Bounds(mark);
        r.Inflate(9, 10);
        return r.Contains(p);
    }

    private int HitHandle(Point p) => Active is { } mark && !DrawNext ?
        Array.FindIndex(Handles(mark), h => (p - h).Length <= 15 * adornmentScale) : -1;

    internal bool Begin(Point p)
    {
        if (drag != null) return false;
        var before = Snapshot();
        var point = layout.Percent(p);
        int index = HitHandle(p);
        if (index >= 0 && Active is { } active)
        {
            var handles = Handles(active);
            var other = handles[(index + handles.Length / 2) % handles.Length];
            drag = new(handles.Length == 1 ? Operation.Scale : Operation.Resize, p, active, layout.Percent(other), before);
        }
        else if (!DrawNext && marks.Values.LastOrDefault(m => Hit(m, p)) is { } hit)
        {
            drag = new(Operation.Move, p, hit, point, before);
            Select(hit.Slot);
        }
        else
        {
            if (!DrawNext)
            {
                Select(0);
                return false;
            }
            if (marks.Count == Screenshot.MaxMarks) return false;
            int slot = marks.Count == 0 ? 1 : marks.Keys.Last() < Screenshot.MaxMarks ?
                marks.Keys.Last() + 1 : Enumerable.Range(1, Screenshot.MaxMarks).First(i => !marks.ContainsKey(i));
            var item = new Annotation(slot, Tool, point, new(point.X > 75 ? point.X - 20 : point.X + 20,
                point.Y > 80 ? point.Y - 12 : point.Y + 12), Color, Tool == MarkKind.Text ? "Text" : "");
            marks[slot] = item;
            drag = new(Operation.Draw, p, item, point, before);
            Select(slot);
        }
        DeleteHandle.Visibility = Visibility.Collapsed;
        return true;
    }

    private static Annotation Translate(Annotation mark, int dx, int dy)
    {
        dx = Math.Clamp(dx, -Math.Min(mark.Start.X, mark.End.X), 100 - Math.Max(mark.Start.X, mark.End.X));
        dy = Math.Clamp(dy, -Math.Min(mark.Start.Y, mark.End.Y), 100 - Math.Max(mark.Start.Y, mark.End.Y));
        return mark with { Start = new(mark.Start.X + dx, mark.Start.Y + dy), End = new(mark.End.X + dx, mark.End.Y + dy) };
    }

    internal bool Nudge(Key key, bool large)
    {
        if (drag != null || DrawNext || Active is not { } mark) return false;
        int amount = large ? 10 : 1;
        var moved = key switch
        {
            Key.Left => Translate(mark, -amount, 0),
            Key.Right => Translate(mark, amount, 0),
            Key.Up => Translate(mark, 0, -amount),
            Key.Down => Translate(mark, 0, amount),
            _ => mark
        };
        if (moved != mark)
        {
            Remember(Snapshot());
            marks[Selected] = moved;
            Select(Selected);
        }
        return key is Key.Left or Key.Right or Key.Up or Key.Down;
    }

    internal void MoveTo(Point p)
    {
        if (drag is not { } d) return;
        var mark = d.Original;
        var point = layout.Percent(p);
        switch (d.Action)
        {
            case Operation.Move:
                mark = Translate(mark, point.X - d.Fixed.X, point.Y - d.Fixed.Y);
                break;
            case Operation.Scale:
                var origin = mark.Kind == MarkKind.Text ? Bounds(mark).TopLeft : layout.Coord(mark.Start);
                double ratio = (p - origin).Length / Math.Max(1, (d.Start - origin).Length);
                mark = mark with { ScalePercent = (int)Math.Clamp(Math.Round((mark.ScalePercent ?? 100) * ratio), 50, 250) };
                break;
            case Operation.Draw:
                if (point == d.Fixed || mark.Kind is MarkKind.Text or MarkKind.Number) return;
                mark = mark with { End = point };
                break;
            default:
                if (point == d.Fixed) return;
                if (mark.Kind == MarkKind.Underline)
                    mark = mark with { Start = new(d.Fixed.X, point.Y), End = point };
                else if (mark.Kind == MarkKind.Arrow)
                    mark = d.Fixed == mark.End ? mark with { Start = point } : mark with { End = point };
                else
                    mark = mark with
                    {
                        Start = new(mark.Start.X == d.Fixed.X ? d.Fixed.X : point.X, mark.Start.Y == d.Fixed.Y ? d.Fixed.Y : point.Y),
                        End = new(mark.End.X == d.Fixed.X ? d.Fixed.X : point.X, mark.End.Y == d.Fixed.Y ? d.Fixed.Y : point.Y)
                    };
                break;
        }
        if (mark.Start == mark.End || mark.Kind is MarkKind.Highlight or MarkKind.Cover or MarkKind.Outline &&
            (mark.Start.X == mark.End.X || mark.Start.Y == mark.End.Y)) return;
        marks[Selected] = mark;
        InvalidateVisual();
    }

    internal void Finish(bool cancel)
    {
        if (drag is not { } d) return;
        drag = null;
        if (cancel)
        {
            Restore(d.Before);
            return;
        }
        if (!d.Before.Marks.SequenceEqual(marks.Values)) Remember(d.Before);
        Select(Selected);
    }

    internal bool CancelGesture()
    {
        if (drag != null)
        {
            Finish(true);
            if (IsMouseCaptured) ReleaseMouseCapture();
            return true;
        }
        if (!DrawNext) return false;
        Select(Selected);
        return true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (Begin(e.GetPosition(this)) && !CaptureMouse()) Finish(true);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (DeleteHandle.IsMouseOver) return;
        var p = e.GetPosition(this);
        if (drag != null) MoveTo(p);
        else Cursor = HitHandle(p) >= 0 ? Cursors.SizeNWSE : DrawNext ? Cursors.Cross :
            marks.Values.Any(m => Hit(m, p)) ? Cursors.SizeAll : Cursors.Arrow;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (drag == null) return;
        MoveTo(e.GetPosition(this));
        Finish(false);
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) => Finish(true);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var modifiers = Keyboard.Modifiers;
        if (modifiers == ModifierKeys.None && e.Key == Key.Delete && drag == null)
        {
            Remove();
            e.Handled = true;
        }
        else if (modifiers is ModifierKeys.None or ModifierKeys.Shift && Nudge(e.Key, modifiers == ModifierKeys.Shift))
            e.Handled = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (background == null) return;
        dc.DrawImage(background, new Rect(0, 0, Width, Height));
        foreach (var mark in marks.Values) SlideImage.DrawMark(dc, mark, layout);
        if (Active is { } chosen && !DrawNext)
        {
            var border = new Pen(Brushes.DodgerBlue, 2 * adornmentScale) { DashStyle = DashStyles.Dash };
            if (chosen.Kind is not (MarkKind.Arrow or MarkKind.Underline)) dc.DrawRectangle(null, border, Bounds(chosen));
            var outline = new Pen(Brushes.RoyalBlue, 3 * adornmentScale);
            double radius = 8 * adornmentScale;
            foreach (var handle in Handles(chosen)) dc.DrawEllipse(Brushes.White, outline, handle, radius, radius);
        }
    }
}
