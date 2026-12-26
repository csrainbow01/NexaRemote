#pragma warning disable WFO1000

using System.Drawing.Drawing2D;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed record MoreToolDefinition(
    string Id,
    string Title,
    string ActionGlyph,
    bool Enabled = true);

internal static class MoreToolsCatalog
{
    public const string FileTransfer = "file-transfer";
    public const string ViewMode = "view-mode";
    public const string Terminal = "terminal";
    public const string PortForwarding = "port-forwarding";
    public const string WakeOnLan = "wake-on-lan";
    public const string Restart = "restart";
    public const string ShutDown = "shut-down";

    private static readonly string[] DefaultIds =
    [
        FileTransfer,
        ViewMode,
        Terminal,
        PortForwarding,
        WakeOnLan,
        Restart,
        ShutDown,
    ];

    private static readonly MoreToolDefinition[] Definitions =
    [
        new(FileTransfer, "File Transfer", "\uE8C8"),
        new(ViewMode, "View mode", "\uE7B3"),
        new(Terminal, "Terminal", "\uE756"),
        new(PortForwarding, "Port Forwarding", "\uE839"),
        new(WakeOnLan, "Wake-on-LAN", "\uE701", false),
        new(Restart, "Restart", "\uE777"),
        new(ShutDown, "Shut Down", "\uE7E8"),
    ];

    private static readonly Dictionary<string, MoreToolDefinition> ById =
        Definitions.ToDictionary(definition => definition.Id, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> DefaultOrder => DefaultIds;

    public static MoreToolDefinition Find(string id) => ById[id];

    public static bool IsEnabled(string id) =>
        ById.TryGetValue(id, out var definition) && definition.Enabled;

    public static List<string> NormalizeOrder(IEnumerable<string>? order)
    {
        var result = new List<string>(DefaultIds.Length);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (order is not null)
        {
            foreach (var raw in order)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                var trimmed = raw.Trim();
                if (!ById.TryGetValue(trimmed, out var definition) || !seen.Add(definition.Id))
                {
                    continue;
                }

                result.Add(definition.Id);
            }
        }

        foreach (var id in DefaultIds)
        {
            if (seen.Add(id))
            {
                result.Add(id);
            }
        }

        return result;
    }
}

internal sealed class MoreToolsDialog : Form
{
    private static readonly Color Ink = Color.FromArgb(25, 25, 25);
    private static readonly Color HeaderDividerColor = Color.FromArgb(229, 229, 229);
    private static readonly Color FooterBackColor = Color.FromArgb(248, 251, 252);
    private static readonly Color FooterDividerColor = Color.FromArgb(223, 225, 227);
    private static readonly Color OutlineBorderColor = Color.FromArgb(231, 233, 233);
    private static readonly Color ReorderBorderColor = Color.FromArgb(235, 235, 236);

    private readonly Func<IReadOnlyList<string>, string?> saveOrder;
    private readonly MoreToolsList toolList;
    private readonly MoreToolsButton reorderButton;
    private readonly MoreToolsButton closeButton;
    private readonly MoreToolsButton saveButton;
    private readonly MoreToolsButton cancelButton;
    private List<string> savedOrder;
    private bool reorderMode;

