using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace GitSync;

/// <summary>
/// "Use custom download folder" with its folder: where every download goes.
/// Moved from the Data tab to the Files tab at the user's request, beside the
/// other settings about files. Changing the folder can move every download,
/// which takes a while on another drive: Busy keeps Settings open meanwhile.
/// Its height follows its content (the folder shows only while ticked), and
/// the Files tab lays it out with <see cref="HeightFor"/>.
/// </summary>
internal sealed class DownloadFolderSection : UserControl
{
    private const int ButtonWidth = 130;
    private const int ButtonHeight = 28;
    private const int Indent = 20;

    private readonly CheckBox _custom;
    private readonly Button _choose;
    private readonly Label _folder;
    private readonly Label _result;
    private readonly ProgressStrip _bar;

    /// <summary>Whether the main window is downloading: the folder cannot change under a download.</summary>
    private readonly Func<bool> _downloadsRunning;

    /// <summary>True while the checkbox is set from the saved setting, so it is not taken for a click.</summary>
    private bool _filling;

    /// <summary>The Data tab is importing or checking files: the folder may not change meanwhile.</summary>
    private bool _blocked;

    private readonly ToolTip _tips = new();

    /// <summary>The custom folder shown under the checkbox (shortened to fit), or empty.</summary>
    private string _folderPath = string.Empty;

    private string _folderNote = string.Empty;

    /// <summary>The downloads are being moved; Settings stays open until it ends.</summary>
    internal bool Busy { get; private set; }

    internal const string BusyWith = "Moving the downloads";

    /// <summary>Busy changed: the Data tab holds its import and file check meanwhile.</summary>
    internal event Action? BusyChanged;

    internal DownloadFolderSection(Func<bool> downloadsRunning, int firstTabIndex)
    {
        _downloadsRunning = downloadsRunning;

        _custom = new CheckBox { Text = "Use custom download folder", AutoSize = true, TabIndex = firstTabIndex };
        _custom.CheckedChanged += (_, _) => CustomToggled();
        Controls.Add(_custom);

        _choose = new Button { Text = "Choose Folder…", Size = new Size(ButtonWidth, ButtonHeight), TabIndex = firstTabIndex + 1 };
        _choose.Click += (_, _) => ChooseFolder();
        Controls.Add(_choose);

        _folder = new Label { AutoSize = false, ForeColor = Theme.DimText, UseMnemonic = false };
        Controls.Add(_folder);

        _result = new Label { AutoSize = false, ForeColor = Theme.DimText };
        Controls.Add(_result);

        _bar = new ProgressStrip { Visible = false };
        Controls.Add(_bar);
        _bar.BringToFront();

        ShowFolderSetting();
    }

    /// <summary>The Data tab is busy: no change of folder meanwhile.</summary>
    internal void SetBlocked(bool blocked)
    {
        _blocked = blocked;
        UpdateEnabled();
    }

    private void UpdateEnabled()
    {
        _custom.Enabled = !Busy && !_blocked;
        _choose.Enabled = !Busy && !_blocked;
    }

    private void SetBusy(bool busy)
    {
        Busy = busy;
        UpdateEnabled();
        _bar.Visible = busy;
        BusyChanged?.Invoke();
    }

    private void ShowResult(string text, Color color)
    {
        _result.Text = text;
        _result.ForeColor = color;
        Relayout();
    }

