using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace GitSync;

/// <summary>
/// "Automation" tab: checking every repository by itself on a schedule,
/// what happens to files around a download, and whether Git-Sync looks for
/// a newer version of itself when it opens. Saved as soon as it changes,
/// like the Filters tab; the main window picks the new settings up when
/// Settings closes.
/// </summary>
internal sealed class AutomationTab : UserControl
{
    private const int TopCheck = 6;
    private const int TopInterval = 38;
    private const int Indent = 20;

    private readonly CheckBox _enabled;
    private readonly Label _everyLabel;
    private readonly ComboBox _interval;
    private readonly CheckBox _checkSource;
    private readonly Label _hint;
    private readonly Label _last;
    private readonly Panel _separator;
    private readonly CheckBox _readme;
    private readonly Label _readmeHint;
    private readonly CheckBox _moveOld;
    private readonly Label _moveOldHint;
    private readonly Panel _appSeparator;
    private readonly CheckBox _appUpdates;

    /// <summary>True while the screen fills itself, so it is not taken for user changes.</summary>
    private bool _filling;

    /// <summary>
    /// Whether the "Every" row is shown. Kept here because _interval.Visible
    /// cannot say: it reads false while the tab itself is hidden, and Settings
    /// opens on Filters — the tab was laid out as if the row were hidden, and
    /// with automatic checking on, the row then sat over the text below it.
    /// </summary>
    private bool _intervalShown;

    internal AutomationTab()
    {
        Dock = DockStyle.Fill;

        _enabled = new CheckBox
        {
            Text = "Check new updates automatically",
            AutoSize = true,
            Location = new Point(0, TopCheck),
            TabIndex = 0
        };
        _enabled.CheckedChanged += (_, _) => AutoCheckToggled();
        Controls.Add(_enabled);

        _everyLabel = DarkControls.CreateLabel("Every", Indent, TopInterval + 4);
        Controls.Add(_everyLabel);

        _interval = DarkControls.CreateList(1);
        _interval.Items.AddRange([.. AutoCheck.Intervals.Select(i => i.Text)]);
        _interval.SelectedIndexChanged += (_, _) =>
        {
            if (!_filling && _interval.SelectedIndex >= 0)
            {
                AutoCheck.SetMinutes(AutoCheck.Intervals[_interval.SelectedIndex].Minutes);
                ShowLastCheck();
            }
        };
        Controls.Add(_interval);

        // The drop down gets its real height only with its window, made when
        // the tab is first shown — 1 px more than when the tab was laid out
        // hidden, and what is placed under it followed the old height.
        _interval.SizeChanged += (_, _) => Arrange();

        // With the period, and like it shown only while checking by itself:
        // off, a check stays what it always was, the releases only.
        _checkSource = new CheckBox
        {
            Text = "Also check the source code",
            AutoSize = true,
            TabIndex = 2
        };
        _checkSource.CheckedChanged += (_, _) =>
        {
            if (!_filling)
            {
                AutoCheck.SetCheckSource(_checkSource.Checked);
            }
        };
        Controls.Add(_checkSource);

        _hint = new Label
        {
            AutoSize = false,
            ForeColor = Theme.DimText,
            Text = "Without a GitHub token, GitHub allows 60 requests per hour: a long list checked "
                 + "every 30 minutes can run out. A token in the Sites tab raises that to 5,000."
        };
        Controls.Add(_hint);

        _last = new Label { AutoSize = false, ForeColor = Theme.DimText };
        Controls.Add(_last);

        _separator = new Panel { BackColor = Theme.Separator, Height = 1 };
        Controls.Add(_separator);

        _readme = new CheckBox
        {
            Text = "Download README.md",
            AutoSize = true,
            TabIndex = 3
        };
        _readme.CheckedChanged += (_, _) =>
        {
            if (!_filling)
            {
                PreferenceStore.SetDownloadReadme(_readme.Checked);
            }
        };
        Controls.Add(_readme);

        _readmeHint = new Label
        {
            AutoSize = false,
            ForeColor = Theme.DimText,
            Text = "Saves the repository's README.md beside the files of each download or update, "
                 + "replacing the previous one. When off, a README.md already there is left as it is."
        };
        Controls.Add(_readmeHint);

        _moveOld = new CheckBox
        {
            Text = "Move previous versions to a different folder",
            AutoSize = true,
            TabIndex = 4
        };
        _moveOld.CheckedChanged += (_, _) =>
        {
            if (!_filling)
            {
                PreferenceStore.SetMoveOldVersions(_moveOld.Checked);
            }
        };
        Controls.Add(_moveOld);

        _moveOldHint = new Label
        {
            AutoSize = false,
            ForeColor = Theme.DimText,
            Text = "For repositories that keep previous versions: each download or update first moves "
                 + "everything in the repository's folder into an \"Old\" folder inside it, README.md "
                 + "aside, so only the new version's files stay in the folder itself."
        };
        Controls.Add(_moveOldHint);

        // About Git-Sync itself rather than the repositories: set apart by a line.
        _appSeparator = new Panel { BackColor = Theme.Separator, Height = 1 };
        Controls.Add(_appSeparator);

        _appUpdates = new CheckBox
        {
            Text = "Check for updates on launch",
            AutoSize = true,
            TabIndex = 5
        };
        _appUpdates.CheckedChanged += (_, _) =>
        {
            if (!_filling)
            {
                AppUpdate.SetEnabled(_appUpdates.Checked);
            }
        };
        Controls.Add(_appUpdates);

        Fill();
    }

