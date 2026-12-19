using System.Collections.Immutable;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using SnapStep.Core;

namespace SnapStep.Studio;

public partial class MainWindow
{
    private void QuestionClick(object sender, RoutedEventArgs e)
    {
        if (!HasProject || editingImage || Dirty)
        {
            Show("Save your step changes before editing the question.", true);
            return;
        }
        if (!CanSwitch()) return;
        var step = Active;
        var revision = timeline.Current.Revision;
        var dialog = PanelWindow("Question after this step", 620, 525, out var root);
        var save = ActionButton("Save question", true);
        var cancel = ActionButton("Cancel");
        cancel.IsCancel = true;
        var remove = ActionButton("Remove question");
        remove.Visibility = Visible(step.Question != null);
        Actions(root, remove, cancel, save);
        DockChild(root, Text("Question after this step", 22, true));
        var hint = Text("Viewers must choose the correct answer to continue in offline HTML replay.", 13, false, Muted);
        hint.Margin = new(0, 5, 0, 12);
        DockChild(root, hint);

        var editor = new StackPanel();
        root.Children.Add(new ScrollViewer { Style = (Style)FindResource("InsetVerticalScroll"), Content = editor });
        var prompt = StudioTheme.Styled(new TextBox
        {
            Text = step.Question?.Prompt ?? "", MaxLength = StepQuestion.PromptLimit, MinHeight = 54,
            TextWrapping = TextWrapping.Wrap
        });
        editor.Children.Add(Text("Question", 13, true));
        AutomationProperties.SetName(prompt, "Question");
        editor.Children.Add(prompt);
        var answersLabel = Text("Answers · Select the correct one", 13, true);
        answersLabel.Margin = new(0, 12, 0, 2);
        editor.Children.Add(answersLabel);
        var answers = new List<(TextBox Entry, RadioButton Correct)>();
        for (int i = 0; i < StepQuestion.MaxChoices; i++)
        {
            var line = new DockPanel { Margin = new(0, 4, 0, 0) };
            var correct = new RadioButton { Content = (i + 1).ToString(), GroupName = "CorrectAnswer", IsChecked = step.Question?.Correct == i,
                VerticalAlignment = VerticalAlignment.Center, Margin = new(2, 0, 10, 0) };
            correct.SetResourceReference(ForegroundProperty, "Ink");
            AutomationProperties.SetName(correct, $"Answer {i + 1} is correct");
            DockChild(line, correct, Dock.Left);
            var entry = StudioTheme.Styled(new TextBox { MaxLength = StepQuestion.ChoiceLimit,
                Text = step.Question is { } question && i < question.Choices.Length ? question.Choices[i] : "" });
            AutomationProperties.SetName(entry, $"Answer {i + 1}");
            line.Children.Add(entry);
            editor.Children.Add(line);
            answers.Add((entry, correct));
        }
        var status = Text("", 13, false, Muted);
        status.Margin = new(0, 6, 0, 0);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        editor.Children.Add(status);
        StepQuestion? result = null;
        save.Click += (_, _) =>
        {
            try
            {
                var filled = answers.Where(row => !string.IsNullOrWhiteSpace(row.Entry.Text)).ToArray();
                result = new(prompt.Text.Trim(), filled.Select(row => row.Entry.Text.Trim()).ToImmutableArray(),
                    Array.FindIndex(filled, row => row.Correct.IsChecked == true));
                result.Validate();
                dialog.DialogResult = true;
            }
            catch (StudioException ex) { status.Text = ex.Message; }
        };
        remove.Click += (_, _) => { result = null; dialog.DialogResult = true; };
        FocusManager.SetFocusedElement(dialog, prompt);
        if (dialog.ShowDialog() != true) return;
        try
        {
            timeline.EditQuestion(revision, step.Id, result);
            Refresh();
            Show(result == null ? "Question removed. Undo can restore it." : "Question saved for offline HTML exports. Undo restores the previous version.");
        }
        catch (StudioException ex) { Show(ex.Message, true); }
        catch (Exception ex) when (ProjectFailure(ex)) { Show("Could not save the question to this project.", true); }
    }
}
