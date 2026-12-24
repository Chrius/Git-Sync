namespace GitSync;

/// <summary>Order of the main list, chosen in the "Sort by" drop down.</summary>
internal enum RepoOrder
{
    Name,

    /// <summary>Repos ticked "Favorite" (Edit) first, then by name.</summary>
    FavoritesFirst,

    /// <summary>
    /// Repos with nothing downloaded yet first, then by name. A clone counts
    /// when no release files are to come (<see cref="SourceSync.Downloaded"/>).
    /// </summary>
    NotDownloadedFirst,

    /// <summary>
    /// Repos with something to update first, then by name: what Update All
    /// lists and the row's button updates (<see cref="SourceSync.HasUpdate"/>).
    /// </summary>
    UpdatesFirst,

    /// <summary>
    /// Repos pinned to a version other than Latest first, then by name. A pin
    /// on the Latest version itself changes nothing, so it is not singled out.
    /// </summary>
    SelectedFirst,

    /// <summary>
    /// Repos with "Ignore releases on refresh" or "Ignore the source code on refresh" ticked
    /// first, then by name. The second counts only while the Files tab's
    /// setting downloads every repository's source code: without it the box
    /// is hidden and changes nothing — the grey X goes by the same rule.
    /// </summary>
    IgnoredFirst,

    /// <summary>
    /// Repos with the red X first, then by name: the last check of their
    /// releases, or the last check or download of their source code, failed
    /// (<see cref="RowMark.Of"/>, so the order and the X never disagree).
    /// </summary>
    ErrorsFirst
}

internal static class RepoSorting
{
    /// <param name="settings">
    /// The Files tab's settings, as the main window reads them: whether
    /// releases and the full source code are downloaded decides what is
    /// left to download or update. Not needed for the order by name.
    /// </param>
    internal static List<Repo> Sort(IEnumerable<Repo> repos, RepoOrder order, DownloadSettings? settings = null)
    {
        DownloadSettings files = settings ?? new DownloadSettings(Releases: true, ShowSource: false, FullSource: false);

        // Within each group, by name without its leading article. The fixed
        // culture keeps the order the same on any machine. The full name, then
        // the id, break ties ("The Witcher" and "Witcher"), so rows never swap
        // places from one redraw to the next.
        return [.. repos
            .OrderBy(r => InFirstGroup(r, order, files) ? 0 : 1)
            .ThenBy(r => SortKey(r.Name), StringComparer.InvariantCultureIgnoreCase)
            .ThenBy(r => r.Name, StringComparer.InvariantCultureIgnoreCase)
            .ThenBy(r => r.Id)];
    }

    /// <summary>"An" before "A": otherwise "An ..." would be tried as "A" + "n ...".</summary>
    private static readonly string[] Articles = ["The", "An", "A"];

    /// <summary>
    /// The name as it is sorted: without a leading "The", "A" or "An", the way
    /// a library shelves "The Legend of Zelda" under L. The article must be a
    /// whole word ("Anachronox" and "Theme Hospital" keep their first letter),
    /// and a name that is nothing but the article stays as it is.
    /// </summary>
    internal static string SortKey(string name)
    {
        string trimmed = name.Trim();

        foreach (string article in Articles)
        {
            if (trimmed.Length > article.Length
                && trimmed.StartsWith(article, StringComparison.OrdinalIgnoreCase)
                && char.IsWhiteSpace(trimmed[article.Length]))
            {
                string rest = trimmed[article.Length..].TrimStart();
                return rest.Length > 0 ? rest : trimmed;
            }
        }

        return trimmed;
    }

    // The first two go by the row's own rules, not the bare version check:
    // that one put first, with no button to show for it, a version that is
    // only source code covered by an up-to-date clone (user's report).
    private static bool InFirstGroup(Repo repo, RepoOrder order, DownloadSettings settings) => order switch
    {
        RepoOrder.FavoritesFirst => repo.Favorite,
        RepoOrder.NotDownloadedFirst => !SourceSync.Downloaded(repo, settings),
        RepoOrder.UpdatesFirst => SourceSync.HasUpdate(repo, settings),
        RepoOrder.SelectedFirst => repo.Selected is { } selected
            && (repo.Latest is not { } latest || !VersionState.SameVersion(selected, latest)),
        RepoOrder.IgnoredFirst => repo.IgnoreOnRefresh || RowMark.SourceIgnored(repo, settings.FullSource),
        RepoOrder.ErrorsFirst => RowMark.Of(repo, settings.FullSource) == MarkKind.Failed,
        _ => false
    };

    /// <summary>The saved name of an order, or <see cref="RepoOrder.Name"/> for anything unknown.</summary>
    internal static RepoOrder Parse(string? text) =>
        Enum.TryParse(text, ignoreCase: true, out RepoOrder order) && Enum.IsDefined(order) ? order : RepoOrder.Name;
}
