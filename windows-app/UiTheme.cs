#pragma warning disable WFO1000

using System.Drawing.Drawing2D;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal static class AppTheme
{
    public static readonly Color Canvas = Color.FromArgb(243, 246, 251);
    public static readonly Color Surface = Color.White;
    public static readonly Color HomeCanvas = Color.White;
    public static readonly Color FavoriteCanvas = Color.FromArgb(248, 251, 253);
    public static readonly Color HomeSidebar = Color.FromArgb(241, 246, 249);
    public static readonly Color HomeBorder = Color.FromArgb(226, 229, 234);
    public static readonly Color HomeText = Color.FromArgb(31, 41, 55);
    public static readonly Color HomeMuted = Color.FromArgb(107, 114, 128);
    public static readonly Color HomeSelected = Color.FromArgb(228, 233, 235);
    public static readonly Color HomeHover = Color.FromArgb(235, 240, 243);
    public static readonly Color HomeAccent = Color.FromArgb(37, 99, 235);
    public static readonly Color HomeSuccess = Color.FromArgb(16, 185, 129);
    public static readonly Color SurfaceAlt = Color.FromArgb(248, 250, 253);
    public static readonly Color Sidebar = Color.FromArgb(10, 18, 32);
    public static readonly Color SidebarRaised = Color.FromArgb(20, 33, 54);
    public static readonly Color SidebarSelected = Color.FromArgb(29, 46, 73);
    public static readonly Color SidebarText = Color.FromArgb(226, 232, 240);
    public static readonly Color SidebarMuted = Color.FromArgb(148, 163, 184);
    public static readonly Color Accent = Color.FromArgb(37, 99, 235);
    public static readonly Color AccentHover = Color.FromArgb(29, 78, 216);
    public static readonly Color AccentSoft = Color.FromArgb(219, 234, 254);
    public static readonly Color Cyan = Color.FromArgb(6, 182, 212);
    public static readonly Color CyanSoft = Color.FromArgb(207, 250, 254);
    public static readonly Color Text = Color.FromArgb(15, 23, 42);
    public static readonly Color Muted = Color.FromArgb(100, 116, 139);
    public static readonly Color Border = Color.FromArgb(226, 232, 240);
    public static readonly Color Success = Color.FromArgb(5, 150, 105);
    public static readonly Color SuccessSoft = Color.FromArgb(209, 250, 229);
    public static readonly Color Warning = Color.FromArgb(180, 83, 9);
    public static readonly Color WarningSoft = Color.FromArgb(254, 243, 199);
    public static readonly Color Danger = Color.FromArgb(185, 28, 28);
    public static readonly Color DangerSoft = Color.FromArgb(254, 226, 226);

    public static Font Font(float size, FontStyle style = FontStyle.Regular) =>
        AppFonts.Create(size, style);

    public static Font IconFont(float size) =>
        AppFonts.CreateIcon(size);

    public static GraphicsPath RoundedRect(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return path;
        }

        var diameter = Math.Min(Math.Min(radius * 2, bounds.Width), bounds.Height);
        if (diameter <= 1)
        {
            path.AddRectangle(bounds);
            return path;
        }

        var arc = new RectangleF(bounds.X, bounds.Y, diameter, diameter);
        path.AddArc(arc, 180, 90);
        arc.X = bounds.Right - diameter;
        path.AddArc(arc, 270, 90);
        arc.Y = bounds.Bottom - diameter;
        path.AddArc(arc, 0, 90);
        arc.X = bounds.Left;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Label Label(
        string text,
        float size,
        Color color,
        FontStyle style = FontStyle.Regular,
        bool autoSize = true)
    {
        var label = new Label
        {
            AutoSize = autoSize,
            BackColor = Color.Transparent,
            ForeColor = color,
            Font = Font(size, style),
            Text = text,
        };
        return label;
    }

    public static Label MutedLabel(string text, float size = 9.5f) =>
        Label(text, size, Muted);

    public static Label TitleLabel(string text, float size = 15f) =>
        Label(text, size, Text, FontStyle.Bold);

    public static TextBox TextBox(string placeholder = "")
    {
        var box = new TextBox
        {
            BorderStyle = BorderStyle.FixedSingle,
            Font = Font(10),
            PlaceholderText = placeholder,
        };
        return box;
    }

    public static ComboBox Combo()
    {
        var combo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            Font = Font(9.5f),
            IntegralHeight = false,
        };
        return combo;
    }

    public static void AddRows(TableLayoutPanel grid, params Control[] controls)
    {
        foreach (var control in controls)
        {
            grid.Controls.Add(control);
        }
    }

    public static ContextMenuStrip ContextMenu()
    {
        var menu = new ContextMenuStrip
        {
            BackColor = Surface,
            Font = Font(9.5f),
            ForeColor = Text,
            Renderer = new ToolStripProfessionalRenderer(new AppMenuColorTable())
            {
                RoundedEdges = false,
            },
            ShowImageMargin = false,
            Padding = new Padding(2),
        };
        return menu;
    }

    public static ContextMenuStrip TopMenu()
    {
        var menu = new ContextMenuStrip
        {
            AutoSize = true,
            BackColor = Color.White,
            DropShadowEnabled = true,
            Font = AppFonts.Create(10f),
            ForeColor = HomeText,
            Padding = new Padding(0, 6, 0, 6),
            ShowCheckMargin = false,
            ShowImageMargin = false,
            Renderer = new TopMenuRenderer(),
        };
        menu.HandleCreated += (_, _) => ApplyMenuRegion(menu);
        menu.SizeChanged += (_, _) => ApplyMenuRegion(menu);
        return menu;
    }

    internal static void ApplyMenuRegion(ContextMenuStrip menu)
    {
        if (menu.Width <= 1 || menu.Height <= 1)
        {
            return;
        }

        using var path = RoundedRect(
            new RectangleF(0, 0, menu.Width, menu.Height),
            10);
        var previous = menu.Region;
        menu.Region = new Region(path);
        previous?.Dispose();
    }
}

internal sealed class AppMenuColorTable : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => AppTheme.Surface;

    public override Color ImageMarginGradientBegin => AppTheme.Surface;

    public override Color ImageMarginGradientMiddle => AppTheme.Surface;

    public override Color ImageMarginGradientEnd => AppTheme.Surface;

    public override Color MenuBorder => AppTheme.Border;

    public override Color MenuItemBorder => AppTheme.AccentSoft;

    public override Color MenuItemSelected => AppTheme.AccentSoft;

    public override Color MenuItemSelectedGradientBegin => AppTheme.AccentSoft;

    public override Color MenuItemSelectedGradientEnd => AppTheme.AccentSoft;

    public override Color MenuItemPressedGradientBegin => AppTheme.SurfaceAlt;

    public override Color MenuItemPressedGradientEnd => AppTheme.SurfaceAlt;

    public override Color SeparatorDark => AppTheme.Border;

    public override Color SeparatorLight => AppTheme.Surface;
}

internal sealed class TopMenuRenderer : ToolStripRenderer
{
    private static readonly Color ItemText = Color.FromArgb(31, 41, 55);
    private static readonly Color ItemIcon = Color.FromArgb(55, 65, 81);
    private static readonly Color Hover = Color.FromArgb(243, 244, 246);
    private static readonly Color Line = Color.FromArgb(229, 231, 235);

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) =>
        e.Graphics.Clear(Color.White);

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        var graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = AppTheme.RoundedRect(
            new RectangleF(0.5f, 0.5f, e.ToolStrip.Width - 1f, e.ToolStrip.Height - 1f),
            10);
        using var pen = new Pen(Line);
        graphics.DrawPath(pen, path);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled || e.Item is ToolStripSeparator)
        {
            return;
        }

        var graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = AppTheme.RoundedRect(
            new RectangleF(5, 1, e.Item.Width - 11f, e.Item.Height - 3f),
            6);
        using var fill = new SolidBrush(Hover);
        graphics.FillPath(fill, path);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(Line);
        var y = e.Item.Height / 2;
        e.Graphics.DrawLine(pen, 16, y, e.Item.Width - 17, y);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        var graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        DrawIcon(
            graphics,
            e.Item.Tag as string,
            new Rectangle(15, (e.Item.Height - 20) / 2, 20, 20));
        TextRenderer.DrawText(
            graphics,
            e.Text,
            e.TextFont,
            new Rectangle(47, 0, e.Item.Width - 57, e.Item.Height),
            e.Item.Enabled ? ItemText : Color.FromArgb(156, 163, 175),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    private static void DrawIcon(Graphics graphics, string? icon, Rectangle bounds)
    {
        if (string.IsNullOrEmpty(icon))
        {
            return;
        }

        if (icon == "update")
        {
            using (var pen = new Pen(ItemIcon, 1.4f))
            {
                graphics.DrawEllipse(
                    pen,
                    bounds.X + 1,
                    bounds.Y + 1,
                    bounds.Width - 3,
                    bounds.Height - 3);
            }

            using var arrowFont = AppTheme.IconFont(8.5f);
            TextRenderer.DrawText(
                graphics,
                "\uE74A",
                arrowFont,
                bounds,
                ItemIcon,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix);
            return;
        }

        var glyph = icon switch
        {
            "settings" => "\uE713",
            "help" => "\uE9CE",
            "contact" => "\uE716",
            "about" => "\uE946",
            _ => string.Empty,
        };
        if (glyph.Length == 0)
        {
            return;
        }

        using var iconFont = AppTheme.IconFont(12.8f);
        TextRenderer.DrawText(
            graphics,
            glyph,
            iconFont,
            bounds,
            ItemIcon,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix);
    }
}

