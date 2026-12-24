using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace GitSync;

/// <summary>
/// Goes through every repo with a newer version: for each, the user picks the
/// files and clicks Update, or clicks Ignore to skip it this time (it comes
/// back on the next Update All).
///
/// The same window is Download All (user's request): with no update left,
/// the repos never downloaded, one at a time in the same way. Its only
/// difference is Ignore, which asks nothing: the repo is downloaded some
/// other time anyway, so there is no version to stay on.
///
/// Update does not wait for the download: the files join a queue that
/// downloads them one repo at a time (see <see cref="DownloadQueue{T}"/>), and
/// the window moves on to the next repo at once. Big releases took minutes
/// each, and the user had to sit through every one of them before choosing
/// the next repo's files.
/// </summary>
internal sealed class UpdateAllForm : Form
{
    private sealed class Item(Repo repo, Site? site) : IUpdateItem
    {
        private readonly Repo _asListed = repo;

        public Repo Repo { get; private set; } = repo;
        public Site? Site { get; } = site;

        /// <summary>
        /// No release to download — it is as it should be, or covered by the
        /// full source code: only the source code has something to bring (no
        /// files to choose). For an update the same as no release update; for
        /// Download All it must be the release due, whose status is Download.
        /// </summary>
        public bool SourceOnly { get; private set; } = !SourceSync.ReleaseDue(repo, RepoRow.Settings);

        /// <summary>"Stay on" was answered with Yes in this window.</summary>
        public bool Stayed { get; private set; }

        /// <summary>
        /// Stays on the version on disk. Its new source code, when there is
        /// some, is still offered, as the user asked: the item goes on as one
        /// with only that to bring.
        /// </summary>
        /// <returns>Whether there is source code left to offer.</returns>
        public bool Stay(VersionRef current, bool withSource)
        {
            RepoStore.SetSelected(_asListed.Id, current);
            Stayed = true;
            Repo = RepoStore.Get(_asListed.Id) ?? _asListed;
            SourceOnly = withSource && SourceSync.Pending(Repo, RepoRow.FullSourceForAll);
            return SourceOnly;
        }

        /// <summary>Back: what to do with it is open again, its Selected version as it was.</summary>
        public void Unstay()
        {
            if (Stayed)
            {
                RepoStore.RestoreSelected(_asListed.Id, _asListed.Selected, _asListed.StayedOver);
                Stayed = false;
                Repo = _asListed;
                SourceOnly = !SourceSync.ReleaseDue(Repo, RepoRow.Settings);
            }
        }
        public UpdateStep Step { get; set; } = UpdateStep.Pending;

        /// <summary>Its turn in the queue has come: Back no longer returns to it.</summary>
        public bool Started { get; set; }

        /// <summary>Taken by "Accept source code updates automatically", without stopping at it.</summary>
        public bool Auto { get; set; }

        /// <summary>Why it failed, or the warnings of a download that worked (old files in use).</summary>
        public string Problem { get; set; } = string.Empty;

        // What Update chose, kept for when its turn in the queue comes.
        public Release? Release { get; set; }
        public List<ReleaseFile> Chosen { get; set; } = [];

        // How its file list was left, for Back: the files ticked (null when
        // it was never shown) and whether Show All Files was on.
        public HashSet<string>? Ticks { get; set; }
        public bool ShowAll { get; set; }

        public DownloadProgress? Progress { get; set; }
    }

    private const int Edge = 16;

    private readonly List<Item> _items;
    private readonly IReadOnlyList<FilterFolder> _filters;
    private readonly ListBox _queue;
    private readonly Label _title;
    private readonly FileChecklist _files;
    private readonly ProgressStrip _progress;
    private readonly Label _status;
    private readonly Label _problem;
    private readonly Button _back;
    private readonly FlatButton _update;
    private readonly Button _ignore;
    private readonly Button _close;
    private readonly CheckBox _autoSource;
    private readonly CheckBox _follow;
    private readonly AutoSourceUpdates _auto;
    private readonly ToolTip _tips = new();
    private readonly CancellationTokenSource _cancel = new();
    private readonly DownloadQueue<Item> _downloads;

