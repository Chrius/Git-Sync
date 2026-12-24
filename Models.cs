namespace GitSync;

/// <summary>Which REST API a site speaks. Self-hosted servers use the type of their software.</summary>
internal enum ApiType
{
    GitHub,
    GitLab,

    /// <summary>Gitea and Forgejo (Codeberg) share the same API.</summary>
    Gitea
}

/// <summary>What a version actually is, which decides how it is downloaded and labeled.</summary>
internal enum VersionKind
{
    /// <summary>A release with uploaded files.</summary>
    Release = 0,

    /// <summary>A release without uploaded files: only its source archive can be downloaded.</summary>
    ReleaseSource = 1,

    /// <summary>The head commit of the default branch, for repos that have no releases at all.</summary>
    Commit = 2
}

internal sealed class Site
{
    public long Id { get; set; }

    /// <summary>Host without scheme ("github.com"), or with "http://" for a server without TLS.</summary>
    public string Host { get; set; } = string.Empty;

    public ApiType Type { get; set; }

    public string Token { get; set; } = string.Empty;

    public override string ToString() => Host;
}

internal sealed class FilterFolder
{
    public long Id { get; set; }
    public long? ParentId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public bool Expanded { get; set; } = true;
}

/// <summary>A version as the database remembers it: enough to show it and to fetch it again.</summary>
internal sealed record VersionRef(string Tag, DateTimeOffset? Date, VersionKind Kind)
{
    public bool IsSource => Kind != VersionKind.Release;

    /// <summary>
    /// Commit ids are stored whole (40 characters) because the source archive
    /// endpoints are not guaranteed to accept a short one; seven are enough on
    /// screen, as git itself does.
    /// </summary>
    public string DisplayTag => Kind == VersionKind.Commit && Tag.Length > 7 ? Tag[..7] : Tag;
}

internal sealed class Repo
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public long SiteId { get; set; }

    /// <summary>"owner/repo", or "group/subgroup/project" on GitLab.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Folder name inside Apps\&lt;filter path&gt;.</summary>
    public string Folder { get; set; } = string.Empty;

    public long? FilterId { get; set; }

    /// <summary>"Keep previous versions": a new download never deletes the files of earlier ones.</summary>
    public bool KeepPrevious { get; set; }

    /// <summary>
    /// With <see cref="KeepPrevious"/>: how many versions stay on disk, the
    /// current one included. 0 keeps all of them.
    /// </summary>
    public int KeepVersions { get; set; }

    /// <summary>
    /// "Ignore releases on refresh": Refresh (and the automatic check) leave
    /// its releases out — for a repository deleted from its site, or whose
    /// releases are not wanted checked. Only the releases: its full source
    /// code, when it downloads that, is still checked for new commits.
    /// </summary>
    public bool IgnoreOnRefresh { get; set; }

    /// <summary>
    /// "Download releases" for this repository alone (Edit): its release
    /// files are downloaded. The Files tab's setting, on unless unticked, does
    /// it for every repository; either one is enough (<see cref="SourceSync.ReleasesWanted"/>).
    /// </summary>
    public bool DownloadReleases { get; set; }

    /// <summary>
    /// "Show source code with releases" for this repository alone (Edit): its
    /// releases' source archives are offered with their files. Either this or
    /// the Files tab's setting is enough — and only while its releases are
    /// downloaded at all (<see cref="SourceSync.ShowSourceWanted"/>).
    /// </summary>
    public bool ShowSource { get; set; }

    /// <summary>
    /// "Favorite" (Edit), off until ticked: a star after the name in the list,
    /// and first with "Favorites on top".
    /// </summary>
    public bool Favorite { get; set; }

    /// <summary>
    /// "Ignore pre-releases": Latest is the newest stable release only, never
    /// a pre-release (not even when the repo has nothing else), and the
    /// right-click menu leaves pre-releases out.
    /// </summary>
    public bool IgnorePrereleases { get; set; }

    /// <summary>
    /// "Download the full source code with Git" for this repository alone (Edit).
    /// The Files tab's setting asks it for every repository; either one is enough.
    /// </summary>
    public bool FullSource { get; set; }

    /// <summary>
    /// "Ignore the source code on refresh" (Edit): out of the Files tab's setting for
    /// every repository — its source code is neither checked nor downloaded,
    /// its releases still are. Shown and used only while that setting is on;
    /// without it, <see cref="FullSource"/> alone decides.
    /// </summary>
    public bool IgnoreSource { get; set; }

    /// <summary>The clone in its Source folder after the last sync; null when there is none.</summary>
    public SourceState? Source { get; set; }

    /// <summary>Why the last source check or sync failed; empty when it worked. Apart from <see cref="Error"/>, the releases' own.</summary>
    public string SourceError { get; set; } = string.Empty;

    /// <summary>
    /// The commit the site's branch was at when Refresh last asked (it only
    /// asks; the download comes with Download/Update). Null before any check.
    /// </summary>
    public string? SourceLatest { get; set; }

    public VersionRef? Latest { get; set; }
    public VersionRef? Current { get; set; }

    /// <summary>Version pinned by the user on right-click. Null means "follow Latest".</summary>
    public VersionRef? Selected { get; set; }

    /// <summary>
    /// The newest release when <see cref="Selected"/> was chosen, or when the
    /// user last answered to stay on it: that one is not offered again, a
    /// newer one is (<see cref="VersionState.OffersNewer"/>). Null with no
    /// Selected version, or when no release was known then.
    /// </summary>
    public VersionRef? StayedOver { get; set; }

    /// <summary>Paths, relative to the exe, of the files saved for Current.</summary>
    public List<string> CurrentFiles { get; set; } = [];

    /// <summary>
    /// Every file of Current was gone from the disk when Refresh last looked
    /// (deleted by hand): the version is downloaded again, from the row's
    /// button and Update All, as the user asked. Found by Refresh and saved,
    /// so the list never looks at the disk for each row; a download clears it.
    /// </summary>
    public bool CurrentGone { get; set; }

    /// <summary>Why the last check failed; empty when it worked.</summary>
    public string Error { get; set; } = string.Empty;

    public DateTimeOffset? CheckedAt { get; set; }

    public string ShortName => RepoAddress.LastSegment(Path);
}