internal class RoundedPanel : Panel
{
    private int cornerRadius = 16;
    private Color borderColor = AppTheme.Border;
    private int borderThickness = 1;

    public RoundedPanel()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint,
            true);
        BackColor = AppTheme.Surface;
        Padding = new Padding(18);
    }

    public int CornerRadius
    {
        get => cornerRadius;
        set
        {
            cornerRadius = Math.Max(0, value);
            UpdateRegion();
            Invalidate();
        }
    }

    public Color BorderColor
    {
        get => borderColor;
        set
        {
            borderColor = value;
            Invalidate();
        }
    }

    public int BorderThickness
    {
        get => borderThickness;
        set
        {
            borderThickness = Math.Max(0, value);
            Invalidate();
        }
    }

    protected override void OnResize(EventArgs eventArgs)
    {
        base.OnResize(eventArgs);
        UpdateRegion();
    }

    protected override void OnPaintBackground(PaintEventArgs eventArgs)
    {
        if (Parent is not null)
        {
            eventArgs.Graphics.Clear(Parent.BackColor);
        }

        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new RectangleF(0, 0, Width - 1, Height - 1);
        using var path = AppTheme.RoundedRect(bounds, CornerRadius);
        using var fill = new SolidBrush(BackColor);
        eventArgs.Graphics.FillPath(fill, path);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        base.OnPaint(eventArgs);
        if (BorderThickness <= 0)
        {
            return;
        }

        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new RectangleF(
            BorderThickness / 2f,
            BorderThickness / 2f,
            Width - BorderThickness - 1,
            Height - BorderThickness - 1);
        using var path = AppTheme.RoundedRect(bounds, CornerRadius);
        using var pen = new Pen(BorderColor, BorderThickness);
        eventArgs.Graphics.DrawPath(pen, path);
    }

    private void UpdateRegion()
    {
        if (Width <= 0 || Height <= 0)
        {
            return;
        }

        using var path = AppTheme.RoundedRect(
            new RectangleF(0, 0, Width, Height),
            CornerRadius);
        var previous = Region;
        Region = new Region(path);
        previous?.Dispose();
    }
}

internal enum FlatButtonStyle
{
    Primary,
    Secondary,
    Ghost,
    Danger,
    Success,
}

internal sealed class FlatButton : Button
{
    private bool hovering;
    private bool pressing;
    private bool active;
    private FlatButtonStyle style = FlatButtonStyle.Primary;

    public FlatButton()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint,
            true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        Font = AppTheme.Font(9.5f, FontStyle.Bold);
        Size = new Size(150, 38);
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    public FlatButtonStyle Style
    {
        get => style;
        set
        {
            style = value;
            Invalidate();
        }
    }

    public int CornerRadius { get; set; } = 10;

    public string Glyph { get; set; } = string.Empty;

    public float GlyphSize { get; set; } = 11f;

    public Color? OverrideBackColor { get; set; }

    public Color? OverrideForeColor { get; set; }

    public Color? DisabledBackColor { get; set; }

    public Color? DisabledForeColor { get; set; }

    public bool Active
    {
        get => active;
        set
        {
            if (active == value)
            {
                return;
            }

            active = value;
            Invalidate();
        }
    }

    public bool ShowFocusRing { get; set; } = true;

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
        pressing = true;
        Invalidate();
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
        Invalidate();
        base.OnEnabledChanged(eventArgs);
    }

    protected override void OnResize(EventArgs eventArgs)
    {
        base.OnResize(eventArgs);
        if (Width <= 0 || Height <= 0)
        {
            return;
        }

        using var path = AppTheme.RoundedRect(new RectangleF(0, 0, Width, Height), CornerRadius);
        var previous = Region;
        Region = new Region(path);
        previous?.Dispose();
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var (backColor, foreColor, borderColor) = ResolveColors();
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.Clear(Parent?.BackColor ?? AppTheme.Canvas);

        var bounds = new RectangleF(0, 0, Width - 1, Height - 1);
        using var path = AppTheme.RoundedRect(bounds, CornerRadius);
        using var fill = new SolidBrush(backColor);
        eventArgs.Graphics.FillPath(fill, path);
        if (borderColor != Color.Transparent)
        {
            using var pen = new Pen(borderColor);
            eventArgs.Graphics.DrawPath(pen, path);
        }

        var flags = TextFormatFlags.HorizontalCenter |
                    TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis |
                    TextFormatFlags.NoPrefix;
        if (string.IsNullOrEmpty(Glyph))
        {
            TextRenderer.DrawText(eventArgs.Graphics, Text, Font, ClientRectangle, foreColor, flags);
        }
        else
        {
            using var iconFont = AppTheme.IconFont(GlyphSize);
            var glyphSize = TextRenderer.MeasureText(
                eventArgs.Graphics,
                Glyph,
                iconFont);
            var textSize = TextRenderer.MeasureText(
                eventArgs.Graphics,
                Text,
                Font,
                ClientRectangle.Size,
                flags);
            var totalWidth = glyphSize.Width + 8 + textSize.Width;
            var startX = Math.Max(8, (Width - totalWidth) / 2);
            var glyphRect = new Rectangle(
                startX,
                0,
                glyphSize.Width + 2,
                Height);
            var textRect = new Rectangle(
                glyphRect.Right + 6,
                0,
                Width - glyphRect.Right - 10,
                Height);
            TextRenderer.DrawText(
                eventArgs.Graphics,
                Glyph,
                iconFont,
                glyphRect,
                foreColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(eventArgs.Graphics, Text, Font, textRect, foreColor, flags);
        }

        if (ShowFocusRing && Focused && ShowFocusCues && Enabled)
        {
            var focus = Rectangle.Inflate(ClientRectangle, -4, -4);
            ControlPaint.DrawFocusRectangle(eventArgs.Graphics, focus, foreColor, backColor);
        }
    }

    private (Color Back, Color Fore, Color Border) ResolveColors()
    {
        if (!Enabled)
        {
            return style switch
            {
                FlatButtonStyle.Ghost => (Color.Transparent, Color.FromArgb(148, 163, 184), Color.Transparent),
                FlatButtonStyle.Secondary => (AppTheme.SurfaceAlt, Color.FromArgb(148, 163, 184), AppTheme.Border),
                _ => (
                    DisabledBackColor ?? Color.FromArgb(203, 213, 225),
                    DisabledForeColor ?? Color.White,
                    Color.Transparent),
            };
        }

        if (OverrideBackColor is Color customBack)
        {
            return (customBack, OverrideForeColor ?? Color.White, Color.Transparent);
        }

        return style switch
        {
            FlatButtonStyle.Primary => (
                pressing ? AppTheme.AccentHover : hovering ? Color.FromArgb(49, 105, 235) : AppTheme.Accent,
                Color.White,
                Color.Transparent),
            FlatButtonStyle.Secondary => (
                hovering ? AppTheme.AccentSoft : AppTheme.Surface,
                AppTheme.Text,
                AppTheme.Border),
            FlatButtonStyle.Ghost => (
                Active || hovering ? Color.FromArgb(30, 100, 116, 139) : Color.Transparent,
                AppTheme.Muted,
                Color.Transparent),
            FlatButtonStyle.Danger => (
                hovering ? Color.FromArgb(220, 38, 38) : AppTheme.Danger,
                Color.White,
                Color.Transparent),
            FlatButtonStyle.Success => (
                hovering ? Color.FromArgb(4, 120, 87) : AppTheme.Success,
                Color.White,
                Color.Transparent),
            _ => (AppTheme.Surface, AppTheme.Text, AppTheme.Border),
        };
    }
}

internal enum SignInProvider
{
    Google,
    Email,
    GitHub,
}

internal sealed class ProviderButton : Control
{
    private bool hovering;
    private bool pressing;

