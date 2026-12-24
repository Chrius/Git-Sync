using System.Drawing;
using System.Windows.Forms;

namespace GitSync;

/// <summary>
/// Add / Edit window of a repository.
///
/// Pasting a whole address in Repository picks the site and cuts the text
/// down to "owner/repo". Folder fills itself from Name and Repository until
/// the user types something else in it.
/// </summary>
internal sealed class RepoForm : Form
{
    private sealed record FilterItem(long? Id, string Text)
    {
        public override string ToString() => Text;
    }

    private const int Edge = 16;
    private const int LabelGap = 18;

    private readonly Repo? _editing;
    private readonly List<Site> _sites;
    private readonly TextBox _name;
    private readonly ComboBox _site;
    private readonly TextBox _repository;
    private readonly Label _hint;
    private readonly TextBox _folder;
    private readonly Panel _folderFrame;
    private readonly CheckBox _customFolder;
    private readonly Button _chooseFolder;
    private readonly ComboBox _filter;
    private readonly CheckBox _favorite;
    private readonly CheckBox _downloadReleases;
    private readonly CheckBox _showSource;
    private readonly CheckBox _keepPrevious;
    private readonly CheckBox _ignoreOnRefresh;
    private readonly CheckBox _ignorePrereleases;
    private readonly CheckBox _fullSource;
    private readonly CheckBox _ignoreSource;
    private readonly Panel _keepFrame;
    private readonly TextBox _keepVersions;
    private readonly Label _keepLabel;
    private readonly ToolTip _tips = new();
    private readonly IReadOnlyList<FilterFolder> _filters;

    /// <summary>Where the files of the repo being edited are, before any change: Save moves them along.</summary>
    private readonly string? _startFolder;

    /// <summary>
    /// Where the subfolders of the repo's Folder started ("Emulators" of
    /// "Emulators\Ky"): emptied by a move, they go, up to here. Null for a
    /// custom folder, whose parents are the user's own.
    /// </summary>
    private readonly string? _startBase;

    private readonly List<Panel> _frames = [];
    private readonly Button _save;
    private readonly Button _cancel;

    /// <summary>
    /// The text the window last put in Folder itself. While the field still
    /// holds it (nothing typed over it), the window may change it again: to
    /// follow Name, or to number it for another filter.
    /// </summary>
    private string _autoFolder = string.Empty;

    /// <summary>
    /// The Folder before any number: "Name - repo" while it follows the name,
    /// otherwise the folder saved or typed. Numbered anew for each filter.
    /// </summary>
    private string _folderBase = string.Empty;

    /// <summary>
    /// Folder follows Name and Repository: for a new repo, and in Edit only
    /// while the folder is still the one Git-Sync gave it and nothing has been
    /// downloaded. After a download the folder holds files, and renaming the
    /// repo must not move them; the folder can still be changed by hand.
    /// </summary>
    private bool _followName;

    /// <summary>
    /// The other repos' folders. A Folder Git-Sync fills in, or numbers for a
    /// new filter, gets " 2", " 3"... rather than one of them: two repos in
    /// one folder would delete each other's files on update.
    /// </summary>
    private readonly TakenFolders _taken;

    /// <summary>True while the window changes its own fields, so those changes do not look like typing.</summary>
    private bool _filling;

    /// <summary>Number of the latest server check; older answers are dropped.</summary>
    private int _detectNumber;

    private const string DefaultHint = "owner/repo — or paste the repository's address";

    internal Repo? Saved { get; private set; }

    /// <summary>New entry, or Edit moved it to another site or repository: it needs a check.</summary>
    internal bool AddressChanged { get; private set; }

    /// <summary>"Ignore pre-releases" was ticked or unticked in Edit: Latest may be another release now.</summary>
    internal bool PrereleaseRuleChanged { get; private set; }

