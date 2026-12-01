using System.Drawing;
using System.Windows.Forms;

namespace GitSync;

/// <summary>What was done with the downloaded files of deleted repositories.</summary>
internal enum FilesChoice
{
    /// <summary>None of the repositories had any: nothing was asked.</summary>
    NoneDownloaded,
    Deleted,
    Kept
}

/// <summary>
/// What every delete of repositories asks once it is confirmed: whether their
/// downloaded files go too. Shared by Delete, Bulk Delete and a folder of the
/// tree deleted with its repositories, so the choice is the same everywhere.
/// </summary>
internal static class RepoDeletion
{
    /// <summary>
    /// Asks about the files when any repo has some — Yes sends them to the
    /// Recycle Bin, No keeps every folder as it is, Cancel deletes nothing at
    /// all — then recycles the files if asked, and deletes the repos through
    /// <paramref name="deleteRepos"/>. What could not be recycled is shown at
    /// the end. Null when cancelled.
    /// </summary>
    internal static FilesChoice? Run(
        IWin32Window owner, IReadOnlyList<Repo> repos, IReadOnlyList<FilterFolder> filters, string caption, Action deleteRepos)
    {
        List<Repo> withFiles = [.. repos.Where(r => RepoRemoval.HasDownloads(r, filters))];
        FilesChoice choice = FilesChoice.NoneDownloaded;

        if (withFiles.Count > 0)
        {
            DialogResult answer = DarkMessageBox.Show(owner, FilesQuestion(repos.Count, withFiles, filters), caption,
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning,

                // "No" by default: files are never deleted by an Enter pressed by mistake.
                MessageBoxDefaultButton.Button2);

            if (answer is not (DialogResult.Yes or DialogResult.No))
            {
                return null;
            }

            choice = answer == DialogResult.Yes ? FilesChoice.Deleted : FilesChoice.Kept;
        }

        // The files first: the repos' records are what says which files are theirs.
        RemovalResult? removal = choice == FilesChoice.Deleted ? RepoRemoval.DeleteDownloads(withFiles, filters, owner.Handle) : null;
        deleteRepos();

        if (removal is not null && Problems(removal) is { } problems)
        {
            DarkMessageBox.Show(owner, problems, caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        return choice;
    }

    private static string FilesQuestion(int repos, List<Repo> withFiles, IReadOnlyList<FilterFolder> filters)
    {
        if (withFiles.Count == 1)
        {
            Repo repo = withFiles[0];
            return $"\"{repo.Name}\" has downloaded files in\n{DownloadPaths.RepoFolder(repo, filters)}\n\n"
                 + "Delete them too?\n\n"
                 + "Yes moves the files Git-Sync downloaded to the Recycle Bin, and removes the folder if nothing "
                 + "else is left in it.\n"
                 + "No keeps the folder as it is.\n\n"
                 + (repos == 1 ? "Either way, the repository is removed from the list."
                               : "Either way, the repositories are removed from the list.");
        }

        string who = withFiles.Count == repos ? $"All {repos} repositories have" : $"{withFiles.Count} of the {repos} repositories have";

        return $"{who} downloaded files.\n\n"
             + "Delete them too?\n\n"
             + "Yes moves the files Git-Sync downloaded to the Recycle Bin, and removes each folder with nothing "
             + "else left in it.\n"
             + "No keeps the folders as they are.\n\n"
             + "Either way, the repositories are removed from the list.";
    }

    private static string? Problems(RemovalResult removal)
    {
        var parts = new List<string>();

        if (removal.KeptFolders.Count > 0)
        {
            parts.Add((removal.KeptFolders.Count == 1
                    ? "This folder was kept: something besides the downloaded files is in it."
                    : "These folders were kept: something besides the downloaded files is in them.")
                + "\n" + Lines(removal.KeptFolders));
        }

        if (removal.Warnings.Count > 0)
        {
            parts.Add("Some files could not be moved to the Recycle Bin:\n" + Lines(removal.Warnings));
        }

        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    /// <summary>A long list would make the box taller than the screen: the first few, and how many more.</summary>
    private static string Lines(List<string> items)
    {
        const int Shown = 8;
        string text = string.Join("\n", items.Take(Shown));
        return items.Count > Shown ? text + $"\n…and {items.Count - Shown} more" : text;
    }
}

/// <summary>
/// "Bulk Delete" on the right-click menu: the repositories listed in the main
/// window, to tick as many as wanted and delete them in one go. The one
/// right-clicked comes ticked. Delete confirms, asks about the downloaded
/// files, and closes the window only once they are deleted; backing out of
/// either question leaves it open with the ticks as they were.
/// </summary>
internal sealed class BulkDeleteForm : Form
{
    private sealed record Entry(Repo Repo)
    {
        public override string ToString() => $"{Repo.Name}    {Repo.Path}";
    }

    private readonly CheckedListBox _list;
    private readonly Label _count;
    private readonly Button _delete;

    /// <param name="repos">As the main window lists them: its folder, its search and its order.</param>
    /// <param name="ticked">The repo right-clicked.</param>
    /// <param name="listed">What the main window shows, for the heading: "in "Games"", or empty.</param>
    /// <param name="delete">Confirms and deletes the ticked repos; false when the user backed out.</param>
    internal BulkDeleteForm(IReadOnlyList<Repo> repos, long ticked, string listed, Func<IWin32Window, List<Repo>, bool> delete)
    {
        Text = "Bulk Delete";
        ShowIcon = false;
        ClientSize = new Size(520, 480);
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(400, 320);
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Font = new Font("Segoe UI", 9F);

        var heading = new Label
        {
            Text = $"Tick the repositories to delete. These are the {(repos.Count == 1 ? "one" : repos.Count.ToString(System.Globalization.CultureInfo.InvariantCulture))} "
                 + $"listed in the main window{listed}.",
            Location = new Point(16, 12),
            AutoSize = true,
            MaximumSize = new Size(ClientSize.Width - 32, 0),
            ForeColor = Theme.Text
        };
        Controls.Add(heading);

        int listTop = heading.Top + heading.PreferredHeight + 10;

        var cancel = new Button
        {
            Text = "Cancel",
            Size = new Size(96, 30),
            DialogResult = DialogResult.Cancel,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Right
        };
        cancel.Location = new Point(ClientSize.Width - 16 - 96, ClientSize.Height - 16 - 30);

        _delete = new Button
        {
            Text = "Delete",
            Size = new Size(96, 30),
            Enabled = false,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Right
        };
        _delete.Location = new Point(cancel.Left - 8 - 96, cancel.Top);

        var all = new FlatButton { Text = "All", Size = new Size(64, 24), Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
        all.Location = new Point(16, cancel.Top - 16 - 24);
        all.Click += (_, _) => SetAll(true);

        var none = new FlatButton { Text = "None", Size = new Size(64, 24), Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
        none.Location = new Point(all.Right + 6, all.Top);
        none.Click += (_, _) => SetAll(false);

        _count = new Label
        {
            AutoSize = true,
            ForeColor = Theme.DimText,
            Location = new Point(none.Right + 12, all.Top + 4),
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left
        };

        var frame = new Panel
        {
            BackColor = Theme.Field,
            Padding = new Padding(6, 4, 2, 4),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
        };
        frame.SetBounds(16, listTop, ClientSize.Width - 32, all.Top - 8 - listTop);

        _list = new CheckedListBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Field,
            ForeColor = Theme.Text,
            CheckOnClick = true,
            IntegralHeight = false
        };

        // ItemCheck comes before the change: the count is read once it is done.
        _list.ItemCheck += (_, _) =>
        {
            if (IsHandleCreated)
            {
                BeginInvoke(UpdateCount);
            }
        };
        DarkControls.UseDarkScrollbars(_list);
        frame.Controls.Add(_list);

        _delete.Click += (_, _) =>
        {
            List<Repo> chosen = [.. _list.CheckedItems.Cast<Entry>().Select(e => e.Repo)];

            if (chosen.Count > 0 && delete(this, chosen))
            {
                DialogResult = DialogResult.OK;
            }
        };

        foreach (Repo repo in repos)
        {
            _list.Items.Add(new Entry(repo), repo.Id == ticked);
        }

        // The repo right-clicked in view, selected, so Space unticks it if it was a slip.
        int first = repos.ToList().FindIndex(r => r.Id == ticked);

        if (first >= 0)
        {
            _list.SelectedIndex = first;
        }

        Controls.Add(frame);
        Controls.Add(all);
        Controls.Add(none);
        Controls.Add(_count);
        Controls.Add(_delete);
        Controls.Add(cancel);

        CancelButton = cancel;
        UpdateCount();
    }

    private void SetAll(bool check)
    {
        _list.BeginUpdate();

        for (int i = 0; i < _list.Items.Count; i++)
        {
            _list.SetItemChecked(i, check);
        }

        _list.EndUpdate();
        UpdateCount();
    }

    private void UpdateCount()
    {
        int ticked = _list.CheckedItems.Count;
        _count.Text = $"{ticked} of {_list.Items.Count} ticked";
        _delete.Enabled = ticked > 0;
    }
}