    public ProviderButton(SignInProvider provider, string text)
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        Provider = provider;
        Text = text;
        Font = AppTheme.Font(10.2f);
        Height = 40;
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
    }

    public SignInProvider Provider { get; }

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
        pressing = true;
        Invalidate();
        base.OnMouseDown(eventArgs);
    }

    protected override void OnMouseUp(MouseEventArgs eventArgs)
    {
        pressing = false;
        Invalidate();
        base.OnMouseUp(eventArgs);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = AppTheme.RoundedRect(bounds, 8);
        using var fill = new SolidBrush(
            !Enabled
                ? Color.FromArgb(248, 250, 252)
                : pressing
                    ? Color.FromArgb(242, 244, 247)
                    : hovering
                        ? Color.FromArgb(248, 250, 252)
                        : Color.White);
        graphics.FillPath(fill, path);
        using var border = new Pen(
            !Enabled ? Color.FromArgb(229, 231, 235) : Color.FromArgb(214, 219, 226));
        graphics.DrawPath(border, path);

        var textSize = TextRenderer.MeasureText(graphics, Text, Font);
        const int iconSize = 18;
        const int gap = 10;
        var total = iconSize + gap + textSize.Width;
        var startX = Math.Max(10, (Width - total) / 2);
        var iconRect = new Rectangle(startX, (Height - iconSize) / 2, iconSize, iconSize);
        DrawProviderIcon(graphics, iconRect);
        TextRenderer.DrawText(
            graphics,
            Text,
            Font,
            new Rectangle(iconRect.Right + gap, 0, Width - iconRect.Right - gap - 8, Height),
            Enabled ? AppTheme.HomeText : AppTheme.HomeMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private void DrawProviderIcon(Graphics graphics, Rectangle bounds)
    {
        if (Provider == SignInProvider.GitHub)
        {
            using var ink = new SolidBrush(Color.FromArgb(24, 23, 23));
            graphics.FillEllipse(ink, bounds.X + 4.5f, bounds.Y + 2.4f, 9f, 7.4f);
            graphics.FillPolygon(ink,
            [
                new PointF(bounds.X + 4.6f, bounds.Y + 4.8f),
                new PointF(bounds.X + 5.7f, bounds.Y + 1.6f),
                new PointF(bounds.X + 8.0f, bounds.Y + 4.2f),
            ]);
            graphics.FillPolygon(ink,
            [
                new PointF(bounds.X + 13.4f, bounds.Y + 4.8f),
                new PointF(bounds.X + 12.3f, bounds.Y + 1.6f),
                new PointF(bounds.X + 10.0f, bounds.Y + 4.2f),
            ]);
            using var body = AppTheme.RoundedRect(
                new RectangleF(bounds.X + 5.1f, bounds.Y + 8.8f, 7.8f, 6.2f),
                2.6f);
            graphics.FillPath(ink, body);
            using var tail = new Pen(Color.FromArgb(24, 23, 23), 1.4f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
            };
            graphics.DrawArc(
                tail,
                bounds.X + 10.6f,
                bounds.Y + 9.2f,
                6.4f,
                5.4f,
                270,
                130);
            using var eye = new SolidBrush(Color.White);
            graphics.FillEllipse(eye, bounds.X + 6.8f, bounds.Y + 5.3f, 1.6f, 1.7f);
            graphics.FillEllipse(eye, bounds.X + 9.7f, bounds.Y + 5.3f, 1.6f, 1.7f);
            return;
        }

        if (Provider == SignInProvider.Email)
        {
            var envelope = new RectangleF(bounds.X + 0.5f, bounds.Y + 3.5f, bounds.Width - 1, 12);
            using var body = AppTheme.RoundedRect(envelope, 2);
            using var fill = new SolidBrush(Color.FromArgb(245, 158, 11));
            graphics.FillPath(fill, body);
            using var pen = new Pen(Color.White, 1.3f);
            var left = new PointF(envelope.Left + 3, envelope.Top + 3);
            var right = new PointF(envelope.Right - 3, envelope.Top + 3);
            var middle = new PointF(envelope.Left + envelope.Width / 2, envelope.Top + 8);
            graphics.DrawLines(pen, [left, middle, right]);
            return;
        }

        var rect = new RectangleF(bounds.X + 1, bounds.Y + 1, bounds.Width - 2, bounds.Height - 2);
        using var blue = new Pen(Color.FromArgb(66, 133, 244), 3.4f);
        using var green = new Pen(Color.FromArgb(52, 168, 83), 3.4f);
        using var yellow = new Pen(Color.FromArgb(251, 188, 5), 3.4f);
        using var red = new Pen(Color.FromArgb(234, 67, 53), 3.4f);
        graphics.DrawArc(blue, rect, -45, 90);
        graphics.DrawArc(green, rect, 45, 45);
        graphics.DrawArc(yellow, rect, 90, 55);
        graphics.DrawArc(red, rect, 145, 70);
        using var bar = new SolidBrush(Color.FromArgb(66, 133, 244));
        graphics.FillRectangle(
            bar,
            bounds.X + bounds.Width / 2f,
            bounds.Y + bounds.Height / 2f - 1.7f,
            bounds.Width / 2f,
            3.4f);
    }
}

internal sealed class PageDots : Control
{
    public PageDots()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        Size = new Size(80, 16);
        BackColor = Color.Transparent;
    }

    public int Count { get; set; } = 4;

    public int SelectedIndex { get; set; }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.Clear(Parent?.BackColor ?? AppTheme.HomeCanvas);
        const int dot = 6;
        const int gap = 10;
        var total = Count * dot + Math.Max(0, Count - 1) * gap;
        var x = (Width - total) / 2;
        for (var index = 0; index < Count; index++)
        {
            using var brush = new SolidBrush(
                index == SelectedIndex
                    ? Color.FromArgb(71, 85, 105)
                    : Color.FromArgb(209, 213, 219));
            eventArgs.Graphics.FillEllipse(brush, x, Height / 2 - dot / 2, dot, dot);
            x += dot + gap;
        }
    }
}

internal sealed class ConsentCheckBox : Control
{
    private bool hoveringLink;
    private bool pressedLink;
    private bool pressedBox;
    private Rectangle linkBounds;
    private bool @checked = true;

