using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Threading;
using Carowinds.Passdown.Application.DailyFeatureMath;
using Carowinds.Passdown.Documents.DailyFeatureMath;

namespace Carowinds.Passdown.Desktop.Controls;

/// <summary>
/// Phase 42A (UX-02): the Dashboard's compact Daily Feature summary. Text with a formula the shared parser can lay out
/// (<see cref="DailyFeatureMathText.Analyze"/>) is drawn by <see cref="MathParagraphView"/> — the same renderer the
/// Associate preview and the PDFs use — with the surrounding words kept; everything else (plain text, a formula that
/// can't be formatted, or the renderer not available on this computer) is the same wrapped text as before. The
/// formatted view's Narrator name is the text as typed. The math fonts are loaded off the UI thread the first time a formula
/// appears, and the summary shows the text as typed until they are ready, so neither startup nor the Dashboard waits
/// on them. Display only: nothing here reads or writes the draft.
/// </summary>
public sealed class DailyFeatureSummaryText : Decorator
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<DailyFeatureSummaryText, string?>(nameof(Text));

    public static readonly StyledProperty<int> MaxLinesProperty =
        AvaloniaProperty.Register<DailyFeatureSummaryText, int>(nameof(MaxLines), 2);

    private static readonly Lock WarmGate = new();
    private static Task<MathParagraphRenderer?>? s_warm;

    private readonly TextBlock _plain;
    private readonly MathParagraphView _math;

    static DailyFeatureSummaryText()
    {
        TextProperty.Changed.AddClassHandler<DailyFeatureSummaryText>((summary, _) => summary.Update());
        MaxLinesProperty.Changed.AddClassHandler<DailyFeatureSummaryText>((summary, _) => summary.Update());
    }

    public DailyFeatureSummaryText()
    {
        _plain = new TextBlock { TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis };
        _math = new MathParagraphView();
        _math.Bind(MathParagraphView.FontSizeProperty, this.GetObservable(TextElement.FontSizeProperty));
        Child = _plain;
        Update();
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public int MaxLines
    {
        get => GetValue(MaxLinesProperty);
        set => SetValue(MaxLinesProperty, value);
    }

    /// <summary>True while the text is drawn as formatted math (test seam).</summary>
    public bool IsShowingMath => ReferenceEquals(Child, _math);

    /// <summary>The math view (test seam).</summary>
    public MathParagraphView MathView => _math;

    /// <summary>The plain-text view (test seam).</summary>
    public TextBlock PlainView => _plain;

    /// <summary>Completes once the shared math renderer has been loaded (or found unavailable); starts loading it if needed.</summary>
    public static Task WhenRendererReadyAsync() => EnsureWarm();

    /// <summary>Test seam: loads the renderer (off this thread) and waits for it, so a UI-thread test stays on its thread.</summary>
    internal static bool WaitForRenderer(TimeSpan timeout) => EnsureWarm().Wait(timeout);

    /// <summary>True when <paramref name="text"/> has at least one formula the shared parser can lay out.</summary>
    public static bool HasRenderableMath(string? text)
    {
        if (!DailyFeatureMathText.MayContainMath(text))
        {
            return false;
        }

        try
        {
            return DailyFeatureMathText.Analyze(text).HasRenderableMath;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    private static Task<MathParagraphRenderer?> EnsureWarm()
    {
        lock (WarmGate)
        {
            return s_warm ??= Task.Run(() =>
            {
                try
                {
                    return MathParagraphRenderer.Shared;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    return null;
                }
            });
        }
    }

    private void Update()
    {
        var text = Text;
        var maxLines = Math.Max(0, MaxLines);
        // The formatted view is drawn outlines, so it carries the text as typed for Narrator; the plain view is a
        // TextBlock, which Narrator reads directly.
        AutomationProperties.SetName(_math, text ?? string.Empty);

        if (HasRenderableMath(text))
        {
            var warm = EnsureWarm();
            if (warm.IsCompletedSuccessfully && warm.Result is not null)
            {
                _plain.Text = null;
                _math.Text = text;
                _math.MaxLines = maxLines;
                Child = _math;
                return;
            }

            if (!warm.IsCompleted)
            {
                // Shown as typed for the moment; switches to the formatted view once the fonts are loaded.
                warm.ContinueWith(_ => Dispatcher.UIThread.Post(Update), TaskScheduler.Default);
            }
        }

        _math.Text = null;
        _plain.Text = text;
        _plain.MaxLines = maxLines;
        Child = _plain;
    }
}
