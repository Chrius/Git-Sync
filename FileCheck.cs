using System.Text.RegularExpressions;

namespace GitSync;

/// <summary>A file recorded for a repository that is no longer on disk, or its source code clone.</summary>
/// <param name="Version">The version it belongs to, as shown on screen; for a clone, its branch and commit.</param>
/// <param name="Path">Relative to the exe, as recorded; for a clone, its Source folder; for a version with no files, the repository's folder.</param>
/// <param name="IsClone">The full source code's clone, not a file.</param>
/// <param name="NoFiles">The repository's current version, with no file on record (see <see cref="FileCheck.NoFilesOnRecord"/>).</param>
internal sealed record MissingFile(long RepoId, string RepoName, string Version, string Path, bool IsClone = false, bool NoFiles = false)
{
    public string Text => IsClone
        ? $"{RepoName} source code ({Version}): {Path}{System.IO.Path.DirectorySeparatorChar}"
        : NoFiles
            ? $"{RepoName} {Version}: no files on record ({Path}{System.IO.Path.DirectorySeparatorChar})"
            : $"{RepoName}{(Version.Length > 0 ? " " + Version : string.Empty)}: {Path}";
}

/// <summary>What "Check Files" found.</summary>
/// <param name="Checked">Files recorded for the repositories, current and kept versions.</param>
/// <param name="Missing">Recorded files that are no longer on disk, and source code folders whose clone is gone.</param>
/// <param name="Loose">Files and folders in the download folder that belong to no repository, full paths, in folder order.</param>
/// <param name="Adopted">Earlier downloads found in repository folders and recorded now.</param>
/// <param name="RootMissing">
/// The download folder itself is not there (a custom one on a drive that is
/// not connected): nothing was checked, rather than every file reported missing.
/// </param>
/// <param name="Clones">Source code folders recorded (the full source code, cloned with Git).</param>
internal sealed record FileCheckResult(
    int Checked, List<MissingFile> Missing, List<string> Loose, int Adopted, bool RootMissing = false, int Clones = 0)
{
    public int MissingFiles => Missing.Count(m => !m.IsClone && !m.NoFiles);

    public int MissingClones => Missing.Count(m => m.IsClone);

    /// <summary>Current versions with no file on record: Forget Missing Files offers them again.</summary>
    public int MissingVersions => Missing.Count(m => m.NoFiles);

    /// <summary>"120 recorded files", and the source code folders when there are any: what was checked.</summary>
    public string CheckedText => (Checked, Clones) switch
    {
        (var files, 0) => FileCheck.Count(files, "recorded file", "recorded files"),
        (0, var clones) => FileCheck.Count(clones, "source code folder", "source code folders"),
        var (files, clones) =>
            $"{FileCheck.Count(files, "recorded file", "recorded files")} and {FileCheck.Count(clones, "source code folder", "source code folders")}"
    };

    /// <summary>"2 missing files", "1 missing source code folder", or more of them: no "0 missing files and…".</summary>
    public string MissingText
    {
        get
        {
            List<string> parts = [];

            if (MissingFiles > 0 || Missing.Count == 0)
            {
                parts.Add(FileCheck.Count(MissingFiles, "missing file", "missing files"));
            }

            if (MissingClones > 0)
            {
                parts.Add(FileCheck.Count(MissingClones, "missing source code folder", "missing source code folders"));
            }

            if (MissingVersions > 0)
            {
                parts.Add(FileCheck.Count(MissingVersions, "version with no files on record", "versions with no files on record"));
            }

            return parts.Count == 1 ? parts[0] : string.Join(", ", parts[..^1]) + " and " + parts[^1];
        }
    }
}

/// <summary>
/// Settings → Data → Check Files: whether the files recorded for every
/// repository are still on disk, and what in the download folder belongs to none.
/// </summary>
internal static partial class FileCheck
{
    private const string AdoptedKey = "AdoptedDownloads";

    /// <summary>
    /// <see cref="AdoptDownloads"/> the first time this version of Git-Sync
    /// opens a database. Kept versions were not recorded before, so their
    /// files would count as nobody's.
    /// </summary>
    internal static int AdoptOnce()
    {
        if (PreferenceStore.Get(AdoptedKey) == "1")
        {
            return 0;
        }

        int adopted = AdoptDownloads();
        PreferenceStore.Set(AdoptedKey, "1");
        return adopted;
    }

    /// <summary>
    /// The repository's current version has no file on record, and nothing
    /// says it was deleted: Check Files lists it with the missing files, and
    /// Forget Missing Files offers it again. Its files were forgotten before
    /// that marked a version deleted (1.2.5 and earlier), or left in the old
    /// download folder when a new one was chosen; the user decides, as asked
    /// (no mark at startup). Its labeled files, when they are in its folder,
    /// were recorded by <see cref="AdoptDownloads"/> before this is asked.
    /// Not for a repository whose releases are not downloaded: nothing would be offered.
    /// </summary>
    internal static bool NoFilesOnRecord(Repo repo, DownloadSettings settings) =>
        repo.Current is not null && repo.CurrentFiles.Count == 0 && !repo.CurrentGone && SourceSync.ReleasesWanted(repo, settings);