    /// <param name="dropped">
    /// A new entry from a link dragged onto the main window: site, repository
    /// and folder come filled in, and only the name is left to type.
    /// </param>
    internal RepoForm(
        Repo? editing, List<Site> sites, IReadOnlyList<FilterFolder> filters, long? defaultFilterId,
        AddressMatch? dropped = null)
    {
        _editing = editing;
        _filters = filters;
        _startFolder = editing is null ? null : DownloadPaths.RepoFolder(editing, filters);
        _startBase = editing is null || DownloadPaths.IsCustomFolder(editing.Folder)
            ? null
            : DownloadPaths.FilterBase(editing.FilterId, filters);

        // A copy: a server detected while typing is added here, not to the main window's list.
        _sites = [.. sites];
        _taken = new TakenFolders(RepoStore.List().Where(r => r.Id != editing?.Id), filters);

        Text = editing is null ? "Add Repository" : "Edit Repository";
        ShowIcon = false;
        // The checkboxes from y 304, 26 apart, in the order the user asked,
        // Favorite first; the gap from the last one to the buttons stays 48.
        // "Ignore the source code on refresh" is one of them only while
        // Settings > Files downloads every repository's source.
        bool sourceForAll = PreferenceStore.FullSource();
        int lastCheckBox = sourceForAll ? 486 : 460;
        ClientSize = new Size(480, lastCheckBox + 94);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Font = new Font("Segoe UI", 9F);

        _name = AddField("Name", 14, 0);
        _site = AddList("Site", 66, 1);
        _repository = AddField("Repository", 118, 2);

        _hint = new Label
        {
            Text = DefaultHint,
            AutoSize = false,
            Location = new Point(Edge, 118 + LabelGap + DarkControls.FieldHeight + 4),
            Size = new Size(ClientSize.Width - (2 * Edge), 18),
            ForeColor = Theme.DimText
        };
        Controls.Add(_hint);

        _folder = AddField("Folder", 194, 3);
        _folderFrame = _frames[^1];

        // On the Folder label's line, at the right: the field below then
        // holds a full path, chosen with the button beside it.
        _customFolder = new CheckBox { Text = "Custom folder", AutoSize = true, TabIndex = 11 };
        // y 193: its text then sits on the same pixel rows as the "Folder" label (measured).
        _customFolder.Location = new Point(ClientSize.Width - Edge - _customFolder.PreferredSize.Width, 193);
        _customFolder.CheckedChanged += (_, _) => CustomFolderToggled();
        Controls.Add(_customFolder);

        _chooseFolder = new Button { Text = "Choose…", TabIndex = 12, Visible = false };
        // A button draws its border one pixel inside its bounds: one pixel
        // more above and below, and its edges meet the field's.
        _chooseFolder.SetBounds(ClientSize.Width - Edge - 84, 194 + LabelGap - 1, 84, DarkControls.FieldHeight + 2);
        _chooseFolder.Click += (_, _) => ChooseFolder();
        Controls.Add(_chooseFolder);
        _tips.SetToolTip(_customFolder,
            "Download this repository into a folder of your choice, anywhere, instead of its place in the download folder.");
        _filter = AddList("Filter", 246, 4);

        // A star after its name in the list, and first with "Favorites on top".
        _favorite = new CheckBox
        {
            Text = "Favorite",
            AutoSize = true,
            Location = new Point(Edge, 304),
            TabIndex = 5
        };
        _tips.SetToolTip(_favorite,
            "Marks this repository with a star in the list. Sort by > Favorites on top puts favorites first.");
        Controls.Add(_favorite);

        // What a download brings: release files, their source archives, the
        // full source code. Each also in Settings > Files for every repository;
        // either place is enough.
        _downloadReleases = new CheckBox
        {
            Text = "Download releases",
            AutoSize = true,
            Location = new Point(Edge, _favorite.Top + 26),
            TabIndex = 6
        };
        _tips.SetToolTip(_downloadReleases,
            "Downloads this repository's release files with Download / Update and Update All. "
            + "Settings > Files does it for every repository, unless unticked there.");
        Controls.Add(_downloadReleases);

        _showSource = new CheckBox
        {
            Text = "Show source code with releases",
            AutoSize = true,
            Location = new Point(Edge, _downloadReleases.Top + 26),
            TabIndex = 7
        };
        _tips.SetToolTip(_showSource,
            "Lists the Source code (zip) and (tar.gz) of this repository's releases with their other files. "
            + "Only while its releases are downloaded, here or in Settings > Files, which can also show them for every repository.");
        Controls.Add(_showSource);

        // This repository's full source by Git, when the Files tab's setting is
        // not on for every one. Ticked without Git, it is refused at once.
        _fullSource = new CheckBox
        {
            Text = "Download the full source code with Git",
            AutoSize = true,
            Location = new Point(Edge, _showSource.Top + 26),
            TabIndex = 8
        };
        _fullSource.CheckedChanged += (_, _) =>
        {
            if (_fullSource.Checked && !_filling && SourceSync.FindGit() is null)
            {
                DarkMessageBox.Show(this, SourceSync.NoGitToTick, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _fullSource.Checked = false;
            }
        };
        _tips.SetToolTip(_fullSource,
            "Clones this repository with Git into a Source folder inside its folder, and updates it with Download / Update. "
            + "Settings > Files can do it for every repository.");
        Controls.Add(_fullSource);

        _keepPrevious = new CheckBox
        {
            Text = "Keep previous versions",
            AutoSize = true,
            Location = new Point(Edge, _fullSource.Top + 26),
            TabIndex = 9
        };
        _keepPrevious.CheckedChanged += (_, _) => ShowKeepVersions();
        Controls.Add(_keepPrevious);

        // How many versions, beside the checkbox and only while it is ticked.
        (_keepFrame, _keepVersions) = DarkControls.CreateField(10);
        _keepVersions.MaxLength = 3;
        _keepVersions.Text = "0";
        _keepFrame.SetBounds(
            _keepPrevious.Left + _keepPrevious.PreferredSize.Width + 10,
            _keepPrevious.Top + ((_keepPrevious.PreferredSize.Height - DarkControls.FieldHeight) / 2),
            44, DarkControls.FieldHeight);
        Controls.Add(_keepFrame);
        _frames.Add(_keepFrame);

        _keepLabel = DarkControls.CreateLabel("versions (0 = all)", _keepFrame.Right + 8, 0);
        _keepLabel.ForeColor = Theme.DimText;
        _keepLabel.Top = _keepFrame.Top + ((DarkControls.FieldHeight - _keepLabel.PreferredHeight) / 2);
        Controls.Add(_keepLabel);

        string keepTip = "How many versions to keep, the current one included. "
                       + "Past that number, the oldest version's files are deleted. 0 keeps every version.";
        _tips.SetToolTip(_keepVersions, keepTip);
        _tips.SetToolTip(_keepLabel, keepTip);

        _ignoreOnRefresh = new CheckBox
        {
            Text = "Ignore releases on refresh",
            AutoSize = true,
            Location = new Point(Edge, _keepPrevious.Top + 26),
            TabIndex = 13
        };
        _tips.SetToolTip(_ignoreOnRefresh,
            "Refresh and the automatic check leave this repository's releases out. "
            + "Its full source code, when it downloads that, is still checked for new commits.");
        Controls.Add(_ignoreOnRefresh);

        // Out of the Files tab's "every repository": only that setting shows it.
        _ignoreSource = new CheckBox
        {
            Text = "Ignore the source code on refresh",
            AutoSize = true,
            Location = new Point(Edge, _ignoreOnRefresh.Top + 26),
            TabIndex = 14,
            Visible = sourceForAll
        };
        _tips.SetToolTip(_ignoreSource,
            "Leaves this repository's full source code out: Refresh does not check it, and Download / Update "
            + "and Update All do not download it. Its releases are still checked.");
        Controls.Add(_ignoreSource);

        _ignorePrereleases = new CheckBox
        {
            Text = "Ignore pre-releases",
            AutoSize = true,
            Location = new Point(Edge, lastCheckBox),
            TabIndex = 15
        };
        Controls.Add(_ignorePrereleases);

        // Digits only: typed ones through KeyPress, pasted ones cleaned on TextChanged.
        _keepVersions.KeyPress += (_, e) =>
        {
            if (!char.IsControl(e.KeyChar) && !char.IsAsciiDigit(e.KeyChar))
            {
                e.Handled = true;
            }
        };
        _keepVersions.TextChanged += (_, _) =>
        {
            string digits = new([.. _keepVersions.Text.Where(char.IsAsciiDigit)]);

            if (digits != _keepVersions.Text)
            {
                _keepVersions.Text = digits;
                _keepVersions.SelectionStart = digits.Length;
            }
        };

        _save = new Button { Text = "Save", Size = new Size(96, 30), TabIndex = 16 };
        _save.Click += Save;
        _cancel = new Button { Text = "Cancel", Size = new Size(96, 30), TabIndex = 17, DialogResult = DialogResult.Cancel };

        int buttonsTop = ClientSize.Height - Edge - 30;
        _cancel.Location = new Point(ClientSize.Width - Edge - 96, buttonsTop);
        _save.Location = new Point(_cancel.Left - 8 - 96, buttonsTop);
        Controls.Add(_save);
        Controls.Add(_cancel);

        AcceptButton = _save;
        CancelButton = _cancel;

        // ----- content -----

        foreach (Site site in sites)
        {
            _site.Items.Add(site);
        }

        _filter.Items.Add(new FilterItem(null, "(None)"));

        foreach ((FilterFolder folder, string path) in FilterStore.Flatten(filters))
        {
            _filter.Items.Add(new FilterItem(folder.Id, path));
        }

        _filling = true;

        if (editing is not null)
        {
            _name.Text = editing.Name;
            _site.SelectedIndex = sites.FindIndex(s => s.Id == editing.SiteId);
            _repository.Text = editing.Path;
            _folder.Text = editing.Folder;
            _customFolder.Checked = DownloadPaths.IsCustomFolder(editing.Folder);
            SelectFilter(editing.FilterId);
            _favorite.Checked = editing.Favorite;
            _keepPrevious.Checked = editing.KeepPrevious;
            _keepVersions.Text = editing.KeepVersions.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _ignoreOnRefresh.Checked = editing.IgnoreOnRefresh;
            _ignorePrereleases.Checked = editing.IgnorePrereleases;
            _downloadReleases.Checked = editing.DownloadReleases;
            _showSource.Checked = editing.ShowSource;

            // Shown as saved, even on a computer without Git (an import from
            // one that has it): only ticking it anew is refused, and this is
            // still inside the fill.
            _fullSource.Checked = editing.FullSource;
            _ignoreSource.Checked = editing.IgnoreSource;

            // Keeps following Name and Repository only if it was never changed
            // by hand ("Name - repo", numbered or not) and nothing is downloaded yet.
            string suggestion = RepoAddress.SuggestFolder(editing.Name, editing.Path);
            _followName = editing.Current is null && TakenFolders.IsNumberedForm(editing.Folder, suggestion);
            _folderBase = _followName ? suggestion : editing.Folder;
            _autoFolder = editing.Folder;
        }
        else
        {
            _followName = true;
            _site.SelectedIndex = sites.Count > 0 ? 0 : -1;
            SelectFilter(defaultFilterId);

            if (dropped?.Site is { } site)
            {
                _site.SelectedIndex = sites.FindIndex(s => s.Id == site.Id);
                _repository.Text = dropped.Path;

                // Just the repo name for now; it becomes "Name - repo" as the name is typed.
                _folderBase = RepoAddress.SuggestFolder(string.Empty, dropped.Path);
                PutFolder();
            }
        }

        _filling = false;
        ShowKeepVersions();
        ShowCustomFolder();

        _name.TextChanged += (_, _) => FollowFolder();
        _repository.TextChanged += RepositoryChanged;
        _filter.SelectedIndexChanged += (_, _) => FilterChanged();

        // Characters a folder name cannot have are ignored in Folder. KeyPress
        // stops them as they are typed; TextChanged is the net for pasted
        // text, which does not go through KeyPress.
        _folder.KeyPress += (_, e) =>
        {
            if (!char.IsControl(e.KeyChar) && !AllowedInFolder(e.KeyChar))
            {
                e.Handled = true;
            }
        };
        _folder.TextChanged += (_, _) => DropInvalidFolderChars();
    }

    /// <summary>The Choose button beside Folder only with "Custom folder"; the field makes room for it.</summary>
    private void ShowCustomFolder()
    {
        _chooseFolder.Visible = _customFolder.Checked;
        int width = ClientSize.Width - (2 * Edge);
        _folderFrame.Width = _customFolder.Checked ? width - _chooseFolder.Width - 8 : width;
    }

    /// <summary>
    /// Ticked, Folder shows the full path of where the repo downloads now, to
    /// be changed by hand or with Choose. Unticked, it goes back to a folder
    /// name inside the download folder: the last folder of that path.
    /// </summary>
    private void CustomFolderToggled()
    {
        ShowCustomFolder();

        if (_filling)
        {
            return;
        }

        string text = _folder.Text.Trim();
        long? filterId = (_filter.SelectedItem as FilterItem)?.Id;

        _filling = true;

        if (_customFolder.Checked)
        {
            string name = DownloadPaths.IsValidFolderPath(text) ? text : _autoFolder;
            _folder.Text = name.Length > 0 && DownloadPaths.IsValidFolderPath(name)
                ? DownloadPaths.RepoFolder(new Repo { Folder = name, FilterId = filterId }, _filters)
                : DownloadPaths.FilterBase(filterId, _filters);
        }
        else
        {
            string last = DownloadPaths.IsCustomFolder(text) ? Path.GetFileName(DownloadPaths.FullFolder(text)) : text;
            _folder.Text = DownloadPaths.IsValidName(last) ? last : _autoFolder;
        }

        _filling = false;
        _folder.Focus();
        _folder.SelectionStart = _folder.TextLength;
    }

    private void ChooseFolder()
    {
        string text = _folder.Text.Trim();
        string start = string.Empty;

        // Opens on the folder typed, or the nearest one of its parents that is there.
        if (DownloadPaths.IsCustomFolder(text))
        {
            for (string? folder = DownloadPaths.FullFolder(text); folder is not null; folder = Path.GetDirectoryName(folder))
            {
                if (Directory.Exists(folder))
                {
                    start = folder;
                    break;
                }
            }
        }

        using var dialog = new FolderBrowserDialog
        {
            Description = $"Folder to download {(_name.Text.Trim().Length > 0 ? _name.Text.Trim() : "this repository")} into",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            InitialDirectory = start
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _folder.Text = dialog.SelectedPath;
        }
    }

    private void ShowKeepVersions()
    {
        _keepFrame.Visible = _keepPrevious.Checked;
        _keepLabel.Visible = _keepPrevious.Checked;
    }

    /// <summary>The number typed beside "Keep previous versions"; empty counts as 0, keep all.</summary>
    private int KeepVersions() =>
        int.TryParse(_keepVersions.Text, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out int count) ? count : 0;

    /// <summary>
    /// What Folder takes: a folder name's characters, \ and / between
    /// subfolders, and with "Custom folder" the ":" of a drive too.
    /// </summary>
    private bool AllowedInFolder(char c) =>
        !DownloadPaths.IsInvalidChar(c) || c is '\\' or '/' || (c == ':' && _customFolder.Checked);

    private string CleanFolderText(string text) => new([.. text.Where(c => char.IsControl(c) ? false : AllowedInFolder(c))]);

    private void DropInvalidFolderChars()
    {
        string clean = CleanFolderText(_folder.Text);

        if (clean == _folder.Text)
        {
            return;
        }

        // The cursor moves back by the characters dropped before it.
        int removedBefore = _folder.SelectionStart - CleanFolderText(_folder.Text[.._folder.SelectionStart]).Length;
        int cursor = _folder.SelectionStart - removedBefore;

        bool wasFilling = _filling;
        _filling = true;
        _folder.Text = clean;
        _folder.SelectionStart = Math.Clamp(cursor, 0, clean.Length);
        _filling = wasFilling;
    }

    /// <summary>The name is what is left to type, whether the window starts empty or from a dropped link.</summary>
    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _name.Focus();
    }

