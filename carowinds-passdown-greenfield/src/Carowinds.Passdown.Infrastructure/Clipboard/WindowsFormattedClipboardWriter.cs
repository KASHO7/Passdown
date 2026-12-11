using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Carowinds.Passdown.Application.MorningMessage;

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
/// Phase 39 (spec §24.6): writes CF_HTML and CF_UNICODETEXT with direct Win32 clipboard calls (OpenClipboard,
/// EmptyClipboard, SetClipboardData) — the method the 2026-12-10 Windows paste-target test confirmed keeps formatting.
/// <para>WINDOWS-ONLY BEHAVIOR — validated on Windows by pasting into Teams on the same computer
/// (docs/phase39-morning-message.md). On any other operating system <see cref="IsSupported"/> is false.</para>
/// </summary>
public sealed partial class WindowsFormattedClipboardWriter : IFormattedClipboardWriter
{
    private readonly Func<IntPtr> _ownerWindow;

    /// <param name="ownerWindow">The main window handle, so the app owns what it puts on the clipboard (zero when none).</param>
    public WindowsFormattedClipboardWriter(Func<IntPtr>? ownerWindow = null)
    {
        _ownerWindow = ownerWindow ?? (() => IntPtr.Zero);
    }

    private const uint CfUnicodeText = 13;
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
