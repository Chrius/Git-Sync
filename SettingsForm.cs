using System.Drawing;
using System.Windows.Forms;

namespace GitSync;

/// <summary>
/// Settings window.
///
/// Tabs are built by <see cref="AddTab"/>: a new tab is a content class and one
/// line in the constructor.
/// </summary>
internal sealed class SettingsForm : Form
{
    private readonly TabControl _tabs;
    private readonly FiltersTab _filtersTab;
    private readonly SitesTab _sitesTab;
    private readonly DataTab _dataTab;
    private readonly FilesTab _filesTab;

    /// <summary>Repositories added by imports while the window was open; the main window checks them.</summary>
    internal List<long> ImportedRepoIds { get; } = [];

    /// <param name="downloadsRunning">Whether the main window is downloading: the download folder cannot change meanwhile.</param>
    internal SettingsForm(Func<bool> downloadsRunning)
    {
        Text = "Settings";
        ShowIcon = false;
        // Sized for the fullest tab: Files, with a custom download folder
        // chosen (its button, its path) and the line said after a change.
        // It took the download folder from Data and gained the source code,
        // and at the old height that line ran past the bottom; "Download
        // releases" made it 50 taller again (and the patterns box 30 shorter):
        // 670 still fits a screen 768 high with the title bar.
        ClientSize = new Size(600, 670);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9F);

        _tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Padding = new Point(12, 6)
        };

        _filtersTab = new FiltersTab(downloadsRunning);
        _sitesTab = new SitesTab();

        _dataTab = new DataTab();
        _filesTab = new FilesTab(downloadsRunning);

        // One thing at a time: moving the downloads elsewhere while an import
        // or a file check runs would change what those are looking at.
        _dataTab.BusyChanged += () => _filesTab.Folder.SetBlocked(_dataTab.Busy);
        _filesTab.Folder.BusyChanged += () => _dataTab.SetBlocked(_filesTab.Folder.Busy);

        // An import can add folders and self-hosted servers, which the other tabs already loaded.
        _dataTab.Imported += result =>
        {
            ImportedRepoIds.AddRange(result.AddedRepoIds);
            _filtersTab.ReloadFolders();
            _sitesTab.ReloadSites();
        };

        AddTab("Filters", _filtersTab);
        AddTab("Sites", _sitesTab);
        AddTab("Automation", new AutomationTab());
        AddTab("Data", _dataTab);
        AddTab("Files", _filesTab);

        Controls.Add(_tabs);
    }

    /// <summary>
    /// Stays open while an import runs: closed halfway, the main window would
    /// reload with part of the list and never check the rest. Every way of
    /// closing is refused, not only UserClosing — a WM_CLOSE that does not come
    /// from the X button arrives as TaskManagerClosing, and that is how the
    /// window got closed mid-import in testing. Only a Windows shutdown goes through.
    /// </summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        string? busy = _dataTab.Busy ? _dataTab.BusyWith
            : _filesTab.Folder.Busy ? DownloadFolderSection.BusyWith
            : null;

        if (busy is not null && e.CloseReason != CloseReason.WindowsShutDown)
        {
            e.Cancel = true;
            DarkMessageBox.Show(this, $"{busy} is still running. Settings can be closed when it is done.",
                "Settings", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        base.OnFormClosing(e);
    }

    private void AddTab(string title, Control content)
    {
        var page = new TabPage(title) { Padding = new Padding(12) };
        page.Controls.Add(content);
        _tabs.TabPages.Add(page);
    }
}