    private int _index = -1;
    private Release? _release;
    private Item? _downloading;
    private int _tipIndex = -1;

    /// <summary>The repo the red (or amber) line is about.</summary>
    private Item? _problemItem;

    /// <summary>
    /// Counts the repos shown: with Back, the user can leave one while its
    /// files are still loading, and the answer must not land on another's.
    /// </summary>
    private int _shown;

    /// <summary>True when at least one repo was updated, so the main list reloads.</summary>
    internal bool AnyUpdated { get; private set; }

    /// <summary>Whether a repo's full source code follows its update; off when Git is missing and the user went on without it.</summary>
    private readonly bool _withSource;

    /// <summary>Download All: the repos were never downloaded (see <see cref="SourceSync.DownloadAllList"/>).</summary>
    private readonly bool _firstDownloads;

    /// <param name="firstDownloads">Download All rather than Update All.</param>
    internal UpdateAllForm(
        IReadOnlyList<Repo> repos, IReadOnlyList<Site> sites, IReadOnlyList<FilterFolder> filters, bool withSource = true, bool firstDownloads = false)
    {
        _filters = filters;
        _withSource = withSource;
        _firstDownloads = firstDownloads;

        // "Accept source code updates automatically" is for updates only: in
        // Download All its box is hidden and off (user's request), whatever
        // was saved, which stays as it is for the next Update All.
        _auto = new AutoSourceUpdates(!firstDownloads && PreferenceStore.AutoAcceptSource());
        _items = [.. repos.Select(r => new Item(r, sites.FirstOrDefault(s => s.Id == r.SiteId)))];
        _downloads = new DownloadQueue<Item>(DownloadAsync);
        _downloads.Drained += (_, _) => OnDownloadsDone();

        Text = firstDownloads ? "Download All" : "Update All";
        ShowIcon = false;
        // Wide enough for the checkbox and the four buttons on one line.
        ClientSize = new Size(724, 594);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Font = new Font("Segoe UI", 9F);

        int width = ClientSize.Width - (2 * Edge);

        Controls.Add(DarkControls.CreateLabel(
            firstDownloads
                ? _items.Count == 1 ? "1 repository to download:" : $"{_items.Count} repositories to download:"
                // "A new version" is not what a repo with only source code to bring has.
                : _items.Any(i => i.SourceOnly || i.Repo.CurrentGone)
                    ? _items.Count == 1 ? "1 repository has updates:" : $"{_items.Count} repositories have updates:"
                    : _items.Count == 1 ? "1 repository has a new version:" : $"{_items.Count} repositories have a new version:",
            Edge, 12));

        // On the same line, at the right, once every repo has been gone
        // through and their downloads go on (user's request): the list then
        // shows the one downloading, row after row. Before that, the current
        // line is the repo being chosen. Remembered, as the user asked.
        _follow = new CheckBox
        {
            Text = "Follow the current download", AutoSize = true, Checked = PreferenceStore.FollowDownload(), Visible = false
        };
        _follow.Location = new Point(ClientSize.Width - Edge - _follow.PreferredSize.Width, FollowTop);
        _follow.CheckedChanged += (_, _) =>
        {
            PreferenceStore.SetFollowDownload(_follow.Checked);
            FollowDownload();
        };
        _tips.SetToolTip(_follow, "Keeps the repository downloading now highlighted in the list above, scrolled into view.");
        Controls.Add(_follow);

        var queueFrame = new Panel
        {
            BackColor = Theme.Field,
            Padding = new Padding(2),
            Bounds = new Rectangle(Edge, 34, width, 160)
        };

        _queue = new ListBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Field,
            ForeColor = Theme.Text,
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = 24,
            IntegralHeight = false,
            SelectionMode = SelectionMode.None,
            TabStop = false
        };
        _queue.DrawItem += DrawQueueItem;
        _queue.MouseMove += (_, e) => ShowRowTip(_queue.IndexFromPoint(e.Location));
        _queue.MouseLeave += (_, _) => ShowRowTip(-1);
        DarkControls.UseDarkScrollbars(_queue);

