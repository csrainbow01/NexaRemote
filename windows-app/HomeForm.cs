using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Security.Cryptography;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class HomeForm : Form
{
    private const int SidebarWidth = 248;
    private readonly System.Windows.Forms.Timer accountSessionTimer;
    private readonly HashSet<Guid> promptedAccountSessions = [];
    private readonly Dictionary<Guid, CancellationTokenSource> accountShareCancellations = [];
    private readonly Dictionary<Guid, Task> accountShareTasks = [];
    private readonly List<HostScreenShareForm> hostNotices = [];
    private readonly List<RemoteApiClient.DeviceResponse> accountDevices = [];
    private readonly Dictionary<Guid, DeviceRow> deviceRowsById = [];
    private readonly ContextMenuStrip applicationMenu;
    private readonly ToolStripMenuItem updateMenuItem = new("Periksa pembaruan");
    private AppPreferences preferences;
    private RemoteApiClient? accountApi;
    private NotifyIcon? trayIcon;
    private DeviceIdentity? accountHostIdentity;
    private DeviceIdentity? accountControllerIdentity;
    private RemoteApiClient.DeviceResponse? accountHostDevice;
    private RemoteApiClient.DeviceResponse? selectedDevice;
    private Guid? requestedAccountSessionId;
    private Guid? activeControllerSessionId;
    private ScreenViewerForm? accountViewer;
    private string? googleClientId;
    private string? accountEmail;
    private bool accountRequestInProgress;
    private bool accountSessionPolling;
    private bool accountSessionRefreshRunning;
    private DateTimeOffset accountSessionRefreshRetryAfter;
    private bool accountClosing;
    private bool exitRequested;
    private bool shutdownStarted;
    private bool updateCheckRunning;
    private bool updateCancelled;
    private bool updateProgressLocked;
    private bool balloonShown;
    private AppPage currentPage = AppPage.Dashboard;

    private Panel pageHost = null!;
    private Label pageTitle = null!;
    private Label pageSubtitle = null!;
    private PillLabel connectionPill = null!;
    private FlatButton updatePill = null!;
    private SidebarButton dashboardNav = null!;
    private SidebarButton devicesNav = null!;
    private SidebarButton supportNav = null!;
    private SidebarButton trustedNav = null!;
    private SidebarButton settingsNav = null!;
    private Label accountStatus = null!;
    private Label accountDetail = null!;
    private FlowLayoutPanel accountActions = null!;
    private FlatButton? sidebarGoogleButton;
    private Label googleStatus = null!;

    private Panel dashboardPage = null!;
    private Label dashboardDeviceCount = null!;
    private Label dashboardSessionStatus = null!;
    private Label dashboardSecurityStatus = null!;
    private Label dashboardAccountTitle = null!;
    private Label dashboardAccountDetail = null!;
    private FlowLayoutPanel dashboardAccountActions = null!;
    private FlatButton? dashboardGoogleButton;

    private Panel devicesPage = null!;
    private FlowLayoutPanel deviceList = null!;
    private Label devicesSummary = null!;
    private Label devicesEmptyState = null!;
    private Label selectedDeviceName = null!;
    private Label selectedDeviceMeta = null!;
    private Label devicePreviewStatus = null!;
    private FlatButton viewModeButton = null!;
    private CheckBox requestFullAccess = null!;
    private FlatButton deviceSupportButton = null!;

    private Panel supportPage = null!;
    private RemoteSupportView? supportView;
    private Panel trustedPage = null!;
    private Panel trustedBody = null!;
    private Panel trustedSignedOut = null!;
    private TrustedControllersView? trustedView;
    private RemoteApiClient? trustedViewApi;
    private DeviceIdentity? trustedViewIdentity;
    private Panel settingsPage = null!;
    private SettingsView? settingsView;

    private Panel updateOverlay = null!;
    private Label updateTitle = null!;
    private Label updateStage = null!;
    private Label updateDetail = null!;
    private Label updatePercent = null!;
    private ProgressTrack updateProgress = null!;
    private FlatButton updateCancelButton = null!;
    private FlatButton updateCloseButton = null!;
    private CancellationTokenSource? updateCancellation;

    public HomeForm(AppPreferences preferences)
    {
        this.preferences = preferences;
        Text = "Nexa Remote";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1020, 700);
        ClientSize = new Size(1220, 800);
        BackColor = AppTheme.Canvas;
        Font = AppTheme.Font(10);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
        KeyPreview = true;

        applicationMenu = CreateApplicationMenu();

        var root = new TableLayoutPanel
        {
            BackColor = AppTheme.Canvas,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            RowCount = 1,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SidebarWidth));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(BuildSidebar(), 0, 0);
        root.Controls.Add(BuildMainArea(), 1, 0);
        Controls.Add(root);

        accountSessionTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        accountSessionTimer.Tick += async (_, _) => await PollAccountSessionsAsync();

        Load += async (_, _) => await InitializeAsync();
        FormClosing += HandleWindowClosing;
        FormClosing += async (_, e) => await HandleShutdownAsync(e);
        FormClosed += (_, _) => CleanupOnClosed();

        RebuildAccountActions();
        UpdateDashboard();
        NavigateTo(AppPage.Dashboard);
    }

    private Panel BuildSidebar()
    {
        var sidebar = new Panel
        {
            BackColor = AppTheme.Sidebar,
            Dock = DockStyle.Fill,
        };

        var logo = AppTheme.Label("Nexa Remote", 17f, Color.White, FontStyle.Bold);
        logo.Location = new Point(20, 20);
        sidebar.Controls.Add(logo);
        var tagline = AppTheme.Label(
            "REMOTE DESKTOP · OPEN SOURCE",
            7.4f,
            AppTheme.SidebarMuted,
            FontStyle.Bold);
        tagline.Location = new Point(21, 51);
        sidebar.Controls.Add(tagline);

        var menuButton = new FlatButton
        {
            AccessibleName = "Menu aplikasi",
            Glyph = "\uE700",
            Size = new Size(36, 34),
            Style = FlatButtonStyle.Ghost,
        };
        menuButton.Location = new Point(SidebarWidth - 54, 20);
        menuButton.Click += (_, _) =>
            applicationMenu.Show(
                menuButton,
                new Point(menuButton.Width - applicationMenu.Width, menuButton.Height));
        sidebar.Resize += (_, _) =>
            menuButton.Location = new Point(
                Math.Max(8, sidebar.ClientSize.Width - menuButton.Width - 18),
                20);
        sidebar.Controls.Add(menuButton);

        var divider = new Panel
        {
            BackColor = AppTheme.SidebarRaised,
            Location = new Point(20, 78),
            Size = new Size(SidebarWidth - 40, 1),
        };
        sidebar.Controls.Add(divider);

        var menuCaption = AppTheme.Label(
            "MENU",
            7.4f,
            AppTheme.SidebarMuted,
            FontStyle.Bold);
        menuCaption.Location = new Point(21, 94);
        sidebar.Controls.Add(menuCaption);

        var navigation = new FlowLayoutPanel
        {
            AutoScroll = true,
            BackColor = AppTheme.Sidebar,
            FlowDirection = FlowDirection.TopDown,
            Location = new Point(16, 116),
            Size = new Size(SidebarWidth - 32, 300),
            WrapContents = false,
        };
        dashboardNav = new SidebarButton("\uE80F", "Beranda");
        dashboardNav.Click += (_, _) => NavigateTo(AppPage.Dashboard);
        devicesNav = new SidebarButton("\uE772", "Perangkat");
        devicesNav.Click += (_, _) => NavigateTo(AppPage.Devices);
        supportNav = new SidebarButton("\uE8AF", "Remote Support");
        supportNav.Click += (_, _) => NavigateTo(AppPage.Support);
        trustedNav = new SidebarButton("\uE72E", "Kontrol Terpercaya");
        trustedNav.Click += (_, _) => NavigateTo(AppPage.Trusted);
        settingsNav = new SidebarButton("\uE713", "Pengaturan");
        settingsNav.Click += (_, _) => NavigateTo(AppPage.Settings);
        navigation.Controls.Add(dashboardNav);
        navigation.Controls.Add(devicesNav);
        navigation.Controls.Add(supportNav);
        navigation.Controls.Add(trustedNav);
        navigation.Controls.Add(settingsNav);
        foreach (Control navButton in navigation.Controls)
        {
            navButton.Width = navigation.ClientSize.Width - 4;
        }

        navigation.Resize += (_, _) =>
        {
            foreach (Control navButton in navigation.Controls)
            {
                navButton.Width = navigation.ClientSize.Width - 4;
            }
        };
        sidebar.Controls.Add(navigation);

        var accountPanel = new Panel
        {
            BackColor = AppTheme.Sidebar,
            Dock = DockStyle.Bottom,
            Height = 214,
        };
        var accountDivider = new Panel
        {
            BackColor = AppTheme.SidebarRaised,
            Location = new Point(20, 0),
            Size = new Size(SidebarWidth - 40, 1),
        };
        accountPanel.Controls.Add(accountDivider);
        accountStatus = AppTheme.Label("Belum masuk", 9.6f, Color.White, FontStyle.Bold, autoSize: false);
        accountStatus.AutoEllipsis = true;
        accountStatus.Bounds = new Rectangle(20, 16, SidebarWidth - 40, 20);
        accountPanel.Controls.Add(accountStatus);
        accountDetail = AppTheme.Label(
            "Gunakan kode sementara atau masuk untuk mengelola perangkat.",
            8.1f,
            AppTheme.SidebarMuted,
            autoSize: false);
        accountDetail.Bounds = new Rectangle(20, 38, SidebarWidth - 40, 38);
        accountPanel.Controls.Add(accountDetail);
        accountActions = new FlowLayoutPanel
        {
            BackColor = AppTheme.Sidebar,
            FlowDirection = FlowDirection.TopDown,
            Location = new Point(20, 82),
            Size = new Size(SidebarWidth - 40, 120),
            WrapContents = false,
        };
        accountPanel.Controls.Add(accountActions);
        sidebar.Controls.Add(accountPanel);

        return sidebar;
    }

    private TableLayoutPanel BuildMainArea()
    {
        var main = new TableLayoutPanel
        {
            BackColor = AppTheme.Canvas,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Padding = new Padding(30, 18, 30, 20),
            RowCount = 2,
        };
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        main.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
        main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var header = new Panel { BackColor = AppTheme.Canvas, Dock = DockStyle.Fill };
        pageTitle = AppTheme.Label("Beranda", 21f, AppTheme.Text, FontStyle.Bold, autoSize: false);
        pageTitle.Bounds = new Rectangle(0, 0, 560, 34);
        header.Controls.Add(pageTitle);
        pageSubtitle = AppTheme.Label(
            "Ringkasan akun, perangkat, dan sesi Nexa Remote.",
            9.2f,
            AppTheme.Muted,
            autoSize: false);
        pageSubtitle.Bounds = new Rectangle(1, 36, 560, 24);
        header.Controls.Add(pageSubtitle);

        updatePill = new FlatButton
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Glyph = "\uE895",
            Size = new Size(178, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Periksa pembaruan",
        };
        updatePill.Click += async (_, _) => await CheckForUpdatesAsync();
        header.Controls.Add(updatePill);
        connectionPill = new PillLabel("Mode tanpa akun")
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Size = new Size(132, 26),
        };
        header.Controls.Add(connectionPill);

        header.Resize += (_, _) =>
        {
            updatePill.Location = new Point(
                Math.Max(0, header.ClientSize.Width - updatePill.Width),
                4);
            connectionPill.Location = new Point(
                Math.Max(0, updatePill.Left - connectionPill.Width - 10),
                8);
            var textWidth = Math.Max(240, connectionPill.Left - 24);
            pageTitle.Width = textWidth;
            pageSubtitle.Width = textWidth;
        };
        main.Controls.Add(header, 0, 0);

        pageHost = new Panel { BackColor = AppTheme.Canvas, Dock = DockStyle.Fill };
        dashboardPage = BuildDashboardPage();
        devicesPage = BuildDevicesPage();
        supportPage = new Panel { BackColor = AppTheme.Canvas, Dock = DockStyle.Fill };
        trustedPage = BuildTrustedPage();
        settingsPage = new Panel { BackColor = AppTheme.Canvas, Dock = DockStyle.Fill };
        updateOverlay = BuildUpdateOverlay();

        foreach (var page in new[]
                 {
                     dashboardPage,
                     devicesPage,
                     supportPage,
                     trustedPage,
                     settingsPage,
                 })
        {
            page.Dock = DockStyle.Fill;
            page.Visible = false;
            pageHost.Controls.Add(page);
        }

        updateOverlay.Dock = DockStyle.Fill;
        updateOverlay.Visible = false;
        pageHost.Controls.Add(updateOverlay);
        updateOverlay.BringToFront();
        main.Controls.Add(pageHost, 0, 1);
        return main;
    }

    private Panel BuildDashboardPage()
    {
        var page = new Panel
        {
            BackColor = AppTheme.Canvas,
            Dock = DockStyle.Fill,
        };
        var scroll = new Panel
        {
            AutoScroll = true,
            BackColor = AppTheme.Canvas,
            Dock = DockStyle.Fill,
            Padding = new Padding(0, 0, 8, 0),
        };
        var grid = new TableLayoutPanel
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
            BackColor = AppTheme.Canvas,
            ColumnCount = 1,
            Location = Point.Empty,
            Padding = new Padding(0, 0, 0, 8),
            RowCount = 5,
            Size = new Size(800, 680),
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 164));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 208));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 156));
        scroll.Controls.Add(grid);
        scroll.Resize += (_, _) =>
        {
            var reserved = grid.Height > scroll.ClientSize.Height
                ? SystemInformation.VerticalScrollBarWidth
                : 0;
            grid.Width = Math.Max(320, scroll.ClientSize.Width - reserved - scroll.Padding.Right);
        };
        page.Controls.Add(scroll);

        var hero = new GradientPanel
        {
            Dock = DockStyle.Fill,
            EndColor = Color.FromArgb(23, 76, 128),
            Margin = new Padding(0, 0, 0, 14),
            StartColor = Color.FromArgb(13, 29, 53),
        };
        var heroTitle = AppTheme.Label(
            "Kendali jarak jauh, tetap di tangan Anda.",
            19.5f,
            Color.White,
            FontStyle.Bold);
        heroTitle.Location = new Point(26, 22);
        hero.Controls.Add(heroTitle);
        var heroSubtitle = AppTheme.Label(
            "Satu jendela untuk perangkat, Remote Support, kontrol terpercaya, dan preferensi. " +
            "Stream layar dibuka terpisah dan mengikuti resolusi Host.",
            9.2f,
            Color.FromArgb(186, 203, 224));
        heroSubtitle.AutoSize = false;
        heroSubtitle.Bounds = new Rectangle(27, 54, 560, 42);
        hero.Controls.Add(heroSubtitle);

        var heroActions = new FlowLayoutPanel
        {
            BackColor = Color.Transparent,
            FlowDirection = FlowDirection.LeftToRight,
            Location = new Point(24, 104),
            Size = new Size(430, 38),
            WrapContents = false,
        };
        var startSupport = new FlatButton
        {
            Glyph = "\uE8AF",
            Margin = new Padding(0, 0, 8, 0),
            Size = new Size(198, 38),
            Style = FlatButtonStyle.Primary,
            Text = "Mulai Remote Support",
        };
        startSupport.Click += (_, _) => NavigateTo(AppPage.Support);
        var showDevices = new FlatButton
        {
            Glyph = "\uE772",
            Margin = Padding.Empty,
            Size = new Size(166, 38),
            Style = FlatButtonStyle.Secondary,
            Text = "Lihat perangkat",
        };
        showDevices.Click += (_, _) => NavigateTo(AppPage.Devices);
        heroActions.Controls.Add(startSupport);
        heroActions.Controls.Add(showDevices);
        hero.Controls.Add(heroActions);

        var hostPill = new PillLabel("HOST MEMEGANG KENDALI")
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            PillColor = Color.FromArgb(45, 212, 191),
            Size = new Size(194, 26),
            TextColor = Color.FromArgb(19, 78, 74),
        };
        hero.Controls.Add(hostPill);
        var heroGlyph = AppTheme.Label(
            "\uE7F4",
            44f,
            Color.FromArgb(86, 186, 230, 253));
        heroGlyph.Font = AppTheme.IconFont(44);
        heroGlyph.Location = new Point(hero.Width - 190, 72);
        hero.Controls.Add(heroGlyph);
        hero.Resize += (_, _) =>
        {
            hostPill.Location = new Point(Math.Max(8, hero.ClientSize.Width - 220), 24);
            heroGlyph.Location = new Point(Math.Max(260, hero.ClientSize.Width - 190), 72);
            var textWidth = Math.Max(260, hostPill.Left - 40);
            heroSubtitle.Width = textWidth;
        };
        grid.Controls.Add(hero, 0, 0);

        var stats = new TableLayoutPanel
        {
            BackColor = AppTheme.Canvas,
            ColumnCount = 3,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 12),
            RowCount = 1,
        };
        for (var index = 0; index < 3; index++)
        {
            stats.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333f));
        }
        stats.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var devicesStat = CreateStatCard("\uE772", "Perangkat di akun", AppTheme.Accent, out dashboardDeviceCount);
        devicesStat.Margin = new Padding(0, 0, 12, 0);
        var sessionStat = CreateStatCard("\uE8AF", "Status sesi", AppTheme.Cyan, out dashboardSessionStatus);
        sessionStat.Margin = new Padding(0, 0, 12, 0);
        var securityStat = CreateStatCard("\uE72E", "Kendali", AppTheme.Success, out dashboardSecurityStatus);
        securityStat.Margin = Padding.Empty;
        stats.Controls.Add(devicesStat, 0, 0);
        stats.Controls.Add(sessionStat, 1, 0);
        stats.Controls.Add(securityStat, 2, 0);
        grid.Controls.Add(stats, 0, 1);

        var actionHeading = new Panel { BackColor = AppTheme.Canvas, Dock = DockStyle.Fill };
        var actionTitle = AppTheme.Label("Aksi cepat", 12.5f, AppTheme.Text, FontStyle.Bold);
        actionTitle.Location = new Point(2, 2);
        actionHeading.Controls.Add(actionTitle);
        var actionSubtitle = AppTheme.MutedLabel(
            "Semua halaman fitur dibuka di jendela ini. Hanya tampilan layar yang menjadi jendela terpisah.",
            8.6f);
        actionSubtitle.Location = new Point(3, 24);
        actionHeading.Controls.Add(actionSubtitle);
        grid.Controls.Add(actionHeading, 0, 2);

        var tiles = new TableLayoutPanel
        {
            BackColor = AppTheme.Canvas,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 12),
            RowCount = 2,
        };
        tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        tiles.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        tiles.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        var supportTile = new ActionTile(
            "\uE8AF",
            "Remote Support",
            "Berbagi layar dengan kode sementara dan kontrol Host.",
            AppTheme.Accent)
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 12, 12),
        };
        supportTile.Click += (_, _) => NavigateTo(AppPage.Support);
        var devicesTile = new ActionTile(
            "\uE772",
            "Perangkat",
            "Lihat identitas Host dan Controller yang terdaftar.",
            AppTheme.Cyan)
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 12),
        };
        devicesTile.Click += (_, _) => NavigateTo(AppPage.Devices);
        var trustedTile = new ActionTile(
            "\uE72E",
            "Kontrol Terpercaya",
            "Tinjau atau cabut izin persetujuan otomatis.",
            AppTheme.Success)
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 12, 0),
        };
        trustedTile.Click += (_, _) => NavigateTo(AppPage.Trusted);
        var settingsTile = new ActionTile(
            "\uE713",
            "Pengaturan",
            "Tray, startup, pembaruan, dan preferensi aplikasi.",
            AppTheme.Warning)
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
        };
        settingsTile.Click += (_, _) => NavigateTo(AppPage.Settings);
        tiles.Controls.Add(supportTile, 0, 0);
        tiles.Controls.Add(devicesTile, 1, 0);
        tiles.Controls.Add(trustedTile, 0, 1);
        tiles.Controls.Add(settingsTile, 1, 1);
        grid.Controls.Add(tiles, 0, 3);

        var summary = new TableLayoutPanel
        {
            BackColor = AppTheme.Canvas,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            RowCount = 1,
        };
        summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));

        var accountCard = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 12, 0),
            Padding = new Padding(18, 14, 18, 14),
        };
        var accountTitle = AppTheme.Label("Akun & perangkat", 11f, AppTheme.Text, FontStyle.Bold);
        accountTitle.Location = new Point(18, 12);
        accountCard.Controls.Add(accountTitle);
        dashboardAccountTitle = AppTheme.Label("Belum masuk", 10.2f, AppTheme.Text, FontStyle.Bold);
        dashboardAccountTitle.Location = new Point(18, 34);
        accountCard.Controls.Add(dashboardAccountTitle);
        dashboardAccountDetail = AppTheme.MutedLabel(
            "Masuk agar perangkat lain dapat ditemukan dan sesi dapat dimulai.",
            8.3f);
        dashboardAccountDetail.AutoSize = false;
        dashboardAccountDetail.Bounds = new Rectangle(19, 54, 300, 30);
        accountCard.Controls.Add(dashboardAccountDetail);
        dashboardAccountActions = new FlowLayoutPanel
        {
            BackColor = AppTheme.Surface,
            FlowDirection = FlowDirection.LeftToRight,
            Location = new Point(16, 86),
            Size = new Size(350, 38),
            WrapContents = false,
        };
        accountCard.Controls.Add(dashboardAccountActions);
        googleStatus = AppTheme.MutedLabel("Memeriksa konfigurasi Google di server…", 8.1f);
        googleStatus.AutoSize = false;
        googleStatus.Bounds = new Rectangle(19, 126, 320, 24);
        accountCard.Controls.Add(googleStatus);
        accountCard.Resize += (_, _) =>
        {
            var contentWidth = Math.Max(120, accountCard.ClientSize.Width - 36);
            dashboardAccountDetail.Width = contentWidth;
            googleStatus.Width = contentWidth;
            dashboardAccountActions.Width = Math.Max(350, contentWidth);
        };

        var securityCard = new RoundedPanel
        {
            BackColor = Color.FromArgb(240, 249, 255),
            BorderColor = Color.FromArgb(186, 230, 253),
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = new Padding(18, 14, 18, 14),
        };
        var securityTitle = AppTheme.Label("Keamanan sesi", 11f, AppTheme.Text, FontStyle.Bold);
        securityTitle.Location = new Point(18, 12);
        securityCard.Controls.Add(securityTitle);
        var securityText = AppTheme.MutedLabel(
            "Persetujuan selalu terjadi di Host. Kontrol Terpercaya hanya mempercepat persetujuan tampilan dan tetap dapat dicabut.",
            8.4f);
        securityText.AutoSize = false;
        securityText.Bounds = new Rectangle(19, 40, 230, 62);
        securityCard.Controls.Add(securityText);
        var manageTrusted = new FlatButton
        {
            Size = new Size(160, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Kelola izin",
        };
        manageTrusted.Location = new Point(18, 110);
        manageTrusted.Click += (_, _) => NavigateTo(AppPage.Trusted);
        securityCard.Controls.Add(manageTrusted);
        securityCard.Resize += (_, _) =>
        {
            securityText.Width = Math.Max(120, securityCard.ClientSize.Width - 36);
        };

        summary.Controls.Add(accountCard, 0, 0);
        summary.Controls.Add(securityCard, 1, 0);
        grid.Controls.Add(summary, 0, 4);
        return page;
    }

    private static RoundedPanel CreateStatCard(
        string glyph,
        string caption,
        Color accent,
        out Label valueLabel)
    {
        var card = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16, 12, 16, 12),
        };
        var icon = new Label
        {
            AutoSize = false,
            BackColor = Color.Transparent,
            Font = AppTheme.IconFont(15),
            ForeColor = accent,
            Location = new Point(16, 10),
            Size = new Size(26, 26),
            Text = glyph,
            TextAlign = ContentAlignment.MiddleCenter,
        };
        card.Controls.Add(icon);
        valueLabel = AppTheme.Label("—", 17f, AppTheme.Text, FontStyle.Bold);
        valueLabel.Location = new Point(16, 36);
        card.Controls.Add(valueLabel);
        var captionLabel = AppTheme.MutedLabel(caption, 8.4f);
        captionLabel.Location = new Point(17, 63);
        card.Controls.Add(captionLabel);
        return card;
    }

    private Panel BuildDevicesPage()
    {
        var page = new Panel { BackColor = AppTheme.Canvas, Dock = DockStyle.Fill };
        var grid = new TableLayoutPanel
        {
            BackColor = AppTheme.Canvas,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            RowCount = 3,
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 304));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.Controls.Add(grid);

        var top = new Panel { BackColor = AppTheme.Canvas, Dock = DockStyle.Fill };
        devicesSummary = AppTheme.MutedLabel("Masuk untuk memuat perangkat dari akun Anda.", 8.9f);
        devicesSummary.AutoSize = false;
        devicesSummary.Bounds = new Rectangle(2, 10, 520, 24);
        top.Controls.Add(devicesSummary);
        var refresh = new FlatButton
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Glyph = "\uE72C",
            Size = new Size(124, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Muat ulang",
        };
        refresh.Click += async (_, _) => await RefreshDevicesAsync();
        top.Controls.Add(refresh);
        top.Resize += (_, _) =>
        {
            refresh.Location = new Point(Math.Max(0, top.ClientSize.Width - refresh.Width), 2);
            devicesSummary.Width = Math.Max(220, refresh.Left - 16);
        };
        grid.Controls.Add(top, 0, 0);

        var listCard = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 14),
            Padding = new Padding(8),
        };
        deviceList = new FlowLayoutPanel
        {
            AutoScroll = true,
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            Padding = new Padding(2, 2, 2, 2),
            WrapContents = false,
        };
        deviceList.Resize += (_, _) =>
        {
            var width = Math.Max(320, deviceList.ClientSize.Width - 18);
            foreach (Control control in deviceList.Controls)
            {
                control.Width = width;
            }
        };
        listCard.Controls.Add(deviceList);
        devicesEmptyState = new Label
        {
            AutoSize = false,
            BackColor = AppTheme.Surface,
            Font = AppTheme.Font(9.3f),
            ForeColor = AppTheme.Muted,
            Text = "Belum ada perangkat yang ditampilkan.\nMasuk ke akun untuk melihat Host dan Controller yang terdaftar.",
            TextAlign = ContentAlignment.MiddleCenter,
        };
        listCard.Controls.Add(devicesEmptyState);
        devicesEmptyState.BringToFront();
        listCard.Resize += (_, _) =>
        {
            devicesEmptyState.Bounds = new Rectangle(
                24,
                24,
                Math.Max(100, listCard.ClientSize.Width - 48),
                Math.Max(80, listCard.ClientSize.Height - 48));
        };
        grid.Controls.Add(listCard, 0, 1);

        var detail = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(20, 16, 20, 16),
        };
        selectedDeviceName = AppTheme.Label(
            "Pilih perangkat",
            13f,
            AppTheme.Text,
            FontStyle.Bold);
        selectedDeviceName.Location = new Point(20, 14);
        detail.Controls.Add(selectedDeviceName);
        selectedDeviceMeta = AppTheme.MutedLabel(
            "Detail perangkat akan muncul di sini.",
            8.6f);
        selectedDeviceMeta.Location = new Point(21, 40);
        detail.Controls.Add(selectedDeviceMeta);

        devicePreviewStatus = new Label
        {
            AutoSize = false,
            BackColor = AppTheme.SurfaceAlt,
            Font = AppTheme.Font(8.8f),
            ForeColor = AppTheme.Muted,
            Padding = new Padding(14, 10, 14, 10),
            Text = "Pilih Host lain pada daftar untuk meminta sesi tampilan.",
        };
        devicePreviewStatus.Bounds = new Rectangle(20, 68, 500, 74);
        detail.Controls.Add(devicePreviewStatus);

        var actions = new FlowLayoutPanel
        {
            Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
            BackColor = AppTheme.Surface,
            FlowDirection = FlowDirection.LeftToRight,
            Size = new Size(356, 38),
            WrapContents = false,
        };
        viewModeButton = new FlatButton
        {
            Enabled = false,
            Glyph = "\uE7F4",
            Margin = new Padding(0, 0, 8, 0),
            Size = new Size(184, 36),
            Style = FlatButtonStyle.Primary,
            Text = "Mulai mode tampilan",
        };
        viewModeButton.Click += async (_, _) =>
        {
            if (selectedDevice is not null)
            {
                await RequestAccountSessionAsync(selectedDevice);
            }
        };
        deviceSupportButton = new FlatButton
        {
            Margin = Padding.Empty,
            Size = new Size(156, 36),
            Style = FlatButtonStyle.Secondary,
            Text = "Remote Support",
        };
        deviceSupportButton.Click += (_, _) => NavigateTo(AppPage.Support);
        actions.Controls.Add(viewModeButton);
        actions.Controls.Add(deviceSupportButton);
        detail.Controls.Add(actions);
        requestFullAccess = new CheckBox
        {
            AutoSize = false,
            Enabled = false,
            Font = AppTheme.Font(8.6f),
            ForeColor = AppTheme.Muted,
            Location = new Point(20, 120),
            Size = new Size(300, 36),
            Text = "Minta akses penuh (kendali keyboard/mouse)",
        };
        detail.Controls.Add(requestFullAccess);
        detail.Resize += (_, _) =>
        {
            var actionsTop = Math.Max(112, detail.ClientSize.Height - actions.Height - 16);
            actions.Location = new Point(
                Math.Max(20, detail.ClientSize.Width - actions.Width - 20),
                actionsTop);
            requestFullAccess.Location = new Point(20, Math.Max(146, actionsTop - 42));
            requestFullAccess.Width = Math.Max(180, detail.ClientSize.Width - 40);
            devicePreviewStatus.Width = Math.Max(180, detail.ClientSize.Width - 40);
        };
        grid.Controls.Add(detail, 0, 2);
        return page;
    }

    private Panel BuildTrustedPage()
    {
        var page = new Panel { BackColor = AppTheme.Canvas, Dock = DockStyle.Fill };
        trustedBody = new Panel { BackColor = AppTheme.Canvas, Dock = DockStyle.Fill };
        trustedSignedOut = new Panel { BackColor = AppTheme.Canvas, Dock = DockStyle.Fill };

        var card = new RoundedPanel
        {
            BackColor = AppTheme.Surface,
            Size = new Size(540, 226),
        };
        var title = AppTheme.Label("Masuk untuk mengelola izin", 13f, AppTheme.Text, FontStyle.Bold);
        title.Location = new Point(26, 24);
        card.Controls.Add(title);
        var description = AppTheme.MutedLabel(
            "Kontrol Terpercaya disimpan pada akun Host. Setelah masuk, Anda dapat meninjau Controller " +
            "yang boleh menyetujui sesi tampilan secara otomatis dan mencabut izinnya kapan saja.",
            8.8f);
        description.AutoSize = false;
        description.Bounds = new Rectangle(27, 56, 486, 58);
        card.Controls.Add(description);
        var signIn = new FlatButton
        {
            Glyph = "\uE77B",
            Location = new Point(26, 140),
            Size = new Size(190, 38),
            Style = FlatButtonStyle.Primary,
            Text = "Masuk atau buat akun",
        };
        signIn.Click += async (_, _) => await OpenAccountAsync(createAccount: false);
        card.Controls.Add(signIn);
        var note = AppTheme.MutedLabel(
            "Izin tidak pernah memberi kendali input tanpa persetujuan Host.",
            8.2f);
        note.Location = new Point(27, 188);
        card.Controls.Add(note);

        trustedSignedOut.Controls.Add(card);
        trustedSignedOut.Resize += (_, _) =>
            card.Location = new Point(
                Math.Max(0, (trustedSignedOut.ClientSize.Width - card.Width) / 2),
                Math.Max(0, (trustedSignedOut.ClientSize.Height - card.Height) / 2));
        page.Controls.Add(trustedBody);
        page.Controls.Add(trustedSignedOut);
        trustedBody.Visible = false;
        return page;
    }

    private Panel BuildUpdateOverlay()
    {
        var overlay = new Panel
        {
            BackColor = Color.FromArgb(8, 15, 28),
            Dock = DockStyle.Fill,
        };
        var card = new RoundedPanel
        {
            BackColor = AppTheme.Surface,
            Size = new Size(528, 292),
        };
        updateTitle = AppTheme.Label("Memperbarui Nexa Remote", 14f, AppTheme.Text, FontStyle.Bold);
        updateTitle.Location = new Point(28, 24);
        card.Controls.Add(updateTitle);
        updateStage = AppTheme.Label("Memeriksa pembaruan…", 9.8f, AppTheme.Accent, FontStyle.Bold);
        updateStage.Location = new Point(29, 56);
        card.Controls.Add(updateStage);
        updateDetail = new Label
        {
            AutoEllipsis = true,
            Font = AppTheme.Font(8.8f),
            ForeColor = AppTheme.Muted,
            Location = new Point(29, 82),
            Size = new Size(470, 36),
            Text = "Menghubungkan ke server pembaruan.",
        };
        card.Controls.Add(updateDetail);
        updateProgress = new ProgressTrack
        {
            FillColor = AppTheme.Accent,
            Location = new Point(29, 132),
            Size = new Size(470, 10),
            TrackColor = AppTheme.Border,
        };
        card.Controls.Add(updateProgress);
        updatePercent = AppTheme.Label("0%", 9f, AppTheme.Text, FontStyle.Bold);
        updatePercent.Location = new Point(29, 150);
        card.Controls.Add(updatePercent);
        var note = AppTheme.MutedLabel(
            "Installer diverifikasi dengan SHA-256 sebelum dibuka. Pemasangan tetap meminta konfirmasi Windows.",
            8.1f);
        note.AutoSize = false;
        note.Bounds = new Rectangle(29, 178, 468, 34);
        card.Controls.Add(note);

        updateCancelButton = new FlatButton
        {
            Size = new Size(112, 36),
            Style = FlatButtonStyle.Secondary,
            Text = "Batalkan",
        };
        updateCancelButton.Location = new Point(272, 226);
        updateCancelButton.Click += (_, _) =>
        {
            updateCancelButton.Enabled = false;
            updateStage.Text = "Membatalkan unduhan…";
            updateCancellation?.Cancel();
        };
        card.Controls.Add(updateCancelButton);
        updateCloseButton = new FlatButton
        {
            Size = new Size(112, 36),
            Style = FlatButtonStyle.Primary,
            Text = "Tutup",
            Visible = false,
        };
        updateCloseButton.Location = new Point(390, 226);
        updateCloseButton.Click += (_, _) =>
        {
            updateOverlay.Visible = false;
            updateOverlay.SendToBack();
        };
        card.Controls.Add(updateCloseButton);

        overlay.Controls.Add(card);
        overlay.Resize += (_, _) =>
            card.Location = new Point(
                Math.Max(0, (overlay.ClientSize.Width - card.Width) / 2),
                Math.Max(0, (overlay.ClientSize.Height - card.Height) / 2));
        return overlay;
    }

    private void EnsureSupportView()
    {
        if (supportView is not null)
        {
            return;
        }

        supportView = new RemoteSupportView { Dock = DockStyle.Fill };
        supportPage.Controls.Add(supportView);
    }

    private void EnsureSettingsView()
    {
        if (settingsView is not null)
        {
            settingsView.RefreshFromPreferences(preferences);
            return;
        }

        settingsView = new SettingsView(preferences, SavePreferences) { Dock = DockStyle.Fill };
        settingsView.ManageTrustedControllersRequested += (_, _) => NavigateTo(AppPage.Trusted);
        settingsView.OpenRemoteSupportRequested += (_, _) => NavigateTo(AppPage.Support);
        settingsView.CheckForUpdatesRequested += async (_, _) => await CheckForUpdatesAsync();
        settingsPage.Controls.Add(settingsView);
    }

    private void EnsureTrustedView()
    {
        if (accountApi is null || accountHostIdentity is null)
        {
            ResetTrustedView();
            trustedBody.Visible = false;
            trustedSignedOut.Visible = true;
            return;
        }

        trustedSignedOut.Visible = false;
        trustedBody.Visible = true;
        if (trustedView is not null &&
            ReferenceEquals(trustedViewApi, accountApi) &&
            trustedViewIdentity?.Fingerprint == accountHostIdentity.Fingerprint)
        {
            _ = trustedView.RefreshAsync();
            return;
        }

        ResetTrustedView();
        trustedView = new TrustedControllersView(accountApi, accountHostIdentity) { Dock = DockStyle.Fill };
        trustedViewApi = accountApi;
        trustedViewIdentity = accountHostIdentity;
        trustedBody.Controls.Add(trustedView);
    }

    private void ResetTrustedView()
    {
        if (trustedView is not null)
        {
            trustedBody.Controls.Remove(trustedView);
            trustedView.Dispose();
            trustedView = null;
        }

        trustedViewApi = null;
        trustedViewIdentity = null;
    }

    private void NavigateTo(AppPage page)
    {
        currentPage = page;
        if (page == AppPage.Support)
        {
            EnsureSupportView();
        }
        else if (page == AppPage.Settings)
        {
            EnsureSettingsView();
        }
        else if (page == AppPage.Trusted)
        {
            EnsureTrustedView();
        }

        dashboardPage.Visible = page == AppPage.Dashboard;
        devicesPage.Visible = page == AppPage.Devices;
        supportPage.Visible = page == AppPage.Support;
        trustedPage.Visible = page == AppPage.Trusted;
        settingsPage.Visible = page == AppPage.Settings;

        dashboardNav.Selected = page == AppPage.Dashboard;
        devicesNav.Selected = page == AppPage.Devices;
        supportNav.Selected = page == AppPage.Support;
        trustedNav.Selected = page == AppPage.Trusted;
        settingsNav.Selected = page == AppPage.Settings;

        (pageTitle.Text, pageSubtitle.Text) = page switch
        {
            AppPage.Devices => (
                "Perangkat",
                "Host dan Controller yang terdaftar pada akun ini."),
            AppPage.Support => (
                "Remote Support",
                "Berbagi layar dengan kode sementara; Host tetap memegang kendali."),
            AppPage.Trusted => (
                "Kontrol Terpercaya",
                "Controller yang dapat menyetujui sesi tampilan secara otomatis."),
            AppPage.Settings => (
                "Pengaturan",
                "Preferensi aplikasi, keamanan, dan pembaruan."),
            _ => (
                "Beranda",
                "Ringkasan akun, perangkat, dan sesi Nexa Remote."),
        };

        if (page == AppPage.Dashboard)
        {
            UpdateDashboard();
        }
        else if (page == AppPage.Devices)
        {
            UpdateDevicesSummary();
            if (accountApi is not null && accountDevices.Count == 0 && !accountSessionPolling)
            {
                _ = RefreshDevicesAsync();
            }
        }
    }

    private void RebuildAccountActions()
    {
        accountActions.SuspendLayout();
        dashboardAccountActions.SuspendLayout();
        accountActions.Controls.Clear();
        dashboardAccountActions.Controls.Clear();

        if (accountApi is null)
        {
            sidebarGoogleButton = CreateAccountButton(
                "Masuk dengan Google",
                208,
                FlatButtonStyle.Primary,
                SignInWithGoogleAsync);
            accountActions.Controls.Add(sidebarGoogleButton);
            accountActions.Controls.Add(CreateAccountButton(
                "Buat akun dengan Email",
                208,
                FlatButtonStyle.Secondary,
                () => OpenAccountAsync(createAccount: true)));
            accountActions.Controls.Add(CreateAccountButton(
                "Masuk dengan Email",
                208,
                FlatButtonStyle.Secondary,
                () => OpenAccountAsync(createAccount: false)));

            dashboardGoogleButton = CreateAccountButton(
                "Google",
                112,
                FlatButtonStyle.Secondary,
                SignInWithGoogleAsync);
            dashboardAccountActions.Controls.Add(dashboardGoogleButton);
            dashboardAccountActions.Controls.Add(CreateAccountButton(
                "Buat akun",
                104,
                FlatButtonStyle.Secondary,
                () => OpenAccountAsync(createAccount: true)));
            dashboardAccountActions.Controls.Add(CreateAccountButton(
                "Masuk email",
                112,
                FlatButtonStyle.Primary,
                () => OpenAccountAsync(createAccount: false)));
        }
        else
        {
            sidebarGoogleButton = null;
            dashboardGoogleButton = null;
            accountActions.Controls.Add(CreateAccountButton(
                "Keluar / ganti akun",
                208,
                FlatButtonStyle.Secondary,
                ChangeAccountAsync));
            dashboardAccountActions.Controls.Add(CreateAccountButton(
                "Keluar / ganti akun",
                168,
                FlatButtonStyle.Secondary,
                ChangeAccountAsync));
        }

        accountActions.ResumeLayout();
        dashboardAccountActions.ResumeLayout();
        UpdateGoogleButtons();
        UpdateDashboard();
    }

    private static FlatButton CreateAccountButton(
        string text,
        int width,
        FlatButtonStyle style,
        Func<Task> action)
    {
        var button = new FlatButton
        {
            Margin = new Padding(0, 0, 6, 4),
            Size = new Size(width, 34),
            Style = style,
            Text = text,
        };
        button.Click += async (_, _) => await action();
        return button;
    }

    private void UpdateGoogleButtons()
    {
        var configured = !string.IsNullOrWhiteSpace(googleClientId);
        var enabled = configured && !accountRequestInProgress;
        if (sidebarGoogleButton is not null)
        {
            sidebarGoogleButton.Enabled = enabled;
            sidebarGoogleButton.Text = configured ? "Masuk dengan Google" : "Google belum siap";
        }

        if (dashboardGoogleButton is not null)
        {
            dashboardGoogleButton.Enabled = enabled;
            dashboardGoogleButton.Text = "Google";
        }

        if (accountApi is null)
        {
            googleStatus.Text = googleClientId is null
                ? "Google belum dikonfigurasi pada server. Login Email tetap tersedia."
                : "Login Google membuka browser default untuk memilih akun.";
        }
    }

    private void SetAccountActionsEnabled(bool enabled)
    {
        foreach (Control control in accountActions.Controls)
        {
            control.Enabled = enabled;
        }

        foreach (Control control in dashboardAccountActions.Controls)
        {
            control.Enabled = enabled;
        }

        if (enabled)
        {
            UpdateGoogleButtons();
        }
    }

    private void UpdateDashboard()
    {
        var signedIn = accountApi is not null;
        accountStatus.Text = signedIn ? accountEmail ?? "Akun aktif" : "Belum masuk";
        accountDetail.Text = signedIn
            ? $"{accountDevices.Count} perangkat · sesi tetap berjalan saat jendela ditutup."
            : "Gunakan kode sementara atau masuk untuk mengelola perangkat.";
        dashboardAccountTitle.Text = signedIn ? accountEmail ?? "Akun aktif" : "Belum masuk";
        dashboardAccountDetail.Text = signedIn
            ? $"{accountDevices.Count} identitas perangkat terdaftar pada akun ini."
            : "Masuk agar perangkat lain dapat ditemukan dan sesi dapat dimulai.";
        dashboardDeviceCount.Text = signedIn ? accountDevices.Count.ToString() : "—";

        var hostShares = accountShareTasks.Count;
        dashboardSessionStatus.Text = requestedAccountSessionId is not null
            ? "Menunggu"
            : activeControllerSessionId is not null
                ? "Tampilan"
                : hostShares > 0
                    ? "Berbagi"
                    : "Siaga";
        dashboardSecurityStatus.Text = "Host";

        if (signedIn)
        {
            connectionPill.Text = "Akun aktif";
            connectionPill.PillColor = AppTheme.SuccessSoft;
            connectionPill.TextColor = AppTheme.Success;
        }
        else
        {
            connectionPill.Text = "Mode tanpa akun";
            connectionPill.PillColor = AppTheme.WarningSoft;
            connectionPill.TextColor = AppTheme.Warning;
        }
    }

    private void UpdateDevicesSummary()
    {
        if (accountApi is null)
        {
            devicesSummary.Text = "Masuk untuk memuat perangkat dari akun Anda.";
            return;
        }

        devicesSummary.Text = accountDevices.Count == 0
            ? "Belum ada perangkat terdaftar di akun ini."
            : $"{accountDevices.Count} perangkat terdaftar · status online langsung belum tersedia.";
    }

    private async Task InitializeAsync()
    {
        await RestoreAccountSessionAsync();
        await LoadGoogleConfigurationAsync();
        if (preferences.AutomaticUpdateChecks)
        {
            await CheckForUpdatesAsync(automatic: true);
        }
    }

    private async Task LoadGoogleConfigurationAsync()
    {
        try
        {
            using var client = new RemoteApiClient();
            var config = await client.GetGoogleOAuthConfigAsync();
            googleClientId = config.Enabled ? config.ClientId : null;
            UpdateGoogleButtons();
        }
        catch (RemoteApiException ex)
        {
            googleClientId = null;
            UpdateGoogleButtons();
            googleStatus.Text = $"Google belum tersedia di server ({ex.Message}). Login Email tetap tersedia.";
        }
        catch (HttpRequestException ex)
        {
            googleClientId = null;
            UpdateGoogleButtons();
            googleStatus.Text = $"Tidak dapat memeriksa Google di server: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            googleClientId = null;
            UpdateGoogleButtons();
            googleStatus.Text = $"Pemeriksaan Google melewati batas waktu: {ex.Message}";
        }
    }

    private async Task OpenAccountAsync(bool createAccount)
    {
        if (accountRequestInProgress)
        {
            return;
        }

        using var dialog = new AccountLoginDialog(createAccount);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        accountRequestInProgress = true;
        SetAccountActionsEnabled(false);
        accountDetail.Text = "Menghubungkan ke server…";
        RemoteApiClient? newApi = null;
        try
        {
            var credentials = dialog.Credentials;
            newApi = new RemoteApiClient();
            await newApi.LoginAsync(credentials.Email, credentials.Password, credentials.CreateAccount);
            await CompleteAccountLoginAsync(newApi, credentials.Email);
            newApi = null;
        }
        catch (RemoteApiException ex)
        {
            SetAccountNotice($"Akun belum terhubung: {ex.Message}", error: true);
            MessageBox.Show(this, ex.Message, "Akun Nexa Remote",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (HttpRequestException ex)
        {
            SetAccountNotice("Server tidak tersedia.", error: true);
            MessageBox.Show(this, $"Tidak dapat terhubung ke server.\n{ex.Message}",
                "Akun Nexa Remote", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (TaskCanceledException ex)
        {
            SetAccountNotice("Waktu koneksi habis.", error: true);
            MessageBox.Show(this, $"Permintaan ke server melewati batas waktu.\n{ex.Message}",
                "Akun Nexa Remote", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (CryptographicException ex)
        {
            SetAccountNotice("Identitas perangkat tidak tersedia.", error: true);
            MessageBox.Show(this, $"Tidak dapat membuka identitas perangkat.\n{ex.Message}",
                "Akun Nexa Remote", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (PlatformNotSupportedException ex)
        {
            SetAccountNotice("Windows diperlukan.", error: true);
            MessageBox.Show(this, ex.Message, "Akun Nexa Remote",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            newApi?.Dispose();
            accountRequestInProgress = false;
            SetAccountActionsEnabled(true);
            UpdateDashboard();
        }
    }

    private async Task SignInWithGoogleAsync()
    {
        if (accountRequestInProgress || string.IsNullOrWhiteSpace(googleClientId))
        {
            return;
        }

        accountRequestInProgress = true;
        SetAccountActionsEnabled(false);
        accountDetail.Text = "Membuka Google di browser…";
        RemoteApiClient? newApi = null;
        try
        {
            newApi = new RemoteApiClient();
            var idToken = await GoogleOAuthClient.SignInAsync(googleClientId, newApi);
            var email = await newApi.LoginWithGoogleAsync(idToken);
            await CompleteAccountLoginAsync(newApi, email);
            newApi = null;
        }
        catch (RemoteApiException ex)
        {
            SetAccountNotice($"Login Google gagal: {ex.Message}", error: true);
            MessageBox.Show(this, ex.Message, "Login Google",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (HttpRequestException ex)
        {
            SetAccountNotice("Server Google tidak tersedia.", error: true);
            MessageBox.Show(this, ex.Message, "Login Google",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (TaskCanceledException ex)
        {
            SetAccountNotice("Login Google melewati batas waktu.", error: true);
            MessageBox.Show(this, ex.Message, "Login Google",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (TimeoutException ex)
        {
            SetAccountNotice("Login Google melewati batas waktu.", error: true);
            MessageBox.Show(this, ex.Message, "Login Google",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (InvalidOperationException ex)
        {
            SetAccountNotice("Login Google dibatalkan.", error: true);
            MessageBox.Show(this, ex.Message, "Login Google",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (CryptographicException ex)
        {
            SetAccountNotice("Identitas perangkat tidak tersedia.", error: true);
            MessageBox.Show(this, ex.Message, "Login Google",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (PlatformNotSupportedException ex)
        {
            SetAccountNotice("Windows diperlukan.", error: true);
            MessageBox.Show(this, ex.Message, "Login Google",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            newApi?.Dispose();
            accountRequestInProgress = false;
            SetAccountActionsEnabled(true);
            UpdateGoogleButtons();
            UpdateDashboard();
        }
    }

    private async Task CompleteAccountLoginAsync(
        RemoteApiClient newApi,
        string email,
        bool navigateToDevices = true)
    {
        var hostIdentity = DeviceIdentity.LoadOrCreate(DeviceKeyRole.Host);
        var controllerIdentity = DeviceIdentity.LoadOrCreate(DeviceKeyRole.Controller);
        var hostDevice = await newApi.RegisterDeviceAsync(
            $"{Environment.MachineName} (Host)",
            DeviceKeyRole.Host,
            hostIdentity);
        await newApi.RegisterDeviceAsync(
            $"{Environment.MachineName} (Controller)",
            DeviceKeyRole.Controller,
            controllerIdentity);

        var devices = await newApi.GetDevicesAsync();
        var previousApi = accountApi;
        accountApi = newApi;
        accountEmail = email;
        accountHostIdentity = hostIdentity;
        accountControllerIdentity = controllerIdentity;
        accountHostDevice = hostDevice;
        accountSessionRefreshRetryAfter = default;
        previousApi?.Dispose();
        ResetTrustedView();
        DisplayDevices(devices);
        RebuildAccountActions();
        accountSessionTimer.Start();
        if (navigateToDevices)
        {
            NavigateTo(AppPage.Devices);
        }
        else
        {
            NavigateTo(AppPage.Dashboard);
        }

        SetAccountNotice($"{devices.Count} perangkat dimuat. Sesi Host tetap berjalan saat jendela ditutup.");
        SaveAccountSession();
    }

    private void SaveAccountSession()
    {
        if (accountApi?.RefreshToken is not { Length: > 0 } refreshToken ||
            string.IsNullOrWhiteSpace(accountEmail))
        {
            return;
        }

        try
        {
            AccountSessionStore.Save(accountEmail, refreshToken);
        }
        catch (Exception ex) when (
            ex is IOException or
            UnauthorizedAccessException or
            CryptographicException or
            NotSupportedException)
        {
            SetAccountNotice(
                $"Login berhasil, tetapi sesi tidak dapat disimpan: {ex.Message}",
                error: true);
        }
    }

    private async Task RestoreAccountSessionAsync()
    {
        var stored = AccountSessionStore.Load();
        if (stored is null)
        {
            return;
        }

        accountDetail.Text = $"Memulihkan sesi {stored.Email}…";
        RemoteApiClient? restoredApi = null;
        try
        {
            restoredApi = new RemoteApiClient();
            await restoredApi.RefreshSessionAsync(stored.RefreshToken);
            if (restoredApi.RefreshToken is { Length: > 0 } rotatedToken)
            {
                try
                {
                    AccountSessionStore.Save(stored.Email, rotatedToken);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            await CompleteAccountLoginAsync(restoredApi, stored.Email, navigateToDevices: false);
            restoredApi = null;
            SetAccountNotice($"Sesi {stored.Email} dipulihkan.");
        }
        catch (RemoteApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            AccountSessionStore.Clear();
            SetAccountNotice("Sesi tersimpan sudah berakhir. Silakan masuk lagi.", error: true);
        }
        catch (RemoteApiException ex)
        {
            SetAccountNotice($"Tidak dapat memulihkan sesi: {ex.Message}", error: true);
        }
        catch (HttpRequestException)
        {
            SetAccountNotice(
                "Tidak dapat memulihkan sesi karena server tidak tersedia. Sesi tersimpan dipertahankan.",
                error: true);
        }
        catch (TaskCanceledException)
        {
            SetAccountNotice(
                "Pemulihan sesi melewati batas waktu. Sesi tersimpan dipertahankan.",
                error: true);
        }
        catch (Exception ex) when (ex is CryptographicException or NotSupportedException)
        {
            SetAccountNotice($"Sesi tersimpan tidak dapat dibuka: {ex.Message}", error: true);
        }
        finally
        {
            restoredApi?.Dispose();
            UpdateDashboard();
        }
    }

    private async Task EnsureAccountSessionFreshAsync()
    {
        if (accountApi is null ||
            accountSessionRefreshRunning ||
            accountApi.AccessTokenExpiresAt - DateTimeOffset.UtcNow > TimeSpan.FromMinutes(5) ||
            DateTimeOffset.UtcNow < accountSessionRefreshRetryAfter ||
            accountApi.RefreshToken is not { Length: > 0 } refreshToken)
        {
            return;
        }

        accountSessionRefreshRunning = true;
        try
        {
            await accountApi.RefreshSessionAsync(refreshToken);
            accountSessionRefreshRetryAfter = default;
            SaveAccountSession();
        }
        catch (RemoteApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            AccountSessionStore.Clear();
            accountSessionRefreshRetryAfter = DateTimeOffset.UtcNow.AddMinutes(5);
            await HandleExpiredAccountSessionAsync();
        }
        catch (HttpRequestException)
        {
            accountSessionRefreshRetryAfter = DateTimeOffset.UtcNow.AddSeconds(30);
            SetAccountNotice(
                "Sesi login tidak dapat diperbarui karena server tidak tersedia. Mencoba lagi…",
                error: true);
        }
        catch (TaskCanceledException)
        {
            accountSessionRefreshRetryAfter = DateTimeOffset.UtcNow.AddSeconds(30);
            SetAccountNotice(
                "Pembaruan sesi login melewati batas waktu. Mencoba lagi…",
                error: true);
        }
        catch (RemoteApiException ex)
        {
            accountSessionRefreshRetryAfter = DateTimeOffset.UtcNow.AddSeconds(30);
            SetAccountNotice($"Sesi login tidak dapat diperbarui: {ex.Message}", error: true);
        }
        finally
        {
            accountSessionRefreshRunning = false;
        }
    }

    private async Task HandleExpiredAccountSessionAsync()
    {
        if (requestedAccountSessionId is not null ||
            activeControllerSessionId is not null ||
            accountShareCancellations.Count > 0)
        {
            SetAccountNotice(
                "Sesi login berakhir. Akhiri sesi remote yang aktif lalu masuk lagi.",
                error: true);
            return;
        }

        await ChangeAccountAsync();
        SetAccountNotice("Sesi login berakhir. Silakan masuk lagi.", error: true);
    }

    private Task ChangeAccountAsync()
    {
        if (requestedAccountSessionId is not null ||
            activeControllerSessionId is not null ||
            accountShareCancellations.Count > 0)
        {
            MessageBox.Show(this,
                "Akhiri sesi remote yang sedang berlangsung sebelum keluar atau mengganti akun.",
                "Sesi masih aktif",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return Task.CompletedTask;
        }

        accountSessionTimer.Stop();
        AccountSessionStore.Clear();
        accountSessionRefreshRetryAfter = default;
        accountApi?.Dispose();
        accountApi = null;
        accountEmail = null;
        accountHostIdentity = null;
        accountControllerIdentity = null;
        accountHostDevice = null;
        ResetTrustedView();
        DisplayDevices([]);
        RebuildAccountActions();
        NavigateTo(AppPage.Dashboard);
        SetAccountNotice("Anda telah keluar. Remote Support tanpa akun tetap tersedia.");
        return Task.CompletedTask;
    }

    private async Task RefreshDevicesAsync()
    {
        if (accountApi is null)
        {
            MessageBox.Show(this, "Masuk ke akun terlebih dahulu untuk melihat perangkat.",
                "Perangkat Saya", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        devicesSummary.Text = "Memuat perangkat…";
        try
        {
            DisplayDevices(await accountApi.GetDevicesAsync());
        }
        catch (RemoteApiException ex)
        {
            devicesSummary.Text = $"Tidak dapat memuat perangkat: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            devicesSummary.Text = $"Server tidak tersedia: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            devicesSummary.Text = $"Waktu permintaan habis: {ex.Message}";
        }
    }

    private void DisplayDevices(IReadOnlyList<RemoteApiClient.DeviceResponse> devices)
    {
        accountDevices.Clear();
        accountDevices.AddRange(devices);
        deviceRowsById.Clear();
        deviceList.SuspendLayout();
        deviceList.Controls.Clear();
        var width = Math.Max(320, deviceList.ClientSize.Width - 18);
        foreach (var device in devices.OrderBy(device => device.Name, StringComparer.OrdinalIgnoreCase))
        {
            var row = new DeviceRow(device, RoleFor(device))
            {
                Margin = new Padding(4, 4, 4, 0),
                Width = width,
            };
            row.Click += (_, _) => SelectDevice(device);
            row.DoubleClick += async (_, _) =>
            {
                if (IsRemoteHostDevice(device))
                {
                    await RequestAccountSessionAsync(device);
                }
            };
            deviceRowsById[device.Id] = row;
            deviceList.Controls.Add(row);
        }

        deviceList.ResumeLayout();
        devicesEmptyState.Text = accountApi is null
            ? "Belum masuk.\nMasuk ke akun untuk melihat Host dan Controller yang terdaftar."
            : "Belum ada perangkat terdaftar di akun ini.\nMasuk dengan akun yang sama di komputer lain untuk mendaftarkan perangkat.";
        devicesEmptyState.Visible = devices.Count == 0;

        var keep = selectedDevice is not null
            ? devices.FirstOrDefault(device => device.Id == selectedDevice.Id)
            : null;
        if (keep is not null)
        {
            SelectDevice(keep);
        }
        else if (devices.Count > 0)
        {
            SelectDevice(devices[0]);
        }
        else
        {
            selectedDevice = null;
            selectedDeviceName.Text = "Belum ada perangkat";
            selectedDeviceMeta.Text = accountApi is null
                ? "Masuk untuk mengelola perangkat."
                : "Daftar perangkat masih kosong.";
            devicePreviewStatus.Text = accountApi is null
                ? "Masuk ke akun agar perangkat lain dapat ditemukan."
                : "Daftarkan akun yang sama di komputer lain untuk memulai sesi tampilan.";
            viewModeButton.Enabled = false;
            requestFullAccess.Enabled = false;
            requestFullAccess.Checked = false;
        }

        UpdateDevicesSummary();
        UpdateDashboard();
    }

    private void SelectDevice(RemoteApiClient.DeviceResponse device)
    {
        selectedDevice = device;
        foreach (var row in deviceRowsById.Values)
        {
            row.Selected = row.Device.Id == device.Id;
        }

        selectedDeviceName.Text = device.Name;
        selectedDeviceMeta.Text =
            $"{RoleFor(device)} · terakhir aktif {device.LastSeenAt.ToLocalTime():g}";
        var canView = IsRemoteHostDevice(device);
        viewModeButton.Enabled = canView && accountApi is not null;
        requestFullAccess.Enabled = canView && accountApi is not null;
        if (!requestFullAccess.Enabled)
        {
            requestFullAccess.Checked = false;
        }
        devicePreviewStatus.Text = accountApi is null
            ? "Masuk ke akun untuk memulai sesi tampilan."
            : device.Id == accountHostDevice?.Id
                ? "Ini Host pada perangkat ini. Pilih Host dari komputer lain untuk memulai sesi."
                : !IsHostDevice(device)
                    ? "Perangkat ini berperan sebagai Controller. Pilih perangkat Host untuk memulai sesi tampilan."
                    : "Siap meminta sesi. Host harus menyetujui permintaan sebelum layar ditampilkan.";
        UpdateDashboard();
    }

    private static string RoleFor(RemoteApiClient.DeviceResponse device) =>
        device.Name.EndsWith(" (Host)", StringComparison.OrdinalIgnoreCase)
            ? "Host"
            : device.Name.EndsWith(" (Controller)", StringComparison.OrdinalIgnoreCase)
                ? "Controller"
                : "Perangkat";

    private static bool IsHostDevice(RemoteApiClient.DeviceResponse device) =>
        device.Name.EndsWith(" (Host)", StringComparison.OrdinalIgnoreCase);

    private bool IsRemoteHostDevice(RemoteApiClient.DeviceResponse device) =>
        IsHostDevice(device) && device.Id != accountHostDevice?.Id;

    private async Task RequestAccountSessionAsync(RemoteApiClient.DeviceResponse device)
    {
        if (accountApi is null || accountControllerIdentity is null)
        {
            MessageBox.Show(this, "Masuk ke akun terlebih dahulu untuk memulai sesi perangkat.",
                "Mode Tampilan", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (!IsHostDevice(device) || device.Id == accountHostDevice?.Id)
        {
            MessageBox.Show(this, "Pilih perangkat Host lain yang terdaftar pada akun ini.",
                "Mode Tampilan", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (requestedAccountSessionId is not null || activeControllerSessionId is not null)
        {
            MessageBox.Show(this, "Akhiri sesi tampilan yang sedang aktif sebelum memulai sesi lain.",
                "Mode Tampilan", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var wantsFullAccess = requestFullAccess.Checked;
        devicePreviewStatus.Text = wantsFullAccess
            ? "Mengirim permintaan akses penuh. Host harus menyetujui izin koneksi."
            : "Mengirim permintaan. Host harus menyetujui izin koneksi.";
        viewModeButton.Enabled = false;
        requestFullAccess.Enabled = false;
        try
        {
            var session = await accountApi.RequestSessionAsync(
                device.Id,
                accountControllerIdentity,
                wantsFullAccess);
            requestedAccountSessionId = session.Id;
            devicePreviewStatus.Text = session.Status == "Approved"
                ? "Perangkat ini dipercaya. Menghubungkan ke sesi tampilan…"
                : wantsFullAccess
                    ? "Menunggu persetujuan Host untuk akses penuh…"
                    : "Permintaan dikirim. Menunggu persetujuan di perangkat Host…";
        }
        catch (RemoteApiException ex)
        {
            devicePreviewStatus.Text = $"Permintaan sesi gagal: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            devicePreviewStatus.Text = $"Server tidak tersedia: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            devicePreviewStatus.Text = $"Permintaan sesi melewati batas waktu: {ex.Message}";
        }
        finally
        {
            viewModeButton.Enabled = IsRemoteHostDevice(device);
            requestFullAccess.Enabled = viewModeButton.Enabled;
            requestFullAccess.Checked = false;
            UpdateDashboard();
        }
    }

    private async Task PollAccountSessionsAsync()
    {
        if (accountSessionPolling || accountApi is null || accountClosing)
        {
            return;
        }

        accountSessionPolling = true;
        try
        {
            await EnsureAccountSessionFreshAsync();
            if (accountApi is null)
            {
                return;
            }

            await PollIncomingAccountSessionsAsync();
            await PollTrustedAccountSessionsAsync();
            await PollControllerAccountSessionAsync();
        }
        finally
        {
            accountSessionPolling = false;
        }
    }

    private async Task PollIncomingAccountSessionsAsync()
    {
        if (accountApi is null || accountHostIdentity is null)
        {
            return;
        }

        try
        {
            var pendingSessions = await accountApi.GetPendingSessionsAsync(accountHostIdentity.Fingerprint);
            foreach (var pending in pendingSessions)
            {
                if (!promptedAccountSessions.Add(pending.Id))
                {
                    continue;
                }

                try
                {
                    DialogResult decision;
                    bool trustController;
                    bool fullAccess;
                    using (var approval = new SessionApprovalDialog(pending))
                    {
                        if (Visible)
                        {
                            decision = approval.ShowDialog(this);
                        }
                        else
                        {
                            approval.StartPosition = FormStartPosition.CenterScreen;
                            approval.ShowInTaskbar = true;
                            approval.TopMost = true;
                            decision = approval.ShowDialog();
                        }

                        trustController = approval.TrustController;
                        fullAccess = approval.GrantFullAccess;
                    }

                    var approved = decision == DialogResult.Yes;
                    var grantFullAccess = approved && fullAccess;
                    var result = await accountApi.DecideSessionAsync(
                        pending.Id,
                        accountHostIdentity.Fingerprint,
                        DeviceKeyRole.Host,
                        approved,
                        trustController: approved && trustController);
                    if (result.Status == "Approved")
                    {
                        StartAccountHostShare(pending.Id, pending.ControllerName, grantFullAccess);
                    }
                }
                catch (RemoteApiException ex)
                {
                    SetAccountNotice($"Permintaan sesi tidak dapat diproses: {ex.Message}", error: true);
                }
                catch (HttpRequestException ex)
                {
                    SetAccountNotice($"Server tidak tersedia saat memproses permintaan: {ex.Message}", error: true);
                }
                catch (TaskCanceledException ex)
                {
                    SetAccountNotice($"Waktu persetujuan sesi habis: {ex.Message}", error: true);
                }
                finally
                {
                    promptedAccountSessions.Remove(pending.Id);
                }
            }
        }
        catch (RemoteApiException ex)
        {
            SetAccountNotice($"Tidak dapat memeriksa permintaan Host: {ex.Message}", error: true);
        }
        catch (HttpRequestException ex)
        {
            SetAccountNotice($"Server tidak tersedia saat memeriksa permintaan Host: {ex.Message}", error: true);
        }
        catch (TaskCanceledException)
        {
            SetAccountNotice("Pemeriksaan permintaan Host melewati batas waktu.", error: true);
        }
    }

    private async Task PollTrustedAccountSessionsAsync()
    {
        if (accountApi is null || accountHostIdentity is null)
        {
            return;
        }

        try
        {
            var trustedSessions = await accountApi.GetTrustedActiveSessionsAsync(accountHostIdentity.Fingerprint);
            foreach (var session in trustedSessions)
            {
                if (!accountShareTasks.ContainsKey(session.Id))
                {
                    StartAccountHostShare(session.Id, session.ControllerName);
                }
            }

            if (accountDetail.Text.StartsWith("Tidak dapat memeriksa sesi terpercaya:", StringComparison.Ordinal) ||
                accountDetail.Text.StartsWith("Server tidak tersedia saat memeriksa sesi terpercaya:", StringComparison.Ordinal) ||
                accountDetail.Text.StartsWith("Pemeriksaan sesi terpercaya melewati batas waktu.", StringComparison.Ordinal))
            {
                SetAccountNotice("Server kembali terhubung.");
            }
        }
        catch (RemoteApiException ex)
        {
            SetAccountNotice($"Tidak dapat memeriksa sesi terpercaya: {ex.Message}", error: true);
        }
        catch (HttpRequestException ex)
        {
            SetAccountNotice($"Server tidak tersedia saat memeriksa sesi terpercaya: {ex.Message}", error: true);
        }
        catch (TaskCanceledException ex)
        {
            SetAccountNotice($"Pemeriksaan sesi terpercaya melewati batas waktu: {ex.Message}", error: true);
        }
    }

    private async Task PollControllerAccountSessionAsync()
    {
        if (accountApi is null || accountControllerIdentity is null)
        {
            return;
        }

        var sessionId = requestedAccountSessionId ?? activeControllerSessionId;
        if (sessionId is null)
        {
            return;
        }

        try
        {
            var session = await accountApi.GetSessionAsync(sessionId.Value);
            if (session.Status == "Approved" && requestedAccountSessionId == sessionId)
            {
                requestedAccountSessionId = null;
                activeControllerSessionId = sessionId;
                devicePreviewStatus.Text = "Sesi disetujui. Membuka tampilan layar…";
                var viewer = new ScreenViewerForm(accountApi, accountControllerIdentity, sessionId.Value);
                accountViewer = viewer;
                viewer.FormClosed += async (_, _) =>
                {
                    if (ReferenceEquals(accountViewer, viewer))
                    {
                        accountViewer = null;
                    }

                    if (!accountClosing)
                    {
                        await EndAccountControllerSessionAsync(sessionId.Value);
                    }

                    activeControllerSessionId = null;
                    if (!accountClosing)
                    {
                        devicePreviewStatus.Text =
                            "Sesi tampilan berakhir. Pilih Mulai mode tampilan untuk menyambung lagi.";
                        UpdateDashboard();
                    }
                };
                viewer.Show();
                viewer.Activate();
                UpdateDashboard();
            }
            else if (session.Status is "Ended" or "Rejected")
            {
                requestedAccountSessionId = null;
                if (activeControllerSessionId == sessionId)
                {
                    accountViewer?.Close();
                    activeControllerSessionId = null;
                }
                devicePreviewStatus.Text = session.Status == "Rejected"
                    ? "Host menolak permintaan sesi."
                    : "Sesi tampilan telah berakhir.";
                UpdateDashboard();
            }
            else if (session.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                requestedAccountSessionId = null;
                devicePreviewStatus.Text = "Permintaan sesi kedaluwarsa sebelum disetujui.";
                UpdateDashboard();
            }
        }
        catch (RemoteApiException ex)
        {
            requestedAccountSessionId = null;
            devicePreviewStatus.Text = $"Tidak dapat memeriksa sesi: {ex.Message}";
            UpdateDashboard();
        }
        catch (HttpRequestException ex)
        {
            devicePreviewStatus.Text = $"Server tidak tersedia saat memeriksa sesi: {ex.Message}";
        }
        catch (TaskCanceledException)
        {
            devicePreviewStatus.Text = "Pemeriksaan sesi melewati batas waktu.";
        }
    }

    private void StartAccountHostShare(Guid sessionId, string controllerName, bool grantFullAccess = false)
    {
        if (accountHostIdentity is null || accountShareCancellations.ContainsKey(sessionId))
        {
            return;
        }

        var cancellation = new CancellationTokenSource();
        accountShareCancellations.Add(sessionId, cancellation);
        accountShareTasks.Add(sessionId, RunAccountHostShareAsync(
            sessionId,
            controllerName,
            grantFullAccess,
            cancellation));
        UpdateDashboard();
    }

    private async Task RunAccountHostShareAsync(
        Guid sessionId,
        string controllerName,
        bool grantFullAccess,
        CancellationTokenSource cancellation)
    {
        if (accountApi is null || accountHostIdentity is null)
        {
            return;
        }

        var api = accountApi;
        var identity = accountHostIdentity;
        using var notice = new HostScreenShareForm(
            controllerName,
            cancellation.Cancel,
            async token => await api.TrustControllerAsync(
                sessionId,
                identity.Fingerprint,
                identity,
                token));
        hostNotices.Add(notice);
        try
        {
            notice.Show(this);
            notice.Activate();
            var socket = await accountApi.ConnectScreenAsync(
                sessionId,
                accountHostIdentity,
                DeviceKeyRole.Host,
                cancellation.Token);
            using var connection = new HostShareConnection(socket);
            notice.AttachConnection(connection);
            using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            var receiveTask = connection.ReceiveAsync(sessionCancellation.Token);
            notice.SetStatus(grantFullAccess
                ? "Terhubung. Meminta akses penuh untuk sesi ini..."
                : "Terhubung. Tutup jendela ini untuk menghentikan sesi.");
            if (grantFullAccess)
            {
                try
                {
                    await connection.RequestControlAsync(true, sessionCancellation.Token);
                }
                catch (Exception ex) when (ex is InvalidOperationException or WebSocketException)
                {
                    notice.SetStatus($"Terhubung, tetapi akses penuh gagal diminta: {ex.Message}");
                }
            }

            try
            {
                await ScreenFrameStreamer.StreamAsync(connection, notice, sessionCancellation.Token);
            }
            finally
            {
                sessionCancellation.Cancel();
                try
                {
                    await receiveTask;
                }
                catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
                {
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (RemoteApiException ex)
        {
            SetAccountNotice($"Sesi Host ditolak: {ex.Message}", error: true);
        }
        catch (HttpRequestException ex)
        {
            SetAccountNotice($"Server tidak tersedia untuk sesi Host: {ex.Message}", error: true);
        }
        catch (WebSocketException ex)
        {
            if (!cancellation.IsCancellationRequested)
            {
                SetAccountNotice($"Sesi Host terputus: {ex.Message}", error: true);
            }
        }
        catch (TaskCanceledException ex)
        {
            SetAccountNotice($"Koneksi sesi Host melewati batas waktu: {ex.Message}", error: true);
        }
        catch (InvalidOperationException ex)
        {
            SetAccountNotice($"Berbagi layar gagal: {ex.Message}", error: true);
        }
        finally
        {
            hostNotices.Remove(notice);
            if (accountApi is not null && accountHostIdentity is not null)
            {
                try
                {
                    await accountApi.EndSessionAsync(
                        sessionId,
                        accountHostIdentity.Fingerprint,
                        accountHostIdentity,
                        DeviceKeyRole.Host);
                }
                catch (RemoteApiException ex)
                {
                    SetAccountNotice($"Sesi Host tidak dapat diakhiri dengan bersih: {ex.Message}", error: true);
                }
                catch (HttpRequestException ex)
                {
                    SetAccountNotice($"Server tidak tersedia saat mengakhiri sesi Host: {ex.Message}", error: true);
                }
                catch (TaskCanceledException)
                {
                    SetAccountNotice("Pengakhiran sesi Host melewati batas waktu.", error: true);
                }
            }

            accountShareCancellations.Remove(sessionId);
            accountShareTasks.Remove(sessionId);
            cancellation.Dispose();
            UpdateDashboard();
        }
    }

    private async Task EndAccountControllerSessionAsync(Guid sessionId)
    {
        if (accountApi is null || accountControllerIdentity is null)
        {
            return;
        }

        try
        {
            await accountApi.EndSessionAsync(
                sessionId,
                accountControllerIdentity.Fingerprint,
                accountControllerIdentity,
                DeviceKeyRole.Controller);
        }
        catch (RemoteApiException ex)
        {
            devicePreviewStatus.Text = $"Sesi Controller tidak dapat diakhiri: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            devicePreviewStatus.Text = $"Server tidak tersedia saat mengakhiri sesi: {ex.Message}";
        }
        catch (TaskCanceledException)
        {
            devicePreviewStatus.Text = "Pengakhiran sesi Controller melewati batas waktu.";
        }
    }

    private void SetAccountNotice(string message, bool error = false)
    {
        accountDetail.Text = message;
        accountDetail.ForeColor = error ? Color.FromArgb(248, 113, 113) : AppTheme.SidebarMuted;
        if (dashboardAccountDetail is not null)
        {
            dashboardAccountDetail.Text = message;
            dashboardAccountDetail.ForeColor = error ? AppTheme.Danger : AppTheme.Muted;
        }
    }

    private void HandleWindowClosing(object? sender, FormClosingEventArgs e)
    {
        if (exitRequested ||
            !preferences.MinimizeToTray ||
            e.CloseReason != CloseReason.UserClosing)
        {
            return;
        }

        EnsureTrayIcon();
        e.Cancel = true;
        Hide();
        if (!balloonShown && trayIcon is not null)
        {
            balloonShown = true;
            trayIcon.ShowBalloonTip(
                3000,
                "Nexa Remote tetap berjalan",
                "Akun, Remote Support, dan sesi aktif tetap tersedia di latar belakang.",
                ToolTipIcon.Info);
        }
    }

    private async Task HandleShutdownAsync(FormClosingEventArgs e)
    {
        if (e.Cancel || shutdownStarted)
        {
            return;
        }

        shutdownStarted = true;
        accountClosing = true;
        accountSessionTimer.Stop();
        var controllerSessionId = activeControllerSessionId ?? requestedAccountSessionId;
        foreach (var cancellation in accountShareCancellations.Values.ToArray())
        {
            cancellation.Cancel();
        }

        var hasWork = controllerSessionId is not null ||
                      accountShareTasks.Count > 0 ||
                      supportView is not null;
        if (!hasWork)
        {
            return;
        }

        e.Cancel = true;
        Enabled = false;
        try
        {
            if (accountViewer is not null)
            {
                accountViewer.Close();
                accountViewer = null;
            }

            if (controllerSessionId is not null)
            {
                await EndAccountControllerSessionAsync(controllerSessionId.Value);
            }

            if (accountShareTasks.Count > 0)
            {
                try
                {
                    await Task.WhenAll(accountShareTasks.Values.ToArray());
                }
                catch (Exception ex) when (
                    ex is RemoteApiException or HttpRequestException or TaskCanceledException or
                    WebSocketException or InvalidOperationException)
                {
                }
            }

            if (supportView is not null)
            {
                try
                {
                    await supportView.ShutdownAsync();
                }
                catch (Exception ex) when (
                    ex is RemoteApiException or HttpRequestException or TaskCanceledException)
                {
                }
            }
        }
        finally
        {
            exitRequested = true;
            Close();
        }
    }

    private void CleanupOnClosed()
    {
        accountSessionTimer.Stop();
        accountSessionTimer.Dispose();
        applicationMenu.Dispose();
        foreach (var notice in hostNotices.ToArray())
        {
            try
            {
                notice.Close();
                notice.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        hostNotices.Clear();
        if (trayIcon is not null)
        {
            trayIcon.Visible = false;
            trayIcon.ContextMenuStrip?.Dispose();
            trayIcon.Dispose();
            trayIcon = null;
        }

        accountApi?.Dispose();
        accountApi = null;
        supportView?.Dispose();
        supportView = null;
        updateCancellation?.Dispose();
        updateCancellation = null;

        if (preferences.KeepComputerAwake)
        {
            try
            {
                AppPreferences.SetKeepComputerAwake(false);
            }
            catch (Win32Exception)
            {
            }
        }
    }

    private void EnsureTrayIcon()
    {
        if (trayIcon is not null)
        {
            trayIcon.Visible = true;
            return;
        }

        var menu = AppTheme.ContextMenu();
        menu.Items.Add("Buka Nexa Remote", null, (_, _) => RestoreFromTray());
        menu.Items.Add("Remote Support", null, (_, _) =>
        {
            RestoreFromTray();
            NavigateTo(AppPage.Support);
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Periksa pembaruan", null, async (_, _) => await CheckForUpdatesAsync());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Keluar", null, (_, _) =>
        {
            exitRequested = true;
            Close();
        });
        trayIcon = new NotifyIcon
        {
            ContextMenuStrip = menu,
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application,
            Text = "Nexa Remote",
            Visible = true,
        };
        trayIcon.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
    }

    private ContextMenuStrip CreateApplicationMenu()
    {
        var menu = AppTheme.ContextMenu();
        menu.Items.Add("Remote Support", null, (_, _) => NavigateTo(AppPage.Support));
        menu.Items.Add("Perangkat", null, (_, _) => NavigateTo(AppPage.Devices));
        menu.Items.Add("Pengaturan", null, (_, _) => NavigateTo(AppPage.Settings));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Bantuan & umpan balik", null, (_, _) => ShowHelpAndFeedback());
        menu.Items.Add("Hubungi kami", null, (_, _) => OpenContactPage());
        menu.Items.Add("Tentang Nexa Remote", null, (_, _) => ShowAbout());
        menu.Items.Add(new ToolStripSeparator());
        updateMenuItem.Click += async (_, _) => await CheckForUpdatesAsync();
        menu.Items.Add(updateMenuItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Keluar", null, (_, _) =>
        {
            exitRequested = true;
            Close();
        });
        return menu;
    }

    private string? SavePreferences(AppPreferences updated)
    {
        var previous = preferences;
        try
        {
            if (updated.StartWithWindows != previous.StartWithWindows)
            {
                AppPreferences.SetStartWithWindows(updated.StartWithWindows);
            }

            if (updated.KeepComputerAwake != previous.KeepComputerAwake)
            {
                AppPreferences.SetKeepComputerAwake(updated.KeepComputerAwake);
            }

            updated.Save();
            preferences = updated;
            return null;
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or Win32Exception or
            InvalidOperationException or System.Security.SecurityException)
        {
            try
            {
                if (updated.StartWithWindows != previous.StartWithWindows)
                {
                    AppPreferences.SetStartWithWindows(previous.StartWithWindows);
                }

                if (updated.KeepComputerAwake != previous.KeepComputerAwake)
                {
                    AppPreferences.SetKeepComputerAwake(previous.KeepComputerAwake);
                }
            }
            catch (Exception revertException) when (
                revertException is Win32Exception or InvalidOperationException or
                UnauthorizedAccessException or System.Security.SecurityException)
            {
            }

            return $"Tidak dapat menyimpan pengaturan: {ex.Message}";
        }
    }

    private void ShowHelpAndFeedback()
    {
        MessageBox.Show(
            this,
            "Tampilan layar: pilih perangkat Host lain di halaman Perangkat, lalu tekan " +
            "\"Mulai mode tampilan\". Host harus menyetujui permintaan.\n\n" +
            "Remote Support tanpa login: buka halaman Remote Support dan masukkan Device ID " +
            "Host beserta kode sementara.\n\n" +
            "Jendela dapat ditutup dan Nexa Remote tetap berjalan di tray. Untuk benar-benar " +
            "keluar, gunakan menu tray atau menu aplikasi > Keluar.",
            "Bantuan & umpan balik",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private void OpenContactPage()
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://cslink.web.id/") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, $"Tidak dapat membuka halaman kontak.\n{ex.Message}",
                "Hubungi kami", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ShowAbout()
    {
        MessageBox.Show(
            this,
            $"Nexa Remote\nVersi {Application.ProductVersion}\nBuild {AppBuildInfo.BuildNumber}\n\n" +
            "Aplikasi remote access Windows dengan sumber terbuka.\n" +
            "Stream layar berjalan di jendela terpisah dan mengikuti resolusi Host.",
            "Tentang Nexa Remote",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private async Task CheckForUpdatesAsync(bool automatic = false)
    {
        if (updateCheckRunning)
        {
            return;
        }

        updateCheckRunning = true;
        updatePill.Enabled = false;
        updatePill.Text = "Memeriksa…";
        try
        {
            using var updateClient = new AppUpdateClient();
            var update = await updateClient.CheckAsync(AppBuildInfo.BuildNumber);
            if (update is null)
            {
                updatePill.Text = "Terbaru";
                updateMenuItem.Text = "Periksa pembaruan";
                if (!automatic)
                {
                    MessageBox.Show(
                        this,
                        $"Nexa Remote sudah versi terbaru (build {AppBuildInfo.BuildNumber}).",
                        "Periksa pembaruan",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }

                return;
            }

            updatePill.Text = $"Build {update.BuildNumber} tersedia";
            updateMenuItem.Text = $"Pembaruan build {update.BuildNumber}";
            if (automatic)
            {
                return;
            }

            var confirmation = MessageBox.Show(
                this,
                "Build baru tersedia.\n\n" +
                $"Build terpasang: {AppBuildInfo.BuildNumber}\n" +
                $"Build baru: {update.BuildNumber} ({update.Version})\n\n" +
                $"Catatan rilis:\n{update.ReleaseNotes}\n\n" +
                "Installer belum ditandatangani Authenticode. Windows dapat menampilkan " +
                "peringatan publisher tidak dikenal. Lanjutkan hanya jika Anda memercayai cslink.web.id.\n\n" +
                "Unduh dan buka installer?",
                "Pembaruan Nexa Remote",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);
            if (confirmation != DialogResult.Yes)
            {
                return;
            }

            await DownloadAndLaunchAsync(updateClient, update);
        }
        catch (RemoteApiException ex)
        {
            ShowUpdateError($"Tidak dapat memeriksa pembaruan.\n\n{ex.Message}", automatic);
        }
        catch (HttpRequestException ex)
        {
            ShowUpdateError($"Layanan pembaruan tidak terjangkau.\n\n{ex.Message}", automatic);
        }
        catch (TaskCanceledException ex)
        {
            ShowUpdateError($"Permintaan pembaruan melewati batas waktu.\n\n{ex.Message}", automatic);
        }
        catch (InvalidDataException ex)
        {
            ShowUpdateError($"Paket pembaruan tidak dapat diverifikasi.\n\n{ex.Message}", automatic);
        }
        catch (IOException ex)
        {
            ShowUpdateError($"Installer pembaruan tidak dapat disimpan.\n\n{ex.Message}", automatic);
        }
        catch (UnauthorizedAccessException ex)
        {
            ShowUpdateError($"Akses ditolak saat menyimpan installer.\n\n{ex.Message}", automatic);
        }
        catch (Win32Exception ex)
        {
            ShowUpdateError($"Windows tidak dapat membuka installer.\n\n{ex.Message}", automatic);
        }
        catch (InvalidOperationException ex)
        {
            ShowUpdateError($"Pembaruan tidak dapat dijalankan.\n\n{ex.Message}", automatic);
        }
        finally
        {
            updateCheckRunning = false;
            updatePill.Enabled = true;
            if (updatePill.Text == "Memeriksa…")
            {
                updatePill.Text = "Periksa pembaruan";
            }
        }
    }

    private async Task DownloadAndLaunchAsync(AppUpdateClient client, AppUpdateManifest update)
    {
        updateCancellation?.Dispose();
        updateCancellation = new CancellationTokenSource();
        updateCancelled = false;
        ShowUpdateOverlay(update);
        try
        {
            var progress = new Progress<AppUpdateProgress>(ApplyUpdateProgress);
            var installerPath = await client.DownloadInstallerAsync(
                update,
                progress,
                updateCancellation.Token);
            updateProgressLocked = true;
            updateProgress.Value = 1;
            updatePercent.Text = "100%";
            updateStage.Text = "Membuka installer…";
            updateDetail.Text = "Ikuti petunjuk Windows. Installer dapat menutup Nexa Remote untuk mengganti berkas.";
            var installer = Process.Start(new ProcessStartInfo(installerPath) { UseShellExecute = true });
            if (installer is null)
            {
                throw new InvalidOperationException("Windows tidak membuka installer pembaruan.");
            }

            updateStage.Text = "Installer telah dibuka.";
            updateDetail.Text = "Selesaikan pemasangan di jendela Windows. Setelah selesai, buka Nexa Remote kembali.";
            updateCancelButton.Visible = false;
            updateCloseButton.Visible = true;
            updateCloseButton.Enabled = true;
            updatePill.Text = "Pembaruan siap";
        }
        catch (OperationCanceledException) when (updateCancellation.IsCancellationRequested)
        {
            updateCancelled = true;
            updateProgressLocked = true;
            updateStage.ForeColor = AppTheme.Warning;
            updateStage.Text = "Unduhan dibatalkan.";
            updateDetail.Text = "Tidak ada perubahan yang dilakukan. Anda dapat memeriksa pembaruan lagi kapan saja.";
            updateProgress.Value = 0;
            updatePercent.Text = "—";
            updateCancelButton.Visible = false;
            updateCloseButton.Visible = true;
            updateCloseButton.Enabled = true;
            updatePill.Text = "Periksa pembaruan";
        }
        catch (TaskCanceledException ex)
        {
            ShowOverlayUpdateError($"Waktu unduhan habis.\n{ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            ShowOverlayUpdateError($"Server pembaruan tidak terjangkau.\n{ex.Message}");
        }
        catch (InvalidDataException ex)
        {
            ShowOverlayUpdateError($"Installer tidak lolos verifikasi.\n{ex.Message}");
        }
        catch (IOException ex)
        {
            ShowOverlayUpdateError($"Installer tidak dapat disimpan.\n{ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            ShowOverlayUpdateError($"Akses penyimpanan ditolak.\n{ex.Message}");
        }
        catch (Win32Exception ex)
        {
            ShowOverlayUpdateError($"Windows tidak dapat membuka installer.\n{ex.Message}");
        }
        catch (InvalidOperationException ex)
        {
            ShowOverlayUpdateError($"Installer tidak dapat dijalankan.\n{ex.Message}");
        }
        finally
        {
            if (updateCancelled)
            {
                updatePill.Text = "Periksa pembaruan";
            }
        }
    }

    private void ShowUpdateOverlay(AppUpdateManifest update)
    {
        updateProgressLocked = false;
        updateTitle.Text = $"Memperbarui ke build {update.BuildNumber}";
        updateStage.ForeColor = AppTheme.Accent;
        updateStage.Text = "Mengunduh installer…";
        updateDetail.Text = "Menghubungkan ke server pembaruan…";
        updateProgress.Value = 0;
        updateProgress.FillColor = AppTheme.Accent;
        updatePercent.Text = "0%";
        updateCancelButton.Visible = true;
        updateCancelButton.Enabled = true;
        updateCloseButton.Visible = false;
        updateOverlay.Visible = true;
        updateOverlay.BringToFront();
    }

    private void ApplyUpdateProgress(AppUpdateProgress update)
    {
        if (updateOverlay.IsDisposed || updateProgressLocked)
        {
            return;
        }

        switch (update.Stage)
        {
            case "verify":
                updateProgress.Value = 1;
                updatePercent.Text = "100%";
                updateStage.Text = "Memverifikasi SHA-256…";
                updateDetail.Text = "Memeriksa keutuhan installer sebelum dibuka.";
                updateCancelButton.Visible = false;
                break;
            case "done":
                updateStage.Text = "Verifikasi selesai.";
                updateCancelButton.Visible = false;
                break;
            default:
                var fraction = update.TotalBytes is > 0
                    ? Math.Clamp(update.ReceivedBytes / (double)update.TotalBytes.Value, 0d, 1d)
                    : 0d;
                updateProgress.Value = fraction;
                updatePercent.Text = update.TotalBytes is > 0
                    ? $"{fraction * 100:0}%"
                    : "…";
                updateDetail.Text = update.TotalBytes is > 0
                    ? $"{FormatBytes(update.ReceivedBytes)} dari {FormatBytes(update.TotalBytes.Value)}"
                    : $"{FormatBytes(update.ReceivedBytes)} terunduh";
                updateStage.Text = "Mengunduh installer…";
                break;
        }
    }

    private void ShowUpdateError(string message, bool automatic)
    {
        if (updateOverlay.Visible)
        {
            ShowOverlayUpdateError(message);
            return;
        }

        if (!automatic)
        {
            MessageBox.Show(this, message, "Pembaruan gagal",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        updatePill.Text = "Pembaruan gagal";
    }

    private void ShowOverlayUpdateError(string message)
    {
        updateProgressLocked = true;
        updateStage.ForeColor = AppTheme.Danger;
        updateStage.Text = "Pembaruan gagal.";
        updateDetail.Text = message;
        updateProgress.FillColor = AppTheme.Danger;
        updatePercent.Text = "—";
        updateCancelButton.Visible = false;
        updateCloseButton.Visible = true;
        updateCloseButton.Enabled = true;
        updatePill.Text = "Pembaruan gagal";
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024d:0.0} KB";
        }

        return $"{bytes / (1024d * 1024d):0.0} MB";
    }
}

internal enum AppPage
{
    Dashboard,
    Devices,
    Support,
    Trusted,
    Settings,
}