    public ConsentCheckBox()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        Height = 38;
        BackColor = Color.Transparent;
    }

    public bool Checked
    {
        get => @checked;
        set
        {
            if (@checked == value)
            {
                return;
            }

            @checked = value;
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string LineOne { get; set; } = string.Empty;

    public string LineTwoPrefix { get; set; } = string.Empty;

    public string LinkText { get; set; } = "Learn more";

    public event EventHandler? CheckedChanged;

    public event EventHandler? LearnMoreClicked;

    protected override void OnMouseMove(MouseEventArgs eventArgs)
    {
        var overLink = linkBounds.Contains(eventArgs.Location);
        if (overLink != hoveringLink)
        {
            hoveringLink = overLink;
            Cursor = overLink ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        base.OnMouseMove(eventArgs);
    }

    protected override void OnMouseLeave(EventArgs eventArgs)
    {
        hoveringLink = false;
        Cursor = Cursors.Default;
        Invalidate();
        base.OnMouseLeave(eventArgs);
    }

    protected override void OnMouseDown(MouseEventArgs eventArgs)
    {
        pressedLink = linkBounds.Contains(eventArgs.Location);
        pressedBox = !pressedLink;
        base.OnMouseDown(eventArgs);
    }

    protected override void OnMouseUp(MouseEventArgs eventArgs)
    {
        if (pressedLink && linkBounds.Contains(eventArgs.Location))
        {
            LearnMoreClicked?.Invoke(this, EventArgs.Empty);
        }
        else if (pressedBox && ClientRectangle.Contains(eventArgs.Location))
        {
            Checked = !Checked;
        }

        pressedLink = false;
        pressedBox = false;
        base.OnMouseUp(eventArgs);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Parent?.BackColor ?? AppTheme.HomeCanvas);
        var box = new Rectangle(0, 2, 16, 16);
        using (var path = AppTheme.RoundedRect(box, 3))
        using (var fill = new SolidBrush(Checked ? AppTheme.HomeAccent : Color.White))
        {
            graphics.FillPath(fill, path);
            using var pen = new Pen(Checked ? AppTheme.HomeAccent : Color.FromArgb(156, 163, 175));
            graphics.DrawPath(pen, path);
        }

        if (Checked)
        {
            using var pen = new Pen(Color.White, 1.8f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
            };
            graphics.DrawLines(pen, [new PointF(4, 10), new PointF(7, 13), new PointF(12.5f, 6.5f)]);
        }

        var font = AppTheme.Font(8.4f);
        const int textLeft = 24;
        var width = Math.Max(40, Width - textLeft);
        TextRenderer.DrawText(
            graphics,
            LineOne,
            font,
            new Rectangle(textLeft, 0, width, 18),
            AppTheme.HomeMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(
            graphics,
            LineTwoPrefix,
            font,
            new Rectangle(textLeft, 18, width, 18),
            AppTheme.HomeMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        var prefixWidth = TextRenderer.MeasureText(
            graphics,
            LineTwoPrefix,
            font,
            new Size(width, 18),
            TextFormatFlags.Left | TextFormatFlags.NoPadding).Width;
        var linkX = textLeft + prefixWidth + 3;
        var linkWidth = TextRenderer.MeasureText(
            graphics,
            LinkText,
            font,
            new Size(width, 18),
            TextFormatFlags.Left | TextFormatFlags.NoPadding).Width;
        linkBounds = new Rectangle(linkX, 18, linkWidth, 18);
        TextRenderer.DrawText(
            graphics,
            LinkText,
            font,
            linkBounds,
            AppTheme.HomeAccent,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
    }
}

internal sealed class SidebarButton : Button
{
    private bool hovering;
    private bool selected;

    public SidebarButton(string glyph, string text)
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint,
            true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        Glyph = glyph;
        Text = text;
        Font = AppTheme.Font(10, FontStyle.Bold);
        Height = 44;
        Width = 210;
        Margin = new Padding(0, 0, 0, 4);
        TextAlign = ContentAlignment.MiddleLeft;
        Cursor = Cursors.Hand;
    }

    public string Glyph { get; set; }

    public bool Selected
    {
        get => selected;
        set
        {
            selected = value;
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

    protected override void OnEnabledChanged(EventArgs eventArgs)
    {
        Invalidate();
        base.OnEnabledChanged(eventArgs);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.Clear(AppTheme.Sidebar);
        var row = new Rectangle(0, 1, Width - 1, Height - 3);
        if (selected || hovering)
        {
            using var path = AppTheme.RoundedRect(row, 10);
            using var fill = new SolidBrush(selected ? AppTheme.SidebarSelected : AppTheme.SidebarRaised);
            eventArgs.Graphics.FillPath(fill, path);
        }

        if (selected)
        {
            using var accent = new SolidBrush(Color.FromArgb(56, 189, 248));
            eventArgs.Graphics.FillRectangle(accent, 0, 12, 3, Height - 24);
        }

        var foreground = !Enabled
            ? Color.FromArgb(100, 116, 139)
            : selected
                ? Color.White
                : hovering
                    ? Color.White
                    : AppTheme.SidebarText;
        using var iconFont = AppTheme.IconFont(14);
        TextRenderer.DrawText(
            eventArgs.Graphics,
            Glyph,
            iconFont,
            new Rectangle(18, 0, 30, Height),
            selected ? Color.FromArgb(125, 211, 252) : AppTheme.SidebarMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(
            eventArgs.Graphics,
            Text,
            Font,
            new Rectangle(54, 0, Width - 64, Height),
            foreground,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}

internal sealed class ActionTile : Control
{
    private bool hovering;

    public ActionTile(string glyph, string title, string subtitle, Color accent)
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        Glyph = glyph;
        Title = title;
        Subtitle = subtitle;
        Accent = accent;
        BackColor = Color.Transparent;
        Height = 96;
        Cursor = Cursors.Hand;
    }

    public string Glyph { get; set; }

    public string Title { get; set; }

    public string Subtitle { get; set; }

    public Color Accent { get; set; }

    public bool Selected { get; set; }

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

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.Clear(Parent?.BackColor ?? AppTheme.Canvas);
        var bounds = new RectangleF(0, 0, Width - 1, Height - 1);
        using var path = AppTheme.RoundedRect(bounds, 14);
        using var fill = new SolidBrush(hovering ? Color.FromArgb(249, 251, 255) : AppTheme.Surface);
        eventArgs.Graphics.FillPath(fill, path);
        using var border = new Pen(hovering ? Color.FromArgb(191, 219, 254) : AppTheme.Border);
        eventArgs.Graphics.DrawPath(border, path);

        var iconCircle = new Rectangle(16, 18, 44, 44);
        using var iconBack = new SolidBrush(Color.FromArgb(28, Accent));
        eventArgs.Graphics.FillEllipse(iconBack, iconCircle);
        using var iconFont = AppTheme.IconFont(17);
        TextRenderer.DrawText(
            eventArgs.Graphics,
            Glyph,
            iconFont,
            iconCircle,
            Accent,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

        TextRenderer.DrawText(
            eventArgs.Graphics,
            Title,
            AppTheme.Font(10.5f, FontStyle.Bold),
            new Rectangle(72, 23, Width - 96, 22),
            AppTheme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(
            eventArgs.Graphics,
            Subtitle,
            AppTheme.Font(8.8f),
            new Rectangle(72, 45, Width - 96, 34),
            AppTheme.Muted,
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        using var chevronFont = AppTheme.IconFont(9);
        TextRenderer.DrawText(
            eventArgs.Graphics,
            "\uE76C",
            chevronFont,
            new Rectangle(Width - 30, 0, 18, Height),
            hovering ? Accent : Color.FromArgb(148, 163, 184),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

internal sealed class DeviceRow : Control
{
    private bool hovering;
    private bool hoveringInfo;
    private bool online;

    public DeviceRow(
        RemoteApiClient.DeviceResponse device,
        string displayName,
        bool isCurrent,
        bool online)
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        Device = device;
        DisplayName = displayName;
        IsCurrent = isCurrent;
        this.online = online;
        Height = 56;
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
    }

    public event EventHandler? InfoClicked;

    public event EventHandler? RowClicked;

    public RemoteApiClient.DeviceResponse Device { get; private set; }

    public string DisplayName { get; }

    public bool IsCurrent { get; }

    public bool Online
    {
        get => online;
        set
        {
            if (online == value)
            {
                return;
            }

            online = value;
            Invalidate();
        }
    }

    public void UpdatePresence(RemoteApiClient.DeviceResponse device, bool online)
    {
        Device = device;
        Online = online;
    }

    public bool Selected { get; set; }

    public bool ShowInfo { get; set; } = true;

    private Rectangle InfoBounds => new(Width - 82, (Height - 20) / 2, 20, 20);

    protected override void OnMouseMove(MouseEventArgs eventArgs)
    {
        if (!hovering)
        {
            hovering = true;
            Invalidate();
        }

        var overInfo = ShowInfo && InfoBounds.Contains(eventArgs.Location);
        if (hoveringInfo != overInfo)
        {
            hoveringInfo = overInfo;
            Invalidate(InfoBounds);
        }

        base.OnMouseMove(eventArgs);
    }

    protected override void OnMouseLeave(EventArgs eventArgs)
    {
        hovering = false;
        hoveringInfo = false;
        Invalidate();
        base.OnMouseLeave(eventArgs);
    }

    protected override void OnMouseUp(MouseEventArgs eventArgs)
    {
        if (eventArgs.Button == MouseButtons.Left)
        {
            if (ShowInfo && InfoBounds.Contains(eventArgs.Location))
            {
                InfoClicked?.Invoke(this, EventArgs.Empty);
                base.OnMouseUp(eventArgs);
                return;
            }

            RowClicked?.Invoke(this, EventArgs.Empty);
        }

        base.OnMouseUp(eventArgs);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Parent?.BackColor ?? AppTheme.HomeCanvas);

        var bounds = new RectangleF(0, 0, Width - 1, Height - 1);
        using var path = AppTheme.RoundedRect(bounds, 8);
        using var fill = new SolidBrush(
            hovering ? Color.FromArgb(249, 250, 251) : Color.White);
        graphics.FillPath(fill, path);
        using var border = new Pen(Color.FromArgb(229, 231, 235));
        graphics.DrawPath(border, path);

        var icon = new Rectangle(16, 8, 40, 40);
        using var iconPath = AppTheme.RoundedRect(icon, 8);
        using var iconFill = new SolidBrush(AppTheme.HomeAccent);
        graphics.FillPath(iconFill, iconPath);
        using var iconFont = AppTheme.IconFont(13f);
        TextRenderer.DrawText(
            graphics,
            "\uE7F4",
            iconFont,
            icon,
            Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix);

        var nameTop = IsCurrent ? 8 : 17;
        using var nameFont = AppFonts.CreateSemibold(9.8f);
        TextRenderer.DrawText(
            graphics,
            DisplayName,
            nameFont,
            new Rectangle(72, nameTop, Math.Max(60, Width - (ShowInfo ? 190 : 104)), 22),
            AppTheme.HomeText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        if (IsCurrent)
        {
            using var subtitleFont = AppFonts.Create(8.3f);
            TextRenderer.DrawText(
                graphics,
                "This device",
                subtitleFont,
                new Rectangle(72, 29, Math.Max(60, Width - 190), 18),
                AppTheme.HomeMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
        else if (!Online)
        {
            using var statusFont = AppTheme.Font(7.6f);
            const string statusText = "Offline";
            var textSize = TextRenderer.MeasureText(
                graphics,
                statusText,
                statusFont,
                Size.Empty,
                TextFormatFlags.NoPrefix);
            var pillWidth = textSize.Width + 16;
            var pill = new Rectangle(
                Width - 100 - pillWidth,
                (Height - 22) / 2,
                pillWidth,
                22);
            using var pillPath = AppTheme.RoundedRect(pill, 4);
            using var pillPen = new Pen(Color.FromArgb(209, 213, 219));
            graphics.DrawPath(pillPen, pillPath);
            TextRenderer.DrawText(
                graphics,
                statusText,
                statusFont,
                pill,
                AppTheme.HomeMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix);
        }

        if (ShowInfo)
        {
            var info = InfoBounds;
            if (hoveringInfo)
            {
                using var infoHover = new SolidBrush(Color.FromArgb(243, 244, 246));
                graphics.FillEllipse(infoHover, info);
            }

            using var infoPen = new Pen(Color.FromArgb(203, 213, 225));
            graphics.DrawEllipse(infoPen, info);
            using var infoFont = AppTheme.Font(8.2f, FontStyle.Bold);
            TextRenderer.DrawText(
                graphics,
                "i",
                infoFont,
                info,
                AppTheme.HomeMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix);
        }

        if (!IsCurrent)
        {
            using var chevronFont = AppTheme.IconFont(8f);
            TextRenderer.DrawText(
                graphics,
                "\uE76C",
                chevronFont,
                new Rectangle(Width - 42, 0, 16, Height),
                Color.FromArgb(156, 163, 175),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix);
        }
    }
}
internal sealed class PillLabel : Control
{
    private Color pillColor = AppTheme.AccentSoft;
    private Color textColor = AppTheme.Accent;
    private Color borderColor = Color.Transparent;
    private int borderThickness;

    public PillLabel(string text)
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        Text = text;
        BackColor = Color.Transparent;
        Font = AppTheme.Font(8f, FontStyle.Bold);
        Height = 24;
        Width = 64;
    }

    public Color PillColor
    {
        get => pillColor;
        set
        {
            pillColor = value;
            Invalidate();
        }
    }

    public Color TextColor
    {
        get => textColor;
        set
        {
            textColor = value;
            Invalidate();
        }
    }

    public bool ShowDot { get; set; }

    public Color DotColor { get; set; } = Color.FromArgb(34, 197, 94);

    public Color BorderColor
    {
        get => borderColor;
        set
        {
            borderColor = value;
            Invalidate();
        }
    }

    public int BorderThickness
    {
        get => borderThickness;
        set
        {
            borderThickness = Math.Max(0, value);
            Invalidate();
        }
    }

    protected override void OnTextChanged(EventArgs eventArgs)
    {
        base.OnTextChanged(eventArgs);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.Clear(Parent?.BackColor ?? AppTheme.Canvas);
        using var path = AppTheme.RoundedRect(
            new RectangleF(0, 0, Width - 1, Height - 1),
            Height / 2f);
        using var fill = new SolidBrush(PillColor);
        eventArgs.Graphics.FillPath(fill, path);
        if (BorderThickness > 0 && BorderColor.A > 0)
        {
            using var border = new Pen(BorderColor, BorderThickness);
            eventArgs.Graphics.DrawPath(border, path);
        }

        if (ShowDot)
        {
            var dotSize = 7;
            var dot = new Rectangle(9, (Height - dotSize) / 2, dotSize, dotSize);
            using var dotBrush = new SolidBrush(DotColor);
            eventArgs.Graphics.FillEllipse(dotBrush, dot);
            TextRenderer.DrawText(
                eventArgs.Graphics,
                Text,
                Font,
                new Rectangle(dot.Right + 4, 0, Math.Max(1, Width - dot.Right - 6), Height),
                TextColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            return;
        }

        TextRenderer.DrawText(
            eventArgs.Graphics,
            Text,
            Font,
            ClientRectangle,
            TextColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

internal sealed class ToggleSwitch : CheckBox
{
    private readonly System.Windows.Forms.Timer animationTimer;
    private float knobPosition;
    private bool hovering;

    public ToggleSwitch()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint,
            true);
        AutoSize = false;
        Size = new Size(48, 26);
        Cursor = Cursors.Hand;
        Font = AppTheme.Font(9);
        animationTimer = new System.Windows.Forms.Timer { Interval = 16 };
        animationTimer.Tick += (_, _) => Animate();
        CheckedChanged += (_, _) => animationTimer.Start();
    }

    public Color OnColor { get; set; } = AppTheme.Accent;

    protected override void OnHandleCreated(EventArgs eventArgs)
    {
        base.OnHandleCreated(eventArgs);
        knobPosition = Checked ? 1f : 0f;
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

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.Clear(Parent?.BackColor ?? AppTheme.Surface);
        var target = Checked ? 1f : 0f;
        var track = new RectangleF(1, 1, Width - 2, Height - 2);
        using var trackPath = AppTheme.RoundedRect(track, track.Height / 2);
        var trackColor = !Enabled
            ? Color.FromArgb(226, 232, 240)
            : Checked
                ? OnColor
                : Color.FromArgb(248, 248, 248);
        using var trackBrush = new SolidBrush(trackColor);
        eventArgs.Graphics.FillPath(trackBrush, trackPath);
        if (Enabled && !Checked)
        {
            using var borderPen = new Pen(
                hovering ? Color.FromArgb(156, 163, 175) : Color.FromArgb(198, 198, 198),
                1f);
            eventArgs.Graphics.DrawPath(borderPen, trackPath);
        }

        var knobSize = Height - 10;
        var travel = Width - knobSize - 8;
        var knobX = 4 + (knobPosition * travel);
        var knob = new RectangleF(knobX, 5, knobSize, knobSize);
        using var knobBrush = new SolidBrush(
            Enabled
                ? Checked
                    ? Color.White
                    : Color.FromArgb(99, 99, 99)
                : Color.FromArgb(148, 163, 184));
        eventArgs.Graphics.FillEllipse(knobBrush, knob);
        if (Focused && ShowFocusCues)
        {
            ControlPaint.DrawFocusRectangle(
                eventArgs.Graphics,
                Rectangle.Inflate(ClientRectangle, -1, -1),
                AppTheme.Text,
                AppTheme.Surface);
        }

        if (Math.Abs(knobPosition - target) < 0.01f)
        {
            knobPosition = target;
        }
    }

    private void Animate()
    {
        var target = Checked ? 1f : 0f;
        var delta = target - knobPosition;
        if (Math.Abs(delta) < 0.04f)
        {
            knobPosition = target;
            animationTimer.Stop();
        }
        else
        {
            knobPosition += delta * 0.28f;
        }

        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            animationTimer.Dispose();
        }

        base.Dispose(disposing);
    }
}

internal sealed class ProgressTrack : Control
{
    private double value;

    public ProgressTrack()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;
        Height = 8;
    }

    public double Value
    {
        get => value;
        set
        {
            this.value = Math.Clamp(value, 0d, 1d);
            Invalidate();
        }
    }

    public Color TrackColor { get; set; } = AppTheme.Border;

    public Color FillColor { get; set; } = AppTheme.Accent;

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.Clear(Parent?.BackColor ?? AppTheme.Surface);
        var track = new RectangleF(0, 0, Width - 1, Height - 1);
        using var trackPath = AppTheme.RoundedRect(track, Height / 2f);
        using var trackBrush = new SolidBrush(TrackColor);
        eventArgs.Graphics.FillPath(trackBrush, trackPath);
        if (Value <= 0)
        {
            return;
        }

        var fillWidth = Math.Max(Height, track.Width * (float)Value);
        var fill = new RectangleF(0, 0, fillWidth, track.Height);
        using var fillPath = AppTheme.RoundedRect(fill, Height / 2f);
        using var fillBrush = new SolidBrush(FillColor);
        eventArgs.Graphics.FillPath(fillBrush, fillPath);
    }
}

internal sealed class GradientPanel : Panel
{
    private int cornerRadius = 18;

    public GradientPanel()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;
        Padding = new Padding(24);
    }

    public Color StartColor { get; set; } = Color.FromArgb(15, 32, 58);

    public Color EndColor { get; set; } = Color.FromArgb(21, 68, 116);

    public int CornerRadius
    {
        get => cornerRadius;
        set
        {
            cornerRadius = Math.Max(0, value);
            UpdateRegion();
            Invalidate();
        }
    }

    protected override void OnResize(EventArgs eventArgs)
    {
        base.OnResize(eventArgs);
        UpdateRegion();
    }

    protected override void OnPaintBackground(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.Clear(Parent?.BackColor ?? AppTheme.Canvas);
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new RectangleF(0, 0, Width - 1, Height - 1);
        using var path = AppTheme.RoundedRect(bounds, CornerRadius);
        using var gradient = new LinearGradientBrush(
            new RectangleF(0, 0, Math.Max(1, Width), Math.Max(1, Height)),
            StartColor,
            EndColor,
            18f);
        eventArgs.Graphics.FillPath(gradient, path);
    }

    private void UpdateRegion()
    {
        if (Width <= 0 || Height <= 0)
        {
            return;
        }

        using var path = AppTheme.RoundedRect(
            new RectangleF(0, 0, Width, Height),
            CornerRadius);
        var previous = Region;
        Region = new Region(path);
        previous?.Dispose();
    }
}

internal sealed class LightNavButton : Control
{
    private bool hovering;

    public LightNavButton(string glyph, string text)
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        Glyph = glyph;
        Text = text;
        Font = AppFonts.CreateSemibold(9.5f);
        Height = 36;
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
    }

    public string Glyph { get; set; }

    public int Indent { get; set; }

    public int IconSize { get; set; } = 20;

    private bool selected;

    public bool Selected
    {
        get => selected;
        set
        {
            if (selected == value)
            {
                return;
            }

            selected = value;
            Invalidate();
        }
    }

    public bool ShowStatusDot { get; set; } = true;

    public bool ShowSelectedAccent { get; set; }

    public Color StatusColor { get; set; } = Color.FromArgb(209, 213, 219);

    public Color? IconCircleColor { get; set; }

    public Color? IconBackgroundColor { get; set; }

    public Color? IconBorderColor { get; set; }

    public string Badge { get; set; } = string.Empty;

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

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.Clear(Parent?.BackColor ?? AppTheme.HomeSidebar);
        if (Selected || hovering)
        {
            using var path = AppTheme.RoundedRect(
                new RectangleF(8, 1, Width - 9, Height - 2),
                6);
            using var fill = new SolidBrush(Selected ? AppTheme.HomeSelected : AppTheme.HomeHover);
            eventArgs.Graphics.FillPath(fill, path);
        }

        if (Selected && ShowSelectedAccent)
        {
            using var accent = new SolidBrush(AppTheme.HomeAccent);
            using var accentPath = AppTheme.RoundedRect(
                new RectangleF(0, 2, 4, Height - 4),
                2);
            eventArgs.Graphics.FillPath(accent, accentPath);
        }

        const int baseTextLeft = 78;
        var indent = Math.Max(0, Indent);
        var iconSize = Math.Max(16, IconSize);
        var iconLeft = 44 - (iconSize - 20) / 2 + indent;
        var iconBounds = new Rectangle(iconLeft, Height / 2 - iconSize / 2, iconSize, iconSize);
        if (ShowStatusDot)
        {
            var dot = new Rectangle(28 + indent, Height / 2 - 3, 7, 7);
            using var dotBrush = new SolidBrush(StatusColor);
            eventArgs.Graphics.FillEllipse(dotBrush, dot);
        }

        if (IconCircleColor is Color circleColor)
        {
            using var circle = new SolidBrush(circleColor);
            eventArgs.Graphics.FillEllipse(circle, iconBounds);
            using var glyphFont = AppTheme.IconFont(9.5f);
            TextRenderer.DrawText(
                eventArgs.Graphics,
                Glyph,
                glyphFont,
                iconBounds,
                Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix);
        }
        else if (IconBackgroundColor is Color squareColor || IconBorderColor is Color squareBorder)
        {
            using var squarePath = AppTheme.RoundedRect(iconBounds, 5);
            if (IconBackgroundColor is Color squareFill)
            {
                using var squareBrush = new SolidBrush(squareFill);
                eventArgs.Graphics.FillPath(squareBrush, squarePath);
            }
            else
            {
                using var squarePen = new Pen(
                    IconBorderColor ?? Color.FromArgb(203, 213, 225));
                eventArgs.Graphics.DrawPath(squarePen, squarePath);
            }

            using var iconFont = AppTheme.IconFont(iconSize >= 22 ? 10.5f : 9f);
            TextRenderer.DrawText(
                eventArgs.Graphics,
                Glyph,
                iconFont,
                iconBounds,
                IconBackgroundColor is not null ? Color.White : AppTheme.HomeMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix);
        }
        else
        {
            using var iconFont = AppTheme.IconFont(11.5f);
            TextRenderer.DrawText(
                eventArgs.Graphics,
                Glyph,
                iconFont,
                iconBounds,
                ShowStatusDot ? StatusColor : AppTheme.HomeAccent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix);
        }

        var textLeft = baseTextLeft + indent;
        TextRenderer.DrawText(
            eventArgs.Graphics,
            Text,
            Font,
            new Rectangle(textLeft, 0, Math.Max(40, Width - textLeft - 8), Height),
            AppTheme.HomeText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}

internal sealed class HomeActionButton : Control
{
    private bool hovering;

    public HomeActionButton(string glyph, string text)
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        Glyph = glyph;
        Text = text;
        Font = AppTheme.Font(9.2f);
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
    }

    public string Glyph { get; set; }

    public string Badge { get; set; } = string.Empty;

    public string SuffixGlyph { get; set; } = string.Empty;

    public bool ShowSeparator { get; set; } = true;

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

    protected override void OnEnabledChanged(EventArgs eventArgs)
    {
        Invalidate();
        base.OnEnabledChanged(eventArgs);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.Clear(Parent?.BackColor ?? AppTheme.Surface);
        if (hovering && Enabled)
        {
            using var fill = new SolidBrush(AppTheme.HomeHover);
            eventArgs.Graphics.FillRectangle(fill, ClientRectangle);
        }

        var foreground = Enabled ? AppTheme.HomeText : Color.FromArgb(156, 163, 175);
        using var iconFont = AppTheme.IconFont(11f);
        if (string.IsNullOrEmpty(Text))
        {
            TextRenderer.DrawText(
                eventArgs.Graphics,
                Glyph,
                iconFont,
                ClientRectangle,
                AppTheme.HomeMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix);
        }
        else
        {
            var textSize = TextRenderer.MeasureText(
                eventArgs.Graphics,
                Text,
                Font,
                Size.Empty,
                TextFormatFlags.NoPrefix);
            const int startX = 18;
            var iconRect = new Rectangle(startX, 0, 24, Height);
            TextRenderer.DrawText(
                eventArgs.Graphics,
                Glyph,
                iconFont,
                iconRect,
                Enabled ? AppTheme.HomeMuted : Color.FromArgb(209, 213, 219),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix);
            var textLeft = iconRect.Right + 8;
            var textRect = new Rectangle(textLeft, 0, textSize.Width + 2, Height);
            TextRenderer.DrawText(
                eventArgs.Graphics,
                Text,
                Font,
                textRect,
                foreground,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix);
            var nextLeft = textRect.Right;
            if (!string.IsNullOrEmpty(Badge))
            {
                var badge = new Rectangle(nextLeft + 6, Height / 2 - 7, 30, 14);
                using var badgePath = AppTheme.RoundedRect(badge, 4);
                using var badgeFill = new SolidBrush(Color.FromArgb(219, 234, 254));
                eventArgs.Graphics.FillPath(badgeFill, badgePath);
                using var badgeFont = AppTheme.Font(6.2f, FontStyle.Bold);
                TextRenderer.DrawText(
                    eventArgs.Graphics,
                    Badge,
                    badgeFont,
                    badge,
                    AppTheme.HomeAccent,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.NoPrefix);
                nextLeft = badge.Right;
            }

            if (!string.IsNullOrEmpty(SuffixGlyph))
            {
                using var suffixFont = AppTheme.IconFont(7.5f);
                TextRenderer.DrawText(
                    eventArgs.Graphics,
                    SuffixGlyph,
                    suffixFont,
                    new Rectangle(nextLeft + 4, 0, 12, Height),
                    AppTheme.HomeMuted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.NoPrefix);
            }
        }

        if (ShowSeparator)
        {
            using var pen = new Pen(AppTheme.HomeBorder);
            eventArgs.Graphics.DrawLine(pen, Width - 1, 12, Width - 1, Height - 12);
        }
    }
}

internal sealed class DashedPanel : Panel
{
    public DashedPanel()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint,
            true);
        BackColor = AppTheme.HomeCanvas;
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        base.OnPaint(eventArgs);
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new RectangleF(1, 1, Width - 3, Height - 3);
        using var path = AppTheme.RoundedRect(bounds, 8);
        using var pen = new Pen(AppTheme.HomeBorder, 1.4f)
        {
            DashStyle = DashStyle.Dash,
        };
        eventArgs.Graphics.DrawPath(pen, path);
    }
}

internal sealed class AddLauncher : Control
{
    private bool hovering;

    public AddLauncher()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        Size = new Size(110, 92);
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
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

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.Clear(Parent?.BackColor ?? AppTheme.HomeCanvas);
        var circle = new Rectangle(Width / 2 - 23, 6, 46, 46);
        using var fill = new SolidBrush(
            hovering ? AppTheme.HomeSelected : Color.FromArgb(238, 240, 243));
        eventArgs.Graphics.FillEllipse(fill, circle);
        using var iconFont = AppTheme.IconFont(13f);
        TextRenderer.DrawText(
            eventArgs.Graphics,
            "\uE710",
            iconFont,
            circle,
            AppTheme.HomeMuted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(
            eventArgs.Graphics,
            "Add",
            AppTheme.Font(8.6f),
            new Rectangle(0, 60, Width, 24),
            AppTheme.HomeMuted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix);
    }
}

internal sealed class LightSectionHeader : Control
{
    public LightSectionHeader(string glyph, string text)
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        Glyph = glyph;
        Text = text;
        Font = AppFonts.CreateSemibold(10f);
        Height = 44;
        BackColor = Color.Transparent;
    }

    public string Glyph { get; set; }

    private bool collapsed;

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

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.Clear(Parent?.BackColor ?? AppTheme.HomeSidebar);
        using var iconFont = AppTheme.IconFont(12f);
        TextRenderer.DrawText(
            eventArgs.Graphics,
            Glyph,
            iconFont,
            new Rectangle(17, 0, 24, Height),
            AppTheme.HomeMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(
            eventArgs.Graphics,
            Text,
            Font,
            new Rectangle(44, 0, Width - 76, Height),
            AppTheme.HomeText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        using var chevronFont = AppTheme.IconFont(8.5f);
        TextRenderer.DrawText(
            eventArgs.Graphics,
            Collapsed ? "\uE70D" : "\uE70E",
            chevronFont,
            new Rectangle(Width - 32, 0, 16, Height),
            AppTheme.HomeMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

internal sealed class QuickLaunchTile : Control
{
    private bool hovering;

    public QuickLaunchTile(string glyph, string text, bool isAdd)
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        Glyph = glyph;
        Text = text;
        IsAdd = isAdd;
        Size = new Size(116, 92);
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
    }

    public string Glyph { get; set; }

    public bool IsAdd { get; }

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

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.Clear(Parent?.BackColor ?? AppTheme.HomeCanvas);
        var bounds = new RectangleF(1, 1, Width - 3, Height - 3);
        using var path = AppTheme.RoundedRect(bounds, 10);
        using var fill = new SolidBrush(hovering ? AppTheme.HomeHover : AppTheme.Surface);
        eventArgs.Graphics.FillPath(fill, path);
        using var border = new Pen(
            hovering || IsAdd ? AppTheme.HomeAccent : AppTheme.HomeBorder,
            1f);
        if (IsAdd)
        {
            border.DashStyle = DashStyle.Dash;
        }
        eventArgs.Graphics.DrawPath(border, path);

        var circle = new Rectangle(Width / 2 - 18, 20, 36, 36);
        using var circleBrush = new SolidBrush(
            IsAdd ? Color.FromArgb(239, 246, 255) : Color.FromArgb(232, 241, 252));
        eventArgs.Graphics.FillEllipse(circleBrush, circle);
        using var iconFont = AppTheme.IconFont(13f);
        TextRenderer.DrawText(
            eventArgs.Graphics,
            Glyph,
            iconFont,
            circle,
            AppTheme.HomeAccent,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(
            eventArgs.Graphics,
            Text,
            AppTheme.Font(8.6f),
            new Rectangle(6, 60, Width - 12, 24),
            AppTheme.HomeText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}

internal sealed class AvatarControl : Control
{
    public AvatarControl()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        Size = new Size(38, 38);
        BackColor = Color.Transparent;
    }

    public string Initials { get; set; } = string.Empty;

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.Clear(Parent?.BackColor ?? AppTheme.HomeSidebar);
        var circle = new Rectangle(1, 1, Width - 3, Height - 3);
        if (string.IsNullOrWhiteSpace(Initials))
        {
            using var background = new SolidBrush(Color.FromArgb(228, 231, 235));
            eventArgs.Graphics.FillEllipse(background, circle);
            using var glyphFont = AppTheme.IconFont(15f);
            TextRenderer.DrawText(
                eventArgs.Graphics,
                "\uE77B",
                glyphFont,
                circle,
                Color.FromArgb(148, 163, 184),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix);
            return;
        }

        using var gradient = new LinearGradientBrush(
            circle,
            Color.FromArgb(37, 99, 235),
            Color.FromArgb(124, 58, 237),
            35f);
        eventArgs.Graphics.FillEllipse(gradient, circle);
        using var font = AppTheme.Font(9f, FontStyle.Bold);
        TextRenderer.DrawText(
            eventArgs.Graphics,
            Initials,
            font,
            circle,
            Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix);
    }
}

internal sealed class CaptionButton : Control
{
    private bool hovering;

    public CaptionButton(string glyph, bool closeButton)
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        Glyph = glyph;
        CloseButton = closeButton;
        Size = new Size(46, 48);
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
    }

    public string Glyph { get; set; }

    public bool CloseButton { get; }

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

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.Clear(Parent?.BackColor ?? AppTheme.HomeSidebar);
        if (hovering)
        {
            using var fill = new SolidBrush(
                CloseButton ? Color.FromArgb(232, 17, 35) : AppTheme.HomeHover);
            eventArgs.Graphics.FillRectangle(fill, ClientRectangle);
        }

        using var font = AppTheme.IconFont(9.5f);
        TextRenderer.DrawText(
            eventArgs.Graphics,
            Glyph,
            font,
            ClientRectangle,
            hovering && CloseButton ? Color.White : Color.FromArgb(55, 65, 81),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix);
    }
}

internal sealed class GetStartedIllustration : Control
{
    public GetStartedIllustration()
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
        var scale = Math.Min(Width / 400f, Height / 250f);
        graphics.TranslateTransform(
            (Width - 400f * scale) / 2f,
            (Height - 250f * scale) / 2f);
        graphics.ScaleTransform(scale, scale);

        using var accent = new SolidBrush(Color.FromArgb(37, 99, 235));
        using var accentLight = new SolidBrush(Color.FromArgb(96, 165, 250));
        using var soft = new SolidBrush(Color.FromArgb(219, 234, 254));
        using var pale = new SolidBrush(Color.FromArgb(239, 246, 255));
        using var white = new SolidBrush(Color.White);
        using var navy = new SolidBrush(Color.FromArgb(15, 42, 90));
        using var green = new SolidBrush(Color.FromArgb(22, 163, 74));
        using var greenSoft = new SolidBrush(Color.FromArgb(220, 252, 231));
        using var gray = new SolidBrush(Color.FromArgb(203, 213, 225));
        using var orange = new SolidBrush(Color.FromArgb(251, 146, 60));
        using var purple = new SolidBrush(Color.FromArgb(139, 92, 246));

        // Decorative sparkles.
        graphics.FillPolygon(orange, [new PointF(268, 12), new PointF(278, 20), new PointF(266, 22)]);
        graphics.FillPolygon(accentLight, [new PointF(238, 30), new PointF(246, 38), new PointF(236, 40)]);
        graphics.FillPolygon(purple, [new PointF(358, 92), new PointF(361, 100), new PointF(369, 103), new PointF(361, 106), new PointF(358, 114), new PointF(355, 106), new PointF(347, 103), new PointF(355, 100)]);
        graphics.FillPolygon(purple, [new PointF(20, 62), new PointF(22, 68), new PointF(28, 70), new PointF(22, 72), new PointF(20, 78), new PointF(18, 72), new PointF(12, 70), new PointF(18, 68)]);
        graphics.FillEllipse(accentLight, 30, 112, 7, 7);
        graphics.FillEllipse(accentLight, 366, 188, 7, 7);

        // Green connection swoosh between the phone and monitor.
        using (var swoosh = new Pen(Color.FromArgb(22, 163, 74), 2.4f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        })
        {
            graphics.DrawBezier(swoosh, 100, 118, 116, 96, 136, 96, 150, 104);
        }
        graphics.FillEllipse(green, 92, 108, 9, 9);
        graphics.FillEllipse(green, 148, 100, 8, 8);

        // Monitor shadow, stand, and body.
        using (var shadow = new SolidBrush(Color.FromArgb(20, 15, 23, 42)))
        {
            graphics.FillEllipse(shadow, 142, 216, 178, 12);
        }
        using (var stand = AppTheme.RoundedRect(new RectangleF(211, 188, 30, 20), 4))
        {
            graphics.FillPath(navy, stand);
        }
        using (var basePath = AppTheme.RoundedRect(new RectangleF(174, 204, 104, 10), 5))
        {
            graphics.FillPath(navy, basePath);
        }
        var monitor = new RectangleF(94, 22, 264, 172);
        using (var path = AppTheme.RoundedRect(monitor, 12))
        using (var fill = new LinearGradientBrush(
            monitor,
            Color.FromArgb(17, 45, 96),
            Color.FromArgb(30, 64, 175),
            105f))
        {
            graphics.FillPath(fill, path);
        }
        var screen = new RectangleF(103, 31, 246, 154);
        using (var path = AppTheme.RoundedRect(screen, 5))
        using (var fill = new LinearGradientBrush(
            screen,
            Color.FromArgb(232, 241, 255),
            Color.FromArgb(203, 225, 253),
            20f))
        {
            graphics.FillPath(fill, path);
        }

        // App window on the monitor screen.
        var window = new RectangleF(146, 46, 174, 122);
        using (var path = AppTheme.RoundedRect(window, 5))
        {
            graphics.FillPath(white, path);
        }
        using (var header = new SolidBrush(Color.FromArgb(232, 241, 255)))
        using (var path = AppTheme.RoundedRect(new RectangleF(146, 46, 174, 22), 5))
        {
            graphics.FillPath(header, path);
            graphics.FillRectangle(header, 146, 58, 174, 10);
        }
        graphics.FillEllipse(accent, 153, 52, 8, 8);
        graphics.FillRectangle(soft, 165, 53, 34, 4);
        graphics.FillEllipse(gray, 300, 52, 3, 3);
        graphics.FillEllipse(gray, 306, 52, 3, 3);
        graphics.FillEllipse(gray, 312, 52, 3, 3);

        using (var sidebar = AppTheme.RoundedRect(new RectangleF(154, 75, 34, 83), 3))
        {
            graphics.FillPath(pale, sidebar);
        }
        graphics.FillRectangle(soft, 160, 82, 22, 4);
        graphics.FillRectangle(soft, 160, 91, 18, 4);
        graphics.FillRectangle(soft, 160, 100, 21, 4);
        graphics.FillRectangle(soft, 160, 109, 15, 4);

        var preview = new RectangleF(195, 75, 116, 48);
        using (var path = AppTheme.RoundedRect(preview, 3))
        using (var fill = new LinearGradientBrush(
            preview,
            Color.FromArgb(37, 99, 235),
            Color.FromArgb(14, 165, 233),
            35f))
        {
            graphics.FillPath(fill, path);
        }
        using (var swirl = new Pen(Color.FromArgb(125, 211, 252), 2f))
        {
            graphics.DrawArc(swirl, 208, 80, 52, 38, 200, 220);
            graphics.DrawArc(swirl, 230, 78, 38, 28, 160, 180);
        }
        graphics.FillEllipse(white, 214, 82, 12, 12);
        graphics.FillEllipse(white, 231, 89, 8, 8);
        graphics.FillEllipse(white, 246, 96, 6, 6);

        graphics.FillRectangle(soft, 195, 132, 70, 5);
        graphics.FillRectangle(gray, 195, 143, 46, 5);
        using (var action = AppTheme.RoundedRect(new RectangleF(195, 154, 48, 12), 6))
        {
            graphics.FillPath(accent, action);
        }
        graphics.FillRectangle(white, 201, 158, 26, 3);

        // Phone in front of the monitor.
        using (var shadow = new SolidBrush(Color.FromArgb(20, 15, 23, 42)))
        {
            graphics.FillEllipse(shadow, 30, 226, 92, 10);
        }
        var phone = new RectangleF(30, 98, 84, 138);
        using (var path = AppTheme.RoundedRect(phone, 13))
        {
            graphics.FillPath(white, path);
            using var border = new Pen(Color.FromArgb(59, 130, 246), 2.4f);
            graphics.DrawPath(border, path);
        }
        graphics.FillEllipse(gray, 61, 104, 20, 4);
        var phoneScreen = new RectangleF(38, 112, 68, 114);
        using (var path = AppTheme.RoundedRect(phoneScreen, 7))
        using (var fill = new LinearGradientBrush(
            phoneScreen,
            Color.White,
            Color.FromArgb(239, 246, 255),
            45f))
        {
            graphics.FillPath(fill, path);
        }
        using (var card = AppTheme.RoundedRect(new RectangleF(45, 120, 54, 24), 4))
        {
            graphics.FillPath(soft, card);
        }
        graphics.FillEllipse(accent, 50, 126, 11, 11);
        graphics.FillRectangle(accent, 53, 129, 5, 2);
        graphics.FillRectangle(accent, 53, 132, 5, 1);
        graphics.FillRectangle(white, 55, 128, 3, 5);
        graphics.FillRectangle(accentLight, 65, 128, 26, 3);
        graphics.FillRectangle(accentLight, 65, 134, 18, 3);
        graphics.FillRectangle(gray, 45, 154, 54, 5);
        graphics.FillRectangle(gray, 45, 165, 44, 5);
        graphics.FillRectangle(gray, 45, 176, 50, 5);
        using (var row = AppTheme.RoundedRect(new RectangleF(45, 190, 54, 22), 4))
        {
            graphics.FillPath(greenSoft, row);
        }
        graphics.FillEllipse(green, 50, 195, 12, 12);
        using (var check = new Pen(Color.White, 1.8f))
        {
            graphics.DrawLines(check, [new PointF(53, 201), new PointF(55.5f, 203.5f), new PointF(59, 198)]);
        }
        graphics.FillRectangle(gray, 66, 197, 28, 4);
        graphics.FillRectangle(gray, 66, 204, 20, 3);

        // Document badge.
        using (var shadow = new SolidBrush(Color.FromArgb(24, 37, 99, 235)))
        {
            graphics.FillEllipse(shadow, 57, 26, 52, 52);
        }
        graphics.FillEllipse(white, 54, 20, 50, 50);
        using (var card = AppTheme.RoundedRect(new RectangleF(66, 30, 26, 30), 5))
        {
            graphics.FillPath(accent, card);
        }
        graphics.FillRectangle(white, 71, 36, 16, 3);
        graphics.FillRectangle(white, 71, 42, 11, 3);
        graphics.FillRectangle(white, 71, 51, 14, 2);
        graphics.FillEllipse(green, 84, 50, 13, 13);
        using (var check = new Pen(Color.White, 1.7f))
        {
            graphics.DrawLines(check, [new PointF(87, 56.5f), new PointF(89.5f, 59), new PointF(93, 54)]);
        }

        // User badge.
        graphics.FillEllipse(white, 289, 18, 46, 46);
        graphics.FillEllipse(accent, 300, 27, 24, 24);
        graphics.FillEllipse(white, 306, 32, 6, 6);
        using (var body = AppTheme.RoundedRect(new RectangleF(304, 39, 16, 10), 5))
        {
            graphics.FillPath(white, body);
        }
        graphics.FillEllipse(green, 321, 48, 13, 13);
        using (var check = new Pen(Color.White, 1.7f))
        {
            graphics.DrawLines(check, [new PointF(324, 54.5f), new PointF(326.5f, 57), new PointF(330, 52)]);
        }

        // Security shield badge.
        using (var shadow = new SolidBrush(Color.FromArgb(24, 22, 163, 74)))
        {
            graphics.FillEllipse(shadow, 325, 148, 52, 52);
        }
        graphics.FillEllipse(white, 322, 144, 50, 50);
        graphics.FillEllipse(greenSoft, 330, 152, 34, 34);
        using (var shield = new GraphicsPath())
        {
            shield.AddPolygon(
            [
                new PointF(347, 158),
                new PointF(356, 162),
                new PointF(355, 172),
                new PointF(347, 179),
                new PointF(339, 172),
                new PointF(338, 162),
            ]);
            graphics.FillPath(green, shield);
        }
        using (var check = new Pen(Color.White, 1.9f))
        {
            graphics.DrawLines(check, [new PointF(342, 168), new PointF(345.5f, 172), new PointF(352, 164)]);
        }
    }
}

internal sealed class BusySpinner : Control
{
    private readonly System.Windows.Forms.Timer timer;
    private float angle;

    public BusySpinner()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;
        Size = new Size(22, 22);
        timer = new System.Windows.Forms.Timer { Interval = 40 };
        timer.Tick += (_, _) =>
        {
            angle = (angle + 18) % 360;
            Invalidate();
        };
    }

    public bool Active
    {
        get => timer.Enabled;
        set
        {
            timer.Enabled = value;
            Visible = value;
            Invalidate();
        }
    }

    public Color SpinnerColor { get; set; } = AppTheme.Accent;

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.Clear(Parent?.BackColor ?? AppTheme.Canvas);
        using var pen = new Pen(Color.FromArgb(50, SpinnerColor), 3f);
        var rect = new RectangleF(3, 3, Width - 7, Height - 7);
        eventArgs.Graphics.DrawArc(pen, rect, angle, 270);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
        }

        base.Dispose(disposing);
    }
}