    private TextBox AddField(string label, int top, int tabIndex)
    {
        Controls.Add(DarkControls.CreateLabel(label, Edge, top));

        (Panel frame, TextBox field) = DarkControls.CreateField(tabIndex);
        frame.SetBounds(Edge, top + LabelGap, ClientSize.Width - (2 * Edge), DarkControls.FieldHeight);
        Controls.Add(frame);
        _frames.Add(frame);

        return field;
    }

    private ComboBox AddList(string label, int top, int tabIndex)
    {
        Controls.Add(DarkControls.CreateLabel(label, Edge, top));

        ComboBox list = DarkControls.CreateList(tabIndex);
        list.SetBounds(Edge, top + LabelGap, ClientSize.Width - (2 * Edge), list.Height);
        Controls.Add(list);

        return list;
    }

    private void SelectFilter(long? id)
    {
        int index = 0;

        for (int i = 0; i < _filter.Items.Count; i++)
        {
            if (_filter.Items[i] is FilterItem item && item.Id == id)
            {
                index = i;
                break;
            }
        }

        _filter.SelectedIndex = index;
    }

    // ---------- automatic filling ----------

    private void RepositoryChanged(object? sender, EventArgs e)
    {
        if (_filling)
        {
            return;
        }

        string text = _repository.Text;
        SetHint(DefaultHint, Theme.DimText);

        if (RepoAddress.LooksLikeAddress(text))
        {
            AddressMatch? match = RepoAddress.Parse(text, _sites);

            if (match is null)
            {
                SetHint("This address does not point at a repository.", Theme.Amber);
            }
            else if (match.Site is null)
            {
                _ = DetectSiteAsync(text, match.Host);
            }
            else
            {
                _filling = true;
                _site.SelectedIndex = _sites.IndexOf(match.Site);
                _repository.Text = match.Path;
                _repository.SelectionStart = _repository.Text.Length;
                _filling = false;
            }
        }

        FollowFolder();
    }

