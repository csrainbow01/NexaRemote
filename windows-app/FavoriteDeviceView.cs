using System.Drawing.Drawing2D;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class FavoriteDeviceView : UserControl
{
    private static readonly Color Canvas = Color.FromArgb(248, 251, 253);
    private readonly AppPreferences preferences;
    private readonly Func<AppPreferences, string?> savePreferences;
    private readonly Action<FavoriteDevice> connectRequested;
    private readonly FlowLayoutPanel list;
    private readonly FavoriteEmptyState emptyState;
    private readonly RoundedPanel toast;
    private readonly Label toastLabel;
    private readonly System.Windows.Forms.Timer toastTimer;

    public FavoriteDeviceView(
        AppPreferences preferences,
        Func<AppPreferences, string?> savePreferences,
        Action<FavoriteDevice> connectRequested)
    {
        this.preferences = preferences;
        this.savePreferences = savePreferences;
        this.connectRequested = connectRequested;
        BackColor = Canvas;
        Dock = DockStyle.Fill;
        Font = AppTheme.Font(10);

        list = new FlowLayoutPanel
        {
            AutoScroll = true,
            BackColor = Canvas,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            Margin = Padding.Empty,
            Padding = new Padding(0, 1, 0, 8),
            WrapContents = false,
        };
        list.Resize += (_, _) => UpdateRowWidths();
        Controls.Add(list);

        emptyState = new FavoriteEmptyState
        {
            BackColor = Canvas,
            Dock = DockStyle.Fill,
        };
        Controls.Add(emptyState);
        emptyState.BringToFront();

        toast = new RoundedPanel
        {
            BackColor = Color.FromArgb(24, 30, 40),
            BorderThickness = 0,
            CornerRadius = 17,
            Padding = Padding.Empty,
            Size = new Size(210, 34),
            Visible = false,
        };
        toastLabel = new Label
        {
            AutoEllipsis = true,
            BackColor = Color.Transparent,
            Dock = DockStyle.Fill,
            Font = AppTheme.Font(9f),
            ForeColor = Color.White,
            TextAlign = ContentAlignment.MiddleCenter,
        };
        toast.Controls.Add(toastLabel);
        Controls.Add(toast);
        toast.BringToFront();
        toastTimer = new System.Windows.Forms.Timer { Interval = 2400 };
        toastTimer.Tick += (_, _) =>
        {
            toastTimer.Stop();
            toast.Visible = false;
        };

        Resize += (_, _) => LayoutToast();
        RefreshFavorites();
    }

    public void RefreshFavorites()
    {
        list.SuspendLayout();
        foreach (Control control in list.Controls.Cast<Control>().ToArray())
        {
            list.Controls.Remove(control);
            control.Dispose();
        }

        foreach (var favorite in preferences.FavoriteDevices)
        {
            var row = new FavoriteDeviceRow(
                favorite,
                Connect,
                Edit,
                Delete)
            {
                Margin = new Padding(0, 0, 0, 10),
            };
            list.Controls.Add(row);
        }

        list.ResumeLayout();
        UpdateRowWidths();
        var hasFavorites = preferences.FavoriteDevices.Count > 0;
        list.Visible = hasFavorites;
        emptyState.Visible = !hasFavorites;
    }

    public void AddFavorite()
    {
        var favorite = AddFavoriteDeviceDialog.Prompt(
            FindForm(),
            preferences.FavoriteDevices);
        if (favorite is null)
        {
            return;
        }

        preferences.FavoriteDevices.Add(favorite);
        var error = savePreferences(preferences);
        if (error is not null)
        {
            preferences.FavoriteDevices.Remove(favorite);
            ShowSaveError(error);
            return;
        }

        RefreshFavorites();
        ShowToast("Favorited Successfully");
    }

    private void Edit(FavoriteDevice favorite)
    {
        var index = preferences.FavoriteDevices.IndexOf(favorite);
        if (index < 0)
        {
            return;
        }

        var updated = AddFavoriteDeviceDialog.Prompt(
            FindForm(),
            preferences.FavoriteDevices,
            favorite);
        if (updated is null)
        {
            return;
        }

        preferences.FavoriteDevices[index] = updated;
        var error = savePreferences(preferences);
        if (error is not null)
        {
            preferences.FavoriteDevices[index] = favorite;
            ShowSaveError(error);
            return;
        }

        RefreshFavorites();
        ShowToast("Favorite updated");
    }

    private void Delete(FavoriteDevice favorite)
    {
        var owner = FindForm();
        var confirmation = owner is null
            ? MessageBox.Show(
                $"Delete \"{favorite.DisplayName}\"? This action cannot be undone.",
                "Delete Favorite Device",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning)
            : MessageBox.Show(
                owner,
                $"Delete \"{favorite.DisplayName}\"? This action cannot be undone.",
                "Delete Favorite Device",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
        if (confirmation != DialogResult.Yes)
        {
            return;
        }

        var index = preferences.FavoriteDevices.IndexOf(favorite);
        if (index < 0)
        {
            return;
        }

        preferences.FavoriteDevices.RemoveAt(index);
        var error = savePreferences(preferences);
        if (error is not null)
        {
            preferences.FavoriteDevices.Insert(index, favorite);
            ShowSaveError(error);
            return;
        }

        RefreshFavorites();
        ShowToast("Deleted");
    }

    private void Connect(FavoriteDevice favorite)
    {
        if (favorite.NormalizedDeviceId.Length != 9)
        {
            MessageBox.Show(
                FindForm(),
                "Enter a valid 9-digit Partner's Device ID.",
                "Favorite Device",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        connectRequested(favorite);
    }

    private void ShowSaveError(string error)
    {
        var owner = FindForm();
        var text = $"Could not save favorite devices.\n\n{error}";
        if (owner is null)
        {
            MessageBox.Show(
                text,
                "Favorite Device",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return;
        }

        MessageBox.Show(
            owner,
            text,
            "Favorite Device",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
    }

    private void ShowToast(string message)
    {
        toastLabel.Text = message;
        LayoutToast();
        toast.Visible = true;
        toast.BringToFront();
        toastTimer.Stop();
        toastTimer.Start();
    }

    private void LayoutToast()
    {
        toast.Location = new Point(
            Math.Max(0, (ClientSize.Width - toast.Width) / 2),
            Math.Max(0, ClientSize.Height - toast.Height - 20));
        toast.BringToFront();
    }

    private void UpdateRowWidths()
    {
        var scrollbar = list.VerticalScroll.Visible
            ? SystemInformation.VerticalScrollBarWidth
            : 0;
        var width = Math.Max(260, list.ClientSize.Width - scrollbar - 2);
        foreach (Control control in list.Controls)
        {
            control.Width = width;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            toastTimer.Stop();
            toastTimer.Dispose();
        }

        base.Dispose(disposing);
    }
}

internal sealed class FavoriteDeviceRow : Panel
{
    private static readonly Color BorderColor = Color.FromArgb(230, 235, 241);
    private static readonly Color HoverFill = Color.FromArgb(252, 254, 255);
    private static readonly Color IconFill = Color.FromArgb(234, 244, 254);
    private static readonly Color Accent = Color.FromArgb(59, 130, 246);
    private bool hovering;

    public FavoriteDeviceRow(
        FavoriteDevice favorite,
        Action<FavoriteDevice> connect,
        Action<FavoriteDevice> edit,
        Action<FavoriteDevice> delete)
    {
        BackColor = Color.White;
        DoubleBuffered = true;
        Height = 76;
        Cursor = Cursors.Hand;

        var icon = new RoundedPanel
        {
            BackColor = IconFill,
            BorderThickness = 0,
            CornerRadius = 8,
            Location = new Point(18, 18),
            Padding = Padding.Empty,
            Size = new Size(40, 40),
        };
        var glyph = new Label
        {
            BackColor = Color.Transparent,
            Dock = DockStyle.Fill,
            Font = AppTheme.IconFont(16f),
            ForeColor = Accent,
            Text = "\uE7F4",
            TextAlign = ContentAlignment.MiddleCenter,
        };
        icon.Controls.Add(glyph);
        Controls.Add(icon);

        var title = new Label
        {
            AutoEllipsis = true,
            BackColor = Color.Transparent,
            Font = AppFonts.CreateSemibold(10.1f),
            ForeColor = AppTheme.HomeText,
            Location = new Point(72, 15),
            Size = new Size(300, 21),
            Text = favorite.DisplayName,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        Controls.Add(title);

        var savedCode = string.IsNullOrWhiteSpace(favorite.VerificationCode)
            ? string.Empty
            : "  ·  Verification code saved";
        var subtitle = new Label
        {
            AutoEllipsis = true,
            BackColor = Color.Transparent,
            Font = AppTheme.Font(8.8f),
            ForeColor = AppTheme.Muted,
            Location = new Point(72, 38),
            Size = new Size(300, 19),
            Text = $"Device ID: {favorite.FormattedDeviceId}{savedCode}",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        Controls.Add(subtitle);

        var editButton = new FlatButton
        {
            AccessibleName = "Edit favorite device",
            CornerRadius = 5,
            Font = AppTheme.Font(9f),
            Glyph = "\uE70F",
            GlyphSize = 10.5f,
            Size = new Size(30, 30),
            Style = FlatButtonStyle.Ghost,
        };
        editButton.Click += (_, _) => edit(favorite);
        Controls.Add(editButton);

        var deleteButton = new FlatButton
        {
            AccessibleName = "Delete favorite device",
            CornerRadius = 5,
            Font = AppTheme.Font(9f),
            Glyph = "\uE74D",
            GlyphSize = 10.5f,
            Size = new Size(30, 30),
            Style = FlatButtonStyle.Ghost,
        };
        deleteButton.Click += (_, _) => delete(favorite);
        Controls.Add(deleteButton);

        var connectButton = new FlatButton
        {
            AccessibleName = $"Connect to {favorite.DisplayName}",
            CornerRadius = 5,
            Font = AppTheme.Font(8.8f),
            Size = new Size(88, 30),
            Style = FlatButtonStyle.Primary,
            Text = "Connect",
        };
        connectButton.Click += (_, _) => connect(favorite);
        Controls.Add(connectButton);

        Resize += (_, _) =>
        {
            connectButton.Location = new Point(Width - 18 - connectButton.Width, 23);
            deleteButton.Location = new Point(connectButton.Left - 8 - deleteButton.Width, 23);
            editButton.Location = new Point(deleteButton.Left - 2 - editButton.Width, 23);
            var textWidth = Math.Max(120, editButton.Left - 80);
            title.Width = textWidth;
            subtitle.Width = textWidth;
        };

        void OpenConnect(object? sender, EventArgs eventArgs) => connect(favorite);
        Click += OpenConnect;
        title.Click += OpenConnect;
        subtitle.Click += OpenConnect;
        icon.Click += OpenConnect;
        glyph.Click += OpenConnect;

        MouseEnter += (_, _) =>
        {
            hovering = true;
            Invalidate();
        };
        MouseLeave += (_, _) =>
        {
            if (!ClientRectangle.Contains(PointToClient(Cursor.Position)))
            {
                hovering = false;
                Invalidate();
            }
        };
        foreach (Control control in new Control[] { icon, glyph, title, subtitle })
        {
            control.Cursor = Cursors.Hand;
        }
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = AppTheme.RoundedRect(
            new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f),
            8f);
        using var fill = new SolidBrush(hovering ? HoverFill : Color.White);
        using var pen = new Pen(BorderColor);
        graphics.FillPath(fill, path);
        graphics.DrawPath(pen, path);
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
            8);
        var previous = Region;
        Region = new Region(path);
        previous?.Dispose();
    }
}

internal sealed class FavoriteEmptyState : Control
{
    private static readonly Color Canvas = Color.FromArgb(248, 251, 253);
    private static readonly Color BoxBack = Color.FromArgb(186, 225, 251);
    private static readonly Color BoxLight = Color.FromArgb(186, 225, 251);
    private static readonly Color BoxMedium = Color.FromArgb(154, 211, 246);
    private static readonly Color BoxDeep = Color.FromArgb(123, 194, 238);
    private static readonly Color EmptyText = Color.FromArgb(59, 61, 63);
    private static readonly Color StarFill = Color.FromArgb(222, 243, 255);

    public FavoriteEmptyState()
    {
        BackColor = Canvas;
        DoubleBuffered = true;
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint,
            true);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        base.OnPaint(eventArgs);
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Canvas);

        using var font = AppTheme.Font(12f);
        var textSize = TextRenderer.MeasureText(
            graphics,
            "No collections for now",
            font);
        const int iconWidth = 80;
        const int iconHeight = 77;
        const int gap = 18;
        var groupHeight = iconHeight + gap + textSize.Height;
        var centerY = Height / 2f - 37f;
        var top = centerY - groupHeight / 2f;
        var left = (Width - iconWidth) / 2f;
        DrawOpenBox(graphics, left, top);
        TextRenderer.DrawText(
            graphics,
            "No collections for now",
            font,
            new Rectangle(
                0,
                (int)(top + iconHeight + gap),
                Width,
                textSize.Height + 4),
            EmptyText,
            TextFormatFlags.HorizontalCenter |
            TextFormatFlags.Top |
            TextFormatFlags.NoPrefix);
    }

    private static void DrawOpenBox(Graphics graphics, float x, float y)
    {
        using (var leftFlap = new SolidBrush(BoxLight))
        {
            graphics.FillPolygon(leftFlap,
            [
                new PointF(x, y + 30),
                new PointF(x + 17, y + 8),
                new PointF(x + 39, y),
                new PointF(x + 46, y + 30),
            ]);
        }

        using (var opening = new SolidBrush(BoxMedium))
        {
            graphics.FillPolygon(opening,
            [
                new PointF(x + 39, y + 12),
                new PointF(x + 69, y + 12),
                new PointF(x + 69, y + 30),
                new PointF(x + 10, y + 30),
            ]);
        }

        using (var rightFlap = new SolidBrush(BoxMedium))
        {
            graphics.FillPolygon(rightFlap,
            [
                new PointF(x + 69, y + 11),
                new PointF(x + 82, y + 25),
                new PointF(x + 103, y + 47),
                new PointF(x + 92, y + 41),
                new PointF(x + 77, y + 24),
                new PointF(x + 68, y + 17),
            ]);
        }

        using (var edge = new SolidBrush(BoxDeep))
        {
            graphics.FillPolygon(edge,
            [
                new PointF(x + 69, y + 12),
                new PointF(x + 71, y + 26),
                new PointF(x + 77, y + 33),
                new PointF(x + 75, y + 24),
                new PointF(x + 70, y + 16),
            ]);
        }

        using var bodyPath = CreateBoxBodyPath(x, y + 30, 80, 46);
        using (var body = new SolidBrush(BoxBack))
        {
            graphics.FillPath(body, bodyPath);
        }

        DrawStar(graphics, x + 40f, y + 52f, 13.2f, 5.8f);
    }

    private static GraphicsPath CreateBoxBodyPath(float x, float y, float width, float height)
    {
        var path = new GraphicsPath();
        const float topRadius = 3f;
        const float bottomRadius = 9f;
        path.AddLine(x + topRadius, y, x + width - topRadius, y);
        path.AddArc(x + width - topRadius * 2, y, topRadius * 2, topRadius * 2, 270, 90);
        path.AddLine(x + width, y + topRadius, x + width, y + height - bottomRadius);
        path.AddArc(x + width - bottomRadius * 2, y + height - bottomRadius * 2, bottomRadius * 2, bottomRadius * 2, 0, 90);
        path.AddLine(x + width - bottomRadius, y + height, x + bottomRadius, y + height);
        path.AddArc(x, y + height - bottomRadius * 2, bottomRadius * 2, bottomRadius * 2, 90, 90);
        path.AddLine(x, y + height - bottomRadius, x, y + topRadius);
        path.AddArc(x, y, topRadius * 2, topRadius * 2, 180, 90);
        path.CloseFigure();
        return path;
    }

    private static void DrawStar(
        Graphics graphics,
        float centerX,
        float centerY,
        float outerRadius,
        float innerRadius)
    {
        var points = new PointF[10];
        for (var index = 0; index < 10; index++)
        {
            var radius = index % 2 == 0 ? outerRadius : innerRadius;
            var angle = -Math.PI / 2 + index * Math.PI / 5;
            points[index] = new PointF(
                centerX + (float)(Math.Cos(angle) * radius),
                centerY + (float)(Math.Sin(angle) * radius));
        }

        using var star = new SolidBrush(StarFill);
        graphics.FillPolygon(star, points);
    }
}
