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
/// #1115: fits a grid's columns to its width. Every column fills (its share is its 96-DPI width), never narrower than its
/// heading (<see cref="GridHeaderWidth"/>) or its content minimum; when the minimums don't fit, the columns in the hide order
/// step aside, first to last, and come back when there is room. So the grid never needs a sideways scroll.
/// </summary>
internal sealed class GridColumnFit
{
    private readonly DataGridView _grid;
    private readonly IReadOnlyDictionary<string, int> _contentMinimums;
    private readonly IReadOnlyList<string> _hideOrder;
    private bool _fitting;

    private GridColumnFit(DataGridView grid, IReadOnlyDictionary<string, int> contentMinimums, IReadOnlyList<string> hideOrder)
    {
        _grid = grid;
        _contentMinimums = contentMinimums;
        _hideOrder = hideOrder;
    }

    /// <summary>
    /// Makes every column of <paramref name="grid"/> fill by its current width and fits them now and at every resize.
    /// Columns are found by <see cref="DataGridViewColumn.Name"/>, else by <see cref="DataGridViewColumn.DataPropertyName"/>.
    /// </summary>
    public static GridColumnFit Attach(DataGridView grid, IReadOnlyDictionary<string, int>? contentMinimums = null, IReadOnlyList<string>? hideOrder = null)
    {
        foreach (DataGridViewColumn column in grid.Columns)
        {
            if (string.IsNullOrEmpty(column.Name)) column.Name = column.DataPropertyName;
            column.FillWeight = Math.Max(1, column.Width);
            column.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        }
        var fit = new GridColumnFit(grid, contentMinimums ?? new Dictionary<string, int>(), hideOrder ?? []);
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
            bool shownChanged = false;
            foreach (var (column, minimum) in minimums)
            {
                bool visible = !hidden.Contains(column.Name);
                if (column.Visible != visible)
                {
                    column.Visible = visible;
                    shownChanged = true;
                }
                if (column.MinimumWidth != minimum) column.MinimumWidth = Math.Max(2, minimum);
            }
            // A column shown again during a resize can leave the sideways scroll bar from the narrower layout; setting the
            // scroll bars again makes the grid work them out afresh.
            if (shownChanged && _grid.IsHandleCreated)
            {
                ScrollBars bars = _grid.ScrollBars;
                _grid.ScrollBars = ScrollBars.None;
                _grid.ScrollBars = bars;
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
