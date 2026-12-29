using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 43D2B: replaces a published file that another program (a cloud client, a virus scanner) has open for reading. On Windows the
/// ordinary replace can be refused while any handle to the old file exists, even one that shares everything. Windows also has an
/// atomic rename with POSIX semantics (NTFS, Windows 10 1709 and later): the name moves to the new file at once and the reader keeps
/// the old contents until it closes. It is asked for only after a refusal, and it respects permissions, read-only files and readers
/// that don't share: those stay refused, the old file stays whole, and a later pass publishes.
/// </summary>
internal static partial class SharedFileReplace
{
    private const int Success = 0;
    private const int AccessDenied = 5;
    private const int SharingViolation = 32;
    internal const int NotSupported = 50;

    public static void Replace(string source, string target) =>
        Replace(source, target, static (s, t) => File.Move(s, t, overwrite: true), OperatingSystem.IsWindows() ? PosixRename : null);

    /// <param name="posixRename">Returns a Windows error code, 0 for success; null where the ordinary replace already works this way.</param>
    internal static void Replace(string source, string target, Action<string, string> move, Func<string, string, int>? posixRename)
    {
        try
        {
            move(source, target);
        }
        catch (Exception ex) when (posixRename is not null && ErrorOf(ex) is AccessDenied or SharingViolation)
        {
            var second = Try(posixRename, source, target);
            if (second != Success)
            {
                throw new SharedFileReplaceException(ex, ErrorOf(ex), second);
            }
        }
    }

    /// <summary>A Windows without these calls, or a process they were not written for, is one more refusal: the file that is there stays.</summary>
    private static int Try(Func<string, string, int> posixRename, string source, string target)
    {
        try
        {
            return posixRename(source, target);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException)
        {
            return NotSupported;
        }
    }

    /// <summary>The operating system's error code in an exception from a file operation.</summary>
    internal static int ErrorOf(Exception ex) => ex is SharedFileReplaceException refused ? refused.FirstError : ex is UnauthorizedAccessException ? AccessDenied : ex.HResult & 0xFFFF;

    internal static int PosixRename(string source, string target)
    {
        const uint Delete = 0x00010000, Synchronize = 0x00100000, ShareAll = 7, OpenExisting = 3;
        const int FileRenameInfoEx = 22;
        const uint ReplaceIfExists = 1, PosixSemantics = 2;

        // The layout below is that of 64-bit Windows, x64 and ARM64 alike. The app isn't built for anything else.
        if (!Environment.Is64BitProcess)
        {
            return NotSupported;
        }

        using var handle = CreateFile(Long(source), Delete | Synchronize, ShareAll, 0, OpenExisting, 0, 0);
        if (handle.IsInvalid)
        {
            return Marshal.GetLastPInvokeError();
        }

        var info = RenameInfo(Long(target), ReplaceIfExists | PosixSemantics);
        return SetFileInformationByHandle(handle, FileRenameInfoEx, info, info.Length) ? Success : Marshal.GetLastPInvokeError();
    }

    /// <summary>FILE_RENAME_INFO on 64-bit Windows: Flags at 0, RootDirectory at 8, FileNameLength (bytes) at 16, FileName at 20.</summary>
    internal static byte[] RenameInfo(string target, uint flags)
    {
        var name = MemoryMarshal.AsBytes(target.AsSpan());
        var info = new byte[20 + name.Length + sizeof(char)];
        BinaryPrimitives.WriteUInt32LittleEndian(info, flags);
        BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(16), name.Length);
        name.CopyTo(info.AsSpan(20));
        return info;
    }

    internal static string Describe(int error) => error == Success ? "works" : $"refused, error {error} ({new Win32Exception(error).Message})";

    /// <summary>These calls, unlike .NET's own, need the prefix themselves for a long path.</summary>
    private static string Long(string path)
    {
        var full = Path.GetFullPath(path);
        return full.Length < 248 || full.StartsWith(@"\\?\", StringComparison.Ordinal) ? full
            : full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..]
            : @"\\?\" + full;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandle(SafeFileHandle file, int kind, byte[] info, int size);
}

/// <summary>Phase 43D3A: both ways to replace a file were refused. The file that was there is untouched. Says the errors, never the names.</summary>
internal sealed class SharedFileReplaceException(Exception first, int firstError, int secondError)
    : IOException($"The file could not be replaced (system error {firstError}, then {secondError}).", first)
{
    public int FirstError { get; } = firstError;

    public int SecondError { get; } = secondError;
}