    /// <summary>
    /// An address from a host Git-Sync does not know: asks the server what it
    /// runs and, when it is a forge Git-Sync reads, adds it as a site and fills
    /// the fields as for a known one. An answer that arrives after the user
    /// typed something else is dropped.
    /// </summary>
    private async Task DetectSiteAsync(string text, string host)
    {
        int number = ++_detectNumber;
        SetHint($"Checking what {host} runs…", Theme.DimText);

        ApiType? type;
        string? problem = null;

        try
        {
            type = await SiteDetection.DetectAsync(host);
        }
        catch (ApiException error)
        {
            type = null;
            problem = error.Message;
        }

        if (number != _detectNumber || IsDisposed || _repository.Text != text)
        {
            return;
        }

        if (type is not { } api)
        {
            SetHint(problem ?? $"{host} is not a GitHub, GitLab or Forgejo/Gitea server.", Theme.Amber);
            return;
        }

        Site site = SiteStore.Add(host, api);

        if (!_sites.Any(s => s.Id == site.Id))
        {
            _sites.Add(site);
            _site.Items.Add(site);
        }

        // Read again with the site known: GitLab paths keep their nested groups.
        AddressMatch? match = RepoAddress.Parse(text, _sites);

        if (match?.Site is null)
        {
            SetHint("This address does not point at a repository.", Theme.Amber);
            return;
        }

        _filling = true;
        _site.SelectedIndex = _sites.FindIndex(s => s.Id == site.Id);
        _repository.Text = match.Path;
        _repository.SelectionStart = _repository.Text.Length;
        _filling = false;

        SetHint($"{host} runs {ApiName(api)}; it was added to the sites.", Theme.DimText);
        FollowFolder();
    }

