using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GitSync;

/// <summary>
/// One line of the repo list: name and path on the left, the Latest / Current
/// / Selected columns on the right, and the Update or Download button.
///
/// Text is drawn with TextRenderer instead of Labels: an AutoSize Label keeps
/// a few pixels of padding around its text, which breaks the alignment of the
/// columns from one row to the next.
/// </summary>
internal sealed class RepoRow : Control
{
    private static readonly Font NameFont = new("Segoe UI Semibold", 12f);
    private static readonly Font SmallFont = new("Segoe UI", 9f);
    private static readonly Font PillFont = new("Segoe UI", 6.75f, FontStyle.Bold);

    private const TextFormatFlags LineFlags =
        TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPrefix |
        TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;

    private const string PillText = "SOURCE";

    private readonly FlatButton _action;
    private readonly ToolTip _tips;
    private readonly List<(Rectangle Area, string Text)> _tipAreas = [];
    private string _shownTip = string.Empty;
    private bool _hover;
    private bool _showSelected;
    private DownloadProgress? _progress;

    /// <summary>Height of a row before scaling for the screen; the list lays its lines out with it.</summary>
    internal const int BaseHeight = 62;

    internal Repo Repo { get; private set; }

    /// <summary>The download progress shown, or null.</summary>
    internal DownloadProgress? Progress => _progress;

    internal event EventHandler? ActionClicked;
    internal event EventHandler? EditRequested;

    /// <summary>Screen point of a right click.</summary>
    internal event EventHandler<Point>? MenuRequested;

    private int Scaled(int value) => LogicalToDeviceUnits(value);
    private int PadLeft => Scaled(16);
    private int PadRight => Scaled(14);
    private int ButtonWidth => Scaled(96);
    private int ButtonHeight => Scaled(30);
    private int ColumnWidth => Scaled(150);
    private int ColumnGap => Scaled(14);

    internal RepoRow(Repo repo, ToolTip tips)
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

        Repo = repo;
        _tips = tips;

        // The button comes before the height: setting Height lays the row
        // out, and the layout positions the button.
        _action = FlatButton.Accent("Update");
        _action.Size = new Size(ButtonWidth, ButtonHeight);
        _action.Click += (_, _) => ActionClicked?.Invoke(this, EventArgs.Empty);

        // Moving onto the button leaves the row as far as Windows is concerned;
        // without this the row's highlight would blink off under the button.
        // Leaving the button tells the row nothing either: without the second
        // handler, a row left by way of its button stayed lit.
        _action.MouseEnter += (_, _) => SetHover(true);
        _action.MouseLeave += (_, _) => SetHover(UnderPointer());

        Controls.Add(_action);

