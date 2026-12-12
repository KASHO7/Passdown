using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.MorningMessage;
using Carowinds.Passdown.Documents.Associate;

namespace Carowinds.Passdown.Documents.MorningMessage;

/// <summary>
/// Phase 39 (spec §24.4–§24.5): turns the open date's <see cref="AssociatePassdownDocumentModel"/> (the same model the PDF
/// and Copy for Teams use), the message-only <see cref="MorningMessageContent"/> and the remembered
/// <see cref="MorningMessagePreferences"/> into a <see cref="MorningMessageDocument"/>. Pure and deterministic: no
/// retrieval, no persistence, no clock. A section with nothing to show is left out; nothing is invented.
/// </summary>
public static class MorningMessageBuilder
{
    public const string UnverifiedPricesNote = "Some prices could not be re-verified today; they are the last confirmed official prices.";

    private const int MaxLabelLength = 40;

    public const string PlacementPictureNotice = "The placement picture goes in Copy Formatted only; Copy Plain Text leaves it out.";

    public static MorningMessageDocument Build(
        AssociatePassdownDocumentModel model,
        MorningMessageContent content,
        MorningMessagePreferences preferences,
        PdfWeatherOutlook? weather,
        MorningMessagePlacementPicture? placement = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(preferences);

        var sections = new List<MorningMessageSection>();
        var notices = new List<string>();

        if (!string.IsNullOrWhiteSpace(preferences.Greeting))
        {
            sections.Add(new MorningMessageSection(MorningMessageSectionKind.Greeting, preferences.Greeting.Trim(), MorningMessageAccent.None, []));
        }

        sections.Add(Operations(model, preferences, weather, notices));

        var dapLines = FreeText(content.DapNote, labelled: false).ToList();
        if (preferences.IncludePlacement && placement is { Png.Length: > 0 } picture && picture.Date == model.OperatingDate)
        {
            dapLines.Add(picture);
            notices.Add(PlacementPictureNotice);
        }

        if (preferences.IncludeDapPlacementHeading || dapLines.Count > 0)
        {
            sections.Add(new MorningMessageSection(MorningMessageSectionKind.DapPlacement, "DAP/Placement", MorningMessageAccent.None, dapLines));
        }

        if (Prices(model, notices) is { } prices)
        {
            sections.Add(prices);
        }

        AddTextSection(sections, MorningMessageSectionKind.BreakPlan, "Tentative Break Plan:", MorningMessageAccent.Blue, FreeText(content.BreakPlan, labelled: true));
        AddTextSection(sections, MorningMessageSectionKind.Reminders, "Reminders:", MorningMessageAccent.Pink, FreeText(content.Reminders, labelled: false));
        AddTextSection(sections, MorningMessageSectionKind.OdNotes, "OD Notes:", MorningMessageAccent.Orange, FreeText(content.OdNotes, labelled: false));

        return new MorningMessageDocument(model.OperatingDate, sections, notices);
    }

    private static MorningMessageSection Operations(
        AssociatePassdownDocumentModel model,
        MorningMessagePreferences preferences,
        PdfWeatherOutlook? weather,
        List<string> notices)
    {
        var blocks = AssociateTeamsTextFormatter.OperationsSummaryLines(model)
            .Select(line => (MorningMessageBlock)new MorningMessageLine(line.Label, line.Value))
            .ToList();

        if (preferences.IncludeWeather)
        {
            // A forecast for any other date is never shown (stale-date protection).
            if (weather is not null && weather.OperatingDate == model.OperatingDate && WeatherText(weather) is { } text)
            {
                blocks.Add(new MorningMessageLine("Weather", text));
            }
            else
            {
                notices.Add("Weather is left out: no NWS forecast is available for this date's park hours yet.");
            }
        }

        if (model.Attendance.ProjectedAttendance is null)
        {
            notices.Add("Projected attendance has not been entered.");
        }

        return new MorningMessageSection(MorningMessageSectionKind.Operations, null, MorningMessageAccent.None, blocks);
    }

