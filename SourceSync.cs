using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GitSync;

/// <summary>How a source sync ended.</summary>
internal enum SourceOutcome
{
    Cloned,
    Updated,
    UpToDate,
    Failed,
    Cancelled
}

/// <param name="State">The clone afterwards; null when there is none (a first clone that failed).</param>
/// <param name="Error">Why it failed; empty otherwise.</param>
internal sealed record SourceResult(SourceOutcome Outcome, SourceState? State, string Error);

/// <summary>
/// "Download the full source code with Git": a repository cloned into a
/// "Source" folder inside its own folder, and updated with Git afterwards
/// instead of downloaded again. Refresh only asks the site whether there are
/// new commits (<see cref="CheckAndRecordAsync"/>); the clone and its updates
/// come with Download/Update and Update All, as the user asked. The release archives are a snapshot of one
/// tag without submodules; this is the project as it is, kept current.
///
/// Git itself does the work — the one installed on the computer, chosen over
/// a library, which would leave Git LFS files as pointers. Nothing is ever
/// forced: a clone the user changed is not updated over their changes, and a
/// "Source" folder that is not this repository's clone is left alone.
/// </summary>
internal static partial class SourceSync
{
    internal const string FolderName = "Source";

    /// <summary>A clone under way; renamed to <see cref="FolderName"/> only once it is whole.</summary>
    private const string PartName = "Source.part";

    /// <summary>
    /// Whether a repository's folder still holds its clone: the Source folder
    /// with Git's own .git in it. Files left there without it are no longer a
    /// clone Git can update.
    /// </summary>
    internal static bool CloneThere(string repoFolder) => Path.Exists(Path.Combine(repoFolder, FolderName, ".git"));

    internal const string NoGitToTick =
        "Git is not installed on this computer. Git-Sync uses it to download the full source code of the "
        + "repositories and keep it up to date.\n\nInstall it from https://git-scm.com, then tick this again.";

    internal const string NoGitAutomatic = "Source code not checked: Git is not installed on this computer.";

    /// <summary>
    /// Asked before a download that includes source code when Git is missing:
    /// repositories imported from a computer with Git can arrive ticked on one
    /// without it.
    /// </summary>
    /// <param name="checking">Refresh, which only checks for new commits; otherwise a download.</param>
    internal static string NoGitQuestion(int repos, bool checking = false) =>
        "Git is not installed on this computer, so the source code of "
        + (repos == 1 ? "1 repository" : $"{repos.ToString(CultureInfo.InvariantCulture)} repositories")
        + (checking
            ? " cannot be checked for new commits: Git-Sync uses Git for it (get it at https://git-scm.com).\n\n"
            : " cannot be downloaded: Git-Sync uses Git to clone and update it (get it at https://git-scm.com).\n\n")
        + "Continue with the releases only?";

    /// <summary>
    /// Whether a repository gets its full source: the Files tab's setting for
    /// all but those that ignore it ("Ignore source on refresh", which only
    /// that setting shows), or, without that setting, its own (Edit) — never
    /// one ignored on refresh, which is gone from its site or not wanted checked.
    /// </summary>
    internal static bool Wanted(Repo repo, bool everyRepo) =>
        !repo.IgnoreOnRefresh && (everyRepo ? !repo.IgnoreSource : repo.FullSource);

    internal static bool Wanted(Repo repo) => Wanted(repo, PreferenceStore.FullSource());

    /// <summary>The clone is behind the commit the site's branch was at when Refresh last asked.</summary>
    internal static bool Behind(Repo repo) =>
        repo.Source is { } source && repo.SourceLatest is { Length: > 0 } latest
        && !string.Equals(latest, source.Commit, StringComparison.OrdinalIgnoreCase);

    /// <summary>Source code to download for this repo: none cloned yet, or the clone is behind.</summary>
    internal static bool Pending(Repo repo, bool everyRepo) => Wanted(repo, everyRepo) && (repo.Source is null || Behind(repo));

    /// <summary>Only the source code is due: the release is as it should be, so there are no files to choose.</summary>
    internal static bool OnlySourceDue(Repo repo, bool everyRepo) =>
        VersionState.StatusOf(repo) is not (RepoStatus.Update or RepoStatus.Download) && Pending(repo, everyRepo);

    /// <summary>
    /// What Update All goes through: a newer release, as before, and the
    /// source code to bring for a repository already downloaded — the
    /// download of the source comes with the updates, not with Refresh.
    /// One never downloaded stays with its own Download button, as for its releases.
    /// </summary>
    internal static List<Repo> UpdateAllList(IEnumerable<Repo> repos, bool everyRepo) =>
        [.. repos.Where(r => VersionState.StatusOf(r) == RepoStatus.Update || (r.Current is not null && Pending(r, everyRepo)))];

    internal const string NoGitForSource =
        "Git is not installed on this computer, so the source code cannot be downloaded: Git-Sync uses Git to clone "
        + "and update it (get it at https://git-scm.com).";

    // ---------- finding Git ----------

    /// <summary>
    /// Read first: the git.exe to use, for a portable Git the PATH does not
    /// know; pointing it at nothing makes Git missing, which is how the "no
    /// Git" questions are tested on a computer that has it.
    /// </summary>
    internal const string GitVariable = "GIT_SYNC_GIT";

