using System.Drawing.Drawing2D;

namespace UsageMonitor;

// The folded view: the moving marks, name and plan, and a thin bar for each limit, after the 3D office's folded usage bar
// (usage-hud.js uh-compact, style.css .uh-cic/.uh-two). Button 10 opens the view with the numbers and folds it again.
internal sealed partial class MonitorForm
{
    internal const int FoldButton = 10;
    private const int CellWidth = 56, CellHeight = 69, FoldedEdge = 4, ArrowWidth = 20, FoldedMenuWidth = 28;
    private static readonly Color FoldedBackground = Color.FromArgb(28, 30, 46), FoldedLine = Color.FromArgb(68, 70, 92);
    private readonly Font office3dFont = new("Segoe UI", 10f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font foldedFont = new("Segoe UI", 10.5f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font foldedLargeFont = new("Segoe UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font foldedSmallFont = new("Segoe UI", 9.5f, FontStyle.Bold, GraphicsUnit.Pixel), foldedCloseFont = new("Segoe UI", 8.5f, FontStyle.Bold, GraphicsUnit.Pixel);
    private bool folded;
    private double foldedScale = 1, openScale = 1;
    internal bool Folded => folded;

    /// <summary>The bar is too low for a character walking along its inner edge; the other positions stay.</summary>
    private bool CharacterInside => !folded && settings.CharacterDisplay.HasFlag(CharacterDisplay.Inside);

    private int FoldedAreaWidth => FoldedEdge * 2 + CellWidth * (vertical ? 1 : Math.Max(1, EnabledCount));
    private int FoldedAreaHeight => CellHeight * Math.Max(1, EnabledCount);
    private Size FoldedSize => vertical
        ? new(FoldedAreaWidth, FoldedEdge + FoldedAreaHeight + ArrowWidth + 22 + (toolsExpanded ? 4 * 21 : 0))
        : new(FoldedAreaWidth + ArrowWidth + FoldedMenuWidth + (toolsExpanded ? ExpandedToolsWidth : 0), CellHeight + FoldedEdge);

    private IEnumerable<(UsageSource Source, Rectangle Bounds)> FoldedCells()
    {
        var place = new Point(FoldedEdge, 2);
        foreach (var source in ActiveSources)
        {
            var cell = new Rectangle(place, new Size(CellWidth, CellHeight));
            yield return (source, cell);
            if (vertical) place.Y += cell.Height; else place.X += cell.Width;
        }
    }

    internal static RectangleF FoldedMark(Rectangle cell) => new(cell.X + (cell.Width - 24) / 2, cell.Y, 24, 24);
    private static RectangleF FoldedName(Rectangle cell) => new(cell.X, cell.Y + 15, cell.Width, 23); // the letters hop

    private RectangleF FoldedButton(int button)
    {
        if (vertical)
        {
            int top = FoldedEdge + FoldedAreaHeight;
            if (button == FoldButton) return new RectangleF(FoldedEdge, top, CellWidth, ArrowWidth);
            top += ArrowWidth;
            if (button == Office3dButton) return new RectangleF(4, top, 26, 18);
            if (button == 8) return new RectangleF(34, top, 26, 18);
            return new RectangleF(button % 2 == 0 ? 8 : 38, top + 21 + button / 2 * 21, 18, 18);
        }
        int right = FoldedSize.Width;
        if (button == FoldButton) return new RectangleF(FoldedAreaWidth - 2, 3, ArrowWidth, FoldedSize.Height - 6);
        if (button == Office3dButton) return new RectangleF(right - FoldedMenuWidth + 2, 9, 22, 25);
        if (button == 8) return new RectangleF(right - FoldedMenuWidth + 2, 39, 22, 25);
        return new RectangleF(FoldedAreaWidth + ArrowWidth + 2 + (button >= 6 ? 3 : button % 3) * 22, button < 3 || button == 6 ? 14 : 41, 18, 18);
    }

    private void DrawFoldArrow(Graphics g)
    {
        var area = ButtonBounds(FoldButton);
        if (!folded) DrawButton(g, FoldButton, "", false);
        using var ink = new SolidBrush(LabelColor);
        float x = area.X + area.Width / 2, y = area.Y + area.Height / 2, d = folded ? 1 : -1;
        g.FillPolygon(ink, vertical
            ? new PointF[] { new(x - 7, y - 4 * d), new(x + 7, y - 4 * d), new(x, y + 5 * d) }
            : new PointF[] { new(x - 4 * d, y - 7), new(x - 4 * d, y + 7), new(x + 5 * d, y) });
    }

    private void DrawFolded(Graphics g, UsageSource source, Rectangle cell)
    {
        int frame = MarkFrame(source);
        DrawMark(g, source, FoldedMark(cell), frame);
        DrawName(g, source, RemainingColor(100, source.Kind), new RectangleF(cell.X + 2, cell.Y + 21, cell.Width - 4, 13), frame, .85f);
        DrawPlan(g, source.Data?.PlanLabel, source.AccountLabel is { } own ? Lang.Show(own) : null, new RectangleF(cell.X + 3, cell.Y + 32.5f, cell.Width - 6, 12));
        using (var divider = new Pen(FoldedLine))
        {
            if (vertical && cell.Y > FoldedEdge) g.DrawLine(divider, cell.X + 2, cell.Y, cell.Right - 2, cell.Y);
            if (!vertical && cell.X > FoldedEdge) g.DrawLine(divider, cell.X, cell.Y + 5, cell.X, cell.Bottom - 5);
        }
        // Every service has a cell of the same size, as high as two bars need; three take the same height.
        const int bar = 21, line = bar + 3 + 27, area = 23;
        var rows = QuotaRows(source.Data);
        float left = cell.X + (cell.Width - line) / 2f, start = cell.Y + 44;
        if (rows.Count > 3) // Antigravity's four: Gemini's on the left, Claude·GPT's on the right, each share above its bar
        {
            const float half = 25;
            foreach (var limit in source.Data!.ModelLimits)
            {
                bool valid = !limit.Quota.Expired;
                var color = valid ? RemainingColor(limit.Quota.Remaining, source.Kind) : Muted;
                float x = cell.X + cell.Width / 2f + (limit.Gemini ? -half - 1.5f : 1.5f), y = start + (limit.Weekly ? area / 2f : 0);
                DrawFitted(g, valid ? $"{limit.Quota.Remaining:0}%" : "—", foldedSmallFont, color, new RectangleF(x, y - 2, half + 3, 12), end: false);
                DrawFoldedBar(g, x, y + 9.5f, (int)half, 1, valid ? limit.Quota.Remaining : 0, color);
            }
        }
        else if (rows.Count == 1) // one alone: a large share above a bar as wide as the cell
        {
            const int wide = 46;
            var quota = rows[0].Quota;
            bool valid = !quota.Expired;
            var color = valid ? LimitColor(source, rows, 0) ?? RemainingColor(quota.Remaining, source.Kind) : Muted;
            DrawText(g, valid ? $"{quota.Remaining:0}%" : "—", foldedLargeFont, color, new RectangleF(cell.X, start - 2, cell.Width, 17), true);
            DrawFoldedBar(g, cell.X + (cell.Width - wide) / 2f, start + 19, wide, 5, valid ? quota.Remaining : 0, color);
        }
        else for (int row = 0; row < Math.Max(1, rows.Count); row++)
        {
            bool close = rows.Count > 2;
            float step = close ? 7.6f : 13;
            var quota = row < rows.Count ? rows[row].Quota : null;
            bool valid = quota is { Expired: false };
            var color = valid ? LimitColor(source, rows, row) ?? RemainingColor(quota!.Remaining, source.Kind) : Muted;
            float middle = start + (area - step * Math.Max(1, rows.Count)) / 2 + step * (row + .5f);
            DrawFoldedBar(g, left, middle, bar, close ? 4 : 5, valid ? quota!.Remaining : 0, color);
            if (quota is not null) DrawFitted(g, valid ? $"{quota.Remaining:0}%" : "—", close ? foldedCloseFont : foldedFont, color, new RectangleF(left + bar + 3, middle - 7, line - bar, 14), end: false);
        }
        if (Troubled(source))
            DrawText(g, "!", labelFont, Color.FromArgb(255, 210, 135), new RectangleF(cell.Right - 14, cell.Y, 10, 14), true);
    }

    // On whole pixels of the screen: at any window size the bars of a cell are equally high.
    private static void DrawFoldedBar(Graphics g, float x, float middle, int width, int height, double remaining, Color color)
    {
        using var transform = g.Transform;
        var e = transform.Elements;
        int left = (int)MathF.Round(x * e[0] + e[4]), length = (int)MathF.Round(width * e[0]), high = Math.Max(2, (int)MathF.Round(height * e[3]));
        int top = (int)MathF.Round(middle * e[3] + e[5] - high / 2f);
        var saved = g.Save();
        g.ResetTransform();
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        using var edge = new SolidBrush(Color.FromArgb(92, 104, 122));
        using var track = new SolidBrush(Color.FromArgb(12, 16, 22));
        g.FillRectangle(edge, left - 1, top - 1, length + 2, high + 2);
        g.FillRectangle(track, left, top, length, high);
        if (remaining > 0)
        {
            using var fill = new SolidBrush(color);
            g.FillRectangle(fill, left, top, Math.Max(1, (int)Math.Round(length * remaining / 100)), high);
        }
        g.Restore(saved);
    }

    private static bool Troubled(UsageSource source) => !source.Connecting && (source.NeedsCli || source.Data is null && source.Failed);

    /// <summary>What the folded view leaves out, in words: name, plan, account, then a line for each limit.</summary>
    internal static string FoldedDetails(UsageSource source)
    {
        string head = string.Join(" · ", new[] { source.Name, source.Data?.PlanLabel, source.AccountLabel is { } own ? Lang.Show(own) : null }.OfType<string>().Distinct());
        var lines = QuotaRows(source.Data).Select(row => Lang.Show(row.Title) + (row.Quota.Expired ? "" : Lang.T($" · {row.Quota.Remaining:0.#}% 남음", $" · {row.Quota.Remaining:0.#}% left")) +
            (row.Quota.Reset is null ? "" : " · " + (row.Quota.Expired ? Countdown(row.Quota.Reset) : Lang.T(Countdown(row.Quota.Reset) + " 초기화", "resets " + Countdown(row.Quota.Reset))))).ToArray();
        return head + "\n" + (lines.Length > 0 ? string.Join("\n", lines) : Lang.Show(source.Status));
    }

    internal void ToggleFold()
    {
        double scale = ClientSize.Width / (double)DesignSize.Width;
        if (folded) foldedScale = scale; else openScale = scale;
        // The side nearer the edge of the screen stays where it is.
        var area = Screen.FromControl(this).WorkingArea;
        bool keepRight = Left + Width / 2 > area.Left + area.Width / 2, keepBottom = Top + Height / 2 > area.Top + area.Height / 2;
        int right = Right, bottom = Bottom;
        double fraction = orangeDistance / orange.Perimeter(DesignSize);
        ClearCharacterHover();
        CancelCharacterPress();
        folded = !folded;
        BackColor = folded ? FoldedBackground : Background;
        var size = displayedDesign = DesignSize;
        scale = folded ? foldedScale : openScale;
        int width = (int)Math.Round(size.Width * scale), height = (int)Math.Round(size.Height * scale);
        SetBounds(keepRight ? right - width : Left, keepBottom ? bottom - height : Top, width, height);
        orangeDistance = fraction * orange.Perimeter(size);
        UpdateOutsideCharacter();
        hoverPart = -1;
        tooltip.SetToolTip(this, "");
        Invalidate();
        settings.Folded = folded;
        try { if (liveAnimation) settings.Save(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // only the next start differs
    }

    /// <summary>Dragged from anywhere, its marks too; a press on a mark that did not move it asks that service again.</summary>
    private void MoveFolded(Point press, PointF point)
    {
        var before = Location;
        MoveWindow(press);
        if (Location != before) return;
        var source = Panels().FirstOrDefault(panel => FoldedMark(panel.Bounds).Contains(point)).Source;
        if (source is not null) _ = source.RefreshAsync();
    }
}