    internal static string ApiName(ApiType type) => type switch
    {
        ApiType.GitHub => "GitHub",
        ApiType.GitLab => "GitLab",
        _ => "Forgejo / Gitea"
    };

    private void SetHint(string text, Color color)
    {
        _hint.Text = text;
        _hint.ForeColor = color;
    }

    /// <summary>Folder still holds what the window put there, or nothing: nothing typed over it.</summary>
    private bool FolderIsAutomatic => _folder.Text == _autoFolder || _folder.Text.Trim().Length == 0;

    private long? SelectedFilterId => (_filter.SelectedItem as FilterItem)?.Id;

    /// <summary>
    /// "Name - repo" in Folder, numbered when another repo has it in the
    /// chosen filter, as long as the field still holds what was put there
    /// automatically (or nothing).
    /// </summary>
    private void FollowFolder()
    {
        if (_filling || !_followName)
        {
            return;
        }

        string suggestion = RepoAddress.SuggestFolder(_name.Text, RepoAddress.LooksLikeAddress(_repository.Text) ? string.Empty : _repository.Text);

        // A full path chosen for this repo is never replaced by a name; the
        // suggestion waits for "Custom folder" to be unticked.
        if (_customFolder.Checked)
        {
            _folderBase = suggestion;
            return;
        }

        if (FolderIsAutomatic)
        {
            _folderBase = suggestion;
            PutFolder();
        }
    }

