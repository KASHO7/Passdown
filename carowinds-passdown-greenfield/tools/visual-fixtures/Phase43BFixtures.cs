using Carowinds.Passdown.Application.MorningMessage;

/// <summary>
/// Phase 43B: Morning Message typography review. Synthetic message text, and a writer that keeps exactly what Copy
/// Formatted would put on the clipboard (HTML and plain text) as files beside the captures, so the pasted look can be reviewed too.
/// </summary>
internal static class Phase43BFixtures
{
    public static readonly MorningMessageContent Typical = new(
        string.Empty,
        "Admission One: Synthetic Rivera 3:15 covered by Synthetic Patel\nToll Plaza: Synthetic Brooks 4:00 covered by Synthetic Evans",
        "- Continue ticket audits\n  - Record every mismatch\n- Radios back by close",
        "- Outgate opens at 8:30 PM");

    public static readonly MorningMessageContent Busy = new(
        "See the picture for today's placement",
        "Admission One: Synthetic Rivera 3:15 covered by Synthetic Patel\nAccess Control: Synthetic Nguyen 3:45 covered by Synthetic Kim\nToll Plaza: Synthetic Brooks 4:00 covered by Synthetic Evans\nGuest Services: Synthetic Hayes 4:30 covered by Synthetic Carter\nSouth Gate: Synthetic Foster 5:00 covered by Synthetic Lopez",
        "- Continue ticket audits\n  - Record every mismatch\n- Radios back by close\n- Two school groups at 10:30 AM\n- Check the North Gate scanners before opening",
        "- Outgate opens at 8:30 PM\n- Synthetic Office covers the phones until noon");

    public static readonly MorningMessageContent Long = Typical with
    {
        OdNotes = string.Join('\n', Enumerable.Range(1, 14).Select(i =>
            $"- Synthetic note {i}: a deliberately long operational note so the line wraps in the preview and in the pasted message without being cut off.")),
    };

    public static readonly MorningMessageContent Warnings = Typical with
    {
        Reminders = "WARNING: Severe weather plan is active until 6:00 PM\n- IMPORTANT: Waterpark Gate stays closed today\n- Continue ticket audits",
    };

    /// <summary>Phase 43B2: a range, AM/PM as typed, two breaks on one line, no time yet, a name with digits, and a line without a location.</summary>
    public static readonly MorningMessageContent PartialBreaks = Typical with
    {
        BreakPlan = "Admission One: Synthetic Rivera 3:15 covered by Synthetic Patel, Synthetic Lopez 3:45 covered by Synthetic Patel\n"
            + "Guest Services: Synthetic Hayes 4:30 - 5:30 PM covered by Synthetic Carter\nToll Plaza: Synthetic Brooks covered by Synthetic Evans\n"
            + "South Gate: Synthetic Foster 1270\nSynthetic Kim 5:15 covered by Synthetic Nguyen\nAll breaks end before the 6:00 parade",
    };

    internal sealed class FileWriter(string folder) : IFormattedClipboardWriter
    {
        /// <summary>File name (without extension) for the next copy; set per capture.</summary>
        public static string Name { get; set; } = "message";

        public bool IsSupported => true;

        public void Write(string htmlFragment, string plainText)
        {
            File.WriteAllText(Path.Combine(folder, Name + ".html"), htmlFragment);
            File.WriteAllText(Path.Combine(folder, Name + ".txt"), plainText);
        }
    }
}
