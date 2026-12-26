using System.ComponentModel;
using System.Drawing.Drawing2D;

using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class DeviceSection : Panel
{
    private readonly DeviceSectionHeader header;
    private readonly List<DeviceRow> rows = [];
    private bool collapsed;

    public DeviceSection(string title, int count)
    {
        BackColor = AppTheme.HomeCanvas;
        Margin = new Padding(0, 0, 0, 6);
        header = new DeviceSectionHeader(title, count)
        {
            Location = new Point(0, 0),
            Height = 32,
        };
        header.Toggled += (_, _) => Collapsed = !Collapsed;
        Controls.Add(header);
        Height = header.Height + 10;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Collapsed
    {
        get => collapsed;
        private set
        {
            if (collapsed == value)
            {
                return;
            }

            collapsed = value;
            LayoutRows();
        }
    }

    public void AddDevice(DeviceRow row)
    {
        rows.Add(row);
        Controls.Add(row);
        LayoutRows();
    }

    protected override void OnSizeChanged(EventArgs eventArgs)
    {
        base.OnSizeChanged(eventArgs);
        LayoutRows();
    }

    private void LayoutRows()
    {
        header.Collapsed = Collapsed;
        header.Width = Width;
        var y = header.Height + 4;
        foreach (var row in rows)
        {
            row.Visible = !Collapsed;
            if (!row.Visible)
            {
                continue;
            }

            row.Bounds = new Rectangle(0, y, Math.Max(100, Width), row.Height);
            y += row.Height + 8;
        }

        Height = Collapsed ? header.Height + 2 : y + 2;
    }
}

internal sealed class DeviceSectionHeader : Control
{
    private readonly string title;
    private readonly int count;
    private bool hovering;
    private bool collapsed;

    public DeviceSectionHeader(string title, int count)
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        this.title = title;
        this.count = count;
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        Font = AppFonts.CreateSemibold(9.2f);
        TabStop = true;
    }

    public event EventHandler? Toggled;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Collapsed
    {
        get => collapsed;
        set
        {
            if (collapsed == value)
            {
                return;
            }

            collapsed = value;
            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs eventArgs)
    {
        hovering = true;
        Invalidate();
        base.OnMouseEnter(eventArgs);
    }

    protected override void OnMouseLeave(EventArgs eventArgs)
    {
        hovering = false;
        Invalidate();
        base.OnMouseLeave(eventArgs);
    }

    protected override void OnClick(EventArgs eventArgs)
    {
        Toggled?.Invoke(this, EventArgs.Empty);
        base.OnClick(eventArgs);
    }

    protected override void OnKeyDown(KeyEventArgs eventArgs)
    {
        if (eventArgs.KeyCode is Keys.Space or Keys.Enter)
        {
            Toggled?.Invoke(this, EventArgs.Empty);
            eventArgs.Handled = true;
        }

        base.OnKeyDown(eventArgs);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Parent?.BackColor ?? AppTheme.HomeCanvas);
        if (hovering)
        {
            using var hoverPath = AppTheme.RoundedRect(
                new RectangleF(0, 2, Width - 1, Height - 4),
                6);
            using var hoverFill = new SolidBrush(Color.FromArgb(243, 244, 246));
            graphics.FillPath(hoverFill, hoverPath);
        }

        using var chevronFont = AppTheme.IconFont(7.5f);
        TextRenderer.DrawText(
            graphics,
            Collapsed ? "\uE76C" : "\uE70D",
            chevronFont,
            new Rectangle(4, 0, 16, Height),
            AppTheme.HomeMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

        var titleSize = TextRenderer.MeasureText(
            graphics,
            title,
            Font,
            Size.Empty,
            TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(
            graphics,
            title,
            Font,
            new Rectangle(26, 0, titleSize.Width + 2, Height),
            AppTheme.HomeText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        using var countFont = AppTheme.Font(9f);
        TextRenderer.DrawText(
            graphics,
            count.ToString(),
            countFont,
            new Rectangle(26 + titleSize.Width + 5, 0, 60, Height),
            AppTheme.HomeMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}