    /// <summary>
    /// Another filter may hold a repo with the same folder name: then this one
    /// gets the number, here in the field and, on Save, on disk as well (the
    /// folder moves to the new filter under the numbered name), so the two
    /// never share a folder. A folder typed by hand is numbered too: the clash
    /// comes from the filter, not from what was typed.
    /// </summary>
    private void FilterChanged()
    {
        if (_filling || _customFolder.Checked)
        {
            return;
        }

        if (!FolderIsAutomatic)
        {
            string typed = _folder.Text.Trim();

            if (!DownloadPaths.IsValidFolderPath(typed))
            {
                return;
            }

            _folderBase = DownloadPaths.NormalizeFolder(typed);
        }

        PutFolder();
    }

    /// <summary>The base folder, numbered if needed for the chosen filter, into the field.</summary>
    private void PutFolder()
    {
        string folder = _folderBase.Length == 0 ? string.Empty : _taken.Unique(_folderBase, SelectedFilterId);

        bool filling = _filling;
        _filling = true;
        _folder.Text = folder;
        _filling = filling;
        _autoFolder = folder;
    }

    // ---------- saving ----------

    private void Save(object? sender, EventArgs e)
    {
        string name = _name.Text.Trim();

        if (name.Length == 0)
        {
            Warn("Enter a Name.", _name);
            return;
        }

        if (_site.SelectedItem is not Site site)
        {
            Warn("Choose a Site.", _site);
            return;
        }

        string path = RepoAddress.NormalizePath(_repository.Text);

        if (!RepoAddress.IsValidPath(path, site.Type))
        {
            Warn(site.Type == ApiType.GitLab
                    ? "Enter the project's path, like group/project, or paste its address."
                    : "Enter the repository as owner/repo, like octocat/Hello-World, or paste its address.",
                _repository);
            return;
        }

        string folderText = _folder.Text.Trim();

        if (_customFolder.Checked)
        {
            if (DownloadPaths.CustomFolderProblem(folderText) is { } custom)
            {
                Warn(custom, _folder);
                return;
            }
        }
        else if (!DownloadPaths.IsValidFolderPath(folderText))
        {
            Warn("Enter a Folder name, with \\ or / between subfolders, like Emulators\\Ky. "
                 + "A name cannot contain : * ? \" < > | or end with a dot.", _folder);
            return;
        }

        string folder = DownloadPaths.NormalizeFolder(folderText);
        long? filterId = (_filter.SelectedItem as FilterItem)?.Id;
        string toFolder = DownloadPaths.RepoFolder(new Repo { Folder = folder, FilterId = filterId }, _filters);
        List<Repo> others = RepoStore.List();

        if (DownloadPaths.FolderConflict(toFolder, others, _editing?.Id ?? 0, _filters) is { } conflict)
        {
            Warn(conflict, _folder);
            return;
        }

        if (RepoStore.FindDuplicate(site.Id, path, _editing?.Id ?? 0) is { } duplicate)
        {
            Warn($"This repository is already in the list as \"{duplicate.Name}\".", _repository);
            return;
        }

        // A new Folder or Filter moves the download folder along, so the files
        // downloaded under the old name are still where Git-Sync looks. Done
        // before anything is saved: if the folder cannot move, the window
        // stays open with the old values still in effect. Not when another
        // repo shares the folder — its files would go along without it knowing.
        bool moveFolder = _editing is not null && _startFolder is not null
            && !string.Equals(_startFolder, toFolder, StringComparison.Ordinal)
            && !others.Any(r => r.Id != _editing.Id
                && string.Equals(DownloadPaths.RepoFolder(r, _filters), _startFolder, StringComparison.OrdinalIgnoreCase));

        bool movesFiles = moveFolder && Directory.Exists(_startFolder);

        // A custom folder that already holds other things: with Old on, the
        // first update would move all of them into its Old folder.
        if (_customFolder.Checked && !movesFiles && FolderTransfer.HasContent(toFolder)
            && _keepPrevious.Checked && PreferenceStore.MoveOldVersions()
            && (_editing is null || !string.Equals(_startFolder, toFolder, StringComparison.OrdinalIgnoreCase)))
        {
            DialogResult answer = DarkMessageBox.Show(this,
                $"This folder already has files in it:\n{toFolder}\n\n"
                + "This repository keeps previous versions and \"Move previous versions to a different folder\" is on, "
                + "so every update will move everything in it into an \"Old\" folder inside it. Use it anyway?",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);

            if (answer != DialogResult.Yes)
            {
                _folder.Focus();
                return;
            }
        }

        bool anywhere = _customFolder.Checked || (_editing is not null && DownloadPaths.IsCustomFolder(_editing.Folder));

        // To another drive the files are copied, which can take a while.
        Cursor = Cursors.WaitCursor;
        List<string> otherFolders = [.. others.Where(r => r.Id != _editing?.Id).Select(r => DownloadPaths.RepoFolder(r, _filters))];
        string? problem = moveFolder ? RepoFolderMove.Move(_startFolder!, toFolder, anywhere, otherFolders) : null;
        Cursor = Cursors.Default;

        if (problem is not null)
        {
            Warn(problem, _folder);
            return;
        }

        Repo repo = _editing ?? new Repo();

        bool addressChanged = _editing is null
            || _editing.SiteId != site.Id
            || !string.Equals(_editing.Path, path, StringComparison.OrdinalIgnoreCase);

        repo.Name = name;
        repo.SiteId = site.Id;
        repo.Path = path;
        repo.Folder = folder;
        repo.FilterId = filterId;
        repo.Favorite = _favorite.Checked;
        repo.KeepPrevious = _keepPrevious.Checked;
        repo.KeepVersions = KeepVersions();
        bool prereleaseRuleChanged = _editing is not null && _editing.IgnorePrereleases != _ignorePrereleases.Checked;
        repo.IgnoreOnRefresh = _ignoreOnRefresh.Checked;
        repo.IgnorePrereleases = _ignorePrereleases.Checked;
        repo.FullSource = _fullSource.Checked;
        repo.DownloadReleases = _downloadReleases.Checked;
        repo.ShowSource = _showSource.Checked;

        // Kept as it was while hidden: it counts again once the Files tab's setting is back on.
        repo.IgnoreSource = _ignoreSource.Checked;

        try
        {
            RepoStore.Save(repo);

            if (moveFolder)
            {
                // The saved paths of the files follow the folder.
                var moves = new PathMoves();
                moves.Add(_startFolder!, toFolder);
                RepoStore.SetFiles(repo.Id,
                    moves.Apply(RepoStore.Get(repo.Id)?.CurrentFiles ?? []),
                    moves.Apply(RepoStore.PreviousVersions(repo.Id)));

                // "Emulators" of a former "Emulators\Ky", left empty.
                if (_startBase is not null)
                {
                    RepoFolderMove.RemoveEmptyParents(_startFolder!, _startBase);
                }
            }

            // What was checked and pinned belonged to the old address.
            if (_editing is not null && addressChanged)
            {
                RepoStore.ForgetRemoteState(repo.Id);
            }
        }
        catch (Exception error)
        {
            // Not saved: the folder goes back where the database still says it is.
            if (moveFolder)
            {
                RepoFolderMove.Move(toFolder, _startFolder!, anywhere, otherFolders);
            }

            DarkMessageBox.Show(this, "Could not save the repository.\n" + error.Message,
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        Saved = repo;
        AddressChanged = addressChanged;
        PrereleaseRuleChanged = prereleaseRuleChanged;
        DialogResult = DialogResult.OK;
    }

    private void Warn(string message, Control focus)
    {
        DarkMessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        focus.Focus();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tips.Dispose();
        }

        base.Dispose(disposing);
    }
}