    /// <summary>
    /// Every file of the repository's Current version is gone from the disk
    /// (deleted by hand): Refresh then has it downloaded again, as the user
    /// asked. Not when one file is left — the user kept what they wanted.
    /// With no file recorded there is nothing to look at, and what was
    /// decided stands: "Forget Missing Files" marked the version deleted,
    /// a new download folder without the old files left it up to date.
    /// A download folder, or a custom folder's drive, that is not there says
    /// nothing about the files: a drive not connected would otherwise have
    /// every repository on it downloaded again, the reason <see cref="Run"/> stops too.
    /// </summary>
    internal static bool CurrentGone(Repo repo)
    {
        if (repo.Current is null)
        {
            return false;
        }

        if (repo.CurrentFiles.Count == 0)
        {
            return repo.CurrentGone;
        }

        string root = Path.GetFullPath(DownloadRoot.Current);

        foreach (string file in repo.CurrentFiles)
        {
            string full = DownloadPaths.ToAbsolute(file);

            if (File.Exists(full))
            {
                return false;
            }

            bool holderThere = DownloadRoot.IsInside(full, root)
                ? Directory.Exists(root)
                : Path.GetPathRoot(full) is { Length: > 0 } drive && Directory.Exists(drive);

            if (!holderThere)
            {
                return false;
            }
        }

        return true;
    }

    internal static FileCheckResult Run()
    {
        List<Repo> repos = RepoStore.List();

        // "Forget Missing Files" after a check like that would wipe every record.
        if (!Directory.Exists(DownloadRoot.Current)
            && repos.Any(r => r.Current is not null || r.Source is not null || RepoStore.PreviousVersions(r.Id).Count > 0))
        {
            return new FileCheckResult(0, [], [], 0, RootMissing: true);
        }

        int adopted = AdoptDownloads();
        repos = RepoStore.List();
        List<FilterFolder> filters = FilterStore.List();
        DownloadSettings settings = DownloadSettings.Saved();

        var missing = new List<MissingFile>();
        var recorded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        int clones = 0;

        foreach (Repo repo in repos)
        {
            void Look(string version, IEnumerable<string> files)
            {
                foreach (string file in files)
                {
                    count++;
                    string full = Full(DownloadPaths.ToAbsolute(file));
                    recorded.Add(full);

                    if (!File.Exists(full))
                    {
                        missing.Add(new MissingFile(repo.Id, repo.Name, version, file));
                    }
                }
            }

            // A version marked deleted waits for the download its row offers:
            // its files are known to be gone, and Forget has nothing to add.
            if (!repo.CurrentGone)
            {
                Look(repo.Current?.DisplayTag ?? string.Empty, repo.CurrentFiles);
            }

            if (NoFilesOnRecord(repo, settings))
            {
                string folder = DownloadPaths.FullFolder(DownloadPaths.RepoFolder(repo, filters));
                missing.Add(new MissingFile(repo.Id, repo.Name, repo.Current!.DisplayTag, DownloadPaths.ToRelative(folder), NoFiles: true));
            }

            foreach (PreviousVersion kept in RepoStore.PreviousVersions(repo.Id))
            {
                Look(kept.Version.DisplayTag, kept.Files);
            }

            // The clone is recorded apart from the files: a deleted Source
            // folder left the row showing its commit, up to date, with
            // nothing to download it again.
            if (repo.Source is { } source)
            {
                clones++;
                string folder = DownloadPaths.FullFolder(DownloadPaths.RepoFolder(repo, filters));

                if (!SourceSync.CloneThere(folder))
                {
                    string version = source.Branch.Length > 0 ? $"{source.Branch} @ {source.Short}" : source.Short;
                    missing.Add(new MissingFile(repo.Id, repo.Name, version,
                        DownloadPaths.ToRelative(Path.Combine(folder, SourceSync.FolderName)), IsClone: true));
                }
            }
        }

        return new FileCheckResult(count, missing, FindLoose(repos, filters, recorded), adopted, Clones: clones);
    }

    /// <summary>"1 file", "1,368 files".</summary>
    internal static string Count(int count, string one, string many) =>
        count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " " + (count == 1 ? one : many);

