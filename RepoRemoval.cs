namespace GitSync;

/// <param name="Warnings">Files that could not be moved to the Recycle Bin (open in another program).</param>
/// <param name="KeptFolders">Repo folders left where they are: something besides Git-Sync's downloads is in them.</param>
internal sealed record RemovalResult(List<string> Warnings, List<string> KeptFolders);

/// <summary>
/// The downloaded files of repositories being deleted, when the user chose to
/// delete those too (Delete, Bulk Delete, and a folder of the tree deleted
/// with its repositories). Answering No keeps every folder as it is, and
/// nothing here runs.
///
/// The files go to the Recycle Bin, as the user asked, not away for good:
/// a repository deleted by mistake can be added again and its files restored.
///
/// Only files Git-Sync recorded as its downloads go, as everywhere else: a
/// repo folder also holding something of the user's (a save, an extracted
/// copy) or another repository's folder stays, with that inside it. A folder
/// left with nothing but Git-Sync's own leftovers goes.
/// </summary>
internal static class RepoRemoval
{
    private const string Readme = "README.md";

    /// <summary>Every file recorded for the repo: Current's and each kept version's.</summary>
    internal static List<string> RecordedFiles(Repo repo) =>
        [.. repo.CurrentFiles, .. RepoStore.PreviousVersions(repo.Id).SelectMany(v => v.Files)];

    /// <summary>
    /// Whether any recorded file is still on disk, or the Source clone of the
    /// full source code — the files question is asked only then.
    /// </summary>
    internal static bool HasDownloads(Repo repo, IReadOnlyList<FilterFolder> filters) =>
        RecordedFiles(repo).Any(f => File.Exists(DownloadPaths.ToAbsolute(f)))
        || SourceFolders(repo, filters).Count > 0;

    /// <summary>The repo's Source clone, and one cut off half-made, as they are on disk.</summary>
    private static List<string> SourceFolders(Repo repo, IReadOnlyList<FilterFolder> filters)
    {
        string folder = DownloadPaths.FullFolder(DownloadPaths.RepoFolder(repo, filters));
        return [.. new[] { SourceSync.FolderName, SourceSync.FolderName + ".part" }
            .Select(name => Path.Combine(folder, name))
            .Where(Directory.Exists)];
    }

    /// <summary>
    /// The repo's Source clone (and one cut off half-made) to the Recycle Bin,
    /// for Redownload to clone it again. Null when it went; otherwise why it
    /// is still there, as said to the user.
    /// </summary>
    /// <param name="recycle">As for <see cref="DeleteDownloads"/>: the tests give their own.</param>
    internal static string? RecycleSource(
        Repo repo, IReadOnlyList<FilterFolder> filters, IntPtr owner = default,
        Func<IReadOnlyList<string>, List<(string Path, string Reason)>>? recycle = null)
    {
        recycle ??= paths => RecycleBin.Send(paths, owner);
        List<string> clones = SourceFolders(repo, filters);

        try
        {
            // Git's read-only mark off first, or the Recycle Bin asks about each such file.
            clones.ForEach(FolderTransfer.ClearReadOnly);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return $"the Source folder could not be moved to the Recycle Bin ({error.Message}), so it was not downloaded again.";
        }

        List<(string Path, string Reason)> left = recycle(clones);

        return left.Count == 0
            ? null
            : $"the Source folder was not moved to the Recycle Bin ({left[0].Reason}), so it was not downloaded again.";
    }