    /// <summary>
    /// git.exe on the PATH, or where Git for Windows installs itself (a program
    /// started some ways does not see a PATH changed since logon). Null when
    /// there is none. Looked up on every use: Git can be installed or removed
    /// while Git-Sync is open.
    /// </summary>
    internal static string? FindGit()
    {
        if (Environment.GetEnvironmentVariable(GitVariable) is { Length: > 0 } chosen)
        {
            return File.Exists(chosen) ? chosen : null;
        }

        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
        {
            try
            {
                string candidate = Path.Combine(folder.Trim().Trim('"'), "git.exe");

                if (folder.Trim().Length > 0 && File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
                // A PATH entry with characters a path cannot have: skipped.
            }
        }

        foreach (Environment.SpecialFolder root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            string candidate = Path.Combine(Environment.GetFolderPath(root), "Git", "cmd", "git.exe");

            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    // ---------- what is asked of Git ----------

    /// <summary>The address Git clones from: the project's page with ".git", the same on all three kinds of site.</summary>
    internal static string CloneUrl(Site site, string path) => ApiUrls.ProjectPage(site, path) + ".git";

    /// <summary>
    /// The environment Git runs with. Never a prompt: with no terminal to
    /// answer it, a request for a password would hang the sync for good.
    ///
    /// Long paths always (core.longpaths): without it Git for Windows stops at
    /// 260 characters, and a repository's folder plus a deep submodule passes
    /// that — a project failed at a submodule three levels down whose test
    /// files have names of over 100 characters, and inside .git\modules, where
    /// nested submodules keep their history. Set through the environment so
    /// every Git that one starts (each submodule's clone) has it too.
    ///
    /// Git still refuses a .git folder whose own path is longer than about 220
    /// characters ("'$GIT_DIR' too big"), long paths or not: only a shorter
    /// download folder helps then.
    ///
    /// The site's token goes as a header for that site only, through Git's
    /// environment settings (Git 2.31 and later): on the command line it would
    /// show in the list of processes, and in the clone's address it would be
    /// saved in its .git\config. A submodule on another site never sees it.
    /// </summary>
    internal static Dictionary<string, string> GitEnvironment(Site site)
    {
        var settings = new List<(string Key, string Value)> { ("core.longpaths", "true") };

        if (site.Token.Length > 0)
        {
            // GitHub takes the token as the password of "x-access-token",
            // GitLab of "oauth2"; Gitea and Forgejo take it as the user name
            // with "x-oauth-basic" for password.
            string pair = site.Type switch
            {
                ApiType.GitLab => "oauth2:" + site.Token,
                ApiType.Gitea => site.Token + ":x-oauth-basic",
                _ => "x-access-token:" + site.Token
            };

            settings.Add(($"http.{ApiUrls.WebRoot(site)}/.extraHeader",
                "Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(pair))));
        }

        settings.AddRange(SshToHttps(site));

        var variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["GCM_INTERACTIVE"] = "never",
            ["GIT_CONFIG_COUNT"] = settings.Count.ToString(CultureInfo.InvariantCulture)
        };

        for (int i = 0; i < settings.Count; i++)
        {
            variables[$"GIT_CONFIG_KEY_{i}"] = settings[i].Key;
            variables[$"GIT_CONFIG_VALUE_{i}"] = settings[i].Value;
        }

        return variables;
    }

    /// <summary>
    /// Submodules linked by an SSH address ("git@github.com:owner/repo.git")
    /// fetched over HTTPS instead, for the repository's own site and the three
    /// public ones: Git-Sync has no SSH key to offer, and Git would only fail
    /// there ("Permission denied (publickey)") — over HTTPS a public repository
    /// downloads, and a private one with the site's token, when it can see it.
    /// </summary>
    internal static List<(string Key, string Value)> SshToHttps(Site site)
    {
        var roots = new List<string> { "https://github.com", "https://gitlab.com", "https://codeberg.org" };
        string own = ApiUrls.WebRoot(site).TrimEnd('/');

        if (!roots.Contains(own, StringComparer.OrdinalIgnoreCase))
        {
            roots.Add(own);
        }

        var settings = new List<(string Key, string Value)>();

        foreach (string root in roots)
        {
            string host = new Uri(root).Host;
            settings.Add(($"url.{root}/.insteadOf", $"git@{host}:"));
            settings.Add(($"url.{root}/.insteadOf", $"ssh://git@{host}/"));
        }

        return settings;
    }

    /// <summary>
    /// Git's progress lines ("Receiving objects:  45% (450/1000), 1.2 MiB")
    /// as a fraction: receiving is most of a clone's time, the other phases
    /// are short and show as the bar's start and end.
    /// </summary>
    internal static double? Progress(string line)
    {
        Match match = ProgressLine().Match(line);

        if (!match.Success)
        {
            return null;
        }

        double percent = int.Parse(match.Groups["percent"].Value, CultureInfo.InvariantCulture) / 100.0;

        return match.Groups["phase"].Value switch
        {
            "Receiving objects" => 0.05 + (percent * 0.80),
            "Resolving deltas" => 0.85 + (percent * 0.05),
            "Updating files" or "Checking out files" => 0.90 + (percent * 0.10),
            _ => null
        };
    }

    [GeneratedRegex(@"(?<phase>Receiving objects|Resolving deltas|Updating files|Checking out files):\s+(?<percent>\d{1,3})%")]
    private static partial Regex ProgressLine();

    /// <summary>
    /// Whether an origin address is this repository's: compared without
    /// ".git", a final "/" or letter case — Git keeps whichever form the clone
    /// was made with.
    /// </summary>
    internal static bool SameRemote(string origin, string cloneUrl)
    {
        static string Plain(string address)
        {
            address = address.Trim().TrimEnd('/');
            return address.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? address[..^4] : address;
        }

        return string.Equals(Plain(origin), Plain(cloneUrl), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The last thing Git said: its error, without the progress lines before it.</summary>
    internal static string ErrorOf(string output)
    {
        List<string> lines = [.. output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && Progress(l) is null && !l.StartsWith("remote:", StringComparison.Ordinal))];

        string? fatal = lines.LastOrDefault(l => l.StartsWith("fatal:", StringComparison.Ordinal) || l.StartsWith("error:", StringComparison.Ordinal));
        string text = fatal ?? lines.LastOrDefault() ?? "Git failed without saying why.";
        return text.Length > 300 ? text[..300] + "…" : text;
    }

    // ---------- running Git ----------

    /// <param name="Output">Everything Git said, its errors and progress too: for the user.</param>
    /// <param name="Standard">Its standard output alone: for reading what it lists.</param>
    private sealed record GitRun(int Exit, string Output, string Standard = "");

    private static async Task<GitRun> RunAsync(
        string git, string workDir, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> variables,
        Action<double>? progress, CancellationToken cancel)
    {
        var start = new ProcessStartInfo(git)
        {
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach ((string name, string value) in variables)
        {
            start.Environment[name] = value;
        }

        using var process = new Process { StartInfo = start };

        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            return new GitRun(-1, "Could not start Git: " + error.Message);
        }

        var output = new StringBuilder();
        string standard = string.Empty;

        // Git writes its progress to stderr, each update ending in "\r":
        // read in pieces, not lines, or the bar would only move at the end.
        async Task ReadErrors()
        {
            char[] buffer = new char[1024];
            var line = new StringBuilder();
            int read;

            while ((read = await process.StandardError.ReadAsync(buffer, CancellationToken.None)) > 0)
            {
                for (int i = 0; i < read; i++)
                {
                    char c = buffer[i];

                    if (c is '\r' or '\n')
                    {
                        string text = line.ToString();
                        line.Clear();
                        lock (output)
                        {
                            output.AppendLine(text);
                        }

                        if (Progress(text) is { } fraction)
                        {
                            progress?.Invoke(fraction);
                        }
                    }
                    else
                    {
                        line.Append(c);
                    }
                }
            }

            lock (output)
            {
                output.Append(line);
            }
        }

        async Task ReadOutput()
        {
            string text = await process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            standard = text;
            lock (output)
            {
                output.AppendLine(text);
            }
        }

        Task reading = Task.WhenAll(ReadErrors(), ReadOutput());

        try
        {
            await process.WaitForExitAsync(cancel);
        }
        catch (OperationCanceledException)
        {
            // Stop, or the app closing: Git and whatever it started
            // (git-remote-https, git-lfs) go at once.
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // It had just finished.
            }

            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }

        await reading;
        return new GitRun(process.ExitCode, output.ToString(), standard);
    }

    // ---------- checking, without downloading ----------

    /// <summary>The commit in "git ls-remote" output: "&lt;hash&gt;\t&lt;ref&gt;" (40 characters, or 64 in SHA-256).</summary>
    internal static string? RemoteHead(string output)
    {
        foreach (string line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string hash = line.Split('\t')[0].Trim();

            if (hash.Length is 40 or 64 && hash.All(char.IsAsciiHexDigit))
            {
                return hash.ToLowerInvariant();
            }
        }

        return null;
    }

    /// <summary>
    /// What Refresh does for the source code: asks the site which commit the
    /// clone's branch (or, with no clone yet, the default one) is at — "git
    /// ls-remote", which downloads nothing. The user asked that Refresh only
    /// find out; the download comes with Download/Update and Update All.
    /// Saved for the row; a check that was stopped saves nothing.
    /// </summary>
    internal static async Task<(string? Head, string Error)> CheckAndRecordAsync(Site site, Repo repo, CancellationToken cancel)
    {
        (string? head, string error) = await CheckAsync(site, repo, cancel);
        RepoStore.SetSourceLatest(repo.Id, head, error);
        return (head, error);
    }

    private static async Task<(string? Head, string Error)> CheckAsync(Site site, Repo repo, CancellationToken cancel)
    {
        if (FindGit() is not { } git)
        {
            return (null, NoGitAutomatic);
        }

        string url = CloneUrl(site, repo.Path);
        Dictionary<string, string> variables = GitEnvironment(site);
        string branch = repo.Source?.Branch ?? string.Empty;

        foreach (string reference in branch.Length > 0 ? new[] { "refs/heads/" + branch, "HEAD" } : ["HEAD"])
        {
            GitRun run = await RunAsync(git, AppPaths.BaseDir, ["ls-remote", url, reference], variables, null, cancel);

            if (run.Exit != 0)
            {
                return (null, ErrorOf(run.Output));
            }

            // The clone's branch gone from the site: what its default branch is at, then.
            if (RemoteHead(run.Output) is { } head)
            {
                return (head, string.Empty);
            }
        }

        return (null, "The repository has no commits on the site.");
    }

    // ---------- clone or update ----------

    /// <summary>
    /// <see cref="SyncAsync"/> into the repo's own folder, with the outcome
    /// saved for its row: the commit the clone is at, and the error if any.
    /// A sync that was stopped saves nothing — the row keeps what it had.
    /// </summary>
    internal static async Task<SourceResult> SyncAndRecordAsync(
        Site site, Repo repo, IReadOnlyList<FilterFolder> filters, IProgress<double>? progress, CancellationToken cancel)
    {
        SourceResult result = await SyncAsync(site, repo, DownloadPaths.RepoFolder(repo, filters), progress, cancel);

        if (result.Outcome != SourceOutcome.Cancelled)
        {
            RepoStore.SetSource(repo.Id, result.State, result.Error);
        }

        return result;
    }

    /// <summary>
    /// Clones the repository into its Source folder, or updates the clone
    /// already there: fast-forward only, then the submodules. Reports a
    /// fraction for the row's bar while Git says how far it is.
    /// </summary>
    /// <param name="repoFolder">The repository's download folder.</param>
    internal static Task<SourceResult> SyncAsync(
        Site site, Repo repo, string repoFolder, IProgress<double>? progress, CancellationToken cancel) =>
        SyncFromAsync(CloneUrl(site, repo.Path), GitEnvironment(site), repoFolder, progress, cancel);

    /// <summary>
    /// <see cref="SyncAsync"/> from any address, with the environment given:
    /// the tests clone local repositories through it (file://), the same code
    /// as for a site, with nothing downloaded.
    /// </summary>
    internal static async Task<SourceResult> SyncFromAsync(
        string url, Dictionary<string, string> variables, string repoFolder, IProgress<double>? progress, CancellationToken cancel)
    {
        if (FindGit() is not { } git)
        {
            return new SourceResult(SourceOutcome.Failed, null, NoGitAutomatic);
        }

        string target = Path.Combine(repoFolder, FolderName);
        Action<double> report = fraction => progress?.Report(fraction);

        try
        {
            return Directory.Exists(target)
                ? await UpdateAsync(git, target, url, variables, report, cancel)
                : await CloneAsync(git, repoFolder, target, url, variables, report, cancel);
        }
        catch (OperationCanceledException)
        {
            return new SourceResult(SourceOutcome.Cancelled, await StateOfAsync(git, target), string.Empty);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new SourceResult(SourceOutcome.Failed, await StateOfAsync(git, target), error.Message);
        }
    }

    private static async Task<SourceResult> CloneAsync(
        string git, string repoFolder, string target, string url, Dictionary<string, string> variables,
        Action<double> report, CancellationToken cancel)
    {
        Directory.CreateDirectory(repoFolder);
        string part = Path.Combine(repoFolder, PartName);

        // Left by a clone that was cut off (the app closed mid-way): only
        // Git-Sync makes a folder of that name.
        DeleteTree(part);

        GitRun run;

        try
        {
            // The project with its whole history, as a normal clone; its
            // submodules after it, each with only the commit it uses.
            run = await RunAsync(git, repoFolder,
                ["clone", "--config", "core.longpaths=true", "--progress", "--", url, PartName],
                variables, report, cancel);

            // Everything downloaded, but a file named as Windows does not allow
            // stopped Git from writing any of the project: all of it but those.
            if (run.Exit != 0 && await LeaveOutUnfitAsync(git, part, "HEAD", variables, cancel))
            {
                run = await RunAsync(git, part, [.. Unprotected, "checkout", "--progress"], variables, report, cancel);
            }

            if (run.Exit == 0)
            {
                run = await SubmodulesAsync(git, part, variables, report, cancel);
            }
        }
        catch (OperationCanceledException)
        {
            DeleteTree(part);
            throw;
        }

        // Failed for something other than a submodule its site does not give
        // out (those are left empty, see OneByOneAsync): none, rather than
        // half of one.
        if (run.Exit != 0)
        {
            DeleteTree(part);
            return new SourceResult(SourceOutcome.Failed, null, ErrorOf(run.Output));
        }

        Directory.Move(part, target);
        await KeepLongPathsAsync(git, target, variables);
        return new SourceResult(SourceOutcome.Cloned, await StateOfAsync(git, target), string.Empty);
    }

    private static async Task<SourceResult> UpdateAsync(
        string git, string target, string url, Dictionary<string, string> variables,
        Action<double> report, CancellationToken cancel)
    {
        SourceState? before = await StateOfAsync(git, target);
        GitRun origin = await RunAsync(git, target, ["remote", "get-url", "origin"], variables, null, cancel);

        // A folder the user made, or a clone of something else: never Git-Sync's to change.
        if (origin.Exit != 0 || !SameRemote(origin.Output.Trim(), url))
        {
            return new SourceResult(SourceOutcome.Failed, null,
                $"The \"{FolderName}\" folder in this repository's folder is not its clone, so it was left as it is. "
                + "Move it away to download the source code.");
        }

        GitRun pull;

        if (LeavesOut(target))
        {
            // Files already left out: a plain pull, with Git's protection on,
            // drops them from the index without a word, and the clone then
            // shows them deleted. So the site's branch first, what to leave
            // out of it, then the merge without the protection.
            pull = await RunAsync(git, target, ["fetch", "--progress"], variables, report, cancel);

            if (pull.Exit == 0)
            {
                await LeaveOutUnfitAsync(git, target, "@{u}", variables, cancel);
                pull = await RunAsync(git, target, [.. Unprotected, "merge", "--ff-only", "--progress", "@{u}"], variables, report, cancel);
            }
        }
        else
        {
            pull = await RunAsync(git, target, ["pull", "--ff-only", "--progress"], variables, report, cancel);

            // A newer commit brings a file named as Windows does not allow, and
            // Git refuses the whole update for it, changing nothing. Only when
            // the site's branch did move: after a fetch that failed, the branch
            // as last fetched is where the clone already is, and the fetch's
            // error is the one to show.
            if (pull.Exit != 0 && await BehindUpstreamAsync(git, target, variables)
                && await LeaveOutUnfitAsync(git, target, "@{u}", variables, cancel))
            {
                pull = await RunAsync(git, target, [.. Unprotected, "merge", "--ff-only", "--progress", "@{u}"], variables, report, cancel);
            }
        }

        if (pull.Exit != 0)
        {
            // Changes of the user's in the clone, or a history rewritten on
            // the site: never overwritten.
            return new SourceResult(SourceOutcome.Failed, before, ErrorOf(pull.Output));
        }

        GitRun submodules = await SubmodulesAsync(git, target, variables, report, cancel, before);
        await KeepLongPathsAsync(git, target, variables);
        SourceState? after = await StateOfAsync(git, target);

        if (submodules.Exit != 0)
        {
            return new SourceResult(SourceOutcome.Failed, after, ErrorOf(submodules.Output));
        }

        return new SourceResult(
            after?.Commit == before?.Commit ? SourceOutcome.UpToDate : SourceOutcome.Updated, after, string.Empty);
    }

    // ---------- names Windows does not allow ----------

    /// <summary>
    /// Git's protection of Windows paths, off for one checkout or merge: with it
    /// on, a single such name in the project makes Git refuse all of it — not
    /// even the index can hold the name. Only ever after <see cref="LeaveOutUnfitAsync"/>
    /// has kept every name it would refuse off the disk, so nothing it guards
    /// against is written; the user's own Git in the clone keeps it on.
    /// </summary>
    private static readonly string[] Unprotected = ["-c", "core.protectNTFS=false"];

    /// <summary>
    /// Whether Windows can hold a path of the project, judged as Git for Windows
    /// does (core.protectNTFS): no &lt;&gt;:"|?*\ or control characters, no name
    /// ending in a dot or a space, no device name (CON, AUX, NUL, COM1, LPT1…,
    /// with an extension too: "aux.h"), and no 8.3 short name ("GIT~1"), which
    /// Windows can take for another file — for ".git", Git's own settings.
    ///
    /// One kind is beyond leaving out: a path that starts like a drive ("b:c.txt"
    /// at the top of the project), which Git refuses into the index even with
    /// its protection off. Such a clone still fails, with Git's "invalid path".
    /// </summary>
    internal static bool FitsWindows(string path) => path.Split('/').All(FitsWindowsName);

    private static bool FitsWindowsName(string name)
    {
        if (name.Length == 0)
        {
            return true;
        }

        if (name.Any(c => c < ' ' || c is '<' or '>' or ':' or '"' or '|' or '?' or '*' or '\\')
            || name.EndsWith('.') || name.EndsWith(' '))
        {
            return false;
        }

        string device = name.Split('.')[0].TrimEnd(' ');
        return !DeviceName().IsMatch(device) && !ShortName().IsMatch(name);
    }

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceName();

    [GeneratedRegex(@"^[^~.]{1,6}~[0-9]+(\.[^.]*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex ShortName();

    /// <summary>
    /// A line of the sparse-checkout file that leaves one path out. The file is
    /// read as .gitignore patterns: * ? [ and \ are escaped to stand for
    /// themselves, as are spaces at the end, which Git would drop; a control
    /// character cannot be written on a line, so any character stands there.
    /// </summary>
    internal static string LeftOutPattern(string path)
    {
        var pattern = new StringBuilder("!/");
        int end = path.TrimEnd(' ').Length;

        for (int i = 0; i < path.Length; i++)
        {
            char c = path[i];

            if (c < ' ')
            {
                pattern.Append('?');
                continue;
            }

            if (c is '\\' or '*' or '?' or '[' || (c == ' ' && i >= end))
            {
                pattern.Append('\\');
            }

            pattern.Append(c);
        }

        return pattern.ToString();
    }

    /// <summary>
    /// The first line of the sparse-checkout file Git-Sync writes: a comment to
    /// Git, and how a clone that leaves files out is told from one the user
    /// made sparse themselves, which is updated as any other.
    /// </summary>
    internal const string SparseMark = "# Git-Sync: files whose names Windows does not allow are left out";

    /// <summary>The sparse-checkout file: every file of the project but those.</summary>
    internal static string SparseFile(IEnumerable<string> leftOut) =>
        string.Join('\n', leftOut.Select(LeftOutPattern).Prepend("/*").Prepend(SparseMark)) + "\n";

    private static string SparseFilePath(string clone) => Path.Combine(clone, ".git", "info", "sparse-checkout");

    /// <summary>The clone leaves files out: Git-Sync's own sparse-checkout file is there.</summary>
    private static bool LeavesOut(string clone)
    {
        try
        {
            using var reader = new StreamReader(SparseFilePath(clone));
            return reader.ReadLine() == SparseMark;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The files of a commit's tree whose names Windows does not allow.</summary>
    internal static List<string> UnfitPaths(string lsTreeOutput) =>
        [.. lsTreeOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(p => !FitsWindows(p))];

    /// <summary>
    /// When the commit has files Windows cannot hold, leaves them out of the
    /// clone (sparse checkout, which Git keeps for every later checkout and
    /// update) and answers true: the checkout or merge can then go ahead
    /// without them. False when it has none — whatever failed, failed for
    /// another reason — or when there is no such commit to read.
    /// </summary>
    private static async Task<bool> LeaveOutUnfitAsync(
        string git, string clone, string revision, Dictionary<string, string> variables, CancellationToken cancel)
    {
        string gitFolder = Path.Combine(clone, ".git");

        if (!Directory.Exists(gitFolder))
        {
            return false;
        }

        GitRun tree = await RunAsync(git, clone, ["ls-tree", "-r", "-z", "--name-only", "--full-tree", revision], variables, null, cancel);
        List<string> unfit = tree.Exit == 0 ? UnfitPaths(tree.Standard) : [];

        if (unfit.Count == 0)
        {
            return false;
        }

        await RunAsync(git, clone, ["config", "core.sparseCheckout", "true"], variables, null, cancel);
        await RunAsync(git, clone, ["config", "core.sparseCheckoutCone", "false"], variables, null, cancel);
        Directory.CreateDirectory(Path.Combine(gitFolder, "info"));
        await File.WriteAllTextAsync(SparseFilePath(clone), SparseFile(unfit), new UTF8Encoding(false), cancel);
        return true;
    }

    /// <summary>The clone's branch is behind the one fetched from the site.</summary>
    private static async Task<bool> BehindUpstreamAsync(string git, string clone, Dictionary<string, string> variables)
    {
        GitRun heads = await RunAsync(git, clone, ["rev-parse", "HEAD", "@{u}"], variables, null, CancellationToken.None);
        string[] lines = heads.Standard.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        return heads.Exit == 0 && lines.Length == 2 && lines[0] != lines[1];
    }

    /// <summary>
    /// The files the clone leaves out because Windows does not allow their
    /// names: the ones sparse checkout keeps off the disk. Asked only of a
    /// clone that has a sparse-checkout file, so no other pays for it.
    /// </summary>
    private static async Task<string> LeftOutAsync(string git, string clone)
    {
        if (!File.Exists(SparseFilePath(clone)))
        {
            return string.Empty;
        }

        GitRun files = await RunAsync(git, clone, ["ls-files", "-z", "-t"], new Dictionary<string, string>(), null, CancellationToken.None);

        return files.Exit != 0 ? string.Empty : string.Join('\n', files.Standard
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(entry => entry.StartsWith("S ", StringComparison.Ordinal))
            .Select(entry => entry[2..])
            .Where(path => !FitsWindows(path)));
    }

    /// <summary>
    /// The submodules, nested ones too, each with only the commit the project
    /// uses and no history ("shallow"): the user's choice over a shared cache
    /// of them. The same library in several projects is still downloaded for
    /// each, but as one commit, not its whole history — which is most of the
    /// size. The project's own history stays whole.
    ///
    /// Four at a time: the server builds a new pack for every shallow request
    /// (a full clone is served from packs it already has), and Git first takes
    /// the branch tip, then the pinned commit when it is another. On a project
    /// with 38 submodules, one at a time took 3:25, four at a time 2:32 — for
    /// 237 MB of Git data against 810 MB with the whole histories (67 s).
    /// Without the files ("--filter=blob:none") it was slower still, and every
    /// submodule would then need the server to read its own files later.
    ///
    /// When that fails, the submodules go one at a time (<see cref="OneByOneAsync"/>):
    /// Git stops at the first that fails, and those after it are left without
    /// their commit, though nothing is wrong with them.
    /// </summary>
    /// <param name="before">The clone as the last sync left it: its submodules found gone are not tried again.</param>
    private static Task<GitRun> SubmodulesAsync(
        string git, string folder, Dictionary<string, string> variables, Action<double> report, CancellationToken cancel,
        SourceState? before = null) =>
        SubmodulesAsync(git, folder, string.Empty,
            (before?.UnpinnedSubmodules ?? []).Select(s => $"{s.Path}\t{s.Linked}").ToHashSet(StringComparer.Ordinal),
            variables, report, cancel);

    /// <param name="prefix">The folder's path inside the clone, with a final "/" ("" for the clone itself).</param>
    /// <param name="gone">
    /// "path\tlinked commit" of the submodules the last sync found gone from
    /// their site (<see cref="SourceState.Unpinned"/>). While the project still
    /// links the same commit, they are not tried again: the try fails the same
    /// way, slowly, and a shallow fetch makes their whole repository shallow
    /// again, which then has to be downloaded whole once more — a sync with
    /// nothing new took a minute that way.
    /// </param>
    private static async Task<GitRun> SubmodulesAsync(
        string git, string folder, string prefix, IReadOnlySet<string> gone, Dictionary<string, string> variables,
        Action<double> report, CancellationToken cancel)
    {
        GitRun index = await RunAsync(git, folder, ["ls-files", "-z", "--stage"], variables, null, cancel);
        List<(string Path, string Commit)> links = Gitlinks(index.Standard);
        bool Gone((string Path, string Commit) link) => gone.Contains($"{prefix}{link.Path}\t{link.Commit}");

        if (links.Count == 0)
        {
            return index.Exit == 0 ? new GitRun(0, string.Empty) : index;
        }

        // A submodule's address as the project's .gitmodules gives it now: Git
        // keeps the one it had when it first downloaded it, so a repository
        // the project moved (or one made public again) would never be reached.
        await RunAsync(git, folder, ["submodule", "sync", "--recursive", "--quiet"], variables, null, cancel);

        List<string> others = [.. links.Where(link => !Gone(link)).Select(link => link.Path)];

        if (others.Count > 0)
        {
            string[] only = others.Count == links.Count ? [] : ["--", .. others];
            GitRun shallow = await RunAsync(git, folder,
                ["submodule", "update", "--init", "--recursive", "--depth", "1", "--jobs", "4", "--progress", .. only], variables, report, cancel);

            if (shallow.Exit != 0)
            {
                return await OneByOneAsync(git, folder, prefix, links, gone, variables, report, cancel);
            }
        }

        foreach ((string path, _) in links.Where(Gone))
        {
            GitRun run = await GoneAsync(git, folder, path, variables, report, cancel);

            if (run.Exit != 0)
            {
                // Still not given out: left empty, as before (see OneByOneAsync).
                if (!IsRepository(SubmoduleFolder(folder, path)))
                {
                    continue;
                }

                return run;
            }

            GitRun nested = await SubmodulesAsync(git, SubmoduleFolder(folder, path), $"{prefix}{path}/", gone, variables, report, cancel);

            if (nested.Exit != 0)
            {
                return nested;
            }
        }

        return new GitRun(0, string.Empty);
    }

    private static string SubmoduleFolder(string folder, string path) => Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// A submodule the last sync found gone, its linked commit unchanged: one
    /// there (at its newest commit) gets its whole repository again and its
    /// newest commit. One not there — its site did not give it out — is tried
    /// once more, shallow and then whole, in case it is given out now.
    /// </summary>
    private static async Task<GitRun> GoneAsync(
        string git, string folder, string path, Dictionary<string, string> variables, Action<double> report, CancellationToken cancel)
    {
        string submodule = SubmoduleFolder(folder, path);

        if (!IsRepository(submodule))
        {
            GitRun shallow = await RunAsync(git, folder, ["submodule", "update", "--init", "--depth", "1", "--progress", "--", path], variables, report, cancel);

            if (shallow.Exit == 0 || !IsRepository(submodule))
            {
                return shallow;
            }

            // There now, but without the linked commit: the whole repository, then its newest.
            await WholeAsync(git, submodule, variables, report, cancel);
            GitRun whole = await RunAsync(git, folder, ["submodule", "update", "--init", "--progress", "--", path], variables, report, cancel);
            return whole.Exit == 0 ? whole : await NewestAsync(git, folder, submodule, path, variables, cancel);
        }

        await WholeAsync(git, submodule, variables, report, cancel);
        return await NewestAsync(git, folder, submodule, path, variables, cancel);
    }

    /// <summary>
    /// The submodules of one repository, one at a time, each with its own
    /// submodules after it. One whose commit cannot be had shallow gets its
    /// whole linked repository, as the user asked: every branch and tag with
    /// their history. That is enough when the server gives out only what its
    /// branches and tags reach ("Direct fetching of that commit failed";
    /// GitHub, GitLab and Codeberg give out any commit they still have).
    ///
    /// When even the whole repository lacks the commit — deleted from its
    /// site, by a branch removed or history rewritten — it gets the newest
    /// commit of the branch .gitmodules names, or of the site's default one,
    /// rather than the whole project failing for it; the row then says so
    /// (<see cref="SourceState.Unpinned"/>). One its site does not give out at
    /// all (private, or deleted) is left empty, and said the same way.
    /// </summary>
    private static async Task<GitRun> OneByOneAsync(
        string git, string folder, string prefix, List<(string Path, string Commit)> links, IReadOnlySet<string> gone,
        Dictionary<string, string> variables, Action<double> report, CancellationToken cancel)
    {
        foreach ((string path, string commit) in links)
        {
            string submodule = SubmoduleFolder(folder, path);
            GitRun run;

            if (gone.Contains($"{prefix}{path}\t{commit}"))
            {
                run = await GoneAsync(git, folder, path, variables, report, cancel);
            }
            else
            {
                run = await RunAsync(git, folder, ["submodule", "update", "--init", "--depth", "1", "--progress", "--", path], variables, report, cancel);

                if (run.Exit != 0)
                {
                    await WholeAsync(git, submodule, variables, report, cancel);
                    run = await RunAsync(git, folder, ["submodule", "update", "--init", "--progress", "--", path], variables, report, cancel);

                    if (run.Exit != 0 && IsRepository(submodule))
                    {
                        GitRun newest = await NewestAsync(git, folder, submodule, path, variables, cancel);
                        run = newest.Exit == 0 ? newest : run;
                    }
                }
            }

            if (run.Exit != 0)
            {
                // Its site does not give it out at all — a private repository,
                // or one deleted: left empty rather than the whole project lost
                // for it; the row says so (Unpinned), and the next sync tries
                // it again. Failing with a clone there is something else, such
                // as changes of the user's in it: that stops the sync.
                if (!IsRepository(submodule))
                {
                    continue;
                }

                return run;
            }

            GitRun nested = await SubmodulesAsync(git, submodule, $"{prefix}{path}/", gone, variables, report, cancel);

            if (nested.Exit != 0)
            {
                return nested;
            }
        }

        return new GitRun(0, string.Empty);
    }

    /// <summary>The submodules in "git ls-files -z --stage" output: entries of mode 160000, with the commit each links.</summary>
    internal static List<(string Path, string Commit)> Gitlinks(string lsFilesOutput) =>
    [
        .. lsFilesOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(entry => entry.StartsWith("160000 ", StringComparison.Ordinal) && entry.Contains('\t'))
            .Select(entry => (Path: entry[(entry.IndexOf('\t') + 1)..], Commit: entry.Split(' ')[1]))
            .DistinctBy(link => link.Path, StringComparer.Ordinal)
    ];

    private static bool IsRepository(string folder) =>
        Directory.Exists(Path.Combine(folder, ".git")) || File.Exists(Path.Combine(folder, ".git"));

    /// <summary>
    /// A submodule cloned shallow, made its whole linked repository: every
    /// branch (Git cloned only the default one) and tag, with their history.
    /// Nothing to do when it was not cloned at all — the update without a
    /// depth that follows clones it whole.
    /// </summary>
    private static async Task WholeAsync(
        string git, string submodule, Dictionary<string, string> variables, Action<double> report, CancellationToken cancel)
    {
        if (!IsRepository(submodule))
        {
            return;
        }

        await RunAsync(git, submodule, ["config", "remote.origin.fetch", "+refs/heads/*:refs/remotes/origin/*"], variables, null, cancel);
        GitRun shallow = await RunAsync(git, submodule, ["rev-parse", "--is-shallow-repository"], variables, null, cancel);

        await RunAsync(git, submodule,
            shallow.Standard.Trim() == "true" ? ["fetch", "--tags", "--progress", "--unshallow", "origin"] : ["fetch", "--tags", "--progress", "origin"],
            variables, report, cancel);
    }

    /// <summary>
    /// A submodule whose commit its whole repository no longer has, put at the
    /// newest commit of the branch .gitmodules names for it, or else of the
    /// site's default branch. Never over the user's changes: a submodule
    /// already checked out is moved only when Git can do it without them.
    /// </summary>
    private static async Task<GitRun> NewestAsync(
        string git, string parent, string submodule, string path, Dictionary<string, string> variables, CancellationToken cancel)
    {
        string branch = string.Empty;
        GitRun paths = await RunAsync(git, parent, ["config", "-f", ".gitmodules", "--get-regexp", @"^submodule\..*\.path$"], variables, null, cancel);

        foreach (string line in paths.Standard.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            int space = line.IndexOf(' ');

            if (space > 0 && line[(space + 1)..] == path)
            {
                string key = line[..space];
                GitRun named = await RunAsync(git, parent, ["config", "-f", ".gitmodules", key[..^".path".Length] + ".branch"], variables, null, cancel);
                branch = named.Standard.Trim();
                break;
            }
        }

        // "." means the project's own branch name: not one to look for in the submodule.
        string target = string.Empty;

        if (branch.Length > 0 && branch != ".")
        {
            GitRun there = await RunAsync(git, submodule, ["rev-parse", "-q", "--verify", $"refs/remotes/origin/{branch}"], variables, null, cancel);
            target = there.Exit == 0 ? $"refs/remotes/origin/{branch}" : string.Empty;
        }

        if (target.Length == 0)
        {
            GitRun head = await RunAsync(git, submodule, ["rev-parse", "-q", "--verify", "refs/remotes/origin/HEAD"], variables, null, cancel);

            if (head.Exit != 0)
            {
                await RunAsync(git, submodule, ["remote", "set-head", "origin", "--auto"], variables, null, cancel);
            }

            target = "refs/remotes/origin/HEAD";
        }

        // Git clones a submodule without its files, then checks out the
        // commit; that failed, so there is no index yet, and only a forced
        // checkout writes the files of the commit it already points at.
        GitRun indexPath = await RunAsync(git, submodule, ["rev-parse", "--path-format=absolute", "--git-path", "index"], variables, null, cancel);
        bool checkedOut = indexPath.Exit == 0 && File.Exists(indexPath.Standard.Trim());

        return await RunAsync(git, submodule,
            checkedOut ? ["checkout", "-q", "--detach", target] : ["checkout", "-q", "-f", "--detach", target], variables, null, cancel);
    }

    /// <summary>
    /// Long paths written into the clone and every submodule's own settings:
    /// Git-Sync's runs have them through the environment, but the user's Git,
    /// or an editor's, working in the clone afterwards would otherwise stop at
    /// the same long names. Each submodule keeps its own settings, so each one
    /// is told. Best effort: the clone itself is already there.
    /// </summary>
    private static async Task KeepLongPathsAsync(string git, string clone, Dictionary<string, string> variables)
    {
        await RunAsync(git, clone, ["config", "core.longpaths", "true"], variables, null, CancellationToken.None);
        await RunAsync(git, clone, ["submodule", "foreach", "--recursive", "--quiet", "git config core.longpaths true"],
            variables, null, CancellationToken.None);
    }

    /// <summary>The commit, its date and the branch a clone is at; null when it is not a clone.</summary>
    private static async Task<SourceState?> StateOfAsync(string git, string folder)
    {
        if (!Directory.Exists(Path.Combine(folder, ".git")) && !File.Exists(Path.Combine(folder, ".git")))
        {
            return null;
        }

        var none = new Dictionary<string, string>();
        GitRun head = await RunAsync(git, folder, ["log", "-1", "--format=%H%x09%cI"], none, null, CancellationToken.None);
        GitRun branch = await RunAsync(git, folder, ["rev-parse", "--abbrev-ref", "HEAD"], none, null, CancellationToken.None);

        string[] parts = head.Output.Trim().Split('\t');

        if (head.Exit != 0 || parts.Length < 2)
        {
            return null;
        }

        DateTimeOffset? date = DateTimeOffset.TryParse(parts[1], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset when)
            ? when
            : null;
        string name = branch.Exit == 0 ? branch.Output.Trim() : string.Empty;

        return new SourceState(parts[0], date, name == "HEAD" ? string.Empty : name,
            await LeftOutAsync(git, folder), await UnpinnedAsync(git, folder));
    }

    /// <summary>
    /// The submodules not as the project links them — after a sync, those at
    /// their newest commit because their site no longer has the linked one
    /// (<see cref="NewestAsync"/>), and those not downloaded at all because
    /// their site does not give them out: "path, linked commit, commit it is
    /// at" (empty when not there), one per line. Asked only of a project with
    /// submodules.
    /// </summary>
    private static async Task<string> UnpinnedAsync(string git, string clone)
    {
        if (!File.Exists(Path.Combine(clone, ".gitmodules")))
        {
            return string.Empty;
        }

        var none = new Dictionary<string, string>();
        GitRun now = await RunAsync(git, clone, ["submodule", "status", "--recursive"], none, null, CancellationToken.None);

        if (now.Exit != 0 || !now.Standard.Split('\n').Any(line => line.StartsWith('+') || line.StartsWith('-')))
        {
            return string.Empty;
        }

        GitRun linked = await RunAsync(git, clone, ["submodule", "status", "--recursive", "--cached"], none, null, CancellationToken.None);
        return Unpinned(now.Standard, linked.Standard);
    }

    /// <summary>
    /// From "git submodule status" (the commit each is at) and the same with
    /// --cached (the commit the project links to): the ones marked "+" (at
    /// another commit) and "-" (not there), as "path\tlinked\tat" lines, "at"
    /// empty for those not there. Each line is a mark, the commit, the path,
    /// and a description in brackets when Git has one.
    /// </summary>
    internal static string Unpinned(string status, string cached)
    {
        static (char Mark, string Commit, string Path)? Parse(string line)
        {
            line = line.TrimEnd('\r');
            int space = line.Length < 3 ? -1 : line.IndexOf(' ', 1);

            if (space < 2)
            {
                return null;
            }

            string path = line[(space + 1)..];
            int description = path.LastIndexOf(" (", StringComparison.Ordinal);
            return (line[0], line[1..space], description > 0 && path.EndsWith(')') ? path[..description] : path);
        }

        Dictionary<string, string> linked = [];

        foreach (string line in cached.Split('\n'))
        {
            if (Parse(line) is { } entry)
            {
                linked[entry.Path] = entry.Commit;
            }
        }

        return string.Join('\n', status.Split('\n')
            .Select(Parse)
            .Where(entry => entry is { Mark: '+' or '-' })
            .Select(entry => $"{entry!.Value.Path}\t{linked.GetValueOrDefault(entry.Value.Path, entry.Value.Commit)}\t"
                + (entry.Value.Mark == '+' ? entry.Value.Commit : string.Empty)));
    }

    /// <summary>
    /// Deletes a folder Git made. Git marks the files of its object store
    /// read-only, and Directory.Delete refuses those: the mark goes first.
    /// </summary>
    internal static void DeleteTree(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        FolderTransfer.ClearReadOnly(folder);
        Directory.Delete(folder, recursive: true);
    }
}
