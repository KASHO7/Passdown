using System.Collections;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Carowinds.Passdown.Desktop.Controls;

/// <summary>
/// Phase 40D (owner decision R8): a Week view name cell that is plain text until it is focused (click or Tab), then a
/// suggestion box for typing, and plain text again when focus leaves. A week then holds a few dozen text elements instead
/// of ~180 suggestion boxes. Several people ("A/B" or "A, B") show one per line. Presentation only: the text is bound two-way
/// to the view model, which decides the suggestions and what may be saved.
/// </summary>
public sealed class PlacementNameSlot : Border
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<PlacementNameSlot, string?>(nameof(Text), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<IEnumerable?> SuggestionsProperty =
        AvaloniaProperty.Register<PlacementNameSlot, IEnumerable?>(nameof(Suggestions));

    private readonly StackPanel _display;
    private AutoCompleteBox? _editor;
    private IDisposable? _editorBinding;

    public PlacementNameSlot()
    {
        Focusable = true;
        IsTabStop = true;
        Background = Brushes.Transparent; // hit-testable for clicks on an empty cell
        Cursor = new Cursor(StandardCursorType.Ibeam);
        _display = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Child = _display;
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public IEnumerable? Suggestions
    {
        get => GetValue(SuggestionsProperty);
        set => SetValue(SuggestionsProperty, value);
    }

    /// <summary>True while the suggestion box is shown.</summary>
    public bool IsEditing => _editor is not null;

    /// <summary>"A/B" or "A, B" shown one person per line.</summary>
    public static string DisplayText(string? text) =>
        string.Join('\n', (text ?? string.Empty).Split(['/', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
        {
            ShowLines(DisplayText(Text));
            ToolTip.SetTip(this, string.IsNullOrWhiteSpace(Text) ? null : Text);
            AutomationProperties.SetHelpText(this, Text);
        }
        else if (change.Property == SuggestionsProperty && _editor is not null)
        {
            _editor.ItemsSource = Suggestions;
        }
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (ReferenceEquals(e.Source, this) && IsEffectivelyEnabled)
        {
            BeginEdit();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_editor is null && IsEffectivelyEnabled && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            Focus(NavigationMethod.Pointer);
            e.Handled = true;
        }
    }

    /// <summary>One trimmed line per person; most cells hold one or none.</summary>
    private void ShowLines(string text)
    {
        var lines = text.Length == 0 ? [] : text.Split('\n');
        while (_display.Children.Count > lines.Length)
        {
            _display.Children.RemoveAt(_display.Children.Count - 1);
        }

        for (var i = 0; i < lines.Length; i++)
        {
            if (i == _display.Children.Count)
            {
                var line = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
                line.Classes.Add("slotText");
                _display.Children.Add(line);
            }

            ((TextBlock)_display.Children[i]).Text = lines[i];
        }
    }

    private void BeginEdit()
    {
        if (_editor is not null)
        {
            return;
        }

        var editor = new PlacementNameBox
        {
            Tag = Tag,
            ItemsSource = Suggestions,
            VerticalAlignment = VerticalAlignment.Center,
            Text = Text,
        };
        _editorBinding = editor.Bind(AutoCompleteBox.TextProperty, new Binding(nameof(Text)) { Source = this, Mode = BindingMode.TwoWay });
        editor.Classes.Add("name");
        editor.Classes.Add("compact");
        AutomationProperties.SetName(editor, AutomationProperties.GetName(this));
        editor.LostFocus += OnEditorLostFocus;
        _editor = editor;
        IsTabStop = false; // Shift+Tab from the box must not land back on this cell
        Focusable = false;
        Child = editor;
        Dispatcher.UIThread.Post(() =>
        {
            if (_editor == editor)
            {
                editor.Focus(NavigationMethod.Tab);
                if (editor.FindDescendantTextBox() is { } box)
                {
                    box.CaretIndex = box.Text?.Length ?? 0;
                }
            }
        });
    }

    private void OnEditorLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is not AutoCompleteBox editor || editor != _editor)
        {
            return;
        }

        // Ended after the event finishes, so the section's commit handler still sees the box in place.
        Dispatcher.UIThread.Post(() =>
        {
            if (_editor == editor && !editor.IsKeyboardFocusWithin && !editor.IsDropDownOpen)
            {
                EndEdit();
            }
        });
    }

    private void EndEdit()
    {
        if (_editor is not { } editor)
        {
            return;
        }

        editor.LostFocus -= OnEditorLostFocus;
        // Unbind first: nothing the box does once it leaves (losing its text or list) may reach the placement.
        _editorBinding?.Dispose();
        _editorBinding = null;
        editor.ItemsSource = null;
        _editor = null;
        Child = _display;
        Focusable = true;
        IsTabStop = true;
    }
}

internal static class AutoCompleteBoxExtensions
{
    public static TextBox? FindDescendantTextBox(this AutoCompleteBox box) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(box).OfType<TextBox>().FirstOrDefault();
}
