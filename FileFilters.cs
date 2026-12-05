using System.Text.RegularExpressions;

namespace GitSync;

/// <summary>
/// "Ignored files" (Settings → Files): file names hidden when choosing what
/// to download, in the download window and in Update All, until "Show All
/// Files" is clicked there.
///
/// One pattern per line. * stands for any text and ? for any one character,
/// and a pattern is matched against the whole file name, ignoring case, as in
/// a file search: "*.tar.gz" hides every .tar.gz file, "*-linux-*" every file
/// with "-linux-" in its name.
/// </summary>
internal sealed class FileFilters
{
    private readonly Regex[] _patterns;

    internal FileFilters(IEnumerable<string> patterns) => _patterns = [.. patterns.Select(ToRegex)];

    internal static FileFilters None { get; } = new([]);

    internal int Count => _patterns.Length;

    /// <summary>The patterns of the Files tab's text: one per line, blank lines and spaces around them dropped, each once.</summary>
    internal static List<string> Parse(string? text) =>
    [
        .. (text ?? string.Empty)
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
    ];

    internal static FileFilters FromText(string? text) => new(Parse(text));

    /// <summary>The patterns saved in the Files tab, read again each time: a change there applies to the next window.</summary>
    internal static FileFilters Saved() => FromText(PreferenceStore.IgnoredFiles());

    internal bool Hides(string fileName) => _patterns.Any(pattern => pattern.IsMatch(fileName));

    /// <summary>Said in place of a list the filter box emptied.</summary>
    /// <param name="ignoredHidden">Ignored files are hidden too: Show All Files may find a match among them.</param>
    internal static string NoMatchText(FileSearch search, bool ignoredHidden) =>
        $"No files match \"{search.Text}\"."
        + (ignoredHidden ? "\nShow All Files also looks among the ignored files." : string.Empty);

    /// <summary>
    /// Not backtracking: a pattern of many stars against a long name cannot
    /// make matching take forever, whatever was typed in the Files tab or a filter box.
    /// </summary>
    internal static Regex ToRegex(string pattern) => new(
        "^" + Regex.Escape(pattern).Replace(@"\*", ".*", StringComparison.Ordinal).Replace(@"\?", ".", StringComparison.Ordinal) + "$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking | RegexOptions.Singleline);
}

/// <summary>
/// The "Filter files" box of Update All and Bulk Download: a search for that
/// window only, on top of the ignored files. Every word typed must match. A
/// plain word appears anywhere in the file name, as in the main window's
/// search box ("win x64" finds "app-1.0-windows-x64.zip"); a word with * or ?
/// is a pattern for the whole name, as in Settings → Files ("*.zip" lists
/// only names ending in .zip), so the user has one rule for patterns, as
/// asked. No words keeps every file.
/// </summary>
internal sealed class FileSearch
{
    private readonly string[] _plain;
    private readonly Regex[] _patterns;

    private FileSearch(string[] words)
    {
        Text = string.Join(' ', words);
        _plain = [.. words.Where(word => !IsPattern(word))];
        _patterns = [.. words.Where(IsPattern).Select(FileFilters.ToRegex)];
    }

    internal static FileSearch None { get; } = new([]);

    /// <summary>What was typed, its words one space apart.</summary>
    internal string Text { get; }

    internal bool IsEmpty => _plain.Length == 0 && _patterns.Length == 0;

    /// <summary>Built once per change of the box: the patterns are compiled here, not for each file.</summary>
    internal static FileSearch Parse(string? typed) => new(RepoSearch.Words(typed));

    internal bool Matches(string fileName) =>
        _plain.All(word => RepoSearch.Contains(fileName, word)) && _patterns.All(pattern => pattern.IsMatch(fileName));

    private static bool IsPattern(string word) => word.IndexOfAny(['*', '?']) >= 0;
}