    /// <summary>How tall the section is at this width, with what it shows now.</summary>
    internal int HeightFor(int width) => Place(width, apply: false);

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        Place(ClientSize.Width, apply: true);
    }

    /// <summary>The folder or the result changed size: the tab lays everything out again.</summary>
    private void Relayout()
    {
        Place(ClientSize.Width, apply: true);
        Parent?.PerformLayout();
    }

    /// <summary>Top to bottom; the folder's button and text take room only while the option is ticked.</summary>
    private int Place(int width, bool apply)
    {
        if (width <= ButtonWidth + Indent)
        {
            return 0;
        }

        int chooseTop = _custom.PreferredSize.Height + 8;
        string folderText = _folderPath.Length == 0 ? _folderNote : _folderNote + "\n" + FitPath(_folderPath, _folder.Font, width - Indent);
        int folderTop = chooseTop + ButtonHeight + 6;
        int folderHeight = TextHeight(folderText, _folder.Font, width - Indent);
        int resultTop = (_custom.Checked ? folderTop + folderHeight : _custom.PreferredSize.Height) + 12;
        int resultHeight = _result.Text.Length == 0 ? 0 : TextHeight(_result.Text, _result.Font, width);

        if (apply)
        {
            _custom.Location = new Point(0, 0);
            _choose.Location = new Point(Indent, chooseTop);
            _folder.Text = folderText;
            _folder.SetBounds(Indent, folderTop, width - Indent, folderHeight);
            _result.SetBounds(0, resultTop, width, Math.Max(resultHeight, 1));

            // Under the one-line "Moving the downloads…" text, the only thing shown while the bar is.
            _bar.SetBounds(0, resultTop + 22, width, 6);
        }

        // Nothing said yet: the section ends with the folder (or the checkbox).
        // Busy, not _bar.Visible: Visible reads false while the tab is hidden
        // (the Automation tab's "Every" row was laid out wrong that way).
        if (resultHeight == 0 && !Busy)
        {
            return resultTop - 12;
        }

        return Math.Max(resultTop + resultHeight, Busy ? resultTop + 28 : 0);
    }

    private static int TextHeight(string text, Font font, int width) =>
        TextRenderer.MeasureText(text, font, new Size(width, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height + 4;

    private static string Count(int count, string one, string many) =>
        count.ToString(CultureInfo.InvariantCulture) + " " + (count == 1 ? one : many);


    private void ShowFolderSetting()
    {
        _filling = true;
        _custom.Checked = DownloadRoot.Custom() is not null;
        _filling = false;
        ShowFolder();
    }

    private void ShowFolder()
    {
        _choose.Visible = _custom.Checked;
        _folder.Visible = _custom.Checked;

        if (DownloadRoot.Custom() is { } custom)
        {
            bool there = Directory.Exists(custom);
            _folderNote = there ? "Downloads go to:" : "Downloads go to this folder, which cannot be found. Is its drive connected?";
            _folderPath = custom;
            _folder.ForeColor = there ? Theme.DimText : Theme.Amber;
            _tips.SetToolTip(_folder, custom);
        }
        else
        {
            _folderNote = "No folder chosen yet: downloads still go to Apps, beside Git-Sync.";
            _folderPath = string.Empty;
            _folder.ForeColor = Theme.DimText;
            _tips.SetToolTip(_folder, null);
        }

        Relayout();
    }

    /// <summary>
    /// A path that fits the width on one line: folders taken out of the middle,
    /// "D:\…\Games\Downloads". A path has no spaces to wrap at, so a long one
    /// would otherwise be cut off at the edge. The whole path is in the tooltip.
    /// </summary>
    private static string FitPath(string path, Font font, int width)
    {
        bool Fits(string text) => TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding).Width <= width;

        if (Fits(path))
        {
            return path;
        }

        string[] parts = path.Split(Path.DirectorySeparatorChar);

        for (int skip = 1; skip < parts.Length - 1; skip++)
        {
            string shorter = string.Join(Path.DirectorySeparatorChar, [parts[0], "…", .. parts[(1 + skip)..]]);

            if (Fits(shorter))
            {
                return shorter;
            }
        }

        // Even the last folder alone is too long: its end goes.
        string last = parts[0] + Path.DirectorySeparatorChar + "…" + Path.DirectorySeparatorChar + parts[^1];

        while (last.Length > 4 && !Fits(last + "…"))
        {
            last = last[..^1];
        }

        return last + "…";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tips.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>
    /// Ticked, nothing changes until a folder is chosen. Unticked while a
    /// custom folder is in use, downloads go back to Apps — through the same
    /// questions as any other change of folder, and if those are declined
    /// the box stays ticked.
    /// </summary>
    private async void CustomToggled()
    {
        if (_filling)
        {
            return;
        }

        if (!_custom.Checked && DownloadRoot.Custom() is not null)
        {
            await SwitchTo(null);
            ShowFolderSetting();
            return;
        }

        ShowFolder();
    }

    private async void ChooseFolder()
    {
        string? custom = DownloadRoot.Custom();

        using var dialog = new FolderBrowserDialog
        {
            Description = "Folder to download the repositories into",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            InitialDirectory = custom is not null && Directory.Exists(custom) ? custom : string.Empty
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        await SwitchTo(dialog.SelectedPath);
        ShowFolderSetting();

        // A choice declined leaves the box ticked, for another folder.
        if (DownloadRoot.Custom() is null)
        {
            _filling = true;
            _custom.Checked = true;
            _filling = false;
            ShowFolder();
        }
    }

    /// <summary>
    /// Changes the download folder, to <paramref name="folder"/> or to Apps
    /// with null. When the current one holds anything, asks first: move it
    /// all along, or leave it behind and forget it, or (closing either
    /// question) change nothing. Returns whether the folder changed.
    /// </summary>
    private async Task<bool> SwitchTo(string? folder)
    {
        string from = DownloadRoot.Current;
        string to = folder is null ? AppPaths.AppsDir : Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);

        if (DownloadRoot.Problem(to, from) is { } problem)
        {
            Warn(problem);
            return false;
        }

        if (_downloadsRunning())
        {
            Warn("Downloads are running. Change the download folder when they are done.");
            return false;
        }

        if (FolderTransfer.HasContent(from))
        {
            DialogResult move = DarkMessageBox.Show(this,
                $"Move everything in the current download folder\n{from}\ninto\n{to}?\n\n"
                + "Every folder keeps its name and place inside it.",
                "Settings", MessageBoxButtons.YesNo, MessageBoxIcon.Question);

            if (move == DialogResult.Yes)
            {
                return await MoveTo(from, to, folder);
            }

            // Closed without an answer: nothing changes.
            if (move != DialogResult.No)
            {
                return false;
            }

            DialogResult leave = DarkMessageBox.Show(this,
                $"Use the new folder without the current files?\n\nThey stay in\n{from}\n"
                + "and Git-Sync forgets them: it will not move, delete or count them any more. "
                + "Each repository keeps its version; Redownload on its menu fetches it into the new folder.",
                "Settings", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,

                // "No" by default: leaving every file behind is not done with an Enter pressed by mistake.
                MessageBoxDefaultButton.Button2);

            if (leave != DialogResult.Yes)
            {
                return false;
            }

            RepoStore.ForgetFilesUnder(from);
            DownloadRoot.SetCustom(folder);
            ShowResult(Destination(folder) + " The files of the old folder were left there, and forgotten.", Theme.Success);
            return true;
        }

        DownloadRoot.SetCustom(folder);
        ShowResult(Destination(folder), Theme.Success);
        return true;
    }

    /// <summary>
    /// Moves the whole download folder's content, off the window's thread: to
    /// another drive every byte is copied, which takes a while. The records
    /// follow the files, and the setting changes only once all of it moved.
    /// </summary>
    private async Task<bool> MoveTo(string from, string to, string? folder)
    {
        List<string> taken = FolderTransfer.Conflicts(from, to);

        if (taken.Count > 0)
        {
            string names = string.Join("\n", taken.Take(8)) + (taken.Count > 8 ? $"\n… and {taken.Count - 8} more" : string.Empty);
            Warn($"{to} already has folders or files with the same names:\n\n{names}\n\n"
                 + "Move them away first, or choose another folder. Nothing was changed.");
            return false;
        }

        SetBusy(true);
        ShowResult("Moving the downloads…", Theme.Text);
        _bar.Value = 0;

        // Progress<T> reports arrive later, through the message queue: one
        // could land after the end and write "Moving…" over the result.
        bool finished = false;
        var progress = new Progress<(long Done, long Total)>(p =>
        {
            if (!finished && p.Total > 0)
            {
                _bar.Value = (double)p.Done / p.Total;
                ShowResult($"Moving the downloads… {ByteSize(p.Done)} of {ByteSize(p.Total)}", Theme.Text);
            }
        });

        List<string> left;

        try
        {
            left = await Task.Run(() => FolderTransfer.MoveContents(from, to, progress));
        }
        catch (IOException error)
        {
            ShowResult("Could not move the downloads, so nothing changed: " + error.Message, Theme.Error);
            return false;
        }
        finally
        {
            finished = true;
            SetBusy(false);
        }

        var moves = new PathMoves();
        moves.Add(from, to);
        RepoStore.ApplyMoves(moves);
        DownloadRoot.SetCustom(folder);

        // Apps is Git-Sync's own folder: emptied, it goes. A custom folder
        // was the user's choice, maybe there before, and stays.
        if (string.Equals(from, AppPaths.AppsDir, StringComparison.OrdinalIgnoreCase) && !FolderTransfer.HasContent(from))
        {
            try
            {
                Directory.Delete(from);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // An empty Apps folder left behind is harmless.
            }
        }

        ShowResult(left.Count == 0
            ? "Everything moved. " + Destination(folder)
            : "Everything was copied to the new folder, and downloads go there now, but "
              + $"{Count(left.Count, "item", "items")} could not be removed from {from} (in use?). Delete them there by hand.",
            left.Count == 0 ? Theme.Success : Theme.Amber);
        return true;
    }

    /// <summary>Said after a change; the folder itself is shown above, in full in its tooltip.</summary>
    private static string Destination(string? folder) =>
        folder is null ? "Downloads go to Apps again, beside Git-Sync." : "Downloads now go to the new folder.";

    private static string ByteSize(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB",
        >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0.0", CultureInfo.InvariantCulture) + " MB",
        _ => (bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB"
    };

    private void Warn(string message) =>
        DarkMessageBox.Show(this, message, "Settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
}
