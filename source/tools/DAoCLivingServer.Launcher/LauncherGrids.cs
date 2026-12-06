namespace DAoCLivingServer.Launcher;

/// <summary>
/// #1115 (rc.6): the launcher's grids had fixed column widths narrower than their headings (Active RvR, Battlegrounds), an
/// Exchange item column squeezed to ~114 px in a window, and a roster sort arrow with no room to show. A column's minimum is
/// now its heading's measured width, plus the sort arrow's room on a sortable column and the cell's padding.
/// </summary>
internal static class GridHeaderWidth
{
    /// <summary>Room for the sort arrow on a sortable column (96 DPI): the arrow and its margins.</summary>
    public const int SortGlyphRoom = 18;

    /// <summary>The header cell's own margins and border beyond its style's padding (96 DPI).</summary>
    public const int HeaderMargin = 8;

    /// <summary>The measured width of <paramref name="column"/>'s heading, with the sort arrow's room when it sorts.</summary>
    public static int Of(DataGridView grid, DataGridViewColumn column)
    {
        DataGridViewCellStyle style = column.HeaderCell.Style;
        Font font = style.Font ?? grid.ColumnHeadersDefaultCellStyle.Font ?? grid.Font;
        Padding padding = style.Padding != Padding.Empty ? style.Padding : grid.ColumnHeadersDefaultCellStyle.Padding;
        double scale = UiScale.Factor(grid);
        int text = TextRenderer.MeasureText(column.HeaderText ?? string.Empty, font, Size.Empty,
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
        int glyph = column.SortMode == DataGridViewColumnSortMode.NotSortable ? 0 : SortGlyphRoom;
        return text + padding.Horizontal + (int)Math.Round((HeaderMargin + glyph) * scale);
    }
}

/// <summary>
/// #1115: fits a grid's columns to its width. Each column's share of the width follows its 96-DPI width (its weight), never
/// narrower than its heading (<see cref="GridHeaderWidth"/>) or its content minimum; when the minimums don't fit, the columns
/// in the hide order step aside, first to last, and come back when there is room. The widths are worked out here (not by the
/// grid's own fill mode, which on CI gave one column all the room and overflowed by a few pixels), so the shown columns
/// never need a sideways scroll.
/// </summary>
internal sealed class GridColumnFit
{
    private readonly DataGridView _grid;
    private readonly IReadOnlyDictionary<string, int> _contentMinimums;
    private readonly IReadOnlyList<string> _hideOrder;
    private readonly Dictionary<string, int> _weights = new(StringComparer.Ordinal);
    private bool _fitting;

    private GridColumnFit(DataGridView grid, IReadOnlyDictionary<string, int> contentMinimums, IReadOnlyList<string> hideOrder)
    {
        _grid = grid;
        _contentMinimums = contentMinimums;
        _hideOrder = hideOrder;
    }

    /// <summary>
    /// Fits the columns of <paramref name="grid"/> now and at every resize, each weighted by its current (96-DPI) width.
    /// Columns are found by <see cref="DataGridViewColumn.Name"/>, set to <see cref="DataGridViewColumn.DataPropertyName"/>
    /// when empty.
    /// </summary>
    public static GridColumnFit Attach(DataGridView grid, IReadOnlyDictionary<string, int>? contentMinimums = null, IReadOnlyList<string>? hideOrder = null)
    {
        var fit = new GridColumnFit(grid, contentMinimums ?? new Dictionary<string, int>(), hideOrder ?? []);
        foreach (DataGridViewColumn column in grid.Columns)
        {
            if (string.IsNullOrEmpty(column.Name)) column.Name = column.DataPropertyName;
            fit._weights[column.Name] = Math.Max(1, column.Width);
            column.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
        }
        grid.Resize += (_, _) => fit.Fit();
        grid.HandleCreated += (_, _) => fit.Fit();
        grid.FontChanged += (_, _) => fit.Fit();
        grid.VisibleChanged += (_, _) => fit.Fit();
        return fit;
    }

    /// <summary>The width the columns may take: the grid's client width less a vertical scroll bar and its border.</summary>
    public static int Available(DataGridView grid) => grid.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4;

    /// <summary>The minimum of <paramref name="column"/>: its heading's width or its content minimum, whichever is wider.</summary>
    public int Minimum(DataGridViewColumn column) =>
        Math.Max(GridHeaderWidth.Of(_grid, column),
            _contentMinimums.TryGetValue(column.Name, out int content) ? UiScale.Px(_grid, content) : 0);

