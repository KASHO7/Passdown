using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Carowinds.Passdown.Application.MorningMessage;
using Carowinds.Passdown.Application.Placement;

namespace Carowinds.Passdown.Infrastructure.Clipboard;

/// <summary>
/// Phase 39: builds the Windows "HTML Format" (CF_HTML) clipboard payload for an HTML fragment. Pure, so it is tested on
/// every platform. Header offsets are byte offsets into the UTF-8 payload; the payload ends with one NUL.
/// </summary>
public static class CfHtmlPayload
{
    private const string Prefix = "<html><body><!--StartFragment-->";
    private const string Suffix = "<!--EndFragment--></body></html>";
    private const string HeaderTemplate = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";

    public static byte[] Build(string htmlFragment)
    {
        ArgumentNullException.ThrowIfNull(htmlFragment);
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        var headerLength = utf8.GetByteCount(string.Format(CultureInfo.InvariantCulture, HeaderTemplate, 0, 0, 0, 0));
        var startHtml = headerLength;
        var startFragment = startHtml + utf8.GetByteCount(Prefix);
        var endFragment = startFragment + utf8.GetByteCount(htmlFragment);
        var endHtml = endFragment + utf8.GetByteCount(Suffix);

        var payload = string.Format(CultureInfo.InvariantCulture, HeaderTemplate, startHtml, endHtml, startFragment, endFragment)
            + Prefix + htmlFragment + Suffix + "\0";
        return utf8.GetBytes(payload);
    }
}

/// <summary>
/// Phase 40 (spec §24A.6): builds a CF_DIB payload (BITMAPINFOHEADER, 32-bit, bottom-up rows) from top-down BGRA
/// pixels. Pure, so it is tested on every platform.
/// </summary>
public static class DibPayload
{
    public const int HeaderSize = 40;

    public static byte[] Build(int width, int height, byte[] bgraTopDown)
    {
        ArgumentNullException.ThrowIfNull(bgraTopDown);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var stride = checked(width * 4);
        if (bgraTopDown.Length != checked(stride * height))
        {
            throw new ArgumentException("Pixel data does not match the picture size.", nameof(bgraTopDown));
        }

        var payload = new byte[HeaderSize + bgraTopDown.Length];
        var header = payload.AsSpan(0, HeaderSize);
        BitConverter.TryWriteBytes(header[0..4], HeaderSize);
        BitConverter.TryWriteBytes(header[4..8], width);
        BitConverter.TryWriteBytes(header[8..12], height); // positive: bottom-up
        BitConverter.TryWriteBytes(header[12..14], (short)1); // planes
        BitConverter.TryWriteBytes(header[14..16], (short)32); // bits per pixel
        BitConverter.TryWriteBytes(header[16..20], 0); // BI_RGB
        BitConverter.TryWriteBytes(header[20..24], bgraTopDown.Length);
        BitConverter.TryWriteBytes(header[24..28], 7559); // 192 dpi in pixels per metre
        BitConverter.TryWriteBytes(header[28..32], 7559);

        for (var row = 0; row < height; row++)
        {
            Buffer.BlockCopy(bgraTopDown, row * stride, payload, HeaderSize + ((height - 1 - row) * stride), stride);
        }

        return payload;
    }
}

/// <summary>
/// Phase 39 (spec §24.6): writes CF_HTML and CF_UNICODETEXT with direct Win32 clipboard calls (OpenClipboard,
/// EmptyClipboard, SetClipboardData) — the method the 2026-12-10 Windows paste-target test confirmed keeps formatting.
/// <para>WINDOWS-ONLY BEHAVIOR — validated on Windows by pasting into Teams on the same computer
/// (docs/phase39-morning-message.md). On any other operating system <see cref="IsSupported"/> is false.</para>
/// </summary>
/// Phase 40 (spec §24A.6): also writes a picture as the registered "PNG" format plus CF_DIB.
public sealed partial class WindowsFormattedClipboardWriter : IFormattedClipboardWriter, IImageClipboardWriter
{
    private readonly Func<IntPtr> _ownerWindow;