        foreach (Item item in _items)
        {
            _queue.Items.Add(item);
        }

        queueFrame.Controls.Add(_queue);
        Controls.Add(queueFrame);

        _title = new Label
        {
            AutoSize = false,
            Bounds = new Rectangle(Edge, 206, width, 22),
            Font = new Font("Segoe UI Semibold", 10F),
            ForeColor = Theme.Text,
            AutoEllipsis = true
        };
        Controls.Add(_title);

        // The filter box at its top: the list keeps its height, the window grows by that row.
        _files = new FileChecklist(filter: true) { Bounds = new Rectangle(Edge, 232, width, 214 + FileChecklist.SearchHeight + 8) };
        Controls.Add(_files);

        _progress = new ProgressStrip { Bounds = new Rectangle(Edge, _files.Bottom + 10, width, 6) };
        Controls.Add(_progress);

        // Two lines: what is downloading now, and the last thing that went
        // wrong. One line for both would let the next download's progress
        // wipe a failure before it was read.
        _status = new Label
        {
            AutoSize = false,
            Bounds = new Rectangle(Edge, _progress.Bottom + 4, width, 18),
            ForeColor = Theme.DimText,
            AutoEllipsis = true
        };
        Controls.Add(_status);

        _problem = new Label
        {
            AutoSize = false,
            Bounds = new Rectangle(Edge, _status.Bottom + 2, width, 18),
            ForeColor = Theme.Error,
            AutoEllipsis = true
        };
        Controls.Add(_problem);

        int buttonsTop = ClientSize.Height - Edge - 30;

        _close = new Button { Text = "Close", Size = new Size(96, 30), DialogResult = DialogResult.Cancel };
        _close.Location = new Point(ClientSize.Width - Edge - 96, buttonsTop);

        _ignore = new Button { Text = "Ignore", Size = new Size(96, 30), Enabled = false };
        _ignore.Location = new Point(_close.Left - 8 - 96, buttonsTop);
        _ignore.Click += async (_, _) => await IgnoreAsync();

        // Download in Download All (user's request): nothing there is being updated.
        _update = FlatButton.Accent(firstDownloads ? "Download" : "Update");
        _update.Size = new Size(96, 30);
        _update.Enabled = false;
        _update.Location = new Point(_ignore.Left - 8 - 96, buttonsTop);
        _update.Click += async (_, _) =>
        {
            _auto.UpdateClicked();
            await UpdateAsync();
        };

        // To the repo before, to choose its files again (user's request).
        _back = new Button { Text = "Back", Size = new Size(96, 30), Enabled = false };
        _back.Location = new Point(_update.Left - 8 - 96, buttonsTop);
        _back.Click += async (_, _) => await BackAsync();

        // Bottom left, level with the buttons. Saved at once: one setting for
        // every repository, kept for the next Update All.
        _autoSource = new CheckBox
        {
            Text = "Accept source code updates automatically", AutoSize = true, Checked = _auto.Ticked, Visible = !firstDownloads
        };
        _autoSource.Location = new Point(Edge, buttonsTop + ((30 - _autoSource.PreferredSize.Height) / 2));
        _autoSource.CheckedChanged += (_, _) =>
        {
            _auto.SetTicked(_autoSource.Checked);
            PreferenceStore.SetAutoAcceptSource(_autoSource.Checked);
        };
        _tips.SetToolTip(_autoSource,
            $"After you click {_update.Text} once with this ticked, repositories whose only update is their source code "
          + "are updated without stopping. Releases still stop for you to choose their files.");
        Controls.Add(_autoSource);

        Controls.Add(_back);
        Controls.Add(_update);
        Controls.Add(_ignore);
        Controls.Add(_close);

        CancelButton = _close;