        Height = Scaled(BaseHeight);
        BackColor = Theme.Background;
        UpdateAction();
    }

    /// <summary>
    /// Whether the Selected column is drawn. The list decides it for all rows
    /// at once, so the columns line up from one row to the next.
    /// </summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool ShowSelectedColumn
    {
        get => _showSelected;
        set
        {
            if (_showSelected != value)
            {
                _showSelected = value;
                Invalidate();
            }
        }
    }

    internal void SetRepo(Repo repo)
    {
        Repo = repo;
        UpdateAction();
        Invalidate();
    }

    /// <summary>
    /// Shows another repo in this row: the list reuses its few rows as it
    /// scrolls. The tooltip areas belong to the repo drawn before, so they go.
    /// </summary>
    internal void Bind(Repo repo, DownloadProgress? progress)
    {
        Repo = repo;
        _progress = progress;

        // The row paints its own text; this is what screen readers (and the
        // UI tests) read from the window.
        Text = repo.Name;

        _tipAreas.Clear();
        ShowTip(string.Empty);
        UpdateAction();
        Invalidate();
    }

    /// <summary>
    /// Lights the row up when the pointer is over it. Scrolling moves rows
    /// under a pointer that stands still, and Windows only reports entering
    /// and leaving when the pointer itself moves.
    /// </summary>
    /// <param name="underPointer">The window under the pointer: another window may cover the list.</param>
    internal void SyncHover(IntPtr underPointer) =>
        SetHover(Visible && IsHandleCreated
            && (underPointer == Handle || (_action.IsHandleCreated && underPointer == _action.Handle)));

    /// <summary>Download progress, or null when idle.</summary>
    internal void SetProgress(DownloadProgress? progress)
    {
        _progress = progress;
        UpdateAction();
    }

    private void UpdateAction()
    {
        if (_progress is { } progress)
        {
            _action.Visible = true;
            _action.Enabled = false;
            _action.Progress = progress.Fraction ?? 0;
            _action.Text = progress.Fraction is { } fraction && fraction > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{(int)(fraction * 100)}%")
                : progress.Bytes > 0
                    ? FileChecklist.FormatSize(progress.Bytes)
                    : progress.Source ? "Git…" : "Starting…";
            return;
        }

        RepoStatus status = VersionState.StatusOf(Repo);
        bool releaseDue = SourceSync.ReleaseDue(Repo, Settings);

        // The source code brought with Git comes through this button too, as
        // the user asked (Refresh only finds out): Download for a first clone,
        // Update for one behind the site.
        bool sourceOnly = !releaseDue && SourceSync.Pending(Repo, FullSourceForAll);

        _action.Progress = null;
        _action.Enabled = true;
        // Files deleted from the disk: Download, as for a version never
        // downloaded — there is nothing to update — and the tip says why.
        _action.Text = releaseDue
            ? status is RepoStatus.Download or RepoStatus.Redownload ? "Download" : "Update"
            : Repo.Source is null ? "Download" : "Update";
        _action.Visible = releaseDue || sourceOnly;
        _tips.SetToolTip(_action, releaseDue
            ? status == RepoStatus.Redownload && Repo.Current is { } gone
                ? VersionState.Target(Repo) is { } target && !VersionState.SameVersion(target, gone)
                    ? $"The files of {gone.DisplayTag} are no longer on disk: downloads {target.DisplayTag}."
                    : $"The files of {gone.DisplayTag} are no longer on disk: downloads them again."
                : null
            : !sourceOnly ? null
            : Repo.Source is null ? "Downloads the full source code with Git."
            : "Updates the full source code with Git: the site has new commits.");
    }

    // ---------- layout ----------

    private int ButtonLeft => Width - PadRight - ButtonWidth;

    private int ColumnCount => _showSelected ? 3 : 2;

    /// <summary>Columns sit right before the button; the left text gets whatever remains.</summary>
    private int ColumnLeft(int index)
    {
        int total = (ColumnCount * ColumnWidth) + ((ColumnCount - 1) * ColumnGap);
        int first = ButtonLeft - ColumnGap - total;
        return first + (index * (ColumnWidth + ColumnGap));
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        _action.SetBounds(ButtonLeft, (Height - ButtonHeight) / 2, ButtonWidth, ButtonHeight);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        PerformLayout();
    }

    // ---------- painting ----------

    private static int LineHeight(Font font) =>
        TextRenderer.MeasureText("Ag", font, Size.Empty, LineFlags).Height;

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(_hover ? Theme.Hover : Theme.Background);

        using (var separator = new Pen(Theme.Separator))
        {
            g.DrawLine(separator, 0, Height - 1, Width, Height - 1);
        }

        _tipAreas.Clear();

        int nameHeight = LineHeight(NameFont);
        int smallHeight = LineHeight(SmallFont);

        // ----- left: name and its star, path and its X -----

        int left = PadLeft;
        int leftWidth = Math.Max(0, ColumnLeft(0) - ColumnGap - left);
        int top = (Height - (nameHeight + Scaled(3) + smallHeight)) / 2;

        // A favorite (Edit) has a star after its name, as the X follows the
        // path: the name, not the repository's own, as the user asked. Room
        // is kept for it when a long name is cut short.
        int starSize = Scaled(StarSize);
        int nameWidth = DrawLine(g, Repo.Name, NameFont, Theme.Text,
            new Rectangle(left, top, Repo.Favorite ? Math.Max(0, leftWidth - starSize - Scaled(8)) : leftWidth, nameHeight));

        if (Repo.Favorite)
        {
            // In the middle of the line: measured, that is the middle of the capitals too.
            var star = new Rectangle(left + nameWidth + Scaled(6), top + ((nameHeight - starSize) / 2), starSize, starSize);
            DrawStar(g, star);
            _tipAreas.Add((Rectangle.Inflate(star, Scaled(4), Scaled(4)), "Favorite"));
        }

        int pathTop = top + nameHeight + Scaled(3);
        int markSize = Scaled(9);
        int pathWidth = DrawLine(g, Repo.Path, SmallFont, Theme.DimText,
            new Rectangle(left, pathTop, Math.Max(0, leftWidth - markSize - Scaled(8)), smallHeight));

        // Red: the last check got no answer. Grey: not everything is synced —
        // its releases ignored on refresh, its source code ignored, or files left out of
        // the clone (see RowMark for which wins).
        MarkKind kind = RowMark.Of(Repo, FullSourceForAll);

        if (kind != MarkKind.None)
        {
            var mark = new Rectangle(
                left + pathWidth + Scaled(7), pathTop + ((smallHeight - markSize) / 2) + 1, markSize, markSize);

            DrawMark(g, mark, kind == MarkKind.LeftOut ? Theme.DimText : Theme.Error);
            _tipAreas.Add((Rectangle.Inflate(mark, Scaled(5), Scaled(5)), RowMark.Tip(Repo, FullSourceForAll)));
        }

        // ----- right: version columns -----

        int columnsTop = (Height - ((2 * smallHeight) + Scaled(4))) / 2;

        RepoStatus status = VersionState.StatusOf(Repo);
        // A repo that has never answered has no known Latest: "No releases" would be a guess.
        string latestEmpty = status == RepoStatus.NeverChecked ? "Not checked"
            : Repo.Error.Length > 0 ? "—"
            : Repo.IgnorePrereleases ? "No stable release"
            : "No releases";

        DrawColumn(g, 0, "Latest", Repo.Latest, latestEmpty, columnsTop, smallHeight);
        // No release downloaded, but the full source code is there: the
        // commit of the clone, with the SOURCE tag, as the user asked.
        if (Repo.Current is null && Repo.Source is { } source && (FullSourceForAll || Repo.FullSource))
        {
            string at = source.Branch.Length > 0 ? $"{source.Branch} @ {source.Short}" : source.Short;
            DrawColumn(g, 1, "Current", source.ToVersion(), "—", columnsTop, smallHeight,
                $"Full source code, synced with Git: {at}. No release files are downloaded.");
        }
        else
        {
            DrawColumn(g, 1, "Current", Repo.Current, "—", columnsTop, smallHeight);
        }

        // The column's space is kept on every row so the columns line up, but
        // only a pinned row says "Selected": on the others the label is noise.
        if (_showSelected && Repo.Selected is not null)
        {
            DrawColumn(g, 2, "Selected", Repo.Selected, string.Empty, columnsTop, smallHeight);
        }
    }

    /// <summary>
    /// Draws one line clipped to the rectangle, with "…" when it does not fit
    /// (and then a tooltip with the whole text). Returns the width used.
    /// </summary>
    private int DrawLine(Graphics g, string text, Font font, Color color, Rectangle area)
    {
        if (area.Width <= 0 || text.Length == 0)
        {
            return 0;
        }

        int width = TextRenderer.MeasureText(g, text, font, Size.Empty, LineFlags).Width;

        if (width <= area.Width)
        {
            TextRenderer.DrawText(g, text, font, area.Location, color, LineFlags);
            return width;
        }

        TextRenderer.DrawText(g, text, font, area, color, LineFlags | TextFormatFlags.EndEllipsis);
        _tipAreas.Add((area, text));
        return area.Width;
    }

    /// <summary>"Latest  2026-11-10" in dim text, then the tag with the SOURCE pill when it is source code.</summary>
    /// <param name="pillTip">What the pill's tooltip says, when not the usual for its kind.</param>
    private void DrawColumn(Graphics g, int index, string label, VersionRef? version, string empty, int top, int lineHeight,
        string? pillTip = null)
    {
        int x = ColumnLeft(index);
        int width = ColumnWidth;

        string head = version?.Date is { } date
            ? $"{label}  {date.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
            : label;

        DrawLine(g, head, SmallFont, Theme.DimText, new Rectangle(x, top, width, lineHeight));

        int valueTop = top + lineHeight + Scaled(4);

        if (version is null)
        {
            DrawLine(g, empty, SmallFont, Theme.DimText, new Rectangle(x, valueTop, width, lineHeight));
            return;
        }

        Size pill = version.IsSource ? PillSize(g) : Size.Empty;
        int pillGap = Scaled(6);
        int tagSpace = version.IsSource ? width - pill.Width - pillGap : width;

        int tagWidth = DrawLine(g, version.DisplayTag, SmallFont, Theme.Text, new Rectangle(x, valueTop, tagSpace, lineHeight));

        if (version.IsSource)
        {
            var area = new Rectangle(x + tagWidth + pillGap, valueTop + ((lineHeight - pill.Height) / 2) + 1, pill.Width, pill.Height);
            DrawPill(g, area);
            _tipAreas.Add((area, pillTip ?? (version.Kind == VersionKind.Commit
                ? "Source code of the newest commit: this repository has no releases."
                : "Source code of this release, not files uploaded to it.")));
        }
    }

    private Size PillSize(Graphics g)
    {
        Size text = TextRenderer.MeasureText(g, PillText, PillFont, Size.Empty, LineFlags);
        return new Size(text.Width + Scaled(8), Scaled(14));
    }

    /// <summary>Amber "SOURCE" tag: says the version is source code, not release files.</summary>
    private static void DrawPill(Graphics g, Rectangle area)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;

        using (GraphicsPath shape = DarkControls.RoundedRectangle(
            new RectangleF(area.X, area.Y, area.Width - 1, area.Height - 1), 3))
        using (var fill = new SolidBrush(Theme.AmberFill))
        using (var border = new Pen(Theme.Amber))
        {
            g.FillPath(fill, shape);
            g.DrawPath(border, shape);
        }

        TextRenderer.DrawText(g, PillText, PillFont, area, Theme.Amber,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        g.SmoothingMode = SmoothingMode.None;
    }

    /// <summary>
    /// Whether the Files tab's "Download the full source code with Git" is on:
    /// set by the main window, which reads it when the list loads, rather
    /// than every row asking the database at every paint.
    /// </summary>
    internal static bool FullSourceForAll { get; set; }

    /// <summary>The Files tab's "Show source code with releases", read with <see cref="FullSourceForAll"/>.</summary>
    internal static bool ShowSourceWithReleases { get; set; }

    /// <summary>The Files tab's "Download releases", read with <see cref="FullSourceForAll"/>.</summary>
    internal static bool DownloadReleasesForAll { get; set; } = true;

    /// <summary>The three together, as the download rules take them (<see cref="SourceSync"/>).</summary>
    internal static DownloadSettings Settings => new(DownloadReleasesForAll, ShowSourceWithReleases, FullSourceForAll);

    /// <summary>The last source code sync failed, and the repo still downloads its source.</summary>
    internal static bool SourceFailed(Repo repo) => RowMark.SourceFailed(repo, FullSourceForAll);

    /// <summary>Side of the Favorite star, a little over the X's 9 to go with the larger name.</summary>
    private const int StarSize = 13;

    /// <summary>A five-pointed star, filled, its top point up.</summary>
    private static void DrawStar(Graphics g, Rectangle area)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float outer = area.Width / 2f;
        float inner = outer * 0.45f;
        // Its points reach R above the middle and 0.81 R below: lowered by half the difference, it fills the area evenly.
        var center = new PointF(area.Left + outer, area.Top + (area.Height / 2f) + (outer * 0.095f));
        var points = new PointF[10];

        for (int i = 0; i < points.Length; i++)
        {
            double angle = (-Math.PI / 2) + (i * Math.PI / 5);
            float radius = i % 2 == 0 ? outer : inner;
            points[i] = new PointF(center.X + (radius * (float)Math.Cos(angle)), center.Y + (radius * (float)Math.Sin(angle)));
        }

        using (var fill = new SolidBrush(Theme.Star))
        {
            g.FillPolygon(fill, points);
        }

        g.SmoothingMode = SmoothingMode.None;
    }

    /// <summary>The X after the path: red when the last check got no answer, grey when ignored on refresh.</summary>
    private static void DrawMark(Graphics g, Rectangle area, Color color)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;

        using var pen = new Pen(color, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(pen, area.Left, area.Top, area.Right, area.Bottom);
        g.DrawLine(pen, area.Right, area.Top, area.Left, area.Bottom);

        g.SmoothingMode = SmoothingMode.None;
    }

    // ---------- mouse ----------

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    /// <summary>Lit up: the list puts out every other row (see <see cref="RepoList"/>).</summary>
    internal event EventHandler? HoverStarted;

    /// <summary>
    /// Whether the pointer is over this row or its button — asked of Windows,
    /// not worked out from the row's rectangle: the right-click menu opens on
    /// top of the row, so the pointer is "inside" while it is really over the
    /// menu, and rows stayed lit, several at once, after every menu.
    /// </summary>
    private bool UnderPointer()
    {
        if (!Visible || !IsHandleCreated)
        {
            return false;
        }

        IntPtr under = WindowFromPoint(Cursor.Position);
        return under == Handle || (_action.IsHandleCreated && under == _action.Handle);
    }

    internal void PutOut() => SetHover(false);

    private void SetHover(bool hover)
    {
        if (_hover != hover)
        {
            _hover = hover;
            Invalidate();

            if (hover)
            {
                HoverStarted?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        SetHover(true);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);

        // Still lit when the pointer only moved onto the button; not when it
        // went to the right-click menu that opened over the row.
        SetHover(UnderPointer());
        ShowTip(string.Empty);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        string tip = _tipAreas.FirstOrDefault(a => a.Area.Contains(e.Location)).Text ?? string.Empty;
        ShowTip(tip);
    }

    private void ShowTip(string text)
    {
        if (text != _shownTip)
        {
            _shownTip = text;
            _tips.SetToolTip(this, text.Length > 0 ? text : null);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);

        if (e.Button == MouseButtons.Right)
        {
            MenuRequested?.Invoke(this, PointToScreen(e.Location));
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);

        if (e.Button == MouseButtons.Left)
        {
            EditRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}
