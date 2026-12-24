using System.Globalization;
using System.Text;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;

namespace GitSync;

/// <summary>
/// Test bench for the logic without UI. Returns a non-zero exit code when any
/// check fails, so a delivery can be held back on it.
/// </summary>
internal static class Tests
{
    private static int _failures;
    private static int _total;

    private static int Main(string[] args)
    {
        // "--clone github.com owner/repo <folder>": the app's own clone of one
        // repository's full source code, nothing else — to look into a report
        // about one repository (a submodule failing) without the window.
        if (args.Length == 4 && args[0] == "--clone")
        {
            return CloneOne(args[1], args[2], args[3]).GetAwaiter().GetResult();
        }

        PrepareCleanDatabase();

        Action[] tests =
        [
            TestAddressParsing,
            TestDroppedLinks,
            TestFolderSuggestion,
            TestSafeNames,
            TestDownloadFolder,
            TestFilesToDelete,
            TestCommit,
            TestFileKeys,
            TestGitHubParsing,
            TestGitLabParsing,
            TestGiteaParsing,
            TestLinkedFiles,
            TestPickLatest,
            TestSourceHead,
            TestApiUrls,
            TestTokenHosts,
            TestVersionState,
            TestDatabaseSeed,
            TestFileFilters,
            // Together: the second uses the folders the first leaves.
            () =>
            {
                TestFilters();
                TestRepoStore();
            },
            TestStayOnVersion,
            TestKeepPrevious,
            TestFolderMove,
            TestTreeFolderMove,
            TestOldFolder,
            TestVersionHistory,
            TestDownloadSequence,
            TestBulkDownload,
            TestRepoRemoval,
            TestFullSource,
            TestRemovalWithSource,
            TestFileCheckClones,
            TestLongPathClone,
            TestShallowSubmodules,
            TestGoneSubmoduleCommit,
            TestUnfitNames,
            TestLeftOutClone,
            TestLeftOutSubmodule,
            TestRewrittenHistory,
            TestDownloadQueue,
            TestAutoSourceUpdates,
            TestUpdateWalk,
            TestFileCheck,
            TestGoneFiles,
            TestDownloadRoot,
            TestRepoFolders,
            TestTakenFolders,
            TestSorting,
            TestListWindow,
            TestSearch,
            TestRateLimits,
            TestSiteDetection,
            TestConnector,
            TestAutoCheck,
            TestAppUpdate,
            TestDataTransfer
        ];

        // "--part 2/4": every fourth test from the second, so that copies of
        // this folder can run the whole bench side by side. Each copy has its
        // own database, and needs a temporary folder of its own (TEMP).
        int part = 1, parts = 1;

        if (Array.IndexOf(args, "--part") is var at and >= 0)
        {
            string[] of = args[at + 1].Split('/');
            (part, parts) = (int.Parse(of[0], CultureInfo.InvariantCulture), int.Parse(of[1], CultureInfo.InvariantCulture));
        }

        foreach (Action test in tests.Where((_, i) => i % parts == part - 1))
        {
            test();
        }

        if (args.Contains("--online"))
        {
            TestOnline().GetAwaiter().GetResult();
        }

        Console.WriteLine();
        Console.WriteLine(_failures == 0
            ? $"OK: {_total} checks."
            : $"FAILED: {_failures} of {_total} checks.");

        return _failures == 0 ? 0 : 1;
    }

    private static async Task<int> CloneOne(string host, string path, string folder)
    {
        ApiType type = host switch
        {
            "gitlab.com" => ApiType.GitLab,
            "codeberg.org" => ApiType.Gitea,
            _ => ApiType.GitHub
        };

        var site = new Site { Host = host, Type = type };
        var repo = new Repo { Name = path, Path = path };
        var progress = new Progress<double>(f => Console.Write($"\r  {f:P0}   "));
        var watch = Stopwatch.StartNew();

        SourceResult result = await SourceSync.SyncAsync(site, repo, folder, progress, CancellationToken.None);
        Console.WriteLine();
        Console.WriteLine($"{result.Outcome} in {watch.Elapsed:mm\\:ss}: {result.State?.Branch} @ {result.State?.Short}");

        if (result.Error.Length > 0)
        {
            Console.WriteLine("error: " + result.Error);
        }

        return result.Outcome is SourceOutcome.Cloned or SourceOutcome.Updated or SourceOutcome.UpToDate ? 0 : 1;
    }

    // ---------- infrastructure ----------

    private static void Section(string title) => Console.WriteLine("\n== " + title);

    private static void Check(string what, object? expected, object? actual)
    {
        _total++;

        if (Equals(expected, actual))
        {
            Console.WriteLine($"  ok   {what}");
            return;
        }

        _failures++;
        Console.WriteLine($"  FAIL {what}: expected <{expected}>, got <{actual}>");
    }

    private static void Require(string what, bool condition) => Check(what, true, condition);

    /// <summary>Every run starts from an empty database and an empty Apps, or the checks depend on order.</summary>
    private static void PrepareCleanDatabase()
    {
        // The pool keeps the connection open and the file would be locked for the delete.
        SqliteConnection.ClearAllPools();

        if (File.Exists(AppPaths.DatabaseFile))
        {
            File.Delete(AppPaths.DatabaseFile);
        }

        if (Directory.Exists(AppPaths.AppsDir))
        {
            Directory.Delete(AppPaths.AppsDir, recursive: true);
        }

        Database.Prepare();
        DownloadRoot.Reload();

        Console.WriteLine("Test database: " + AppPaths.DatabaseFile);
    }

    private static readonly List<Site> SampleSites =
    [
        new Site { Id = 1, Host = "github.com", Type = ApiType.GitHub },
        new Site { Id = 2, Host = "gitlab.com", Type = ApiType.GitLab },
        new Site { Id = 3, Host = "codeberg.org", Type = ApiType.Gitea },
        new Site { Id = 4, Host = "http://192.168.0.5:3000", Type = ApiType.Gitea }
    ];

    private static Site SiteOf(string host) => SampleSites.First(s => s.Host == host);

    // ---------- addresses ----------

    private static void TestAddressParsing()
    {
        Section("Repository addresses");

        void Expect(string text, string? host, string? path)
        {
            AddressMatch? match = RepoAddress.Parse(text, SampleSites);
            Check($"{text} -> site", host, match?.Site?.Host);
            Check($"{text} -> path", path, match?.Path);
        }

        Expect("https://github.com/someone/sample", "github.com", "someone/sample");
        Expect("https://github.com/someone/sample.git", "github.com", "someone/sample");
        Expect("https://www.github.com/someone/sample/releases/tag/v1.0", "github.com", "someone/sample");
        Expect("github.com/someone/sample/tree/main", "github.com", "someone/sample");
        Expect("git@github.com:someone/sample.git", "github.com", "someone/sample");
        Expect("  https://GitHub.com/someone/sample/  ", "github.com", "someone/sample");
        Expect("https://gitlab.com/group/sub/project/-/releases", "gitlab.com", "group/sub/project");
        Expect("https://gitlab.com/group/project", "gitlab.com", "group/project");
        Expect("https://codeberg.org/forgejo/forgejo/releases", "codeberg.org", "forgejo/forgejo");
        Expect("http://192.168.0.5:3000/me/tool/releases", "http://192.168.0.5:3000", "me/tool");

        AddressMatch? unknown = RepoAddress.Parse("https://example.org/a/b", SampleSites);
        Check("unknown host -> no site", null, unknown?.Site);
        Check("unknown host -> host kept", "example.org", unknown?.Host);
        Check("unknown host -> path", "a/b", unknown?.Path);
        Check("owner only -> nothing", null, RepoAddress.Parse("https://github.com/someone", SampleSites));

        Check("bare owner/repo is not an address", false, RepoAddress.LooksLikeAddress("someone/sample"));
        Check("host without scheme is an address", true, RepoAddress.LooksLikeAddress("github.com/someone/sample"));
        Check("scheme is an address", true, RepoAddress.LooksLikeAddress("https://x.org/a/b"));

        Check("normalize typed path", "someone/sample", RepoAddress.NormalizePath(" /someone/sample.git/ "));
        Check("valid GitHub path", true, RepoAddress.IsValidPath("someone/sample", ApiType.GitHub));
        Check("GitHub path with three parts", false, RepoAddress.IsValidPath("a/b/c", ApiType.GitHub));
        Check("GitLab nested path", true, RepoAddress.IsValidPath("a/b/c", ApiType.GitLab));
        Check("path with a space", false, RepoAddress.IsValidPath("a b/c", ApiType.GitHub));
        Check("path with one part", false, RepoAddress.IsValidPath("sample", ApiType.Gitea));

    }

    private static void TestDroppedLinks()
    {
        Section("Links dragged onto the window");

        Check("plain link", "https://github.com/someone/sample", RepoAddress.FirstLink("https://github.com/someone/sample"));
        Check("UTF-16 data ends in a null", "https://github.com/someone/sample", RepoAddress.FirstLink("https://github.com/someone/sample\0"));
        Check("Firefox: address then title", "https://codeberg.org/forgejo/forgejo",
            RepoAddress.FirstLink("https://codeberg.org/forgejo/forgejo\nForgejo: beyond coding"));
        Check("desktop shortcut", "https://gitlab.com/gitlab-org/cli",
            RepoAddress.FirstLink("[InternetShortcut]\r\nURL=https://gitlab.com/gitlab-org/cli\r\n"));
        Check("spaces and blank lines around it", "https://github.com/a/b", RepoAddress.FirstLink("  \r\n  https://github.com/a/b  \r\n"));
        Check("link without a scheme", "github.com/a/b/releases", RepoAddress.FirstLink("github.com/a/b/releases"));
        Check("a sentence is not a link", null, RepoAddress.FirstLink("see https://github.com/a/b for details"));
        Check("plain words", null, RepoAddress.FirstLink("Sample Project"));
        Check("nothing", null, RepoAddress.FirstLink(""));

        // What the drop handler does with it: site, path and the folder the window starts with.
        AddressMatch? match = RepoAddress.Parse(
            RepoAddress.FirstLink("https://github.com/someone/sample/releases/tag/sample-agents-6.9.0\0")!, SampleSites);
        Check("dropped release page -> site", "github.com", match?.Site?.Host);
        Check("dropped release page -> path", "someone/sample", match?.Path);
        Check("folder before a name is typed", "sample", RepoAddress.SuggestFolder("", match?.Path ?? ""));
    }

    private static void TestFolderSuggestion()
    {
        Section("Folder suggestion");

        Check("name + repo", "Sample Project - sample",
            RepoAddress.SuggestFolder("Sample Project", "someone/sample"));
        Check("no name yet", "sample", RepoAddress.SuggestFolder("  ", "someone/sample"));
        Check("no repo yet", "Sample Project", RepoAddress.SuggestFolder("Sample Project", ""));
        Check("GitLab nested", "My Tool - project", RepoAddress.SuggestFolder("My Tool", "group/sub/project"));

        // The name is free text; the folder must be a valid Windows name.
        Check("colon left out", "Zelda 2 The Adventure of Link - z2rs",
            RepoAddress.SuggestFolder("Zelda 2: The Adventure of Link", "someone/z2rs"));
        Check("every invalid character left out", "What Why ACDC - x",
            RepoAddress.SuggestFolder("What? Why* <AC|DC>", "o/x"));
        Check("slash does not make a subfolder", "ACDC - x", RepoAddress.SuggestFolder("AC/DC", "o/x"));
        Check("space left behind is merged", "A B - x", RepoAddress.SuggestFolder("A : B", "o/x"));
        Check("trailing dots of the name kept inside", "Wait... - x", RepoAddress.SuggestFolder("Wait...", "o/x"));
        Check("trailing dots cut at the very end", "Wait", RepoAddress.SuggestFolder("Wait...", ""));
        Check("name of only invalid characters", "x", RepoAddress.SuggestFolder("<>:", "o/x"));
        Check("repo ending in a dot", "Name - repo", RepoAddress.SuggestFolder("Name", "o/repo."));
        Require("every suggestion is a valid folder name",
            new[] { "Zelda 2: The Adventure of Link", "What? Why*", "A : B", "Wait...", "\"Quoted\"", "Tab\there" }
                .All(n => DownloadPaths.IsValidName(RepoAddress.SuggestFolder(n, "o/x"))));

        Check("typing: invalid characters dropped", "Zelda 2 The", DownloadPaths.RemoveInvalidChars("Zelda 2: The"));
        Check("typing: a space at the end survives", "Zelda ", DownloadPaths.RemoveInvalidChars("Zelda "));
        Check("typing: nothing to drop", "Plain - name", DownloadPaths.RemoveInvalidChars("Plain - name"));
    }

    // ---------- paths ----------

    private static void TestSafeNames()
    {
        Section("Safe names");

        Check("plain", "Games", DownloadPaths.SafeName("Games"));
        Check("invalid char", "a_b", DownloadPaths.SafeName("a:b"));
        Check("slash cannot make a path", "a_b", DownloadPaths.SafeName("a/b"));
        Check("trailing dot", "Games", DownloadPaths.SafeName("Games."));
        Check("dot dot", "_", DownloadPaths.SafeName(".."));
        Check("reserved", "_CON", DownloadPaths.SafeName("CON"));
        Check("reserved with extension", "_con.txt", DownloadPaths.SafeName("con.txt"));
        Check("server name with ..\\", "x.exe", DownloadPaths.SafeFileName(@"..\..\x.exe"));
        Check("server name with ../", "evil.exe", DownloadPaths.SafeFileName("../evil.exe"));
        Check("server name with folders", "file.zip", DownloadPaths.SafeFileName("dir/sub/file.zip"));
        Check("valid name", true, DownloadPaths.IsValidName("NES"));
        Check("name with slash is invalid", false, DownloadPaths.IsValidName("A/B"));
        Check("name with trailing space is trimmed", true, DownloadPaths.IsValidName("NES "));
        Check("source file name", "sample-source.zip", DownloadPaths.SourceFileName("someone/sample"));

        // Every saved file gets its version at the end of the name.
        Check("label", "eglantine-windows-x86_64 (build-212).zip",
            DownloadPaths.LabeledName("eglantine-windows-x86_64.zip", "build-212"));
        Check("label on a source zip", "sample-source (sample-agents-6.9.0).zip",
            DownloadPaths.LabeledName(DownloadPaths.SourceFileName("someone/sample"), "sample-agents-6.9.0"));
        Check("label before a double extension", "app (v1.2).tar.gz", DownloadPaths.LabeledName("app.tar.gz", "v1.2"));
        Check("label on a name without extension", "README (v1)", DownloadPaths.LabeledName("README", "v1"));
        Check("label with a slash in the tag", "app (release_1.0).zip", DownloadPaths.LabeledName("app.zip", "release/1.0"));
        Check("label on a hash-only build", "eglantine-3f9c2ab-windows (build-213).zip",
            DownloadPaths.LabeledName("eglantine-3f9c2ab-windows.zip", "build-213"));
        Check("label not added twice", "app (v1).zip", DownloadPaths.LabeledName("app (v1).zip", "v1"));
        Check("no tag, no label", "app.zip", DownloadPaths.LabeledName("app.zip", " "));
        Check("name that is only an extension", "(v1).env", DownloadPaths.LabeledName(".env", "v1"));
    }

    private static readonly List<FilterFolder> SampleTree =
    [
        new FilterFolder { Id = 1, ParentId = null, Name = "Games", SortOrder = 0 },
        new FilterFolder { Id = 2, ParentId = 1, Name = "Nintendo", SortOrder = 0 },
        new FilterFolder { Id = 3, ParentId = 2, Name = "NES", SortOrder = 0 },
        new FilterFolder { Id = 4, ParentId = 2, Name = "SNES", SortOrder = 1 },
        new FilterFolder { Id = 5, ParentId = 1, Name = "Sony", SortOrder = 1 },
        new FilterFolder { Id = 6, ParentId = null, Name = "Emulators", SortOrder = 1 }
    ];

    private static void TestDownloadFolder()
    {
        Section("Download folder");

        var repo = new Repo { Folder = "Sample Project - sample", FilterId = 3 };
        Check("full filter path + folder",
            Path.Combine(AppPaths.AppsDir, "Games", "Nintendo", "NES", "Sample Project - sample"),
            DownloadPaths.RepoFolder(repo, SampleTree));

        repo.FilterId = null;
        Check("no filter", Path.Combine(AppPaths.AppsDir, "Sample Project - sample"),
            DownloadPaths.RepoFolder(repo, SampleTree));

        repo.FilterId = 6;
        repo.Folder = "..";
        Check("folder cannot climb out", Path.Combine(AppPaths.AppsDir, "Emulators", "_"),
            DownloadPaths.RepoFolder(repo, SampleTree));

        Check("relative path", @"Apps\Games\x.zip",
            DownloadPaths.ToRelative(Path.Combine(AppPaths.AppsDir, "Games", "x.zip")));
        Check("inside Apps", true, DownloadPaths.IsInsideDownloads(DownloadPaths.ToAbsolute(@"Apps\Games\x.zip")));
        Check("next to the exe is outside Apps", false, DownloadPaths.IsInsideDownloads(DownloadPaths.ToAbsolute("Git-Sync.db")));
        Check("climbing out of Apps", false, DownloadPaths.IsInsideDownloads(DownloadPaths.ToAbsolute(@"Apps\..\Git-Sync.db")));
        Check("above the exe", false, DownloadPaths.IsInsideDownloads(DownloadPaths.ToAbsolute(@"..\outside.txt")));
        Check("Apps itself", false, DownloadPaths.IsInsideDownloads(AppPaths.AppsDir));
    }

    private static void TestFilesToDelete()
    {
        Section("Files replaced by a new version");

        List<string> delete = DownloadPaths.FilesToDelete(
            [@"Apps\A\app-1.zip", @"Apps\A\README.txt"],
            [@"apps\a\readme.txt", @"Apps\A\app-2.zip"]);

        Check("old file goes", 1, delete.Count);
        Check("which one", @"Apps\A\app-1.zip", delete.FirstOrDefault());

        List<string> moved = DownloadPaths.FilesToDelete([@"Apps\Old\app-1.zip"], [@"Apps\New\app-2.zip"]);
        Check("old file in a folder renamed by Edit is still found", @"Apps\Old\app-1.zip", moved.FirstOrDefault());

        Check("nothing before", 0, DownloadPaths.FilesToDelete([], [@"Apps\A\x"]).Count);
    }

    private static void TestCommit()
    {
        Section("Replacing a version on disk");

        string folder = Path.Combine(AppPaths.AppsDir, "CommitTest");
        Directory.CreateDirectory(folder);

        string Write(string name, string content)
        {
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, content);
            return path;
        }

        string oldApp = Write("app-1.zip", "old app");
        string same = Write("same.bin", "old");
        string unrelated = Write("notes.txt", "mine");
        string locked = Write("locked.zip", "in use");
        string outside = Path.Combine(AppPaths.BaseDir, "outside-test.txt");
        File.WriteAllText(outside, "must survive");

        string newPart = Write("app-2.zip.part", "new app");
        string samePart = Write("same.bin.part", "new");

        List<string> previous =
        [
            DownloadPaths.ToRelative(oldApp),
            DownloadPaths.ToRelative(same),
            DownloadPaths.ToRelative(locked),
            "outside-test.txt"
        ];

        List<string> warnings;

        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            warnings = Downloader.Commit(
                [(newPart, Path.Combine(folder, "app-2.zip")), (samePart, same)], previous).Warnings;
        }

        Check("old version's file deleted", false, File.Exists(oldApp));
        Check("new file in place", "new app", File.ReadAllText(Path.Combine(folder, "app-2.zip")));
        Check("same name overwritten", "new", File.ReadAllText(same));
        Check("unrelated file untouched", true, File.Exists(unrelated));
        Check("file outside Apps never deleted", true, File.Exists(outside));
        Check("no .part left", 0, Directory.GetFiles(folder, "*.part").Length);
        Check("file in use reported", 1, warnings.Count);
        Check("file in use kept", true, File.Exists(locked));

        File.Delete(outside);
    }

    private static void TestFileKeys()
    {
        Section("Same file across versions");

        HashSet<string> chosen = DownloadPaths.PreChecked(
            [
                new ReleaseFile("app-v1.4.0-win64.zip", 1, "u"),
                new ReleaseFile("app-v1.4.0-win32.zip", 1, "u"),
                new ReleaseFile("app-v1.4.0-linux.tar.gz", 1, "u")
            ],
            "v1.4.0", [@"Apps\X\app-v1.3.2-win64.zip"], "v1.3.2");

        Check("one file pre-checked", 1, chosen.Count);
        Check("the win64 one", true, chosen.Contains("app-v1.4.0-win64.zip"));

        Check("nightly build number and hash",
            DownloadPaths.FileKey("rpcs3-v0.0.38-17200-d4e5f6a7_win64.7z", "nightly"),
            DownloadPaths.FileKey("rpcs3-v0.0.38-17250-a1b2c3d4_win64.7z", "nightly"));
        Check("tag that is not a number",
            DownloadPaths.FileKey("ndk-r23b-windows.zip", "r23b"),
            DownloadPaths.FileKey("ndk-r24-windows.zip", "r24"));
        Check("source archives",
            DownloadPaths.FileKey("sample-source (0123456).zip", "0123456"),
            DownloadPaths.FileKey("sample-source.zip", "89abcde"));

        // Saved names carry the label, the release's own names do not.
        Check("saved name matches the next release's file",
            DownloadPaths.FileKey("eglantine-windows-x86_64.zip", "build-213"),
            DownloadPaths.FileKey("eglantine-windows-x86_64 (build-212).zip", "build-212"));
        Check("hash-only builds match",
            DownloadPaths.FileKey("eglantine-9d81e04-windows.zip", "build-213"),
            DownloadPaths.FileKey("eglantine-3f9c2ab-windows (build-212).zip", "build-212"));

        HashSet<string> relabeled = DownloadPaths.PreChecked(
            [new ReleaseFile("eglantine-windows-x86_64.zip", 1, "u"), new ReleaseFile("eglantine-linux-x86_64.zip", 1, "u")],
            "build-213", [@"Apps\E\eglantine-windows-x86_64 (build-212).zip"], "build-212");
        Check("pre-check with a labeled saved file", "eglantine-windows-x86_64.zip", string.Join(",", relabeled));

        HashSet<string> older = DownloadPaths.PreChecked(
            [new ReleaseFile("app-v1.4.0-win64.zip", 1, "u")], "v1.4.0", [@"Apps\X\app-v1.3.2-win64.zip"], "v1.3.2");
        Check("pre-check with a file saved before labels existed", 1, older.Count);
        Require("win32 and win64 differ",
            DownloadPaths.FileKey("app-win32.zip", "v1") != DownloadPaths.FileKey("app-win64.zip", "v1"));
    }

    // ---------- release JSON ----------

    private const string GitHubList = """
        [
          {"tag_name":"v2.0.0-rc1","name":"RC","draft":false,"prerelease":true,
           "published_at":"2026-11-10T10:00:00Z","html_url":"https://github.com/o/r/releases/tag/v2.0.0-rc1",
           "zipball_url":"https://api.github.com/repos/o/r/zipball/v2.0.0-rc1",
           "assets":[{"name":"app-v2.0.0-rc1-win64.zip","size":100,
                      "url":"https://api.github.com/repos/o/r/releases/assets/3",
                      "browser_download_url":"https://github.com/o/r/releases/download/v2.0.0-rc1/app-v2.0.0-rc1-win64.zip"}]},
          {"tag_name":"v1.9.0","name":"Draft","draft":true,"prerelease":false,
           "published_at":null,"created_at":"2026-11-12T00:00:00Z","assets":[]},
          {"tag_name":"v1.4.0","name":"1.4","draft":false,"prerelease":false,
           "published_at":"2026-11-01T12:00:00Z","html_url":"https://github.com/o/r/releases/tag/v1.4.0",
           "zipball_url":"https://api.github.com/repos/o/r/zipball/v1.4.0",
           "tarball_url":"https://api.github.com/repos/o/r/tarball/v1.4.0",
           "assets":[{"name":"app-v1.4.0-win64.zip","size":2048,
                      "url":"https://api.github.com/repos/o/r/releases/assets/1",
                      "browser_download_url":"https://github.com/o/r/releases/download/v1.4.0/app-v1.4.0-win64.zip"},
                     {"name":"app-v1.4.0-linux.tar.gz","size":1024,
                      "url":"https://api.github.com/repos/o/r/releases/assets/2",
                      "browser_download_url":"https://github.com/o/r/releases/download/v1.4.0/app-v1.4.0-linux.tar.gz"}]},
          {"tag_name":"v1.3.0","name":"Source only","draft":false,"prerelease":false,
           "published_at":"2026-10-01T12:00:00Z","zipball_url":"https://api.github.com/repos/o/r/zipball/v1.3.0",
           "tarball_url":"https://api.github.com/repos/o/r/tarball/v1.3.0",
           "assets":[]}
        ]
        """;

    private static void TestGitHubParsing()
    {
        Section("GitHub releases");

        List<Release> list = ReleaseParser.ParseList(ApiType.GitHub, GitHubList, "o/r");
        Check("count", 4, list.Count);

        Release v14 = list[2];
        Check("tag", "v1.4.0", v14.Tag);
        Check("date", new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.Zero), v14.Date);
        Check("files", 2, v14.Files.Count);
        Check("public address", "https://github.com/o/r/releases/download/v1.4.0/app-v1.4.0-win64.zip", v14.Files[0].Url);
        Check("API address", "https://api.github.com/repos/o/r/releases/assets/1", v14.Files[0].ApiUrl);
        Check("size", 2048L, v14.Files[0].Size);
        Check("kind", VersionKind.Release, v14.Kind);

        Check("draft flag", true, list[1].Draft);
        Check("draft date falls back to created_at", new DateTimeOffset(2026, 11, 12, 0, 0, 0, TimeSpan.Zero), list[1].Date);

        Release source = list[3];
        Check("no files -> source", VersionKind.ReleaseSource, source.Kind);
        Check("no files of its own: no zip put in their place any more", 0, source.Files.Count);
        Check("its archives: zip and tar.gz", "r-source.zip|r-source.tar.gz", string.Join("|", source.Sources.Select(f => f.Name)));
        Check("source address", "https://api.github.com/repos/o/r/zipball/v1.3.0", source.Sources[0].Url);
        Check("source file is marked as source", true, source.Sources[0].IsSource);
        Check("only its source: said so", true, source.OnlySource);
        Check("a release with files of its own: not only source", false, v14.OnlySource);

        // ----- "Show source code with releases" -----

        Check("release files are not source", false, v14.Files.Any(f => f.IsSource));
        Check("archives of a release with files", "r-source.zip|r-source.tar.gz", string.Join("|", v14.Sources.Select(f => f.Name)));
        Check("tar.gz address", "https://api.github.com/repos/o/r/tarball/v1.4.0", v14.Sources[1].Url);
        Check("archives have no size", -1L, v14.Sources[1].Size);
        Check("setting off: only the release files", "app-v1.4.0-win64.zip|app-v1.4.0-linux.tar.gz",
            string.Join("|", v14.Offered(false).Select(f => f.Name)));
        Check("setting on: release files, then zip and tar.gz",
            "app-v1.4.0-win64.zip|app-v1.4.0-linux.tar.gz|r-source.zip|r-source.tar.gz",
            string.Join("|", v14.Offered(true).Select(f => f.Name)));
        Check("setting off, no files: nothing offered (no zip of its source)", "", string.Join("|", source.Offered(false).Select(f => f.Name)));
        Check("setting on, no files: zip and tar.gz, once each", "r-source.zip|r-source.tar.gz",
            string.Join("|", source.Offered(true).Select(f => f.Name)));
        Check("pre-release without tarball_url: zip only", "r-source.zip", string.Join("|", list[0].Offered(true).Where(f => f.IsSource).Select(f => f.Name)));
    }

    private static void TestGitLabParsing()
    {
        Section("GitLab releases");

        const string json = """
            [
              {"tag_name":"v3.1","name":"3.1","released_at":"2026-11-05T08:00:00.000Z","upcoming_release":false,
               "_links":{"self":"https://gitlab.com/g/s/p/-/releases/v3.1"},
               "assets":{"count":5,
                 "sources":[{"format":"zip","url":"https://gitlab.com/g/s/p/-/archive/v3.1/p-v3.1.zip"},
                            {"format":"tar.gz","url":"https://gitlab.com/g/s/p/-/archive/v3.1/p-v3.1.tar.gz"},
                            {"format":"tar.bz2","url":"https://gitlab.com/g/s/p/-/archive/v3.1/p-v3.1.tar.bz2"},
                            {"format":"tar","url":"https://gitlab.com/g/s/p/-/archive/v3.1/p-v3.1.tar"}],
                 "links":[{"id":1,"name":"p-win.exe","url":"https://example.com/page",
                           "direct_asset_url":"https://gitlab.com/g/s/p/-/releases/v3.1/downloads/p-win.exe",
                           "link_type":"package"}]}},
              {"tag_name":"v3.0","name":"3.0","released_at":"2026-10-05T08:00:00.000Z","upcoming_release":false,
               "_links":{"self":"https://gitlab.com/g/s/p/-/releases/v3.0"},
               "assets":{"count":1,
                 "sources":[{"format":"zip","url":"https://gitlab.com/g/s/p/-/archive/v3.0/p-v3.0.zip"}],
                 "links":[]}}
            ]
            """;

        List<Release> list = ReleaseParser.ParseList(ApiType.GitLab, json, "g/s/p");
        Check("count", 2, list.Count);
        Check("link is the file", "p-win.exe", list[0].Files.Single().Name);
        Check("direct asset address", "https://gitlab.com/g/s/p/-/releases/v3.1/downloads/p-win.exe", list[0].Files.Single().Url);
        Check("page", "https://gitlab.com/g/s/p/-/releases/v3.1", list[0].PageUrl);
        Check("released_at", new DateTimeOffset(2026, 11, 5, 8, 0, 0, TimeSpan.Zero), list[0].Date);
        Check("no links -> source", VersionKind.ReleaseSource, list[1].Kind);
        Check("no links: no file of its own", 0, list[1].Files.Count);
        Check("zip source kept", "https://gitlab.com/g/s/p/-/archive/v3.0/p-v3.0.zip", list[1].Sources.Single().Url);
        Check("source file name", "p-source.zip", list[1].Sources.Single().Name);

        Check("only zip and tar.gz of GitLab's four formats", "p-source.zip|p-source.tar.gz",
            string.Join("|", list[0].Sources.Select(f => f.Name)));
        Check("GitLab tar.gz address", "https://gitlab.com/g/s/p/-/archive/v3.1/p-v3.1.tar.gz", list[0].Sources[1].Url);
        Check("setting on: link, then the archives", "p-win.exe|p-source.zip|p-source.tar.gz",
            string.Join("|", list[0].Offered(true).Select(f => f.Name)));
    }

    private static void TestGiteaParsing()
    {
        Section("Gitea / Forgejo releases");

        const string json = """
            [{"tag_name":"v9.0.1","name":"9.0.1","draft":false,"prerelease":false,
              "published_at":"2026-11-02T00:00:00+01:00","html_url":"https://codeberg.org/o/r/releases/tag/v9.0.1",
              "zipball_url":"https://codeberg.org/o/r/archive/v9.0.1.zip",
              "tarball_url":"https://codeberg.org/o/r/archive/v9.0.1.tar.gz",
              "assets":[{"name":"r-9.0.1.tar.xz","size":4096,
                         "browser_download_url":"https://codeberg.org/o/r/releases/download/v9.0.1/r-9.0.1.tar.xz"}]}]
            """;

        Release release = ReleaseParser.ParseList(ApiType.Gitea, json, "o/r").Single();
        Check("tag", "v9.0.1", release.Tag);
        Check("date in UTC", new DateTimeOffset(2026, 11, 1, 23, 0, 0, TimeSpan.Zero), release.Date);
        Check("file", "r-9.0.1.tar.xz", release.Files.Single().Name);
        Check("size", 4096L, release.Files.Single().Size);
        Check("kind", VersionKind.Release, release.Kind);
        Check("Gitea archives", "https://codeberg.org/o/r/archive/v9.0.1.zip|https://codeberg.org/o/r/archive/v9.0.1.tar.gz",
            string.Join("|", release.Sources.Select(f => f.Url)));

        const string single ="""{"tag_name":"v1","assets":[],"zipball_url":"https://codeberg.org/o/r/archive/v1.zip","published_at":"2026-01-01T00:00:00Z"}""";
        Release one = ReleaseParser.ParseSingle(ApiType.Gitea, single, "o/r");
        Check("single release source", VersionKind.ReleaseSource, one.Kind);
        Check("single release source: offered only with the setting", "|r-source.zip",
            string.Join("|", one.Offered(false).Select(f => f.Name)) + "|" + string.Join("|", one.Offered(true).Select(f => f.Name)));
    }

    private static void TestPickLatest()
    {
        Section("Which release is Latest");

        List<Release> list = ReleaseParser.ParseList(ApiType.GitHub, GitHubList, "o/r");
        Check("newest stable, skipping the newer pre-release and the draft", "v1.4.0", ReleaseParser.PickLatest(list)?.Tag);

        const string onlyPre = """
            [{"tag_name":"rc1","prerelease":true,"published_at":"2026-11-01T00:00:00Z","assets":[]},
             {"tag_name":"rc2","prerelease":true,"published_at":"2026-11-10T00:00:00Z","assets":[]}]
            """;
        Check("only pre-releases -> newest of them", "rc2",
            ReleaseParser.PickLatest(ReleaseParser.ParseList(ApiType.GitHub, onlyPre, "o/r"))?.Tag);

        const string onlyDraft = """[{"tag_name":"d","draft":true,"created_at":"2026-11-01T00:00:00Z","assets":[]}]""";
        Check("only drafts -> none", null,
            ReleaseParser.PickLatest(ReleaseParser.ParseList(ApiType.GitHub, onlyDraft, "o/r"))?.Tag);

        Check("empty list -> none", null, ReleaseParser.PickLatest([])?.Tag);

        // "Ignore pre-releases": stable or nothing.
        Check("ignoring pre-releases: still the newest stable", "v1.4.0", ReleaseParser.PickLatest(list, stableOnly: true)?.Tag);
        Check("ignoring pre-releases: only pre-releases -> none", null,
            ReleaseParser.PickLatest(ReleaseParser.ParseList(ApiType.GitHub, onlyPre, "o/r"), stableOnly: true)?.Tag);
    }

    /// <summary>The ignored files of Settings → Files.</summary>
    private static void TestFileFilters()
    {
        Section("Ignored files");

        Check("one pattern per line; blanks, spaces and repeats dropped", "*.tar.gz|*-linux-*|app?.zip",
            string.Join("|", FileFilters.Parse("*.tar.gz\r\n\r\n  *-linux-*  \n*.TAR.GZ\napp?.zip\n")));
        Check("nothing typed: nothing hidden", false, FileFilters.FromText(string.Empty).Hides("anything.zip"));

        var filters = FileFilters.FromText("*.tar.gz\n*-linux-*\napp-v?.zip\nreadme.txt\nodd(1)+[x].7z");
        string Hidden(params string[] names) => string.Join(",", names.Select(n => filters.Hides(n) ? "hidden" : "shown"));

        Check("*.tar.gz: every file of that type, any case", "hidden,hidden,shown,shown",
            Hidden("tool-1.2.tar.gz", "TOOL.TAR.GZ", "tool.tar.gz.sig", "tool.zip"));
        Check("*-linux-*: \"-linux-\" anywhere in the name", "hidden,hidden,shown,shown",
            Hidden("tool-linux-x64.zip", "a-linux-b", "linux-tool.zip", "tool-windows-x64.zip"));
        Check("? is one character", "hidden,shown,shown", Hidden("app-v1.zip", "app-v10.zip", "app-v.zip"));
        Check("no wildcard: the whole name, any case", "hidden,shown", Hidden("README.TXT", "readme.txt.bak"));
        Check("other characters are themselves", "hidden,shown", Hidden("odd(1)+[x].7z", "odd1x.7z"));

        // Whatever is typed, matching stays quick.
        var clock = Stopwatch.StartNew();
        bool slow = FileFilters.FromText("*a*a*a*a*a*a*a*a*a*a*a*a*b").Hides(new string('a', 5000));
        clock.Stop();
        Check("a pattern of many stars against a long name: no match", false, slow);
        Require($"... and quickly ({clock.ElapsedMilliseconds} ms)", clock.ElapsedMilliseconds < 1000);

        // Saved by the Files tab: the box's \r\n kept as \n.
        string before = PreferenceStore.IgnoredFiles();
        PreferenceStore.SetIgnoredFiles("*.tar.gz\r\n*-linux-*");
        Check("saved with one line per pattern", "*.tar.gz\n*-linux-*", PreferenceStore.IgnoredFiles());
        Check("read back as two patterns", 2, FileFilters.Saved().Count);
        PreferenceStore.SetIgnoredFiles(before);

        // The filter box of Update All and Bulk Download: every word typed, anywhere in the name.
        static bool Finds(string name, string typed) => FileSearch.Parse(typed).Matches(name);

        Check("filter: nothing typed keeps every file", true, Finds("app-1.0-windows-x64.zip", "  "));
        Check("filter: part of the name", true, Finds("app-1.0-windows-x64.zip", "windows"));
        Check("filter: case ignored", true, Finds("App-Setup-2.0.exe", "setup"));
        Check("filter: every word, apart and in any order", true, Finds("app-1.0-windows-x64.zip", "x64 win"));
        Check("filter: one word missing leaves it out", false, Finds("app-1.0-windows-x64.zip", "win arm64"));
        Check("filter: other files left out", false, Finds("app-1.0-linux-x64.tar.gz", "windows"));
        Check("filter: dots and dashes typed as they are", true, Finds("app-1.0-linux-x64.tar.gz", ".tar.gz"));
        Check("filter: accents ignored", true, Finds("Pokémon-pack.zip", "pokemon"));
        Check("filter: what an empty list says", "No files match \"win arm64\".",
            FileFilters.NoMatchText(FileSearch.Parse(" win  arm64 "), ignoredHidden: false));
        Check("... with ignored files hidden too", "No files match \"x\".\nShow All Files also looks among the ignored files.",
            FileFilters.NoMatchText(FileSearch.Parse("x"), ignoredHidden: true));
        Check("filter: nothing typed is empty", "True|False", $"{FileSearch.Parse(" ").IsEmpty}|{FileSearch.Parse("*.zip").IsEmpty}");

        // * and ?: a pattern for the whole name, as in Settings → Files.
        Check("filter: *.zip, a zip", true, Finds("app-1.0-windows-x64.zip", "*.zip"));
        Check("... not a name that only has .zip inside", false, Finds("app.zip.sha256", "*.zip"));
        Check("... while a plain .zip finds both", "True|True", $"{Finds("app.zip.sha256", ".zip")}|{Finds("app.zip", ".zip")}");
        Check("filter: app* only at the start", "True|False", $"{Finds("app-1.0.zip", "app*")}|{Finds("my-app-1.0.zip", "app*")}");
        Check("filter: stars around, anywhere", true, Finds("app-1.0-windows-x64.zip", "*win*x64*"));
        Check("filter: win*x64 needs the name to start with win, as in Settings", false, Finds("app-windows-x64.zip", "win*x64"));
        Check("filter: ? is one character", "True|False", $"{Finds("app-v1.zip", "app-v?.zip")}|{Finds("app-v10.zip", "app-v?.zip")}");
        Check("filter: case ignored in patterns too", true, Finds("App-Setup.EXE", "*setup*.exe"));
        Check("filter: a pattern and a word together", "True|False",
            $"{Finds("app-windows.zip", "*.zip win")}|{Finds("app-linux.zip", "*.zip win")}");
        Check("filter: what was typed, as said back", "*.zip win", FileSearch.Parse("  *.zip   win ").Text);
    }

    private static void TestSourceHead()
    {
        Section("Repos without releases");

        Check("default branch", "main", ReleaseParser.ParseDefaultBranch("""{"default_branch":"main"}"""));
        Check("empty GitLab project", "", ReleaseParser.ParseDefaultBranch("""{"default_branch":null}"""));

        const string sha = "0123456789abcdef0123456789abcdef01234567";

        var gh = ReleaseParser.ParseHeadCommit(ApiType.GitHub,
            """{"sha":"SHA","html_url":"https://github.com/o/r/commit/x","commit":{"committer":{"date":"2026-11-13T09:30:00Z"}}}""".Replace("SHA", sha));
        Check("GitHub commit", sha, gh?.Sha);
        Check("GitHub commit date", new DateTimeOffset(2026, 11, 13, 9, 30, 0, TimeSpan.Zero), gh?.Date);

        var gl = ReleaseParser.ParseHeadCommit(ApiType.GitLab,
            $$"""{"id":"{{sha}}","committed_date":"2026-11-12T10:00:00.000+00:00","web_url":"https://gitlab.com/x"}""");
        Check("GitLab commit", sha, gl?.Sha);
        Check("GitLab commit date", new DateTimeOffset(2026, 11, 12, 10, 0, 0, TimeSpan.Zero), gl?.Date);

        var gt = ReleaseParser.ParseHeadCommit(ApiType.Gitea,
            """{"name":"main","commit":{"id":"SHA","timestamp":"2026-11-11T11:00:00Z","url":"https://codeberg.org/x"}}""".Replace("SHA", sha));
        Check("Gitea commit", sha, gt?.Sha);
        Check("Gitea commit date", new DateTimeOffset(2026, 11, 11, 11, 0, 0, TimeSpan.Zero), gt?.Date);

        Site github = SiteOf("github.com");
        Release head = ReleaseParser.SourceHead("someone/sample", "main", sha, gh?.Date, "", ApiUrls.SourceZip(github, "someone/sample", sha));
        Check("kind", VersionKind.Commit, head.Kind);
        Check("whole commit id kept", sha, head.Tag);
        Check("title", "Source main @ 0123456", head.Title);
        Check("file name", "sample-source.zip", head.Files.Single().Name);
        Check("archive address", $"https://api.github.com/repos/someone/sample/zipball/{sha}", head.Files.Single().Url);
        Check("short tag on screen", "0123456", head.ToVersion().DisplayTag);
        Check("source flag", true, head.ToVersion().IsSource);
        Check("no tar.gz address given: zip only, even with the setting on", "sample-source.zip",
            string.Join("|", head.Offered(true).Select(f => f.Name)));

        Release both = ReleaseParser.SourceHead("someone/sample", "main", sha, gh?.Date, "",
            ApiUrls.SourceZip(github, "someone/sample", sha), ApiUrls.SourceTarGz(github, "someone/sample", sha));
        Check("commit, setting off: zip", "sample-source.zip", string.Join("|", both.Offered(false).Select(f => f.Name)));
        Check("commit, setting on: zip and tar.gz", "sample-source.zip|sample-source.tar.gz",
            string.Join("|", both.Offered(true).Select(f => f.Name)));
        Check("commit tar.gz address", $"https://api.github.com/repos/someone/sample/tarball/{sha}", both.Sources[1].Url);
        Check("tar.gz saved with the version before the double extension", "sample-source (0123456).tar.gz",
            DownloadPaths.LabeledName(both.Sources[1].Name, both.ToVersion().DisplayTag));

        // What Current becomes after a download.
        Release withFiles = ReleaseParser.ParseList(ApiType.GitHub, GitHubList, "o/r")[2];
        Check("release files -> release", VersionKind.Release,
            Downloader.DownloadedVersion(withFiles, [withFiles.Files[0]]).Kind);
        Check("release files and source -> release", VersionKind.Release,
            Downloader.DownloadedVersion(withFiles, withFiles.Offered(true)).Kind);
        Check("only the source of a release with files -> marked source", VersionKind.ReleaseSource,
            Downloader.DownloadedVersion(withFiles, withFiles.Sources).Kind);
        Check("marked source, still the same version", true,
            VersionState.SameVersion(withFiles.ToVersion(), Downloader.DownloadedVersion(withFiles, withFiles.Sources)));
        Check("commit stays a commit", VersionKind.Commit, Downloader.DownloadedVersion(both, both.Sources).Kind);

        // The next update pre-checks the same kind of archive as last time, and not the other one.
        List<ReleaseFile> offered = withFiles.Offered(true);
        HashSet<string> again = DownloadPaths.PreChecked(offered, "v1.4.0",
            [@"Apps\X\app-v1.3.0-win64 (v1.3.0).zip", @"Apps\X\r-source (v1.3.0).tar.gz"], "v1.3.0");
        Check("last time's file and tar.gz pre-checked", "app-v1.4.0-win64.zip|r-source.tar.gz",
            string.Join("|", offered.Where(f => again.Contains(f.Name)).Select(f => f.Name)));
    }

    private static void TestApiUrls()
    {
        Section("API addresses");

        Site github = SiteOf("github.com");
        Site gitlab = SiteOf("gitlab.com");
        Site codeberg = SiteOf("codeberg.org");
        Site lan = SiteOf("http://192.168.0.5:3000");
        var enterprise = new Site { Host = "git.corp.local", Type = ApiType.GitHub };

        Check("github.com list", "https://api.github.com/repos/someone/sample/releases?per_page=20",
            ApiUrls.Releases(github, "someone/sample", 20));
        Check("Enterprise list", "https://git.corp.local/api/v3/repos/o/r/releases?per_page=20",
            ApiUrls.Releases(enterprise, "o/r", 20));
        Check("GitLab nested list", "https://gitlab.com/api/v4/projects/g%2Fs%2Fp/releases?per_page=100",
            ApiUrls.Releases(gitlab, "g/s/p", 100));
        Check("Codeberg list", "https://codeberg.org/api/v1/repos/o/r/releases?limit=20",
            ApiUrls.Releases(codeberg, "o/r", 20));
        Check("plain http server", "http://192.168.0.5:3000/api/v1/repos/o/r/releases?limit=20",
            ApiUrls.Releases(lan, "o/r", 20));

        Check("GitHub tag with slash", "https://api.github.com/repos/o/r/releases/tags/release/1.0",
            ApiUrls.ReleaseByTag(github, "o/r", "release/1.0"));
        Check("GitLab tag with slash", "https://gitlab.com/api/v4/projects/g%2Fp/releases/release%2F1.0",
            ApiUrls.ReleaseByTag(gitlab, "g/p", "release/1.0"));
        Check("Gitea tag", "https://codeberg.org/api/v1/repos/o/r/releases/tags/v1",
            ApiUrls.ReleaseByTag(codeberg, "o/r", "v1"));

        Check("GitHub head", "https://api.github.com/repos/o/r/commits/main", ApiUrls.HeadCommit(github, "o/r", "main"));
        Check("GitLab head", "https://gitlab.com/api/v4/projects/g%2Fp/repository/commits/main", ApiUrls.HeadCommit(gitlab, "g/p", "main"));
        Check("Gitea head", "https://codeberg.org/api/v1/repos/o/r/branches/main", ApiUrls.HeadCommit(codeberg, "o/r", "main"));

        Check("GitLab archive", "https://gitlab.com/api/v4/projects/g%2Fp/repository/archive.zip?sha=abc",
            ApiUrls.SourceZip(gitlab, "g/p", "abc"));
        Check("Gitea archive", "https://codeberg.org/api/v1/repos/o/r/archive/abc.zip", ApiUrls.SourceZip(codeberg, "o/r", "abc"));
        Check("GitLab tar.gz", "https://gitlab.com/api/v4/projects/g%2Fp/repository/archive.tar.gz?sha=abc",
            ApiUrls.SourceTarGz(gitlab, "g/p", "abc"));
        Check("Gitea tar.gz", "https://codeberg.org/api/v1/repos/o/r/archive/abc.tar.gz", ApiUrls.SourceTarGz(codeberg, "o/r", "abc"));
        Check("GitHub tar.gz", "https://api.github.com/repos/o/r/tarball/abc", ApiUrls.SourceTarGz(github, "o/r", "abc"));

        Check("GitLab releases page", "https://gitlab.com/g/s/p/-/releases", ApiUrls.ReleasesPage(gitlab, "g/s/p"));
        Check("GitHub releases page", "https://github.com/o/r/releases", ApiUrls.ReleasesPage(github, "o/r"));

        Check("GitHub README at a tag", "https://api.github.com/repos/o/r/readme?ref=v1.0", ApiUrls.Readme(github, "o/r", "v1.0"));
        Check("GitLab README at a tag with a slash", "https://gitlab.com/api/v4/projects/g%2Fp/repository/files/README.md/raw?ref=release%2F1.0",
            ApiUrls.Readme(gitlab, "g/p", "release/1.0"));
        Check("Forgejo README at a commit", "https://codeberg.org/api/v1/repos/o/r/raw/README.md?ref=abc123",
            ApiUrls.Readme(codeberg, "o/r", "abc123"));

        // GitHub's /readme answer: whatever README the repo has, in base64 broken into lines.
        Check("README.md content", "# Title\nText\n", System.Text.Encoding.UTF8.GetString(ReleaseParser.ReadmeFromGitHub(
            """{"name":"README.md","path":"README.md","encoding":"base64","content":"IyBUaXRs\nZQpUZXh0Cg==\n"}""") ?? []));
        Check("readme.md in lower case counts", true,
            ReleaseParser.ReadmeFromGitHub("""{"name":"readme.md","encoding":"base64","content":"eA=="}""") is not null);
        Check("plain README is skipped", null,
            ReleaseParser.ReadmeFromGitHub("""{"name":"README","encoding":"base64","content":"SGVsbG8gV29ybGQhCg==\n"}"""));
        Check("README.rst is skipped", null,
            ReleaseParser.ReadmeFromGitHub("""{"name":"README.rst","encoding":"base64","content":"eA=="}"""));
    }

    private static void TestTokenHosts()
    {
        Section("Where the token may go");

        var github = new Site { Host = "github.com", Type = ApiType.GitHub, Token = "t" };
        var gitlab = new Site { Host = "gitlab.com", Type = ApiType.GitLab, Token = "t" };
        var lan = new Site { Host = "http://192.168.0.5:3000", Type = ApiType.Gitea, Token = "t" };
        var noToken = new Site { Host = "github.com", Type = ApiType.GitHub };

        Check("api.github.com", true, ApiUrls.ShouldSendToken(github, new Uri("https://api.github.com/repos/o/r")));
        Check("github.com", true, ApiUrls.ShouldSendToken(github, new Uri("https://github.com/o/r/releases/download/v1/x")));
        Check("GitHub storage host", false, ApiUrls.ShouldSendToken(github, new Uri("https://objects.githubusercontent.com/x")));
        Check("downgrade to http", false, ApiUrls.ShouldSendToken(github, new Uri("http://api.github.com/x")));
        Check("GitLab own host", true, ApiUrls.ShouldSendToken(gitlab, new Uri("https://gitlab.com/api/v4/x")));
        Check("GitLab link to another server", false, ApiUrls.ShouldSendToken(gitlab, new Uri("https://example.com/file.zip")));
        Check("http server, same port", true, ApiUrls.ShouldSendToken(lan, new Uri("http://192.168.0.5:3000/x")));
        Check("http server, other port", false, ApiUrls.ShouldSendToken(lan, new Uri("http://192.168.0.5:4000/x")));
        Check("no token", false, ApiUrls.ShouldSendToken(noToken, new Uri("https://api.github.com/x")));
    }

    // ---------- version rules ----------

    private static void TestVersionState()
    {
        Section("Update / Download rules");

        static DateTimeOffset Day(int month, int day) => new(2026, month, day, 0, 0, 0, TimeSpan.Zero);

        var v13 = new VersionRef("v1.3", Day(10, 1), VersionKind.Release);
        var v14 = new VersionRef("v1.4", Day(11, 1), VersionKind.Release);

        var repo = new Repo();
        Check("never checked", RepoStatus.NeverChecked, VersionState.StatusOf(repo));

        repo.CheckedAt = Day(11, 14);
        Check("checked, nothing on the site", RepoStatus.NoReleases, VersionState.StatusOf(repo));

        repo.Latest = v14;
        Check("nothing downloaded", RepoStatus.Download, VersionState.StatusOf(repo));

        repo.Current = v13;
        Check("newer Latest", RepoStatus.Update, VersionState.StatusOf(repo));

        repo.Current = v14;
        Check("same version", RepoStatus.UpToDate, VersionState.StatusOf(repo));

        repo.Latest = new VersionRef("nightly", Day(11, 10), VersionKind.Release);
        repo.Current = new VersionRef("nightly", Day(11, 2), VersionKind.Release);
        Check("same tag republished", RepoStatus.Update, VersionState.StatusOf(repo));

        repo.Latest = v13;
        repo.Current = v14;
        Check("Current newer than Latest", RepoStatus.UpToDate, VersionState.StatusOf(repo));

        repo.Latest = v14;
        repo.Selected = v13;
        Check("pin older than Current", RepoStatus.Update, VersionState.StatusOf(repo));
        Check("pin is the target", "v1.3", VersionState.Target(repo)?.Tag);

        repo.Current = v13;
        repo.StayedOver = v14;
        Check("pin downloaded, the newer Latest turned down with it: not offered", RepoStatus.UpToDate, VersionState.StatusOf(repo));

        repo.Selected = null;
        repo.StayedOver = null;
        Check("pin cleared -> follows Latest again", RepoStatus.Update, VersionState.StatusOf(repo));

        repo.Current = new VersionRef("v1.4", null, VersionKind.ReleaseSource);
        Check("release and its own source archive are the same version", RepoStatus.UpToDate, VersionState.StatusOf(repo));

        var fresh = new Repo { Latest = v14, CheckedAt = Day(11, 14) };
        var outdated = new Repo { Latest = v14, Current = v13, CheckedAt = Day(11, 14) };
        List<Repo> pending = VersionState.PendingUpdates([fresh, outdated]);
        Check("Update All skips never-downloaded repos", 1, pending.Count);
        Check("Update All takes the outdated one", true, pending.Contains(outdated));
    }

    // ---------- database ----------

    private static void TestDatabaseSeed()
    {
        Section("Database creation");

        List<Site> sites = SiteStore.List();
        Check("three sites", 3, sites.Count);
        Check("github.com", "github.com/GitHub", $"{sites[0].Host}/{sites[0].Type}");
        Check("gitlab.com", "gitlab.com/GitLab", $"{sites[1].Host}/{sites[1].Type}");
        Check("codeberg.org", "codeberg.org/Gitea", $"{sites[2].Host}/{sites[2].Type}");

        SiteStore.SetToken(sites[2].Id, "abc");
        Database.Prepare();
        Check("preparing again adds nothing", 3, SiteStore.List().Count);
        Check("preparing again keeps the token", "abc", SiteStore.List().First(s => s.Id == sites[2].Id).Token);

        // Sites cannot be deleted from the screens; a row lost some other way comes back.
        using (SqliteConnection connection = Database.Open())
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "DELETE FROM Sites WHERE Host = 'gitlab.com'";
            command.ExecuteNonQuery();
        }

        Database.Prepare();
        Check("a missing site is put back", 3, SiteStore.List().Count);
    }

    private static void TestFilters()
    {
        Section("Filter tree");

        long games = FilterStore.Add(null, "Games");
        long emulators = FilterStore.Add(null, "Emulators");
        long nintendo = FilterStore.Add(games, "Nintendo");
        long nes = FilterStore.Add(nintendo, "NES");
        long snes = FilterStore.Add(nintendo, "SNES");
        long n64 = FilterStore.Add(nintendo, "N64");
        long sony = FilterStore.Add(games, "Sony");

        List<FilterFolder> all = FilterStore.List();
        Check("roots in creation order", "Games,Emulators",
            string.Join(",", FilterStore.Children(null, all).Select(f => f.Name)));
        Check("children in creation order", "NES,SNES,N64",
            string.Join(",", FilterStore.Children(nintendo, all).Select(f => f.Name)));

        FilterStore.Shift(emulators, -1);
        all = FilterStore.List();
        Check("move up", "Emulators,Games", string.Join(",", FilterStore.Children(null, all).Select(f => f.Name)));

        FilterStore.Shift(emulators, -1);
        all = FilterStore.List();
        Check("first cannot go further up", "Emulators,Games", string.Join(",", FilterStore.Children(null, all).Select(f => f.Name)));

        Check("Games subtree",
            string.Join(",", new[] { games, nintendo, nes, snes, n64, sony }.Order()),
            string.Join(",", FilterStore.SubtreeIds(games, all).Order()));
        Check("NES subtree is itself", nes.ToString(), string.Join(",", FilterStore.SubtreeIds(nes, all)));
        Check("Nintendo subtree", 4, FilterStore.SubtreeIds(nintendo, all).Count);

        Check("path", @"Games\Nintendo\NES", string.Join(@"\", FilterStore.PathOf(nes, all)));
        Require("flattened list has full paths", FilterStore.Flatten(all).Any(f => f.FullPath == @"Games\Nintendo\SNES"));
        Check("flattened order", @"Emulators|Games|Games\Nintendo|Games\Nintendo\NES",
            string.Join("|", FilterStore.Flatten(all).Take(4).Select(f => f.FullPath)));

        Require("duplicate name among siblings refused", FilterStore.NameProblem("nes", nintendo, null, all) is not null);
        Check("same name elsewhere is fine", null, FilterStore.NameProblem("NES", sony, null, all));
        Check("renaming to its own name is fine", null, FilterStore.NameProblem("NES", nintendo, nes, all));
        Require("invalid characters refused", FilterStore.NameProblem("A:B", null, null, all) is not null);
        Require("empty name refused", FilterStore.NameProblem("  ", null, null, all) is not null);

        Check("unique name", "New Folder", FilterStore.UniqueName("New Folder", null, all));
        FilterStore.Add(null, "New Folder");
        all = FilterStore.List();
        Check("next unique name", "New Folder 2", FilterStore.UniqueName("New Folder", null, all));

        FilterStore.SetExpanded(nintendo, false);
        FilterStore.Rename(sony, "PlayStation");
        all = FilterStore.List();
        Check("closed state saved", false, all.First(f => f.Id == nintendo).Expanded);
        Check("new folders start open", true, all.First(f => f.Id == games).Expanded);
        Check("renamed", "PlayStation", all.First(f => f.Id == sony).Name);

        // A moved folder brings its whole subtree along.
        FilterStore.MoveTo(nintendo, emulators);
        all = FilterStore.List();
        Check("moved path", @"Emulators\Nintendo\SNES", string.Join(@"\", FilterStore.PathOf(snes, all)));
        Check("Games lost the moved branch", 2, FilterStore.SubtreeIds(games, all).Count);
        Check("Emulators gained it", 5, FilterStore.SubtreeIds(emulators, all).Count);

        bool refused = false;
        try
        {
            FilterStore.MoveTo(emulators, nes);
        }
        catch (InvalidOperationException)
        {
            refused = true;
        }

        Check("cannot move into its own subfolder", true, refused);

        FilterStore.MoveTo(nintendo, games);
        all = FilterStore.List();
        Check("moved back", @"Games\Nintendo\NES", string.Join(@"\", FilterStore.PathOf(nes, all)));

        long tmp = FilterStore.Add(null, "Tmp");
        long tmpChild = FilterStore.Add(tmp, "Child");
        FilterStore.Delete(tmp);
        all = FilterStore.List();
        Check("delete takes subfolders along", false, all.Any(f => f.Id == tmpChild));
    }

    private static void TestRepoStore()
    {
        Section("Repositories");

        List<FilterFolder> filters = FilterStore.List();
        long nes = filters.First(f => f.Name == "NES").Id;
        long games = filters.First(f => f.Name == "Games").Id;
        Site github = SiteStore.List().First(s => s.Host == "github.com");

        var repo = new Repo
        {
            Name = "Sample Project",
            SiteId = github.Id,
            Path = "someone/sample",
            Folder = "Sample Project - sample",
            FilterId = nes
        };

        long id = RepoStore.Save(repo);
        Require("saved", id > 0);
        Check("duplicate found, any case", id, RepoStore.FindDuplicate(github.Id, "SOMEONE/SAMPLE", 0)?.Id);
        Check("not a duplicate of itself", null, RepoStore.FindDuplicate(github.Id, "someone/sample", id));

        Check("repos in the Games subtree", 1, FilterStore.CountRepos(FilterStore.SubtreeIds(games, filters)));

        var latest = new VersionRef("v1.4", new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.Zero), VersionKind.ReleaseSource);
        var selected = new VersionRef("v1.3", new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero), VersionKind.Release);
        var current = new VersionRef(new string('a', 40), new DateTimeOffset(2026, 9, 1, 8, 30, 15, TimeSpan.Zero), VersionKind.Commit);
        var checkedAt = new DateTimeOffset(2026, 11, 14, 10, 0, 0, TimeSpan.Zero);

        RepoStore.SetLatest(id, latest, checkedAt);
        RepoStore.SetSelected(id, selected);
        RepoStore.SetCurrent(id, current, [@"Apps\Games\x.zip", @"Apps\Games\y.zip"]);

        Repo? back = RepoStore.Get(id);
        Check("Latest round trip", latest, back?.Latest);
        Check("Selected round trip", selected, back?.Selected);
        Check("Current round trip", current, back?.Current);
        Check("Latest is source", true, back?.Latest?.IsSource);
        Check("Selected is not source", false, back?.Selected?.IsSource);
        Check("Current commit is source", true, back?.Current?.IsSource);
        Check("files", @"Apps\Games\x.zip|Apps\Games\y.zip", string.Join("|", back?.CurrentFiles ?? []));
        Check("checked at", checkedAt, back?.CheckedAt);

        // ----- Ignore on refresh -----

        Check("ignore on refresh: off for a new repo", false, back?.IgnoreOnRefresh);
        back!.IgnoreOnRefresh = true;
        RepoStore.Save(back);
        Check("ignore on refresh: saved by Edit", true, RepoStore.Get(id)?.IgnoreOnRefresh);
        Check("ignore on refresh: Edit leaves the versions alone", latest, RepoStore.Get(id)?.Latest);
        Check("ignore on refresh: left out of a refresh, still in the list", "0 of 1",
            $"{VersionState.ToRefresh(RepoStore.List().Where(r => r.Id == id)).Count} of {RepoStore.List().Count(r => r.Id == id)}");

        var fresh = new Repo { Name = "Ignored From The Start", SiteId = github.Id, Path = "o/ignored-new", Folder = "Ignored", IgnoreOnRefresh = true };
        RepoStore.Save(fresh);
        Check("ignore on refresh: saved by Add", true, RepoStore.Get(fresh.Id)?.IgnoreOnRefresh);
        RepoStore.Delete(fresh.Id);

        back.IgnoreOnRefresh = false;
        RepoStore.Save(back);
        Check("ignore on refresh: unticked again", false, RepoStore.Get(id)?.IgnoreOnRefresh);

        Check("ignore pre-releases: off for a new repo", false, RepoStore.Get(id)?.IgnorePrereleases);
        back.IgnorePrereleases = true;
        RepoStore.Save(back);
        Check("ignore pre-releases: saved by Edit", true, RepoStore.Get(id)?.IgnorePrereleases);
        back.IgnorePrereleases = false;
        RepoStore.Save(back);
        Check("ignore pre-releases: unticked again", false, RepoStore.Get(id)?.IgnorePrereleases);
        Check("ignore on refresh: back in a refresh", 1, VersionState.ToRefresh(RepoStore.List().Where(r => r.Id == id)).Count);

        RepoStore.SetError(id, "Not found (404).", checkedAt.AddHours(1));
        back = RepoStore.Get(id);
        Check("error saved", "Not found (404).", back?.Error);
        Check("error keeps the last Latest", "v1.4", back?.Latest?.Tag);

        RepoStore.SetLatest(id, latest, checkedAt);
        Check("success clears the error", "", RepoStore.Get(id)?.Error);

        RepoStore.SetSelected(id, null);
        Check("pin cleared", null, RepoStore.Get(id)?.Selected);

        RepoStore.ForgetRemoteState(id);
        back = RepoStore.Get(id);
        Check("new address forgets Latest", null, back?.Latest);
        Check("new address keeps Current", current, back?.Current);
        Check("new address keeps the files", 2, back?.CurrentFiles.Count);

        RepoStore.Delete(id);
        Check("deleted", null, RepoStore.Get(id));
    }

    private static void TestKeepPrevious()
    {
        Section("Keep previous versions");

        string folder = Path.Combine(AppPaths.AppsDir, "KeepTest");
        Directory.CreateDirectory(folder);

        var keeper = new Repo { KeepPrevious = true, Current = new VersionRef("v1.3.0", null, VersionKind.Release) };
        Check("update keeps the old version under its tag", "v1.3.0", Downloader.KeepAs(keeper, redownload: false));
        Check("redownload of the same version replaces its files", null, Downloader.KeepAs(keeper, redownload: true));
        Check("nothing kept without the option", null,
            Downloader.KeepAs(new Repo { Current = keeper.Current }, redownload: false));
        Check("kept before anything was current", "previous", Downloader.KeepAs(new Repo { KeepPrevious = true }, redownload: false));

        Check("same name gets the old version", Path.Combine(folder, "app-win64 (v1.3.0).zip"),
            DownloadPaths.KeptName(Path.Combine(folder, "app-win64.zip"), "v1.3.0"));
        Check("double extension stays whole", Path.Combine(folder, "app (v1.3.0).tar.gz"),
            DownloadPaths.KeptName(Path.Combine(folder, "app.tar.gz"), "v1.3.0"));
        Check("slash in the tag", Path.Combine(folder, "app (release_1).zip"),
            DownloadPaths.KeptName(Path.Combine(folder, "app.zip"), "release/1"));

        // A "nightly" published again under the same tag: same labeled name.
        File.WriteAllText(Path.Combine(folder, "app (nightly).zip"), "old nightly");
        Check("same tag again gets a counter", Path.Combine(folder, "app (nightly, 2).zip"),
            DownloadPaths.KeptName(Path.Combine(folder, "app (nightly).zip"), "nightly"));

        string Write(string name, string content)
        {
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, content);
            return path;
        }

        string reused = Write("app-win64.zip", "v1 build");
        string versioned = Write("app-v1.zip", "v1 versioned");
        Write("app-win64 (v1).zip", "taken");

        CommitResult commit = Downloader.Commit(
            [(Write("app-win64.zip.part", "v2 build"), reused), (Write("app-v2.zip.part", "v2 versioned"), Path.Combine(folder, "app-v2.zip"))],
            [DownloadPaths.ToRelative(reused), DownloadPaths.ToRelative(versioned)],
            keepAs: "v1");

        Check("no warnings", 0, commit.Warnings.Count);
        Check("the renamed old file is reported, so its kept version follows it",
            DownloadPaths.ToRelative(Path.Combine(folder, "app-win64 (v1, 2).zip")), commit.Renamed.Apply(DownloadPaths.ToRelative(reused)));
        Check("new file under the reused name", "v2 build", File.ReadAllText(reused));
        Check("old file of the reused name kept, with a counter", "v1 build",
            File.ReadAllText(Path.Combine(folder, "app-win64 (v1, 2).zip")));
        Check("old versioned file not deleted", true, File.Exists(versioned));
        Check("new versioned file in place", "v2 versioned", File.ReadAllText(Path.Combine(folder, "app-v2.zip")));

        // ----- database -----

        Site github = SiteStore.List().First(s => s.Host == "github.com");
        var repo = new Repo { Name = "Keep", SiteId = github.Id, Path = "keep/test", Folder = "Keep" };
        long id = RepoStore.Save(repo);
        Check("new repo does not keep previous versions", false, RepoStore.Get(id)?.KeepPrevious);

        repo.KeepPrevious = true;
        RepoStore.Save(repo);
        Check("option saved", true, RepoStore.Get(id)?.KeepPrevious);

        // A database from before the option existed: the column is added on start.
        using (SqliteConnection connection = Database.Open())
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "ALTER TABLE Repos DROP COLUMN KeepPrevious";
            command.ExecuteNonQuery();
        }

        Database.Prepare();
        Check("older database gets the column, off", false, RepoStore.Get(id)?.KeepPrevious);

        RepoStore.Delete(id);
    }

    // ---------- folders moved by Edit, the Old folder, versions to keep ----------

    private static string AppsPath(params string[] parts) => Path.Combine([AppPaths.AppsDir, .. parts]);

    private static string Touch(string path, string content = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static void TestFolderMove()
    {
        Section("Download folder moved by Edit");

        string a = AppsPath("MoveTest", "Ky - ky");
        Touch(Path.Combine(a, "ky (v1).zip"), "v1");
        Touch(Path.Combine(a, "Old", "ky (v0).zip"), "v0");

        // Folder renamed.
        string b = AppsPath("MoveTest", "Ky");
        Check("renamed", null, RepoFolderMove.Move(a, b));
        Check("old name gone", false, Directory.Exists(a));
        Check("file under the new name", "v1", File.ReadAllText(Path.Combine(b, "ky (v1).zip")));
        Check("subfolder moved along", "v0", File.ReadAllText(Path.Combine(b, "Old", "ky (v0).zip")));

        // Filter changed: into another folder of the tree, created on the way.
        string c = AppsPath("MoveTest", "Games", "PC", "Ky");
        Check("moved into a new filter's folder", null, RepoFolderMove.Move(b, c));
        Check("file in the new filter's folder", "v1", File.ReadAllText(Path.Combine(c, "ky (v1).zip")));
        Check("nothing left at the old place", false, Directory.Exists(b));

        // Only the case changes: the same folder to Windows, renamed in place.
        string lower = AppsPath("MoveTest", "Games", "PC", "ky");
        Check("case-only rename", null, RepoFolderMove.Move(c, lower));
        Check("name on disk has the new case", "ky",
            Path.GetFileName(Directory.GetDirectories(AppsPath("MoveTest", "Games", "PC")).Single()));

        // Something already there: nothing moves.
        string taken = AppsPath("MoveTest", "Taken");
        Touch(Path.Combine(taken, "someone else's.txt"));
        string? refused = RepoFolderMove.Move(lower, taken);
        Require("a folder with files in it is not merged into: " + refused?.Split('\n')[0], refused?.Contains("already there") == true);
        Check("source left as it was", true, File.Exists(Path.Combine(lower, "ky (v1).zip")));

        // An empty folder in the way is taken over.
        string empty = AppsPath("MoveTest", "Empty");
        Directory.CreateDirectory(empty);
        Check("empty folder in the way taken over", null, RepoFolderMove.Move(lower, empty));
        Check("files there", true, File.Exists(Path.Combine(empty, "ky (v1).zip")));

        Check("nothing downloaded yet: nothing to move", null, RepoFolderMove.Move(AppsPath("MoveTest", "Never"), AppsPath("MoveTest", "Other")));
        Check("nothing created for it", false, Directory.Exists(AppsPath("MoveTest", "Other")));
        Check("same place", null, RepoFolderMove.Move(empty, empty));
        Require("outside Apps refused", RepoFolderMove.Move(empty, Path.Combine(AppPaths.BaseDir, "OutsideApps")) is not null);
        Check("still inside Apps", true, Directory.Exists(empty));

        // In use: the move fails and says what to do.
        string held = Touch(Path.Combine(empty, "held.txt"));
        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            string? busy = RepoFolderMove.Move(empty, AppsPath("MoveTest", "Busy"));
            Require("folder in use reported: " + busy?.Split('\n')[0], busy?.Contains("Close any program") == true);
        }

        Check("folder in use left where it was", true, Directory.Exists(empty));

        // ----- saved paths follow -----

        var moves = new PathMoves();
        moves.Add(AppsPath("Games", "Ky - ky"), AppsPath("Games", "PC", "Ky"));
        Check("file path follows the folder", @"Apps\Games\PC\Ky\ky (v1).zip", moves.Apply(@"Apps\Games\Ky - ky\ky (v1).zip"));
        Check("file in a subfolder follows", @"Apps\Games\PC\Ky\Old\a.zip", moves.Apply(@"Apps\Games\Ky - ky\Old\a.zip"));
        Check("case of the saved path does not matter", @"Apps\Games\PC\Ky\b.zip", moves.Apply(@"apps\games\ky - KY\b.zip"));
        Check("a folder that only starts the same is not moved", @"Apps\Games\Ky - ky2\c.zip", moves.Apply(@"Apps\Games\Ky - ky2\c.zip"));
        Check("other paths unchanged", @"Apps\Other\d.zip", moves.Apply(@"Apps\Other\d.zip"));
        List<PreviousVersion> kept = moves.Apply([new PreviousVersion(new VersionRef("v0", null, VersionKind.Release), [@"Apps\Games\Ky - ky\Old\e.zip"])]);
        Check("kept versions' files follow too", @"Apps\Games\PC\Ky\Old\e.zip", kept[0].Files[0]);
    }

    /// <summary>A folder of the tree renamed, then moved, in Settings → Filters: what the tab does, without the tab.</summary>
    private static void TestTreeFolderMove()
    {
        Section("Tree folder renamed or moved in Filters");

        long games = FilterStore.Add(null, "MoveGames");
        long nintendo = FilterStore.Add(games, "Nintendo");
        long snes = FilterStore.Add(nintendo, "SNES");
        long nes = FilterStore.Add(nintendo, "NES");
        long other = FilterStore.Add(null, "MoveOther");
        List<FilterFolder> filters = FilterStore.List();

        Site github = SiteStore.List().First(s => s.Host == "github.com");
        var a = new Repo { Name = "TreeA", SiteId = github.Id, Path = "tree/a", Folder = "A", FilterId = snes, KeepPrevious = true };
        var b = new Repo { Name = "TreeB", SiteId = github.Id, Path = "tree/b", Folder = "B", FilterId = nes };
        var c = new Repo { Name = "TreeC", SiteId = github.Id, Path = "tree/c", Folder = "C", FilterId = other };

        foreach (Repo repo in new[] { a, b, c })
        {
            RepoStore.Save(repo);
            string file = Touch(Path.Combine(DownloadPaths.RepoFolder(repo, filters), $"{repo.Folder.ToLowerInvariant()} (v2).zip"));
            RepoStore.SetCurrent(repo.Id, new VersionRef("v2", null, VersionKind.Release), [DownloadPaths.ToRelative(file)]);
        }

        string oldOfA = Touch(Path.Combine(DownloadPaths.RepoFolder(a, filters), "Old", "a (v1).zip"));
        RepoStore.SetCurrent(a.Id, RepoStore.Get(a.Id)!.Current!, RepoStore.Get(a.Id)!.CurrentFiles,
            [new PreviousVersion(new VersionRef("v1", null, VersionKind.Release), [DownloadPaths.ToRelative(oldOfA)])]);

        Check("tree folder on disk", AppsPath("MoveGames", "Nintendo"), DownloadPaths.TreeFolder(games, "Nintendo", filters));
        Check("a repo's folder is its filter's folder plus its own", AppsPath("MoveGames", "Nintendo", "SNES", "A"), DownloadPaths.RepoFolder(a, filters));

        // Renamed: Nintendo -> Consoles.
        string from = DownloadPaths.TreeFolder(games, "Nintendo", filters);
        string to = DownloadPaths.TreeFolder(games, "Consoles", filters);
        Check("renamed on disk", null, RepoFolderMove.Move(from, to));
        var moves = new PathMoves();
        moves.Add(from, to);
        Check("rows changed: two repos and one kept version", 3, RepoStore.ApplyMoves(moves));
        FilterStore.Rename(nintendo, "Consoles");
        filters = FilterStore.List();

        foreach (Repo repo in new[] { a, b })
        {
            Repo stored = RepoStore.Get(repo.Id)!;
            string full = DownloadPaths.ToAbsolute(stored.CurrentFiles[0]);
            Check($"{repo.Name}: saved path inside the renamed folder", true,
                full.StartsWith(AppsPath("MoveGames", "Consoles") + "\\", StringComparison.OrdinalIgnoreCase));
            Check($"{repo.Name}: file found there", true, File.Exists(full));
            Check($"{repo.Name}: and where its next download goes", Path.GetDirectoryName(full), DownloadPaths.RepoFolder(stored, filters));
        }

        string keptA = DownloadPaths.ToAbsolute(RepoStore.PreviousVersions(a.Id)[0].Files[0]);
        Check("kept version's path follows too", AppsPath("MoveGames", "Consoles", "SNES", "A", "Old", "a (v1).zip"), keptA);
        Check("kept version's file there", true, File.Exists(keptA));
        Check("repo in another folder untouched", @"Apps\MoveOther\C\c (v2).zip", RepoStore.Get(c.Id)!.CurrentFiles[0]);
        Check("nothing more to change the second time", 0, RepoStore.ApplyMoves(moves));

        // Moved: Consoles from under MoveGames to the top level.
        from = DownloadPaths.TreeFolder(games, "Consoles", filters);
        to = DownloadPaths.TreeFolder(null, "Consoles", filters);
        Check("moved on disk", null, RepoFolderMove.Move(from, to));
        moves = new PathMoves();
        moves.Add(from, to);
        RepoStore.ApplyMoves(moves);
        FilterStore.MoveTo(nintendo, null);
        filters = FilterStore.List();

        Repo movedB = RepoStore.Get(b.Id)!;
        Check("moved: saved path", @"Apps\Consoles\NES\B\b (v2).zip", movedB.CurrentFiles[0]);
        Check("moved: file there", true, File.Exists(DownloadPaths.ToAbsolute(movedB.CurrentFiles[0])));
        Check("moved: next download goes there too", AppAbsoluteFolder(movedB.CurrentFiles[0]), DownloadPaths.RepoFolder(movedB, filters));
        Check("moved: old place empty", false, Directory.Exists(AppsPath("MoveGames", "Consoles")));

        // The name taken on disk by something else: refused, nothing changes.
        Touch(AppsPath("MoveOther", "Consoles", "someone's.txt"));
        string? refused = RepoFolderMove.Move(to, DownloadPaths.TreeFolder(other, "Consoles", filters));
        Require("taken on disk: refused", refused?.Contains("already there") == true);
        Check("taken on disk: files stay", true, File.Exists(DownloadPaths.ToAbsolute(RepoStore.Get(a.Id)!.CurrentFiles[0])));

        foreach (Repo repo in new[] { a, b, c })
        {
            RepoStore.Delete(repo.Id);
        }

        foreach (long id in new[] { snes, nes, nintendo, games, other })
        {
            FilterStore.Delete(id);
        }

        static string AppAbsoluteFolder(string relative) => Path.GetDirectoryName(DownloadPaths.ToAbsolute(relative))!;
    }

    /// <summary>A version's files deleted by hand: found by Refresh, downloaded again.</summary>
    /// <summary>Update All's "Accept source code updates automatically", in the cases the user described.</summary>
    private static void TestAutoSourceUpdates()
    {
        Section("Accepting source code updates automatically");

        // Goes through a list as the window does: an item taken without stopping, or one the user clicks
        // Update on ("U"), Ignore ("I") or ticks the box at ("T") / unticks it at ("X") before acting.
        // Items: "R" a release, "S" only source code, "s" source code whose site is gone.
        static string Walk(bool ticked, string items, string clicks)
        {
            var auto = new AutoSourceUpdates(ticked);
            var said = new List<string>();
            int click = 0;

            for (int i = 0; i < items.Length; i++)
            {
                bool sourceOnly = items[i] is 'S' or 's';

                if (auto.Takes(sourceOnly, canUpdate: items[i] != 's'))
                {
                    said.Add("auto");
                    continue;
                }

                // Stopped here: the next click, after any change of the box.
                while (click < clicks.Length && clicks[click] is 'T' or 'X')
                {
                    auto.SetTicked(clicks[click++] == 'T');
                }

                char action = click < clicks.Length ? clicks[click++] : 'I';

                if (action == 'U')
                {
                    auto.UpdateClicked();
                }

                said.Add(action == 'U' ? "update" : "ignore");
            }

            return string.Join(" ", said);
        }

        Check("off: every item waits for its Update", "update update update update", Walk(false, "RSSR", "UUUU"));
        Check("ticked at a release and Update: the source code after it taken, the next release waits",
            "update auto auto update auto", Walk(false, "RSSRS", "TUU"));
        Check("ticked since an earlier time, a source update first: it waits for one Update, then the rest are taken",
            "update auto update auto", Walk(true, "SSRS", "UU"));
        Check("ticked since an earlier time, a release first: nothing taken before its Update", "update auto", Walk(true, "RS", "U"));
        Check("ticked, but Ignore is not Update: nothing taken yet", "ignore update auto", Walk(true, "SSS", "IU"));
        Check("unticked after starting: it stops at every item again", "update auto update update update", Walk(true, "RSRSS", "UXUUU"));
        Check("unticked and ticked again: it waits for another Update", "update ignore update auto", Walk(true, "RRSS", "UXTIU"));
        Check("a source update whose site is gone: it stops there", "update ignore auto", Walk(true, "RsS", "UI"));

        // One setting for every repository, remembered between runs: off until ticked.
        bool before = PreferenceStore.AutoAcceptSource();
        Check("off in a new database", false, before);
        PreferenceStore.SetAutoAcceptSource(true);
        Check("remembered when ticked", true, PreferenceStore.AutoAcceptSource());
        PreferenceStore.SetAutoAcceptSource(false);
        Check("and when unticked", false, PreferenceStore.AutoAcceptSource());

        // "Follow the current download": remembered too, as the user asked, but on until unticked.
        Check("follow the download: on in a new database", "True|", $"{PreferenceStore.FollowDownload()}|{PreferenceStore.Get("FollowDownload")}");
        PreferenceStore.SetFollowDownload(false);
        Check("... remembered when unticked", false, PreferenceStore.FollowDownload());
        PreferenceStore.SetFollowDownload(true);
        Check("... and when ticked again", true, PreferenceStore.FollowDownload());
    }

    /// <summary>The user's example: on 1.10, each newer release is offered until it is turned down, source code always.</summary>
    private static void TestStayOnVersion()
    {
        Section("Staying on a version");

        static VersionRef V(string tag, int day) => new(tag, new DateTimeOffset(2026, 11, day, 0, 0, 0, TimeSpan.Zero), VersionKind.Release);
        VersionRef v110 = V("1.10", 1), v111 = V("1.11", 2), v112 = V("1.12", 3), v113 = V("1.13", 4);
        DateTimeOffset now = V("now", 20).Date!.Value;
        Site github = SiteStore.List().First(s => s.Host == "github.com");
        var made = new Repo { Name = "Staying", SiteId = github.Id, Path = "stay/app", Folder = "StayTest" };
        long id = RepoStore.Save(made);
        string folder = DownloadPaths.RepoFolder(made, []);
        Repo Now() => RepoStore.Get(id)!;
        string Offer() => VersionState.StatusOf(Now()) is RepoStatus.UpToDate ? "nothing" : $"{VersionState.StatusOf(Now())} {VersionState.Target(Now())?.Tag}";
        void Released(VersionRef version) => RepoStore.SetLatest(id, version, now);

        RepoStore.SetCurrent(id, v110, [DownloadPaths.ToRelative(Touch(Path.Combine(folder, "app (1.10).zip")))]);
        Released(v111);
        Check("on 1.10, 1.11 is out: offered", "Update 1.11", Offer());
        Check("the question names both", true, VersionState.StayQuestion(Now(), withSource: false) is var first
            && first.StartsWith("Stay on 1.10 for \"Staying\"?", StringComparison.Ordinal) && first.Contains("1.11 is not offered again", StringComparison.Ordinal)
            && !first.Contains("source code", StringComparison.Ordinal));

        RepoStore.SetSelected(id, v110);
        Check("stay on 1.10: 1.11 not offered again", "nothing", Offer());
        Released(v111);
        Check("... nor after another refresh", "nothing", Offer());

        Released(v112);
        Check("1.12 comes out: offered", "Update 1.12", Offer());
        Check("... in Update All too", 1, SourceSync.UpdateAllList([Now()], new DownloadSettings(true, false, false)).Count);
        Check("... the question now asks whether to still stay", true, VersionState.StayQuestion(Now(), withSource: true) is var second
            && second.StartsWith("Still stay on 1.10, the Selected version of \"Staying\"?", StringComparison.Ordinal)
            && second.Contains("1.12 is not offered again", StringComparison.Ordinal) && second.Contains("New source code is still offered", StringComparison.Ordinal));

        Repo before = Now();
        RepoStore.SetSelected(id, v110);
        Check("still stay: 1.12 not offered again", "nothing", Offer());
        RepoStore.RestoreSelected(id, before.Selected, before.StayedOver);
        Check("... undone with Back: offered again", "Update 1.12", Offer());
        RepoStore.SetSelected(id, v110);
        Released(v111);
        Check("1.12 removed from the site, 1.11 the newest again: not offered", "nothing", Offer());

        // The source code goes its own way.
        Repo withSource = Now();
        withSource.FullSource = true;
        withSource.Source = new SourceState("aaa1", null, "main");
        withSource.SourceLatest = "bbb2";
        var settings = new DownloadSettings(true, false, false);
        Check("staying, with new source code: that is offered, the release not", "False|True|True",
            $"{SourceSync.ReleaseDue(withSource, settings)}|{SourceSync.Pending(withSource, everyRepo: false)}|{SourceSync.HasUpdate(withSource, settings)}");

        // The Selected version itself first: not on disk yet, or deleted.
        Released(v113);
        Repo deleted = Now();
        deleted.CurrentGone = true;
        Check("its files deleted: the Selected version again, not the newer one", "Redownload 1.10",
            $"{VersionState.StatusOf(deleted)} {VersionState.Target(deleted)?.Tag}");
        Repo other = Now();
        other.Current = v111;
        Check("another version selected and not downloaded yet: that one first", "Update 1.10", $"{VersionState.StatusOf(other)} {VersionState.Target(other)?.Tag}");

        // Taken after all: the repo follows Latest again, and the old version is not offered back.
        Check("1.13 comes out: offered", "Update 1.13", Offer());
        string zip = Path.Combine(folder, "app (1.13).zip");
        Downloader.Finish(Now(), folder, [(Touch(zip + ".part", "new"), zip)], v113, redownload: false);
        Check("taken: on it, nothing selected, nothing offered", "1.13|||nothing", $"{Now().Current?.Tag}|{Now().Selected?.Tag}|{Now().StayedOver?.Tag}|{Offer()}");

        // The version on disk downloaded again changes nothing of the choice.
        RepoStore.SetSelected(id, v113);
        Downloader.Finish(Now(), folder, [(Touch(zip + ".part", "again"), zip)], v113, redownload: true);
        Check("redownloaded: still selected", "1.13", Now().Selected?.Tag);

        // No release known when it was chosen (only pre-releases, ignored): the first one is news.
        RepoStore.RestoreSelected(id, v110, null);
        RepoStore.SetCurrent(id, v110, []);
        Check("none known when chosen: the first release is offered", "Update 1.13", Offer());

        // A database from before: the Latest known then counts as turned down.
        using (SqliteConnection connection = Database.Open())
        {
            using SqliteCommand drop = connection.CreateCommand();
            drop.CommandText = "ALTER TABLE Repos DROP COLUMN StayedTag";
            drop.ExecuteNonQuery();
        }

        Database.Prepare();
        Check("selected before this existed: nothing offered at once", "1.13|nothing", $"{Now().StayedOver?.Tag}|{Offer()}");
        Released(V("1.14", 5));
        Check("... the next release is", "Update 1.14", Offer());

        RepoStore.Delete(id);
        Directory.Delete(folder, recursive: true);
    }

    private sealed record Stop(UpdateStep Step, bool Auto = false, bool Started = false) : IUpdateItem;

    /// <summary>Back in Update All and Download All: which repository it returns to, and what comes after it.</summary>
    private static void TestUpdateWalk()
    {
        Section("Going back in Update All");

        // The last one is on screen; the ones before it as said.
        static int Back(params Stop[] before) => UpdateWalk.Previous([.. before, new Stop(UpdateStep.Choosing), new Stop(UpdateStep.Pending)], before.Length);

        var waiting = new Stop(UpdateStep.Waiting);
        var downloading = new Stop(UpdateStep.Downloading, Started: true);
        var updated = new Stop(UpdateStep.Updated, Started: true);
        var auto = new Stop(UpdateStep.Waiting, Auto: true);

        Check("on the first repository: nowhere to go back to", -1, Back());
        Check("the one before still waits: back to it", 1, Back(updated, waiting));
        Check("... downloading: no", -1, Back(downloading));
        Check("... downloaded: no, not even to one before it", -1, Back(new Stop(UpdateStep.Ignored), updated));
        Check("... ignored, or kept on its version: yes", "0|0", $"{Back(new Stop(UpdateStep.Ignored))}|{Back(new Stop(UpdateStep.Kept))}");
        Check("... its download started and failed: no", -1, Back(new Stop(UpdateStep.Failed, Started: true)));
        Check("... its files could not even be loaded: yes, nothing started", 0, Back(new Stop(UpdateStep.Failed)));
        Check("source code taken automatically in between: passed over", 0, Back(waiting, auto, auto));
        Check("... and the one stopped at already downloading: no", -1, Back(downloading, auto));
        Check("every repository gone through: no", -1, UpdateWalk.Previous([waiting, waiting], 2));
        Check("the window just opened: no", -1, UpdateWalk.Previous([new Stop(UpdateStep.Pending)], -1));

        // Moving on after going back.
        Check("the window opens on the first", 0, UpdateWalk.Next([new Stop(UpdateStep.Pending)], -1));
        Check("after Back: the one left comes next again", 1, UpdateWalk.Next([waiting, new Stop(UpdateStep.Pending)], 0));
        Check("... past the ones taken automatically, still waiting or done", 3,
            UpdateWalk.Next([waiting, auto, new Stop(UpdateStep.Updated, Auto: true, Started: true), new Stop(UpdateStep.Pending)], 0));
        Check("... none left: past the end", 2, UpdateWalk.Next([waiting, auto], 0));
    }

    private static void TestGoneFiles()
    {
        Section("Files deleted from the disk");

        Site github = SiteStore.List().First(s => s.Host == "github.com");
        var repo = new Repo { Name = "Gone", SiteId = github.Id, Path = "gone/app", Folder = "GoneTest", KeepPrevious = true };
        RepoStore.Save(repo);
        string folder = DownloadPaths.RepoFolder(repo, []);
        var v1 = new VersionRef("v1", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), VersionKind.Release);
        var v2 = new VersionRef("v2", new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero), VersionKind.Release);
        string zip = Touch(Path.Combine(folder, "app (v1).zip"));
        string tar = Touch(Path.Combine(folder, "app (v1).tar.gz"));
        RepoStore.SetCurrent(repo.Id, v1, [DownloadPaths.ToRelative(zip), DownloadPaths.ToRelative(tar)]);

        Check("both files there: not gone", false, FileCheck.CurrentGone(RepoStore.Get(repo.Id)!));
        File.Delete(tar);
        Check("one left: the user kept it, not gone", false, FileCheck.CurrentGone(RepoStore.Get(repo.Id)!));
        File.Delete(zip);
        Repo deleted = RepoStore.Get(repo.Id)!;
        Check("both deleted: gone", true, FileCheck.CurrentGone(deleted));
        Directory.Delete(folder, recursive: true);
        Check("its folder deleted too: gone", true, FileCheck.CurrentGone(deleted));
        Check("nothing downloaded: not gone", false, FileCheck.CurrentGone(new Repo { CurrentFiles = deleted.CurrentFiles }));
        Check("no file recorded, nothing decided: not gone", false, FileCheck.CurrentGone(new Repo { Current = v1 }));
        Check("no file recorded, marked deleted (Forget Missing Files): stays gone", true,
            FileCheck.CurrentGone(new Repo { Current = v1, CurrentGone = true }));

        string absent = Path.Combine(AppPaths.BaseDir, "GoneRoot", "not there");

        try
        {
            // The download folder not there (its drive not connected): nothing said about the files in it.
            DownloadRoot.SetCustom(absent);
            Check("download folder not there: not gone", false,
                FileCheck.CurrentGone(new Repo { Current = v1, CurrentFiles = [Path.Combine(absent, "X", "app (v1).zip")] }));
        }
        finally
        {
            DownloadRoot.SetCustom(null);
        }

        // A custom folder on a drive that is not connected.
        if (Enumerable.Range('D', 23).Select(c => $"{(char)c}:\\").FirstOrDefault(d => !Directory.Exists(d)) is { } noDrive)
        {
            Check("a custom folder's drive not there: not gone", false,
                FileCheck.CurrentGone(new Repo { Current = v1, CurrentFiles = [noDrive + @"Games\app (v1).zip"] }));
        }

        // Saved by Refresh only over the files it looked at; cleared by a download.
        RepoStore.SetCurrentGone(repo.Id, true, deleted.CurrentFiles);
        Check("saved and read back", true, RepoStore.Get(repo.Id)!.CurrentGone);
        RepoStore.SetCurrentGone(repo.Id, false, ["other (v0).zip"]);
        Check("not saved over files recorded since (a download meanwhile)", true, RepoStore.Get(repo.Id)!.CurrentGone);

        // The same version downloaded again: replaced, not kept beside itself, though Keep previous versions is on.
        string part = Touch(Path.Combine(folder, "app (v1).zip.part"), "again");
        List<string> warnings = Downloader.Finish(RepoStore.Get(repo.Id)!, folder, [(part, zip)], v1, redownload: true);
        Repo again = RepoStore.Get(repo.Id)!;
        Check("downloaded again: no warnings", 0, warnings.Count);
        Check("... no longer gone", false, again.CurrentGone);
        Check("... its file there and recorded", $"True|{DownloadPaths.ToRelative(zip)}", $"{File.Exists(zip)}|{string.Join("|", again.CurrentFiles)}");
        Check("... no previous version kept of itself", 0, RepoStore.PreviousVersions(repo.Id).Count);

        // A newer version over deleted files: nothing of the old one is kept.
        File.Delete(zip);
        RepoStore.SetCurrentGone(repo.Id, true, again.CurrentFiles);
        string newZip = Path.Combine(folder, "app (v2).zip");
        warnings = Downloader.Finish(RepoStore.Get(repo.Id)!, folder, [(Touch(newZip + ".part", "v2"), newZip)], v2, redownload: false);
        Repo newer = RepoStore.Get(repo.Id)!;
        Check("newer version over deleted files: Current, not gone", "v2|False", $"{newer.Current?.Tag}|{newer.CurrentGone}");
        Check("... no kept version without files", 0, RepoStore.PreviousVersions(repo.Id).Count);

        // Forget Missing Files: every file of Current forgotten marks it deleted, to download again.
        File.Delete(newZip);
        var missing = new MissingFile(repo.Id, repo.Name, "v2", DownloadPaths.ToRelative(newZip));
        FileCheck.ForgetMissing([missing]);
        Repo forgotten = RepoStore.Get(repo.Id)!;
        Check("all of Current forgotten: version kept, deleted", "v2|True", $"{forgotten.Current?.Tag}|{forgotten.CurrentGone}");
        Check("... its files still on record", DownloadPaths.ToRelative(newZip), string.Join("|", forgotten.CurrentFiles));
        Check("... so its download ticks them again", "app.zip",
            string.Join("|", DownloadPaths.PreChecked([new("app.zip", 1, "u"), new("app-linux.tar.gz", 1, "u")], "v2", forgotten.CurrentFiles, "v2")));
        Check("... Check Files does not list them again", 0, FileCheck.Run().Missing.Count(m => m.RepoId == repo.Id));
        Check("... Refresh keeps it deleted", true, FileCheck.CurrentGone(forgotten));
        Check("... and offers it again", RepoStatus.Redownload,
            VersionState.StatusOf(new Repo { Path = "o/r", Latest = v2, CheckedAt = DateTimeOffset.Now, Current = forgotten.Current, CurrentGone = true }));
        Check("... with a newer version out, offers that", RepoStatus.Redownload,
            VersionState.StatusOf(new Repo { Path = "o/r", Latest = v2, CheckedAt = DateTimeOffset.Now, Current = v1, CurrentGone = true }));

        // Its folder renamed, or a Bulk Download of older versions: no file on record still, the mark stays.
        RepoStore.SetFiles(repo.Id, [], []);
        Check("files written again, none on record: still deleted", true, RepoStore.Get(repo.Id)!.CurrentGone);
        RepoStore.SetFiles(repo.Id, [DownloadPaths.ToRelative(newZip)], []);
        Check("a file on record again: Refresh looks anew", false, RepoStore.Get(repo.Id)!.CurrentGone);

        // Only part of Current forgotten: the user kept the rest, not deleted.
        string keptZip = Touch(Path.Combine(folder, "app (v2) win.zip"));
        RepoStore.SetCurrent(repo.Id, v2, [DownloadPaths.ToRelative(newZip), DownloadPaths.ToRelative(keptZip)]);
        FileCheck.ForgetMissing([missing]);
        Repo partly = RepoStore.Get(repo.Id)!;
        Check("part of Current forgotten: not deleted", "1|False", $"{partly.CurrentFiles.Count}|{partly.CurrentGone}");

        // Nothing of Current forgotten (only a kept version's file): not deleted.
        RepoStore.SetCurrent(repo.Id, v2, [DownloadPaths.ToRelative(keptZip)]);
        FileCheck.ForgetMissing([new MissingFile(repo.Id, repo.Name, "v1", DownloadPaths.ToRelative(zip))]);
        Check("a kept version's file forgotten: Current not deleted", false, RepoStore.Get(repo.Id)!.CurrentGone);

        // Forgotten before Forget marked versions deleted: a version with no file on record and no mark.
        File.Delete(keptZip);
        RepoStore.SetCurrent(repo.Id, v2, []);
        Repo unmarked = RepoStore.Get(repo.Id)!;
        var releasesOn = new DownloadSettings(Releases: true, ShowSource: false, FullSource: false);
        var releasesOff = new DownloadSettings(Releases: false, ShowSource: false, FullSource: false);
        Check("no file on record, no mark: asked about", true, FileCheck.NoFilesOnRecord(unmarked, releasesOn));
        Check("... not when its releases are not downloaded", false, FileCheck.NoFilesOnRecord(unmarked, releasesOff));
        unmarked.DownloadReleases = true;
        Check("... but when this repository's own setting downloads them", true, FileCheck.NoFilesOnRecord(unmarked, releasesOff));
        Check("... not when marked deleted already", false, FileCheck.NoFilesOnRecord(new Repo { Current = v2, CurrentGone = true }, releasesOn));
        Check("... not with no version", false, FileCheck.NoFilesOnRecord(new Repo(), releasesOn));

        // Its labeled file is in its folder after all: Check Files records it, nothing to ask.
        Touch(newZip);
        Check("labeled file in its folder: recorded, not listed", 0, FileCheck.Run().Missing.Count(m => m.RepoId == repo.Id));
        Check("... it is Current's file now", DownloadPaths.ToRelative(newZip), string.Join("|", RepoStore.Get(repo.Id)!.CurrentFiles));

        File.Delete(newZip);
        RepoStore.SetCurrent(repo.Id, v2, []);
        FileCheckResult check = FileCheck.Run();
        List<MissingFile> listed = [.. check.Missing.Where(m => m.RepoId == repo.Id)];
        Check("Check Files lists the version with the missing files", 1, listed.Count(m => m.NoFiles));
        Check("... said as such", $"Gone v2: no files on record ({DownloadPaths.ToRelative(folder)}{Path.DirectorySeparatorChar})", listed[0].Text);
        Check("... counted apart from the missing files", 0, listed.Count(m => !m.NoFiles));

        FileCheck.ForgetMissing(listed);
        Repo offered = RepoStore.Get(repo.Id)!;
        Check("Forget Missing Files: offered for download again", "v2|0|True", $"{offered.Current?.Tag}|{offered.CurrentFiles.Count}|{offered.CurrentGone}");
        Check("... no longer listed", 0, FileCheck.Run().Missing.Count(m => m.RepoId == repo.Id));

        RepoStore.Delete(repo.Id);
        Directory.Delete(folder, recursive: true);
    }

    private static void TestFileCheck()
    {
        Section("Check Files");

        // ----- labels read back from names -----

        Check("label", "v1.2", DownloadPaths.ReadLabel("app (v1.2).zip")?.Tag);
        Check("label without extension", "v1.2.3", DownloadPaths.ReadLabel("app (v1.2.3)")?.Tag);
        Check("label before a double extension", "v1", DownloadPaths.ReadLabel("app (v1).tar.gz")?.Tag);
        Check("earlier build under the same tag: tag", "nightly", DownloadPaths.ReadLabel("app (nightly, 2).zip")?.Tag);
        Check("earlier build under the same tag: copy", 2, DownloadPaths.ReadLabel("app (nightly, 2).zip")?.Counter);
        Check("only the last parentheses", "v1", DownloadPaths.ReadLabel("app (x64) (v1).zip")?.Tag);
        Check("no label", null, DownloadPaths.ReadLabel("app.zip"));
        Check("a download under way is not one", null, DownloadPaths.ReadLabel("app (v1).zip.part"));
        Check("README.md", null, DownloadPaths.ReadLabel("README.md"));
        Check("what LabeledName writes, read back", "release_1",
            DownloadPaths.ReadLabel(DownloadPaths.LabeledName("app.zip", "release/1"))?.Tag);

        Check("same shape: versions", FileCheck.Shape("v2.2.0"), FileCheck.Shape("v2.0.2"));
        Check("same shape: commits", FileCheck.Shape("7fd1a60"), FileCheck.Shape("a1b2c3d"));
        Require("other shape: x64 is no version like v2.2.0", FileCheck.Shape("x64") != FileCheck.Shape("v2.2.0"));

        // ----- earlier downloads recorded -----

        Site github = SiteStore.List().First(s => s.Host == "github.com");
        var repo = new Repo { Name = "Checked", SiteId = github.Id, Path = "check/app", Folder = "Checked", KeepPrevious = true };
        RepoStore.Save(repo);
        string folder = DownloadPaths.RepoFolder(repo, []);

        string Dated(string path, int month)
        {
            Touch(path);
            File.SetLastWriteTimeUtc(path, new DateTime(2026, month, 1, 0, 0, 0, DateTimeKind.Utc));
            return path;
        }

        string current = Dated(Path.Combine(folder, "app (v2.0.0).zip"), 5);
        RepoStore.SetCurrent(repo.Id, new VersionRef("v2.0.0", null, VersionKind.Release), [DownloadPaths.ToRelative(current)]);

        string currentTar = Dated(Path.Combine(folder, "app (v2.0.0).tar.gz"), 5);
        string v1 = Dated(Path.Combine(folder, "app (v1.0.0).zip"), 1);
        string v15 = Dated(Path.Combine(folder, "Old", "app (v1.5.0).zip"), 2);
        string sameTag = Dated(Path.Combine(folder, "Old", "app (v2.0.0, 2).zip"), 3);
        string[] theirs =
        [
            Touch(Path.Combine(folder, "notes (2).txt")),
            Touch(Path.Combine(folder, "Setup (x64).exe")),
            Touch(Path.Combine(folder, "README.md")),
            Touch(Path.Combine(folder, "save.dat")),
            Touch(Path.Combine(folder, "extracted", "game (v9.9.9).exe"))
        ];

        Check("files recorded: 1 of the current version, 3 earlier", 4, FileCheck.AdoptOnce());
        Repo adopted = RepoStore.Get(repo.Id)!;
        Check("current version's other file joins it", true,
            adopted.CurrentFiles.Contains(DownloadPaths.ToRelative(currentTar), StringComparer.OrdinalIgnoreCase));
        Check("earlier versions kept, oldest first", "v1.0.0,v1.5.0,v2.0.0, 2",
            string.Join(",", RepoStore.PreviousVersions(repo.Id).Select(v => v.Version.Tag)));
        Check("the one in Old recorded where it is", DownloadPaths.ToRelative(v15), RepoStore.PreviousVersions(repo.Id)[1].Files[0]);

        var all = new HashSet<string>(
            adopted.CurrentFiles.Concat(RepoStore.PreviousVersions(repo.Id).SelectMany(v => v.Files)).Select(DownloadPaths.ToAbsolute),
            StringComparer.OrdinalIgnoreCase);
        Check("the user's files are not recorded (never deleted by an update)", 0, theirs.Count(all.Contains));
        Check("only once", 0, FileCheck.AdoptOnce());
        Check("nothing new the next time", 0, FileCheck.AdoptDownloads());

        // ----- loose, missing -----

        long tree = FilterStore.Add(null, "CheckTree");
        string stray = Touch(AppsPath("CheckTree", "Stray.txt"));
        string goneRepo = AppsPath("CheckTree", "Deleted repo");
        Touch(Path.Combine(goneRepo, "x (v1).zip"));
        Touch(Path.Combine(goneRepo, "README.md"));
        string desktop = Touch(AppsPath("CheckTree", "desktop.ini"));
        File.SetAttributes(desktop, FileAttributes.Hidden | FileAttributes.System);

        // A repo whose file is still where an older Folder name put it.
        var moved = new Repo { Name = "Moved", SiteId = github.Id, Path = "check/moved", Folder = "New name", FilterId = tree };
        RepoStore.Save(moved);
        string oldPlace = Touch(AppsPath("CheckStale", "Old name", "m (v1).zip"));
        string leftBehind = Touch(AppsPath("CheckStale", "Old name", "README.md"));
        RepoStore.SetCurrent(moved.Id, new VersionRef("v1", null, VersionKind.Release), [DownloadPaths.ToRelative(oldPlace)]);

        File.Delete(v1);
        File.Delete(currentTar);

        FileCheckResult result = FileCheck.Run();
        var missing = result.Missing.Where(m => m.RepoId == repo.Id).ToList();
        Check("missing: the two deleted files", "v1.0.0 app (v1.0.0).zip|v2.0.0 app (v2.0.0).tar.gz",
            string.Join("|", missing.Select(m => $"{m.Version} {Path.GetFileName(m.Path)}").Order(StringComparer.Ordinal)));
        Check("missing: named after the repo", "Checked", missing[0].RepoName);
        Require($"files counted: {result.Checked}", result.Checked >= 6);

        bool IsLoose(string path) => result.Loose.Contains(Path.GetFullPath(path), StringComparer.OrdinalIgnoreCase);
        Check("loose: a file in a tree folder", true, IsLoose(stray));
        Check("loose: a folder of no repo, listed whole", true, IsLoose(goneRepo));
        Check("loose: not file by file", false, IsLoose(Path.Combine(goneRepo, "README.md")));
        Check("loose: a file left beside a recorded one in an old place", true, IsLoose(leftBehind));
        Check("not loose: the recorded file in the old place", false, IsLoose(oldPlace));
        Check("not loose: a tree folder", false, IsLoose(AppsPath("CheckTree")));
        Check("not loose: anything inside a repo's folder", 0, result.Loose.Count(p => p.StartsWith(folder, StringComparison.OrdinalIgnoreCase)));
        Check("not loose: Windows' desktop.ini", false, IsLoose(desktop));

        FileCheck.ForgetMissing(missing);
        Check("forgotten: no longer missing", 0, FileCheck.Run().Missing.Count(m => m.RepoId == repo.Id));
        Check("forgotten: the version left with no file is gone", "v1.5.0,v2.0.0, 2",
            string.Join(",", RepoStore.PreviousVersions(repo.Id).Select(v => v.Version.Tag)));
        Check("forgotten: current version kept", "v2.0.0", RepoStore.Get(repo.Id)!.Current?.Tag);
        Check("forgotten: its file still there kept", 1, RepoStore.Get(repo.Id)!.CurrentFiles.Count);
        Check("forgotten: one file of it left, not deleted", false, RepoStore.Get(repo.Id)!.CurrentGone);

        RepoStore.Delete(repo.Id);
        RepoStore.Delete(moved.Id);
        FilterStore.Delete(tree);
    }

    /// <summary>"Use custom download folder": where downloads go, and moving them from one folder to another.</summary>
    private static void TestDownloadRoot()
    {
        Section("Custom download folder");

        string Under(string root, params string[] parts) => Path.Combine([root, .. parts]);

        Check("Apps by default", AppPaths.AppsDir, DownloadRoot.Current);
        Check("no custom folder by default", null, DownloadRoot.Custom());

        string outside = Path.Combine(Path.GetTempPath(), "Git-Sync tests", "Custom");
        Check("path in Git-Sync's folder saved relative", @"Apps\Games\x.zip", DownloadPaths.ToRelative(AppsPath("Games", "x.zip")));
        Check("path outside it saved whole", Under(outside, "x.zip"), DownloadPaths.ToRelative(Under(outside, "x.zip")));
        Check("and read back", Under(outside, "x.zip"), DownloadPaths.ToAbsolute(DownloadPaths.ToRelative(Under(outside, "x.zip"))));

        // ----- which folders can be chosen -----

        Require("the same folder refused", DownloadRoot.Problem(AppPaths.AppsDir, AppPaths.AppsDir) is not null);
        Require("a folder inside the current one refused", DownloadRoot.Problem(AppsPath("Games"), AppPaths.AppsDir) is not null);
        Require("Git-Sync's own folder refused", DownloadRoot.Problem(AppPaths.BaseDir, AppPaths.AppsDir) is not null);
        Require("a folder around Git-Sync's refused", DownloadRoot.Problem(Path.GetDirectoryName(AppPaths.BaseDir)!, AppPaths.AppsDir) is not null);
        Check("another folder accepted", null, DownloadRoot.Problem(outside, AppPaths.AppsDir));
        Check("back to Apps accepted", null, DownloadRoot.Problem(AppPaths.AppsDir, outside));

        // ----- the setting -----

        try
        {
            DownloadRoot.SetCustom(outside);
            Check("custom folder in use", outside, DownloadRoot.Current);
            Check("repo folders under it", Under(outside, "Ky"), DownloadPaths.RepoFolder(new Repo { Folder = "Ky" }, []));
            Check("deleting allowed inside it", true, DownloadPaths.IsInsideDownloads(Under(outside, "Ky", "a.zip")));
            Check("and no longer in Apps", false, DownloadPaths.IsInsideDownloads(AppsPath("Ky", "a.zip")));

            DownloadRoot.SetCustom(null);
            Check("unticked: back to Apps", AppPaths.AppsDir, DownloadRoot.Current);
            Check("unticked: the folder forgotten", null, DownloadRoot.Custom());
        }
        finally
        {
            DownloadRoot.SetCustom(null);
        }

        // ----- moving everything, same drive -----

        string a = Path.Combine(AppPaths.BaseDir, "RootTest", "A");
        string b = Path.Combine(AppPaths.BaseDir, "RootTest", "B");
        Touch(Under(a, "Games", "PC", "Ky", "ky (v1).zip"), "ky");
        Touch(Under(a, "Games", "PC", "Ky", "Old", "ky (v0).zip"), "old ky");
        Touch(Under(a, "loose.txt"), "loose");

        Check("nothing in the way", 0, FolderTransfer.Conflicts(a, b).Count);
        Check("same drive: nothing left behind", 0, FolderTransfer.MoveContents(a, b, null).Count);
        Check("same drive: folders keep their places", "ky", File.ReadAllText(Under(b, "Games", "PC", "Ky", "ky (v1).zip")));
        Check("same drive: subfolders too", "old ky", File.ReadAllText(Under(b, "Games", "PC", "Ky", "Old", "ky (v0).zip")));
        Check("same drive: loose files too", "loose", File.ReadAllText(Under(b, "loose.txt")));
        Check("same drive: old folder emptied", false, FolderTransfer.HasContent(a));

        Touch(Under(a, "Games", "other.txt"));
        Check("a name the target has is in the way", "Games", string.Join("|", FolderTransfer.Conflicts(a, b)));

        // ----- moving by copying (another drive) -----

        string c = Path.Combine(AppPaths.BaseDir, "RootTest", "C");
        string dated = Under(b, "Games", "PC", "Ky", "ky (v1).zip");
        File.SetLastWriteTimeUtc(dated, new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc));
        var reports = new List<(long Done, long Total)>();
        Check("copied: nothing left behind", 0, FolderTransfer.MoveContents(b, c, new Recorder(reports), alwaysCopy: true).Count);
        Check("copied: files there", "old ky", File.ReadAllText(Under(c, "Games", "PC", "Ky", "Old", "ky (v0).zip")));
        Check("copied: dates kept (earlier downloads are told apart by them)", new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc),
            File.GetLastWriteTimeUtc(Under(c, "Games", "PC", "Ky", "ky (v1).zip")));
        Check("copied: originals deleted", false, FolderTransfer.HasContent(b));
        Check("copied: progress ends at the total", true, reports.Count > 0 && reports[^1].Done == reports[^1].Total);

        // A file that cannot be read: nothing is copied, nothing deleted.
        string held = Under(c, "Games", "PC", "Ky", "ky (v1).zip");

        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            try
            {
                FolderTransfer.MoveContents(c, b, null, alwaysCopy: true);
                Check("copy with a file in use", "an error", "no error");
            }
            catch (IOException)
            {
                Check("copy with a file in use: nothing left in the target", false,
                    Directory.Exists(b) && Directory.EnumerateFiles(b, "*", SearchOption.AllDirectories).Any());
                Check("copy with a file in use: everything still at the source", true, File.Exists(Under(c, "loose.txt")) && File.Exists(held));
            }
        }

        // Renamed on the same drive, with a folder in use: what moved comes back.
        string first = Touch(Under(c, "A-free", "f.txt"));

        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            try
            {
                FolderTransfer.MoveContents(c, b, null);
                Check("rename with a folder in use", "an error", "no error");
            }
            catch (IOException)
            {
                Check("rename with a folder in use: the one moved first is back", true, File.Exists(first));
                Check("rename with a folder in use: target left empty", false, FolderTransfer.HasContent(b));
            }
        }

        // To a real other drive, when the temp folder is on one.
        string tempRoot = Path.GetPathRoot(Path.GetTempPath())!;

        if (!string.Equals(tempRoot, Path.GetPathRoot(AppPaths.BaseDir), StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.Exists(outside))
            {
                Directory.Delete(outside, recursive: true);
            }

            Check($"to drive {tempRoot}: moved", 0, FolderTransfer.MoveContents(c, outside, null).Count);
            Check($"to drive {tempRoot}: files there", "old ky", File.ReadAllText(Under(outside, "Games", "PC", "Ky", "Old", "ky (v0).zip")));
            Check($"to drive {tempRoot}: originals gone", false, FolderTransfer.HasContent(c));
            Directory.Delete(outside, recursive: true);
        }
        else
        {
            Console.WriteLine("       (the temp folder is on the same drive: no move to another drive tested)");
        }

        // ----- the records -----

        Site github = SiteStore.List().First(s => s.Host == "github.com");
        var repo = new Repo { Name = "Rooted", SiteId = github.Id, Path = "root/test", Folder = "Rooted", KeepPrevious = true };
        RepoStore.Save(repo);
        string file = Touch(AppsPath("Rooted", "r (v2).zip"));
        string kept = Touch(AppsPath("Rooted", "Old", "r (v1).zip"));
        RepoStore.SetCurrent(repo.Id, new VersionRef("v2", null, VersionKind.Release), [DownloadPaths.ToRelative(file)],
            [new PreviousVersion(new VersionRef("v1", null, VersionKind.Release), [DownloadPaths.ToRelative(kept)])]);

        var moves = new PathMoves();
        moves.Add(AppPaths.AppsDir, outside);
        RepoStore.ApplyMoves(moves);
        Check("records follow to a folder outside Git-Sync's, saved whole", Under(outside, "Rooted", "r (v2).zip"), RepoStore.Get(repo.Id)!.CurrentFiles[0]);
        Check("kept versions too", Under(outside, "Rooted", "Old", "r (v1).zip"), RepoStore.PreviousVersions(repo.Id)[0].Files[0]);

        try
        {
            // The custom folder's drive not connected: nothing is reported missing.
            DownloadRoot.SetCustom(Path.Combine(outside, "not there"));
            Check("folder not found: the check says so", true, FileCheck.Run().RootMissing);
        }
        finally
        {
            DownloadRoot.SetCustom(null);
        }

        RepoStore.ForgetFilesUnder(outside);
        Check("left behind: no file recorded any more", 0, RepoStore.Get(repo.Id)!.CurrentFiles.Count);
        Check("left behind: no kept version", 0, RepoStore.PreviousVersions(repo.Id).Count);
        Check("left behind: the version itself stays", "v2", RepoStore.Get(repo.Id)!.Current?.Tag);
        Check("left behind: still up to date, not downloaded again", "False|False",
            $"{RepoStore.Get(repo.Id)!.CurrentGone}|{FileCheck.CurrentGone(RepoStore.Get(repo.Id)!)}");

        RepoStore.Delete(repo.Id);
        Directory.Delete(Path.Combine(AppPaths.BaseDir, "RootTest"), recursive: true);
    }

    /// <summary>Keeps every report as it is made; Progress&lt;T&gt; would deliver them later, on another thread.</summary>
    private sealed class Recorder(List<(long Done, long Total)> reports) : IProgress<(long Done, long Total)>
    {
        public void Report((long Done, long Total) value) => reports.Add(value);
    }

    /// <summary>Subfolders in a repo's Folder, and a repo's own "Custom folder" anywhere.</summary>
    /// <summary>
    /// A folder of its own for a new repo, or one moved to another filter:
    /// "Name - repo", then "Name - repo 2", "3"... (folder ids of SampleTree).
    /// </summary>
    private static void TestTakenFolders()
    {
        Section("A folder of its own");

        List<Repo> repos =
        [
            new() { Id = 1, Name = "Ky", Folder = "Ky - ky", FilterId = 3 },
            new() { Id = 2, Name = "Ky fork", Folder = "Ky - ky 2", FilterId = 3 },
            new() { Id = 3, Name = "Ky elsewhere", Folder = "Ky - ky", FilterId = 4 },
            new() { Id = 4, Name = "Keeper", Folder = "Keeper", FilterId = 6 },
            new() { Id = 5, Name = "Packed", Folder = @"Pack\Old\Inner", FilterId = 6 },
            new() { Id = 6, Name = "Nested", Folder = @"Utils\Ky", FilterId = 6 },
            new() { Id = 7, Name = "Own place", Folder = @"D:\Apps\Ky", FilterId = 6 }
        ];

        var taken = new TakenFolders(repos, SampleTree);

        Check("a free folder stays as it is", "Tool - tool", taken.Unique("Tool - tool", 3));
        Check("taken, and its 2 too: 3", "Ky - ky 3", taken.Unique("Ky - ky", 3));
        Check("taken once in this filter: 2", "Ky - ky 2", taken.Unique("Ky - ky", 4));
        Check("free in another filter", "Ky - ky", taken.Unique("Ky - ky", 5));
        Check("no filter is a place of its own", "Ky - ky", taken.Unique("Ky - ky", null));
        Check("any case is the same folder", "KY - KY 3", taken.Unique("KY - KY", 3));
        Check("inside another's Old: numbered", @"Keeper\Old 2", taken.Unique(@"Keeper\Old", 6));
        Check("another inside this one's Old: numbered", "Pack 2", taken.Unique("Pack", 6));
        Check("the number goes after the last subfolder", @"Utils\Ky 2", taken.Unique(@"Utils\Ky", 6));
        Check("a custom folder is numbered the same way", @"D:\Apps\Ky 2", taken.Unique(@"D:\Apps\Ky", 6));
        Check("nothing to number", string.Empty, taken.Unique(string.Empty, 3));

        // Agrees with the check Save makes, on every case above and a few more.
        string[] folders = ["Ky - ky", "Ky - ky 2", "ky - KY", "Tool - tool", "Keeper", @"Keeper\Old", @"Keeper\Old\Deep", "Keeper 2", "Pack", @"Pack\Old", "Utils", @"Utils\Ky", @"D:\Apps\Ky", @"D:\Apps"];
        long?[] filterIds = [3, 4, 5, 6, null];
        int disagreements = 0;

        foreach (string folder in folders)
        {
            foreach (long? filterId in filterIds)
            {
                string place = DownloadPaths.RepoFolder(new Repo { Folder = folder, FilterId = filterId }, SampleTree);

                if (taken.Clashes(place) != DownloadPaths.FolderConflict(place, repos, 0, SampleTree) is not null)
                {
                    disagreements++;
                    Console.WriteLine($"       disagrees on {place}");
                }
            }
        }

        Check("clashes exactly where Save refuses", 0, disagreements);

        taken.Add(DownloadPaths.RepoFolder(new Repo { Folder = "Ky - ky 3", FilterId = 3 }, SampleTree));
        Check("one added during an import counts at once", "Ky - ky 4", taken.Unique("Ky - ky", 3));

        // Folder still "Name - repo" (or numbered): Edit lets it follow the name.
        Check("the suggestion itself", true, TakenFolders.IsNumberedForm("Ky - ky", "Ky - ky"));
        Check("numbered", true, TakenFolders.IsNumberedForm("Ky - ky 2", "Ky - ky"));
        Check("numbered past 9", true, TakenFolders.IsNumberedForm("Ky - ky 12", "Ky - ky"));
        Check("1 is not a number Git-Sync gives", false, TakenFolders.IsNumberedForm("Ky - ky 1", "Ky - ky"));
        Check("02 is not either", false, TakenFolders.IsNumberedForm("Ky - ky 02", "Ky - ky"));
        Check("more than a number", false, TakenFolders.IsNumberedForm("Ky - ky 2b", "Ky - ky"));
        Check("typed by hand", false, TakenFolders.IsNumberedForm("Ky stuff", "Ky - ky"));
        Check("a longer name", false, TakenFolders.IsNumberedForm("Ky - kyx", "Ky - ky"));

        // Thousands of repos: the Add window asks on every key typed in Name.
        List<Repo> many = [.. Enumerable.Range(0, 3000).Select(n => new Repo { Id = n + 1, Name = $"R {n}", Folder = $"R {n}", FilterId = 3 })];
        var clock = Stopwatch.StartNew();
        var big = new TakenFolders(many, SampleTree);
        string unique = string.Empty;

        for (int i = 0; i < 200; i++)
        {
            unique = big.Unique("R 7", 3);
        }

        clock.Stop();
        Check("3,000 repos: numbered right", "R 7 2", unique);
        Require($"3,000 repos and 200 questions take well under a second ({clock.ElapsedMilliseconds} ms)", clock.ElapsedMilliseconds < 1000);
    }

    private static void TestRepoFolders()
    {
        Section("Repo folders: subfolders and custom folders");

        Check("one name", true, DownloadPaths.IsValidFolderPath("Ky"));
        Check("subfolders with \\", true, DownloadPaths.IsValidFolderPath(@"Emulators\Ky"));
        Check("subfolders with /", true, DownloadPaths.IsValidFolderPath("Emulators/Ky"));
        Check("spaces around the names", true, DownloadPaths.IsValidFolderPath(" Emulators / Ky "));
        Check("empty part refused", false, DownloadPaths.IsValidFolderPath(@"Emulators\\Ky"));
        Check("leading \\ refused", false, DownloadPaths.IsValidFolderPath(@"\Ky"));
        Check("trailing \\ refused", false, DownloadPaths.IsValidFolderPath(@"Ky\"));
        Check(".. refused", false, DownloadPaths.IsValidFolderPath(@"..\Ky"));
        Check("a drive refused without Custom folder", false, DownloadPaths.IsValidFolderPath(@"C:\Ky"));
        Check("a reserved name refused", false, DownloadPaths.IsValidFolderPath(@"Emulators\CON"));
        Check("saved with \\", @"Emulators\Ky", DownloadPaths.NormalizeFolder(" Emulators / Ky "));
        Check("full path saved without the last \\", @"D:\Emulators\Ky", DownloadPaths.NormalizeFolder(@"D:\Emulators\Ky\"));

        Check("subfolders inside the filter's folder", Path.Combine(AppPaths.AppsDir, "Emulators", "Retro", "Ky"),
            DownloadPaths.RepoFolder(new Repo { Folder = @"Retro\Ky", FilterId = 6 }, SampleTree));
        Check("a full path is a custom folder", true, DownloadPaths.IsCustomFolder(@"D:\Emulators\Ky"));
        Check("a name is not", false, DownloadPaths.IsCustomFolder("Ky"));
        Check("a custom folder is used as it is, whatever the filter", @"D:\Emulators\Ky",
            DownloadPaths.RepoFolder(new Repo { Folder = @"D:\Emulators\Ky", FilterId = 6 }, SampleTree));

        // ----- which custom folders -----

        Require("not a full path", DownloadPaths.CustomFolderProblem("Ky") is not null);
        Require("a whole drive refused", DownloadPaths.CustomFolderProblem(@"D:\")?.Contains("drive") == true);
        Require("Git-Sync's folder refused", DownloadPaths.CustomFolderProblem(AppPaths.BaseDir) is not null);
        Require("a folder around Git-Sync's refused", DownloadPaths.CustomFolderProblem(Path.GetDirectoryName(AppPaths.BaseDir)!) is not null);
        Require("the download folder refused", DownloadPaths.CustomFolderProblem(AppPaths.AppsDir) is not null);
        Require("a bad name in the path refused", DownloadPaths.CustomFolderProblem(@"D:\Emu\a*b") is not null);
        Check("a folder elsewhere accepted", null, DownloadPaths.CustomFolderProblem(Path.Combine(Path.GetTempPath(), "Git-Sync tests", "Ky")));
        Check("a folder inside the download folder accepted", null, DownloadPaths.CustomFolderProblem(AppsPath("Special", "Ky")));

        // ----- one folder inside another -----

        Check("several subfolder levels", Path.Combine(AppPaths.AppsDir, "Emulators", "Retro", "Cores", "Arcade", "Ky"),
            DownloadPaths.RepoFolder(new Repo { Folder = "Retro/Cores/Arcade/Ky", FilterId = 6 }, SampleTree));
        Check("several levels saved", @"Retro\Cores\Arcade\Ky", DownloadPaths.NormalizeFolder("Retro/Cores/Arcade/Ky"));

        var emu = new Repo { Id = 1, Name = "Emu", Folder = "Emu", FilterId = 6 };
        var apart = new Repo { Id = 3, Name = "Apart", Folder = "Other", FilterId = 6 };
        List<Repo> repos = [emu, apart];
        string Folder(string folder) => DownloadPaths.RepoFolder(new Repo { Folder = folder, FilterId = 6 }, SampleTree);

        Check("inside another repo's folder: allowed", null, DownloadPaths.FolderConflict(Folder(@"Emu\Ky"), repos, 0, SampleTree));
        Check("several levels inside it: allowed", null, DownloadPaths.FolderConflict(Folder(@"Emu\Cores\Arcade\Ky"), repos, 0, SampleTree));
        Check("holding another repo's folder: allowed", null, DownloadPaths.FolderConflict(Folder(""), [apart], 0, SampleTree) is null
            ? null : "refused");
        Require("the very same folder: refused",
            DownloadPaths.FolderConflict(Folder("Emu"), repos, 0, SampleTree)?.Contains("already the folder of \"Emu\"") == true);
        Require("another repo's Old: refused",
            DownloadPaths.FolderConflict(Folder(@"Emu\Old"), repos, 0, SampleTree)?.Contains("\"Old\" folder of \"Emu\"") == true);
        Require("inside another repo's Old: refused", DownloadPaths.FolderConflict(Folder(@"Emu\Old\Ky"), repos, 0, SampleTree) is not null);
        Check("a folder named Old with no repo above it: allowed", null, DownloadPaths.FolderConflict(Folder(@"Other2\Old"), repos, 0, SampleTree));
        Require("holding another repo inside its own Old: refused",
            DownloadPaths.FolderConflict(Folder("Emu2"), [new Repo { Id = 5, Name = "In Old", Folder = @"Emu2\Old\X", FilterId = 6 }], 0, SampleTree)
                ?.Contains("this folder's \"Old\"") == true);
        Check("its own folder is no conflict", null, DownloadPaths.FolderConflict(Folder("Emu"), repos, emu.Id, SampleTree));

        // ----- moves -----

        string from = AppsPath("Folders", "Emu", "Ky");
        Touch(Path.Combine(from, "ky (v1).zip"));
        string own = Path.Combine(AppPaths.BaseDir, "OwnFolderTest", "Ky");
        Require("outside the download folder without a custom folder: refused", RepoFolderMove.Move(from, own) is not null);
        Check("to a custom folder: moved", null, RepoFolderMove.Move(from, own, anywhere: true));
        Check("the file there", true, File.Exists(Path.Combine(own, "ky (v1).zip")));
        RepoFolderMove.RemoveEmptyParents(from, AppsPath("Folders"));
        Check("the subfolder left empty goes", false, Directory.Exists(AppsPath("Folders", "Emu")));
        Check("up to the filter's folder, which stays", true, Directory.Exists(AppsPath("Folders")));
        // To a custom folder on another drive, when the temp folder is on one: copied, then deleted.
        string otherDrive = Path.Combine(Path.GetTempPath(), "Git-Sync tests", "Own Ky");

        if (!string.Equals(Path.GetPathRoot(otherDrive), Path.GetPathRoot(own), StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.Exists(otherDrive))
            {
                Directory.Delete(otherDrive, recursive: true);
            }

            Check("to another drive: moved", null, RepoFolderMove.Move(own, otherDrive, anywhere: true));
            Check("to another drive: the file there", true, File.Exists(Path.Combine(otherDrive, "ky (v1).zip")));
            Check("to another drive: nothing left at the old place", false, Directory.Exists(own));
            Check("and back", null, RepoFolderMove.Move(otherDrive, own, anywhere: true));
            Check("back: the file there", true, File.Exists(Path.Combine(own, "ky (v1).zip")));
        }

        // A repo whose folder holds another repo's: only its own entries move.
        string outer = AppsPath("Folders", "Outer");
        string inner = Path.Combine(outer, "Cores", "Inner");
        Touch(Path.Combine(outer, "outer (v1).zip"), "outer");
        Touch(Path.Combine(outer, "Old", "outer (v0).zip"), "outer old");
        Touch(Path.Combine(inner, "inner (v1).zip"), "inner");
        string outer2 = AppsPath("Folders", "Outer2");
        Check("outer moved, inner repo inside: done", null, RepoFolderMove.Move(outer, outer2, otherRepos: [inner]));
        Check("outer's own file moved", true, File.Exists(Path.Combine(outer2, "outer (v1).zip")));
        Check("outer's own Old moved", true, File.Exists(Path.Combine(outer2, "Old", "outer (v0).zip")));
        Check("the inner repo stays where its Folder says", true, File.Exists(Path.Combine(inner, "inner (v1).zip")));
        Check("nothing of the inner repo went along", false, Directory.Exists(Path.Combine(outer2, "Cores")));

        // Into a subfolder of itself ("Outer2" to "Outer2\Retro"): the new folder stays out of its own move.
        string deeper = Path.Combine(outer2, "Retro");
        Check("into a subfolder of itself: done", null, RepoFolderMove.Move(outer2, deeper));
        Check("its file there", true, File.Exists(Path.Combine(deeper, "outer (v1).zip")));
        Check("its Old there", true, File.Exists(Path.Combine(deeper, "Old", "outer (v0).zip")));
        Check("nothing else left beside it", "Retro", string.Join("|", Directory.EnumerateFileSystemEntries(outer2).Select(Path.GetFileName)));

        // Old leaves a nested repo alone: each has its own.
        string nestedOuter = AppsPath("Folders", "OldNest");
        Touch(Path.Combine(nestedOuter, "n (v1).zip"));
        Touch(Path.Combine(nestedOuter, "Sub", "Inner", "i (v1).zip"));
        Touch(Path.Combine(nestedOuter, "Sub", "Inner", "Old", "i (v0).zip"));
        (PathMoves nestMoves, List<string> _) = OldFolder.MoveAside(nestedOuter, [], [Path.Combine(nestedOuter, "Sub", "Inner")]);
        Check("Old: the outer repo's file moved", true, File.Exists(Path.Combine(nestedOuter, "Old", "n (v1).zip")));
        Check("Old: the folder holding the inner repo stays", true, File.Exists(Path.Combine(nestedOuter, "Sub", "Inner", "i (v1).zip")));
        Check("Old: the inner repo keeps its own Old", true, File.Exists(Path.Combine(nestedOuter, "Sub", "Inner", "Old", "i (v0).zip")));
        Check("Old: only the outer file moved", 1, nestMoves.Count);

        Touch(AppsPath("Folders", "Keep", "Ky", "x.txt"));
        RepoFolderMove.RemoveEmptyParents(AppsPath("Folders", "Keep", "Gone"), AppsPath("Folders"));
        Check("a folder with something in it stays", true, Directory.Exists(AppsPath("Folders", "Keep")));

        // ----- a repo downloading into its custom folder -----

        Site github = SiteStore.List().First(s => s.Host == "github.com");
        var custom = new Repo { Name = "Own", SiteId = github.Id, Path = "own/folder", Folder = own };
        RepoStore.Save(custom);
        Check("custom folder saved whole", own, RepoStore.Get(custom.Id)!.Folder);
        string v1 = Path.Combine(own, "ky (v1).zip");
        RepoStore.SetCurrent(custom.Id, new VersionRef("v1", null, VersionKind.Release), [DownloadPaths.ToRelative(v1)]);

        string v2 = Path.Combine(own, "ky (v2).zip");
        Touch(v2 + ".part", "v2");
        List<string> warnings = Downloader.Finish(RepoStore.Get(custom.Id)!, own, [(v2 + ".part", v2)],
            new VersionRef("v2", null, VersionKind.Release), redownload: false);
        Check("update in a custom folder: no warnings", 0, warnings.Count);
        Check("update in a custom folder: the old version's file deleted there", false, File.Exists(v1));
        Check("update in a custom folder: the new one in place", true, File.Exists(v2));

        // Earlier downloads are not looked for in a custom folder.
        Touch(Path.Combine(own, "ky (v0).zip"));
        FileCheck.AdoptDownloads();
        Check("nothing adopted from a custom folder", 1, RepoStore.Get(custom.Id)!.CurrentFiles.Count);

        // Leaving the download folder's files behind keeps those of a custom folder.
        string inApps = Touch(AppsPath("Folders", "InApps", "a (v1).zip"));
        var appsRepo = new Repo { Name = "In Apps", SiteId = github.Id, Path = "own/apps", Folder = "InApps" };
        RepoStore.Save(appsRepo);
        RepoStore.SetCurrent(appsRepo.Id, new VersionRef("v1", null, VersionKind.Release), [DownloadPaths.ToRelative(inApps)]);
        RepoStore.ForgetFilesUnder(AppPaths.AppsDir);
        Check("left behind: the download folder's files forgotten", 0, RepoStore.Get(appsRepo.Id)!.CurrentFiles.Count);
        Check("left behind: the custom folder's still recorded", 1, RepoStore.Get(custom.Id)!.CurrentFiles.Count);

        // A custom folder inside a place that moves (a folder of the tree renamed) goes along.
        string insideApps = AppsPath("Folders", "Tree", "Special");
        var treeRepo = new Repo { Name = "In tree", SiteId = github.Id, Path = "own/tree", Folder = insideApps };
        RepoStore.Save(treeRepo);
        var moves = new PathMoves();
        moves.Add(AppsPath("Folders", "Tree"), AppsPath("Folders", "Renamed"));
        RepoStore.ApplyMoves(moves);
        Check("a custom folder inside a moved folder follows", AppsPath("Folders", "Renamed", "Special"), RepoStore.Get(treeRepo.Id)!.Folder);
        Check("others' custom folders stay", own, RepoStore.Get(custom.Id)!.Folder);

        // ----- export files -----

        const string head = "\"format\":\"Git-Sync data\",\"version\":1";
        string file = "{" + head + ",\"filters\":[],\"repos\":["
            + "{\"name\":\"Sub\",\"site\":\"github.com\",\"api\":\"GitHub\",\"repository\":\"o/sub\",\"folder\":\"Emulators/Ky\"},"
            + "{\"name\":\"Full\",\"site\":\"github.com\",\"api\":\"GitHub\",\"repository\":\"o/full\",\"folder\":\"D:\\\\Emulators\\\\Full\\\\\"}]}";
        ExportData read = DataTransfer.Parse(file);
        Check("imported subfolders saved with \\", @"Emulators\Ky", read.Repos[0].Folder);
        Check("imported custom folder", @"D:\Emulators\Full", read.Repos[1].Folder);

        try
        {
            DataTransfer.Parse(file.Replace("Emulators/Ky", "../Ky", StringComparison.Ordinal));
            Check("a folder climbing out", "refused", "accepted");
        }
        catch (FormatException)
        {
            Check("a folder climbing out refused", true, true);
        }

        foreach (Repo repo in new[] { custom, appsRepo, treeRepo })
        {
            RepoStore.Delete(repo.Id);
        }

        Directory.Delete(Path.Combine(AppPaths.BaseDir, "OwnFolderTest"), recursive: true);
    }

    private static void TestOldFolder()
    {
        Section("Previous versions moved into Old");

        string folder = AppsPath("OldTest", "Ky");
        string v1 = Touch(Path.Combine(folder, "ky (v1).zip"), "v1");
        Touch(Path.Combine(folder, "ky (v1).tar.gz"), "v1 tar");
        Touch(Path.Combine(folder, "notes.txt"), "new notes");
        Touch(Path.Combine(folder, "extracted", "ky.exe"), "exe");
        string readme = Touch(Path.Combine(folder, "README.md"), "readme");
        string part = Touch(Path.Combine(folder, "ky (v2).zip.part"), "v2 arriving");
        Touch(Path.Combine(folder, "Old", "notes.txt"), "older notes");
        string desktop = Touch(Path.Combine(folder, "desktop.ini"), "[.ShellClassInfo]");
        File.SetAttributes(desktop, FileAttributes.Hidden | FileAttributes.System);

        (PathMoves moves, List<string> warnings) = OldFolder.MoveAside(folder, [part]);
        string old = Path.Combine(folder, "Old");

        Check("no warnings", 0, warnings.Count);
        Check("old version's file moved", "v1", File.ReadAllText(Path.Combine(old, "ky (v1).zip")));
        Check("double extension moved whole", "v1 tar", File.ReadAllText(Path.Combine(old, "ky (v1).tar.gz")));
        Check("a file of the user's moved too", true, File.Exists(Path.Combine(old, "notes (2).txt")));
        Check("one already in Old is not overwritten", "older notes", File.ReadAllText(Path.Combine(old, "notes.txt")));
        Check("a folder moved with what is inside", "exe", File.ReadAllText(Path.Combine(old, "extracted", "ky.exe")));
        Check("README.md stays for the new one to replace", true, File.Exists(readme));
        Check("the download under way stays", true, File.Exists(part));
        Check("Windows' desktop.ini stays", true, File.Exists(desktop));
        Check("folder holds only those", "desktop.ini|ky (v2).zip.part|Old|README.md",
            string.Join("|", Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase)));
        Check("saved path follows its file", DownloadPaths.ToRelative(Path.Combine(old, "ky (v1).zip")), moves.Apply(DownloadPaths.ToRelative(v1)));

        (PathMoves none, List<string> _) = OldFolder.MoveAside(folder, [part]);
        Check("nothing more to move the second time", 0, none.Count);
        (PathMoves missing, List<string> _) = OldFolder.MoveAside(AppsPath("OldTest", "Never"), []);
        Check("folder that does not exist yet", 0, missing.Count);
        Check("Old not created for nothing", false, Directory.Exists(AppsPath("OldTest", "Never")));

        Check("free name for a folder", Path.Combine(old, "extracted (2)"), OldFolder.FreeName(Path.Combine(old, "extracted"), isFolder: true));

        // In use: stays, with a warning, and the rest still moves.
        string folder2 = AppsPath("OldTest", "Busy");
        string busy = Touch(Path.Combine(folder2, "running.exe"));
        Touch(Path.Combine(folder2, "free.zip"));

        using (new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            (PathMoves moved, List<string> problems) = OldFolder.MoveAside(folder2, []);
            Check("file in use reported", 1, problems.Count);
            Check("the rest moved", 1, moved.Count);
        }

        Check("file in use stayed", true, File.Exists(busy));
    }

    private static void TestVersionHistory()
    {
        Section("Versions to keep");

        static VersionRef V(int n) => new($"v{n}", new DateTimeOffset(2026, 1, n, 0, 0, 0, TimeSpan.Zero), VersionKind.Release);
        static PreviousVersion P(int n, params string[] files) => new(V(n), [.. files]);
        static bool All(string _) => true;
        static string Tags(IEnumerable<PreviousVersion> list) => string.Join(",", list.Select(v => v.Version.Tag));

        var (keep, delete) = VersionHistory.Plan([], P(1, "a1", "b1"), V(2), ["a2", "b2"], 3, All);
        Check("2nd download: the 1st is kept", "v1", Tags(keep));
        Check("2nd download: nothing deleted", "", Tags(delete));

        (keep, delete) = VersionHistory.Plan([P(1, "a1", "b1")], P(2, "a2", "b2"), V(3), ["a3", "b3"], 3, All);
        Check("3rd download: 1st and 2nd kept", "v1,v2", Tags(keep));

        (keep, delete) = VersionHistory.Plan([P(1, "a1", "b1"), P(2, "a2", "b2")], P(3, "a3", "b3"), V(4), ["a4", "b4"], 3, All);
        Check("4th download with 3 kept: 2nd and 3rd kept", "v2,v3", Tags(keep));
        Check("4th download with 3 kept: the 1st goes", "v1", Tags(delete));
        Check("all of its files go, not a count of files", "a1|b1", string.Join("|", delete[0].Files));

        (keep, delete) = VersionHistory.Plan([P(1, "a1"), P(2, "a2"), P(3, "a3")], P(4, "a4"), V(5), ["a5"], 0, All);
        Check("0 keeps every version", "v1,v2,v3,v4", Tags(keep));
        Check("0 deletes nothing", "", Tags(delete));

        (keep, delete) = VersionHistory.Plan([P(1, "a1"), P(2, "a2")], P(3, "a3"), V(4), ["a4"], 1, All);
        Check("1 keeps only the new one", "", Tags(keep));
        Check("1: every older one goes", "v1,v2,v3", Tags(delete));

        (keep, delete) = VersionHistory.Plan([P(1, "a1"), P(2, "a2"), P(3, "a3"), P(4, "a4")], P(5, "a5"), V(6), ["a6"], 3, All);
        Check("number lowered: the extra oldest go at once", "v1,v2,v3", Tags(delete));
        Check("number lowered: the newest stay", "v4,v5", Tags(keep));

        (keep, delete) = VersionHistory.Plan([P(1, @"Old\a1"), P(2, @"Old\a2")], P(3, "a3"), V(1), [@"a1"], 3, All);
        Check("older version downloaded again: its kept copy goes", "v1", Tags(delete));
        Check("and the replaced one is kept", "v2,v3", Tags(keep));

        (keep, delete) = VersionHistory.Plan([P(1, "same.zip", "a1")], P(2, "a2"), V(3), ["same.zip"], 0, All);
        Check("a file the new version was saved over is not the old one's any more", "a1", string.Join("|", keep[0].Files));

        (keep, delete) = VersionHistory.Plan([P(1, "gone1"), P(2, "a2")], P(3, "a3"), V(4), ["a4"], 3, f => !f.StartsWith("gone", StringComparison.Ordinal));
        Check("a version deleted by hand is forgotten, and does not count", "v2,v3", Tags(keep));
        Check("nothing deleted for it", "", Tags(delete));

        (keep, delete) = VersionHistory.Plan([], P(1, "a1"), new VersionRef("v1", V(1).Date, VersionKind.ReleaseSource), ["a1-source"], 0, All);
        Check("same build with another kind is not kept twice", "", Tags(keep));

        (keep, _) = VersionHistory.Plan([], new PreviousVersion(new VersionRef("nightly", V(1).Date, VersionKind.Release), ["n1"]),
            new VersionRef("nightly", V(2).Date, VersionKind.Release), ["n2"], 0, All);
        Check("a nightly under the same tag is another build: kept", "nightly", Tags(keep));
    }

    /// <summary>
    /// The example of the request, file by file: 3 versions kept, Old on. Two
    /// files per version, a file of the user's and the README in the folder.
    /// </summary>
    private static void TestDownloadSequence()
    {
        Section("Updates keeping 3 versions, with Old");

        Site github = SiteStore.List().First(s => s.Host == "github.com");
        var repo = new Repo { Name = "Seq", SiteId = github.Id, Path = "seq/test", Folder = "Seq", KeepPrevious = true, KeepVersions = 3 };
        long id = RepoStore.Save(repo);
        Check("versions to keep saved", 3, RepoStore.Get(id)?.KeepVersions);

        string folder = DownloadPaths.RepoFolder(repo, []);
        string old = Path.Combine(folder, "Old");
        PreferenceStore.SetMoveOldVersions(true);

        List<string> Download(int n, bool redownload = false, string? tag = null)
        {
            Directory.CreateDirectory(folder);
            tag ??= $"v{n}";
            var version = new VersionRef(tag, new DateTimeOffset(2026, 1, n, 0, 0, 0, TimeSpan.Zero), VersionKind.Release);
            var pending = new List<(string Part, string Final)>();

            foreach (string name in new[] { "app.zip", "app.tar.gz" })
            {
                string final = Path.Combine(folder, DownloadPaths.LabeledName(name, tag));
                pending.Add((Touch(final + ".part", $"{tag} {name}"), final));
            }

            List<string> warnings = Downloader.Finish(RepoStore.Get(id)!, folder, pending, version, redownload);
            Touch(Path.Combine(folder, "README.md"), $"readme of {tag}");
            return warnings;
        }

        string Main() => string.Join("|", Directory.EnumerateFiles(folder).Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase));
        string InOld() => Directory.Exists(old)
            ? string.Join("|", Directory.EnumerateFileSystemEntries(old).Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase))
            : "(no Old)";
        string Kept() => string.Join(",", RepoStore.PreviousVersions(id).Select(v => v.Version.Tag));

        Check("1st download: no warnings", 0, Download(1).Count);
        Check("1st: its files in the folder", "app (v1).tar.gz|app (v1).zip|README.md", Main());
        Check("1st: no Old yet", "(no Old)", InOld());

        Touch(Path.Combine(folder, "my notes.txt"), "mine");

        Download(2);
        Check("2nd: only its files in the folder", "app (v2).tar.gz|app (v2).zip|README.md", Main());
        Check("2nd: the 1st and the user's file in Old", "app (v1).tar.gz|app (v1).zip|my notes.txt", InOld());
        Check("2nd: 1st kept", "v1", Kept());
        Check("README replaced, not moved", "readme of v2", File.ReadAllText(Path.Combine(folder, "README.md")));

        Download(3);
        Check("3rd: only its files in the folder", "app (v3).tar.gz|app (v3).zip|README.md", Main());
        Check("3rd: 1st and 2nd in Old", "app (v1).tar.gz|app (v1).zip|app (v2).tar.gz|app (v2).zip|my notes.txt", InOld());
        Check("3rd: 1st and 2nd kept", "v1,v2", Kept());

        Download(4);
        Check("4th: only its files in the folder", "app (v4).tar.gz|app (v4).zip|README.md", Main());
        Check("4th: the 1st deleted from Old, 2nd and 3rd there", "app (v2).tar.gz|app (v2).zip|app (v3).tar.gz|app (v3).zip|my notes.txt", InOld());
        Check("4th: 2nd and 3rd kept", "v2,v3", Kept());
        Check("current files recorded", @"app (v4).zip|app (v4).tar.gz",
            string.Join("|", RepoStore.Get(id)!.CurrentFiles.Select(Path.GetFileName)));
        Check("kept files recorded where they are now", DownloadPaths.ToRelative(Path.Combine(old, "app (v2).zip")),
            RepoStore.PreviousVersions(id)[0].Files[0]);

        // Redownload of the version there is: nothing moves, nothing is counted.
        Download(4, redownload: true);
        Check("redownload: folder as it was", "app (v4).tar.gz|app (v4).zip|README.md", Main());
        Check("redownload: Old as it was", "app (v2).tar.gz|app (v2).zip|app (v3).tar.gz|app (v3).zip|my notes.txt", InOld());
        Check("redownload: kept list as it was", "v2,v3", Kept());

        // An older version picked and downloaded again.
        Download(2);
        Check("2nd again: in the folder", "app (v2).tar.gz|app (v2).zip|README.md", Main());
        Check("2nd again: its old copy is not kept twice", "app (v3).tar.gz|app (v3).zip|app (v4).tar.gz|app (v4).zip|my notes.txt", InOld());
        Check("2nd again: 3rd and 4th kept", "v3,v4", Kept());

        // Without Old: previous versions stay beside the new one, the oldest still go.
        PreferenceStore.SetMoveOldVersions(false);
        Download(5);
        Check("without Old: previous version stays beside the new one",
            "app (v2).tar.gz|app (v2).zip|app (v5).tar.gz|app (v5).zip|README.md", Main());
        Check("without Old: the oldest kept version still goes", "app (v4).tar.gz|app (v4).zip|my notes.txt", InOld());
        Check("without Old: 4th and 2nd kept", "v4,v2", Kept());

        // Keep all.
        repo = RepoStore.Get(id)!;
        repo.KeepVersions = 0;
        RepoStore.Save(repo);
        Download(6);
        Check("0 = all: nothing deleted", "v4,v2,v5", Kept());

        // Keep previous versions switched off: the version replaced is deleted, the kept ones stay.
        repo = RepoStore.Get(id)!;
        repo.KeepPrevious = false;
        RepoStore.Save(repo);
        Download(7);
        Check("option off: the replaced version deleted", false, File.Exists(Path.Combine(folder, "app (v6).zip")));
        Check("option off: kept ones stay on disk", true, File.Exists(Path.Combine(folder, "app (v5).zip")));
        Check("option off: kept list untouched", "v4,v2,v5", Kept());

        // A file in use is reported, and stays listed to be deleted next time.
        repo = RepoStore.Get(id)!;
        repo.KeepPrevious = true;
        repo.KeepVersions = 2;
        RepoStore.Save(repo);
        string locked = Path.Combine(old, "app (v4).zip");
        List<string> warnings;

        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            warnings = Download(8);
        }

        Check("file in use reported", 1, warnings.Count(w => w.Contains("app (v4).zip", StringComparison.Ordinal)));
        Check("file in use stays listed, first", "v4,v7", Kept());
        Download(9);
        Check("deleted on the next update", false, File.Exists(locked));
        Check("then 2 versions in all", "v8", Kept());

        PreferenceStore.SetMoveOldVersions(false);

        // Deleting the repo forgets its kept versions (the files stay, as always).
        RepoStore.Delete(id);
        Check("kept versions forgotten with the repo", 0, RepoStore.PreviousVersions(id).Count);
        Check("files stay on disk", true, File.Exists(Path.Combine(folder, "app (v9).zip")));

        // A database from before the number existed.
        long other = RepoStore.Save(new Repo { Name = "Older", SiteId = github.Id, Path = "older/db", Folder = "Older", KeepPrevious = true });

        using (SqliteConnection connection = Database.Open())
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "ALTER TABLE Repos DROP COLUMN KeepVersions";
            command.ExecuteNonQuery();
        }

        Database.Prepare();
        Check("older database gets the column, 0 = all", 0, RepoStore.Get(other)?.KeepVersions);
        RepoStore.Delete(other);

        Check("move to Old: off by default", false, new Func<bool>(() =>
        {
            PreferenceStore.Set("MoveOldVersions", "");
            return PreferenceStore.MoveOldVersions();
        })());
    }

    /// <summary>
    /// Bulk Download: which picked versions are downloaded (the versions to
    /// keep count what is on disk too), and where each one goes.
    /// </summary>
    private static void TestBulkDownload()
    {
        Section("Bulk Download: which versions, in what order");

        static Release R(int n, string tag = "", int day = 0) => new()
        {
            Tag = tag.Length > 0 ? tag : $"v{n}",
            Date = new DateTimeOffset(2026, 2, day > 0 ? day : Math.Max(1, n), 0, 0, 0, TimeSpan.Zero),
            Kind = VersionKind.Release,
            Files = [new ReleaseFile("app.zip", 10, $"https://example.com/{n}/app.zip"),
                     new ReleaseFile("app.tar.gz", 10, $"https://example.com/{n}/app.tar.gz")]
        };

        // Picked newest first, as the window lists them.
        static List<BulkChoice> Picked(params int[] versions) => [.. versions.Select(n => R(n)).Select(r => new BulkChoice(r, [r.Files[0]]))];
        static string Tags(IEnumerable<BulkChoice> list) => string.Join(",", list.Select(c => c.Release.Tag));
        static PreviousVersion KeptOf(int n) => new(R(n).ToVersion(), [$"x\\app (v{n}).zip"]);

        BulkPlan plan = BulkDownload.Plan(Picked(5, 3, 1), null, [], 0);
        Check("keep all: every one, oldest first", "v1,v3,v5", Tags(plan.Download));
        Check("keep all: none skipped", "", Tags(plan.Skipped));

        plan = BulkDownload.Plan(Picked(5, 4, 3, 2, 1), null, [], 3);
        Check("keeps 3, five picked: the newest 3", "v3,v4,v5", Tags(plan.Download));
        Check("keeps 3, five picked: the older ones skipped, newest first", "v2,v1", Tags(plan.Skipped));

        plan = BulkDownload.Plan(Picked(8, 7), R(10).ToVersion(), [KeptOf(9)], 3);
        Check("newer versions on disk fill the count first", "v8", Tags(plan.Download));
        Check("... so the oldest pick is skipped", "v7", Tags(plan.Skipped));

        plan = BulkDownload.Plan(Picked(4, 3), R(2).ToVersion(), [KeptOf(1)], 3);
        Check("newer picks than Current: downloaded", "v3,v4", Tags(plan.Download));
        Check("newer picks than Current: none skipped (the old kept one goes instead)", "", Tags(plan.Skipped));

        plan = BulkDownload.Plan(Picked(5, 4, 3), R(5).ToVersion(), [], 2);
        Check("a picked version already on disk counts once", "v4,v5", Tags(plan.Download));
        Check("... the oldest pick left out", "v3", Tags(plan.Skipped));

        plan = BulkDownload.Plan(Picked(3), R(5).ToVersion(), [], 1);
        Check("keeps 1 and Current is newer: nothing", "", Tags(plan.Download));

        Release undated = new() { Tag = "undated", Kind = VersionKind.Release, Files = [new ReleaseFile("a.zip", 1, "https://example.com/a.zip")] };
        Release second = R(2);
        plan = BulkDownload.Plan([new BulkChoice(second, [second.Files[0]]), new BulkChoice(undated, [.. undated.Files])], null, [], 0);
        Check("an undated version sorts as the oldest", "undated,v2", Tags(plan.Download));

        var nightlyOld = new VersionRef("nightly", new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero), VersionKind.Release);
        Release nightlyNew = R(9, "nightly", 9);
        plan = BulkDownload.Plan([new BulkChoice(nightlyNew, [nightlyNew.Files[0]])], nightlyOld, [], 2);
        Check("a nightly published again under its tag is another build", "nightly", Tags(plan.Download));

        Section("Bulk Download: the same build, files already saved");

        VersionRef dated = R(1).ToVersion();
        Check("same tag and date", true, BulkDownload.SameBuild(dated, R(1).ToVersion()));
        Check("same tag, one undated", true, BulkDownload.SameBuild(dated, dated with { Date = null }));
        Check("same tag, other date", false, BulkDownload.SameBuild(dated, R(1, "v1", 20).ToVersion()));
        Check("a release and its own source are the same", true, BulkDownload.SameBuild(dated, dated with { Kind = VersionKind.ReleaseSource }));
        Check("a commit is not a release of the same name", false, BulkDownload.SameBuild(dated, dated with { Kind = VersionKind.Commit }));

        Check("saved under its labeled name", true, BulkDownload.IsSavedAs(@"Apps\Ky\app (v1).zip", "app.zip", "v1"));
        Check("saved in Old", true, BulkDownload.IsSavedAs(@"Apps\Ky\Old\app (v1).zip", "app.zip", "v1"));
        Check("a kept copy beside a build of the same tag", true, BulkDownload.IsSavedAs("app (v1, 2).zip", "app.zip", "v1"));
        Check("Old had one by that name", true, BulkDownload.IsSavedAs("app (v1) (2).zip", "app.zip", "v1"));
        Check("two extensions", true, BulkDownload.IsSavedAs("app (v1).tar.gz", "app.tar.gz", "v1"));
        Check("another version", false, BulkDownload.IsSavedAs("app (v2).zip", "app.zip", "v1"));
        Check("another extension", false, BulkDownload.IsSavedAs("app (v1).tar.gz", "app.zip", "v1"));
        Check("another file", false, BulkDownload.IsSavedAs("app-win64 (v1).zip", "app.zip", "v1"));
        Check("a name with regex characters", true, BulkDownload.IsSavedAs("a+b [x] (1.0).zip", "a+b [x].zip", "1.0"));

        Check("kept versions put in date order", "v1,v2,v3",
            string.Join(",", BulkDownload.ByDate([KeptOf(3), KeptOf(1), KeptOf(2)]).Select(v => v.Version.Tag)));

        Section("Bulk Download: where each version goes");

        Site github = SiteStore.List().First(s => s.Host == "github.com");
        var repo = new Repo { Name = "Bulk", SiteId = github.Id, Path = "bulk/test", Folder = "Bulk", KeepPrevious = true, KeepVersions = 3 };
        long id = RepoStore.Save(repo);
        RepoStore.SetSelected(id, R(2).ToVersion());

        string folder = DownloadPaths.RepoFolder(repo, []);
        string old = Path.Combine(folder, "Old");
        PreferenceStore.SetMoveOldVersions(true);

        bool Place(Release release, params string[] names)
        {
            Directory.CreateDirectory(folder);
            string tag = release.ToVersion().DisplayTag;
            var pending = new List<(string Part, string Final)>();

            foreach (string name in names)
            {
                string final = Path.Combine(folder, DownloadPaths.LabeledName(name, tag));
                pending.Add((Touch(final + ".part", $"{tag} {name}"), final));
            }

            (List<string> warnings, bool becameCurrent) = BulkDownload.Place(RepoStore.Get(id)!, folder, pending, release.ToVersion());
            Check($"{tag}: no warnings", "", string.Join(" ", warnings));
            return becameCurrent;
        }

        string Main() => string.Join("|", Directory.EnumerateFiles(folder).Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase));
        string InOld() => Directory.Exists(old)
            ? string.Join("|", Directory.EnumerateFiles(old).Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase))
            : "(no Old)";
        string Kept() => string.Join(",", RepoStore.PreviousVersions(id).Select(v => v.Version.Tag));

        // The request's example: five picked, three kept, nothing downloaded yet.
        plan = BulkDownload.Plan(Picked(5, 4, 3, 2, 1), null, [], 3);
        bool[] became = [.. plan.Download.Select(c => Place(c.Release, "app.zip"))];
        Check("each newer one became Current in turn", "True,True,True", string.Join(",", became));
        Check("the newest picked in the folder itself", "app (v5).zip", Main());
        Check("the others in Old", "app (v3).zip|app (v4).zip", InOld());
        Check("the others kept", "v3,v4", Kept());
        Check("Current is the newest picked", "v5", RepoStore.Get(id)!.Current?.Tag);
        Check("the Selected version is untouched", "v2", RepoStore.Get(id)!.Selected?.Tag);

        // Older than Current: kept, in date order; Current and its folder stay.
        repo = RepoStore.Get(id)!;
        repo.KeepVersions = 0;
        RepoStore.Save(repo);
        Check("an older version does not become Current", false, Place(R(1), "app.zip"));
        Check("older: into Old", "app (v1).zip|app (v3).zip|app (v4).zip", InOld());
        Check("older: the folder as it was", "app (v5).zip", Main());
        Check("older: kept in date order", "v1,v3,v4", Kept());
        Check("older: Current as it was", "v5", RepoStore.Get(id)!.Current?.Tag);

        // More files of versions already on disk.
        Place(R(5), "app.tar.gz");
        Check("another file of Current: beside it", "app (v5).tar.gz|app (v5).zip", Main());
        Check("another file of Current: recorded", 2, RepoStore.Get(id)!.CurrentFiles.Count);
        Place(R(3), "app.tar.gz");
        Check("another file of a kept version: beside its others", true, File.Exists(Path.Combine(old, "app (v3).tar.gz")));
        Check("another file of a kept version: recorded", 2, RepoStore.PreviousVersions(id).First(v => v.Version.Tag == "v3").Files.Count);
        Check("the kept list as it was", "v1,v3,v4", Kept());

        // Without Old: an older version stays beside Current.
        PreferenceStore.SetMoveOldVersions(false);
        Place(R(2), "app.zip");
        Check("without Old: beside Current", "app (v2).zip|app (v5).tar.gz|app (v5).zip", Main());
        Check("without Old: kept in date order", "v1,v2,v3,v4", Kept());

        // A number to keep: an older version placed past it pushes the oldest out.
        repo = RepoStore.Get(id)!;
        repo.KeepVersions = 4;
        RepoStore.Save(repo);
        Release between = new()
        {
            Tag = "v4b",
            Date = new DateTimeOffset(2026, 2, 4, 12, 0, 0, TimeSpan.Zero),
            Kind = VersionKind.Release,
            Files = [new ReleaseFile("app.zip", 10, "https://example.com/4b/app.zip")]
        };
        Place(between, "app.zip");
        Check("past the number: the oldest kept deleted (in Old)", false, File.Exists(Path.Combine(old, "app (v1).zip")));
        Check("past the number: the next oldest too (beside Current)", false, File.Exists(Path.Combine(folder, "app (v2).zip")));
        Check("past the number: 3 kept beside Current, in date order", "v3,v4,v4b", Kept());

        // A build older than Current under the same tag never lands on Current's file.
        var nightly = new Repo { Name = "Nightly", SiteId = github.Id, Path = "bulk/nightly", Folder = "Nightly", KeepPrevious = true };
        long nightlyId = RepoStore.Save(nightly);
        string nightlyFolder = DownloadPaths.RepoFolder(nightly, []);
        string currentFile = Touch(Path.Combine(nightlyFolder, "app (nightly).zip"), "newer build");
        RepoStore.SetCurrent(nightlyId, R(9, "nightly", 9).ToVersion(), [DownloadPaths.ToRelative(currentFile)]);
        string part = Touch(currentFile + ".part", "older build");
        (List<string> nightlyWarnings, bool nightlyBecame) = BulkDownload.Place(
            RepoStore.Get(nightlyId)!, nightlyFolder, [(part, currentFile)], R(1, "nightly", 1).ToVersion());
        Check("older build of the tag: not Current", false, nightlyBecame);
        Check("older build of the tag: Current's file untouched", "newer build", File.ReadAllText(currentFile));
        Check("older build of the tag: saved under a free name", "older build",
            File.ReadAllText(Path.Combine(nightlyFolder, "app (nightly) (2).zip")));
        Check("older build of the tag: no warnings", 0, nightlyWarnings.Count);

        Check("the page of a list", "https://api.github.com/repos/o/r/releases?per_page=100&page=3",
            ApiUrls.Releases(github, "o/r", 100, 3));
        Check("the first page has no number", "https://api.github.com/repos/o/r/releases?per_page=100",
            ApiUrls.Releases(github, "o/r", 100, 1));

        RepoStore.Delete(id);
        RepoStore.Delete(nightlyId);
        PreferenceStore.SetMoveOldVersions(false);
    }


    /// <summary>
    /// Deleting repositories with their downloaded files (Delete, Bulk Delete,
    /// a folder of the tree): only Git-Sync's own files go, a folder with
    /// anything else in it stays, and a folder of the tree takes its repositories along.
    /// </summary>
    private static void TestRepoRemoval()
    {
        Section("Deleting repositories and their downloaded files");

        Site github = SiteStore.List().First(s => s.Host == "github.com");
        long top = FilterStore.Add(null, "Removal");
        long pc = FilterStore.Add(top, "PC");
        long lonely = FilterStore.Add(null, "Lonely");
        List<FilterFolder> filters = FilterStore.List();
        var release = new VersionRef("v2", null, VersionKind.Release);

        Repo Make(string name, string folder, long filter, params string[] files)
        {
            var repo = new Repo
            {
                Name = name, SiteId = github.Id, Path = $"removal/{name.ToLowerInvariant()}", Folder = folder,
                FilterId = filter, KeepPrevious = true
            };
            RepoStore.Save(repo);
            string place = DownloadPaths.RepoFolder(repo, filters);
            List<string> saved = [.. files.Select(f => DownloadPaths.ToRelative(Touch(Path.Combine(place, f))))];

            if (saved.Count > 0)
            {
                RepoStore.SetCurrent(repo.Id, release, saved);
            }

            return RepoStore.Get(repo.Id)!;
        }

        string FolderOf(Repo repo) => DownloadPaths.FullFolder(DownloadPaths.RepoFolder(repo, filters));

        // A stand-in for the Recycle Bin, a folder of the tests' own: the real
        // one would collect files from every run. A file it cannot move is
        // returned as still there, as the real one does.
        string bin = Path.Combine(AppPaths.BaseDir, "TestRecycleBin");
        var recycled = new List<string>();

        List<(string Path, string Reason)> Recycle(IReadOnlyList<string> paths)
        {
            var failed = new List<(string Path, string Reason)>();
            Directory.CreateDirectory(bin);

            foreach (string path in paths)
            {
                try
                {
                    File.Move(path, OldFolder.FreeName(Path.Combine(bin, Path.GetFileName(path)), isFolder: false));
                    recycled.Add(Path.GetFileName(path));
                }
                catch (IOException error)
                {
                    failed.Add((path, error.Message));
                }
            }

            return failed;
        }

        // Current, a kept version in Old and the README: everything goes, the folder too.
        Repo clean = Make("Clean", "Clean", pc, "app (v2).zip");
        string cleanOld = Touch(Path.Combine(FolderOf(clean), "Old", "app (v1).zip"));
        Touch(Path.Combine(FolderOf(clean), "README.md"));
        RepoStore.SetCurrent(clean.Id, release, clean.CurrentFiles,
            [new PreviousVersion(new VersionRef("v1", null, VersionKind.Release), [DownloadPaths.ToRelative(cleanOld)])]);
        clean = RepoStore.Get(clean.Id)!;
        Check("files recorded and on disk: has downloads", true, RepoRemoval.HasDownloads(clean, filters));

        // The user's own file beside the download: the folder stays, with it.
        Repo mine = Make("Mine", "Mine", pc, "tool (v2).zip");
        string notes = Touch(Path.Combine(FolderOf(mine), "my notes.txt"), "mine");

        // A folder holding another repository's folder, which stays.
        Repo outer = Make("Outer", "Outer", top, "outer (v2).zip");
        Repo inner = Make("Inner", @"Outer\Cores\Inner", top, "inner (v2).zip");
        Directory.CreateDirectory(Path.Combine(FolderOf(inner), "Old"));

        Repo empty = Make("Empty", "Empty", pc);
        Check("nothing downloaded: no downloads", false, RepoRemoval.HasDownloads(empty, filters));
        Repo gone = Make("Gone", "Gone", pc, "gone (v2).zip");
        File.Delete(DownloadPaths.ToAbsolute(gone.CurrentFiles[0]));
        Check("recorded but deleted by hand: no downloads", false, RepoRemoval.HasDownloads(gone, filters));

        RemovalResult result = RepoRemoval.DeleteDownloads([clean, mine, outer], filters, recycle: Recycle);
        Check("no warnings", 0, result.Warnings.Count);
        Check("the files went to the Recycle Bin, README.md with the last of them",
            "app (v1).zip|app (v2).zip|outer (v2).zip|README.md|tool (v2).zip",
            string.Join("|", recycled.Order(StringComparer.OrdinalIgnoreCase)));
        Check("Clean: the folder gone, Old and README.md with it", false, Directory.Exists(FolderOf(clean)));
        Check("Mine: the download deleted", false, File.Exists(DownloadPaths.ToAbsolute(mine.CurrentFiles[0])));
        Check("Mine: the user's file stays", true, File.Exists(notes));
        Check("Outer: its download deleted", false, File.Exists(DownloadPaths.ToAbsolute(outer.CurrentFiles[0])));
        Check("Outer: the repository inside it keeps its file", true, File.Exists(DownloadPaths.ToAbsolute(inner.CurrentFiles[0])));
        Check("Outer: ... and its empty Old", true, Directory.Exists(Path.Combine(FolderOf(inner), "Old")));
        Check("the folders kept are reported", string.Join("|", new[] { FolderOf(mine), FolderOf(outer) }.Order()),
            string.Join("|", result.KeptFolders.Order()));
        Check("the tree's folder on disk stays while something is in it", true, Directory.Exists(AppsPath("Removal", "PC")));

        // Both nested ones going: the inner folder first, then the outer one, empty by then.
        result = RepoRemoval.DeleteDownloads([outer, inner], filters, recycle: Recycle);
        Check("nested, both going: nothing kept", 0, result.KeptFolders.Count);
        Check("nested, both going: the outer folder gone", false, Directory.Exists(FolderOf(outer)));

        // The last repository of a folder of the tree: that folder on disk goes too, the download folder never.
        Repo lone = Make("Lone", "Lone", lonely, "lone (v2).zip");
        RepoRemoval.DeleteDownloads([lone], filters, recycle: Recycle);
        Check("the tree's folder left empty goes", false, Directory.Exists(AppsPath("Lonely")));
        Check("the download folder itself stays", true, Directory.Exists(AppPaths.AppsDir));

        // A file in use: reported, and its folder kept.
        Repo busy = Make("Busy", "Busy", pc, "busy (v2).zip");

        using (new FileStream(DownloadPaths.ToAbsolute(busy.CurrentFiles[0]), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = RepoRemoval.DeleteDownloads([busy], filters, recycle: Recycle);
        }

        Check("file in use reported", 1, result.Warnings.Count(w => w.Contains("busy (v2).zip", StringComparison.Ordinal)));
        Check("file in use: its folder kept", FolderOf(busy), string.Join("|", result.KeptFolders));

        // Several repositories at once, in one go.
        RepoStore.Delete([clean.Id, mine.Id, lone.Id]);
        Check("several deleted at once", 0, RepoStore.List().Count(r => r.Id == clean.Id || r.Id == mine.Id || r.Id == lone.Id));
        Check("their kept versions with them", 0, RepoStore.PreviousVersions(clean.Id).Count);
        Check("the others stay", true, RepoStore.Get(busy.Id) is not null);

        // A folder of the tree deleted with its repositories, its subfolders' included.
        int deleted = FilterStore.Delete(top);
        // Outer and Inner in it; Empty, Gone and Busy in its subfolder.
        Check("folder deleted with the repositories in it and below it", 5, deleted);
        Check("... none of them left", 0, RepoStore.List().Count(r => r.Path.StartsWith("removal/", StringComparison.Ordinal)));
        Check("... the subfolder gone", false, FilterStore.List().Any(f => f.Id == pc));
        Check("... a folder elsewhere stays", true, FilterStore.List().Any(f => f.Id == lonely));

        Check("the Recycle Bin holds what went", true, File.Exists(Path.Combine(bin, "lone (v2).zip")));
        Check("nothing to send, nothing asked of Windows", 0, RecycleBin.Send([], IntPtr.Zero).Count);

        FilterStore.Delete(lonely);
        Directory.Delete(AppsPath("Removal"), recursive: true);
        Directory.Delete(bin, recursive: true);
    }


    /// <summary>
    /// The full source code with Git: who gets it, what Git is told and how
    /// its answers read, the Refresh menu, and how the rest of the app treats
    /// the Source folder. Cloning itself is in the online tests.
    /// </summary>
    private static void TestFullSource()
    {
        Section("Full source code with Git");

        Check("clone address, GitHub", "https://github.com/o/r.git", SourceSync.CloneUrl(SiteOf("github.com"), "o/r"));
        Check("clone address, GitLab subgroups", "https://gitlab.com/g/s/p.git", SourceSync.CloneUrl(SiteOf("gitlab.com"), "g/s/p"));
        Check("clone address, Codeberg", "https://codeberg.org/o/r.git", SourceSync.CloneUrl(SiteOf("codeberg.org"), "o/r"));
        Check("clone address, a server without TLS", "http://192.168.0.5:3000/o/r.git",
            SourceSync.CloneUrl(SiteOf("http://192.168.0.5:3000"), "o/r"));

        var plain = new Repo { Path = "o/r" };
        var own = new Repo { Path = "o/r", FullSource = true };
        var ignored = new Repo { Path = "o/r", FullSource = true, IgnoreOnRefresh = true };
        Check("neither setting: no source", false, SourceSync.Wanted(plain, everyRepo: false));
        Check("the Files tab's setting: every repo", true, SourceSync.Wanted(plain, everyRepo: true));
        Check("its own setting alone", true, SourceSync.Wanted(own, everyRepo: false));
        // "Ignore releases on refresh" is about the releases only: the source code is still wanted.
        Check("releases ignored on refresh: the source code still wanted", "True|True",
            $"{SourceSync.Wanted(ignored, everyRepo: true)}|{SourceSync.Wanted(ignored, everyRepo: false)}");

        // "Ignore the source code on refresh": out of the Files tab's "every repository", which alone shows it.
        var outOfAll = new Repo { Path = "o/r", IgnoreSource = true };
        var outButOwn = new Repo { Path = "o/r", FullSource = true, IgnoreSource = true };
        Check("ignore source, every repository on: no source", false, SourceSync.Wanted(outOfAll, everyRepo: true));
        Check("... even with its own setting ticked", false, SourceSync.Wanted(outButOwn, everyRepo: true));
        Check("every repository off (the box hidden): its own setting decides", true, SourceSync.Wanted(outButOwn, everyRepo: false));
        Check("... and without it, none", false, SourceSync.Wanted(outOfAll, everyRepo: false));

        // ----- the X after the path -----

        Check("mark: nothing to say", MarkKind.None, RowMark.Of(plain, everyRepo: true));
        Check("mark: source ignored, every repository on: grey", MarkKind.LeftOut, RowMark.Of(outOfAll, everyRepo: true));
        Check("... and the tip says so", "Source code ignored on refresh.", RowMark.Tip(outOfAll, everyRepo: true));
        Check("mark: every repository off, the box hidden: none", MarkKind.None, RowMark.Of(outOfAll, everyRepo: false));
        Check("... nor with its own setting ticked", MarkKind.None, RowMark.Of(outButOwn, everyRepo: false));

        var outFailing = new Repo { Path = "o/r", IgnoreSource = true, Error = "Not found." };
        Check("mark: source ignored and the releases failing: red", MarkKind.Failed, RowMark.Of(outFailing, everyRepo: true));
        Check("... and the tip says both", "Not found.\nSource code ignored on refresh.",
            RowMark.Tip(outFailing, everyRepo: true));

        var outOldError = new Repo { Path = "o/r", IgnoreSource = true, SourceError = "Old clone error." };
        Check("mark: an old source error of an ignored source: grey, not red", MarkKind.LeftOut, RowMark.Of(outOldError, everyRepo: true));
        Check("... the error not in the tip", "Source code ignored on refresh.",
            RowMark.Tip(outOldError, everyRepo: true));

        var allIgnored = new Repo { Path = "o/r", IgnoreSource = true, IgnoreOnRefresh = true };
        Check("mark: ignored on refresh as well: grey", MarkKind.LeftOut, RowMark.Of(allIgnored, everyRepo: true));
        Check("... both said", "Releases ignored on refresh.\nSource code ignored on refresh.", RowMark.Tip(allIgnored, everyRepo: true));

        var sourceFailing = new Repo { Path = "o/r", SourceError = "Clone failed." };
        Check("mark: the source failing: red", MarkKind.Failed, RowMark.Of(sourceFailing, everyRepo: true));
        Check("... with its error", "Source code: Clone failed.", RowMark.Tip(sourceFailing, everyRepo: true));
        Check("... not when the source is not wanted", MarkKind.None, RowMark.Of(sourceFailing, everyRepo: false));
        Check("mark: releases ignored on refresh alone: grey", "LeftOut|Releases ignored on refresh.",
            $"{RowMark.Of(ignored, everyRepo: false)}|{RowMark.Tip(ignored, everyRepo: false)}");
        var ignoredGone = new Repo { Path = "o/r", IgnoreOnRefresh = true, Error = "Not found." };
        Check("... its releases' old error: grey, and said", "LeftOut|Releases ignored on refresh.\nLast check: Not found.",
            $"{RowMark.Of(ignoredGone, everyRepo: false)}|{RowMark.Tip(ignoredGone, everyRepo: false)}");
        var ignoredSourceFailing = new Repo { Path = "o/r", FullSource = true, IgnoreOnRefresh = true, SourceError = "Clone failed." };
        Check("... its source code, still synced, failing: red", "Failed|Releases ignored on refresh.\nSource code: Clone failed.",
            $"{RowMark.Of(ignoredSourceFailing, everyRepo: false)}|{RowMark.Tip(ignoredSourceFailing, everyRepo: false)}");
        Check("mark: the releases failing: red", MarkKind.Failed, RowMark.Of(new Repo { Path = "o/r", Error = "Not found." }, everyRepo: false));

        // Files the clone left out, their names not allowed on Windows.
        Repo LeftOutRepo(bool fullSource = true, string sourceError = "") => new()
        {
            Path = "o/r", FullSource = fullSource, SourceError = sourceError,
            Source = new SourceState("abc", null, "main", "src/lib/parts*.cpp")
        };
        Check("mark: a file left out of the clone: grey", MarkKind.LeftOut, RowMark.Of(LeftOutRepo(), everyRepo: false));
        Check("... the tip names it", "Source code: 1 file left out, as Windows does not allow its name:\nsrc/lib/parts*.cpp",
            RowMark.Tip(LeftOutRepo(), everyRepo: false));
        Check("... none once the source is not wanted", MarkKind.None, RowMark.Of(LeftOutRepo(fullSource: false), everyRepo: false));
        Check("... red over it when its sync fails", "Failed|Source code: Clone failed.\nSource code: 1 file left out, as Windows does not allow its name:\nsrc/lib/parts*.cpp",
            $"{RowMark.Of(LeftOutRepo(sourceError: "Clone failed."), false)}|{RowMark.Tip(LeftOutRepo(sourceError: "Clone failed."), false)}");
        Check("... seven files: five named, the rest counted",
            "Source code: 7 files left out, as Windows does not allow their names:\na:1\na:2\na:3\na:4\na:5\nand 2 more",
            RowMark.LeftOutText([.. Enumerable.Range(1, 7).Select(i => $"a:{i}")]));

        // ----- the token, through Git's environment -----

        Dictionary<string, string> none = SourceSync.GitEnvironment(SiteOf("github.com"));
        Check("never a prompt", "0", none.GetValueOrDefault("GIT_TERMINAL_PROMPT"));
        Check("long paths always, first", "core.longpaths=true", $"{none["GIT_CONFIG_KEY_0"]}={none["GIT_CONFIG_VALUE_0"]}");
        Check("without a token: no header", false, none.Values.Any(v => v.StartsWith("Authorization", StringComparison.Ordinal)));
        Check("every setting counted", true,
            Enumerable.Range(0, int.Parse(none["GIT_CONFIG_COUNT"], CultureInfo.InvariantCulture)).All(i => none.ContainsKey($"GIT_CONFIG_KEY_{i}")));

        // SSH addresses of submodules, over HTTPS: the three public sites and the repository's own.
        string Rewrites(Dictionary<string, string> variables) => string.Join(" ", Enumerable
            .Range(0, int.Parse(variables["GIT_CONFIG_COUNT"], CultureInfo.InvariantCulture))
            .Where(i => variables[$"GIT_CONFIG_KEY_{i}"].EndsWith(".insteadOf", StringComparison.Ordinal))
            .Select(i => $"{variables[$"GIT_CONFIG_VALUE_{i}"]}>{variables[$"GIT_CONFIG_KEY_{i}"]["url.".Length..^".insteadOf".Length]}"));
        Check("SSH to HTTPS, the public sites", "git@github.com:>https://github.com/ ssh://git@github.com/>https://github.com/ "
            + "git@gitlab.com:>https://gitlab.com/ ssh://git@gitlab.com/>https://gitlab.com/ "
            + "git@codeberg.org:>https://codeberg.org/ ssh://git@codeberg.org/>https://codeberg.org/", Rewrites(none));
        Check("... and a server's own, to its own address", true,
            Rewrites(SourceSync.GitEnvironment(new Site { Host = "http://192.168.0.5:3000", Type = ApiType.Gitea }))
                .EndsWith("git@192.168.0.5:>http://192.168.0.5:3000/ ssh://git@192.168.0.5/>http://192.168.0.5:3000/", StringComparison.Ordinal));

        string Decoded(Dictionary<string, string> variables) => Encoding.UTF8.GetString(Convert.FromBase64String(
            variables["GIT_CONFIG_VALUE_1"]["Authorization: Basic ".Length..]));

        Dictionary<string, string> hub = SourceSync.GitEnvironment(new Site { Host = "github.com", Type = ApiType.GitHub, Token = "tok-1" });
        Check("with a token: long paths, then the header", "core.longpaths|True",
            $"{hub["GIT_CONFIG_KEY_0"]}|{hub["GIT_CONFIG_VALUE_1"].StartsWith("Authorization: Basic ", StringComparison.Ordinal)}");
        Check("GitHub: a header for its own address only", "http.https://github.com/.extraHeader", hub["GIT_CONFIG_KEY_1"]);
        Check("GitHub: the token as x-access-token's password", "x-access-token:tok-1", Decoded(hub));
        Check("GitLab: as oauth2's password", "oauth2:tok-2",
            Decoded(SourceSync.GitEnvironment(new Site { Host = "gitlab.com", Type = ApiType.GitLab, Token = "tok-2" })));
        Dictionary<string, string> tea = SourceSync.GitEnvironment(new Site { Host = "http://192.168.0.5:3000", Type = ApiType.Gitea, Token = "tok-3" });
        Check("Gitea: as the user name", "tok-3:x-oauth-basic", Decoded(tea));
        Check("Gitea without TLS: the header for its address", "http.http://192.168.0.5:3000/.extraHeader", tea["GIT_CONFIG_KEY_1"]);
        Check("the token is never in a setting's name", false, hub["GIT_CONFIG_KEY_1"].Contains("tok-1", StringComparison.Ordinal));

        // ----- what Git says -----
        // Fractions worked out in floating point: compared to four places.
        static double? Rounded(double? value) => value is { } v ? Math.Round(v, 4) : null;


        Check("receiving: most of the bar", 0.41, Rounded(SourceSync.Progress("Receiving objects:  45% (450/1000), 1.20 MiB | 2.00 MiB/s")));
        Check("resolving deltas", 0.90, Rounded(SourceSync.Progress("Resolving deltas: 100% (10/10), done.")));
        Check("checking out", 0.95, Rounded(SourceSync.Progress("Updating files:  50% (5/10)")));
        Check("other phases: no change", null, SourceSync.Progress("Counting objects:  10% (1/10)"));
        Check("the server's lines: no change", null, SourceSync.Progress("remote: Enumerating objects: 5, done."));

        Check("same remote with or without .git", true, SourceSync.SameRemote("https://github.com/o/r", "https://github.com/o/r.git"));
        Check("same remote, case and slash aside", true, SourceSync.SameRemote("https://GitHub.com/O/R/", "https://github.com/o/r.git"));
        Check("another repository", false, SourceSync.SameRemote("https://github.com/o/other.git", "https://github.com/o/r.git"));

        Check("the error, not the progress before it", "fatal: repository 'https://github.com/o/x.git/' not found",
            SourceSync.ErrorOf("Cloning into 'Source.part'...\nremote: Not Found\nfatal: repository 'https://github.com/o/x.git/' not found\n"));
        Check("an update over the user's changes", "error: Your local changes to the following files would be overwritten by merge:",
            SourceSync.ErrorOf("Updating 1a2b..3c4d\nerror: Your local changes to the following files would be overwritten by merge:\n\tREADME.md\nAborting\n"));

        // ----- Refresh only asks: what the site's branch is at -----

        Check("ls-remote: the commit", "7fd1a60b01f91b314f59955a4e4d4e80d8edf11d",
            SourceSync.RemoteHead("7fd1a60b01f91b314f59955a4e4d4e80d8edf11d\tHEAD\n"));
        Check("ls-remote: a SHA-256 commit", 64, SourceSync.RemoteHead(new string('a', 64) + "\trefs/heads/main\n")?.Length);
        Check("ls-remote: no commit in what it said", null, SourceSync.RemoteHead("warning: redirecting to https://example.com/o/r.git/\n"));

        var v1 = new VersionRef("v1", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), VersionKind.Release);
        var v2 = v1 with { Tag = "v2", Date = v1.Date!.Value.AddDays(1) };
        DateTimeOffset seen = v1.Date!.Value;

        Repo Make(VersionRef? current, VersionRef? latest, string? clone, string? siteAt, bool own = true) => new()
        {
            Path = "o/r", FullSource = own, Current = current, Latest = latest, CheckedAt = seen,
            Source = clone is null ? null : new SourceState(clone, null, "main"), SourceLatest = siteAt
        };

        Repo noClone = Make(v1, v1, null, null);
        Repo current = Make(v1, v1, "aaa1", "aaa1");
        Repo behind = Make(v1, v1, "aaa1", "bbb2");
        Repo neverDownloaded = Make(null, v1, null, null);
        Repo newRelease = Make(v1, v2, "aaa1", "aaa1");
        Repo notWanted = Make(v1, v1, "aaa1", "bbb2", own: false);

        Check("clone at what the site has: not behind", false, SourceSync.Behind(current));
        Check("the site has more: behind", true, SourceSync.Behind(behind));
        Check("never checked: not called behind", false, SourceSync.Behind(Make(v1, v1, "aaa1", null)));
        Check("no clone yet: source pending", true, SourceSync.Pending(noClone, everyRepo: false));
        Check("behind: source pending", true, SourceSync.Pending(behind, everyRepo: false));
        Check("up to date: nothing pending", false, SourceSync.Pending(current, everyRepo: false));
        Check("not asked for: nothing pending", false, SourceSync.Pending(notWanted, everyRepo: false));
        Check("... unless every repository is", true, SourceSync.Pending(notWanted, everyRepo: true));
        Repo outBehind = Make(v1, v1, "aaa1", "bbb2", own: false);
        outBehind.IgnoreSource = true;
        Repo outNoClone = Make(v1, v1, null, "bbb2", own: false);
        outNoClone.IgnoreSource = true;
        Check("ignore source: behind, nothing pending", false, SourceSync.Pending(outBehind, everyRepo: true));
        Check("ignore source: no clone, nothing pending", false, SourceSync.Pending(outNoClone, everyRepo: true));
        // The Files tab's settings: "Download releases" on unless said otherwise.
        static DownloadSettings S(bool every = false, bool show = false, bool releases = true) => new(releases, show, every);

        Check("ignore source: not in Update All", "notWanted",
            string.Join("|", SourceSync.UpdateAllList([outBehind, outNoClone, notWanted], S(every: true, show: false))
                .Select(r => r == notWanted ? "notWanted" : "ignored")));
        Check("release current, source behind: only the source is due", true, SourceSync.OnlySourceDue(behind, S(every: false, show: false)));
        Check("a newer release: not only the source", false, SourceSync.OnlySourceDue(newRelease, S(every: false, show: false)));
        Check("never downloaded: its Download is the release's", false, SourceSync.OnlySourceDue(neverDownloaded, S(every: false, show: false)));
        Check("Update All: a newer release, source behind, a clone to make for a downloaded repo",
            "newRelease|behind|noClone",
            string.Join("|", SourceSync.UpdateAllList([newRelease, behind, noClone, current, neverDownloaded, notWanted], S(every: false, show: false))
                .Select(r => r == newRelease ? "newRelease" : r == behind ? "behind" : r == noClone ? "noClone" : "other")));

        // ----- a release that is only source code, with the full source code -----
        // "Show source code with releases" off and the full source code on: the
        // clone is that source code, so the release is left aside and only Git works.

        var s1 = new VersionRef("v1", v1.Date, VersionKind.ReleaseSource);
        var s2 = new VersionRef("v2", v2.Date, VersionKind.ReleaseSource);
        var commit = new VersionRef("0123456789abcdef", v1.Date, VersionKind.Commit);
        Repo onlySource = Make(null, s1, null, null);
        Check("only source code, full source on, show source off: covered", true, SourceSync.ReleaseCovered(onlySource, S(every: false, show: false)));
        Check("... not with Show source code with releases on", false, SourceSync.ReleaseCovered(onlySource, S(every: false, show: true)));
        Check("... not without the full source code", false, SourceSync.ReleaseCovered(Make(null, s1, null, null, own: false), S(every: false, show: false)));
        Check("... by every repository's setting too", true, SourceSync.ReleaseCovered(Make(null, s1, null, null, own: false), S(every: true, show: false)));
        Check("... a repository with no releases, its newest commit: covered", true,
            SourceSync.ReleaseCovered(Make(null, commit, null, null), S(every: false, show: false)));
        Check("... a release with files of its own: never", false, SourceSync.ReleaseCovered(Make(null, v1, null, null), S(every: false, show: false)));

        // Redownload, of the version on disk, when that one is only source code.
        Repo sourceOnDisk = Make(s1, s1, "aaa1", "aaa1");
        Check("redownload, current only source code: the source code alone", true,
            SourceSync.RedownloadCovered(sourceOnDisk, S(every: false, show: false), filesThere: false));
        Check("... not while files of it are on disk", false, SourceSync.RedownloadCovered(sourceOnDisk, S(every: false, show: false), filesThere: true));
        Check("... not with Show source code with releases on", false, SourceSync.RedownloadCovered(sourceOnDisk, S(every: false, show: true), filesThere: false));
        Check("... not without the full source code", false,
            SourceSync.RedownloadCovered(Make(s1, s1, null, null, own: false), S(every: false, show: false), filesThere: false));
        Check("... by every repository's setting too", true,
            SourceSync.RedownloadCovered(Make(s1, s1, null, null, own: false), S(every: true, show: false), filesThere: false));
        Check("... a commit of a repository with no releases: covered", true,
            SourceSync.RedownloadCovered(Make(commit, commit, null, null), S(every: false, show: false), filesThere: false));
        Check("... a release with files of its own: never", false,
            SourceSync.RedownloadCovered(Make(v1, v1, null, null), S(every: false, show: false), filesThere: false));
        Check("... nothing on disk: nothing to redownload", false,
            SourceSync.RedownloadCovered(Make(null, s1, null, null), S(every: false, show: false), filesThere: false));
        Check("covered: no release due, the Download is Git's", "False|True",
            $"{SourceSync.ReleaseDue(onlySource, S(every: false, show: false))}|{SourceSync.OnlySourceDue(onlySource, S(every: false, show: false))}");
        Check("... with Show source code with releases on, the release's as before", "True|False",
            $"{SourceSync.ReleaseDue(onlySource, S(every: false, show: true))}|{SourceSync.OnlySourceDue(onlySource, S(every: false, show: true))}");
        Repo clonedOnly = Make(null, s1, "aaa1", "aaa1");
        Check("cloned and current: nothing due at all", "False|False",
            $"{SourceSync.ReleaseDue(clonedOnly, S(every: false, show: false))}|{SourceSync.OnlySourceDue(clonedOnly, S(every: false, show: false))}");

        // A newer source-only release over files on disk: not an update; the clone behind is.
        Repo overFiles = Make(v1, s2, "aaa1", "aaa1");
        Repo coveredBehind = Make(null, s1, "aaa1", "bbb2");
        Repo coveredNoClone = Make(null, s1, null, "bbb2");
        Check("covered: not a release update", false, SourceSync.ReleaseUpdate(overFiles, S(every: false, show: false)));
        Check("Update All: a covered one cloned and behind; not one never cloned, nor one current",
            "coveredBehind",
            string.Join("|", SourceSync.UpdateAllList([overFiles, coveredBehind, coveredNoClone, clonedOnly], S(every: false, show: false))
                .Select(r => r == coveredBehind ? "coveredBehind" : "other")));
        Check("... with Show source code with releases on: the newer release, as before", "overFiles",
            string.Join("|", SourceSync.UpdateAllList([overFiles, coveredBehind, coveredNoClone, clonedOnly], S(every: false, show: true))
                .Select(r => r == overFiles ? "overFiles" : "other")));

        // ----- Redownload and the source code -----
        // Asked whenever the source code is downloaded and something is: the
        // clone there, or recorded and deleted by hand (the user's case), or
        // release files.

        Repo deletedClone = Make(null, v1, "aaa1", "aaa1");
        Check("redownload: a clone there: asked", true, SourceSync.RedownloadOffersSource(deletedClone, everyRepo: false, cloneThere: true));
        Check("... its Source folder deleted by hand: asked all the same", true,
            SourceSync.RedownloadOffersSource(deletedClone, everyRepo: false, cloneThere: false));
        Check("... release files, never cloned: asked", true, SourceSync.RedownloadOffersSource(Make(v1, v1, null, null), false, false));
        Check("... nothing downloaded: not asked", false, SourceSync.RedownloadOffersSource(Make(null, v1, null, null), false, false));
        Check("... the source code not downloaded: not asked", false,
            SourceSync.RedownloadOffersSource(Make(v1, v1, "aaa1", "aaa1", own: false), everyRepo: false, cloneThere: true));
        Check("... by every repository's setting: asked", true,
            SourceSync.RedownloadOffersSource(Make(v1, v1, null, null, own: false), everyRepo: true, cloneThere: false));
        Check("the question, the clone there, with the release",
            "Also download the source code of Hello again?\n\nIts Source folder goes to the Recycle Bin, and the full source code is downloaded again with Git, after the release's files.",
            SourceSync.RedownloadQuestion("Hello", withRelease: true, cloneThere: true));
        Check("... the clone gone, with the release",
            "Also download the source code of Hello again?\n\nIts Source folder is not there: the full source code is downloaded with Git, after the release's files.",
            SourceSync.RedownloadQuestion("Hello", withRelease: true, cloneThere: false));
        Check("... the clone gone, the source code alone",
            "Download the source code of Hello again?\n\nIts Source folder is not there: the full source code is downloaded with Git.",
            SourceSync.RedownloadQuestion("Hello", withRelease: false, cloneThere: false));

        // ----- "Download releases" and "Show source code with releases", here or in the Files tab -----

        Repo own2 = Make(null, v1, null, null, own: false);
        Check("download releases: the Files tab's alone", true, SourceSync.ReleasesWanted(own2, S(releases: true)));
        Check("... neither place: no releases", false, SourceSync.ReleasesWanted(own2, S(releases: false)));
        own2.DownloadReleases = true;
        Check("... the repository's alone", true, SourceSync.ReleasesWanted(own2, S(releases: false)));
        own2.DownloadReleases = false;

        Repo showHere = Make(null, v1, null, null, own: false);
        showHere.ShowSource = true;
        Check("show source: the repository's alone, releases downloaded", true, SourceSync.ShowSourceWanted(showHere, S(releases: true)));
        Check("... the Files tab's alone", true, SourceSync.ShowSourceWanted(own2, S(releases: true, show: true)));
        Check("... ignored with releases off in both places", "False|False",
            $"{SourceSync.ShowSourceWanted(showHere, S(releases: false))}|{SourceSync.ShowSourceWanted(own2, S(releases: false, show: true))}");
        showHere.DownloadReleases = true;
        Check("... back with the repository's own Download releases", true, SourceSync.ShowSourceWanted(showHere, S(releases: false)));

        // Releases off: never a release to download; the source code alone, when it is wanted.
        Repo sourceOnlyRepo = Make(null, v1, null, null);
        Check("releases off: no release due", false, SourceSync.ReleaseDue(sourceOnlyRepo, S(releases: false)));
        Check("... the Download is Git's when it downloads the source code", true, SourceSync.OnlySourceDue(sourceOnlyRepo, S(releases: false)));
        Check("... nothing at all without it", "False|False",
            $"{SourceSync.ReleaseDue(own2, S(releases: false))}|{SourceSync.OnlySourceDue(own2, S(releases: false))}");
        Repo releasesOffBehind = Make(v1, v2, "aaa1", "bbb2");
        Repo releasesOffCloned = Make(null, v2, "aaa1", "bbb2");
        Check("... Update All: no newer release, the clones behind", "behind|cloned",
            string.Join("|", SourceSync.UpdateAllList([releasesOffBehind, releasesOffCloned, sourceOnlyRepo], S(releases: false))
                .Select(r => r == releasesOffBehind ? "behind" : r == releasesOffCloned ? "cloned" : "other")));
        Check("... with the repository's own Download releases: the newer release", true,
            SourceSync.ReleaseUpdate(new Repo { Path = "o/r", Current = v1, Latest = v2, CheckedAt = seen, DownloadReleases = true }, S(releases: false)));

        // A release with only source code and the repository's own Show source code: not covered.
        Repo showOwn = Make(null, s1, null, null);
        showOwn.ShowSource = true;
        Check("only source code, its own Show source code on: the release's, not covered", "False|True",
            $"{SourceSync.ReleaseCovered(showOwn, S())}|{SourceSync.ReleaseDue(showOwn, S())}");
        Check("... covered again with releases off in both places", true, SourceSync.ReleaseCovered(showOwn, S(releases: false)));

        // Ignore releases on refresh: the source code still pending, as for any repository.
        Repo ignoredBehind = Make(v1, v1, "aaa1", "bbb2");
        ignoredBehind.IgnoreOnRefresh = true;
        Check("releases ignored on refresh: its source code still pending", "True|True",
            $"{SourceSync.Pending(ignoredBehind, everyRepo: false)}|{SourceSync.OnlySourceDue(ignoredBehind, S())}");

        // Files deleted from the disk, as Refresh found: downloaded again, from the row and Update All.
        Repo gone = Make(v1, v1, null, null, own: false);
        gone.CurrentGone = true;
        Repo goneOlder = Make(v1, v2, null, null, own: false);
        goneOlder.CurrentGone = true;
        Check("files deleted: the release is due again", "Redownload|True|True",
            $"{VersionState.StatusOf(gone)}|{SourceSync.ReleaseDue(gone, S())}|{SourceSync.ReleaseUpdate(gone, S())}");
        Check("... with a newer version too: that one, the same way", "Redownload|True",
            $"{VersionState.StatusOf(goneOlder)}|{SourceSync.ReleaseUpdate(goneOlder, S())}");
        Check("... in Update All, beside a newer release", "gone|goneOlder|newRelease",
            string.Join("|", SourceSync.UpdateAllList([gone, goneOlder, newRelease, Make(v1, v1, null, null, own: false)], S())
                .Select(r => r == gone ? "gone" : r == goneOlder ? "goneOlder" : r == newRelease ? "newRelease" : "other")));
        Repo upToDate = Make(v1, v1, null, null, own: false);
        upToDate.Name = "Alpha";
        gone.Name = "Zed";
        Check("... and with the updates in Updates on top", "Zed|Alpha",
            string.Join("|", RepoSorting.Sort([upToDate, gone], RepoOrder.UpdatesFirst, S()).Select(r => r.Name)));

        // A version that is only source code, covered by an up-to-date clone (full source code on, "Show source
        // code with releases" off), has nothing to do and no button. The sorts used to put first a cloned
        // repository with no releases, never downloaded otherwise, and one whose old commit download was
        // marked deleted (user's report).
        var commitNew = new VersionRef("1111111111aaaaaaaaaa", v2.Date, VersionKind.Commit);
        var commitOld = new VersionRef("2222222222bbbbbbbbbb", v1.Date, VersionKind.Commit);
        Repo cloned = Make(null, commitNew, "aaa1", "aaa1");
        cloned.Name = "Cloned";
        Repo oldGone = Make(commitOld, commitNew, "aaa1", "aaa1");
        oldGone.Name = "Deleted";
        oldGone.CurrentGone = true;
        Repo clonedBehind = Make(null, commitNew, "aaa1", "bbb2");
        clonedBehind.Name = "Behind";
        Repo notCloned = Make(null, commitNew, null, "aaa1");
        notCloned.Name = "Never";
        List<Repo> covered = [upToDate, cloned, oldGone, clonedBehind, notCloned];
        string Sorted(RepoOrder order, DownloadSettings settings) => string.Join("|", RepoSorting.Sort(covered, order, settings).Select(r => r.Name));
        Check("covered by the clone: Updates on top puts first only the clone behind", "Behind|Alpha|Cloned|Deleted|Never",
            Sorted(RepoOrder.UpdatesFirst, S(every: false, show: false)));
        Check("... as Update All lists", "Behind", string.Join("|", SourceSync.UpdateAllList(covered, S(every: false, show: false)).Select(r => r.Name)));
        Check("... Not Downloaded on top only the one never cloned", "Never|Alpha|Behind|Cloned|Deleted",
            Sorted(RepoOrder.NotDownloadedFirst, S(every: false, show: false)));
        Check("... the rows agree: no button but for those two", "Behind|Never",
            string.Join("|", covered.Where(r => SourceSync.ReleaseDue(r, S(every: false, show: false)) || SourceSync.Pending(r, everyRepo: false)).Select(r => r.Name)
                .Order(StringComparer.Ordinal)));
        Check("with Show source code with releases on, the releases are due again: the deleted one is an update", "Deleted|Alpha|Behind|Cloned|Never",
            Sorted(RepoOrder.UpdatesFirst, S(every: false, show: true)));
        Check("... and the ones whose release never came, not downloaded", "Behind|Cloned|Never|Alpha|Deleted",
            Sorted(RepoOrder.NotDownloadedFirst, S(every: false, show: true)));

        // Download All (user's request): the repositories never downloaded whose row offers Download.
        Repo neverChecked = new() { Path = "o/r", Name = "Unchecked" };
        Repo failedCheck = new() { Path = "o/r", Name = "Failed", Error = "Not found" };
        Repo neverRelease = Make(null, v1, null, null, own: false);
        neverRelease.Name = "New";
        Repo noReleases = Make(null, null, null, null);
        noReleases.Name = "NoReleases";
        List<Repo> firsts = [upToDate, neverChecked, failedCheck, neverRelease, noReleases, cloned, notCloned, clonedBehind, oldGone];
        string Firsts(DownloadSettings settings) =>
            string.Join("|", SourceSync.DownloadAllList(firsts, settings).Select(r => r.Name).Order(StringComparer.Ordinal));
        Check("Download All: a release never downloaded, a clone never made (one with no releases too); not one never checked or failed, with no Download",
            "Never|New|NoReleases", Firsts(S(every: false, show: false)));
        Check("... the same as the rows that offer a first Download",
            "Never|New|NoReleases",
            string.Join("|", firsts.Where(r => !SourceSync.Downloaded(r, S(every: false, show: false))
                    && (SourceSync.ReleaseDue(r, S(every: false, show: false)) || SourceSync.Pending(r, everyRepo: false)))
                .Select(r => r.Name).Order(StringComparer.Ordinal)));
        Check("... never what Update All has", 0,
            SourceSync.DownloadAllList(firsts, S()).Intersect(SourceSync.UpdateAllList(firsts, S())).Count());
        Check("... releases off: only the clones to make", "Never|NoReleases", Firsts(S(every: false, show: false, releases: false)));

        static string Button((List<Repo> Repos, bool Downloads) all) =>
            all.Repos.Count == 0 ? "greyed" : (all.Downloads ? "Download All: " : "Update All: ") + string.Join("|", all.Repos.Select(r => r.Name));
        Check("the button: an update anywhere makes it Update All, with only the updates", "Update All: Behind",
            Button(SourceSync.UpdateOrDownloadAll([neverRelease, clonedBehind, cloned], S(every: false, show: false))));
        Check("... with no update, Download All", "Download All: New", Button(SourceSync.UpdateOrDownloadAll([neverRelease, cloned], S(every: false, show: false))));
        Check("... with neither, greyed out", "greyed", Button(SourceSync.UpdateOrDownloadAll([upToDate, cloned, neverChecked], S(every: false, show: false))));
        Check("... not with releases off: they are not downloaded", "False|False",
            $"{SourceSync.ReleaseDue(gone, S(releases: false))}|{SourceSync.UpdateAllList([gone], S(releases: false)).Count > 0}");
        Repo goneSource = Make(v1, s1, "aaa1", "aaa1");
        goneSource.CurrentGone = true;
        Check("... nor a release only of source code that the clone covers", false, SourceSync.ReleaseDue(goneSource, S()));
        Check("... nor a version never downloaded: a plain Download", RepoStatus.Download,
            VersionState.StatusOf(new Repo { Path = "o/r", Latest = v1, CheckedAt = seen, CurrentGone = true }));

        // ----- finding Git -----

        string? before = Environment.GetEnvironmentVariable(SourceSync.GitVariable);

        try
        {
            Environment.SetEnvironmentVariable(SourceSync.GitVariable, @"C:\nowhere\git.exe");
            Check("pointed at nothing: no Git", null, SourceSync.FindGit());
            string fake = Touch(Path.Combine(AppPaths.BaseDir, "FakeGit", "git.exe"));
            Environment.SetEnvironmentVariable(SourceSync.GitVariable, fake);
            Check("pointed at a git.exe: that one", fake, SourceSync.FindGit());
        }
        finally
        {
            Environment.SetEnvironmentVariable(SourceSync.GitVariable, before);
        }

        Check("this computer's Git is found", true, SourceSync.FindGit() is not null);
        Check("the question names how many", true, SourceSync.NoGitQuestion(3).Contains("3 repositories", StringComparison.Ordinal));
        Check("... and one", true, SourceSync.NoGitQuestion(1).Contains("1 repository ", StringComparison.Ordinal));

        // ----- the Refresh menu -----

        static string Items(List<RefreshChoice>? choices) => choices is null
            ? "(no menu)"
            : string.Join(" | ", choices.Select(c => (c.Enabled ? "" : "(off) ") + c.Text));

        var counts = new RefreshCounts(All: 10, AllChecked: 9, Folder: 3, FolderChecked: 3, AllSource: 2, FolderSource: 0);
        Check("no source anywhere, All: a click does it, no menu", "(no menu)", Items(RefreshChoices.Build(false, null, counts)));
        Check("no source anywhere, a folder: releases of all or of the folder",
            "Refresh Releases - All (9 repositories, 1 ignored) | Refresh Releases - PC (3 repositories)",
            Items(RefreshChoices.Build(false, "PC", counts)));
        Check("source, All: no folder items",
            "Refresh Everything (9 repositories, 1 ignored) | Refresh Releases - All (9 repositories, 1 ignored) | Refresh Source Code - All (2 repositories)",
            Items(RefreshChoices.Build(true, null, counts)));
        Check("source, a folder: all five, the folder's source greyed (none there)",
            "Refresh Everything (9 repositories, 1 ignored) | Refresh Releases - All (9 repositories, 1 ignored) | "
            + "Refresh Releases - A&&B (3 repositories) | Refresh Source Code - All (2 repositories) | (off) Refresh Source Code - A&&B (0 repositories)",
            Items(RefreshChoices.Build(true, "A&B", counts)));
        Check("source, a folder: what each item does",
            "Everything/all Releases/all Releases/folder SourceCode/all SourceCode/folder",
            string.Join(" ", RefreshChoices.Build(true, "PC", counts)!.Select(c => $"{c.Part}/{(c.InFolder ? "folder" : "all")}")));

        // The row menu's Refresh: one repository, as the button with All selected.
        static string Parts(List<RefreshChoice> choices) => string.Join(" ", choices.Select(c => c.Part));
        Check("a row without its source code: one Refresh, of its releases", "Refresh|Releases",
            Items(RefreshChoices.ForRepo(releasesChecked: true, withSource: false)) + "|" + Parts(RefreshChoices.ForRepo(true, false)));
        Check("... greyed when its releases are ignored on refresh", "(off) Refresh", Items(RefreshChoices.ForRepo(releasesChecked: false, withSource: false)));
        Check("a row with its source code: the button's three parts",
            "Refresh Everything | Refresh Releases | Refresh Source Code|Everything Releases SourceCode",
            Items(RefreshChoices.ForRepo(true, true)) + "|" + Parts(RefreshChoices.ForRepo(true, true)));
        Check("... its releases ignored: only that one greyed", "Refresh Everything | (off) Refresh Releases | Refresh Source Code",
            Items(RefreshChoices.ForRepo(releasesChecked: false, withSource: true)));

        // ----- saved, exported, imported -----

        Site github = SiteStore.List().First(s => s.Host == "github.com");
        var repo = new Repo { Name = "Full", SiteId = github.Id, Path = "full/source", Folder = "Full", FullSource = true };
        long id = RepoStore.Save(repo);
        Check("its own setting saved", true, RepoStore.Get(id)!.FullSource);
        Check("ignore source: off by default", false, RepoStore.Get(id)!.IgnoreSource);
        repo.IgnoreSource = true;
        RepoStore.Save(repo);
        Check("ignore source saved", true, RepoStore.Get(id)!.IgnoreSource);
        Check("download releases and show source code, its own: off by default", "False|False",
            $"{RepoStore.Get(id)!.DownloadReleases}|{RepoStore.Get(id)!.ShowSource}");
        repo.DownloadReleases = true;
        repo.ShowSource = true;
        RepoStore.Save(repo);
        Check("... saved", "True|True", $"{RepoStore.Get(id)!.DownloadReleases}|{RepoStore.Get(id)!.ShowSource}");
        Check("favorite: off by default", false, RepoStore.Get(id)!.Favorite);
        repo.Favorite = true;
        RepoStore.Save(repo);
        Check("... saved", true, RepoStore.Get(id)!.Favorite);
        Check("no clone yet", null, RepoStore.Get(id)!.Source);

        var when = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        RepoStore.SetSource(id, new SourceState("0123456789abcdef", when, "main"), string.Empty);
        SourceState? saved = RepoStore.Get(id)!.Source;
        Check("the clone's commit saved", "0123456789abcdef|0123456|main", $"{saved?.Commit}|{saved?.Short}|{saved?.Branch}");
        Check("its date", when, saved?.Date);
        Check("nothing left out", string.Empty, saved?.LeftOut);
        RepoStore.SetSource(id, saved! with { LeftOut = "aux.h\nsrc/a*.c" }, string.Empty);
        Check("files left out saved, one per line", "aux.h|src/a*.c", string.Join('|', RepoStore.Get(id)!.Source!.LeftOutPaths));
        RepoStore.SetSource(id, saved, string.Empty);
        Check("... and cleared by a clone without them", string.Empty, RepoStore.Get(id)!.Source!.LeftOut);
        Check("a sync that worked: what the site has is that commit", "0123456789abcdef", RepoStore.Get(id)!.SourceLatest);
        RepoStore.SetSourceLatest(id, "fedcba9876543210", string.Empty);
        Check("a check found newer: behind", true, SourceSync.Behind(RepoStore.Get(id)!));
        RepoStore.SetSourceLatest(id, null, "fatal: unable to access");
        Check("a check that failed keeps the last commit seen and says why", "fedcba9876543210|fatal: unable to access",
            $"{RepoStore.Get(id)!.SourceLatest}|{RepoStore.Get(id)!.SourceError}");
        RepoStore.SetSource(id, saved, string.Empty);
        Check("shown as a commit: the SOURCE tag", true, saved!.ToVersion().IsSource);
        RepoStore.SetSource(id, saved, "fatal: something");
        Check("a failed update keeps the commit and says why", "0123456|fatal: something",
            $"{RepoStore.Get(id)!.Source?.Short}|{RepoStore.Get(id)!.SourceError}");

        string json = DataTransfer.ToJson(DataTransfer.Collect(FilterStore.List(), [RepoStore.Get(id)!], SiteStore.List()), when);
        Check("exported", true, json.Contains("\"fullSource\": true", StringComparison.Ordinal));
        Check("imported back", true, DataTransfer.Parse(json).Repos.Single().FullSource);
        Check("a file from before it: off", false,
            DataTransfer.Parse(json.Replace("\"fullSource\": true", "\"other\": 1", StringComparison.Ordinal)).Repos.Single().FullSource);
        Check("ignore source exported", true, json.Contains("\"ignoreSource\": true", StringComparison.Ordinal));
        Check("... imported back", true, DataTransfer.Parse(json).Repos.Single().IgnoreSource);
        Check("... a file from before it: off", false,
            DataTransfer.Parse(json.Replace("\"ignoreSource\": true", "\"other2\": 1", StringComparison.Ordinal)).Repos.Single().IgnoreSource);
        Check("download releases and show source code exported", true,
            json.Contains("\"downloadReleases\": true", StringComparison.Ordinal) && json.Contains("\"showSource\": true", StringComparison.Ordinal));
        Check("... imported back", "True|True",
            $"{DataTransfer.Parse(json).Repos.Single().DownloadReleases}|{DataTransfer.Parse(json).Repos.Single().ShowSource}");
        string older = json.Replace("\"downloadReleases\": true", "\"other3\": 1", StringComparison.Ordinal)
            .Replace("\"showSource\": true", "\"other4\": 1", StringComparison.Ordinal);
        Check("... a file from before them: off, the Files tab deciding", "False|False",
            $"{DataTransfer.Parse(older).Repos.Single().DownloadReleases}|{DataTransfer.Parse(older).Repos.Single().ShowSource}");
        Check("favorite exported", true, json.Contains("\"favorite\": true", StringComparison.Ordinal));
        Check("... imported back", true, DataTransfer.Parse(json).Repos.Single().Favorite);
        Check("... a file from before it: off", false,
            DataTransfer.Parse(json.Replace("\"favorite\": true", "\"other5\": 1", StringComparison.Ordinal)).Repos.Single().Favorite);
        RepoStore.Delete(id);
        DataTransfer.Import(DataTransfer.Parse(json));
        Repo? back = RepoStore.List().FirstOrDefault(r => r.Path == "full/source");
        Check("... and the favorite saved by the import", true, back?.Favorite);
        Check("... and saved by the import, with its own setting", "True|True", $"{back?.FullSource}|{back?.IgnoreSource}");
        Check("... and its own releases settings", "True|True", $"{back?.DownloadReleases}|{back?.ShowSource}");
        RepoStore.Delete([.. RepoStore.List().Where(r => r.Path == "full/source").Select(r => r.Id)]);

        AutoCheck.SetCheckSource(true);
        Check("automatic check: also the source code", true, AutoCheck.Load().CheckSource);
        AutoCheck.SetCheckSource(false);
        Check("automatic check: releases only again", false, AutoCheck.Load().CheckSource);

        Check("full source: off by default", false, PreferenceStore.FullSource());
        PreferenceStore.SetFullSource(true);
        Check("full source: on", true, PreferenceStore.FullSource());
        PreferenceStore.SetFullSource(false);

        // On in a new database, and in one from before the option (no value saved), as the user asked.
        Check("download releases: on by default", "True|", $"{PreferenceStore.DownloadReleases()}|{PreferenceStore.Get("DownloadReleases")}");
        PreferenceStore.SetDownloadReleases(false);
        Check("... can be turned off", false, PreferenceStore.DownloadReleases());
        PreferenceStore.SetDownloadReleases(true);
        Check("... and on again", true, PreferenceStore.DownloadReleases());
        Check("the settings together, as saved", new DownloadSettings(true, false, false), DownloadSettings.Saved());

        // ----- the Source folder among the other files -----

        string folder = AppsPath("FullSource", "Repo");
        Touch(Path.Combine(folder, "app (v1).zip"));
        string objectFile = Touch(Path.Combine(folder, "Source", ".git", "objects", "ab", "cdef"));
        File.SetAttributes(objectFile, FileAttributes.ReadOnly);
        Touch(Path.Combine(folder, "Source.part", "half"));

        (PathMoves moves, List<string> _) = OldFolder.MoveAside(folder, []);
        Check("Old: the version's file moved", true, File.Exists(Path.Combine(folder, "Old", "app (v1).zip")));
        Check("Old: the clone stays where it is", true, File.Exists(objectFile));
        Check("Old: so does a clone being made", true, Directory.Exists(Path.Combine(folder, "Source.part")));
        Check("Old: only the file moved", 1, moves.Count);

        // Moving the downloads to another drive copies, then deletes: Git's read-only files too.
        string moved = AppsPath("FullSource", "Moved");
        List<string> left = FolderTransfer.MoveEntries([Path.Combine(folder, "Source")], moved, null, alwaysCopy: true);
        Check("copied and deleted, read-only files and all", 0, left.Count);
        Check("the copy is there", true, File.Exists(Path.Combine(moved, "Source", ".git", "objects", "ab", "cdef")));
        Check("the original is gone", false, Directory.Exists(Path.Combine(folder, "Source")));

        SourceSync.DeleteTree(Path.Combine(moved, "Source"));
        Check("a clone deleted, read-only files and all", false, Directory.Exists(Path.Combine(moved, "Source")));
        Directory.Delete(AppsPath("FullSource"), recursive: true);
    }

    /// <summary>A repository's downloads include its clone: deleted with them, to the Recycle Bin.</summary>
    private static void TestRemovalWithSource()
    {
        Section("Deleting a repository with its source code");

        Site github = SiteStore.List().First(s => s.Host == "github.com");
        List<FilterFolder> filters = FilterStore.List();
        var repo = new Repo { Name = "Cloned", SiteId = github.Id, Path = "removal/cloned", Folder = "Cloned", FullSource = true };
        RepoStore.Save(repo);
        string folder = DownloadPaths.FullFolder(DownloadPaths.RepoFolder(repo, filters));
        string head = Touch(Path.Combine(folder, "Source", ".git", "HEAD"), "ref: refs/heads/main");
        File.SetAttributes(head, FileAttributes.ReadOnly);
        Touch(Path.Combine(folder, "Source", "README.md"));

        Check("nothing recorded, but a clone: has downloads", true, RepoRemoval.HasDownloads(RepoStore.Get(repo.Id)!, filters));

        string bin = Path.Combine(AppPaths.BaseDir, "TestRecycleBin2");
        var recycled = new List<string>();

        List<(string Path, string Reason)> Recycle(IReadOnlyList<string> paths)
        {
            Directory.CreateDirectory(bin);

            foreach (string path in paths)
            {
                string target = Path.Combine(bin, Path.GetFileName(path));

                if (Directory.Exists(path))
                {
                    Directory.Move(path, target);
                }
                else
                {
                    File.Move(path, target);
                }

                recycled.Add(Path.GetFileName(path));
            }

            return [];
        }

        RemovalResult result = RepoRemoval.DeleteDownloads([RepoStore.Get(repo.Id)!], filters, recycle: Recycle);
        Check("no warnings", 0, result.Warnings.Count);
        Check("the clone went to the Recycle Bin whole", "Source", string.Join("|", recycled));
        Check("its read-only mark taken off first", false,
            (File.GetAttributes(Path.Combine(bin, "Source", ".git", "HEAD")) & FileAttributes.ReadOnly) != 0);
        Check("the folder, empty now, removed", false, Directory.Exists(folder));

        // ----- Redownload of the source code: the clone alone to the Recycle Bin -----

        Directory.Delete(bin, recursive: true);
        recycled.Clear();
        string again = Touch(Path.Combine(folder, "Source", ".git", "HEAD"), "ref: refs/heads/main");
        File.SetAttributes(again, FileAttributes.ReadOnly);
        Touch(Path.Combine(folder, "Source.part", "half"));
        Touch(Path.Combine(folder, "app (v1).zip"));
        Check("redownload: the clone went", null, RepoRemoval.RecycleSource(RepoStore.Get(repo.Id)!, filters, recycle: Recycle));
        Check("... with one cut off half-made, and nothing else", "Source|Source.part|app (v1).zip",
            string.Join("|", recycled.Order(StringComparer.Ordinal)) + "|" + string.Join("|", Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName)));
        Check("... its read-only mark taken off first", false,
            (File.GetAttributes(Path.Combine(bin, "Source", ".git", "HEAD")) & FileAttributes.ReadOnly) != 0);

        // Windows asked to delete it for good (names too long for the Recycle Bin), and the user said no.
        Touch(Path.Combine(folder, "Source", ".git", "HEAD"), "ref: refs/heads/main");
        string? kept = RepoRemoval.RecycleSource(RepoStore.Get(repo.Id)!, filters,
            recycle: paths => [.. paths.Select(p => (p, "not deleted, as asked"))]);
        Check("not moved: said, and the clone left as it was",
            "the Source folder was not moved to the Recycle Bin (not deleted, as asked), so it was not downloaded again.|True",
            $"{kept}|{File.Exists(Path.Combine(folder, "Source", ".git", "HEAD"))}");

        RepoStore.Delete(repo.Id);
        Directory.Delete(bin, recursive: true);
        Directory.Delete(folder, recursive: true);
    }

    /// <summary>
    /// Check Files and the full source code: the clone is recorded apart from
    /// the files, so a Source folder deleted by hand went unnoticed, the row
    /// still showing its commit with nothing to download.
    /// </summary>
    private static void TestFileCheckClones()
    {
        Section("Check Files: the source code folders");

        Site github = SiteStore.List().First(s => s.Host == "github.com");
        List<FilterFolder> filters = FilterStore.List();
        var kept = new Repo { Name = "Clone kept", SiteId = github.Id, Path = "check/kept", Folder = "Clone kept", FullSource = true };
        var gone = new Repo { Name = "Clone gone", SiteId = github.Id, Path = "check/gone", Folder = "Clone gone", FullSource = true };
        RepoStore.Save(kept);
        RepoStore.Save(gone);
        string keptFolder = DownloadPaths.FullFolder(DownloadPaths.RepoFolder(kept, filters));
        string goneFolder = DownloadPaths.FullFolder(DownloadPaths.RepoFolder(gone, filters));
        Touch(Path.Combine(keptFolder, "Source", ".git", "HEAD"), "ref: refs/heads/main");
        Touch(Path.Combine(goneFolder, "Source", ".git", "HEAD"), "ref: refs/heads/main");

        var state = new SourceState("0123456789abcdef0123456789abcdef01234567", DateTimeOffset.UtcNow, "main");
        RepoStore.SetSource(kept.Id, state, string.Empty);
        RepoStore.SetSource(gone.Id, state, string.Empty);

        FileCheckResult before = FileCheck.Run();
        Check("both clones there: none missing", 0, before.Missing.Count(m => m.IsClone));
        Require($"clones counted: {before.Clones}", before.Clones >= 2);
        Check("... and said so", true, before.CheckedText.EndsWith($"{before.Clones} source code folders", StringComparison.Ordinal));

        // The user deletes one Source folder by hand.
        SourceSync.DeleteTree(Path.Combine(goneFolder, "Source"));
        FileCheckResult after = FileCheck.Run();
        List<MissingFile> missing = [.. after.Missing.Where(m => m.IsClone)];
        Check("the deleted clone is missing", "Clone gone", string.Join("|", missing.Select(m => m.RepoName)));
        Check("... shown with its branch and commit, as a folder",
            $"Clone gone source code (main @ 0123456): {DownloadPaths.ToRelative(Path.Combine(goneFolder, "Source"))}{Path.DirectorySeparatorChar}",
            missing[0].Text);
        Check("... counted apart from the files", "1 missing source code folder", new FileCheckResult(0, missing, [], 0).MissingText);
        Check("... both", "2 missing files and 1 missing source code folder",
            new FileCheckResult(5, [new(1, "a", "v1", "x"), new(1, "a", "v1", "y"), .. missing], [], 0).MissingText);
        Check("what was checked, without files", "2 source code folders", new FileCheckResult(0, [], [], 0, Clones: 2).CheckedText);
        MissingFile noFiles = new(2, "b", "v2", "b", NoFiles: true);
        Check("missing: a version with no files on record alone", "1 version with no files on record",
            new FileCheckResult(0, [noFiles], [], 0).MissingText);
        Check("... with files and folders", "2 missing files, 1 missing source code folder and 2 versions with no files on record",
            new FileCheckResult(5, [new(1, "a", "v1", "x"), new(1, "a", "v1", "y"), .. missing, noFiles, noFiles], [], 0).MissingText);
        Check("... with files", "1 missing file and 1 version with no files on record",
            new FileCheckResult(5, [new(1, "a", "v1", "x"), noFiles], [], 0).MissingText);
        Check("nothing missing, as before", "0 missing files", new FileCheckResult(5, [], ["loose"], 0).MissingText);
        Check("... with both", "1,368 recorded files and 1 source code folder", new FileCheckResult(1368, [], [], 0, Clones: 1).CheckedText);

        // A Source folder with files but no .git is no clone Git can update.
        Touch(Path.Combine(keptFolder, "Source", "README.md"));
        SourceSync.DeleteTree(Path.Combine(keptFolder, "Source", ".git"));
        Check("files left without .git: missing too", 2, FileCheck.Run().Missing.Count(m => m.IsClone));
        Touch(Path.Combine(keptFolder, "Source", ".git", "HEAD"), "ref: refs/heads/main");

        // Put back before Forget: still recorded.
        FileCheck.ForgetMissing([.. FileCheck.Run().Missing.Where(m => m.RepoId == kept.Id)]);
        Check("put back before Forget: its record kept", state.Commit, RepoStore.Get(kept.Id)!.Source?.Commit);

        RepoStore.SetSourceLatest(gone.Id, state.Commit, string.Empty);
        Check("before Forget: the row has nothing to download", false, SourceSync.Pending(RepoStore.Get(gone.Id)!, everyRepo: false));
        FileCheck.ForgetMissing(missing);
        Repo forgotten = RepoStore.Get(gone.Id)!;
        Check("forgotten: no clone recorded", null, forgotten.Source);
        Check("... the site's commit still known", state.Commit, forgotten.SourceLatest);
        Check("... so the source code is due again", true, SourceSync.Pending(forgotten, everyRepo: false));
        Check("... and no longer missing", 0, FileCheck.Run().Missing.Count(m => m.IsClone));

        RepoStore.Delete([kept.Id, gone.Id]);
        SourceSync.DeleteTree(keptFolder);
        SourceSync.DeleteTree(goneFolder);
    }


    /// <summary>
    /// Long paths, with Git itself: a submodule whose file names, in a deep
    /// folder, pass 260 characters (a real project failed that way at a deep
    /// submodule). Cloned with the environment Git-Sync gives Git, it works;
    /// without core.longpaths it fails, which shows the test can see it.
    /// Local repositories only: nothing is downloaded.
    /// </summary>
    private static void TestLongPathClone()
    {
        Section("Full source code: paths over 260 characters");

        if (SourceSync.FindGit() is not { } git)
        {
            Console.WriteLine("  (no Git on this computer: skipped)");
            return;
        }

        string root = Path.Combine(AppPaths.BaseDir, "LongPaths");

        if (Directory.Exists(root))
        {
            SourceSync.DeleteTree(root);
        }

        (int Exit, string Output) Git(string folder, IReadOnlyDictionary<string, string>? variables, params string[] arguments)
        {
            var start = new ProcessStartInfo(git)
            {
                WorkingDirectory = folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            foreach (string argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            foreach ((string name, string value) in variables ?? new Dictionary<string, string>())
            {
                start.Environment[name] = value;
            }

            // A local submodule needs file:// allowed (off by default since Git 2.38.1).
            int count = int.Parse(start.Environment.TryGetValue("GIT_CONFIG_COUNT", out string? n) && n is not null ? n : "0", CultureInfo.InvariantCulture);
            start.Environment["GIT_CONFIG_COUNT"] = (count + 1).ToString(CultureInfo.InvariantCulture);
            start.Environment[$"GIT_CONFIG_KEY_{count}"] = "protocol.file.allow";
            start.Environment[$"GIT_CONFIG_VALUE_{count}"] = "always";

            using Process process = Process.Start(start)!;
            string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, output);
        }

        // A library with one file of a long name, and a project with it as a submodule.
        string lib = Path.Combine(root, "lib");
        Directory.CreateDirectory(lib);
        Git(lib, null, "init", "-q", "-b", "main");
        string longName = new string('n', 150) + ".txt";
        File.WriteAllText(Path.Combine(lib, longName), "long");
        Git(lib, null, "add", ".");
        Git(lib, null, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "lib");

        string app = Path.Combine(root, "app");
        Directory.CreateDirectory(app);
        Git(app, null, "init", "-q", "-b", "main");
        Git(app, null, "submodule", "add", "-q", lib.Replace('\\', '/'), "contrib/library");
        Git(app, null, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "app");

        // A repo folder deep enough that the submodule's file passes 260
        // characters, but not its .git folder: Git refuses a $GIT_DIR of about
        // 220 ("'$GIT_DIR' too big"), long paths or not.
        string deep = Path.Combine(root, "Apps", new string('d', 30));
        Directory.CreateDirectory(deep);
        int length = Path.Combine(deep, "Source", "contrib", "library", longName).Length;
        int gitDir = Path.Combine(deep, "Source", ".git", "modules", "contrib", "library").Length;
        Require($"the file's path passes 260 characters ({length}), its .git folder stays under 220 ({gitDir})",
            length > 260 && gitDir < 220);

        Dictionary<string, string> gitSync = SourceSync.GitEnvironment(SiteOf("github.com"));
        var without = new Dictionary<string, string>(gitSync);
        without.Remove("GIT_CONFIG_COUNT");
        without.Remove("GIT_CONFIG_KEY_0");
        without.Remove("GIT_CONFIG_VALUE_0");

        (int failedExit, string failedOutput) = Git(deep, without, "clone", "-q", "--recurse-submodules", "--", app.Replace('\\', '/'), "Plain");
        Check("without long paths: Git fails", true, failedExit != 0 || failedOutput.Contains("too long", StringComparison.OrdinalIgnoreCase));

        (int exit, string output) = Git(deep, gitSync, "clone", "-q", "--config", "core.longpaths=true", "--recurse-submodules", "--", app.Replace('\\', '/'), "Source");
        Check("with Git-Sync's environment: cloned", "0", exit + (exit == 0 ? "" : ": " + output.Trim()));
        Check("the long file is there", true, File.Exists(Path.Combine(deep, "Source", "contrib", "library", longName)));

        SourceSync.DeleteTree(root);
        Check("a clone with long paths deleted", false, Directory.Exists(root));
    }


    /// <summary>
    /// Submodules with only the commit the project uses: cloned shallow, kept
    /// shallow when the project moves the pin, and whole when a server only
    /// gives out branch tips. Local repositories through file://, the app's
    /// own clone and update, nothing downloaded.
    /// </summary>
    private static void TestShallowSubmodules()
    {
        Section("Full source code: submodules with only their commit");

        if (SourceSync.FindGit() is not { } git)
        {
            Console.WriteLine("  (no Git on this computer: skipped)");
            return;
        }

        string root = Path.Combine(AppPaths.BaseDir, "Shallow");

        if (Directory.Exists(root))
        {
            SourceSync.DeleteTree(root);
        }

        string Git(string folder, params string[] arguments)
        {
            var start = new ProcessStartInfo(git)
            {
                WorkingDirectory = folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            foreach (string argument in new[] { "-c", "user.name=t", "-c", "user.email=t@t", "-c", "protocol.file.allow=always" }.Concat(arguments))
            {
                start.ArgumentList.Add(argument);
            }

            using Process process = Process.Start(start)!;
            string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit();
            return output.Trim();
        }

        string Url(string folder) => "file:///" + folder.Replace('\\', '/');

        // A library with four commits; the project pins the second, not the newest.
        string lib = Path.Combine(root, "lib");
        Directory.CreateDirectory(lib);
        Git(lib, "init", "-q", "-b", "main");

        for (int i = 1; i <= 4; i++)
        {
            File.WriteAllText(Path.Combine(lib, "f.txt"), $"v{i}");
            Git(lib, "add", ".");
            Git(lib, "commit", "-q", "-m", $"lib {i}");
        }

        string second = Git(lib, "rev-parse", "HEAD~2");
        string project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        Git(project, "init", "-q", "-b", "main");
        Git(project, "submodule", "add", "-q", Url(lib), "lib");
        Git(Path.Combine(project, "lib"), "checkout", "-q", second);
        Git(project, "add", "lib");
        Git(project, "commit", "-q", "-m", "project");

        // Git-Sync's environment, with file:// allowed for the local submodule.
        Dictionary<string, string> Environment(params (string Key, string Value)[] extra)
        {
            Dictionary<string, string> variables = SourceSync.GitEnvironment(SiteOf("github.com"));
            int count = int.Parse(variables["GIT_CONFIG_COUNT"], CultureInfo.InvariantCulture);

            foreach ((string key, string value) in extra.Prepend(("protocol.file.allow", "always")))
            {
                variables[$"GIT_CONFIG_KEY_{count}"] = key;
                variables[$"GIT_CONFIG_VALUE_{count}"] = value;
                count++;
            }

            variables["GIT_CONFIG_COUNT"] = count.ToString(CultureInfo.InvariantCulture);
            return variables;
        }

        string folder = Path.Combine(root, "Apps", "Project");
        SourceResult cloned = SourceSync.SyncFromAsync(Url(project), Environment(), folder, null, CancellationToken.None).GetAwaiter().GetResult();
        string libClone = Path.Combine(folder, "Source", "lib");
        Check("cloned", "Cloned|", $"{cloned.Outcome}|{cloned.Error}");
        Check("the project keeps its history", "false", Git(Path.Combine(folder, "Source"), "rev-parse", "--is-shallow-repository"));
        Check("the submodule: shallow", "true", Git(libClone, "rev-parse", "--is-shallow-repository"));
        Check("the submodule: one commit, the one pinned", $"1|{second}", Git(libClone, "rev-list", "--count", "HEAD") + "|" + Git(libClone, "rev-parse", "HEAD"));

        // The project moves the pin to the newest: updated, still shallow.
        Git(Path.Combine(project, "lib"), "checkout", "-q", "main");
        Git(project, "add", "lib");
        Git(project, "commit", "-q", "-m", "newer lib");
        SourceResult updated = SourceSync.SyncFromAsync(Url(project), Environment(), folder, null, CancellationToken.None).GetAwaiter().GetResult();
        Check("updated", SourceOutcome.Updated, updated.Outcome);
        Check("the submodule at the new pin, still one commit", $"1|{Git(lib, "rev-parse", "main")}",
            Git(libClone, "rev-list", "--count", "HEAD") + "|" + Git(libClone, "rev-parse", "HEAD"));

        // A server that gives out branch tips only (the old protocol, and no commit asked by its hash).
        Git(Path.Combine(project, "lib"), "checkout", "-q", second);
        Git(project, "add", "lib");
        Git(project, "commit", "-q", "-m", "back to the second");
        Git(lib, "config", "uploadpack.allowReachableSHA1InWant", "false");
        Git(lib, "config", "uploadpack.allowAnySHA1InWant", "false");

        string strict = Path.Combine(root, "Apps", "Strict");
        SourceResult whole = SourceSync.SyncFromAsync(Url(project), Environment(("protocol.version", "0")), strict, null, CancellationToken.None)
            .GetAwaiter().GetResult();
        string strictLib = Path.Combine(strict, "Source", "lib");
        Check("a server that refuses the commit: cloned all the same", "Cloned|", $"{whole.Outcome}|{whole.Error}");
        Check("... the submodule whole, at the pinned commit", $"false|{second}",
            Git(strictLib, "rev-parse", "--is-shallow-repository") + "|" + Git(strictLib, "rev-parse", "HEAD"));

        // The second try is what got it there: a shallow try alone leaves the
        // submodule empty (its folder then answers with the project's commit).
        string plain = Path.Combine(root, "Apps", "Plain");
        Git(Path.Combine(root, "Apps"), "clone", "-q", Url(project), "Plain");
        Git(plain, "-c", "protocol.version=0", "submodule", "update", "--init", "--depth", "1");
        Check("... where a shallow try alone fails", false, Git(Path.Combine(plain, "lib"), "rev-parse", "HEAD") == second);

        SourceSync.DeleteTree(root);
    }

    /// <summary>
    /// A submodule whose linked commit its site no longer has (its branch
    /// deleted, the commit gone): not even its whole repository has it, so it
    /// gets the newest commit of the branch .gitmodules names, and the clone
    /// is kept and says so. The healthy submodule beside it — after it in the
    /// list, where Git stops at the first failure — stays one commit; the
    /// replaced one's own submodules too. Local repositories through file://.
    /// </summary>
    private static void TestGoneSubmoduleCommit()
    {
        Section("Full source code: a submodule's commit gone from its site");

        Check("gitlinks from ls-files, with the commit each links", "lib bbb|sub dir/x ccc",
            string.Join('|', SourceSync.Gitlinks("100644 aaa 0\tREADME\0160000 bbb 0\tlib\0160000 ccc 0\tsub dir/x\0").Select(l => $"{l.Path} {l.Commit}")));
        Check("unpinned from submodule status", "lib\tbbbb\taaaa",
            SourceSync.Unpinned("+aaaa lib (heads/main)\n 1111 ok (v1)\n", "+bbbb lib ()\n 1111 ok (v1)\n"));
        Check("... none marked +: none", string.Empty, SourceSync.Unpinned(" 1111 ok (v1)\n", " 1111 ok (v1)\n"));
        Check("... a path with spaces, no description", "a b\tcccc\tdddd", SourceSync.Unpinned("+dddd a b\n", "+cccc a b\n"));

        var moved = new Repo
        {
            Path = "o/r", FullSource = true,
            Source = new SourceState("abc", null, "main", Unpinned: "lib\t1234567890abcdef1234567890abcdef12345678\tfedcba0987654321fedcba0987654321fedcba09")
        };
        Check("mark: a submodule at its newest commit: grey", MarkKind.LeftOut, RowMark.Of(moved, everyRepo: false));
        Check("... the tip says which and why",
            "Source code: lib is at its newest commit (fedcba0), as its site no longer has the one the project links to (1234567).",
            RowMark.Tip(moved, everyRepo: false));

        if (SourceSync.FindGit() is not { } git)
        {
            Console.WriteLine("  (no Git on this computer: skipped)");
            return;
        }

        string root = Path.Combine(AppPaths.BaseDir, "GoneCommit");

        if (Directory.Exists(root))
        {
            SourceSync.DeleteTree(root);
        }

        string Git(string folder, params string[] arguments)
        {
            var start = new ProcessStartInfo(git)
            {
                WorkingDirectory = folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            foreach (string argument in new[] { "-c", "user.name=t", "-c", "user.email=t@t", "-c", "protocol.file.allow=always" }.Concat(arguments))
            {
                start.ArgumentList.Add(argument);
            }

            using Process process = Process.Start(start)!;
            string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit();
            return output.Trim();
        }

        string Url(string folder) => "file:///" + folder.Replace('\\', '/');

        string NewRepo(string name, int commits)
        {
            string folder = Path.Combine(root, name);
            Directory.CreateDirectory(folder);
            Git(folder, "init", "-q", "-b", "main");

            for (int i = 1; i <= commits; i++)
            {
                File.WriteAllText(Path.Combine(folder, "f.txt"), $"{name} {i}");
                Git(folder, "add", ".");
                Git(folder, "commit", "-q", "-m", $"{name} {i}");
            }

            return folder;
        }

        // A library its project once pinned on a branch since deleted; its "dev" has a submodule of its own.
        string inner = NewRepo("inner", 2);
        string innerFirst = Git(inner, "rev-parse", "HEAD~1");
        string lib = NewRepo("lib", 2);
        Git(lib, "checkout", "-q", "-b", "gone");
        File.WriteAllText(Path.Combine(lib, "f.txt"), "gone");
        Git(lib, "commit", "-q", "-am", "gone");
        string goneCommit = Git(lib, "rev-parse", "HEAD");
        Git(lib, "checkout", "-q", "-b", "dev", "main");
        Git(lib, "submodule", "add", "-q", Url(inner), "inner");
        Git(Path.Combine(lib, "inner"), "checkout", "-q", innerFirst);
        Git(lib, "add", "inner");
        Git(lib, "commit", "-q", "-m", "dev with inner");
        string devTip = Git(lib, "rev-parse", "HEAD");
        Git(lib, "checkout", "-q", "main");

        // A healthy library beside it, pinned off its tip.
        string ok = NewRepo("ok", 3);
        string okSecond = Git(ok, "rev-parse", "HEAD~1");

        string project = NewRepo("project", 1);
        Git(project, "submodule", "add", "-q", "-b", "dev", Url(lib), "lib");
        Git(Path.Combine(project, "lib"), "fetch", "-q", "origin", "gone");
        Git(Path.Combine(project, "lib"), "checkout", "-q", goneCommit);
        Git(project, "submodule", "add", "-q", Url(ok), "ok");
        Git(Path.Combine(project, "ok"), "checkout", "-q", okSecond);
        Git(project, "add", ".");
        Git(project, "commit", "-q", "-m", "pins");

        // The branch deleted on the site and the commit with it.
        Git(lib, "branch", "-q", "-D", "gone");
        Git(lib, "reflog", "expire", "--expire=now", "--all");
        Git(lib, "gc", "-q", "--prune=now");
        Check("the linked commit gone from the library's site", false, Git(lib, "cat-file", "-t", goneCommit) == "commit");

        Dictionary<string, string> variables = SourceSync.GitEnvironment(SiteOf("github.com"));
        int count = int.Parse(variables["GIT_CONFIG_COUNT"], CultureInfo.InvariantCulture);
        variables[$"GIT_CONFIG_KEY_{count}"] = "protocol.file.allow";
        variables[$"GIT_CONFIG_VALUE_{count}"] = "always";
        variables["GIT_CONFIG_COUNT"] = (count + 1).ToString(CultureInfo.InvariantCulture);

        string folder = Path.Combine(root, "Apps", "Project");
        string source = Path.Combine(folder, "Source");
        SourceResult cloned = SourceSync.SyncFromAsync(Url(project), variables, folder, null, CancellationToken.None).GetAwaiter().GetResult();
        Check("cloned all the same", "Cloned|", $"{cloned.Outcome}|{cloned.Error}");
        Check("the library at the newest of the branch .gitmodules names", devTip, Git(Path.Combine(source, "lib"), "rev-parse", "HEAD"));
        Check("... its whole repository: history and every branch", "false|True|True",
            Git(Path.Combine(source, "lib"), "rev-parse", "--is-shallow-repository") + "|"
            + Git(Path.Combine(source, "lib"), "branch", "-r").Contains("origin/main", StringComparison.Ordinal) + "|"
            + Git(Path.Combine(source, "lib"), "branch", "-r").Contains("origin/dev", StringComparison.Ordinal));
        Check("... its own submodule at its pin, one commit", $"{innerFirst}|1",
            Git(Path.Combine(source, "lib", "inner"), "rev-parse", "HEAD") + "|" + Git(Path.Combine(source, "lib", "inner"), "rev-list", "--count", "HEAD"));
        Check("the healthy one at its pin, still one commit", $"{okSecond}|true|1",
            Git(Path.Combine(source, "ok"), "rev-parse", "HEAD") + "|" + Git(Path.Combine(source, "ok"), "rev-parse", "--is-shallow-repository")
            + "|" + Git(Path.Combine(source, "ok"), "rev-list", "--count", "HEAD"));
        Check("said, for the row", $"lib\t{goneCommit}\t{devTip}", cloned.State?.Unpinned);

        // Synced again: still the newest, nothing broken by the moved pointer.
        SourceResult again = SourceSync.SyncFromAsync(Url(project), variables, folder, null, CancellationToken.None).GetAwaiter().GetResult();
        Check("synced again: up to date, still said", $"UpToDate||lib\t{goneCommit}\t{devTip}", $"{again.Outcome}|{again.Error}|{again.State?.Unpinned}");
        Check("... not tried shallow again: still whole", "false", Git(Path.Combine(source, "lib"), "rev-parse", "--is-shallow-repository"));

        // The library's branch moves on: the next sync takes its new newest.
        Git(lib, "checkout", "-q", "dev");
        File.WriteAllText(Path.Combine(lib, "f.txt"), "dev 2");
        Git(lib, "commit", "-q", "-am", "dev 2");
        string devNewer = Git(lib, "rev-parse", "HEAD");
        Git(lib, "checkout", "-q", "main");
        SourceResult newer = SourceSync.SyncFromAsync(Url(project), variables, folder, null, CancellationToken.None).GetAwaiter().GetResult();
        Check("its branch moved on: at the new newest", $"{devNewer}|lib\t{goneCommit}\t{devNewer}",
            Git(Path.Combine(source, "lib"), "rev-parse", "HEAD") + "|" + newer.State?.Unpinned);

        // The project links a commit the library has: back on it, nothing to say.
        string libMain = Git(lib, "rev-parse", "main");
        Git(Path.Combine(project, "lib"), "fetch", "-q", "origin", "main");
        Git(Path.Combine(project, "lib"), "checkout", "-q", libMain);
        Git(project, "add", "lib");
        Git(project, "commit", "-q", "-m", "lib on main");
        SourceResult back = SourceSync.SyncFromAsync(Url(project), variables, folder, null, CancellationToken.None).GetAwaiter().GetResult();
        Check("the project links one there again: updated", "Updated|", $"{back.Outcome}|{back.Error}");
        Check("... the library on it, nothing to say", $"{libMain}|", Git(Path.Combine(source, "lib"), "rev-parse", "HEAD") + "|" + back.State?.Unpinned);

        // A submodule its site does not give out at all (private, or deleted), before a healthy one:
        // the project kept, that one left empty and said, the healthy one there.
        string broken = NewRepo("broken", 1);
        Git(broken, "submodule", "add", "-q", Url(ok), "gone");
        Git(broken, "submodule", "add", "-q", Url(inner), "zz");
        Git(broken, "commit", "-q", "-m", "two");
        string brokenPin = Git(broken, "rev-parse", "HEAD:gone");
        Git(broken, "config", "-f", ".gitmodules", "submodule.gone.url", Url(Path.Combine(root, "nowhere")));
        Git(broken, "commit", "-q", "-am", "moved away");
        string brokenFolder = Path.Combine(root, "Apps", "Broken");
        string brokenSource = Path.Combine(brokenFolder, "Source");
        SourceResult kept = SourceSync.SyncFromAsync(Url(broken), variables, brokenFolder, null, CancellationToken.None).GetAwaiter().GetResult();
        Check("a submodule its site does not give out: the project cloned all the same", "Cloned|", $"{kept.Outcome}|{kept.Error}");
        Check("... that one empty, the one after it there", $"0|{Git(inner, "rev-parse", "HEAD")}",
            $"{Directory.EnumerateFileSystemEntries(Path.Combine(brokenSource, "gone")).Count()}|{Git(Path.Combine(brokenSource, "zz"), "rev-parse", "HEAD")}");
        Check("... and said, with nothing it is at", $"gone\t{brokenPin}\t", kept.State?.Unpinned);
        Check("... the tip", "Source code: gone was not downloaded, as its site does not give it out (a private repository, or one deleted).",
            RowMark.UnpinnedText("gone", brokenPin, string.Empty));
        SourceResult retried = SourceSync.SyncFromAsync(Url(broken), variables, brokenFolder, null, CancellationToken.None).GetAwaiter().GetResult();
        Check("... tried again on the next sync, still said", $"UpToDate||gone\t{brokenPin}\t", $"{retried.Outcome}|{retried.Error}|{retried.State?.Unpinned}");

        // The site gives it out again: the next sync downloads it, nothing to say.
        Git(broken, "config", "-f", ".gitmodules", "submodule.gone.url", Url(ok));
        Git(broken, "commit", "-q", "-am", "back");
        SourceResult whole = SourceSync.SyncFromAsync(Url(broken), variables, brokenFolder, null, CancellationToken.None).GetAwaiter().GetResult();
        Check("given out again: downloaded, nothing to say", $"Updated||{brokenPin}|",
            $"{whole.Outcome}|{whole.Error}|{Git(Path.Combine(brokenSource, "gone"), "rev-parse", "HEAD")}|{whole.State?.Unpinned}");

        SourceSync.DeleteTree(root);
    }

    /// <summary>
    /// A submodule with files named as Windows does not allow: Git's own
    /// update fails at its checkout ("Unable to checkout ... in submodule
    /// path") and took the whole project with it. The app checks it out
    /// without those, says which with the submodule's path in front, keeps
    /// them through an update that brings another, and leaves the healthy
    /// submodule after it shallow. Local repositories through file://.
    /// </summary>
    private static void TestLeftOutSubmodule()
    {
        Section("Full source code: a submodule's files Windows cannot hold left out");

        if (SourceSync.FindGit() is not { } git)
        {
            Console.WriteLine("  (no Git on this computer: skipped)");
            return;
        }

        string root = Path.Combine(AppPaths.BaseDir, "UnfitSub");

        if (Directory.Exists(root))
        {
            SourceSync.DeleteTree(root);
        }

        string Git(string folder, bool unprotected, params string[] arguments)
        {
            var start = new ProcessStartInfo(git)
            {
                WorkingDirectory = folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            string[] settings = ["-c", "user.name=t", "-c", "user.email=t@t", "-c", "protocol.file.allow=always"];

            foreach (string argument in settings.Concat(unprotected ? ["-c", "core.protectNTFS=false"] : []).Concat(arguments))
            {
                start.ArgumentList.Add(argument);
            }

            using Process process = Process.Start(start)!;
            string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit();
            return output.Trim();
        }

        string Url(string folder) => "file:///" + folder.Replace('\\', '/');

        string NewRepo(string name)
        {
            string folder = Path.Combine(root, name);
            Directory.CreateDirectory(folder);
            Git(folder, false, "init", "-q", "-b", "main");
            return folder;
        }

        // A commit with a file on disk and names Windows refuses, only in the index.
        void Commit(string repo, string message, string file, params string[] unfit)
        {
            File.WriteAllText(Path.Combine(repo, file), message);
            Git(repo, true, "add", file);
            File.WriteAllText(Path.Combine(repo, "blob.tmp"), "unfit " + message);
            string blob = Git(repo, true, "hash-object", "-w", "blob.tmp");
            File.Delete(Path.Combine(repo, "blob.tmp"));

            foreach (string name in unfit)
            {
                Git(repo, true, "update-index", "--add", "--cacheinfo", $"100644,{blob},{name}");
            }

            Git(repo, true, "commit", "-q", "-m", message);
        }

        string lib = NewRepo("lib");
        Commit(lib, "lib 1", "keep.txt", "fixtures/a?b", "fixtures/end. ");
        string libFirst = Git(lib, false, "rev-parse", "HEAD");

        string ok = NewRepo("ok");
        Commit(ok, "ok 1", "ok.txt");
        Commit(ok, "ok 2", "ok.txt");
        string okTip = Git(ok, false, "rev-parse", "HEAD");

        // "git submodule add" cannot take the library on Windows, for the very
        // names under test: its entry and link are written by hand.
        string project = NewRepo("project");
        File.WriteAllText(Path.Combine(project, "main.c"), "main");
        Git(project, false, "add", "main.c");
        Git(project, false, "config", "-f", ".gitmodules", "submodule.lib.path", "lib");
        Git(project, false, "config", "-f", ".gitmodules", "submodule.lib.url", Url(lib));
        Git(project, false, "add", ".gitmodules");
        Git(project, false, "update-index", "--add", "--cacheinfo", $"160000,{libFirst},lib");
        Git(project, false, "submodule", "add", "-q", Url(ok), "ok");
        Git(project, false, "commit", "-q", "-m", "project");

        Dictionary<string, string> variables = SourceSync.GitEnvironment(SiteOf("github.com"));
        int count = int.Parse(variables["GIT_CONFIG_COUNT"], CultureInfo.InvariantCulture);
        variables[$"GIT_CONFIG_KEY_{count}"] = "protocol.file.allow";
        variables[$"GIT_CONFIG_VALUE_{count}"] = "always";
        variables["GIT_CONFIG_COUNT"] = (count + 1).ToString(CultureInfo.InvariantCulture);

        string folder = Path.Combine(root, "Apps", "Project");
        string source = Path.Combine(folder, "Source");
        string libClone = Path.Combine(source, "lib");

        string plain = Path.Combine(root, "plain");
        Git(root, false, "clone", "-q", "--recurse-submodules", Url(project), "plain");
        Check("plain Git: the submodule not checked out", false, File.Exists(Path.Combine(plain, "lib", "keep.txt")));

        SourceResult cloned = SourceSync.SyncFromAsync(Url(project), variables, folder, null, CancellationToken.None).GetAwaiter().GetResult();
        Check("cloned, the submodule without them", "Cloned||lib 1", $"{cloned.Outcome}|{cloned.Error}|{File.ReadAllText(Path.Combine(libClone, "keep.txt"))}");
        Check("... at the commit linked", libFirst, Git(libClone, false, "rev-parse", "HEAD"));
        Check("... said, with the submodule's path in front", "lib/fixtures/a?b|lib/fixtures/end. ", string.Join('|', cloned.State?.LeftOutPaths ?? []));
        Check("... clean for the user's Git, its protection on", string.Empty, Git(libClone, false, "status", "--porcelain"));
        Check("... and the project too", string.Empty, Git(source, false, "status", "--porcelain"));
        Check("the healthy one after it: at its commit, one commit", $"{okTip}|1",
            Git(Path.Combine(source, "ok"), false, "rev-parse", "HEAD") + "|" + Git(Path.Combine(source, "ok"), false, "rev-list", "--count", "HEAD"));

        // The library brings one more, and the project links that commit.
        Commit(lib, "lib 2", "keep.txt", "fixtures/q\"uote");
        string libSecond = Git(lib, false, "rev-parse", "HEAD");
        Git(project, false, "update-index", "--cacheinfo", $"160000,{libSecond},lib");
        Git(project, false, "commit", "-q", "-m", "newer lib");

        SourceResult updated = SourceSync.SyncFromAsync(Url(project), variables, folder, null, CancellationToken.None).GetAwaiter().GetResult();
        Check("updated to a commit with another", $"Updated||{libSecond}|lib 2",
            $"{updated.Outcome}|{updated.Error}|{Git(libClone, false, "rev-parse", "HEAD")}|{File.ReadAllText(Path.Combine(libClone, "keep.txt"))}");
        Check("... all three said", "lib/fixtures/a?b|lib/fixtures/end. |lib/fixtures/q\"uote", string.Join('|', updated.State?.LeftOutPaths ?? []));
        Check("... none dropped from its index", string.Empty, Git(libClone, false, "status", "--porcelain"));

        SourceResult again = SourceSync.SyncFromAsync(Url(project), variables, folder, null, CancellationToken.None).GetAwaiter().GetResult();
        Check("synced again: up to date, still said, still clean", "UpToDate||3|",
            $"{again.Outcome}|{again.Error}|{again.State?.LeftOutPaths.Length}|{Git(libClone, false, "status", "--porcelain")}");

        SourceSync.DeleteTree(root);
    }

    /// <summary>
    /// A history rewritten on the site (force-pushed, or part of it moved to
    /// another repository): a fast-forward is not possible ("Not possible to
    /// fast-forward, aborting"). With nothing of the user's in the clone it
    /// follows the new history, keeping an uncommitted change in a file the
    /// new history leaves alone; a change in one it changes, and commits of
    /// the user's, stop it, kept as they are. Local repositories through file://.
    /// </summary>
    private static void TestRewrittenHistory()
    {
        Section("Full source code: a history rewritten on the site");

        string a = new('a', 40), b = new('b', 40), zero = new('0', 40);
        Check("the branch's log: where it was and where it went, the all-zero one skipped", $"{a}|{a}|{b}",
            string.Join('|', SourceSync.FetchLog(
            [
                $"{zero} {a} t <t@t> 1700000000 +0000\tfetch: storing head",
                $"{a} {b} t <t@t> 1700000100 +0000\tfetch: forced-update",
                "not a log line"
            ])));

        if (SourceSync.FindGit() is not { } git)
        {
            Console.WriteLine("  (no Git on this computer: skipped)");
            return;
        }

        string root = Path.Combine(AppPaths.BaseDir, "Rewritten");

        if (Directory.Exists(root))
        {
            SourceSync.DeleteTree(root);
        }

        string Git(string folder, params string[] arguments)
        {
            var start = new ProcessStartInfo(git)
            {
                WorkingDirectory = folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            foreach (string argument in new[] { "-c", "user.name=t", "-c", "user.email=t@t" }.Concat(arguments))
            {
                start.ArgumentList.Add(argument);
            }

            using Process process = Process.Start(start)!;
            string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit();
            return output.Trim();
        }

        string project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        Git(project, "init", "-q", "-b", "main");

        void Commit(string message, params (string File, string Text)[] files)
        {
            foreach ((string file, string text) in files)
            {
                File.WriteAllText(Path.Combine(project, file), text);
            }

            Git(project, "add", ".");
            Git(project, "commit", "-q", "-m", message);
        }

        Commit("a", ("code.c", "a"), ("notes.txt", "a"));
        Commit("b", ("code.c", "b"));
        Commit("c", ("code.c", "c"));

        string url = "file:///" + project.Replace('\\', '/');
        Dictionary<string, string> variables = SourceSync.GitEnvironment(SiteOf("github.com"));
        string folder = Path.Combine(root, "Apps", "Project");
        string clone = Path.Combine(folder, "Source");
        SourceResult Sync() => SourceSync.SyncFromAsync(url, variables, folder, null, CancellationToken.None).GetAwaiter().GetResult();
        string Text(string file) => File.ReadAllText(Path.Combine(clone, file));

        Check("cloned", "Cloned", Sync().Outcome.ToString());

        // b and c gone from the site, d and e in their place.
        Git(project, "reset", "-q", "--hard", "HEAD~2");
        Commit("d", ("code.c", "d"));
        Commit("e", ("code.c", "e"));
        string plainPull = Git(clone, "pull", "--ff-only");
        Check("plain Git refuses", true, plainPull.Contains("Not possible to fast-forward", StringComparison.Ordinal));
        SourceResult followed = Sync();
        Check("followed: the site's new history", $"Updated||{Git(project, "rev-parse", "HEAD")}|e",
            $"{followed.Outcome}|{followed.Error}|{followed.State?.Commit}|{Text("code.c")}");
        Check("... nothing left over in the clone", string.Empty, Git(clone, "status", "--porcelain"));

        // Rewritten again, with an uncommitted change of the user's in a file the new history leaves alone.
        File.WriteAllText(Path.Combine(clone, "notes.txt"), "mine");
        Git(project, "reset", "-q", "--hard", "HEAD~1");
        Commit("f", ("code.c", "f"));
        SourceResult keeping = Sync();
        Check("a change of the user's elsewhere: followed, the change kept", "Updated|f|mine",
            $"{keeping.Outcome}|{Text("code.c")}|{Text("notes.txt")}");

        // Rewritten again, the user's change in the file the new history changes: stopped, kept.
        File.WriteAllText(Path.Combine(clone, "code.c"), "mine");
        string at = Git(clone, "rev-parse", "HEAD");
        Git(project, "reset", "-q", "--hard", "HEAD~1");
        Commit("g", ("code.c", "g"));
        SourceResult refused = Sync();
        Check("a change of the user's in a file it changes: not updated, kept", $"Failed|mine|{at}",
            $"{refused.Outcome}|{Text("code.c")}|{Git(clone, "rev-parse", "HEAD")}");
        Git(clone, "checkout", "-q", "--", "code.c");
        Git(clone, "checkout", "-q", "--", "notes.txt");

        // A commit of the user's in the clone, and the site rewritten: never overwritten.
        Check("... followed once the change is gone", "Updated|g", $"{Sync().Outcome}|{Text("code.c")}");
        File.WriteAllText(Path.Combine(clone, "mine.txt"), "mine");
        Git(clone, "add", "mine.txt");
        Git(clone, "commit", "-q", "-m", "mine");
        string mine = Git(clone, "rev-parse", "HEAD");
        Git(project, "reset", "-q", "--hard", "HEAD~1");
        Commit("h", ("code.c", "h"));
        SourceResult own = Sync();
        Check("commits of the user's: not updated, kept", $"Failed|{mine}",
            $"{own.Outcome}|{Git(clone, "rev-parse", "HEAD")}");
        Check("... and said so", "The clone has commits of its own that its site does not have, so it was not updated over them.", own.Error);

        SourceSync.DeleteTree(root);
    }

    /// <summary>Names Windows does not allow, as Git for Windows judges them, and the patterns that leave them out.</summary>
    private static void TestUnfitNames()
    {
        Section("Full source code: names Windows does not allow");

        foreach (string path in new[] { "src/main.c", "README.md", ".gitignore", "a b/c d.txt", "console.c", "auxiliary/x.h", "com10.txt",
                     "nullable.cs", "con x.txt", "~$temp.docx", "back~up.txt", "v1.0/notes", "über/ñ.txt" })
        {
            Check($"fits: {path}", true, SourceSync.FitsWindows(path));
        }

        foreach (string path in new[] { "src/lib/parts*.cpp", "a?b", "x:y.txt", "q\"uote", "l<t", "g>t", "p|pe", "back\\slash",
                     "tab\there", "dot./x", "space /x", "end.", "end ", "aux.h", "CON", "nul .txt", "Com1.log", "lpt9", "conin$",
                     "COM¹", "dir/prn/file.c", "git~1/config", "GIT~1", "progra~1/x", "README~1.TXT" })
        {
            Check($"does not fit: {path.Replace("\t", "\\t", StringComparison.Ordinal)}", false, SourceSync.FitsWindows(path));
        }

        Check("pattern: * escaped", "!/src/lib/parts\\*.cpp", SourceSync.LeftOutPattern("src/lib/parts*.cpp"));
        Check("pattern: ? [ and \\ escaped", "!/a\\?b\\[1]\\\\c", SourceSync.LeftOutPattern("a?b[1]\\c"));
        Check("pattern: spaces at the end kept, inside left", "!/x y\\ \\ ", SourceSync.LeftOutPattern("x y  "));
        Check("pattern: a control character, any one there", "!/a?b", SourceSync.LeftOutPattern("a\tb"));
        Check("pattern: nothing else touched", "!/aux.h", SourceSync.LeftOutPattern("aux.h"));
        Check("sparse file: Git-Sync's mark, everything, then each left out", SourceSync.SparseMark + "\n/*\n!/aux.h\n!/src/a\\*.c\n",
            SourceSync.SparseFile(["aux.h", "src/a*.c"]));
        Check("from ls-tree -z: only the ones that do not fit", "aux.h|src/a*.c",
            string.Join('|', SourceSync.UnfitPaths("aux.h\0keep.txt\0src/a*.c\0src/b.c\0")));
    }

    /// <summary>
    /// A project with files named as Windows does not allow: plain Git refuses
    /// to write any of it ("invalid path"); the app clones it without them,
    /// says which, and keeps updating it — through a newer commit with another
    /// such file, and with the user's changes never overwritten. Local
    /// repositories through file://, nothing downloaded.
    /// </summary>
    private static void TestLeftOutClone()
    {
        Section("Full source code: files Windows cannot hold left out");

        if (SourceSync.FindGit() is not { } git)
        {
            Console.WriteLine("  (no Git on this computer: skipped)");
            return;
        }

        string root = Path.Combine(AppPaths.BaseDir, "Unfit");

        if (Directory.Exists(root))
        {
            SourceSync.DeleteTree(root);
        }

        // The project side needs Git's protection off: that is how such a
        // commit is made at all on Windows (on Linux it is an ordinary file).
        string Git(string folder, bool unprotected, params string[] arguments)
        {
            var start = new ProcessStartInfo(git)
            {
                WorkingDirectory = folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            string[] settings = ["-c", "user.name=t", "-c", "user.email=t@t", "-c", "protocol.file.allow=always"];

            foreach (string argument in settings.Concat(unprotected ? ["-c", "core.protectNTFS=false"] : []).Concat(arguments))
            {
                start.ArgumentList.Add(argument);
            }

            using Process process = Process.Start(start)!;
            string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit();
            return output.Trim();
        }

        string project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        Git(project, false, "init", "-q", "-b", "main");

        // A file on disk, and names Windows refuses only in the index, pointing at its content.
        void Commit(string message, string[] files, string[] unfit)
        {
            foreach (string file in files)
            {
                File.WriteAllText(Path.Combine(project, file), message);
                Git(project, true, "add", file);
            }

            if (unfit.Length > 0)
            {
                File.WriteAllText(Path.Combine(project, "blob.tmp"), "unfit " + message);
                string blob = Git(project, true, "hash-object", "-w", "blob.tmp");
                File.Delete(Path.Combine(project, "blob.tmp"));

                foreach (string name in unfit)
                {
                    Git(project, true, "update-index", "--add", "--cacheinfo", $"100644,{blob},{name}");
                }
            }

            Git(project, true, "commit", "-q", "-m", message);
        }

        Commit("first", ["keep.txt"], ["src/a*.c", "aux.h"]);

        string url = "file:///" + project.Replace('\\', '/');
        Dictionary<string, string> variables = SourceSync.GitEnvironment(SiteOf("github.com"));
        string Sources(string folder) => Path.Combine(folder, "Source");
        List<string> OnDisk(string folder) =>
            [.. Directory.EnumerateFiles(Sources(folder), "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(Sources(folder), f).Replace('\\', '/'))
                .Where(f => !f.StartsWith(".git/", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)];

        string plain = Path.Combine(root, "plain");
        Git(root, false, "clone", "-q", url, "plain");
        Check("plain Git: no files at all", 0, Directory.EnumerateFiles(plain).Count());

        string folder = Path.Combine(root, "Apps", "Project");
        SourceResult cloned = SourceSync.SyncFromAsync(url, variables, folder, null, CancellationToken.None).GetAwaiter().GetResult();
        Check("cloned without them", "Cloned|", $"{cloned.Outcome}|{cloned.Error}");
        Check("... the rest on disk", "keep.txt", string.Join('|', OnDisk(folder)));
        Check("... and said which", "aux.h|src/a*.c", string.Join('|', cloned.State?.LeftOutPaths ?? []));
        Check("... no Source.part left", false, Directory.Exists(Path.Combine(folder, "Source.part")));
        Check("the clone clean for the user's Git, its protection on", string.Empty, Git(Sources(folder), false, "status", "--porcelain"));
        Check("... its protection not written into the clone", string.Empty, Git(Sources(folder), false, "config", "--local", "--get", "core.protectNTFS"));

        // A newer commit with another such file: plain Git refuses the whole update.
        // (Not "b:c.txt" at the top: Git takes "b:" for a drive and refuses it even without its protection.)
        Commit("second", ["new.txt"], ["notes/b:c.txt"]);
        SourceResult second = SourceSync.SyncFromAsync(url, variables, folder, null, CancellationToken.None).GetAwaiter().GetResult();
        Check("updated through a commit with another", "Updated|", $"{second.Outcome}|{second.Error}");
        Check("... at the site's commit", Git(project, false, "rev-parse", "HEAD"), second.State?.Commit);
        Check("... its new file there", "keep.txt|new.txt", string.Join('|', OnDisk(folder)));
        Check("... all three said", "aux.h|notes/b:c.txt|src/a*.c", string.Join('|', second.State?.LeftOutPaths ?? []));
        Check("... the clone still clean for the user's Git", string.Empty, Git(Sources(folder), false, "status", "--porcelain"));

        // An ordinary commit: the ordinary update, as for any clone.
        Commit("third", ["keep.txt"], []);
        SourceResult third = SourceSync.SyncFromAsync(url, variables, folder, null, CancellationToken.None).GetAwaiter().GetResult();
        Check("an ordinary commit: updated", "Updated|third", $"{third.Outcome}|{File.ReadAllText(Path.Combine(Sources(folder), "keep.txt"))}");
        Check("... still said", "aux.h|notes/b:c.txt|src/a*.c", string.Join('|', third.State?.LeftOutPaths ?? []));
        Check("... still clean: none of them dropped from the index", string.Empty, Git(Sources(folder), false, "status", "--porcelain"));

        // The site rewrites the history (the same files, on the first commit):
        // followed, the files still left out and none dropped.
        string rewritten = Git(project, true, "commit-tree", "HEAD^{tree}", "-p", "HEAD~2", "-m", "third, rewritten");
        Git(project, true, "update-ref", "refs/heads/main", rewritten);
        SourceResult followed = SourceSync.SyncFromAsync(url, variables, folder, null, CancellationToken.None).GetAwaiter().GetResult();
        Check("a history rewritten on the site: followed", $"Updated||{rewritten}", $"{followed.Outcome}|{followed.Error}|{followed.State?.Commit}");
        Check("... still said, none dropped", "aux.h|notes/b:c.txt|src/a*.c|",
            string.Join('|', followed.State?.LeftOutPaths ?? []) + "|" + Git(Sources(folder), false, "status", "--porcelain"));

        // The user's change in the clone and a commit bringing one more: never overwritten.
        File.WriteAllText(Path.Combine(Sources(folder), "keep.txt"), "mine");
        Commit("fourth", ["keep.txt"], ["d?.txt"]);
        SourceResult kept = SourceSync.SyncFromAsync(url, variables, folder, null, CancellationToken.None).GetAwaiter().GetResult();
        Check("the user's change: not updated", SourceOutcome.Failed, kept.Outcome);
        Check("... and why", true, kept.Error.Contains("local changes", StringComparison.Ordinal));
        Check("... the change kept, the clone where it was", $"mine|{followed.State?.Commit}",
            $"{File.ReadAllText(Path.Combine(Sources(folder), "keep.txt"))}|{kept.State?.Commit}");

        // An ordinary project: nothing of this.
        string other = Path.Combine(root, "other");
        Directory.CreateDirectory(other);
        Git(other, false, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(other, "a.txt"), "a");
        Git(other, false, "add", ".");
        Git(other, false, "commit", "-q", "-m", "a");
        string otherFolder = Path.Combine(root, "Apps", "Other");
        SourceResult ordinary = SourceSync.SyncFromAsync("file:///" + other.Replace('\\', '/'), variables, otherFolder, null, CancellationToken.None)
            .GetAwaiter().GetResult();
        Check("an ordinary project: cloned, nothing left out, no sparse checkout", "Cloned||False",
            $"{ordinary.Outcome}|{ordinary.State?.LeftOut}|{File.Exists(Path.Combine(Sources(otherFolder), ".git", "info", "sparse-checkout"))}");

        // A clone that fails for another reason still fails, and leaves nothing.
        string missingFolder = Path.Combine(root, "Apps", "Missing");
        SourceResult missing = SourceSync.SyncFromAsync("file:///" + Path.Combine(root, "nowhere").Replace('\\', '/'), variables, missingFolder, null,
            CancellationToken.None).GetAwaiter().GetResult();
        Check("a repository that is not there: failed, nothing left", "Failed|False|False",
            $"{missing.Outcome}|{Directory.Exists(Sources(missingFolder))}|{Directory.Exists(Path.Combine(missingFolder, "Source.part"))}");

        SourceSync.DeleteTree(root);
    }

    private static void TestSearch()
    {
        Section("Search");

        List<FilterFolder> folders =
        [
            new() { Id = 1, ParentId = null, Name = "Games" },
            new() { Id = 2, ParentId = 1, Name = "Nintendo" },
            new() { Id = 3, ParentId = 2, Name = "NES" },
            new() { Id = 4, ParentId = 1, Name = "PC" },
            new() { Id = 5, ParentId = null, Name = "Tools" }
        ];

        List<Repo> repos =
        [
            new() { Id = 1, Name = "The Legend of Zelda: A Link to the Past", Path = "snesrev/zelda3", FilterId = 3 },
            new() { Id = 2, Name = "Super Mario 64", Path = "n64decomp/sm64", FilterId = 2 },
            new() { Id = 3, Name = "Pokémon Emerald", Path = "pret/pokeemerald", FilterId = 2 },
            new() { Id = 4, Name = "OpenTTD", Path = "OpenTTD/OpenTTD", FilterId = 4 },
            new() { Id = 5, Name = "Zelda Tools", Path = "someone/zelda-tools", FilterId = 5 },
            new() { Id = 6, Name = "jq", Path = "jqlang/jq", FilterId = null },
            new() { Id = 7, Name = "GitLab CLI", Path = "gitlab-org/cli", FilterId = 5 }
        ];

        static string Ids(IEnumerable<Repo> list) => string.Join(",", list.Select(r => r.Id));
        string Find(string? query, long? folder = null) => Ids(RepoSearch.Filter(RepoSearch.InFolder(repos, folder, folders), query));

        // ----- the words -----

        Check("nothing typed", 0, RepoSearch.Words(null).Length);
        Check("only spaces", 0, RepoSearch.Words("   ").Length);
        Check("words split on any spaces", "zelda|link", string.Join("|", RepoSearch.Words("  zelda \t link ")));

        // ----- matching, under All -----

        Check("nothing typed keeps everything", "1,2,3,4,5,6,7", Find(""));
        Check("spaces only keep everything", "1,2,3,4,5,6,7", Find("   "));
        Check("part of the name", "1,5", Find("zeld"));
        Check("any case", "1,5", Find("ZELDA"));
        Check("in the repository path only", "2", Find("n64decomp"));
        Check("the path's owner/name together", "4", Find("openttd/openttd"));
        Check("words need not be side by side", "1", Find("zelda past"));
        Check("each word in name or path", "1", Find("snesrev link"));
        Check("every word must match", "", Find("zelda mario"));
        Check("accents ignored", "3", Find("pokemon"));
        Check("accent typed, plain in the path", "3", Find("pokéemerald"));
        Check("a word in the middle", "7", Find("lab"));
        Check("repo outside any folder found under All", "6", Find("jq"));
        Check("nothing matches", "", Find("doom"));

        // ----- only inside the selected folder -----

        Check("All shows every repo", "1,2,3,4,5,6,7", Find(null, null));
        Check("folder includes its subfolders", "1,2,3,4", Find(null, 1));
        Check("search inside Games leaves Tools out", "1", Find("zelda", 1));
        Check("search inside Tools leaves Games out", "5", Find("zelda", 5));
        Check("search inside Nintendo reaches NES below it", "1", Find("zelda", 2));
        Check("search inside NES only", "1", Find("snes", 3));
        Check("found elsewhere, not in this folder", "", Find("openttd", 2));
        Check("repo without a folder only under All", "", Find("jq", 1));

        // The order is the list's job: the search keeps what it was given.
        Check("order kept for the sort", "5,1", Ids(RepoSearch.Filter([repos[4], repos[0]], "zelda")));
    }

    /// <summary>
    /// The lines on screen in the repo list. Every line must show up at some
    /// scroll position: with one control per repo, lines past 32,767 pixels
    /// (about the 528th) never did.
    /// </summary>
    private static void TestListWindow()
    {
        Section("Repo list lines on screen");

        const int Line = 62;
        const int View = 700;

        Check("all fits: no scrolling", 0, ListWindow.MaxOffset(10, Line, View));
        Check("1,368 repos: scrolls to the last line at the bottom", (1368 * Line) - View, ListWindow.MaxOffset(1368, Line, View));
        Check("past 65,535 pixels", true, ListWindow.MaxOffset(1368, Line, View) > 65535);
        Check("clamped above", 0, ListWindow.Clamp(-500, 1368, Line, View));
        Check("clamped below", ListWindow.MaxOffset(1368, Line, View), ListWindow.Clamp(int.MaxValue, 1368, Line, View));
        Check("empty list: nothing to scroll", 0, ListWindow.Clamp(300, 0, Line, View));
        Check("first line and how much of it is above the top", (2, 6), ListWindow.FirstVisible(130, Line));
        Check("rows for a view: the lines that fit, plus one", 13, ListWindow.RowsNeeded(Line, View));
        Check("rows for an exact fit", 3, ListWindow.RowsNeeded(Line, 124));
        Check("rows for a view of nothing", 1, ListWindow.RowsNeeded(Line, 0));

        // Page by page from the top to the bottom, as PageDown does; also at
        // every offset of one line, the rows cover the whole view.
        const int Count = 1368;
        var seen = new HashSet<int>();
        bool covered = true;

        for (int offset = 0; ; offset = ListWindow.Clamp(offset + View, Count, Line, View))
        {
            (int first, int shift) = ListWindow.FirstVisible(offset, Line);
            int rows = ListWindow.RowsNeeded(Line, View);

            for (int i = 0; i < rows && first + i < Count; i++)
            {
                int top = (i * Line) - shift;

                if (top < View && top + Line > 0)
                {
                    seen.Add(first + i);
                }
            }

            if (offset == ListWindow.MaxOffset(Count, Line, View))
            {
                break;
            }
        }

        for (int offset = 0; offset < Line; offset++)
        {
            (_, int shift) = ListWindow.FirstVisible(offset, Line);
            covered &= (ListWindow.RowsNeeded(Line, View) * Line) - shift >= View;
        }

        Check("paging through 1,368 lines shows every one of them", Count, seen.Count);
        Check("the last line is among them", true, seen.Contains(Count - 1));
        Check("at any offset the rows cover the whole view", true, covered);
    }

    /// <summary>
    /// A CI release as some projects publish them (here on a Forgejo server):
    /// nothing uploaded, eight builds linked from the text on another server,
    /// in tables and a list, plus links to a commit and a comparison.
    /// Addresses on example.org, which is reserved for examples.
    /// </summary>
    private const string CiNotes = """
        Nightly build for [`d85bad8924`](https://git.example.org/sample/app/commit/d85bad8924)

        Full changelog: [`5274828c9c...d85bad8924`](https://git.example.org/sample/app/compare/5274828c9c...d85bad8924)

        # Packages

        Each build is made for one architecture with one compiler.

        ## Linux

        | Build Type |  | Notes |
        |------------|--|-------|
        | amd64 | [Standard AppImage](https://builds.example.org/v1794844961.d85bad8924/App-Linux-d85bad8924-amd64-gcc-standard.AppImage) |  |
        | Legacy amd64 | [Standard AppImage](https://builds.example.org/v1794844961.d85bad8924/App-Linux-d85bad8924-legacy-gcc-standard.AppImage) | Older CPUs |
        | ARM (aarch64) | [Standard AppImage](https://builds.example.org/v1794844961.d85bad8924/App-Linux-d85bad8924-aarch64-gcc-standard.AppImage) |  |

        ## Windows

        | Build Type |  | Notes |
        |------------|--|-------|
        | amd64 (MSVC) | [MSVC zip](https://builds.example.org/v1794844961.d85bad8924/App-Windows-d85bad8924-amd64-msvc-standard.zip) | Use if the others have graphical issues |
        | amd64 v3 | [Standard zip](https://builds.example.org/v1794844961.d85bad8924/App-Windows-d85bad8924-amd64-gcc-standard.zip) |  | Newer CPUs only |
        | arm64 | [Standard zip](https://builds.example.org/v1794844961.d85bad8924/App-Windows-d85bad8924-arm64-clang-standard.zip) |  |

        ## Android

        | Build Type |  | Notes |
        |------------|--|-------|
        | Standard | [Standard APK](https://builds.example.org/v1794844961.d85bad8924/App-Android-d85bad8924-standard.apk) |  | Most users should use this. |

        ## macOS

        Experimental.

        - [macOS DMG](https://builds.example.org/v1794844961.d85bad8924/App-macOS-d85bad8924.dmg)
        """;

    private static void TestLinkedFiles()
    {
        Section("Files linked from the release text");

        const string Project = "https://git.example.org/sample/app";
        const string Tag = "v1794844961.d85bad8924";

        string json = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["tag_name"] = Tag,
            ["name"] = "Nightly - d85bad8924",
            ["published_at"] = "2026-11-16T12:00:00Z",
            ["draft"] = false,
            ["prerelease"] = false,
            ["assets"] = Array.Empty<object>(),
            ["zipball_url"] = $"{Project}/archive/{Tag}.zip",
            ["tarball_url"] = $"{Project}/archive/{Tag}.tar.gz",
            ["html_url"] = $"{Project}/releases/tag/{Tag}",
            ["body"] = CiNotes
        });

        Release ci = ReleaseParser.ParseSingle(ApiType.Gitea, json, "sample/app", Project);
        Check("CI release: the 8 builds of the text, in its order",
            "App-Linux-d85bad8924-amd64-gcc-standard.AppImage|App-Linux-d85bad8924-legacy-gcc-standard.AppImage|"
            + "App-Linux-d85bad8924-aarch64-gcc-standard.AppImage|App-Windows-d85bad8924-amd64-msvc-standard.zip|"
            + "App-Windows-d85bad8924-amd64-gcc-standard.zip|App-Windows-d85bad8924-arm64-clang-standard.zip|"
            + "App-Android-d85bad8924-standard.apk|App-macOS-d85bad8924.dmg",
            string.Join("|", ci.Files.Select(f => f.Name)));
        Check("CI release: a release with files, not source code", VersionKind.Release, ci.Kind);
        Check("CI release: the address as linked",
            $"https://builds.example.org/{Tag}/App-Windows-d85bad8924-amd64-msvc-standard.zip",
            ci.Files.First(f => f.Name.Contains("msvc", StringComparison.Ordinal)).Url);
        Check("CI release: size not known before the download", -1L, ci.Files[0].Size);
        Check("CI release: none of them is source", false, ci.Files.Any(f => f.IsSource));
        Check("CI release: the source archives stay for Show source code", 2, ci.Sources.Count);
        Check("CI release: offered with Show source code off", 8, ci.Offered(false).Count);
        Check("CI release: the token never goes to the other server", false,
            ApiUrls.ShouldSendToken(new Site { Host = "git.example.org", Type = ApiType.Gitea, Token = "secret" }, new Uri(ci.Files[3].Url)));

        // Update All ticks last time's pick on the next build: the commit in
        // the names changes every time.
        const string NextTag = "v1794900000.a1b2c3d4e5";
        List<ReleaseFile> next = [.. ci.Files.Select(f => f with { Name = f.Name.Replace("d85bad8924", "a1b2c3d4e5", StringComparison.Ordinal) })];
        string saved = "Apps/App/" + DownloadPaths.LabeledName("App-Windows-d85bad8924-amd64-msvc-standard.zip", ci.ToVersion().DisplayTag);
        Check("CI release: the next build's MSVC zip comes up ticked", "App-Windows-a1b2c3d4e5-amd64-msvc-standard.zip",
            string.Join("|", DownloadPaths.PreChecked(next, NextTag, [saved], ci.ToVersion().DisplayTag)));

        // ----- what counts as a linked file -----

        static List<ReleaseFile> Linked(string notes, string? project = "https://github.com/o/r", params string[] uploaded) =>
            ReleaseParser.LinkedFiles(notes, uploaded.Select(n => new ReleaseFile(n, 1, "https://github.com/o/r/releases/download/v1/" + n)), project);

        static string One(List<ReleaseFile> files) => files.Count == 1 ? $"{files[0].Name} <- {files[0].Url}" : $"{files.Count} files";

        Check("bare address, the sentence's period dropped", "app.zip <- https://x.org/dl/app.zip",
            One(Linked("Get it at https://x.org/dl/app.zip.")));
        Check("HTML link with a query", "tool.7z <- https://x.org/a/tool.7z?raw=1&v=2",
            One(Linked("<a href=\"https://x.org/a/tool.7z?raw=1&amp;v=2\">tool</a>")));
        Check("escaped name", "My App.exe", Linked("[x](https://x.org/My%20App.exe)")[0].Name);
        Check("in a table cell", "a.zip <- https://x.org/a.zip", One(Linked("| Windows | [zip](https://x.org/a.zip) | |")));
        Check("in bold", "b.zip <- https://x.org/b.zip", One(Linked("**https://x.org/b.zip**")));
        Check("pages, pictures and commits are not files", 0,
            Linked("[docs](https://x.org/docs) ![shot](https://x.org/shot.png) https://github.com/o/r/commit/abc1234").Count);
        Check("the project's own source archive is left to Show source code", 0,
            Linked("[source](https://github.com/o/r/archive/refs/tags/v1.zip)").Count);
        Check("GitLab's source archive too", 0,
            Linked("[source](https://gitlab.com/g/p/-/archive/v1/p-v1.zip)", "https://gitlab.com/g/p").Count);
        Check("another project's archive is a file like any other", 1,
            Linked("[dependency](https://github.com/other/dep/archive/v2.zip)").Count);
        Check("a file uploaded to the release is not listed twice", 0,
            Linked("[app](https://github.com/o/r/releases/download/v1/app.zip)", "https://github.com/o/r", "app.zip").Count);
        Check("the same file linked twice is listed once", 1, Linked("[a](https://x.org/app.zip) or https://x.org/app.zip").Count);
        // GitLab attachments download through the API: under the project's
        // page, where the text points, gitlab.com answers 404.
        Check("GitLab attachment, through the API by the project's path",
            "build.tar.gz <- https://gitlab.com/api/v4/projects/g%2Fp/uploads/abc123/build.tar.gz",
            One(ReleaseParser.LinkedFiles("[build](/uploads/abc123/build.tar.gz)", [], "https://gitlab.com/g/p", ApiUrls.UploadsRoot(GitLabSite, "g/p"))));
        Check("GitLab attachment of a nested group", "https://gitlab.com/api/v4/projects/g%2Fsub%2Fp/uploads/abc123/build.tar.gz",
            ReleaseParser.LinkedFiles("[build](/uploads/abc123/build.tar.gz)", [], null, ApiUrls.UploadsRoot(GitLabSite, "g/sub/p"))[0].Url);
        Check("no API address known: under the project, as older GitLab served it",
            "build.tar.gz <- https://gitlab.com/g/p/uploads/abc123/build.tar.gz",
            One(Linked("[build](/uploads/abc123/build.tar.gz)", "https://gitlab.com/g/p")));
        Check("GitLab attachment with no address known at all: skipped", 0, Linked("[build](/uploads/abc123/build.tar.gz)", null).Count);
        Check("only GitLab has an uploads address", null, ApiUrls.UploadsRoot(new Site { Host = "github.com", Type = ApiType.GitHub }, "o/r"));
        Check("file name of an address", "My App.exe", ReleaseParser.FileNameOf("https://x.org/dl/My%20App.exe?raw=1"));
        Check("no file name in an address", null, ReleaseParser.FileNameOf("https://x.org/"));
        Check("not http: skipped", 0, Linked("ftp://x.org/app.zip").Count);
        Check("no text: nothing", 0, Linked(string.Empty).Count);
        Check("download types", "True,True,True,True,False,False",
            string.Join(",", new[] { "a.AppImage", "b.tar.zst", "c.apk", "d.MSI", "e.png", ".zip" }.Select(ReleaseParser.IsDownloadName)));

        // A GitHub release with both: the uploaded file first, then the other link.
        string github = """
            [{"tag_name":"v1","name":"v1","draft":false,"prerelease":false,"published_at":"2026-11-01T00:00:00Z",
              "assets":[{"name":"app.zip","size":10,"browser_download_url":"https://github.com/o/r/releases/download/v1/app.zip",
                         "url":"https://api.github.com/repos/o/r/releases/assets/1"}],
              "body":"Download [app](https://github.com/o/r/releases/download/v1/app.zip) or the [portable build](https://cdn.example.org/app-portable.7z).",
              "zipball_url":"https://api.github.com/repos/o/r/zipball/v1","tarball_url":"https://api.github.com/repos/o/r/tarball/v1"}]
            """;
        Release both = ReleaseParser.ParseList(ApiType.GitHub, github, "o/r", "https://github.com/o/r").Single();
        Check("github: uploaded first, then the linked one; no double", "app.zip|app-portable.7z",
            string.Join("|", both.Files.Select(f => f.Name)));
        Check("github: the uploaded one keeps its API address", "https://api.github.com/repos/o/r/releases/assets/1", both.Files[0].ApiUrl);
        Check("github: the linked one has none", null, both.Files[1].ApiUrl);

        // GitLab keeps the text in "description".
        string gitlab = """
            [{"tag_name":"v1","name":"v1","released_at":"2026-11-01T00:00:00Z","upcoming_release":false,
              "description":"Build: [win](/uploads/f00d/app-win.zip)",
              "assets":{"links":[],"sources":[{"format":"zip","url":"https://gitlab.com/g/p/-/archive/v1/p-v1.zip"}]}}]
            """;
        Release lab = ReleaseParser.ParseList(ApiType.GitLab, gitlab, "g/p", "https://gitlab.com/g/p", ApiUrls.UploadsRoot(GitLabSite, "g/p")).Single();
        Check("gitlab: attachment from the description", "app-win.zip <- https://gitlab.com/api/v4/projects/g%2Fp/uploads/f00d/app-win.zip",
            lab.Files.Count == 1 ? $"{lab.Files[0].Name} <- {lab.Files[0].Url}" : $"{lab.Files.Count} files");
        Check("gitlab: so not source code", VersionKind.Release, lab.Kind);

        // A release link titled with a sentence, pointing at an attachment the
        // text links too (a release seen on gitlab.com on 2026-11-19, names made up).
        string titled = """
            [{"tag_name":"v2.0","name":"v2.0","released_at":"2026-11-17T23:59:49Z","upcoming_release":false,
              "description":"What's new...\n\n[App-Setup-2.0.exe](/uploads/0123abcd/App-Setup-2.0.exe)",
              "assets":{"links":[{"id":7,"name":"Fixed the thing that broke last time",
                                  "url":"https://gitlab.com/-/project/123456/uploads/0123abcd/App-Setup-2.0.exe",
                                  "direct_asset_url":"https://gitlab.com/-/project/123456/uploads/0123abcd/App-Setup-2.0.exe",
                                  "link_type":"other"}],
                        "sources":[{"format":"zip","url":"https://gitlab.com/g/p/-/archive/v2.0/p-v2.0.zip"}]}}]
            """;
        Release named = ReleaseParser.ParseList(ApiType.GitLab, titled, "g/p", "https://gitlab.com/g/p", ApiUrls.UploadsRoot(GitLabSite, "g/p")).Single();
        Check("gitlab: a link titled with a sentence is saved under its file's name, once",
            "App-Setup-2.0.exe <- https://gitlab.com/-/project/123456/uploads/0123abcd/App-Setup-2.0.exe",
            named.Files.Count == 1 ? $"{named.Files[0].Name} <- {named.Files[0].Url}" : string.Join("|", named.Files.Select(f => f.Name)));
    }

    private static readonly Site GitLabSite = new() { Host = "gitlab.com", Type = ApiType.GitLab };

    private static void TestSorting()
    {
        Section("List order");

        static DateTimeOffset Day(int month, int day) => new(2026, month, day, 0, 0, 0, TimeSpan.Zero);
        var v1 = new VersionRef("v1", Day(10, 1), VersionKind.Release);
        var v2 = new VersionRef("v2", Day(11, 1), VersionKind.Release);
        DateTimeOffset checkedAt = Day(11, 14);

        // Names chosen so name order differs from both group orders.
        List<Repo> repos =
        [
            new() { Id = 1, Name = "delta", Latest = v2, Current = v2, CheckedAt = checkedAt },      // up to date
            new() { Id = 2, Name = "Bravo", Latest = v2, CheckedAt = checkedAt },                    // not downloaded
            new() { Id = 3, Name = "echo", Latest = v2, Current = v1, CheckedAt = checkedAt },       // update
            new() { Id = 4, Name = "alpha", Latest = v2, Current = v2, CheckedAt = checkedAt },      // up to date
            new() { Id = 5, Name = "Charlie", Latest = v2, Current = v1, CheckedAt = checkedAt },    // update
            new() { Id = 6, Name = "foxtrot" },                                                      // never checked, not downloaded
            new() { Id = 7, Name = "alpha", Latest = v2, Current = v2, CheckedAt = checkedAt }       // same name as 4
        ];

        static string Names(List<Repo> list) => string.Join(",", list.Select(r => $"{r.Name}#{r.Id}"));

        Check("by name, any case, ties by id",
            "alpha#4,alpha#7,Bravo#2,Charlie#5,delta#1,echo#3,foxtrot#6",
            Names(RepoSorting.Sort(repos, RepoOrder.Name)));

        Check("not downloaded on top, then by name",
            "Bravo#2,foxtrot#6,alpha#4,alpha#7,Charlie#5,delta#1,echo#3",
            Names(RepoSorting.Sort(repos, RepoOrder.NotDownloadedFirst)));

        Check("updates on top, then by name",
            "Charlie#5,echo#3,alpha#4,alpha#7,Bravo#2,delta#1,foxtrot#6",
            Names(RepoSorting.Sort(repos, RepoOrder.UpdatesFirst)));

        // A pin on an older version is an update too: the button says Update.
        repos[0].Selected = v1;
        Check("pinned to another version counts as update", "Charlie#5,delta#1,echo#3",
            string.Join(",", RepoSorting.Sort(repos, RepoOrder.UpdatesFirst).Take(3).Select(r => $"{r.Name}#{r.Id}")));

        // Selected on top: delta is pinned below Latest, foxtrot pinned with no
        // Latest known yet; echo's pin is Latest itself, which changes nothing.
        repos[2].Selected = v2;
        repos[5].Selected = v1;
        Check("selected on top: pins other than Latest first, then by name",
            "delta#1,foxtrot#6,alpha#4,alpha#7,Bravo#2,Charlie#5,echo#3",
            Names(RepoSorting.Sort(repos, RepoOrder.SelectedFirst)));
        // "b" pins Latest's own source archive: the same version, so not on top.
        Check("selected on top: Latest as its source archive is still Latest", "a,b",
            string.Join(",", RepoSorting.Sort(
                [
                    new Repo { Id = 20, Name = "b", Latest = v2, Selected = new VersionRef("v2", Day(11, 1), VersionKind.ReleaseSource) },
                    new Repo { Id = 21, Name = "a", Latest = v2 }
                ],
                RepoOrder.SelectedFirst).Select(r => r.Name)));
        Check("selected on top: saved and read back", RepoOrder.SelectedFirst, RepoSorting.Parse(RepoOrder.SelectedFirst.ToString()));
        repos[2].Selected = null;
        repos[5].Selected = null;

        // Ignored on top: echo is ignored on refresh, Charlie ignores its source
        // code, Bravo both. Ignoring the source counts only while every
        // repository's source code is downloaded: otherwise its box is hidden.
        repos[2].IgnoreOnRefresh = true;
        repos[4].IgnoreSource = true;
        repos[1].IgnoreOnRefresh = true;
        repos[1].IgnoreSource = true;
        Check("ignored on top: either ignore ticked first, by name, then the rest by name",
            "Bravo#2,Charlie#5,echo#3,alpha#4,alpha#7,delta#1,foxtrot#6",
            Names(RepoSorting.Sort(repos, RepoOrder.IgnoredFirst, new DownloadSettings(Releases: true, ShowSource: false, FullSource: true))));
        Check("... ignoring the source counts only with every repository's source on",
            "Bravo#2,echo#3,alpha#4,alpha#7,Charlie#5,delta#1,foxtrot#6",
            Names(RepoSorting.Sort(repos, RepoOrder.IgnoredFirst, new DownloadSettings(Releases: true, ShowSource: false, FullSource: false))));
        Check("... leading articles skipped in each group", "The Ignored,Unticked,The Zebra",
            string.Join(",", RepoSorting.Sort(
                [
                    new Repo { Id = 30, Name = "The Zebra" },
                    new Repo { Id = 31, Name = "Unticked" },
                    new Repo { Id = 32, Name = "The Ignored", IgnoreOnRefresh = true }
                ],
                RepoOrder.IgnoredFirst).Select(r => r.Name)));
        Check("ignored on top: saved and read back", RepoOrder.IgnoredFirst, RepoSorting.Parse(RepoOrder.IgnoredFirst.ToString()));

        // Favorites on top: echo and alpha#7 ticked Favorite.
        repos[2].Favorite = true;
        repos[6].Favorite = true;
        Check("favorites on top, by name, then the rest by name",
            "alpha#7,echo#3,alpha#4,Bravo#2,Charlie#5,delta#1,foxtrot#6",
            Names(RepoSorting.Sort(repos, RepoOrder.FavoritesFirst)));
        Check("favorites on top: saved and read back", RepoOrder.FavoritesFirst, RepoSorting.Parse(RepoOrder.FavoritesFirst.ToString()));
        Check("an order saved before Favorites came still reads the same", RepoOrder.UpdatesFirst, RepoSorting.Parse("UpdatesFirst"));
        repos[2].Favorite = false;
        repos[6].Favorite = false;
        repos[2].IgnoreOnRefresh = false;
        repos[4].IgnoreSource = false;
        repos[1].IgnoreOnRefresh = false;
        repos[1].IgnoreSource = false;

        // Errors on top: the red X. echo's check failed, and so did Charlie's source code. alpha#4's failed too, but
        // it is ignored on refresh (a grey X); Bravo's source code failed, but it no longer downloads it (no X).
        repos[2].Error = "Not found";
        repos[4].SourceError = "fatal: unable to access";
        repos[4].FullSource = true;
        repos[3].Error = "Not found";
        repos[3].IgnoreOnRefresh = true;
        repos[1].SourceError = "fatal: unable to access";
        Check("errors on top: the red X first, by name, then the rest by name",
            "Charlie#5,echo#3,alpha#4,alpha#7,Bravo#2,delta#1,foxtrot#6",
            Names(RepoSorting.Sort(repos, RepoOrder.ErrorsFirst)));
        Check("... with every repository's source on, Bravo's counts too",
            "Bravo#2,Charlie#5,echo#3,alpha#4,alpha#7,delta#1,foxtrot#6",
            Names(RepoSorting.Sort(repos, RepoOrder.ErrorsFirst, new DownloadSettings(Releases: true, ShowSource: false, FullSource: true))));
        Check("errors on top: saved and read back", RepoOrder.ErrorsFirst, RepoSorting.Parse(RepoOrder.ErrorsFirst.ToString()));

        foreach (Repo repo in repos)
        {
            repo.Error = string.Empty;
            repo.SourceError = string.Empty;
            repo.FullSource = false;
            repo.IgnoreOnRefresh = false;
        }

        // ----- leading articles -----

        Check("The", "Legend of Zelda", RepoSorting.SortKey("The Legend of Zelda"));
        Check("A", "Link to the Past", RepoSorting.SortKey("A Link to the Past"));
        Check("An", "Untitled Story", RepoSorting.SortKey("An Untitled Story"));
        Check("lower case", "witcher", RepoSorting.SortKey("the witcher"));
        Check("extra spaces", "Matrix", RepoSorting.SortKey("  The   Matrix"));
        Check("word that starts like an article", "Anachronox", RepoSorting.SortKey("Anachronox"));
        Check("Theme is not The", "Theme Hospital", RepoSorting.SortKey("Theme Hospital"));
        Check("Atari is not A", "Atari", RepoSorting.SortKey("Atari"));
        Check("only the first article", "A Team", RepoSorting.SortKey("The A Team"));
        Check("name that is only the article", "The", RepoSorting.SortKey("The"));
        Check("article and spaces only", "The", RepoSorting.SortKey("The   "));

        List<Repo> games =
        [
            new() { Id = 1, Name = "The Legend of Zelda" },
            new() { Id = 2, Name = "Metroid" },
            new() { Id = 3, Name = "A Link to the Past" },
            new() { Id = 4, Name = "Anachronox" },
            new() { Id = 5, Name = "Theme Hospital" },
            new() { Id = 6, Name = "An Untitled Story" },
            new() { Id = 7, Name = "Breath" },
            new() { Id = 8, Name = "Witcher" },
            new() { Id = 9, Name = "the witcher" }
        ];

        Check("by name, articles ignored",
            "Anachronox|Breath|The Legend of Zelda|A Link to the Past|Metroid|Theme Hospital|An Untitled Story|the witcher|Witcher",
            string.Join("|", RepoSorting.Sort(games, RepoOrder.Name).Select(r => r.Name)));

        // Groups still come first; the article rule applies inside each group.
        games[2].Latest = v2;   // A Link to the Past: not downloaded
        games[0].Latest = v2;   // The Legend of Zelda: not downloaded
        foreach (Repo r in games.Where(r => r.Latest is null))
        {
            r.Latest = v2;
            r.Current = v2;
        }

        Check("not downloaded on top, articles ignored inside the group",
            "The Legend of Zelda|A Link to the Past|Anachronox",
            string.Join("|", RepoSorting.Sort(games, RepoOrder.NotDownloadedFirst).Take(3).Select(r => r.Name)));

        Check("saved order read back", RepoOrder.UpdatesFirst, RepoSorting.Parse("UpdatesFirst"));
        Check("unknown saved order falls back to Name", RepoOrder.Name, RepoSorting.Parse("Sideways"));
        Check("nothing saved yet", RepoOrder.Name, RepoSorting.Parse(null));

        Check("no preference yet", null, PreferenceStore.Get(PreferenceStore.OrderKey));
        PreferenceStore.Set(PreferenceStore.OrderKey, "NotDownloadedFirst");
        PreferenceStore.Set(PreferenceStore.OrderKey, "UpdatesFirst");
        Check("preference overwritten, not duplicated", "UpdatesFirst", PreferenceStore.Get(PreferenceStore.OrderKey));
    }

    private static void TestRateLimits()
    {
        Section("Requests left");

        // Samples taken from the real answers of each site.
        RateLimit? github = RateLimits.ParseGitHub("""
            {"resources":{"core":{"limit":60,"remaining":58,"reset":1794681468,"used":2},
                          "search":{"limit":10,"remaining":10,"reset":1794678163,"used":0}},
             "rate":{"limit":60,"remaining":58,"reset":1794681468,"used":2}}
            """);
        Check("GitHub limit", 60, github?.Limit);
        Check("GitHub remaining", 58, github?.Remaining);
        Check("GitHub reset", DateTimeOffset.FromUnixTimeSeconds(1794681468), github?.Reset);
        Check("GitHub answer without core", null, RateLimits.ParseGitHub("""{"message":"x"}"""));

        var now = new DateTimeOffset(2026, 11, 14, 15, 0, 0, TimeSpan.Zero);

        static Func<string, string?> Headers(params (string Name, string Value)[] headers) =>
            name => headers.FirstOrDefault(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

        RateLimit? gitlab = RateLimits.FromHeaders(Headers(
            ("ratelimit-limit", "500"), ("ratelimit-name", "throttle_unauthenticated_api"),
            ("ratelimit-observed", "1"), ("ratelimit-remaining", "499"), ("ratelimit-reset", "1794678120")), now);
        Check("GitLab limit", 500, gitlab?.Limit);
        Check("GitLab remaining", 499, gitlab?.Remaining);
        Check("GitLab reset (Unix time)", DateTimeOffset.FromUnixTimeSeconds(1794678120), gitlab?.Reset);

        RateLimit? codeberg = RateLimits.FromHeaders(Headers(
            ("ratelimit-policy", "\"baseline\";q=2000;w=600"), ("ratelimit", "\"baseline\";r=1999;t=600")), now);
        Check("Codeberg quota", 2000, codeberg?.Limit);
        Check("Codeberg remaining", 1999, codeberg?.Remaining);
        Check("Codeberg reset (seconds from now)", now.AddSeconds(600), codeberg?.Reset);

        RateLimit? spaced = RateLimits.FromHeaders(Headers(
            ("RateLimit-Policy", "\"default\"; q=100; w=60"), ("RateLimit", "\"default\"; r=0; t=12")), now);
        Check("spaces in structured fields", "0/100", $"{spaced?.Remaining}/{spaced?.Limit}");

        Check("no limit headers", null, RateLimits.FromHeaders(Headers(("Content-Type", "application/json")), now));
        Check("reset given as seconds", now.AddSeconds(30),
            RateLimits.FromHeaders(Headers(("X-RateLimit-Limit", "10"), ("X-RateLimit-Remaining", "9"), ("X-RateLimit-Reset", "30")), now)?.Reset);

        Site gh = SampleSites[0];
        Site gl = SampleSites[1];
        Site cb = SampleSites[2];
        Check("GitHub limit address", "https://api.github.com/rate_limit", ApiUrls.RateLimit(gh));
        Check("GitLab limit address", "https://gitlab.com/api/v4/version", ApiUrls.RateLimit(gl));
        Check("Codeberg limit address", "https://codeberg.org/api/v1/version", ApiUrls.RateLimit(cb));
    }

    private static void TestSiteDetection()
    {
        Section("Self-hosted servers");

        static Func<string, string?> NoHeaders() => _ => null;
        static Func<string, string?> GitLabHeaders() =>
            name => string.Equals(name, "X-Gitlab-Meta", StringComparison.OrdinalIgnoreCase)
                ? """{"correlation_id":"01M7DQD87Q7JVJPZZ0D2YRTMZV","version":"1"}"""
                : null;

        // Answers recorded from the real servers.
        Check("Forgejo version answer", true, SiteDetection.IsGitea(200, """{"version":"17.0.1+gitea-1.22.0"}"""));
        Check("Gitea version answer", true, SiteDetection.IsGitea(200, """{"version":"1.22.0"}"""));
        Check("plain-text 404 is not Forgejo", false, SiteDetection.IsGitea(404, "Not found."));
        Check("GitLab sign-in page is not Forgejo", false,
            SiteDetection.IsGitea(200, """<html><body>You are being <a href="https://gitlab.gnome.org/users/sign_in">redirected</a>.</body></html>"""));
        Check("JSON without a version is not Forgejo", false, SiteDetection.IsGitea(200, """{"error":"Not Found"}"""));

        Check("GitLab 401 with its header", true, SiteDetection.IsGitLab(401, GitLabHeaders(), """{"message":"401 Unauthorized"}"""));
        Check("GitLab version answer", true, SiteDetection.IsGitLab(200, NoHeaders(), """{"version":"18.5.0","revision":"abc123"}"""));
        Check("GitHub 404 is not GitLab", false, SiteDetection.IsGitLab(404, NoHeaders(), """{"error":"Not Found"}"""));
        Check("Forgejo 404 is not GitLab", false, SiteDetection.IsGitLab(404, NoHeaders(), "Not found."));

        Check("GitHub Enterprise meta", true,
            SiteDetection.IsGitHubEnterprise(200, """{"verifiable_password_authentication":true,"installed_version":"3.14.2"}"""));
        Check("github.com meta is not Enterprise", false,
            SiteDetection.IsGitHubEnterprise(200, """{"verifiable_password_authentication":true}"""));

        // ----- sites that come and go with their repos -----

        Site added = SiteStore.Add("git.example.org", ApiType.Gitea);
        Check("detected site saved", "git.example.org/Gitea", $"{added.Host}/{added.Type}");
        Check("adding it again gives the same site", added.Id, SiteStore.Add("git.example.org", ApiType.Gitea).Id);
        Check("address of a detected site", "git.example.org", RepoAddress.Parse("https://git.example.org/owner/app", SiteStore.List())?.Site?.Host);

        long repoId = RepoStore.Save(new Repo { Name = "Uses it", SiteId = added.Id, Path = "owner/app", Folder = "Uses it" });
        SiteStore.RemoveUnused();
        Check("site in use stays", true, SiteStore.List().Any(s => s.Id == added.Id));

        RepoStore.Delete(repoId);
        SiteStore.RemoveUnused();
        Check("unused detected site goes away", false, SiteStore.List().Any(s => s.Id == added.Id));
        Check("built-in sites always stay", 3,
            SiteStore.List().Count(s => SiteStore.BuiltInHosts.Contains(s.Host, StringComparer.OrdinalIgnoreCase)));
    }

    private static void TestAutoCheck()
    {
        Section("Automatic check");

        Check("choices in the drop down", "30 minutes|1 hour|3 hours|6 hours|12 hours",
            string.Join("|", AutoCheck.Intervals.Select(i => i.Text)));
        Check("saved period read back", 180, AutoCheck.ParseMinutes("180"));
        Check("period that is not a choice", AutoCheck.DefaultMinutes, AutoCheck.ParseMinutes("45"));
        Check("nothing saved", AutoCheck.DefaultMinutes, AutoCheck.ParseMinutes(null));

        var now = new DateTimeOffset(2026, 11, 14, 18, 0, 0, TimeSpan.Zero);
        Check("never checked: due right away", true, AutoCheck.IsDue(null, 30, now));
        Check("29 minutes after a full check: not yet", false, AutoCheck.IsDue(now.AddMinutes(-29), 30, now));
        Check("30 minutes after: due", true, AutoCheck.IsDue(now.AddMinutes(-30), 30, now));
        Check("11 hours into 12: not yet", false, AutoCheck.IsDue(now.AddHours(-11), 720, now));
        Check("overdue after the app was closed", true, AutoCheck.IsDue(now.AddDays(-2), 360, now));
        Check("next check counts from the last full check", now.AddHours(3), AutoCheck.NextCheck(now, 180, now.AddMinutes(10)));

        // ----- saved settings -----

        AutoCheckSettings fresh = AutoCheck.Load();
        Check("off by default", false, fresh.Enabled);
        Check("1 hour by default", 60, fresh.Minutes);
        Check("never checked by default", null, fresh.LastFullCheck);

        AutoCheck.SetEnabled(true);
        AutoCheck.SetMinutes(360);
        AutoCheck.SetLastFullCheck(now);
        AutoCheckSettings saved = AutoCheck.Load();
        Check("switched on", true, saved.Enabled);
        Check("period saved", 360, saved.Minutes);
        Check("last full check saved", now, saved.LastFullCheck);

        AutoCheck.SetMinutes(999);
        Check("a period that is not a choice is not saved as such", AutoCheck.DefaultMinutes, AutoCheck.Load().Minutes);

        AutoCheck.SetEnabled(false);
        Check("switched off again", false, AutoCheck.Load().Enabled);

        // ----- "Show source code when downloading" -----

        Check("show source code: off by default", false, PreferenceStore.ShowSource());
        PreferenceStore.SetShowSource(true);
        Check("show source code: on", true, PreferenceStore.ShowSource());
        PreferenceStore.SetShowSource(false);
        Check("show source code: off again", false, PreferenceStore.ShowSource());

        // ----- "Download README.md" -----

        Check("download README.md: on by default", true, PreferenceStore.DownloadReadme());
        PreferenceStore.SetDownloadReadme(false);
        Check("download README.md: off", false, PreferenceStore.DownloadReadme());
        PreferenceStore.SetDownloadReadme(true);
        Check("download README.md: on again", true, PreferenceStore.DownloadReadme());
    }

    // ---------- Git-Sync's own updates ----------

    private static void TestConnector() => TestConnectorAsync().GetAwaiter().GetResult();

    /// <summary>
    /// 192.0.2.1 (TEST-NET-1, never routed) stands for an IPv6 address that does
    /// not answer: Windows waits 21 s on it before giving up, as it does on a
    /// network whose IPv6 lets nothing through.
    /// </summary>
    private static async Task TestConnectorAsync()
    {
        Section("Connecting: IPv6 and IPv4 side by side");

        IPAddress v6a = IPAddress.Parse("2001:db8::1"), v6b = IPAddress.Parse("2001:db8::2");
        IPAddress v4a = IPAddress.Parse("198.51.100.1"), v4b = IPAddress.Parse("198.51.100.2");
        static string Show(List<IPAddress> order) => string.Join(" ", order);

        Check("IPv6 listed first: the families alternate", "2001:db8::1 198.51.100.1 2001:db8::2 198.51.100.2",
            Show(Connector.Order([v6a, v6b, v4a, v4b], null)));
        Check("IPv4 listed first stays first", "198.51.100.1 2001:db8::1 198.51.100.2",
            Show(Connector.Order([v4a, v6a, v4b], null)));
        Check("the family that worked before goes first", "198.51.100.1 2001:db8::1 198.51.100.2 2001:db8::2",
            Show(Connector.Order([v6a, v6b, v4a, v4b], AddressFamily.InterNetwork)));
        Check("a remembered family the host lacks changes nothing", "2001:db8::1 2001:db8::2",
            Show(Connector.Order([v6a, v6b], AddressFamily.InterNetwork)));
        Check("no addresses, nothing to try", 0, Connector.Order([], null).Count);

        IPAddress silent = IPAddress.Parse("192.0.2.1");
        using var site = new TcpListener(IPAddress.Loopback, 0);
        site.Start();
        int port = ((IPEndPoint)site.LocalEndpoint).Port;

        var clock = Stopwatch.StartNew();

        using (Socket socket = await Connector.ConnectFirstAsync([silent, IPAddress.Loopback], port, Connector.AttemptDelay, default))
        {
            Check("a silent first address: the next one connects", IPAddress.Loopback, ((IPEndPoint)socket.RemoteEndPoint!).Address);
            Require($"…without waiting it out ({clock.ElapsedMilliseconds} ms)", clock.ElapsedMilliseconds < 3000);
        }

        // Windows takes about 2 s to report a refusal on loopback, so a delay of
        // 30 s shows the next address starting on the failure, not on the clock.
        using var ipv6Only = new TcpListener(IPAddress.IPv6Loopback, 0);
        ipv6Only.Start();
        int port6 = ((IPEndPoint)ipv6Only.LocalEndpoint).Port;
        clock.Restart();

        using (Socket socket = await Connector.ConnectFirstAsync(
            [IPAddress.Loopback, IPAddress.IPv6Loopback], port6, TimeSpan.FromSeconds(30), default))
        {
            Check("a refused first address: the next one connects", IPAddress.IPv6Loopback, ((IPEndPoint)socket.RemoteEndPoint!).Address);
            Require($"…as soon as the first fails ({clock.ElapsedMilliseconds} ms)", clock.ElapsedMilliseconds < 15000);
        }

        ipv6Only.Stop();

        try
        {
            using Socket socket = await Connector.ConnectFirstAsync([IPAddress.Loopback], port6, Connector.AttemptDelay, default);
            Check("nothing listening: the refusal comes out", "refused", "connected");
        }
        catch (SocketException error)
        {
            Check("nothing listening: the refusal comes out", SocketError.ConnectionRefused, error.SocketErrorCode);
        }

        using (var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(500)))
        {
            try
            {
                using Socket socket = await Connector.ConnectFirstAsync([silent], port, Connector.AttemptDelay, deadline.Token);
                Check("a deadline cancels with its own token", "cancelled", "connected");
            }
            catch (OperationCanceledException error)
            {
                Check("a deadline cancels with its own token", true, error.CancellationToken == deadline.Token);
            }
            catch (SocketException error)
            {
                Check("a deadline cancels with its own token", "cancelled", $"192.0.2.1 is not silent here ({error.SocketErrorCode})");
            }
        }

        // The handler turns a ConnectTimeout into "could not connect" only when
        // the cancellation carries its token; anything else reads as a broken connection.
        using (var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(1),
            ConnectCallback = (context, cancel) => Connector.ConnectAsync(context.DnsEndPoint, cancel)
        })
        using (var client = new HttpClient(handler))
        {
            try
            {
                using HttpResponseMessage response = await client.GetAsync($"http://192.0.2.1:{port}/");
                Check("ConnectTimeout through the handler", "timeout", $"{(int)response.StatusCode}");
            }
            catch (OperationCanceledException error)
            {
                Check("ConnectTimeout through the handler is told apart", true, ApiClient.ConnectTimedOut(error));
            }
            catch (HttpRequestException error)
            {
                Check("ConnectTimeout through the handler is told apart", "timeout", error.Message);
            }
        }

        Check("a deadline of the request itself is not a connect timeout", false,
            ApiClient.ConnectTimedOut(new OperationCanceledException()));

        // Git-Sync's own client: "localhost" is ::1 then 127.0.0.1 on Windows,
        // and only the IPv4 one answers here. A listener of its own: the one
        // above still holds the connections of the checks before, never accepted.
        using var web = new TcpListener(IPAddress.Loopback, 0);
        web.Start();
        int webPort = ((IPEndPoint)web.LocalEndpoint).Port;

        Task server = Task.Run(async () =>
        {
            using TcpClient caller = await web.AcceptTcpClientAsync();
            NetworkStream stream = caller.GetStream();
            string request = string.Empty;
            byte[] buffer = new byte[4096];

            // Up to the blank line that ends a GET's headers.
            while (!request.Contains("\r\n\r\n"))
            {
                int read = await stream.ReadAsync(buffer);

                if (read == 0)
                {
                    break;
                }

                request += System.Text.Encoding.ASCII.GetString(buffer, 0, read);
            }

            byte[] answer = "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"u8.ToArray();
            await stream.WriteAsync(answer);
        });

        var local = new Site { Host = $"http://localhost:{webPort}", Type = ApiType.Gitea };

        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
        using (HttpResponseMessage response = await ApiClient.SendAsync(local, $"http://localhost:{webPort}/x", "*/*", limit.Token))
        {
            Check("Git-Sync's client reaches the address that answers", 200, (int)response.StatusCode);
        }

        await server;
        Check("…and goes through the side-by-side connect, which remembers IPv4",
            AddressFamily.InterNetwork, Connector.Remembered("localhost"));
        Check("…for that host only", null, Connector.Remembered("example.com"));
    }

    private static void TestAppUpdate()
    {
        Section("Git-Sync updates");

        Check("tag with v", new Version(1, 0, 6, 0), AppUpdate.ParseTag("v1.0.6"));
        Check("tag without v", new Version(1, 0, 6, 0), AppUpdate.ParseTag("1.0.6"));
        Check("capital V and spaces", new Version(2, 1, 0, 0), AppUpdate.ParseTag("  V2.1.0 "));
        Check("pre-release suffix dropped", new Version(1, 1, 0, 0), AppUpdate.ParseTag("v1.1.0-beta.2"));
        Check("build metadata dropped", new Version(1, 0, 7, 0), AppUpdate.ParseTag("v1.0.7+abc123"));
        Check("two parts", new Version(1, 1, 0, 0), AppUpdate.ParseTag("v1.1"));
        Check("one part", new Version(2, 0, 0, 0), AppUpdate.ParseTag("v2"));
        Check("four parts kept", new Version(1, 0, 6, 1), AppUpdate.ParseTag("v1.0.6.1"));
        Check("not a version", null, AppUpdate.ParseTag("nightly"));
        Check("empty", null, AppUpdate.ParseTag(""));
        Check("nothing saved", null, AppUpdate.ParseTag(null));

        // "v1.1" against the exe's four parts: without filling in the missing
        // ones, Version says 1.1 < 1.1.0.0 and an equal version looks older.
        Check("v1.1 is the same version as 1.1.0.0", false,
            AppUpdate.ShouldOffer(Release("v1.1"), new Version(1, 1, 0, 0), null));

        Check("shown as three parts", "1.0.5", AppUpdate.Display(new Version(1, 0, 5, 0)));
        Check("fourth part shown when used", "1.0.5.2", AppUpdate.Display(new Version(1, 0, 5, 2)));

        var running = new Version(1, 0, 5, 0);
        Check("newer: offered", true, AppUpdate.ShouldOffer(Release("v1.0.6"), running, null));
        Check("same: not offered", false, AppUpdate.ShouldOffer(Release("v1.0.5"), running, null));
        Check("older: not offered", false, AppUpdate.ShouldOffer(Release("v1.0.4"), running, null));
        Check("10 after 9, not by text", true, AppUpdate.ShouldOffer(Release("v1.0.10"), new Version(1, 0, 9, 0), null));
        Check("skipped: not offered", false, AppUpdate.ShouldOffer(Release("v1.0.6"), running, new Version(1, 0, 6, 0)));
        Check("newer than the skipped one: offered again", true,
            AppUpdate.ShouldOffer(Release("v1.0.7"), running, new Version(1, 0, 6, 0)));
        Check("older than the skipped one: stays skipped", false,
            AppUpdate.ShouldOffer(Release("v1.0.6"), running, new Version(1, 0, 7, 0)));
        Check("skipped one older than this exe: newer still offered", true,
            AppUpdate.ShouldOffer(Release("v1.0.6"), running, new Version(1, 0, 3, 0)));

        // ----- the answer of releases/latest -----

        AppRelease? latest = AppUpdate.ParseLatest("""
            { "tag_name": "v1.0.6", "name": "Git-Sync 1.0.6", "draft": false, "prerelease": false,
              "html_url": "https://github.com/Chrius/Git-Sync/releases/tag/v1.0.6" }
            """);
        Check("tag read", "v1.0.6", latest?.Tag);
        Check("version read", new Version(1, 0, 6, 0), latest?.Version);
        Check("draft ignored", null, AppUpdate.ParseLatest("""{ "tag_name": "v1.0.6", "draft": true }"""));
        Check("pre-release ignored", null, AppUpdate.ParseLatest("""{ "tag_name": "v1.0.6", "prerelease": true }"""));
        Check("tag that is not a version", null, AppUpdate.ParseLatest("""{ "tag_name": "nightly" }"""));
        Check("no tag", null, AppUpdate.ParseLatest("""{ "message": "Not Found" }"""));

        // ----- saved settings -----

        Check("check on launch: on by default", true, AppUpdate.Enabled());
        AppUpdate.SetEnabled(false);
        Check("check on launch: off", false, AppUpdate.Enabled());
        AppUpdate.SetEnabled(true);
        Check("check on launch: on again", true, AppUpdate.Enabled());

        Check("nothing skipped by default", null, AppUpdate.Skipped());
        AppUpdate.Skip(Release("v1.0.6"));
        Check("skipped version saved", new Version(1, 0, 6, 0), AppUpdate.Skipped());
        AppUpdate.Skip(Release("v1.0.7"));
        Check("skipping a newer one replaces it", new Version(1, 0, 7, 0), AppUpdate.Skipped());

        static AppRelease Release(string tag) => new(tag, AppUpdate.ParseTag(tag)!);
    }

    // ---------- export and import ----------

    /// <summary>Keeps every report as it is made; Progress&lt;T&gt; would deliver them later, on another thread.</summary>
    private sealed class ProgressRecorder : IProgress<int>
    {
        public List<int> Values { get; } = [];

        public void Report(int value) => Values.Add(value);
    }

    private static void TestDownloadQueue() => TestDownloadQueueAsync().GetAwaiter().GetResult();

    /// <summary>
    /// Update All's queue: jobs stand for downloads, each held open until the
    /// test lets it end, so what runs when can be checked step by step.
    /// </summary>
    private static async Task TestDownloadQueueAsync()
    {
        Section("Download queue (Update All)");

        static async Task<bool> Until(Func<bool> condition)
        {
            for (var clock = Stopwatch.StartNew(); clock.Elapsed < TimeSpan.FromSeconds(5); await Task.Delay(10))
            {
                if (condition())
                {
                    return true;
                }
            }

            return condition();
        }

        var log = new List<string>();
        var gates = new Dictionary<string, TaskCompletionSource>();
        int running = 0;
        int most = 0;
        int drained = 0;

        string Log()
        {
            lock (log)
            {
                return string.Join("|", log);
            }
        }

        TaskCompletionSource Gate(string job)
        {
            lock (gates)
            {
                if (!gates.TryGetValue(job, out TaskCompletionSource? gate))
                {
                    gates[job] = gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }

                return gate;
            }
        }

        async Task Job(string job, CancellationToken cancel)
        {
            lock (log)
            {
                log.Add("start " + job);
                most = Math.Max(most, Interlocked.Increment(ref running));
            }

            try
            {
                await Gate(job).Task.WaitAsync(cancel);
            }
            finally
            {
                lock (log)
                {
                    Interlocked.Decrement(ref running);
                    log.Add("end " + job);
                }
            }
        }

        var queue = new DownloadQueue<string>(Job);
        queue.Drained += (_, _) => Interlocked.Increment(ref drained);
        using var cancel = new CancellationTokenSource();

        queue.Add("A", cancel.Token);
        queue.Add("B", cancel.Token);
        queue.Add("C", cancel.Token);
        Check("the first starts at once", "start A", Log());
        Check("the others wait", 2, queue.Waiting);
        Check("remaining counts the one running", 3, queue.Remaining);

        Gate("A").SetResult();
        Require("the next starts when the first ends", await Until(() => Log().EndsWith("start B", StringComparison.Ordinal)));

        // Update clicked on another repo while B downloads: it joins the end.
        queue.Add("D", cancel.Token);
        Check("added while one runs: waits behind the rest", 2, queue.Waiting);
        Gate("B").SetResult();
        Gate("C").SetResult();
        Require("everything added runs", await Until(() => Log().EndsWith("start D", StringComparison.Ordinal)));
        Check("in the order added, one after another", "start A|end A|start B|end B|start C|end C|start D", Log());
        Check("not drained while one still runs", 0, drained);

        Gate("D").SetResult();
        Require("drained after the last", await Until(() => drained == 1));
        Check("never two at once", 1, most);
        Check("nothing remaining", 0, queue.Remaining);

        Gate("E").SetResult();
        queue.Add("E", cancel.Token);
        Require("added after draining: runs again", await Until(() => drained == 2));
        Check("the late one ran", true, Log().EndsWith("start E|end E", StringComparison.Ordinal));

        // Back in Update All: a waiting one is taken out, and added again after another choice.
        lock (log)
        {
            log.Clear();
        }

        var back = new DownloadQueue<string>(Job);
        int backDrained = 0;
        back.Drained += (_, _) => Interlocked.Increment(ref backDrained);
        back.Add("H", cancel.Token);
        back.Add("I", cancel.Token);
        back.Add("J", cancel.Token);
        Check("taken back: one waiting, yes; the one running, no; one never added, no", "True|False|False",
            $"{back.Remove("I")}|{back.Remove("H")}|{back.Remove("Z")}");
        Check("... it no longer waits", 1, back.Waiting);
        back.Add("I", cancel.Token);
        Gate("H").SetResult();
        Gate("I").SetResult();
        Gate("J").SetResult();
        Require("... the rest and the one added again run", await Until(() => Volatile.Read(ref backDrained) == 1));
        Check("... it once, in its new place", "start H|end H|start J|end J|start I|end I", Log());

        // Closing the window: the running job stops, the waiting ones never start.
        lock (log)
        {
            log.Clear();
        }

        queue.Add("F", cancel.Token);
        queue.Add("G", cancel.Token);
        await cancel.CancelAsync();
        Require("cancelled: the queue empties", await Until(() => queue.Remaining == 0));
        Check("cancelled: the running one ends, the waiting one never starts", "start F|end F", Log());
        Check("cancelled: no drained", 2, drained);
    }

    private static void TestDataTransfer()
    {
        Section("Export and import");

        // ----- export, from lists: nothing read from or written to the database -----

        var sites = new List<Site>
        {
            new() { Id = 1, Host = "github.com", Type = ApiType.GitHub, Token = "ghp_secret123" },
            new() { Id = 9, Host = "git.example.org", Type = ApiType.Gitea, Token = "gitea-secret" }
        };

        var filters = new List<FilterFolder>
        {
            new() { Id = 1, Name = "Games" },
            new() { Id = 2, ParentId = 1, Name = "PC" },
            new() { Id = 3, ParentId = 1, Name = "Empty" },
            new() { Id = 4, Name = "Tools" },
            new() { Id = 5, ParentId = 4, Name = "Unused" }
        };

        var pinDate = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var repos = new List<Repo>
        {
            new()
            {
                Id = 1, Name = "Pokémon Tool", SiteId = 1, Path = "o/poke", Folder = "Poke", FilterId = 2, KeepPrevious = true, KeepVersions = 3,
                IgnoreOnRefresh = true,
                IgnorePrereleases = true,
                Selected = new VersionRef("v1.2", pinDate, VersionKind.Release),
                Current = new VersionRef("v1.1-current", null, VersionKind.Release),
                Latest = new VersionRef("v1.3-latest", null, VersionKind.Release),
                CurrentFiles = [@"Apps\Games\PC\Poke\downloaded-file.zip"]
            },
            new() { Id = 2, Name = "Loose", SiteId = 9, Path = "me/loose", Folder = "Loose - loose" },
            new() { Id = 3, Name = "Orphan", SiteId = 77, Path = "x/y", Folder = "Orphan" }
        };

        ExportData collected = DataTransfer.Collect(filters, repos, sites);
        Check("only folders holding repos are exported, with their parents", @"Games|Games\PC",
            string.Join("|", collected.Filters.Select(p => string.Join("\\", p))));

        // The tree's order, not the ids' (folders moved up and down) nor the
        // repos' (alphabetical: Alpha would bring NES first).
        var ordered = new List<FilterFolder>
        {
            new() { Id = 1, Name = "Games" },
            new() { Id = 2, ParentId = 1, Name = "NES", SortOrder = 2 },
            new() { Id = 3, ParentId = 1, Name = "PC", SortOrder = 1 },
            new() { Id = 4, ParentId = 1, Name = "Sony", SortOrder = 0 },
            new() { Id = 5, ParentId = 2, Name = "Hacks" }
        };

        var orderedRepos = new List<Repo>
        {
            new() { Id = 1, Name = "Alpha", SiteId = 1, Path = "o/alpha", Folder = "Alpha", FilterId = 5 },
            new() { Id = 2, Name = "Beta", SiteId = 1, Path = "o/beta", Folder = "Beta", FilterId = 3 },
            new() { Id = 3, Name = "Gamma", SiteId = 1, Path = "o/gamma", Folder = "Gamma", FilterId = 4 }
        };

        Check("folders exported in the tree's order", @"Games|Games\Sony|Games\PC|Games\NES|Games\NES\Hacks",
            string.Join("|", DataTransfer.Collect(ordered, orderedRepos, sites).Filters.Select(p => string.Join("\\", p))));
        Check("repos exported; one whose site is gone is left out", "Pokémon Tool|Loose",
            string.Join("|", collected.Repos.Select(r => r.Name)));

        string json = DataTransfer.ToJson(collected, new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero));
        Check("no token in the file", false, json.Contains("secret", StringComparison.Ordinal));
        Check("nothing about this install's downloads or checks", false,
            json.Contains("downloaded-file", StringComparison.Ordinal)
            || json.Contains("current", StringComparison.Ordinal)
            || json.Contains("latest", StringComparison.Ordinal));
        Check("names stay readable", true, json.Contains("\"Pokémon Tool\"", StringComparison.Ordinal));
        Check("folder paths written with a slash", true, json.Contains("\"filter\": \"Games/PC\"", StringComparison.Ordinal));
        Check("no folder written as empty text", true, json.Contains("\"filter\": \"\"", StringComparison.Ordinal));

        ExportData read = DataTransfer.Parse(json);
        ExportedRepo poke = read.Repos[0];
        Check("round trip: site", "github.com", poke.Host);
        Check("round trip: API", ApiType.GitHub, poke.Type);
        Check("round trip: repository", "o/poke", poke.Path);
        Check("round trip: download folder", "Poke", poke.Folder);
        Check("round trip: filter", @"Games\PC", string.Join("\\", poke.Filter));
        Check("round trip: keep previous", true, poke.KeepPrevious);
        Check("round trip: versions to keep", 3, poke.KeepVersions);
        Check("round trip: ignore on refresh", true, poke.IgnoreOnRefresh);
        Check("ignore on refresh written for every repo", 2, json.Split("\"ignoreOnRefresh\"").Length - 1);
        Check("round trip: ignore pre-releases", true, poke.IgnorePrereleases);
        Check("ignore pre-releases written for every repo", 2, json.Split("\"ignorePrereleases\"").Length - 1);
        Check("versions to keep written for every repo, 0 included", 2, json.Split("versionsToKeep").Length - 1);
        Check("0 written as such", true, json.Contains("\"versionsToKeep\": 0", StringComparison.Ordinal));
        Check("pinned version not exported: whoever imports picks their own", false,
            json.Contains("selectedVersion", StringComparison.Ordinal) || json.Contains("v1.2", StringComparison.Ordinal));

        ExportedRepo loose = read.Repos[1];
        Check("no number: all kept", 0, loose.KeepVersions);
        Check("round trip: self-hosted API", ApiType.Gitea, loose.Type);
        Check("round trip: in no folder", 0, loose.Filter.Count);
        Check("round trip: not kept", false, loose.KeepPrevious);
        Check("round trip: not ignored", false, loose.IgnoreOnRefresh);
        Check("round trip: pre-releases not ignored", false, loose.IgnorePrereleases);

        // ----- files that are refused whole -----

        static string Refused(string text)
        {
            try
            {
                DataTransfer.Parse(text);
                return "accepted";
            }
            catch (FormatException error)
            {
                return error.Message;
            }
        }

        const string Head = "\"format\":\"Git-Sync data\",\"version\":1";
        Check("not JSON", "This is not a Git-Sync data file.", Refused("hello"));
        Check("some other JSON", "This is not a Git-Sync data file.", Refused("""{"repos":[]}"""));
        Require("made by a newer Git-Sync", Refused("""{"format":"Git-Sync data","version":99}""").Contains("newer Git-Sync", StringComparison.Ordinal));
        Require("folder name Windows refuses",
            Refused("{" + Head + ""","filters":[["Games","Bad:Name"]]}""").Contains("Bad:Name", StringComparison.Ordinal));
        Require("unknown API type", Refused("{" + Head
            + ""","repos":[{"name":"X","site":"h.org","api":"Svn","repository":"o/r","folder":"X"}]}""").Contains("unknown API", StringComparison.Ordinal));
        Require("invalid repository address", Refused("{" + Head
            + ""","repos":[{"name":"X","site":"github.com","api":"GitHub","repository":"one-part","folder":"X"}]}""").Contains("invalid repository", StringComparison.Ordinal));
        Require("download folder Windows refuses", Refused("{" + Head
            + ""","repos":[{"name":"X","site":"github.com","api":"GitHub","repository":"o/r","folder":"a?b"}]}""").Contains("folder name", StringComparison.Ordinal));
        Require("folder name Windows refuses, in a slash path",
            Refused("{" + Head + ""","filters":["Games/Bad:Name"]}""").Contains("Bad:Name", StringComparison.Ordinal));
        Check("a folder named only by a repo still counts", @"A|A\B", string.Join("|", DataTransfer.Parse("{" + Head
            + ""","repos":[{"name":"X","site":"github.com","api":"GitHub","repository":"o/r","folder":"X","filter":["A","B"]}]}""")
            .Filters.Select(p => string.Join("\\", p))));

        // ----- import of folders and repositories -----

        Site gitlab = SiteStore.List().First(s => s.Host == "gitlab.com");
        long root = FilterStore.Add(null, "importroot");
        var existing = new Repo { Name = "Mine, renamed", SiteId = gitlab.Id, Path = "G/S/Import-C", Folder = "Mine" };
        RepoStore.Save(existing);

        string file = "{" + Head + """
            ,"filters":[["ImportRoot"],["ImportRoot","PC"],["OnlyInFile"]],
             "repos":[
               {"name":"A","site":"GitHub.com","api":"GitHub","repository":"o/import-a","folder":"A - a","filter":["ImportRoot","PC"],
                "keepPreviousVersions":true,"versionsToKeep":4,"ignoreOnRefresh":true,"ignorePrereleases":true,"selectedVersion":{"tag":"v2","kind":"Release"}},
               {"name":"B","site":"git.import-test.org","api":"Gitea","repository":"me/import-b","folder":"B","filter":[]},
               {"name":"C","site":"gitlab.com","api":"GitLab","repository":"g/s/import-c","folder":"C","filter":["ImportRoot"]}
             ]}
            """;

        ExportData both = DataTransfer.Parse(file);
        Check("new repos before importing", 2, both.Repos.Count(r => !DataTransfer.IsAlreadyThere(r, RepoStore.List(), SiteStore.List())));
        Check("new repos counted for the window", 2, DataTransfer.NewRepos(both, RepoStore.List(), SiteStore.List()));

        // Nothing chosen: every folder of the file goes into the same folder here.
        ImportResult first = DataTransfer.Import(both);
        Check("added", 2, first.AddedRepoIds.Count);
        Check("already there, whatever the case of its path", 1, first.AlreadyThere);
        Check("folders added: only PC (ImportRoot matched importroot)", 1, first.FoldersAdded);
        Check("a folder of the file with no repo to import is not created", null,
            DataTransfer.FindFolder(["OnlyInFile"], FilterStore.List()));

        List<FilterFolder> after = FilterStore.List();
        long? pc = DataTransfer.FindFolder(["importroot", "PC"], after);
        Repo a = RepoStore.List().First(r => r.Path == "o/import-a");
        Check("into the same folder as in the file", pc, a.FilterId);
        Check("existing folder reused, not doubled", 1, after.Count(f => f.ParentId is null && f.Name.Equals("importroot", StringComparison.OrdinalIgnoreCase)));
        Check("keep previous imported", true, a.KeepPrevious);
        Check("versions to keep imported", 4, a.KeepVersions);
        Check("ignore on refresh imported", true, a.IgnoreOnRefresh);
        Check("ignore pre-releases imported", true, a.IgnorePrereleases);
        Check("a pin in an older file is ignored", null, a.Selected);
        Check("nothing downloaded yet", null, a.Current);

        Repo b = RepoStore.List().First(r => r.Path == "me/import-b");
        Site newSite = SiteStore.List().First(s => s.Id == b.SiteId);
        Check("unknown server added", "git.import-test.org", newSite.Host);
        Check("with its API type", ApiType.Gitea, newSite.Type);
        Check("and no token", string.Empty, newSite.Token);
        Check("repo of no folder stays in none", null, b.FilterId);
        Check("no ignoreOnRefresh in the file: not ignored", false, b.IgnoreOnRefresh);

        Repo mine = RepoStore.Get(existing.Id)!;
        Check("existing repo keeps its name", "Mine, renamed", mine.Name);
        Check("existing repo keeps its folder", null, mine.FilterId);

        var seen = new ProgressRecorder();
        ImportResult second = DataTransfer.Import(both, progress: seen);
        Check("progress counts every repository of the file, ending at the total", "0,1,2,3", string.Join(",", seen.Values));
        Check("same file again: nothing added", 0, second.AddedRepoIds.Count);
        Check("same file again: all already there", 3, second.AlreadyThere);
        Check("same file again: no folders added", 0, second.FoldersAdded);

        // ----- choosing where each folder goes -----

        string other = "{" + Head + """
            ,"filters":[["Elsewhere"],["Elsewhere","X"]],
             "repos":[
               {"name":"D","site":"github.com","api":"GitHub","repository":"o/import-d","folder":"D","filter":["Elsewhere","X"]},
               {"name":"E","site":"github.com","api":"GitHub","repository":"o/import-e","folder":"E","filter":[]},
               {"name":"F","site":"github.com","api":"GitHub","repository":"o/import-f","folder":"F","filter":["Elsewhere","X"]},
               {"name":"A again","site":"github.com","api":"GitHub","repository":"o/import-a","folder":"A","filter":["Elsewhere"]},
               {"name":"G","site":"github.com","api":"GitHub","repository":"o/import-g","folder":"G","filter":"Skipped/Here"},
               {"name":"H","site":"github.com","api":"GitHub","repository":"o/import-h","folder":"H","filter":"Made/Here"}
             ]}
            """;

        ExportData chosen = DataTransfer.Parse(other);
        Check("window rows: no folder first, then the file's folders with new repos", @"(none):1|Elsewhere\X:2|Skipped\Here:1|Made\Here:1",
            string.Join("|", DataTransfer.SourceFolders(chosen, RepoStore.List(), SiteStore.List())
                .Select(s => (s.Path.Count == 0 ? "(none)" : string.Join("\\", s.Path)) + ":" + s.NewRepos)));

        // Elsewhere\X into one of ours, Skipped\Here left out; (none) and Made\Here keep the default.
        var targets = new Dictionary<string, ImportTarget>
        {
            [DataTransfer.Key(["Elsewhere", "X"])] = ImportTarget.Into(root),
            [DataTransfer.Key(["Skipped", "Here"])] = ImportTarget.DoNotImport
        };

        ImportResult third = DataTransfer.Import(chosen, targets);
        Check("chosen: added", 4, third.AddedRepoIds.Count);
        Check("chosen: the one already there skipped", 1, third.AlreadyThere);
        Check("chosen: Do not import leaves its repos out", 1, third.LeftOut);
        Check("chosen: Made and Made\\Here created for the default", 2, third.FoldersAdded);
        Check("chosen: into the folder picked", root, RepoStore.List().First(r => r.Path == "o/import-d").FilterId);
        Check("chosen: the file's folder of a redirected row is not created", null, DataTransfer.FindFolder(["Elsewhere"], FilterStore.List()));
        Check("chosen: no folder stays no folder", null, RepoStore.List().First(r => r.Path == "o/import-e").FilterId);
        Check("chosen: default goes into the created folder", DataTransfer.FindFolder(["Made", "Here"], FilterStore.List()),
            RepoStore.List().First(r => r.Path == "o/import-h").FilterId);
        Check("chosen: the left-out repo is not there", false, RepoStore.List().Any(r => r.Path == "o/import-g"));
        Check("chosen: the left-out folder is not created", null, DataTransfer.FindFolder(["Skipped"], FilterStore.List()));

        // Left out is not "already there": the same file imported again with the defaults brings it in.
        ImportResult fourth = DataTransfer.Import(chosen);
        Check("left out before, imported now", 1, fourth.AddedRepoIds.Count);
        Check("the rest already there", 5, fourth.AlreadyThere);
        Check("its folders created now", 2, fourth.FoldersAdded);

        // ----- one transaction: a failure keeps nothing -----

        string failing = "{" + Head + """
            ,"repos":[
               {"name":"G","site":"git.rollback-test.org","api":"Gitea","repository":"o/import-g","folder":"G","filter":"Lost"},
               {"name":"H","site":"github.com","api":"GitHub","repository":"o/import-h","folder":"H","filter":"Lost"}
             ]}
            """;

        int reposBefore = RepoStore.List().Count;
        int sitesBefore = SiteStore.List().Count;
        string failure = "none";

        try
        {
            // A destination that is no folder: the foreign key refuses the first repo, after its site was added.
            DataTransfer.Import(DataTransfer.Parse(failing),
                new Dictionary<string, ImportTarget> { [DataTransfer.Key(["Lost"])] = ImportTarget.Into(987654) });
        }
        catch (SqliteException error)
        {
            failure = error.SqliteErrorCode == 19 ? "constraint" : error.Message;
        }

        Check("failing import stops with the database error", "constraint", failure);
        Check("failing import keeps no repository", reposBefore, RepoStore.List().Count);
        Check("failing import keeps no site", sitesBefore, SiteStore.List().Count);

        // ----- a big file -----

        var big = new ExportData([["Big"]], []);

        for (int n = 0; n < 1500; n++)
        {
            big.Repos.Add(new ExportedRepo($"Big {n}", "github.com", ApiType.GitHub, $"big-org/repo-{n}", $"Big {n}", ["Big"], false));
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        ImportResult bigResult = DataTransfer.Import(big);
        clock.Stop();
        Check("1,500 repositories imported", 1500, bigResult.AddedRepoIds.Count);
        Require($"1,500 repositories in one transaction take seconds, not minutes ({clock.Elapsed.TotalSeconds:0.0} s)",
            clock.Elapsed < TimeSpan.FromSeconds(20));

        // ----- folder order -----

        static string ChildrenOf(params string[] path)
        {
            List<FilterFolder> all = FilterStore.List();
            long? id = path.Length == 0 ? null : DataTransfer.FindFolder(path, all);
            return string.Join(",", FilterStore.Children(id, all).Select(f => f.Name));
        }

        // The repositories come alphabetically, as an export writes them,
        // which is not the folders' order: the folders must follow the file.
        string orderFile = "{" + Head + """
            ,"filters":["OrderTop","Order","Order/Zeta","Order/Alpha","Order/Mid","Order/Mid/Two","Order/Mid/One"],
             "repos":[
               {"name":"a","site":"github.com","api":"GitHub","repository":"o/order-a","folder":"a","filter":"Order/Mid/One"},
               {"name":"b","site":"github.com","api":"GitHub","repository":"o/order-b","folder":"b","filter":"Order/Alpha"},
               {"name":"c","site":"github.com","api":"GitHub","repository":"o/order-c","folder":"c","filter":"Order/Zeta"},
               {"name":"d","site":"github.com","api":"GitHub","repository":"o/order-d","folder":"d","filter":"Order/Mid/Two"},
               {"name":"e","site":"github.com","api":"GitHub","repository":"o/order-e","folder":"e","filter":"OrderTop"}
             ]}
            """;

        DataTransfer.Import(DataTransfer.Parse(orderFile));
        Check("new folders in the file's order", "Zeta,Alpha,Mid", ChildrenOf("Order"));
        Check("new subfolders in the file's order", "Two,One", ChildrenOf("Order", "Mid"));
        Check("new top folders in the file's order, after those already here", true,
            ChildrenOf().EndsWith(",OrderTop,Order", StringComparison.Ordinal));

        // Into a tree that has some of them already: those keep their places,
        // and each new one goes next to its neighbour in the file.
        long merge = FilterStore.Add(null, "Merge");
        FilterStore.Add(merge, "Mine");
        FilterStore.Add(merge, "NES");

        string mergeFile = "{" + Head + """
            ,"filters":["Merge","Merge/PC","Merge/NES","Merge/SNES"],
             "repos":[
               {"name":"f","site":"github.com","api":"GitHub","repository":"o/order-f","folder":"f","filter":"Merge/SNES"},
               {"name":"g","site":"github.com","api":"GitHub","repository":"o/order-g","folder":"g","filter":"Merge/PC"}
             ]}
            """;

        DataTransfer.Import(DataTransfer.Parse(mergeFile));
        Check("new folders placed by their neighbours in the file", "Mine,PC,NES,SNES", ChildrenOf("Merge"));

        // Here: Sony(30, 4th in the file), Mine(20, not in it), NES(10, 2nd).
        // New: Atari(2, 0th) before NES, PC(1, 3rd) after NES, N64(3, 5th) after Sony.
        Check("placing among folders ordered unlike the file", "30,3,20,2,10,1",
            string.Join(",", DataTransfer.PlaceAmong([(30, 4), (20, null), (10, 2)], [(1, 3), (2, 0), (3, 5)])));
        Check("placing with nothing here: the file's order", "6,7,5",
            string.Join(",", DataTransfer.PlaceAmong([], [(5, 2), (6, 0), (7, 1)])));

        // Export and import again: the same order on the other side. The
        // folders are reordered with Move Up, so their ids are not their order.
        long trip = FilterStore.Add(null, "Trip");
        long tripOne = FilterStore.Add(trip, "One");
        long tripTwo = FilterStore.Add(trip, "Two");
        long tripThree = FilterStore.Add(trip, "Three");
        FilterStore.Shift(tripThree, -1);
        FilterStore.Shift(tripThree, -1);
        RepoStore.Save(new Repo { Name = "Trip a", SiteId = 1, Path = "o/trip-a", Folder = "Trip a", FilterId = tripTwo });
        RepoStore.Save(new Repo { Name = "Trip b", SiteId = 1, Path = "o/trip-b", Folder = "Trip b", FilterId = tripOne });
        RepoStore.Save(new Repo { Name = "Trip c", SiteId = 1, Path = "o/trip-c", Folder = "Trip c", FilterId = tripThree });
        Check("round trip: the order here", "Three,One,Two", ChildrenOf("Trip"));

        string tripFile = DataTransfer.ToJson(
            DataTransfer.Collect(FilterStore.List(), [.. RepoStore.List().Where(r => r.Path.StartsWith("o/trip-", StringComparison.Ordinal))], SiteStore.List()),
            DateTimeOffset.UtcNow);

        // The same list under another name, as another install would see it.
        DataTransfer.Import(DataTransfer.Parse(tripFile
            .Replace("\"Trip", "\"Trip Copy", StringComparison.Ordinal)
            .Replace("o/trip-", "o/trip-copy-", StringComparison.Ordinal)));

        Check("round trip: the same order there", "Three,One,Two", ChildrenOf("Trip Copy"));

        // ----- folders already taken -----

        long sameRoot = FilterStore.Add(null, "SameRoot");
        RepoStore.Save(new Repo { Name = "Here", SiteId = 1, Path = "o/same-here", Folder = "Same", FilterId = sameRoot });

        string sameFile = "{" + Head + """
            ,"filters":["SameRoot","Apart"],
             "repos":[
               {"name":"One","site":"github.com","api":"GitHub","repository":"o/same-1","folder":"Same","filter":"SameRoot"},
               {"name":"Two","site":"github.com","api":"GitHub","repository":"o/same-2","folder":"Same","filter":"SameRoot"},
               {"name":"Three","site":"github.com","api":"GitHub","repository":"o/same-3","folder":"Same","filter":"Apart"}
             ]}
            """;

        DataTransfer.Import(DataTransfer.Parse(sameFile));
        static string FolderOf(string path) => RepoStore.List().First(r => r.Path == path).Folder;
        Check("import: a folder taken here gets 2", "Same 2", FolderOf("o/same-1"));
        Check("import: the next one in the file gets 3", "Same 3", FolderOf("o/same-2"));
        Check("import: free in its own filter, kept", "Same", FolderOf("o/same-3"));
        Check("import: the repo already here keeps its folder", "Same", FolderOf("o/same-here"));

        // ----- exporting changes nothing -----

        static string Snapshot() =>
            string.Join("\n", RepoStore.List().Select(r =>
                $"{r.Id}|{r.Name}|{r.SiteId}|{r.Path}|{r.Folder}|{r.FilterId}|{r.KeepPrevious}|{r.Selected}|{r.Current}|{string.Join(",", r.CurrentFiles)}"))
            + "\n" + string.Join("\n", FilterStore.List().Select(f => $"{f.Id}|{f.ParentId}|{f.Name}|{f.SortOrder}|{f.Expanded}"))
            + "\n" + string.Join("\n", SiteStore.List().Select(s => $"{s.Id}|{s.Host}|{s.Type}|{s.Token}"));

        string before = Snapshot();
        string whole = DataTransfer.ToJson(
            DataTransfer.Collect(FilterStore.List(), RepoStore.List(), SiteStore.List()), DateTimeOffset.UtcNow);
        Check("export leaves the database as it was", before, Snapshot());
        Check("the whole list exported", RepoStore.List().Count, DataTransfer.Parse(whole).Repos.Count);
    }

    // ---------- live APIs ----------

    /// <summary>The first two bytes of a download in hex, or the HTTP status when it fails.</summary>
    private static async Task<string> FirstBytes(Site site, string url)
    {
        // Sites build source archives on request; a big repo can take a while.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));

        try
        {
            using HttpResponseMessage response = await ApiClient.SendAsync(site, url, "*/*", timeout.Token);

            if (!response.IsSuccessStatusCode)
            {
                return $"HTTP {(int)response.StatusCode}";
            }

            await using Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            byte[] start = new byte[2];
            await stream.ReadExactlyAsync(start, timeout.Token);
            return Convert.ToHexString(start);
        }
        catch (OperationCanceledException)
        {
            return "no answer in 120 s";
        }
    }

    private static async Task TestOnline()
    {
        Section("Live APIs");

        List<Site> sites = SiteStore.List();
        Site github = sites.First(s => s.Host == "github.com");
        Site gitlab = sites.First(s => s.Host == "gitlab.com");

        // The database's Codeberg entry got a fake token in TestDatabaseSeed:
        // that is the wrong-token case, and the real queries go without one.
        Site badToken = sites.First(s => s.Host == "codeberg.org");
        var codeberg = new Site { Id = badToken.Id, Host = "codeberg.org", Type = ApiType.Gitea };

        try
        {
            await ApiClient.ListReleasesAsync(badToken, new Repo { Path = "forgejo/forgejo" }, 1);
            Check("wrong token", "an error", "no error");
        }
        catch (ApiException error)
        {
            Require("wrong token reported: " + error.Message, error.Message.Contains("401", StringComparison.Ordinal));
        }

        async Task Releases(Site site, string path, bool archivesDisabled = false)
        {
            var repo = new Repo { Path = path };

            try
            {
                List<Release> list = await ApiClient.ListReleasesAsync(site, repo, 5);
                Require($"{site.Host} {path}: releases listed", list.Count > 0);

                Release? latest = ReleaseParser.PickLatest(list);
                Require($"{site.Host} {path}: Latest found", latest is not null);
                Require($"{site.Host} {path}: Latest has a date", latest?.Date is not null);

                if (latest is not null)
                {
                    Release again = await ApiClient.GetReleaseAsync(site, repo, latest.ToVersion());
                    Check($"{site.Host} {path}: fetched again by tag", latest.Tag, again.Tag);
                    // A release with no files of its own offers its archives with the setting only.
                    List<ReleaseFile> offered = again.Offered(showSource: true);
                    Require($"{site.Host} {path}: has files", offered.Count > 0);
                    Console.WriteLine($"       {latest.Tag}  {latest.Date:yyyy-MM-dd}  {offered.Count} file(s), first: {offered[0].Name}");

                    byte[]? readme = await ApiClient.GetReadmeAsync(site, repo, latest.Tag);
                    Require($"{site.Host} {path}: README.md at that version", readme is { Length: > 0 });
                    Console.WriteLine($"       README.md: {readme?.Length ?? 0} bytes");

                    // "Show source code": both archive addresses work. Only the
                    // first bytes are read — enough to tell a zip ("PK") from a
                    // gzip (1F 8B), and to catch a .tar.gz unpacked on the way.
                    Check($"{site.Host} {path}: zip and tar.gz offered",
                        $"{RepoAddress.LastSegment(path)}-source.zip|{RepoAddress.LastSegment(path)}-source.tar.gz",
                        string.Join("|", again.Sources.Select(f => f.Name)));

                    // A server with source downloads switched off still lists
                    // the addresses, and they answer 404.
                    foreach (ReleaseFile archive in again.Sources)
                    {
                        Check($"{site.Host} {path}: {archive.Name} answers",
                            archivesDisabled ? "HTTP 404"
                            : archive.Name.EndsWith(".zip", StringComparison.Ordinal) ? "504B" : "1F8B",
                            await FirstBytes(site, archive.Url));
                    }

                    if (archivesDisabled)
                    {
                        var saved = new Repo { Name = path, SiteId = site.Id, Path = path, Folder = "NoArchives" };
                        saved.Id = RepoStore.Save(saved);

                        try
                        {
                            await Downloader.DownloadAsync(site, saved, [], again, again.Sources, null, CancellationToken.None);
                            Check($"{site.Host} {path}: archive download", "refused", "saved");
                        }
                        catch (ApiException error)
                        {
                            Check($"{site.Host} {path}: why the archive failed",
                                $"{again.Sources[0].Name}: this server does not offer source code downloads (404).", error.Message);
                        }

                        string folder = DownloadPaths.RepoFolder(saved, []);
                        Check($"{site.Host} {path}: nothing left behind", 0,
                            Directory.Exists(folder) ? Directory.GetFiles(folder).Length : 0);
                        Check($"{site.Host} {path}: Current unchanged", null, RepoStore.Get(saved.Id)?.Current);
                    }
                }
            }
            catch (ApiException error)
            {
                Check($"{site.Host} {path}", "no error", error.Message);
            }
        }

        await Releases(github, "cli/cli");
        await Releases(gitlab, "gitlab-org/cli");
        await Releases(codeberg, "forgejo/forgejo");

        // Self-hosted servers: what each one runs, found from its answers.
        async Task Detect(string host, ApiType? expected)
        {
            try
            {
                Check($"{host} detected as", expected, await SiteDetection.DetectAsync(host));
            }
            catch (ApiException error)
            {
                Check($"{host} detected", "no error", error.Message);
            }
        }

        await Detect("git.magicbean.dev", ApiType.Gitea);
        await Detect("codeberg.org", ApiType.Gitea);
        await Detect("gitlab.gnome.org", ApiType.GitLab);
        await Detect("gitlab.com", ApiType.GitLab);
        await Detect("example.com", null);

        // Longshot on its own Forgejo, read with the Codeberg code. That server
        // has source downloads switched off.
        Site magicbean = SiteStore.Add("git.magicbean.dev", ApiType.Gitea);
        await Releases(magicbean, "MagicBeanDev/Longshot", archivesDisabled: true);

        // Requests left, as the Sites tab asks for them.
        foreach (Site site in new[] { github, gitlab, codeberg })
        {
            var anonymous = new Site { Id = site.Id, Host = site.Host, Type = site.Type };

            try
            {
                RateLimit? limit = await ApiClient.GetRateLimitAsync(anonymous);
                Require($"{site.Host}: limit reported", limit is not null && limit.Limit > 0 && limit.Remaining <= limit.Limit);
                Console.WriteLine($"       {site.Host}: {limit?.Remaining} of {limit?.Limit}, resets {limit?.Reset?.ToLocalTime():HH:mm}");
            }
            catch (ApiException error)
            {
                Check($"{site.Host}: limit", "no error", error.Message);
            }

            try
            {
                await ApiClient.GetRateLimitAsync(new Site { Id = site.Id, Host = site.Host, Type = site.Type, Token = "not-a-real-token" });
                Check($"{site.Host}: wrong token", "rejected", "accepted");
            }
            catch (ApiException error)
            {
                Require($"{site.Host}: wrong token rejected: {error.Message}", error.Message.Contains("401", StringComparison.Ordinal));
            }
        }

        // A repository without any release: falls back to the branch head.
        var hello = new Repo { Id = 0, Path = "octocat/Hello-World", Folder = "Hello" };

        try
        {
            Release? head = await ApiClient.CheckLatestAsync(github, hello);
            Check("no releases -> commit", VersionKind.Commit, head?.Kind);
            Check("whole commit id", 40, head?.Tag.Length);
            Console.WriteLine($"       {head?.Title}  {head?.Date:yyyy-MM-dd}  {head?.Files.FirstOrDefault()?.Name}");

            if (head is not null)
            {
                // The archive address redirects to another host: this is where
                // the hand-made redirect following is exercised.
                hello.Id = RepoStore.Save(new Repo
                {
                    Name = "Hello", SiteId = github.Id, Path = hello.Path, Folder = "Hello"
                });

                DownloadOutcome outcome = await Downloader.DownloadAsync(
                    github, hello, [], head, head.Files, null, CancellationToken.None);

                string saved = DownloadPaths.ToAbsolute(outcome.Files.Single());
                Require("source archive downloaded", File.Exists(saved) && new FileInfo(saved).Length > 0);
                Check("saved with the commit at the end", $"Hello-World-source ({head.Tag[..7]}).zip", Path.GetFileName(saved));
                Check("Current recorded", head.Tag, RepoStore.Get(hello.Id)?.Current?.Tag);

                // Hello-World's README is a plain "README", not a README.md: nothing saved.
                Check("no README.md when the repo has none", false,
                    File.Exists(Path.Combine(Path.GetDirectoryName(saved)!, "README.md")));

                // With "Show source code" on, a commit offers both archives;
                // downloading both replaces the zip alone.
                string shortSha = head.Tag[..7];
                DownloadOutcome archives = await Downloader.DownloadAsync(
                    github, RepoStore.Get(hello.Id)!, [], head, head.Offered(true), null, CancellationToken.None);
                Check("zip and tar.gz saved", $"Hello-World-source ({shortSha}).zip|Hello-World-source ({shortSha}).tar.gz",
                    string.Join("|", archives.Files.Select(Path.GetFileName)));

                byte[] gzip = new byte[2];
                using (FileStream file = File.OpenRead(DownloadPaths.ToAbsolute(archives.Files[1])))
                {
                    file.ReadExactly(gzip);
                }

                Check("saved tar.gz is still gzip", "1F8B", Convert.ToHexString(gzip));
                Check("Current is the commit", VersionKind.Commit, RepoStore.Get(hello.Id)?.Current?.Kind);

                // "Redownload" with only the zip ticked: the tar.gz goes, and
                // nothing is renamed "(tag, 2)" even with "Keep previous versions" on.
                Repo keeping = RepoStore.Get(hello.Id)!;
                keeping.KeepPrevious = true;
                RepoStore.Save(keeping);

                DownloadOutcome redone = await Downloader.DownloadAsync(
                    github, RepoStore.Get(hello.Id)!, [], head, [head.Sources[0]], null, CancellationToken.None, redownload: true);
                string helloFolder = Path.GetDirectoryName(DownloadPaths.ToAbsolute(redone.Files.Single()))!;
                Check("redownload: only the ticked file is left", $"Hello-World-source ({shortSha}).zip",
                    string.Join("|", Directory.GetFiles(helloFolder).Select(Path.GetFileName).Where(n => n != "README.md")));
                Check("redownload: Current lists that file alone", 1, RepoStore.Get(hello.Id)?.CurrentFiles.Count);
            }
        }

        catch (ApiException error)
        {
            Check("octocat/Hello-World", "no error", error.Message);
        }

        // A download from a repo that has a README.md saves it beside the files,
        // and a second download writes over it rather than adding another.
        var gitlabCli = new Repo { Name = "glab", SiteId = gitlab.Id, Path = "gitlab-org/cli", Folder = "glab" };
        gitlabCli.Id = RepoStore.Save(gitlabCli);

        try
        {
            Release latestGlab = ReleaseParser.PickLatest(await ApiClient.ListReleasesAsync(gitlab, gitlabCli, 5))!;
            Release glab = await ApiClient.GetReleaseAsync(gitlab, gitlabCli, latestGlab.ToVersion());
            ReleaseFile smallest = glab.Files.OrderBy(f => f.Name.Contains("checksums", StringComparison.OrdinalIgnoreCase) ? 0 : 1).First();

            string folder = DownloadPaths.RepoFolder(gitlabCli, []);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "README.md"), "an old README");

            await Downloader.DownloadAsync(gitlab, gitlabCli, [], glab, [smallest], null, CancellationToken.None);

            string readme = File.ReadAllText(Path.Combine(folder, "README.md"));
            Require("README.md saved beside the files, over the old one", readme.Length > 100 && readme != "an old README");
            Check("only one README in the folder", 1, Directory.GetFiles(folder, "README*").Length);
            Check("README is not one of the version's files", false,
                RepoStore.Get(gitlabCli.Id)!.CurrentFiles.Any(f => f.EndsWith("README.md", StringComparison.OrdinalIgnoreCase)));
            Console.WriteLine($"       {smallest.Name} + README.md ({readme.Length} chars)");

            // "Download README.md" unticked: the next download leaves the README there alone.
            PreferenceStore.SetDownloadReadme(false);
            File.WriteAllText(Path.Combine(folder, "README.md"), "kept as it was");
            await Downloader.DownloadAsync(gitlab, RepoStore.Get(gitlabCli.Id)!, [], glab, [smallest], null, CancellationToken.None);
            Check("README.md option off: the README there is left alone", "kept as it was",
                File.ReadAllText(Path.Combine(folder, "README.md")));
        }
        catch (ApiException error)
        {
            Check("glab download with README", "no error", error.Message);
        }
        finally
        {
            PreferenceStore.SetDownloadReadme(true);
        }

        try
        {
            await ApiClient.ListReleasesAsync(github, new Repo { Path = "this-owner-does-not-exist-9x7/none" }, 5);
            Check("missing repository", "an error", "no error");
        }
        catch (ApiException error)
        {
            Require("missing repository reported: " + error.Message, error.Message.Contains("404", StringComparison.Ordinal));
        }

        // Git-Sync's own newest release, as the launch check asks for it.
        try
        {
            AppRelease? own = await AppUpdate.LatestAsync(CancellationToken.None);
            Require("Git-Sync's newest release found", own is not null);
            Require($"Git-Sync's newest release is at least 1.0.5: {own?.Tag}", own is not null && own.Version >= new Version(1, 0, 5, 0));
        }
        catch (ApiException error)
        {
            Check("Git-Sync's newest release", "no error", error.Message);
        }

        // ----- the full source code, cloned and updated with Git -----

        async Task Clone(Site site, string path)
        {
            var repo = new Repo { Name = path, Path = path };
            string folder = Path.Combine(AppPaths.BaseDir, "TestClones", path.Replace('/', '_'));

            if (Directory.Exists(folder))
            {
                SourceSync.DeleteTree(folder);
            }

            SourceResult first = await SourceSync.SyncAsync(site, repo, folder, null, CancellationToken.None);
            Check($"{site.Host} {path}: cloned", "Cloned " + string.Empty, first.Outcome + " " + first.Error);
            // 40 characters, or 64 for a repository in SHA-256 (forgejo/.profile on Codeberg is one).
            Require($"{site.Host} {path}: a commit", first.State?.Commit.Length is 40 or 64);
            Require($"{site.Host} {path}: its branch", first.State?.Branch.Length > 0);
            Require($"{site.Host} {path}: no half clone left", !Directory.Exists(Path.Combine(folder, "Source.part")));
            Console.WriteLine($"       {first.State?.Branch} @ {first.State?.Short}  {first.State?.Date:yyyy-MM-dd}");

            // What Refresh does: asks, downloads nothing.
            (string? head, string checkError) = await SourceSync.CheckAndRecordAsync(site, repo, CancellationToken.None);
            Check($"{site.Host} {path}: Refresh's check finds the clone's commit", first.State?.Commit + "|", head + "|" + checkError);

            SourceResult again = await SourceSync.SyncAsync(site, repo, folder, null, CancellationToken.None);
            Check($"{site.Host} {path}: synced again, nothing new", SourceOutcome.UpToDate, again.Outcome);
            Check($"{site.Host} {path}: same commit", first.State?.Commit, again.State?.Commit);

            // A Source folder that is some other repository's clone is left alone.
            SourceResult other = await SourceSync.SyncAsync(site, new Repo { Path = path + "-other" }, folder, null, CancellationToken.None);
            Check($"{site.Host} {path}: another repository's clone left alone", SourceOutcome.Failed, other.Outcome);

            SourceSync.DeleteTree(folder);
        }

        await Clone(github, "octocat/Hello-World");
        await Clone(codeberg, "forgejo/.profile");

        // A repository that is not there: Git's own answer, no half clone.
        string missing = Path.Combine(AppPaths.BaseDir, "TestClones", "missing");
        SourceResult nothing = await SourceSync.SyncAsync(github, new Repo { Path = "octocat/no-such-repository-here" }, missing, null, CancellationToken.None);
        Check("missing repository: failed", SourceOutcome.Failed, nothing.Outcome);
        Console.WriteLine($"       {nothing.Error}");
        Require("missing repository: no folder left", !Directory.Exists(Path.Combine(missing, "Source.part")) && !Directory.Exists(Path.Combine(missing, "Source")));
    }
}