    /// <summary>Laid out from the real size (see FiltersTab: Anchor computes from the wrong width here).</summary>
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        Arrange();
    }

    /// <summary>
    /// Top to bottom. The "Every" row takes room only while automatic checking
    /// is on: off, what follows moves up into its place.
    /// </summary>
    private void Arrange()
    {
        int width = ClientSize.Width;

        if (width <= 100)
        {
            return;
        }

        _interval.SetBounds(_everyLabel.Right + 8, TopInterval, 180, _interval.Height);
        _checkSource.Location = new Point(Indent, _interval.Bottom + 12);
        int hintTop = _intervalShown ? _checkSource.Bottom + 20 : _enabled.Bottom + 14;

        // Heights measured from the text at this width, so a wrapped line never
        // runs into what follows it.
        _hint.SetBounds(0, hintTop, width, TextHeight(_hint, width));
        _last.SetBounds(0, _hint.Bottom + 14, width, 2 * _last.Font.Height + 4);

        _separator.SetBounds(0, _last.Bottom + 14, width, 1);
        _readme.Location = new Point(0, _separator.Bottom + 16);
        _readmeHint.SetBounds(Indent, _readme.Bottom + 6, width - Indent, TextHeight(_readmeHint, width - Indent));
        _moveOld.Location = new Point(0, _readmeHint.Bottom + 16);
        _moveOldHint.SetBounds(Indent, _moveOld.Bottom + 6, width - Indent, TextHeight(_moveOldHint, width - Indent));

        _appSeparator.SetBounds(0, _moveOldHint.Bottom + 14, width, 1);
        _appUpdates.Location = new Point(0, _appSeparator.Bottom + 16);
    }

    private static int TextHeight(Label label, int width) =>
        TextRenderer.MeasureText(label.Text, label.Font, new Size(width, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height + 4;

    private void Fill()
    {
        AutoCheckSettings settings = AutoCheck.Load();

        _filling = true;
        _enabled.Checked = settings.Enabled;
        _interval.SelectedIndex = Array.FindIndex(AutoCheck.Intervals, i => i.Minutes == settings.Minutes);
        _checkSource.Checked = settings.CheckSource;
        _readme.Checked = PreferenceStore.DownloadReadme();
        _moveOld.Checked = PreferenceStore.MoveOldVersions();
        _appUpdates.Checked = AppUpdate.Enabled();
        _filling = false;

        ShowInterval(settings.Enabled);
        ShowLastCheck();
    }

    private void AutoCheckToggled()
    {
        if (_filling)
        {
            return;
        }

        AutoCheck.SetEnabled(_enabled.Checked);

        // The period is saved too, so the main window reads a complete setting
        // even if the drop down was never touched.
        AutoCheck.SetMinutes(AutoCheck.Intervals[Math.Max(0, _interval.SelectedIndex)].Minutes);

        ShowInterval(_enabled.Checked);
        ShowLastCheck();
    }

    /// <summary>The period only appears while automatic checking is on.</summary>
    private void ShowInterval(bool show)
    {
        _intervalShown = show;
        _everyLabel.Visible = show;
        _interval.Visible = show;
        _checkSource.Visible = show;
        Arrange();
    }

    private void ShowLastCheck()
    {
        AutoCheckSettings settings = AutoCheck.Load();

        string last = settings.LastFullCheck is { } when
            ? when.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : "never";

        string text = $"All repositories last checked: {last}.";

        if (settings.Enabled)
        {
            DateTimeOffset next = AutoCheck.NextCheck(settings.LastFullCheck, settings.Minutes, DateTimeOffset.Now);
            text += next <= DateTimeOffset.Now
                ? "\nNext automatic check: as soon as Settings closes."
                : $"\nNext automatic check: {next.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}.";
        }

        _last.Text = text;
    }
}