    public MoreToolsDialog(
        IReadOnlyList<string> order,
        Func<IReadOnlyList<string>, string?> saveOrder)
    {
        this.saveOrder = saveOrder;
        savedOrder = MoreToolsCatalog.NormalizeOrder(order);

        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.White;
        ClientSize = new Size(496, 600);
        DoubleBuffered = true;
        Font = AppTheme.Font(9f);
        FormBorderStyle = FormBorderStyle.None;
        KeyPreview = true;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Text = "More tools";
        AccessibleName = "More tools";

        var title = new Label
        {
            AutoSize = false,
            BackColor = Color.White,
            Font = AppFonts.CreateSemibold(13f),
            ForeColor = Ink,
            Location = new Point(19, 19),
            Size = new Size(300, 32),
            Text = "More tools",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        Controls.Add(title);

        toolList = new MoreToolsList(savedOrder)
        {
            Location = new Point(24, 88),
            Size = new Size(448, 416),
        };
        toolList.OrderChanged += (_, _) => UpdateSaveState();
        toolList.ToolActivated += ActivateTool;
        Controls.Add(toolList);

        reorderButton = new MoreToolsButton
        {
            AccessibleName = "Reorder",
            BorderColor = ReorderBorderColor,
            Location = new Point(384, 22),
            Size = new Size(88, 28),
            Text = "Reorder",
        };
        reorderButton.Click += (_, _) => EnterReorderMode();
        Controls.Add(reorderButton);

        var footer = new Panel
        {
            BackColor = FooterBackColor,
            Location = new Point(0, 520),
            Size = new Size(496, 80),
        };
        footer.Paint += (_, eventArgs) =>
        {
            using var pen = new Pen(FooterDividerColor);
            eventArgs.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };
        Controls.Add(footer);

        saveButton = new MoreToolsButton
        {
            AccessibleName = "Save",
            Enabled = false,
            Location = new Point(304, 24),
            Primary = true,
            Size = new Size(80, 32),
            Text = "Save",
            Visible = false,
        };
        saveButton.Click += (_, _) => CommitOrder();
        footer.Controls.Add(saveButton);

        cancelButton = new MoreToolsButton
        {
            AccessibleName = "Cancel",
            BorderColor = OutlineBorderColor,
            Location = new Point(392, 24),
            Size = new Size(80, 32),
            Text = "Cancel",
            Visible = false,
        };
        cancelButton.Click += (_, _) => CancelReorder();
        footer.Controls.Add(cancelButton);

        closeButton = new MoreToolsButton
        {
            AccessibleName = "Close",
            BorderColor = OutlineBorderColor,
            Location = new Point(392, 24),
            Size = new Size(80, 32),
            Text = "Close",
        };
        closeButton.Click += (_, _) => Close();
        footer.Controls.Add(closeButton);

        Shown += (_, _) =>
        {
            // ShowDialog disables the thread's windows after OnShown, which can
            // leave focus on the scrim. Activate again once the modal loop runs.
            BeginInvoke(new Action(() =>
            {
                if (IsDisposed)
                {
                    return;
                }

                Activate();
                ActiveControl = toolList;
                toolList.Focus();
            }));
        };
    }

    public string? SelectedToolId { get; private set; }

    public event EventHandler? OrderChanged;

    protected override CreateParams CreateParams
    {
        get
        {
            const int DropShadow = 0x00020000;
            var parameters = base.CreateParams;
            parameters.ClassStyle |= DropShadow;
            return parameters;
        }
    }

    protected override void OnResize(EventArgs eventArgs)
    {
        base.OnResize(eventArgs);
        if (Width <= 0 || Height <= 0)
        {
            return;
        }

        using var path = AppTheme.RoundedRect(
            new RectangleF(0, 0, Width, Height),
            12);
        var previous = Region;
        Region = new Region(path);
        previous?.Dispose();
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        base.OnPaint(eventArgs);
        using var pen = new Pen(HeaderDividerColor);
        eventArgs.Graphics.DrawLine(pen, 0, 71, Width, 71);
    }

    protected override void OnKeyDown(KeyEventArgs eventArgs)
    {
        if (eventArgs.KeyCode == Keys.Escape)
        {
            eventArgs.Handled = true;
            eventArgs.SuppressKeyPress = true;
            if (reorderMode)
            {
                CancelReorder();
            }
            else
            {
                Close();
            }

            return;
        }

        base.OnKeyDown(eventArgs);
    }

    private void ActivateTool(string toolId)
    {
        if (reorderMode)
        {
            return;
        }

        SelectedToolId = toolId;
        DialogResult = DialogResult.OK;
        Close();
    }

    private void EnterReorderMode()
    {
        if (reorderMode)
        {
            return;
        }

        savedOrder = [.. toolList.Order];
        reorderMode = true;
        toolList.ReorderMode = true;
        reorderButton.Visible = false;
        closeButton.Visible = false;
        cancelButton.Visible = true;
        saveButton.Visible = true;
        UpdateSaveState();
        toolList.Focus();
    }

    private void CancelReorder()
    {
        if (!reorderMode)
        {
            return;
        }

        reorderMode = false;
        toolList.ReorderMode = false;
        toolList.SetOrder(savedOrder);
        reorderButton.Visible = true;
        closeButton.Visible = true;
        cancelButton.Visible = false;
        saveButton.Visible = false;
        toolList.Focus();
    }

    private void UpdateSaveState()
    {
        saveButton.Enabled = reorderMode && !toolList.Order.SequenceEqual(savedOrder);
    }

    private void CommitOrder()
    {
        if (!reorderMode || !saveButton.Enabled)
        {
            return;
        }

        var order = toolList.Order.ToList();
        var error = saveOrder(order);
        if (error is not null)
        {
            MessageBox.Show(
                this,
                $"Unable to save the tool order.\n\n{error}",
                "More tools",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        savedOrder = order;
        UpdateSaveState();
        OrderChanged?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class MoreToolsButton : Control
{
    private const int CornerRadius = 6;
    private static readonly Color Ink = Color.FromArgb(25, 25, 25);
    private bool hovering;
    private bool pressing;

    public MoreToolsButton()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor |
            ControlStyles.Selectable,
            true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        Font = AppTheme.Font(10f);
        TabStop = true;
    }

    public Color BorderColor { get; set; } = Color.FromArgb(231, 233, 233);

    public bool Primary { get; set; }

    protected override void OnMouseEnter(EventArgs eventArgs)
    {
        hovering = true;
        Invalidate();
        base.OnMouseEnter(eventArgs);
    }

    protected override void OnMouseLeave(EventArgs eventArgs)
    {
        hovering = false;
        pressing = false;
        Invalidate();
        base.OnMouseLeave(eventArgs);
    }

    protected override void OnMouseDown(MouseEventArgs eventArgs)
    {
        if (eventArgs.Button == MouseButtons.Left)
        {
            pressing = true;
            Focus();
            Invalidate();
        }

        base.OnMouseDown(eventArgs);
    }

    protected override void OnMouseUp(MouseEventArgs eventArgs)
    {
        pressing = false;
        Invalidate();
        base.OnMouseUp(eventArgs);
    }

    protected override void OnEnabledChanged(EventArgs eventArgs)
    {
        if (!Enabled)
        {
            hovering = false;
            pressing = false;
        }

        Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        Invalidate();
        base.OnEnabledChanged(eventArgs);
    }

    protected override void OnGotFocus(EventArgs eventArgs)
    {
        Invalidate();
        base.OnGotFocus(eventArgs);
    }

    protected override void OnLostFocus(EventArgs eventArgs)
    {
        Invalidate();
        base.OnLostFocus(eventArgs);
    }

    protected override void OnKeyDown(KeyEventArgs eventArgs)
    {
        if (Enabled &&
            (eventArgs.KeyCode == Keys.Enter || eventArgs.KeyCode == Keys.Space))
        {
            eventArgs.Handled = true;
            eventArgs.SuppressKeyPress = true;
            OnClick(EventArgs.Empty);
            return;
        }

        base.OnKeyDown(eventArgs);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Parent?.BackColor ?? Color.White);

        Color fill;
        Color foreground;
        Color border;
        if (Primary)
        {
            if (!Enabled)
            {
                fill = Color.FromArgb(193, 194, 194);
                foreground = Color.FromArgb(237, 237, 237);
                border = Color.Transparent;
            }
            else
            {
                fill = pressing
                    ? Color.FromArgb(42, 104, 226)
                    : hovering
                        ? Color.FromArgb(49, 112, 247)
                        : Color.FromArgb(58, 123, 252);
                foreground = Color.White;
                border = Color.Transparent;
            }
        }
        else
        {
            fill = pressing
                ? Color.FromArgb(239, 241, 241)
                : hovering
                    ? Color.FromArgb(247, 249, 249)
                    : Color.White;
            foreground = Enabled ? Ink : Color.FromArgb(164, 164, 164);
            border = hovering && Enabled
                ? Color.FromArgb(218, 222, 222)
                : BorderColor;
        }

        var bounds = new RectangleF(0f, 0f, Width - 1f, Height - 1f);
        using var path = AppTheme.RoundedRect(bounds, CornerRadius);
        using var fillBrush = new SolidBrush(fill);
        graphics.FillPath(fillBrush, path);
        if (border != Color.Transparent)
        {
            using var pen = new Pen(border);
            graphics.DrawPath(pen, path);
        }

        TextRenderer.DrawText(
            graphics,
            Text,
            Font,
            ClientRectangle,
            foreground,
            TextFormatFlags.HorizontalCenter |
                TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix);

        if (Focused && ShowFocusCues && Enabled)
        {
            var focus = Rectangle.Inflate(ClientRectangle, -4, -4);
            ControlPaint.DrawFocusRectangle(graphics, focus, foreground, fill);
        }
    }
}

internal sealed class MoreToolsList : Control
{
    private const int RowStep = 60;
    private const int RowHeight = 56;
    private static readonly Color Ink = Color.FromArgb(25, 25, 25);
    private static readonly Color ChevronColor = Color.FromArgb(40, 41, 42);
    private static readonly Color HighlightFill = Color.FromArgb(240, 245, 248);
    private static readonly Color HighlightHoverFill = Color.FromArgb(233, 241, 246);
    private static readonly Color NormalHoverFill = Color.FromArgb(247, 250, 252);
    private static readonly Color EnabledBorder = Color.FromArgb(216, 220, 223);
    private static readonly Color DisabledFill = Color.FromArgb(252, 252, 252);
    private static readonly Color DisabledBorder = Color.FromArgb(242, 242, 242);
    private static readonly Color DisabledText = Color.FromArgb(164, 164, 164);
    private static readonly Color DisabledIcon = Color.FromArgb(174, 174, 174);
    private static readonly Color DisabledChevron = Color.FromArgb(180, 180, 180);
    private static readonly Color HoverBorder = Color.FromArgb(200, 209, 215);

    private readonly List<string> order;
    private int hoveredIndex = -1;
    private int pressedIndex = -1;
    private int dragIndex = -1;
    private bool dragging;
    private bool reorderMode;

    public MoreToolsList(IEnumerable<string> order)
    {
        this.order = [.. order];
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.Selectable,
            true);
        BackColor = Color.White;
        Font = AppTheme.Font(10f);
        TabStop = true;
    }

    public IReadOnlyList<string> Order => order;

    public bool ReorderMode
    {
        get => reorderMode;
        set
        {
            if (reorderMode == value)
            {
                return;
            }

            reorderMode = value;
            dragging = false;
            dragIndex = -1;
            pressedIndex = -1;
            hoveredIndex = -1;
            Capture = false;
            UpdateCursor(PointToClient(Cursor.Position));
            Invalidate();
        }
    }

    public event Action<string>? ToolActivated;

    public event EventHandler? OrderChanged;

    public void SetOrder(IEnumerable<string> ids)
    {
        order.Clear();
        order.AddRange(ids);
        hoveredIndex = -1;
        pressedIndex = -1;
        dragIndex = -1;
        dragging = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs eventArgs)
    {
        base.OnMouseDown(eventArgs);
        if (eventArgs.Button != MouseButtons.Left)
        {
            return;
        }

        Focus();
        var index = RowIndexAt(eventArgs.Y);
        if (reorderMode)
        {
            if (index >= 0 && IsHandleHit(index, eventArgs.Location))
            {
                dragIndex = index;
                dragging = true;
                hoveredIndex = -1;
                Capture = true;
                Invalidate();
            }

            return;
        }

        pressedIndex = index;
    }

    protected override void OnMouseMove(MouseEventArgs eventArgs)
    {
        base.OnMouseMove(eventArgs);
        if (dragging)
        {
            if (order.Count == 0)
            {
                return;
            }

            var target = Math.Clamp((eventArgs.Y + 2) / RowStep, 0, order.Count - 1);
            if (target != dragIndex)
            {
                var item = order[dragIndex];
                order.RemoveAt(dragIndex);
                order.Insert(target, item);
                dragIndex = target;
                OrderChanged?.Invoke(this, EventArgs.Empty);
                Invalidate();
            }

            return;
        }

        var index = RowIndexAt(eventArgs.Y);
        if (index != hoveredIndex)
        {
            hoveredIndex = index;
            Invalidate();
        }

        UpdateCursor(eventArgs.Location);
    }

    protected override void OnMouseLeave(EventArgs eventArgs)
    {
        base.OnMouseLeave(eventArgs);
        if (hoveredIndex >= 0 && !dragging)
        {
            hoveredIndex = -1;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs eventArgs)
    {
        if (eventArgs.Button == MouseButtons.Left)
        {
            if (dragging)
            {
                dragging = false;
                dragIndex = -1;
                Capture = false;
                UpdateCursor(eventArgs.Location);
                Invalidate();
                return;
            }

            var pressed = pressedIndex;
            pressedIndex = -1;
            if (pressed >= 0 &&
                pressed < order.Count &&
                RowIndexAt(eventArgs.Y) == pressed &&
                MoreToolsCatalog.IsEnabled(order[pressed]))
            {
                ToolActivated?.Invoke(order[pressed]);
            }
        }

        base.OnMouseUp(eventArgs);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Color.White);

        for (var index = 0; index < order.Count; index++)
        {
            var definition = MoreToolsCatalog.Find(order[index]);
            var top = index * RowStep;
            var enabled = definition.Enabled;
            var highlighted = enabled && index < 3;
            var hovered = !reorderMode && hoveredIndex == index && enabled;

            Color fill;
            Color border;
            Color textColor;
            Color iconColor;
            Color chevronColor;
            if (!enabled)
            {
                fill = DisabledFill;
                border = DisabledBorder;
                textColor = DisabledText;
                iconColor = DisabledIcon;
                chevronColor = DisabledChevron;
            }
            else if (highlighted)
            {
                fill = hovered ? HighlightHoverFill : HighlightFill;
                border = hovered ? HoverBorder : EnabledBorder;
                textColor = Ink;
                iconColor = Ink;
                chevronColor = ChevronColor;
            }
            else
            {
                fill = hovered ? NormalHoverFill : Color.White;
                border = hovered ? HoverBorder : EnabledBorder;
                textColor = Ink;
                iconColor = Ink;
                chevronColor = ChevronColor;
            }

            var rowBounds = new RectangleF(0f, top, Width - 1f, RowHeight - 1f);
            using (var rowPath = AppTheme.RoundedRect(rowBounds, 6))
            using (var fillBrush = new SolidBrush(fill))
            using (var borderPen = new Pen(border))
            {
                graphics.FillPath(fillBrush, rowPath);
                graphics.DrawPath(borderPen, rowPath);
            }

            if (reorderMode)
            {
                DrawGrip(graphics, top);
            }

            var iconX = reorderMode ? 60f : 16f;
            MoreToolsIcons.Draw(
                graphics,
                definition.Id,
                new RectangleF(iconX, top + 12f, 32f, 32f),
                iconColor);

            var labelX = reorderMode ? 101 : 57;
            TextRenderer.DrawText(
                graphics,
                definition.Title,
                Font,
                new Rectangle(labelX, top - 1, Width - labelX - 64, RowHeight),
                textColor,
                TextFormatFlags.Left |
                    TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis |
                    TextFormatFlags.NoPrefix);

            DrawChevron(graphics, top, chevronColor);
        }
    }

    private static void DrawChevron(Graphics graphics, int top, Color color)
    {
        using var pen = new Pen(color, 1.6f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        graphics.DrawLines(
            pen,
            new[]
            {
                new PointF(420f, top + 23.5f),
                new PointF(424.5f, top + 28f),
                new PointF(420f, top + 32.5f),
            });
    }

    private static void DrawGrip(Graphics graphics, int top)
    {
        using var brush = new SolidBrush(Ink);
        foreach (var x in new[] { 27f, 34f })
        {
            foreach (var y in new[] { 20f, 26f, 32f })
            {
                using var dot = AppTheme.RoundedRect(
                    new RectangleF(x, top + y, 3f, 4f),
                    1.2f);
                graphics.FillPath(brush, dot);
            }
        }
    }

    private int RowIndexAt(int y)
    {
        if (y < 0 || order.Count == 0)
        {
            return -1;
        }

        var index = y / RowStep;
        if (index >= order.Count || y - index * RowStep >= RowHeight)
        {
            return -1;
        }

        return index;
    }

    private bool IsHandleHit(int index, Point location)
    {
        var top = index * RowStep;
        return location.X >= 14 &&
            location.X <= 50 &&
            location.Y >= top + 10 &&
            location.Y <= top + 46;
    }

    private void UpdateCursor(Point location)
    {
        if (reorderMode)
        {
            var index = RowIndexAt(location.Y);
            Cursor = index >= 0 && IsHandleHit(index, location)
                ? Cursors.SizeAll
                : Cursors.Default;
            return;
        }

        var row = RowIndexAt(location.Y);
        Cursor = row >= 0 && MoreToolsCatalog.IsEnabled(order[row])
            ? Cursors.Hand
            : Cursors.Default;
    }
}

internal static class MoreToolsIcons
{
    public static void Draw(Graphics graphics, string toolId, RectangleF box, Color color)
    {
        var state = graphics.Save();
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TranslateTransform(box.X, box.Y);
        graphics.ScaleTransform(box.Width / 32f, box.Height / 32f);
        using var pen = new Pen(color, 1.65f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };

        switch (toolId)
        {
            case MoreToolsCatalog.FileTransfer:
                DrawFileTransfer(graphics, pen);
                break;
            case MoreToolsCatalog.ViewMode:
                DrawViewMode(graphics, pen);
                break;
            case MoreToolsCatalog.Terminal:
                DrawTerminal(graphics, pen);
                break;
            case MoreToolsCatalog.PortForwarding:
                DrawPortForwarding(graphics, pen, color);
                break;
            case MoreToolsCatalog.WakeOnLan:
                DrawWakeOnLan(graphics, pen, color);
                break;
            case MoreToolsCatalog.Restart:
                DrawRestart(graphics, pen, color);
                break;
            case MoreToolsCatalog.ShutDown:
                DrawShutDown(graphics, pen, color);
                break;
        }

        graphics.Restore(state);
    }

    private static void DrawFileTransfer(Graphics graphics, Pen pen)
    {
        using var folder = new GraphicsPath();
        folder.StartFigure();
        folder.AddLine(12f, 23.5f, 7.2f, 23.5f);
        folder.AddBezier(7.2f, 23.5f, 6.1f, 23.5f, 5.5f, 22.8f, 5.5f, 21.7f);
        folder.AddLine(5.5f, 21.7f, 5.5f, 8.3f);
        folder.AddBezier(5.5f, 8.3f, 5.5f, 7.2f, 6.1f, 6.5f, 7.2f, 6.5f);
        folder.AddLine(7.2f, 6.5f, 12.4f, 6.5f);
        folder.AddBezier(12.4f, 6.5f, 13.4f, 6.5f, 13.9f, 7.3f, 14.3f, 8.4f);
        folder.AddLine(14.3f, 8.4f, 22.6f, 8.4f);
        folder.AddBezier(22.6f, 8.4f, 23.7f, 8.4f, 24.5f, 9.2f, 24.5f, 10.4f);
        folder.AddLine(24.5f, 10.4f, 24.5f, 15.5f);
        graphics.DrawPath(pen, folder);
        graphics.DrawLine(pen, 5.5f, 10.5f, 13.4f, 10.5f);

        var arrowPen = new Pen(pen.Color, 1.9f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        using (arrowPen)
        {
            graphics.DrawLines(
                arrowPen,
                new[]
                {
                    new PointF(25.2f, 19f),
                    new PointF(15.8f, 19f),
                    new PointF(18.8f, 16f),
                });
            graphics.DrawLines(
                arrowPen,
                new[]
                {
                    new PointF(14.8f, 22.8f),
                    new PointF(25f, 22.8f),
                    new PointF(22f, 25.4f),
                });
        }
    }

    private static void DrawViewMode(Graphics graphics, Pen pen)
    {
        using var frame = AppTheme.RoundedRect(new RectangleF(2.8f, 7f, 26.2f, 20.2f), 5.2f);
        graphics.DrawPath(pen, frame);

        var playPen = new Pen(pen.Color, 1.8f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        using (playPen)
        using (var play = new GraphicsPath())
        {
            play.AddPolygon(
                new[]
                {
                    new PointF(13f, 12.3f),
                    new PointF(13f, 20.8f),
                    new PointF(21.2f, 16.55f),
                });
            graphics.DrawPath(playPen, play);
        }
    }

    private static void DrawTerminal(Graphics graphics, Pen pen)
    {
        using var frame = AppTheme.RoundedRect(new RectangleF(5f, 7.2f, 22.5f, 17.6f), 4f);
        graphics.DrawPath(pen, frame);
        graphics.DrawLines(
            pen,
            new[]
            {
                new PointF(9.2f, 12f),
                new PointF(12.8f, 14.4f),
                new PointF(9.2f, 16.8f),
            });
        graphics.DrawLine(pen, 15f, 16.6f, 20.2f, 16.6f);
    }

    private static void DrawPortForwarding(Graphics graphics, Pen pen, Color color)
    {
        using (var bridge = new Pen(color, 2.1f))
        {
            graphics.DrawLine(bridge, 13.5f, 15.8f, 18.2f, 15.8f);
        }

        using var left = AppTheme.RoundedRect(new RectangleF(5.6f, 7.5f, 8.8f, 17f), 4f);
        using var right = AppTheme.RoundedRect(new RectangleF(17.6f, 7.5f, 8.8f, 17f), 4f);
        graphics.DrawPath(pen, left);
        graphics.DrawPath(pen, right);

        using var dots = new SolidBrush(color);
        graphics.FillEllipse(dots, 8.8f, 10.6f, 2.4f, 2.4f);
        graphics.FillEllipse(dots, 20.8f, 18.6f, 2.4f, 2.4f);
    }

    private static void DrawWakeOnLan(Graphics graphics, Pen pen, Color color)
    {
        using var frame = new GraphicsPath();
        frame.AddLine(19f, 24.5f, 8.2f, 24.5f);
        frame.AddBezier(8.2f, 24.5f, 6.6f, 24.5f, 5.5f, 23.4f, 5.5f, 21.8f);
        frame.AddLine(5.5f, 21.8f, 5.5f, 10.2f);
        frame.AddBezier(5.5f, 10.2f, 5.5f, 8.6f, 6.6f, 7.5f, 8.2f, 7.5f);
        frame.AddLine(8.2f, 7.5f, 22.8f, 7.5f);
        frame.AddBezier(22.8f, 7.5f, 24.4f, 7.5f, 25.5f, 8.6f, 25.5f, 10.2f);
        frame.AddLine(25.5f, 10.2f, 25.5f, 16.5f);
        graphics.DrawPath(pen, frame);

        using var powerPen = new Pen(color, 1.6f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        graphics.DrawLine(powerPen, 14f, 10.8f, 14f, 14.6f);
        using var powerArc = new GraphicsPath();
        powerArc.AddArc(9.7f, 11.3f, 8.6f, 8.6f, -55f, 290f);
        graphics.DrawPath(powerPen, powerArc);

        using var wavePen = new Pen(color, 1.5f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        foreach (var radius in new[] { 3f, 5.6f, 8.2f })
        {
            using var wave = new GraphicsPath();
            wave.AddArc(
                20.5f - radius,
                25.6f - radius,
                radius * 2,
                radius * 2,
                270f,
                90f);
            graphics.DrawPath(wavePen, wave);
        }
    }

    private static void DrawRestart(Graphics graphics, Pen pen, Color color)
    {
        using var arc = new GraphicsPath();
        arc.AddArc(16f - 9.3f, 16f - 9.3f, 18.6f, 18.6f, 248f, 247f);
        graphics.DrawPath(pen, arc);

        using var arrowPen = new Pen(color, 1.8f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        graphics.DrawLines(
            arrowPen,
            new[]
            {
                new PointF(8.5f, 5.2f),
                new PointF(8.5f, 10f),
                new PointF(13.5f, 10f),
            });
    }

    private static void DrawShutDown(Graphics graphics, Pen pen, Color color)
    {
        using var arc = new GraphicsPath();
        arc.AddArc(15.6f - 9.9f, 17.2f - 9.9f, 19.8f, 19.8f, 300f, 295f);
        graphics.DrawPath(pen, arc);

        using var barPen = new Pen(color, 1.8f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        graphics.DrawLine(barPen, 15.6f, 5.2f, 15.6f, 13.2f);
    }
}