    /// <summary>
    /// Sends the recorded files of these repos, and their Source clones, to the Recycle Bin, then removes
    /// each repo folder left with nothing else in it, and the folders of the
    /// tree above it left empty. Call it before the repos leave the database:
    /// the records are what says which files are theirs.
    /// </summary>
    /// <param name="owner">The window Windows' own questions belong to (a drive without a Recycle Bin).</param>
    /// <param name="recycle">
    /// How files leave: the Recycle Bin (<see cref="RecycleBin.Send"/>) unless
    /// given. The tests give their own, or every run would fill the user's Recycle Bin.
    /// Returns the files still on disk, with why.
    /// </param>
    internal static RemovalResult DeleteDownloads(
        IReadOnlyList<Repo> repos, IReadOnlyList<FilterFolder> filters, IntPtr owner = default,
        Func<IReadOnlyList<string>, List<(string Path, string Reason)>>? recycle = null)
    {
        recycle ??= paths => RecycleBin.Send(paths, owner);

        var result = new RemovalResult([], []);
        var leaving = new HashSet<long>(repos.Select(r => r.Id));

        // The repositories that stay: their folders are never touched, even nested in one that goes.
        List<string> staying = [.. RepoStore.List()
            .Where(r => !leaving.Contains(r.Id))
            .Select(r => DownloadPaths.FullFolder(DownloadPaths.RepoFolder(r, filters)))];

        // Every file in one go: where Windows has to ask about deleting for
        // good (no Recycle Bin on that drive), it asks once, for all of them.
        var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (Repo repo in repos)
        {
            string folder = DownloadPaths.FullFolder(DownloadPaths.RepoFolder(repo, filters));

            foreach (string full in RecordedFiles(repo).Select(DownloadPaths.ToAbsolute))
            {
                if (Downloader.MayDelete(full, folder) && File.Exists(full))
                {
                    owners.TryAdd(Path.GetFullPath(full), repo.Name);
                }
            }

            // The clone goes whole: it is Git-Sync's own, every file of it.
            // Git's read-only mark comes off first — the Recycle Bin would
            // otherwise ask about each such file.
            foreach (string clone in SourceFolders(repo, filters))
            {
                try
                {
                    FolderTransfer.ClearReadOnly(clone);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    result.Warnings.Add($"{repo.Name}: {Path.GetFileName(clone)}: {error.Message}");
                    continue;
                }

                owners.TryAdd(Path.GetFullPath(clone), repo.Name);
            }
        }

        foreach ((string path, string reason) in recycle([.. owners.Keys]))
        {
            result.Warnings.Add($"{owners.GetValueOrDefault(Path.GetFullPath(path), "?")}: {Path.GetFileName(path)}: {reason}");
        }

        // Deepest folder first: a repo nested in another's folder is cleared
        // before the outer one looks whether anything is left in it.
        foreach (Repo repo in repos.OrderByDescending(r => DownloadPaths.FullFolder(DownloadPaths.RepoFolder(r, filters)).Length))
        {
            string folder = DownloadPaths.FullFolder(DownloadPaths.RepoFolder(repo, filters));

            if (!Directory.Exists(folder))
            {
                continue;
            }

            if (!Clear(folder, staying, recycle))
            {
                result.KeptFolders.Add(folder);
            }
            else if (!DownloadPaths.IsCustomFolder(repo.Folder))
            {
                // "Games\PC" on disk, left empty by its last repo. A custom folder
                // can be anywhere: what is above it is none of Git-Sync's.
                RepoFolderMove.RemoveEmptyParents(folder, DownloadRoot.Current);
            }
        }

        return result;
    }

    /// <summary>
    /// Removes the empty folders inside a repo folder (an emptied Old), then
    /// the folder itself if all that is left is its README.md and Windows' own
    /// desktop.ini or Thumbs.db — those to the Recycle Bin with the rest.
    /// Never a folder that is, holds or sits in a repository that stays.
    /// Returns whether the folder is gone.
    /// </summary>
    private static bool Clear(
        string folder, IReadOnlyCollection<string> staying, Func<IReadOnlyList<string>, List<(string Path, string Reason)>> recycle)
    {
        bool Theirs(string path)
        {
            string full = DownloadPaths.FullFolder(path);
            return staying.Any(s => string.Equals(s, full, StringComparison.OrdinalIgnoreCase)
                || DownloadRoot.IsInside(s, full) || DownloadRoot.IsInside(full, s));
        }

        try
        {
            // Empty folders hold nothing to restore: removed, not recycled.
            List<string> inside = [.. Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories)
                .Where(d => !Theirs(d))
                .OrderByDescending(d => d.Length)];

            foreach (string sub in inside)
            {
                if (!Directory.EnumerateFileSystemEntries(sub).Any())
                {
                    Directory.Delete(sub);
                }
            }

            if (Theirs(folder))
            {
                return false;
            }

            List<string> left = [.. Directory.EnumerateFileSystemEntries(folder)];

            if (left.Any(entry => !IsReadme(entry) && !OldFolder.IsWindowsMetadata(entry)))
            {
                return false;
            }

            if (recycle(left).Count > 0)
            {
                return false;
            }

            Directory.Delete(folder);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsReadme(string path) =>
        string.Equals(Path.GetFileName(path), Readme, StringComparison.OrdinalIgnoreCase) && File.Exists(path);
}
