using System.Drawing.Drawing2D;

namespace NexaRemote.App;

internal sealed class ProxyWarningDialog : Form
{
    private static readonly Color BorderColor = Color.FromArgb(229, 231, 235);
    private static readonly Color DividerColor = Color.FromArgb(236, 238, 241);
    private static readonly Color MessageColor = Color.FromArgb(31, 41, 55);
    private readonly FlatButton gotItButton;

    public ProxyWarningDialog()
    {
        Text = "Proxy is not available";
        AccessibleName = "Proxy is not available";
        BackColor = Color.White;
        DoubleBuffered = true;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(448, 190);
        Font = AppTheme.Font(9.5f);

        var icon = new ProxyWarningIcon
        {
            Location = new Point(26, 27),
            Size = new Size(28, 28),
        };
        Controls.Add(icon);

        var message = new Label
        {
            AutoSize = false,
            BackColor = Color.White,
            Font = AppTheme.Font(9.7f),
            ForeColor = MessageColor,
            Location = new Point(74, 12),
            Size = new Size(350, 60),
            Text = "Proxy is not available. Please check your settings.",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        Controls.Add(message);

        var divider = new Panel
        {
            BackColor = DividerColor,
            Location = new Point(0, 108),
            Size = new Size(Width, 1),
        };
        Controls.Add(divider);

        gotItButton = new FlatButton
        {
            AccessibleName = "Got It",
            CornerRadius = 4,
            DialogResult = DialogResult.OK,
            Font = AppTheme.Font(9.7f),
            ShowFocusRing = false,
            Style = FlatButtonStyle.Secondary,
            Text = "Got It",
        };
        gotItButton.SetBounds(Width - 23 - 194, 110, 194, 32);
        Controls.Add(gotItButton);

        AcceptButton = gotItButton;
        CancelButton = gotItButton;
        Shown += (_, _) => gotItButton.Focus();
    }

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
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = AppTheme.RoundedRect(
            new RectangleF(0.5f, 0.5f, Width - 1, Height - 1),
            12);
        using var fill = new SolidBrush(Color.White);
        using var pen = new Pen(BorderColor);
        graphics.FillPath(fill, path);
        graphics.DrawPath(pen, path);
    }
}

internal sealed class ProxyWarningIcon : Control
{
    private static readonly Color FillColor = Color.FromArgb(250, 204, 21);
    private static readonly Color OutlineColor = Color.FromArgb(202, 138, 4);
    private static readonly Color MarkColor = Color.FromArgb(31, 41, 55);

    public ProxyWarningIcon()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var triangle = new GraphicsPath();
        triangle.AddPolygon(
            new[]
            {
                new PointF(14f, 2f),
                new PointF(26.6f, 25.4f),
                new PointF(1.4f, 25.4f),
            });
        using var fill = new SolidBrush(FillColor);
        using var outline = new Pen(OutlineColor, 1.2f)
        {
            LineJoin = LineJoin.Round,
        };
        graphics.FillPath(fill, triangle);
        graphics.DrawPath(outline, triangle);

        using var mark = new SolidBrush(MarkColor);
        graphics.FillRectangle(mark, 12.6f, 8.6f, 2.8f, 9.2f);
        graphics.FillEllipse(mark, 12.5f, 20.2f, 3f, 3f);
    }
}