    /// <summary>
    /// The widths for <paramref name="available"/> pixels: each column its weighted share, raised to its minimum, the rest
    /// shared again among the columns above their minimums; the total is at most <paramref name="available"/> whenever the
    /// minimums fit.
    /// </summary>
    public static Dictionary<string, int> Share(IReadOnlyList<(string Name, int Weight, int Minimum)> columns, int available)
    {
        var widths = new Dictionary<string, int>(StringComparer.Ordinal);
        var free = columns.ToList();
        int room = available;
        bool changed = true;
        while (changed && free.Count > 0)
        {
            changed = false;
            double weight = free.Sum(c => (double)c.Weight);
            foreach (var column in free.ToList())
                if (room * column.Weight / weight < column.Minimum)
                {
                    widths[column.Name] = column.Minimum;
                    room -= column.Minimum;
                    free.Remove(column);
                    changed = true;
                }
        }
        double rest = free.Sum(c => (double)c.Weight);
        foreach (var column in free)
            widths[column.Name] = Math.Max(column.Minimum, (int)Math.Floor(Math.Max(0, room) * column.Weight / rest));
        return widths;
    }

    public void Fit()
    {
        // A grid on a hidden tab has no real width yet: it is fitted when it is shown (VisibleChanged).
        if (_fitting || _grid.Columns.Count == 0 || _grid.ClientSize.Width <= 0 || !_grid.Visible) return;
        _fitting = true;
        try
        {
            var minimums = _grid.Columns.Cast<DataGridViewColumn>().ToDictionary(column => column, Minimum);
            var hidden = new HashSet<string>(StringComparer.Ordinal);
            int available = Available(_grid);
            int Sum() => minimums.Where(pair => !hidden.Contains(pair.Key.Name)).Sum(pair => pair.Value);
            foreach (string name in _hideOrder)
            {
                if (Sum() <= available) break;
                hidden.Add(name);
            }
            var shown = minimums.Where(pair => !hidden.Contains(pair.Key.Name))
                .Select(pair => (pair.Key.Name, _weights.GetValueOrDefault(pair.Key.Name, pair.Key.Width), pair.Value)).ToList();
            Dictionary<string, int> widths = Share(shown, available);
            foreach (var (column, minimum) in minimums)
            {
                bool visible = !hidden.Contains(column.Name);
                if (column.Visible != visible) column.Visible = visible;
                int width = widths.TryGetValue(column.Name, out int share) ? share : Math.Max(column.Width, minimum);
                int least = Math.Max(2, minimum);
                if (column.Width == width && column.MinimumWidth == least) continue;
                // The minimum is lowered first, so a narrower width is never refused, then set to the heading's width.
                column.MinimumWidth = 2;
                column.Width = Math.Max(least, width);
                column.MinimumWidth = least;
            }
        }
        finally { _fitting = false; }
    }
}

/// <summary>
/// #1115 (from #1111's roster): rebinds a grid to new rows and keeps the selected row (found again by <c>same</c>), the
/// current column and the scroll position. The Active Population roster, Active RvR and the Exchange share it.
/// </summary>
internal static class GridSelection
{
    public static void Rebind<T>(DataGridView grid, BindingSource source, IList<T> rows, Func<T, T, bool> same, string? fallbackColumn = null)
        where T : class
    {
        T? selected = grid.CurrentRow?.DataBoundItem as T;
        int firstRow = grid.FirstDisplayedScrollingRowIndex;
        int sideways = grid.HorizontalScrollingOffset;
        int currentColumn = grid.CurrentCell?.ColumnIndex ?? -1;
        source.DataSource = rows;
        source.ResetBindings(false);
        int index = -1;
        if (selected != null)
            for (int i = 0; i < rows.Count; i++)
                if (same(rows[i], selected)) { index = i; break; }
        try
        {
            if (firstRow >= 0 && firstRow < grid.Rows.Count) grid.FirstDisplayedScrollingRowIndex = firstRow;
            if (index >= 0 && index < grid.Rows.Count)
            {
                int column = currentColumn >= 0 && currentColumn < grid.Columns.Count && grid.Columns[currentColumn].Visible ? currentColumn
                    : fallbackColumn != null && grid.Columns[fallbackColumn] is { Visible: true } named ? named.Index
                    : grid.Columns.Cast<DataGridViewColumn>().FirstOrDefault(c => c.Visible)?.Index ?? -1;
                if (column >= 0) grid.CurrentCell = grid.Rows[index].Cells[column];
            }
            if (sideways > 0) grid.HorizontalScrollingOffset = sideways;
        }
        catch (InvalidOperationException) { /* the grid is mid-layout: the selection stays on the first row */ }
        catch (ArgumentOutOfRangeException) { /* the rows changed under the grid: the next refresh restores it */ }
    }
}