        _files.SelectionChanged += (_, _) => _update.Enabled = _release is not null && _files.CheckedFiles.Count > 0;
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        await MoveOnAsync();
    }

    private static string Describe(VersionRef? version) => version is null ? "—" : version.DisplayTag;

    /// <summary>The version on disk, "(deleted)" when Refresh found its files gone: "v1.0 (deleted)  →  v1.0" is downloaded again.</summary>
    private static string DescribeCurrent(Repo repo) =>
        repo.CurrentGone && repo.Current is not null ? Describe(repo.Current) + " (deleted)" : Describe(repo.Current);

    /// <summary>"source code  7fd1a60  →  1a2b3c4", or "not downloaded" before the first clone.</summary>
    private static string DescribeSource(Repo repo)
    {
        string latest = repo.SourceLatest is { Length: > 7 } commit ? commit[..7] : "newest";
        return repo.Source is { } source ? $"source code  {source.Short}  →  {latest}" : $"source code  not downloaded  →  {latest}";
    }

    /// <summary>To the next repo not gone through yet; after Back, the ones already settled are passed over.</summary>
    private async Task MoveOnAsync()
    {
        int index = UpdateWalk.Next(_items, _index);

        // "Accept source code updates automatically", once started: source
        // code updates join the queue without stopping, up to the next release.
        while (index < _items.Count && _auto.Takes(_items[index].SourceOnly, _items[index].Site is not null))
        {
            _items[index].Auto = true;
            Queue(_items[index], null, []);
            index = UpdateWalk.Next(_items, index);
        }

        await ShowItemAsync(index);
    }

    /// <summary>
    /// Back: the last repo the user stopped at is shown again as it was left,
    /// to fix a wrong choice, and this one waits for its turn once more. Only
    /// while that repo's download has not started (<see cref="UpdateWalk.Previous"/>).
    /// </summary>
    private async Task BackAsync()
    {
        int previous = UpdateWalk.Previous(_items, _index);

        if (previous < 0)
        {
            return;
        }

        Item item = _items[previous];

        if (item.Step == UpdateStep.Waiting && !_downloads.Remove(item))
        {
            return;
        }

        item.Unstay();

        Item left = _items[_index];
        Remember(left, _files.TickedNames);
        left.Step = UpdateStep.Pending;
        left.Problem = string.Empty;

        _files.ClearFilter();
        ShowDownloadStatus();
        await ShowItemAsync(previous);
    }

    /// <summary>Keeps a repo's release and ticks, for when Back or Update comes to it again.</summary>
    private void Remember(Item item, HashSet<string> ticks)
    {
        if (_release is null)
        {
            return;
        }

        item.Release = _release;
        item.Ticks = ticks;
        item.ShowAll = _files.ShowingAll;
    }

    private void UpdateBackButton() => _back.Enabled = UpdateWalk.Previous(_items, _index) >= 0;

    private async Task ShowItemAsync(int index)
    {
        int shown = ++_shown;
        _index = index;
        _release = null;
        _update.Enabled = false;
        _ignore.Enabled = false;
        _queue.Invalidate();

        if (index >= _items.Count)
        {
            // Every repo has been gone through: nothing to go back to, as the user asked.
            UpdateBackButton();

            if (_downloads.Remaining > 0)
            {
                ShowWaiting();
            }
            else
            {
                Finish();
            }

            return;
        }

        Item item = _items[index];
        item.Step = UpdateStep.Choosing;
        item.Problem = string.Empty;

        if (_problemItem == item)
        {
            _problemItem = null;
            _problem.Text = string.Empty;
            _tips.SetToolTip(_problem, null);
        }

        // Keeps the current line in view, with the one before it for context.
        _queue.TopIndex = Math.Max(0, index - 1);
        _queue.Invalidate();

        VersionRef? target = VersionState.Target(item.Repo);

        if (item.SourceOnly)
        {
            _title.Text = $"{item.Repo.Name}:  {DescribeSource(item.Repo)}";
            _files.SetMessage(item.Repo.Source is null
                ? "Only the full source code: it is downloaded with Git."
                : "Only the full source code has new commits: they are downloaded with Git.");
            _ignore.Enabled = true;
            _update.Enabled = item.Site is not null;
            UpdateBackButton();
            return;
        }

        _title.Text = $"{item.Repo.Name}:  {DescribeCurrent(item.Repo)}  →  {Describe(target)}";

        if (item.Site is null || target is null)
        {
            Fail(item, "Its site was deleted in Settings.");
            return;
        }

        Release release;

        // Come back to: its files are known, and the site is not asked again.
        if (item.Release is { } known)
        {
            release = known;
        }
        else
        {
            _files.SetMessage("Loading files…");
            UpdateBackButton();

            try
            {
                release = await ApiClient.GetReleaseAsync(item.Site, item.Repo, target, _cancel.Token);
            }
            catch (ApiException error)
            {
                if (shown == _shown)
                {
                    Fail(item, error.Message);
                }

                return;
            }
            catch (OperationCanceledException)
            {
                return;
            }

            // Back was clicked meanwhile: another repo is on screen.
            if (shown != _shown)
            {
                return;
            }
        }

        List<ReleaseFile> files = release.Offered(SourceSync.ShowSourceWanted(item.Repo, RepoRow.Settings));

        if (files.Count == 0)
        {
            Fail(item, release.OnlySource ? Release.OnlySourceText : "This version has no files to download.");
            return;
        }

        _release = release;
        _files.SetFiles(
            files,
            item.Ticks ?? DownloadPaths.PreChecked(
                files, release.ToVersion().DisplayTag, item.Repo.CurrentFiles, item.Repo.Current?.DisplayTag),
            item.ShowAll);

        _ignore.Enabled = true;
        _update.Enabled = _files.CheckedFiles.Count > 0;
        UpdateBackButton();
    }

    /// <summary>The item cannot be updated; only Ignore (moving on) is left.</summary>
    private void Fail(Item item, string error)
    {
        item.Step = UpdateStep.Failed;
        item.Problem = error;
        _files.SetMessage(error);
        ShowProblem(item, Theme.Error);
        _ignore.Enabled = true;
        UpdateBackButton();
        _queue.Invalidate();
    }

    /// <summary>Puts the chosen files in the download queue and moves on to the next repo at once.</summary>
    private async Task UpdateAsync()
    {
        if (_index < 0 || _index >= _items.Count)
        {
            return;
        }

        Item item = _items[_index];
        List<ReleaseFile> chosen = item.SourceOnly ? [] : _files.CheckedFiles;

        if (item.Site is null || (!item.SourceOnly && (_release is null || chosen.Count == 0)))
        {
            return;
        }

        // What is downloaded, not every tick: one hidden by the filter box is not.
        Remember(item, [.. chosen.Select(f => f.Name)]);
        Queue(item, _release, chosen);
        _files.ClearFilter();
        await MoveOnAsync();
    }

    /// <summary>Into the download queue, with what Update chose (nothing for the source code alone).</summary>
    private void Queue(Item item, Release? release, List<ReleaseFile> chosen)
    {
        item.Release = release ?? item.Release;
        item.Chosen = chosen;
        item.Step = UpdateStep.Waiting;
        _downloads.Add(item, _cancel.Token);
        ShowDownloadStatus();
    }

    private async Task IgnoreAsync()
    {
        if (_index < 0 || _index >= _items.Count)
        {
            return;
        }

        Item item = _items[_index];
        Remember(item, _files.TickedNames);

        // Ignore often means this version is not wanted at all (the repo put
        // out something unrelated, or a broken build). Asked, then, whether to
        // stay on the version on disk: selected there, this release is not
        // offered again, only a newer one, which asks again; otherwise it is only skipped this time. Not for the
        // source code alone: there is no version to stay on, nor for one whose
        // files were deleted from the disk, nor in Download All, as the user
        // asked: a repo never downloaded has no version to stay on.
        if (!_firstDownloads && !item.SourceOnly && !item.Repo.CurrentGone && item.Repo.Current is { } current)
        {
            DialogResult answer = DarkMessageBox.Show(this,
                VersionState.StayQuestion(item.Repo, SourceSync.Wanted(item.Repo, RepoRow.FullSourceForAll)),
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question);

            if (answer == DialogResult.Yes)
            {
                AnyUpdated = true;
                _files.ClearFilter();

                if (!item.Stay(current, _withSource))
                {
                    item.Step = UpdateStep.Kept;
                    await MoveOnAsync();
                }
                else if (_auto.Takes(sourceOnly: true, item.Site is not null))
                {
                    Queue(item, null, []);
                    await MoveOnAsync();
                }
                else
                {
                    // The same repo again, now for its source code alone.
                    await ShowItemAsync(_index);
                }

                return;
            }
        }

        if (item.Step != UpdateStep.Failed)
        {
            item.Step = item.Stayed ? UpdateStep.Kept : UpdateStep.Ignored;
        }

        _files.ClearFilter();
        await MoveOnAsync();
    }

    /// <summary>One repo's turn in the queue.</summary>
    private async Task DownloadAsync(Item item, CancellationToken cancel)
    {
        item.Step = UpdateStep.Downloading;
        item.Started = true;
        item.Progress = new DownloadProgress(0, 0);
        _downloading = item;
        FollowDownload();
        ShowDownloadStatus();

        // Reports arrive late through the message queue; the last one must not
        // bring back a download that has already ended.
        bool finished = false;
        var progress = new Progress<DownloadProgress>(value =>
        {
            if (!finished)
            {
                item.Progress = value;
                ShowDownloadStatus();
            }
        });

        try
        {
            // Read now, not when Update was clicked: Current and its files may
            // have changed since the list was built.
            Repo fresh = RepoStore.Get(item.Repo.Id) ?? item.Repo;
            var problems = new List<string>();

            // Only the source code: no release files to fetch.
            if (!item.SourceOnly)
            {
                // The version whose files were deleted, the same one again: replaced, as by Redownload.
                bool again = fresh.CurrentGone && fresh.Current is { } current
                    && VersionState.SameVersion(item.Release!.ToVersion(), current);

                DownloadOutcome outcome = await Downloader.DownloadAsync(
                    item.Site!, fresh, _filters, item.Release!, item.Chosen, progress, cancel, again);
                problems.AddRange(outcome.Warnings);
            }

            // The full source code after the files, when this repo downloads it.
            if (_withSource && SourceSync.Wanted(fresh))
            {
                var sourceProgress = new Progress<double>(fraction =>
                {
                    if (!finished)
                    {
                        item.Progress = new DownloadProgress(fraction, 0, Source: true);
                        ShowDownloadStatus();
                    }
                });

                item.Progress = new DownloadProgress(null, 0, Source: true);
                ShowDownloadStatus();

                SourceResult source = await SourceSync.SyncAndRecordAsync(
                    item.Site!, RepoStore.Get(fresh.Id) ?? fresh, _filters, sourceProgress, cancel);

                if (source.Outcome == SourceOutcome.Failed)
                {
                    // With nothing else to update, the source failing is the update failing.
                    if (item.SourceOnly)
                    {
                        throw new ApiException("Source code: " + source.Error);
                    }

                    problems.Add("Source code: " + source.Error);
                }
            }

            item.Step = UpdateStep.Updated;
            AnyUpdated = true;

            if (problems.Count > 0)
            {
                item.Problem = string.Join(" ", problems);
                ShowProblem(item, Theme.Amber);
            }
        }
        catch (ApiException error)
        {
            item.Step = UpdateStep.Failed;
            item.Problem = error.Message;
            ShowProblem(item, Theme.Error);
        }
        finally
        {
            finished = true;
            item.Progress = null;
            _downloading = null;
            ShowDownloadStatus();
        }
    }

    private void OnDownloadsDone()
    {
        // Every repo already went through: the downloads were all that was left.
        if (!IsDisposed && _index >= _items.Count)
        {
            Finish();
        }
    }

    private void ShowWaiting()
    {
        _title.Text = "Every repository has been gone through.";
        _files.SetMessage("The chosen files are still downloading.\nThe summary appears here when they are done.");
        _follow.Visible = true;
        FollowDownload();
    }

    /// <summary>The checkbox's line: one pixel above the label beside it puts both texts on the same pixel rows (measured).</summary>
    private const int FollowTop = 11;

    /// <summary>Every repo gone through, with "Follow the current download" ticked: the list shows the one downloading.</summary>
    private bool Following => _follow.Visible && _follow.Checked && _index >= _items.Count;

    /// <summary>The line of the list that is lit: the repo being chosen, or, once all are, the one downloading when followed.</summary>
    private int CurrentLine => _index < _items.Count ? _index
        : Following && _downloading is { } item ? _items.IndexOf(item)
        : -1;

    /// <summary>Scrolls the list to the repo downloading now, with the one before it for context, as while choosing.</summary>
    private void FollowDownload()
    {
        if (IsDisposed)
        {
            return;
        }

        if (Following && CurrentLine is var line and >= 0)
        {
            _queue.TopIndex = Math.Max(0, line - 1);
        }

        _queue.Invalidate();
    }

    /// <summary>The progress line and bar follow the download running now.</summary>
    private void ShowDownloadStatus()
    {
        if (IsDisposed)
        {
            return;
        }

        // The repo before may have just started, and Back goes by that.
        UpdateBackButton();

        int waiting = _downloads.Waiting;
        string more = waiting switch
        {
            0 => string.Empty,
            1 => "  ·  1 more waiting",
            _ => $"  ·  {waiting} more waiting"
        };

        if (_downloading is { Progress: var progress } item)
        {
            _status.Text = progress?.Source == true
                ? $"{(_firstDownloads ? "Downloading" : "Updating")} the source code of {item.Repo.Name}: {Amount(progress)}{more}"
                : $"Downloading {item.Repo.Name}: {Amount(progress)}{more}";
            _progress.Value = progress?.Fraction ?? 0;
        }
        else
        {
            _status.Text = string.Empty;
            _progress.Value = 0;
        }

        _queue.Invalidate();
    }

    /// <summary>"45%", or how much has arrived when the server does not say the size.</summary>
    private static string Amount(DownloadProgress? progress) => progress switch
    {
        { Fraction: { } fraction } when fraction > 0 => string.Create(CultureInfo.InvariantCulture, $"{(int)(fraction * 100)}%"),
        { Bytes: > 0 } => FileChecklist.FormatSize(progress.Value.Bytes),
        _ => "starting…"
    };

    private void ShowProblem(Item item, Color color)
    {
        if (IsDisposed)
        {
            return;
        }

        string text = $"{item.Repo.Name}: {item.Problem}";
        _problemItem = item;
        _problem.Text = text;
        _problem.ForeColor = color;
        _tips.SetToolTip(_problem, text);
    }

    /// <summary>Hovering a failed row, or one with warnings, shows what happened.</summary>
    private void ShowRowTip(int index)
    {
        if (index == _tipIndex)
        {
            return;
        }

        _tipIndex = index;
        string? text = index >= 0 && index < _items.Count && _items[index].Problem.Length > 0
            ? _items[index].Problem
            : null;

        _tips.SetToolTip(_queue, text);
    }

    /// <summary>What a repo that went through has become: "updated", or "downloaded" in Download All.</summary>
    private string Done => _firstDownloads ? "downloaded" : "updated";

    private static string Capitalized(string word) => char.ToUpperInvariant(word[0]) + word[1..];

    private void Finish()
    {
        // Nothing downloads any more: nothing to follow.
        _follow.Visible = false;

        int updated = _items.Count(i => i.Step == UpdateStep.Updated);
        int ignored = _items.Count(i => i.Step == UpdateStep.Ignored);
        int kept = _items.Count(i => i.Step == UpdateStep.Kept);
        List<Item> failed = [.. _items.Where(i => i.Step == UpdateStep.Failed)];

        _title.Text = $"Done: {updated} {Done}, " + (kept > 0 ? $"{kept} kept on their version, " : string.Empty)
                    + $"{ignored} ignored, {failed.Count} failed.";

        // The failures collected in one place: the problem line only kept the last one.
        const int Shown = 8;
        _files.SetMessage(failed.Count == 0
            ? "Nothing left to go through."
            : "Failed:\n" + string.Join("\n", failed.Take(Shown).Select(i => $"{i.Repo.Name}: {i.Problem}"))
              + (failed.Count > Shown ? $"\n…and {failed.Count - Shown} more (hover their lines above)." : string.Empty));
        _queue.Invalidate();

        AcceptButton = _close;
        _close.Focus();
    }

    private void DrawQueueItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _items.Count)
        {
            return;
        }

        Item item = _items[e.Index];
        bool current = e.Index == CurrentLine;

        using (var back = new SolidBrush(current ? Theme.Selection : Theme.Field))
        {
            e.Graphics.FillRectangle(back, e.Bounds);
        }

        const TextFormatFlags Flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                                      TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

        // Wide enough for "Downloading 100%".
        int statusWidth = 130;
        int versionsWidth = 210;
        Rectangle b = e.Bounds;

        var name = new Rectangle(b.X + 8, b.Y, b.Width - statusWidth - versionsWidth - 16, b.Height);
        var versions = new Rectangle(name.Right + 8, b.Y, versionsWidth - 8, b.Height);
        var status = new Rectangle(b.Right - statusWidth, b.Y, statusWidth - 8, b.Height);

        TextRenderer.DrawText(e.Graphics, item.Repo.Name, _queue.Font, name, Theme.Text, Flags);
        TextRenderer.DrawText(e.Graphics,
            item.SourceOnly ? DescribeSource(item.Repo) : $"{DescribeCurrent(item.Repo)}  →  {Describe(VersionState.Target(item.Repo))}",
            _queue.Font, versions, Theme.DimText, Flags);

        (string text, Color color) = item.Step switch
        {
            UpdateStep.Choosing => (item.SourceOnly ? "Ready" : "Choose files", Theme.Text),
            UpdateStep.Waiting => ("Waiting", Theme.Text),
            UpdateStep.Downloading => ((item.Progress?.Source == true ? "Source code " : "Downloading ") + Amount(item.Progress), Theme.AccentHover),
            // Old files that could not be deleted: the line's tooltip says which.
            UpdateStep.Updated when item.Problem.Length > 0 => (Capitalized(Done), Theme.Amber),
            UpdateStep.Updated => (Capitalized(Done), Theme.Success),
            UpdateStep.Ignored => ("Ignored", Theme.DimText),
            UpdateStep.Kept => ("Kept current", Theme.DimText),
            UpdateStep.Failed => ("Failed", Theme.Error),
            _ => ("Pending", Theme.DimText)
        };

        TextRenderer.DrawText(e.Graphics, text, _queue.Font, status, color, Flags | TextFormatFlags.Right);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        int unfinished = _downloads.Remaining;

        if (unfinished > 0)
        {
            DialogResult answer = DarkMessageBox.Show(this,
                (unfinished == 1 ? "A download is not finished yet." : $"{unfinished} downloads are not finished yet.")
                + " Stop and close?\n\nRepositories already updated stay updated.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);

            if (answer != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }

        // The download running stops and removes its .part files; the waiting ones never start.
        _cancel.Cancel();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cancel.Dispose();
            _tips.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>
/// Thin progress bar in the accent color. The native ProgressBar keeps its
/// green, light theme in dark mode.
/// </summary>
internal sealed class ProgressStrip : Control
{
    private double _value;

    internal ProgressStrip()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = Theme.Control;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal double Value
    {
        get => _value;
        set
        {
            _value = Math.Clamp(value, 0, 1);
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Control);

        using var fill = new SolidBrush(Theme.Accent);
        e.Graphics.FillRectangle(fill, 0, 0, (int)(Width * _value), Height);
    }
}
