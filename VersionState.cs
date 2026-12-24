namespace GitSync;

internal enum RepoStatus
{
    /// <summary>Added but not checked yet.</summary>
    NeverChecked,

    /// <summary>Checked: the repo has no releases and no commits.</summary>
    NoReleases,

    UpToDate,

    /// <summary>Something was downloaded, and the target version is a different one.</summary>
    Update,

    /// <summary>Nothing downloaded yet.</summary>
    Download,

    /// <summary>
    /// Downloaded, but every file of that version was deleted from the disk,
    /// as Refresh found: downloaded again (the target version — a newer one
    /// if there is one), from the row's button and Update All.
    /// </summary>
    Redownload
}

/// <summary>Decides what a repo's button offers, and which repos Update All goes through.</summary>
internal static class VersionState
{
    /// <summary>
    /// The version the button downloads: the pinned one when there is a pin,
    /// unless a release newer than the user's choice is offered; otherwise Latest.
    /// </summary>
    internal static VersionRef? Target(Repo repo) => OffersNewer(repo) ? repo.Latest : repo.Selected ?? repo.Latest;

    /// <summary>
    /// The repo is on its Selected version, and a release came out since the
    /// user chose to stay there (user's request): 1.11 turned down for 1.10 is
    /// not offered again, 1.12 is, once, until it is turned down too. Not
    /// while the Selected version is still to be downloaded, or its files were
    /// deleted: that one comes first, as chosen.
    /// </summary>
    internal static bool OffersNewer(Repo repo) =>
        repo.Selected is { } selected && repo.Latest is { } latest
        && repo.Current is { } current && !repo.CurrentGone && SameVersion(current, selected)
        && NeedsUpdate(latest, current, pinned: false)
        && (repo.StayedOver is not { } turnedDown || NeedsUpdate(latest, turnedDown, pinned: false));

    /// <summary>What Ignore in Update All asks: whether to stay on the version on disk, for the first time or still.</summary>
    /// <param name="withSource">The repo downloads its full source code, which staying does not hold back.</param>
    internal static string StayQuestion(Repo repo, bool withSource)
    {
        string current = repo.Current?.DisplayTag ?? string.Empty;
        string offered = Target(repo)?.DisplayTag ?? string.Empty;
        string source = withSource ? " New source code is still offered." : string.Empty;

        return OffersNewer(repo)
            ? $"Still stay on {current}, the Selected version of \"{repo.Name}\"?\n\n"
              + $"Yes: {offered} is not offered again, only the next release.{source}\n\n"
              + "No: it is only skipped this time and stays ready to update."
            : $"Stay on {current} for \"{repo.Name}\"?\n\n"
              + $"Yes: {current} becomes the Selected version, and {offered} is not offered again, only the next release.{source} "
              + "Pick another version from the repository's right-click menu to change that.\n\n"
              + "No: it is only skipped this time and stays ready to update.";
    }

    /// <summary>The repos whose releases a refresh checks: all but those set to "Ignore releases on refresh".</summary>
    internal static List<Repo> ToRefresh(IEnumerable<Repo> repos) => [.. repos.Where(r => !r.IgnoreOnRefresh)];

    internal static RepoStatus StatusOf(Repo repo)
    {
        VersionRef? target = Target(repo);

        if (target is null)
        {
            return repo.CheckedAt is null ? RepoStatus.NeverChecked : RepoStatus.NoReleases;
        }

        if (repo.Current is null)
        {
            return RepoStatus.Download;
        }

        if (repo.CurrentGone)
        {
            return RepoStatus.Redownload;
        }

        return NeedsUpdate(target, repo.Current, pinned: repo.Selected is not null && !OffersNewer(repo))
            ? RepoStatus.Update
            : RepoStatus.UpToDate;
    }

    /// <summary>
    /// A pin means "this tag": any other tag on disk needs the download, older
    /// or newer. Following Latest means "newer": decided by release date, not
    /// by tag text, because tags like "nightly" never change while the release
    /// behind them does — and because "v10" sorts before "v9" as text.
    /// </summary>
    internal static bool NeedsUpdate(VersionRef target, VersionRef current, bool pinned)
    {
        if (pinned)
        {
            return !SameVersion(target, current);
        }

        if (target.Date is { } targetDate && current.Date is { } currentDate)
        {
            return targetDate > currentDate;
        }

        return !SameVersion(target, current);
    }

    /// <summary>Same tag (or same commit). A release and its own source archive are the same version.</summary>
    internal static bool SameVersion(VersionRef a, VersionRef b) =>
        string.Equals(a.Tag, b.Tag, StringComparison.Ordinal)
        && (a.Kind == VersionKind.Commit) == (b.Kind == VersionKind.Commit);

    /// <summary>
    /// A release to bring for a repo already downloaded once: a newer
    /// version, or the one whose files were deleted from the disk.
    /// </summary>
    internal static bool UpdateDue(RepoStatus status) => status is RepoStatus.Update or RepoStatus.Redownload;

    /// <summary>Repos Update All goes through: only those already downloaded once.</summary>
    internal static List<Repo> PendingUpdates(IEnumerable<Repo> repos) =>
        [.. repos.Where(r => UpdateDue(StatusOf(r)))];
}
