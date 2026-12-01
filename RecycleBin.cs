using System.ComponentModel;
using System.Runtime.InteropServices;

namespace GitSync;

/// <summary>
/// Files sent to the Windows Recycle Bin rather than deleted for good — the
/// downloads of deleted repositories, which the user may still want back.
/// </summary>
internal static class RecycleBin
{
    private const uint Delete = 0x0003;                // FO_DELETE
    private const ushort AllowUndo = 0x0040;           // FOF_ALLOWUNDO: to the Recycle Bin
    private const ushort NoConfirmation = 0x0010;      // FOF_NOCONFIRMATION
    private const ushort NoErrorUi = 0x0400;           // FOF_NOERRORUI: errors come back here, not as dialogs
    private const ushort Silent = 0x0004;              // FOF_SILENT
    private const ushort WantNukeWarning = 0x4000;     // FOF_WANTNUKEWARNING

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOperation
    {
        public IntPtr Window;
        public uint Function;
        public string From;
        public string? To;
        public ushort Flags;
        public int AnyOperationsAborted;
        public IntPtr NameMappings;
        public string? ProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref FileOperation operation);

    /// <summary>
    /// Sends the files to the Recycle Bin and returns those still on disk
    /// afterwards, with why.
    ///
    /// All in one call first: where a file cannot be recycled (a drive with
    /// no Recycle Bin, a file bigger than it holds) Windows asks before
    /// deleting it for good — its own question, with "Do this for all".
    /// Without that warning flag, the confirmations being off, it would
    /// delete them for good without a word. But one call stops at the first
    /// file that fails (found by trying: a file open in another program left
    /// every file after it in place), so what is left is tried one by one,
    /// unless the user cancelled Windows' question.
    /// </summary>
    /// <param name="owner">The window Windows' question belongs to.</param>
    internal static List<(string Path, string Reason)> Send(IReadOnlyList<string> paths, IntPtr owner)
    {
        if (paths.Count == 0)
        {
            return [];
        }

        (int result, bool cancelled) = Run(paths, owner);
        List<string> left = [.. paths.Where(Exists)];

        if (left.Count == 0)
        {
            return [];
        }

        if (cancelled)
        {
            return [.. left.Select(p => (p, "not deleted, as asked"))];
        }

        var failed = new List<(string Path, string Reason)>();

        foreach (string path in left)
        {
            (result, cancelled) = Run([path], owner);

            if (Exists(path))
            {
                failed.Add((path, cancelled ? "not deleted, as asked" : Describe(result)));
            }
        }

        return failed;
    }

    /// <summary>A file, or a folder (a Source clone goes whole).</summary>
    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private static (int Result, bool Cancelled) Run(IReadOnlyList<string> paths, IntPtr owner)
    {
        var operation = new FileOperation
        {
            Window = owner,
            Function = Delete,

            // A list ends with an empty name: two NULs.
            From = string.Join('\0', paths.Select(Path.GetFullPath)) + "\0\0",
            Flags = AllowUndo | NoConfirmation | NoErrorUi | Silent | WantNukeWarning
        };

        int result = SHFileOperation(ref operation);
        return (result, operation.AnyOperationsAborted != 0);
    }

    /// <summary>
    /// SHFileOperation answers with Windows error codes for most failures (32:
    /// open in another program), and with codes of its own above 0x70.
    /// </summary>
    private static string Describe(int result) => result switch
    {
        0 => "it could not be moved to the Recycle Bin",
        < 0x70 => new Win32Exception(result).Message,
        _ => $"it could not be moved to the Recycle Bin (error 0x{result:x})"
    };
}