    /// <summary>
    /// Everything in the download folder outside every repository's folder that is not a
    /// recorded file either. Inside a repository's folder nothing is loose —
    /// what the user put there is theirs, recorded or not. A folder that holds
    /// no repository and no recorded file is listed whole, not file by file.
    /// The folders of the tree are walked through, never listed themselves.
    /// </summary>
    internal static List<string> FindLoose(IReadOnlyList<Repo> repos, IReadOnlyList<FilterFolder> filters, IReadOnlySet<string> recorded)
    {
        string apps = Full(DownloadRoot.Current);
        var loose = new List<string>();

        if (!Directory.Exists(apps))
        {
            return loose;
        }

        var repoFolders = new HashSet<string>(repos.Select(r => Full(DownloadPaths.RepoFolder(r, filters))), StringComparer.OrdinalIgnoreCase);
        var walkThrough = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (FilterFolder folder in filters)
        {
            string path = Full(DownloadPaths.TreeFolder(folder.ParentId, folder.Name, filters));
            walkThrough.Add(path);
            AddParents(walkThrough, path, apps);
        }

        foreach (string path in repoFolders.Concat(recorded))
        {
            AddParents(walkThrough, path, apps);
        }

        void Walk(string folder)
        {
            List<string> entries;

            try
            {
                entries = [.. Directory.EnumerateFileSystemEntries(folder).Order(StringComparer.OrdinalIgnoreCase)];
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return;
            }

            foreach (string entry in entries)
            {
                string full = Full(entry);

                if (Directory.Exists(full))
                {
                    if (repoFolders.Contains(full))
                    {
                        continue;
                    }

                    if (walkThrough.Contains(full))
                    {
                        Walk(full);
                    }
                    else
                    {
                        loose.Add(full);
                    }
                }
                else if (!recorded.Contains(full) && !OldFolder.IsWindowsMetadata(full))
                {
                    loose.Add(full);
                }
            }
        }

        Walk(apps);
        return loose;
    }

    private static void AddParents(HashSet<string> set, string path, string apps)
    {
        for (string? parent = Path.GetDirectoryName(path);
             parent is not null && parent.Length > apps.Length && parent.StartsWith(apps, StringComparison.OrdinalIgnoreCase);
             parent = Path.GetDirectoryName(parent))
        {
            set.Add(Full(parent));
        }
    }

    private static string Full(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);

    // ---------- earlier downloads ----------

    // Commit ids, as source downloads of repositories without releases are labeled.
    [GeneratedRegex("^(?=.*[0-9])[0-9a-f]{7,40}$")]
    private static partial Regex CommitPattern();

    [GeneratedRegex(@"\d+")]
    private static partial Regex DigitsPattern();

    /// <summary>
    /// What a version tag looks like with its numbers taken out: "v2.2.0" and
    /// "v2.0.2" are both "v#.#.#". A label of the same shape as the current
    /// version's is taken for an older version of the same repository.
    /// </summary>
    internal static string Shape(string tag) =>
        CommitPattern().IsMatch(tag) ? "#commit" : DigitsPattern().Replace(tag.ToLowerInvariant(), "#");

    /// <summary>
    /// "notes (2).txt" is how Windows, and the Old folder, number a second
    /// copy: one or two digits are never taken for a version, even beside a
    /// current version tagged with a bare number.
    /// </summary>
    private static bool IsCopyNumber(string label) => label.Length <= 2 && label.All(char.IsAsciiDigit);

