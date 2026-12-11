using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;

namespace Carowinds.Passdown.Desktop.Converters;

/// <summary>
/// Phase 40: shows the rendered placement PNG in the Placement editor's preview. The same bytes give the same bitmap.
/// A replaced bitmap is not disposed here (the renderer may still be drawing it); it is released by the garbage collector.
/// </summary>
public sealed class PngBytesToBitmapConverter : IValueConverter
{
    public static readonly PngBytesToBitmapConverter Instance = new();

    private byte[]? _lastBytes;
    private Bitmap? _lastBitmap;

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not byte[] bytes || bytes.Length == 0)
        {
            return null;
        }

        if (ReferenceEquals(bytes, _lastBytes) && _lastBitmap is not null)
        {
            return _lastBitmap;
        }

        using var stream = new MemoryStream(bytes);
        var bitmap = new Bitmap(stream);
        _lastBytes = bytes;
        _lastBitmap = bitmap;
        return bitmap;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