    /// <param name="ownerWindow">The main window handle, so the app owns what it puts on the clipboard (zero when none).</param>
    public WindowsFormattedClipboardWriter(Func<IntPtr>? ownerWindow = null)
    {
        _ownerWindow = ownerWindow ?? (() => IntPtr.Zero);
    }

    private const uint CfUnicodeText = 13;
    private const uint CfDib = 8;
    private const uint GmemMoveable = 0x0002;
    private const int OpenAttempts = 10;

    public bool IsSupported => OperatingSystem.IsWindows();

    public void Write(string htmlFragment, string plainText)
    {
        ArgumentNullException.ThrowIfNull(htmlFragment);
        ArgumentNullException.ThrowIfNull(plainText);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Formatted clipboard copy is only available on Windows.");
        }

        var html = CfHtmlPayload.Build(htmlFragment);
        var text = Encoding.Unicode.GetBytes(plainText + "\0");
        var htmlFormat = RegisterClipboardFormatW("HTML Format");
        if (htmlFormat == 0)
        {
            throw new InvalidOperationException($"Could not register the HTML clipboard format (error {Marshal.GetLastPInvokeError()}).");
        }

        OpenWithRetry(_ownerWindow());
        try
        {
            if (!EmptyClipboard())
            {
                throw new InvalidOperationException($"Could not clear the clipboard (error {Marshal.GetLastPInvokeError()}).");
            }

            SetData(htmlFormat, html);
            SetData(CfUnicodeText, text);
        }
        finally
        {
            CloseClipboard();
        }
    }

    public void WriteImage(byte[] png, int width, int height, byte[] bgraTopDown)
    {
        ArgumentNullException.ThrowIfNull(png);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Copying a picture is only available on Windows.");
        }

        var dib = DibPayload.Build(width, height, bgraTopDown);
        var pngFormat = RegisterClipboardFormatW("PNG");
        if (pngFormat == 0)
        {
            throw new InvalidOperationException($"Could not register the PNG clipboard format (error {Marshal.GetLastPInvokeError()}).");
        }

        OpenWithRetry(_ownerWindow());
        try
        {
            if (!EmptyClipboard())
            {
                throw new InvalidOperationException($"Could not clear the clipboard (error {Marshal.GetLastPInvokeError()}).");
            }

            SetData(pngFormat, png);
            SetData(CfDib, dib);
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static void OpenWithRetry(IntPtr owner)
    {
        for (var attempt = 0; attempt < OpenAttempts; attempt++)
        {
            if (OpenClipboard(owner))
            {
                return;
            }

            Thread.Sleep(30);
        }

        throw new InvalidOperationException("The clipboard is in use by another application.");
    }

    /// <summary>On success the system owns the memory; on failure it is freed here.</summary>
    private static void SetData(uint format, byte[] bytes)
    {
        var handle = GlobalAlloc(GmemMoveable, (nuint)bytes.Length);
        if (handle == IntPtr.Zero)
        {
            throw new InvalidOperationException("Could not allocate clipboard memory.");
        }

        try
        {
            var pointer = GlobalLock(handle);
            if (pointer == IntPtr.Zero)
            {
                throw new InvalidOperationException("Could not lock clipboard memory.");
            }

            try
            {
                Marshal.Copy(bytes, 0, pointer, bytes.Length);
            }
            finally
            {
                GlobalUnlock(handle);
            }

            if (SetClipboardData(format, handle) == IntPtr.Zero)
            {
                throw new InvalidOperationException($"Could not place data on the clipboard (error {Marshal.GetLastPInvokeError()}).");
            }

            handle = IntPtr.Zero;
        }
        finally
        {
            if (handle != IntPtr.Zero)
            {
                GlobalFree(handle);
            }
        }
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenClipboard(IntPtr hWndNewOwner);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseClipboard();

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EmptyClipboard();

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterClipboardFormatW(string lpszFormat);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr GlobalAlloc(uint uFlags, nuint dwBytes);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr GlobalLock(IntPtr hMem);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalUnlock(IntPtr hMem);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr GlobalFree(IntPtr hMem);
}
