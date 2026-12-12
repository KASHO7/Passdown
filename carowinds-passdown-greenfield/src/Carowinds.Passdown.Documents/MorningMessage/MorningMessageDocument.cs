namespace Carowinds.Passdown.Documents.MorningMessage;

/// <summary>Phase 39 (spec §24.4): the Morning Message sections, in their fixed order.</summary>
public enum MorningMessageSectionKind
{
    Greeting,
    Operations,
    DapPlacement,
    Prices,
    BreakPlan,
    Reminders,
    OdNotes,
}

/// <summary>
/// A colour role for a heading or label in the formatted copy. Plain text ignores it, so meaning never depends on colour.
/// </summary>
public enum MorningMessageAccent
{
    None,
    Blue,
    Pink,
    Orange,
    Green,
}

/// <summary>One renderable piece of a <see cref="MorningMessageSection"/>.</summary>
public abstract record MorningMessageBlock;

/// <summary>
/// One line: "<see cref="Label"/>: <see cref="Text"/>" with a bold label, or just the text when there is no label.
/// </summary>
public sealed record MorningMessageLine(string? Label, string Text, MorningMessageAccent LabelAccent = MorningMessageAccent.None, bool IsItalic = false) : MorningMessageBlock;

/// <summary>A bold sub-heading inside a section ("Daily Admission").</summary>
public sealed record MorningMessageSubheading(string Text) : MorningMessageBlock;

/// <summary>A bullet; <see cref="Level"/> 1 is a top-level bullet, 2 a sub-bullet.</summary>
public sealed record MorningMessageBullet(string Text, int Level) : MorningMessageBlock;

/// <summary>
/// Phase 40 (spec §24A.6, redesign 2026-12-10): the date's placement picture (PNG bytes from
/// <see cref="Placement.PlacementImageRenderer"/>), under DAP/Placement. Only Copy Formatted carries it.
/// </summary>
public sealed record MorningMessagePlacementPicture(DateOnly Date, byte[] Png) : MorningMessageBlock;

/// <summary>One section. <see cref="Heading"/> is null when the section has none (Operations).</summary>
public sealed record MorningMessageSection(
    MorningMessageSectionKind Kind,
    string? Heading,
    MorningMessageAccent HeadingAccent,
    IReadOnlyList<MorningMessageBlock> Blocks);

/// <summary>
/// Phase 39: the complete Morning Message for one operating date, built once by <see cref="MorningMessageBuilder"/> and
/// rendered by both <see cref="MorningMessagePlainTextRenderer"/> and <see cref="MorningMessageHtmlRenderer"/>, so the
/// preview, the plain copy and the formatted copy always carry the same words in the same order.
/// <see cref="Notices"/> are preview-only explanations (never copied).
/// </summary>
public sealed record MorningMessageDocument(
    DateOnly? OperatingDate,
    IReadOnlyList<MorningMessageSection> Sections,
    IReadOnlyList<string> Notices);
