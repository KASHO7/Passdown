using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>What was typed and is not saved.</summary>
/// <param name="Label">What it is, in the words of the screen: "Price for Synthetic Ticket".</param>
/// <param name="Text">Exactly as typed.</param>
/// <param name="Problem">Why it can't be saved as it is; null when saving can be tried.</param>
internal sealed record UnsavedEntry(string Label, string Text, string? Problem = null);

/// <summary>One editor that keeps its text to itself until it is saved.</summary>
/// <param name="Unsaved">Null when nothing was changed, or all of it is saved.</param>
/// <param name="SaveAsync">The editor's own save. False when it is not stored: the text and the message are then still in the editor.</param>
/// <param name="Discard">Gives the text up. Only called after the user said so.</param>
/// <param name="Pause">Hides an editor that would lie over the question. It keeps its text.</param>
/// <param name="Continue">Goes back to the text.</param>
internal sealed record UnsavedEditor(Func<UnsavedEntry?> Unsaved, Func<Task<bool>> SaveAsync, Action Discard, Action? Pause = null, Action<UnsavedEntry>? Continue = null);

/// <summary>
/// RC.19 Stage 2 (docs/rc19-stage2-unsaved-text.md): the one question asked before typed text would be lost, by leaving a page, changing the date
/// or closing an editor. What the user wanted to do goes on only after the text is saved or given up; "Keep editing" (also Escape) changes nothing.
/// </summary>
public sealed partial class UnsavedQuestionViewModel : ObservableObject
{
    private enum Answer
    {
        KeepEditing,
        Discard,
        Save,
    }

    private TaskCompletionSource<Answer>? _answer;
    private bool _isAsking;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen), nameof(Title), nameof(Label), nameof(Text), nameof(Problem), nameof(HasProblem), nameof(CanSave), nameof(DiscardText))]
    private partial UnsavedEntry? Entry { get; set; }

    /// <summary>True while a chosen Save runs: it can't be answered twice.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(KeepEditingCommand), nameof(DiscardCommand), nameof(SaveCommand))]
    public partial bool IsSaving { get; private set; }

    public bool IsOpen => Entry is not null;

    public string Title => HasProblem ? "This entry isn't complete" : "Save what you typed?";

    public string Label => Entry is { } entry ? $"{entry.Label}:" : string.Empty;

    /// <summary>On one line; the editor keeps it as typed.</summary>
    public string Text => Entry?.Text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } lines
        ? string.Join(", ", lines)
        : "(empty)";

    public string? Problem => Entry?.Problem;

    public bool HasProblem => Problem is not null;

    public bool CanSave => IsOpen && !HasProblem;

    public string DiscardText => HasProblem ? "Leave without it" : "Don't save";

    /// <summary>The question being asked, or the last one, with what followed it.</summary>
    internal Task Pending { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Runs <paramref name="proceed"/>, at once when <paramref name="editors"/> hold nothing unsaved, else after each text was saved or given up.
    /// A text given up is dropped only when nothing stops the action any more. Does nothing while another question is open.
    /// </summary>
    internal Task LeaveAsync(Action proceed, params UnsavedEditor[] editors)
    {
        if (_isAsking)
        {
            return Task.CompletedTask;
        }

        if (editors.All(editor => editor.Unsaved() is null))
        {
            proceed();
            return Task.CompletedTask;
        }

        return Pending = AskAsync(proceed, editors);
    }

    private async Task AskAsync(Action proceed, UnsavedEditor[] editors)
    {
        var givenUp = new List<(UnsavedEditor Editor, UnsavedEntry Entry)>();
        var goesOn = false;
        _isAsking = true;
        try
        {
            foreach (var editor in editors)
            {
                if (editor.Unsaved() is not { } entry)
                {
                    continue;
                }

                givenUp.Add((editor, entry)); // until it is saved
                editor.Pause?.Invoke();
                _answer = new TaskCompletionSource<Answer>();
                Entry = entry;
                var answer = await _answer.Task.ConfigureAwait(true);
                if (answer == Answer.Save)
                {
                    IsSaving = true;
                    if (!await editor.SaveAsync().ConfigureAwait(true))
                    {
                        return;
                    }

                    IsSaving = false;
                    givenUp.RemoveAt(givenUp.Count - 1);
                }
                else if (answer == Answer.KeepEditing)
                {
                    return;
                }
            }

            goesOn = true;
        }
        finally
        {
            Entry = null;
            IsSaving = false;
            _isAsking = false;
            foreach (var (editor, entry) in givenUp)
            {
                if (goesOn)
                {
                    editor.Discard();
                }
                else
                {
                    editor.Continue?.Invoke(entry);
                }
            }
        }

        proceed();
    }

    private bool CanAnswer() => !IsSaving;

    [RelayCommand(CanExecute = nameof(CanAnswer))]
    private void KeepEditing() => _answer?.TrySetResult(Answer.KeepEditing);

    [RelayCommand(CanExecute = nameof(CanAnswer))]
    private void Discard() => _answer?.TrySetResult(Answer.Discard);

    [RelayCommand(CanExecute = nameof(CanAnswer))]
    private void Save()
    {
        if (CanSave)
        {
            _answer?.TrySetResult(Answer.Save);
        }
    }
}
