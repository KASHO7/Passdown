using Avalonia.Controls;

namespace Carowinds.Passdown.Desktop.Presentation;

/// <summary>
/// Phase 40D: suggestions complete the person being typed, not the whole field — a field holds several people as "A/B"
/// or "A, B", so "Synthetic Rivera/Syn" suggests for "Syn" and choosing one keeps "Synthetic Rivera/". Presentation only;
/// which names are offered comes from the view model.
/// </summary>
public static class PlacementNameCompletion
{
    private static readonly char[] Separators = ['/', ','];

    /// <summary>The part after the last "/" or ",", trimmed.</summary>
    public static string CurrentPart(string? text)
    {
        var value = text ?? string.Empty;
        var cut = value.LastIndexOfAny(Separators);
        return value[(cut + 1)..].Trim();
    }

    /// <summary>Matches a suggestion against the person being typed (anywhere in the name, case ignored).</summary>
    public static AutoCompleteFilterPredicate<string?> Filter { get; } = (search, item) =>
    {
        var part = CurrentPart(search);
        return part.Length > 0 && item is not null && item.Contains(part, StringComparison.CurrentCultureIgnoreCase);
    };

    /// <summary>Replaces only the person being typed with the chosen suggestion.</summary>
    public static AutoCompleteSelector<string?> Selector { get; } = (search, item) => Complete(search, item);

    public static string Complete(string? text, string? suggestion)
    {
        var value = text ?? string.Empty;
        var cut = value.LastIndexOfAny(Separators);
        if (cut < 0)
        {
            return suggestion ?? string.Empty;
        }

        var prefix = value[..(cut + 1)];
        return prefix + (value[cut] == ',' ? " " : string.Empty) + suggestion;
    }
}
