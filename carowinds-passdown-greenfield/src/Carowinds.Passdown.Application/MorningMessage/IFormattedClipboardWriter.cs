namespace Carowinds.Passdown.Application.MorningMessage;

/// <summary>
/// Phase 39 (spec §24.6): writes formatted text (an HTML fragment) together with the same words as plain text to the
/// system clipboard in one operation, so a paste target picks whichever it understands. A platform port: the Windows
/// implementation lives in Infrastructure; elsewhere <see cref="IsSupported"/> is false and callers copy plain text.
/// </summary>
public interface IFormattedClipboardWriter
{
    bool IsSupported { get; }

    /// <summary>Throws on failure (clipboard busy, platform call failed); never partially succeeds silently.</summary>
    void Write(string htmlFragment, string plainText);
}
