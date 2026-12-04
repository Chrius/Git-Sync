using System.Drawing;
using System.Windows.Forms;

namespace GitSync;

/// <summary>
/// "Files" tab: what a download brings and where it goes.
/// - Names of files to hide (see <see cref="FileFilters"/>), one pattern per
///   line in one box: quick to type several, and to paste a list into.
/// - "Download releases": the release files, for every repository.
/// - "Show source code with releases": a release's own source archives.
/// - "Download the full source code with Git": each repository cloned into a
///   Source folder of its own and kept up to date (see <see cref="SourceSync"/>).
/// - Where downloads go (<see cref="DownloadFolderSection"/>, moved here from Data).
/// Saved as it changes, like the other tabs; the next download uses it.
/// </summary>
internal sealed class FilesTab : UserControl
{
    private const int BoxTop = 28;
    /// <summary>About five patterns in view; it scrolls for more.</summary>
    private const int BoxHeight = 90;
    private const int Indent = 20;

    private readonly Panel _frame;
    private readonly TextBox _patterns;
    private readonly Label _hint;
    private readonly Panel _separator;
    private readonly CheckBox _releases;
    private readonly Label _releasesHint;
    private readonly CheckBox _showSource;
    private readonly Label _sourceHint;
    private readonly CheckBox _fullSource;
    private readonly Label _fullSourceHint;
    private readonly Panel _folderSeparator;

    /// <summary>True while a checkbox is set by code, so it is not taken for a click.</summary>
    private bool _filling;

    /// <summary>Where downloads go; Settings watches it, as it moves every download.</summary>
    internal DownloadFolderSection Folder { get; }

    /// <param name="downloadsRunning">Whether the main window is downloading: the download folder cannot change meanwhile.</param>
    internal FilesTab(Func<bool> downloadsRunning)
    {
        // Held until everything exists: adding the first label lays the tab
        // out, and OnLayout reached the box before it was made (a crash on
        // opening Settings).
        SuspendLayout();
        Dock = DockStyle.Fill;

        Controls.Add(DarkControls.CreateLabel("Ignored files", 0, 6));

        _frame = new Panel { BackColor = Theme.Field, Padding = new Padding(6, 4, 2, 4) };

        _patterns = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            AcceptsReturn = true,
            WordWrap = false,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Field,
            ForeColor = Theme.Text,
            TabIndex = 0,

            // Saved with \n; the box needs \r\n to break lines.
            Text = PreferenceStore.IgnoredFiles().Replace("\n", "\r\n", StringComparison.Ordinal)
        };
        _patterns.TextChanged += (_, _) => PreferenceStore.SetIgnoredFiles(_patterns.Text);
        DarkControls.UseDarkScrollbars(_patterns);

        _frame.Controls.Add(_patterns);
        Controls.Add(_frame);

        // Shorter than it was: the tab now also holds the source code and the
        // download folder, and the window should not grow more than needed.
        _hint = Hint("One pattern per line: * is any text and ? any one character, matched against the whole "
                   + "file name in any case (*.tar.gz, *-linux-*). Matching files are hidden in the download "
                   + "windows until \"Show All Files\".");

        _separator = Separator();

        // On unless unticked, in a new database and an old one alike (PreferenceStore).
        _releases = new CheckBox
        {
            Text = "Download releases",
            AutoSize = true,
            TabIndex = 1,
            Checked = PreferenceStore.DownloadReleases()
        };
        _releases.CheckedChanged += (_, _) => PreferenceStore.SetDownloadReleases(_releases.Checked);
        Controls.Add(_releases);

        _releasesHint = Hint("Downloads the files of each repository's releases with Download / Update and Update All. "
                           + "When off, only the repositories with it ticked in their Edit window get them; "
                           + "Refresh still checks for new releases.");

        _showSource = new CheckBox
        {
            Text = "Show source code with releases",
            AutoSize = true,
            TabIndex = 2,
            Checked = PreferenceStore.ShowSource()
        };
        _showSource.CheckedChanged += (_, _) => PreferenceStore.SetShowSource(_showSource.Checked);
        Controls.Add(_showSource);

        _sourceHint = Hint("Lists the Source code (zip) and Source code (tar.gz) of each release with its "
                         + "other files, so they can be downloaded too. When off, a release's source code is "
                         + "not offered; a repository that downloads its full source code with Git gets that instead.");

        _fullSource = new CheckBox
        {
            Text = "Download the full source code with Git",
            AutoSize = true,
            TabIndex = 3,
            Checked = PreferenceStore.FullSource()
        };
        _fullSource.CheckedChanged += (_, _) => FullSourceToggled();
        Controls.Add(_fullSource);

        _fullSourceHint = Hint("Clones every repository with Git into a Source folder inside its own folder, and "
                             + "updates it with Download / Update and Update All instead of downloading it again; "
                             + "Refresh checks for new commits. A repository can also have it alone, in its Edit "
                             + "window. Needs Git (git-scm.com).");

        _folderSeparator = Separator();

        Folder = new DownloadFolderSection(downloadsRunning, firstTabIndex: 4);
        Controls.Add(Folder);

        ResumeLayout(performLayout: true);
    }

    private Label Hint(string text)
    {
        var label = new Label { AutoSize = false, ForeColor = Theme.DimText, Text = text };
        Controls.Add(label);
        return label;
    }

    private Panel Separator()
    {
        var line = new Panel { BackColor = Theme.Separator, Height = 1 };
        Controls.Add(line);
        return line;
    }

    /// <summary>
    /// Ticked on a computer without Git, it would only fail at every Refresh:
    /// refused at once, with where to get Git.
    /// </summary>
    private void FullSourceToggled()
    {
        if (_filling)
        {
            return;
        }

        if (_fullSource.Checked && SourceSync.FindGit() is null)
        {
            DarkMessageBox.Show(this, SourceSync.NoGitToTick, "Settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _filling = true;
            _fullSource.Checked = false;
            _filling = false;
            return;
        }

        PreferenceStore.SetFullSource(_fullSource.Checked);
    }

    /// <summary>
    /// Top to bottom, with each text's height measured at the tab's width
    /// (as in the Automation tab), so a wrapped line never runs into what follows it.
    /// </summary>
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);

        int width = ClientSize.Width;

        if (width <= 100)
        {
            return;
        }

        _frame.SetBounds(0, BoxTop, width, BoxHeight);
        _hint.SetBounds(0, _frame.Bottom + 10, width, TextHeight(_hint, width));
        _separator.SetBounds(0, _hint.Bottom + 14, width, 1);
        _releases.Location = new Point(0, _separator.Bottom + 16);
        _releasesHint.SetBounds(Indent, _releases.Bottom + 6, width - Indent, TextHeight(_releasesHint, width - Indent));
        _showSource.Location = new Point(0, _releasesHint.Bottom + 16);
        _sourceHint.SetBounds(Indent, _showSource.Bottom + 6, width - Indent, TextHeight(_sourceHint, width - Indent));
        _fullSource.Location = new Point(0, _sourceHint.Bottom + 16);
        _fullSourceHint.SetBounds(Indent, _fullSource.Bottom + 6, width - Indent, TextHeight(_fullSourceHint, width - Indent));
        _folderSeparator.SetBounds(0, _fullSourceHint.Bottom + 14, width, 1);
        Folder.SetBounds(0, _folderSeparator.Bottom + 16, width, Folder.HeightFor(width));
    }

    private static int TextHeight(Label label, int width) =>
        TextRenderer.MeasureText(label.Text, label.Font, new Size(Math.Max(1, width), int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height + 4;
}
