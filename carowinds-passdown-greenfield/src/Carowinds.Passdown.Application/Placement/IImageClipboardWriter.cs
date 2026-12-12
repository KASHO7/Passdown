namespace Carowinds.Passdown.Application.Placement;

/// <summary>
/// Phase 40 (spec §24A.6): places a picture on the system clipboard in one operation, as PNG and as a device-independent
/// bitmap, so a paste target picks whichever it understands. A platform port: the Windows implementation lives in
/// Infrastructure; elsewhere <see cref="IsSupported"/> is false.
/// </summary>
public interface IImageClipboardWriter
{
    bool IsSupported { get; }

    /// <summary>
    /// <paramref name="bgraTopDown"/> is the same picture as 32-bit BGRA pixels, top row first
    /// (<paramref name="width"/> × <paramref name="height"/> × 4 bytes). Throws on failure; never partially succeeds silently.
    /// </summary>
    void WriteImage(byte[] png, int width, int height, byte[] bgraTopDown);
}
