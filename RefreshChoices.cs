namespace GitSync;

/// <summary>What an item of the Refresh menu checks.</summary>
internal enum RefreshPart
{
    /// <summary>The releases of every repository, then the source code of those that download it.</summary>
    Everything,
    Releases,
    SourceCode
}

/// <param name="Text">The item's text, with "&amp;" doubled so a folder's name shows no shortcut.</param>
/// <param name="InFolder">Only the selected folder and the ones below it; otherwise every repository.</param>
/// <param name="Enabled">There is something for it to do.</param>
internal sealed record RefreshChoice(string Text, RefreshPart Part, bool InFolder, bool Enabled);

/// <summary>What each item would check, for the counts after its text.</summary>
/// <param name="All">Every repository.</param>
/// <param name="AllChecked">Of those, the ones not ignored on refresh.</param>
/// <param name="AllSource">Of those, the ones that download their full source code.</param>
internal sealed record RefreshCounts(int All, int AllChecked, int Folder, int FolderChecked, int AllSource, int FolderSource);

/// <summary>
/// The Refresh button's menu, worked out apart from the window so the tests
/// can check every case.
///
/// Without the full source code anywhere (neither the Files tab's setting
/// nor any repository's own), it is the releases only, as before: with a
/// folder selected, all or that folder; with "All", no menu at all — a click
/// checks everything. With it, the source code has its own items, and
/// "Refresh Everything" does both. Items for the folder only show when a
/// folder is selected: with "All" they would repeat the others.
/// </summary>
internal static class RefreshChoices
{
    /// <returns>The items in order, or null when a click checks every release straight away.</returns>
    internal static List<RefreshChoice>? Build(bool withSource, string? folderName, RefreshCounts counts)
    {
        if (!withSource && folderName is null)
        {
            return null;
        }

        string? folder = folderName?.Replace("&", "&&", StringComparison.Ordinal);
        var items = new List<RefreshChoice>();

        if (withSource)
        {
            items.Add(new RefreshChoice($"Refresh Everything ({Checked(counts.AllChecked, counts.All)})",
                RefreshPart.Everything, InFolder: false, counts.AllChecked + counts.AllSource > 0));
        }

        items.Add(new RefreshChoice($"Refresh Releases - All ({Checked(counts.AllChecked, counts.All)})",
            RefreshPart.Releases, InFolder: false, counts.AllChecked > 0));

        if (folder is not null)
        {
            items.Add(new RefreshChoice($"Refresh Releases - {folder} ({Checked(counts.FolderChecked, counts.Folder)})",
                RefreshPart.Releases, InFolder: true, counts.FolderChecked > 0));
        }

        if (withSource)
        {
            items.Add(new RefreshChoice($"Refresh Source Code - All ({Repositories(counts.AllSource)})",
                RefreshPart.SourceCode, InFolder: false, counts.AllSource > 0));

            if (folder is not null)
            {
                items.Add(new RefreshChoice($"Refresh Source Code - {folder} ({Repositories(counts.FolderSource)})",
                    RefreshPart.SourceCode, InFolder: true, counts.FolderSource > 0));
            }
        }

        return items;
    }

    /// <summary>
    /// The row menu's Refresh, for one repository, the way the button works
    /// with "All" selected (user's request): without its full source code,
    /// one item that checks its releases; with it, the three parts, for that
    /// repository alone. Releases ignored on refresh leave nothing for them to do.
    /// </summary>
    /// <param name="releasesChecked">Its releases are checked on refresh: no "Ignore releases on refresh".</param>
    /// <param name="withSource">It downloads its full source code (<see cref="SourceSync.Wanted(Repo, bool)"/>).</param>
    /// <returns>One item for a plain "Refresh", or the items of its submenu.</returns>
    internal static List<RefreshChoice> ForRepo(bool releasesChecked, bool withSource) => withSource
        ?
        [
            new RefreshChoice("Refresh Everything", RefreshPart.Everything, InFolder: false, Enabled: true),
            new RefreshChoice("Refresh Releases", RefreshPart.Releases, InFolder: false, releasesChecked),
            new RefreshChoice("Refresh Source Code", RefreshPart.SourceCode, InFolder: false, Enabled: true)
        ]
        : [new RefreshChoice("Refresh", RefreshPart.Releases, InFolder: false, releasesChecked)];

    /// <summary>The ignored ones named apart, so the numbers add up to what the status line says.</summary>
    private static string Checked(int checkedCount, int total) =>
        Repositories(checkedCount) + (total > checkedCount ? $", {total - checkedCount} ignored" : string.Empty);

    private static string Repositories(int count) => count == 1 ? "1 repository" : $"{count} repositories";
}