    /// <summary>
    /// "63–74°F, Partly cloudy, Rain chance up to 40%" — only the parts the forecast gives. No source or issue time: the
    /// product owner decided on 2026-12-10 that the Teams line omits them (spec §24.5).
    /// </summary>
    public static string? WeatherText(PdfWeatherOutlook weather)
    {
        ArgumentNullException.ThrowIfNull(weather);
        var parts = new[] { weather.TemperatureText, weather.ConditionText, weather.RainText }
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .ToList();
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    private static MorningMessageSection? Prices(AssociatePassdownDocumentModel model, List<string> notices)
    {
        var blocks = new List<MorningMessageBlock>();
        foreach (var category in model.ProductCategories.Where(category => category.Section is ProductDisplaySection.DailyAdmission or ProductDisplaySection.FastLane))
        {
            var rows = category.Products.Where(product => !string.IsNullOrWhiteSpace(product.EffectivePriceText)).ToList();
            if (rows.Count == 0)
            {
                continue;
            }

            blocks.Add(new MorningMessageSubheading(category.CategoryName));
            blocks.AddRange(rows.Select(product => new MorningMessageLine(product.DisplayName, product.EffectivePriceText!)));
        }

        if (blocks.Count == 0)
        {
            notices.Add("Prices are left out: no Daily Admission or Fast Lane price is selected for the PDF.");
            return null;
        }

        if (model.HasUnverifiedProductPricing)
        {
            blocks.Add(new MorningMessageLine(null, UnverifiedPricesNote, IsItalic: true));
            notices.Add("Some prices are the last confirmed official prices (not re-verified today).");
        }

        return new MorningMessageSection(MorningMessageSectionKind.Prices, null, MorningMessageAccent.None, blocks);
    }

    private static void AddTextSection(List<MorningMessageSection> sections, MorningMessageSectionKind kind, string heading, MorningMessageAccent accent, IReadOnlyList<MorningMessageBlock> blocks)
    {
        if (blocks.Count > 0)
        {
            sections.Add(new MorningMessageSection(kind, heading, accent, blocks));
        }
    }

    /// <summary>
    /// Typed text → blocks. Blank lines are dropped. "- ", "* " or "• " starts a bullet; one indented by two or more
    /// spaces (or a tab) is a sub-bullet. With <paramref name="labelled"/>, a plain line "Label: text" gets a bold green
    /// label (Break Plan rows such as "Admission One: … covered by …").
    /// </summary>
    public static IReadOnlyList<MorningMessageBlock> FreeText(string? text, bool labelled)
    {
        var blocks = new List<MorningMessageBlock>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return blocks;
        }

        foreach (var rawLine in text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
        {
            var line = rawLine.TrimEnd();
            if (line.Trim().Length == 0)
            {
                continue;
            }

            var trimmed = line.TrimStart();
            var indent = line.Length - trimmed.Length;
            if (BulletText(trimmed) is { } bullet)
            {
                // A sub-bullet needs a bullet above it; otherwise it is a top-level bullet.
                var level = (indent >= 2 || line.StartsWith('\t')) && blocks.LastOrDefault() is MorningMessageBullet ? 2 : 1;
                blocks.Add(new MorningMessageBullet(bullet, level));
                continue;
            }

            if (labelled && SplitLabel(trimmed) is { } labelledLine)
            {
                blocks.Add(new MorningMessageLine(labelledLine.Label, labelledLine.Text, MorningMessageAccent.Green));
                continue;
            }

            blocks.Add(new MorningMessageLine(null, trimmed));
        }

        return blocks;
    }

    private static string? BulletText(string trimmed)
    {
        foreach (var marker in new[] { "- ", "* ", "• " })
        {
            if (trimmed.StartsWith(marker, StringComparison.Ordinal))
            {
                var rest = trimmed[marker.Length..].Trim();
                return rest.Length == 0 ? null : rest;
            }
        }

        return null;
    }

    /// <summary>Splits at the first ": " (so "3:15" is never a label break); the label must be short and non-empty.</summary>
    private static (string Label, string Text)? SplitLabel(string line)
    {
        var index = line.IndexOf(": ", StringComparison.Ordinal);
        if (index <= 0 || index > MaxLabelLength)
        {
            return null;
        }

        var text = line[(index + 2)..].Trim();
        return text.Length == 0 ? null : (line[..index].Trim(), text);
    }
}