/// <summary>The commit a repository's Source clone is at: what the row shows when no release is downloaded.</summary>
/// <param name="Commit">Full hash.</param>
/// <param name="Date">The commit's date.</param>
/// <param name="Branch">The branch checked out ("main"), or empty.</param>
/// <param name="LeftOut">
/// Files of the project the clone does not have, one per line: their names
/// are not allowed on Windows (see <see cref="SourceSync.FitsWindows"/>).
/// </param>
/// <param name="Unpinned">
/// Submodules not as the project links them: at their newest commit, because
/// their site no longer has the linked one, or not there at all, because their
/// site does not give them out (private, or deleted): "path\tlinked
/// commit\tcommit it is at", the last empty for one not there; one per line.
/// </param>
internal sealed record SourceState(string Commit, DateTimeOffset? Date, string Branch, string LeftOut = "", string Unpinned = "")
{
    public string Short => Commit.Length > 7 ? Commit[..7] : Commit;

    public string[] LeftOutPaths => LeftOut.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary><see cref="Unpinned"/>, read: each submodule's path, the commit linked and the one it is at.</summary>
    public List<(string Path, string Linked, string At)> UnpinnedSubmodules =>
    [
        .. Unpinned.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\t'))
            .Where(parts => parts.Length == 3)
            .Select(parts => (parts[0], parts[1], parts[2]))
    ];

    /// <summary>As a version, for the Current column: a commit, so it carries the SOURCE tag.</summary>
    public VersionRef ToVersion() => new(Commit, Date, VersionKind.Commit);
}

/// <summary>
/// A version that was replaced while "Keep previous versions" was on, with the
/// files it left on disk (relative to the exe). The database lists them in the
/// order they were replaced, so the oldest can be deleted when only a number
/// of versions is kept.
/// </summary>
internal sealed record PreviousVersion(VersionRef Version, List<string> Files)
{
    /// <summary>
    /// The same build: tag and date. Not the kind — the same release with
    /// only its source picked is still that release.
    /// </summary>
    public bool SameBuild(VersionRef other) => Version.Tag == other.Tag && Version.Date == other.Date;
}

internal sealed class Release
{
    public string Tag { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public DateTimeOffset? Date { get; init; }
    public bool Prerelease { get; init; }
    public bool Draft { get; init; }
    public VersionKind Kind { get; init; }
    public string PageUrl { get; init; } = string.Empty;

    /// <summary>Only for <see cref="VersionKind.Commit"/>: the branch the commit is the head of.</summary>
    public string Branch { get; init; } = string.Empty;

    /// <summary>
    /// The files offered by default: a release's uploaded ones (none for a
    /// release with only its source), a commit's source zip.
    /// </summary>
    public List<ReleaseFile> Files { get; init; } = [];

    /// <summary>The source archives of this version (zip, then tar.gz), whether or not it has files of its own.</summary>
    public List<ReleaseFile> Sources { get; init; } = [];

    public VersionRef ToVersion() => new(Tag, Date, Kind);

    /// <summary>
    /// What the file picker lists. With "Show source code with releases" on,
    /// every source archive joins the uploaded files, as on the site's own
    /// release page; off, only the uploaded files — a release with nothing
    /// else offers nothing (see <see cref="OnlySource"/>).
    /// </summary>
    public List<ReleaseFile> Offered(bool showSource) => showSource && Sources.Count > 0
        ? [.. Files.Where(f => !f.IsSource), .. Sources]
        : Files;

    /// <summary>A release whose only files are its source archives: offered with "Show source code with releases" alone.</summary>
    public bool OnlySource => Kind == VersionKind.ReleaseSource && Files.Count == 0 && Sources.Count > 0;

    /// <summary>Said where a release with nothing to download would otherwise be.</summary>
    internal const string OnlySourceText =
        "This version has only its source code. Tick \"Show source code with releases\" in Settings > Files, "
        + "or in the repository's Edit window, to download it.";
}

/// <param name="Name">File name as the server reports it; never trusted as a path.</param>
/// <param name="Size">Bytes, or -1 when the API does not say.</param>
/// <param name="Url">Public download address.</param>
/// <param name="ApiUrl">GitHub only: the API address of the asset, which also works for private repos.</param>
/// <param name="IsSource">A source archive generated by the site, not a file uploaded to the release.</param>
internal sealed record ReleaseFile(string Name, long Size, string Url, string? ApiUrl = null, bool IsSource = false);
