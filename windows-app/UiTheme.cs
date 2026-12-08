#pragma warning disable WFO1000

using System.Drawing.Drawing2D;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal static class AppTheme
{
    public static readonly Color Canvas = Color.FromArgb(243, 246, 251);
    public static readonly Color Surface = Color.White;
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

        if (Focused && ShowFocusCues && Enabled)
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
                _ => (Color.FromArgb(203, 213, 225), Color.White, Color.Transparent),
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
                hovering ? Color.FromArgb(30, 100, 116, 139) : Color.Transparent,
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
    private bool selected;

    public DeviceRow(RemoteApiClient.DeviceResponse device, string role)
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        Device = device;
        Role = role;
        Height = 70;
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
    }

    public RemoteApiClient.DeviceResponse Device { get; }

    public string Role { get; }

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
        var bounds = new RectangleF(0, 0, Width - 1, Height - 1);
        using var path = AppTheme.RoundedRect(bounds, 12);
        var background = Selected
            ? Color.FromArgb(239, 246, 255)
            : hovering
                ? AppTheme.SurfaceAlt
                : AppTheme.Surface;
        using var fill = new SolidBrush(background);
        eventArgs.Graphics.FillPath(fill, path);
        using var border = new Pen(Selected ? Color.FromArgb(147, 197, 253) : AppTheme.Border);
        eventArgs.Graphics.DrawPath(border, path);

        var avatar = new Rectangle(12, 15, 40, 40);
        using var avatarBack = new SolidBrush(Selected ? AppTheme.AccentSoft : Color.FromArgb(241, 245, 249));
        eventArgs.Graphics.FillEllipse(avatarBack, avatar);
        using var avatarFont = AppTheme.Font(11, FontStyle.Bold);
        TextRenderer.DrawText(
            eventArgs.Graphics,
            Initials(Device.Name),
            avatarFont,
            avatar,
            Selected ? AppTheme.Accent : AppTheme.Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

        TextRenderer.DrawText(
            eventArgs.Graphics,
            Device.Name,
            AppTheme.Font(9.6f, FontStyle.Bold),
            new Rectangle(64, 12, Width - 110, 22),
            AppTheme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(
            eventArgs.Graphics,
            $"Terakhir aktif {Device.LastSeenAt.ToLocalTime():g}",
            AppTheme.Font(8.5f),
            new Rectangle(64, 35, Width - 110, 20),
            AppTheme.Muted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        var roleText = Role;
        using var roleFont = AppTheme.Font(7.8f, FontStyle.Bold);
        var roleSize = TextRenderer.MeasureText(roleText, roleFont);
        var roleRect = new Rectangle(Width - roleSize.Width - 44, 24, roleSize.Width + 18, 23);
        using var rolePath = AppTheme.RoundedRect(roleRect, 11);
        using var roleBack = new SolidBrush(
            Role == "Host" ? AppTheme.AccentSoft : AppTheme.CyanSoft);
        eventArgs.Graphics.FillPath(roleBack, rolePath);
        TextRenderer.DrawText(
            eventArgs.Graphics,
            roleText,
            roleFont,
            roleRect,
            Role == "Host" ? AppTheme.Accent : Color.FromArgb(14, 116, 144),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

        using var chevronFont = AppTheme.IconFont(10);
        TextRenderer.DrawText(
            eventArgs.Graphics,
            "\uE76C",
            chevronFont,
            new Rectangle(Width - 30, 0, 16, Height),
            Selected ? AppTheme.Accent : Color.FromArgb(148, 163, 184),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    private static string Initials(string name)
    {
        var words = name.Split(
            [' ', '(', ')', '-'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0)
        {
            return "?";
        }

        return string.Concat(words.Take(2).Select(word => char.ToUpperInvariant(word[0])));
    }
}

internal sealed class PillLabel : Control
{
    private Color pillColor = AppTheme.AccentSoft;
    private Color textColor = AppTheme.Accent;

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
        Font = AppTheme.Font(8.2f, FontStyle.Bold);
        Height = 26;
        Width = 110;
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
        var track = new RectangleF(1, 3, Width - 2, Height - 6);
        using var trackPath = AppTheme.RoundedRect(track, track.Height / 2);
        var trackColor = !Enabled
            ? Color.FromArgb(226, 232, 240)
            : Checked
                ? AppTheme.Accent
                : hovering
                    ? Color.FromArgb(203, 213, 225)
                    : Color.FromArgb(203, 213, 225);
        using var trackBrush = new SolidBrush(trackColor);
        eventArgs.Graphics.FillPath(trackBrush, trackPath);

        var knobSize = Height - 10;
        var travel = Width - knobSize - 8;
        var knobX = 4 + (knobPosition * travel);
        var knob = new RectangleF(knobX, 5, knobSize, knobSize);
        using var knobBrush = new SolidBrush(Enabled ? Color.White : Color.FromArgb(248, 250, 252));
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