    /// <summary>
    /// Records the files in each repository's folder (and its Old folder)
    /// that Git-Sync downloaded before it kept a record of every version:
    /// those labeled with the current version join it, those labeled with an
    /// older version of the same shape become kept versions, oldest first,
    /// where the number of versions to keep then counts them. Only names
    /// labeled the way Git-Sync labels downloads: any other file in the
    /// folder (extracted, edited, the user's own) is never recorded, and so
    /// never deleted by an update. Returns how many files were recorded.
    /// </summary>
    internal static int AdoptDownloads()
    {
        List<FilterFolder> filters = FilterStore.List();
        int adopted = 0;

        foreach (Repo repo in RepoStore.List())
        {
            // Without a current version there is nothing to tell versions by.
            // A "Custom folder" came after every download was recorded, and it
            // can be a folder full of other things (the app's own install):
            // nothing in it is taken for an earlier download.
            if (repo.Current is not { } current || DownloadPaths.IsCustomFolder(repo.Folder))
            {
                continue;
            }

            string folder = DownloadPaths.RepoFolder(repo, filters);

            if (!Directory.Exists(folder))
            {
                continue;
            }

            List<PreviousVersion> kept = RepoStore.PreviousVersions(repo.Id);
            var recorded = new HashSet<string>(
                repo.CurrentFiles.Concat(kept.SelectMany(v => v.Files)).Select(f => Full(DownloadPaths.ToAbsolute(f))),
                StringComparer.OrdinalIgnoreCase);

            string currentLabel = DownloadPaths.SafeName(current.DisplayTag);
            string currentShape = Shape(currentLabel);
            var toCurrent = new List<string>();
            var older = new Dictionary<string, List<string>>(StringComparer.Ordinal);

            foreach (string place in new[] { folder, Path.Combine(folder, OldFolder.Name) }.Where(Directory.Exists))
            {
                foreach (string file in Directory.EnumerateFiles(place).Order(StringComparer.OrdinalIgnoreCase))
                {
                    string full = Full(file);

                    if (recorded.Contains(full) || OldFolder.IsWindowsMetadata(full)
                        || DownloadPaths.ReadLabel(Path.GetFileName(full)) is not { } label)
                    {
                        continue;
                    }

                    string relative = DownloadPaths.ToRelative(full);

                    if (label.Tag == currentLabel && label.Counter is null)
                    {
                        toCurrent.Add(relative);
                    }
                    else if (label.Tag == currentLabel || (Shape(label.Tag) == currentShape && !IsCopyNumber(label.Tag)))
                    {
                        // "(v2.0.2)", or "(nightly, 2)": an earlier build kept under the same tag.
                        if (!older.TryGetValue(label.Text, out List<string>? files))
                        {
                            older[label.Text] = files = [];
                        }

                        files.Add(relative);
                    }
                }
            }

            if (toCurrent.Count == 0 && older.Count == 0)
            {
                continue;
            }

            // Oldest first, by when their files were written: when they were downloaded.
            List<PreviousVersion> found = [.. older
                .Select(g => new PreviousVersion(new VersionRef(g.Key, null, VersionKind.Release), g.Value))
                .OrderBy(v => v.Files.Min(f => File.GetLastWriteTimeUtc(DownloadPaths.ToAbsolute(f))))];

            // A label already recorded as a kept version gets its files; the
            // rest go before the recorded ones, which came later.
            var history = new List<PreviousVersion>();

            foreach (PreviousVersion version in found)
            {
                int index = kept.FindIndex(k => k.Version.DisplayTag == version.Version.Tag);

                if (index >= 0)
                {
                    kept[index] = kept[index] with { Files = [.. kept[index].Files, .. version.Files] };
                }
                else
                {
                    history.Add(version);
                }
            }

            history.AddRange(kept);
            RepoStore.SetFiles(repo.Id, [.. repo.CurrentFiles, .. toCurrent], history);
            adopted += toCurrent.Count + older.Values.Sum(f => f.Count);
        }

        return adopted;
    }

    /// <summary>
    /// "Forget Missing Files": the records stop listing files that are gone.
    /// A kept version left with none is forgotten. Current, with every file
    /// gone, is marked deleted instead, so Refresh offers it again: the user
    /// forgets files they deleted to have them downloaded anew, and before,
    /// such a version stayed up to date with nothing on the disk. A version
    /// listed with no files on record is marked the same way.
    /// A clone that is gone is forgotten whole: the repository counts as never
    /// cloned, so Download / Update brings its source code again.
    /// </summary>
    internal static void ForgetMissing(IEnumerable<MissingFile> missing)
    {
        foreach (IGrouping<long, MissingFile> repoMissing in missing.GroupBy(m => m.RepoId))
        {
            if (RepoStore.Get(repoMissing.Key) is not { } repo)
            {
                continue;
            }

            // Only if still gone: a clone put back meanwhile stays recorded.
            if (repoMissing.FirstOrDefault(m => m.IsClone) is { } clone
                && !SourceSync.CloneThere(Path.GetDirectoryName(DownloadPaths.ToAbsolute(clone.Path))!))
            {
                RepoStore.SetSource(repo.Id, null, string.Empty);
            }

            var gone = new HashSet<string>(repoMissing.Where(m => !m.IsClone && !m.NoFiles).Select(m => m.Path), StringComparer.OrdinalIgnoreCase);

            // Only what is still missing now: a file put back meanwhile stays recorded.
            bool Keep(string file) => !gone.Contains(file) || File.Exists(DownloadPaths.ToAbsolute(file));

            List<PreviousVersion> kept = [.. RepoStore.PreviousVersions(repo.Id)
                .Select(v => v with { Files = [.. v.Files.Where(Keep)] })
                .Where(v => v.Files.Count > 0)];

            List<string> current = [.. repo.CurrentFiles.Where(Keep)];
            bool deleted = repo.Current is not null && current.Count == 0 && (repo.CurrentFiles.Count > 0 || repoMissing.Any(m => m.NoFiles));

            // A version deleted whole keeps its files on record, as when Refresh
            // finds it deleted: they are what its download ticks again, and with
            // none left the user would pick every repository's files anew.
            List<string> files = deleted ? repo.CurrentFiles : current;
            RepoStore.SetFiles(repo.Id, files, kept);

            if (deleted)
            {
                RepoStore.SetCurrentGone(repo.Id, true, files);
            }
        }
    }
}
