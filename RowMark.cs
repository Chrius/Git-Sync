using System.Globalization;

namespace GitSync;

/// <summary>What the X after a row's path says.</summary>
internal enum MarkKind
{
    None,

    /// <summary>Red: the last check, of the releases or of the source code, got no answer.</summary>
    Failed,

    /// <summary>
    /// Grey: not everything of the repository is synced — none of it (ignored
    /// on refresh), not its source code, or not some files of it.
    /// </summary>
    LeftOut,
}

/// <summary>
/// The X after a repository's path in the main window, worked out apart from
/// the row that draws it so the console tests can reach it.
/// </summary>
internal static class RowMark
{
    /// <summary>How many left-out files the tip names; the rest are counted.</summary>
    private const int NamedFiles = 5;

    /// <summary>The last source code sync failed, and the repo still downloads its source.</summary>
    internal static bool SourceFailed(Repo repo, bool everyRepo) =>
        repo.SourceError.Length > 0 && SourceSync.Wanted(repo, everyRepo);

    /// <summary>
    /// Its own "Ignore the source code on refresh" leaves its source code out
    /// while every other repository's is synced, and the grey X says so.
    /// Without the Files tab's setting the box is hidden and means nothing.
    /// </summary>
    internal static bool SourceIgnored(Repo repo, bool everyRepo) =>
        everyRepo && repo.IgnoreSource;

    /// <summary>
    /// The clone lacks files whose names Windows does not allow (see
    /// <see cref="SourceSync.FitsWindows"/>), while its source is still synced.
    /// </summary>
    internal static bool FilesLeftOut(Repo repo, bool everyRepo) =>
        repo.Source is { LeftOut.Length: > 0 } && SourceSync.Wanted(repo, everyRepo);

    /// <summary>
    /// Submodules at their newest commit, not the one the project links to,
    /// which their site no longer has, while its source is still synced.
    /// </summary>
    internal static bool SubmodulesMoved(Repo repo, bool everyRepo) =>
        repo.Source is { Unpinned.Length: > 0 } && SourceSync.Wanted(repo, everyRepo);

    /// <summary>
    /// Red when what is still checked failed: the releases — not when they are
    /// ignored on refresh, which is usually why they were (gone from the site)
    /// — or the source code. Grey when nothing failed but something is left
    /// out: the releases or the source code ignored, files, submodules.
    /// </summary>
    internal static MarkKind Of(Repo repo, bool everyRepo) =>
        (repo.Error.Length > 0 && !repo.IgnoreOnRefresh) || SourceFailed(repo, everyRepo) ? MarkKind.Failed
        : repo.IgnoreOnRefresh || SourceIgnored(repo, everyRepo) || FilesLeftOut(repo, everyRepo) || SubmodulesMoved(repo, everyRepo)
            ? MarkKind.LeftOut
        : MarkKind.None;

    /// <summary>
    /// The hover text of the X: the error, or that the repo is ignored (with
    /// its last error, if any), and what is wrong with or left out of the
    /// source code, each on its own line.
    /// </summary>
    internal static string Tip(Repo repo, bool everyRepo)
    {
        var lines = new List<string>();

        if (repo.IgnoreOnRefresh)
        {
            lines.Add(repo.Error.Length > 0 ? $"Releases ignored on refresh.\nLast check: {repo.Error}" : "Releases ignored on refresh.");
        }
        else if (repo.Error.Length > 0)
        {
            lines.Add(repo.Error);
        }

        if (SourceFailed(repo, everyRepo))
        {
            lines.Add("Source code: " + repo.SourceError);
        }
        else if (SourceIgnored(repo, everyRepo))
        {
            // Not "only the releases": they may be ignored too, or not downloaded.
            lines.Add("Source code ignored on refresh.");
        }

        if (FilesLeftOut(repo, everyRepo))
        {
            lines.Add(LeftOutText(repo.Source!.LeftOutPaths));
        }

        if (SubmodulesMoved(repo, everyRepo))
        {
            lines.AddRange(repo.Source!.UnpinnedSubmodules.Select(s => UnpinnedText(s.Path, s.Linked, s.At)));
        }

        return string.Join('\n', lines);
    }

    /// <summary>
    /// "Source code: lib is at its newest commit (fedcba0), as its site no longer
    /// has the one the project links to (1234567)." — or, with no commit it is
    /// at, that it was not downloaded.
    /// </summary>
    internal static string UnpinnedText(string path, string linked, string at) => at.Length == 0
        ? $"Source code: {path} was not downloaded, as its site does not give it out (a private repository, or one deleted)."
        : $"Source code: {path} is at its newest commit ({Short(at)}), as its site no longer has the one the project links to ({Short(linked)}).";

    private static string Short(string commit) => commit.Length > 7 ? commit[..7] : commit;

    /// <summary>"Source code: 1 file left out, as Windows does not allow its name:" and the files, one per line.</summary>
    internal static string LeftOutText(IReadOnlyList<string> paths)
    {
        string head = paths.Count == 1
            ? "Source code: 1 file left out, as Windows does not allow its name:"
            : $"Source code: {paths.Count.ToString("N0", CultureInfo.InvariantCulture)} files left out, as Windows does not allow their names:";

        IEnumerable<string> named = paths.Take(NamedFiles);

        if (paths.Count > NamedFiles)
        {
            named = named.Append($"and {(paths.Count - NamedFiles).ToString("N0", CultureInfo.InvariantCulture)} more");
        }

        return string.Join('\n', named.Prepend(head));
    }
}
