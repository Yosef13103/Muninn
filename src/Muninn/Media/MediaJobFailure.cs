using Muninn.Library;

namespace Muninn.Media;

/// <summary>
/// A terminal media-job failure as a stable code, the phase it happened in, and a path-free sentence the
/// user can act on. Only Muninn's own guard messages and known Windows error classes are shown; anything
/// unrecognized keeps the generic text but still carries its exception type and HRESULT into the log.
/// </summary>
internal sealed record MediaJobFailure(string Code, string Phase, string Message)
{
    internal const string Generic = "Could not process this media. Check the source and available disk space.";
    // System.IO.IOException created from a message alone (Muninn's own guards) has this HRESULT.
    private const int PlainIo = unchecked((int)0x80131620);

    internal static bool IsFileBusy(IOException ex) =>
        (uint)ex.HResult is 0x80070020 or 0x80070021;

    internal static MediaJobFailure From(Exception ex, string phase)
    {
        int win32 = ex.HResult & 0xFFFF;
        bool windows = (ex.HResult & 0xFFFF0000) == 0x80070000;
        return ex switch
        {
            ExportException => new("refused", phase, ex.Message),
            LibraryConflictException => new("conflict", phase, ex.Message),
            Microsoft.Data.Sqlite.SqliteException => new("database", phase,
                "The library database was busy or unavailable, so nothing was changed. Try again."),
            TimeoutException => new("timeout", phase, "The drive did not respond in time. Nothing was changed; try again."),
            UnauthorizedAccessException => new("access-denied", phase,
                "Windows denied access to the clip or a Muninn folder. Check the folder's permissions or security software."),
            InvalidDataException => new("invalid-media", phase, "The media data could not be read."),
            IOException when windows && win32 is 0x70 or 0x27 => new("disk-full", phase,
                "There is not enough free space on the drive to finish."),
            IOException io when IsFileBusy(io) => new("in-use", phase,
                "Another program is using the clip. Close it (or stop playback) and try again."),
            IOException when windows && win32 is 0x02 or 0x03 => new("missing", phase,
                "The clip or its folder is no longer available."),
            IOException when windows && win32 is 0x15 or 0x1F or 0x37 or 0x45 or 0x3E3 => new("drive-unavailable", phase,
                "The drive is unavailable. Reconnect it and try again."),
            IOException when windows && win32 is 0x05 => new("access-denied", phase,
                "Windows denied access to the clip or a Muninn folder. Check the folder's permissions or security software."),
            IOException when ex.HResult == PlainIo && ex.GetType() == typeof(IOException) && !string.IsNullOrWhiteSpace(ex.Message) &&
                !ex.Message.Contains(':') && !ex.Message.Contains('\\') => new("storage-guard", phase, ex.Message),
            _ => new("unexpected", phase, Generic),
        };
    }
}
