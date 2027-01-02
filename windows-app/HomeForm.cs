using System.ComponentModel;

using System.Diagnostics;

using System.Globalization;

using System.Net;

using System.Net.Http;

using System.Net.WebSockets;

using System.Runtime.InteropServices;

using System.Security.Cryptography;

using System.Text.Json;

using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class HomeForm : Form
{
    private const int SidebarWidth = 240;
    private const int TopBarHeight = 48;
    private static readonly TimeSpan DevicePresenceRefreshInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DeviceOnlineWindow = TimeSpan.FromSeconds(60);
    private DateTimeOffset nextDevicePresenceRefresh;
    private readonly System.Windows.Forms.Timer accountSessionTimer;
    private readonly Dictionary<Guid, bool> selfSessionModes = [];
    private readonly Dictionary<Guid, CancellationTokenSource> accountShareCancellations = [];
    private readonly Dictionary<Guid, Task> accountShareTasks = [];
    private readonly List<HostScreenShareForm> hostNotices = [];
    private readonly List<RemoteApiClient.DeviceResponse> accountDevices = [];
    private readonly Dictionary<Guid, DeviceRow> deviceRowsById = [];
    private readonly Dictionary<Guid, FavoriteDevice> favoritesById = [];
    private readonly HashSet<Guid> blockedAccountSessions = [];
    private readonly HashSet<Guid> hiddenPowerSessions = [];
    private readonly ContextMenuStrip applicationMenu;
    private readonly ContextMenuStrip accountMenu;
    private readonly ToolTip accountDetailTip = new();
    private readonly ToolStripMenuItem updateMenuItem = new("Check for updates");
    private AppPreferences preferences;
    private RemoteApiClient? accountApi;
    private NotifyIcon? trayIcon;
    private DeviceIdentity? accountIdentity;
    private RemoteApiClient.DeviceResponse? accountDevice;
    private RemoteApiClient.DeviceResponse? selectedDevice;
    private Guid? requestedAccountSessionId;
    private Guid? activeControllerSessionId;
    private Guid? requestedAccountDeviceId;
    private Guid? activeControllerDeviceId;
    private Guid? suppressViewerClosedNoticeSessionId;
    private bool requestedAccountFullAccess;
    private bool activeControllerFullAccess;
    private string? powerSessionStartError;
    private bool remotePowerActionInProgress;
    private ScreenViewerForm? accountViewer;
    private Guid? activeTransferSessionId;
    private FileTransferForm? accountTransferForm;
    private SessionDataChannel? accountTransferChannel;
    private CancellationTokenSource? activeTransferCancellation;
    private string? googleClientId;
    private string? githubClientId;
    private bool googleConfigLoadFailed;
    private bool githubConfigLoadFailed;
    private string? googleConfigLoadError;
    private string? githubConfigLoadError;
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
    private TableLayoutPanel mainArea = null!;
    private Panel headerPanel = null!;
    private Panel topBar = null!;
    private Panel getStartedPage = null!;
    private Label pageTitle = null!;
    private Label pageSubtitle = null!;
    private Font pageTitleFont = null!;
    private Font settingsPageTitleFont = null!;
    private FlatButton pageMenuButton = null!;
    private PillLabel connectionPill = null!;
    private FlatButton updatePill = null!;
    private LightSectionHeader remoteAccessNav = null!;
    private LightNavButton devicesNav = null!;
    private LightNavButton getStartedNav = null!;
    private LightSectionHeader supportNav = null!;
    private LightNavButton startSessionNav = null!;
    private LightNavButton trustedNav = null!;
    private FlowLayoutPanel navFlow = null!;
    private Label sidebarDeviceHint = null!;
    private readonly List<LightNavButton> sidebarDeviceRows = [];
    private readonly Dictionary<Guid, LightNavButton> sidebarDeviceRowsById = [];
    private Label accountStatus = null!;
    private Label accountDetail = null!;
    private Label accountChevron = null!;
    private Panel accountPanel = null!;
    private AvatarControl accountAvatar = null!;
    private ProviderButton? getStartedGoogleButton;
    private ProviderButton? getStartedEmailButton;
    private ConsentCheckBox? getStartedConsent;
    private bool remoteAccessExpanded = true;
    private bool supportExpanded = true;
    private CaptionButton maximizeButton = null!;
    private bool windowMaximized;
    private Panel dashboardPage = null!;
    private TableLayoutPanel? dashboardActions;
    private Panel devicesPage = null!;
    private FlowLayoutPanel deviceList = null!;
    private Label devicesSummary = null!;
    private Label devicesEmptyState = null!;
    private FlatButton devicesAddButton = null!;
    private Label devicesActionStatus = null!;
    private Panel supportPage = null!;
    private RemoteSupportView? supportView;
    private Panel trustedPage = null!;
    private Panel trustedBody = null!;
    private Panel trustedSignedOut = null!;
    private FavoriteDeviceView? trustedView;
    private FlatButton favoriteAddButton = null!;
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
        Text = "NexaDesk";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.None;
        MinimumSize = new Size(920, 680);
        ClientSize = new Size(920, 680);
        BackColor = AppTheme.HomeCanvas;
        Font = AppTheme.Font(10);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
        KeyPreview = true;
        applicationMenu = CreateApplicationMenu();
        accountMenu = CreateAccountMenu();
        var shell = new TableLayoutPanel
        {
            BackColor = AppTheme.HomeCanvas,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            RowCount = 2,
        };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, TopBarHeight));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        topBar = BuildTopBar();
        shell.Controls.Add(topBar, 0, 0);
        var body = new TableLayoutPanel
        {
            BackColor = AppTheme.HomeCanvas,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            RowCount = 1,
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SidebarWidth));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.Controls.Add(BuildSidebar(), 0, 0);
        body.Controls.Add(BuildMainArea(), 1, 0);
        shell.Controls.Add(body, 0, 1);
        Controls.Add(shell);
        accountSessionTimer = new System.Windows.Forms.Timer
        {
            Interval = 1000
        };
        accountSessionTimer.Tick += async (_, _) => await PollAccountSessionsAsync();
        Load += async (_, _) =>
       {
           MaximizedBounds = SystemInformation.WorkingArea;
           await InitializeAsync();
       };
        FormClosing += HandleWindowClosing;
        FormClosing += async (_, e) => await HandleShutdownAsync(e);
        FormClosed += (_, _) => CleanupOnClosed();
        RebuildAccountActions();
        UpdateDashboard();
        NavigateTo(AppPage.GetStarted);
    }
    private Panel BuildTopBar()
    {
        var bar = new Panel
        {
            BackColor = AppTheme.HomeSidebar,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
        };
        bar.Paint += (_, eventArgs) =>
       {
           using var pen = new Pen(AppTheme.HomeBorder);
           eventArgs.Graphics.DrawLine(pen, 0, bar.ClientSize.Height - 1, bar.ClientSize.Width, bar.ClientSize.Height - 1);
       };
        bar.MouseDown += (_, _) => DragWindow();
        bar.DoubleClick += (_, _) => ToggleMaximize();
        var icon = new PictureBox
        {
            BackColor = Color.Transparent,
            Image = (Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application).ToBitmap(),
            Location = new Point(14, 12),
            Size = new Size(24, 24),
            SizeMode = PictureBoxSizeMode.Zoom,
        };
        icon.MouseDown += (_, _) => DragWindow();
        icon.DoubleClick += (_, _) => ToggleMaximize();
        bar.Controls.Add(icon);
        var wordmark = AppTheme.Label("NexaDesk", 10.5f, AppTheme.HomeText, FontStyle.Bold);
        wordmark.Location = new Point(46, 14);
        wordmark.MouseDown += (_, _) => DragWindow();
        wordmark.DoubleClick += (_, _) => ToggleMaximize();
        bar.Controls.Add(wordmark);
        var menuButton = new FlatButton
        {
            AccessibleName = "Menu aplikasi",
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Glyph = "\uE700",
            ShowFocusRing = false,
            Size = new Size(34, 30),
            Style = FlatButtonStyle.Ghost,
        };
        menuButton.Click += (_, _) =>
        {
            menuButton.Active = true;
            applicationMenu.Show(
                bar,
                new Point(
                    Math.Max(0, bar.ClientSize.Width - 272 - 6),
                    TopBarHeight + 2));
        };
        applicationMenu.Closed += (_, _) => menuButton.Active = false;
        bar.Controls.Add(menuButton);
        var minimize = new CaptionButton("\uE921", closeButton: false);
        minimize.Click += (_, _) => WindowState = FormWindowState.Minimized;
        bar.Controls.Add(minimize);
        maximizeButton = new CaptionButton("\uE922", closeButton: false);
        maximizeButton.Click += (_, _) => ToggleMaximize();
        bar.Controls.Add(maximizeButton);
        var close = new CaptionButton("\uE8BB", closeButton: true);
        close.Click += (_, _) => Close();
        bar.Controls.Add(close);
        void LayoutHeader()
        {
            var right = bar.ClientSize.Width - 4;
            close.Location = new Point(right - close.Width, 0);
            maximizeButton.Location = new Point(close.Left - maximizeButton.Width, 0);
            minimize.Location = new Point(maximizeButton.Left - minimize.Width, 0);
            menuButton.Location = new Point(minimize.Left - menuButton.Width - 6, 9);
        }
        bar.Resize += (_, _) => LayoutHeader();
        LayoutHeader();
        return bar;
    }
    private void DragWindow()
    {
        if (WindowState == FormWindowState.Maximized)
        {
            return;
        }
        NativeMethods.ReleaseCapture();
        NativeMethods.SendMessage(Handle, 0xA1, (IntPtr)0x2, IntPtr.Zero);
    }
    private void ToggleMaximize()
    {
        if (WindowState == FormWindowState.Maximized)
        {
            WindowState = FormWindowState.Normal;
            windowMaximized = false;
        }
        else
        {
            MaximizedBounds = SystemInformation.WorkingArea;
            WindowState = FormWindowState.Maximized;
            windowMaximized = true;
        }
        maximizeButton.Glyph = windowMaximized ? "\uE923" : "\uE922";
        maximizeButton.Invalidate();
    }
    private int appliedCornerPreference = -1;
    protected override void OnHandleCreated(EventArgs eventArgs)
    {
        base.OnHandleCreated(eventArgs);
        UpdateWindowCornerPreference();
    }
    protected override void OnResize(EventArgs eventArgs)
    {
        base.OnResize(eventArgs);
        UpdateWindowCornerPreference();
    }
    private void UpdateWindowCornerPreference()
    {
        if (!IsHandleCreated)
        {
            return;
        }
        var preference = WindowState == FormWindowState.Maximized ? 1 : 2;
        if (appliedCornerPreference == preference)
        {
            return;
        }
        if (NativeMethods.DwmSetWindowAttribute(
                Handle,
                33,
                ref preference,
                sizeof(int)) == 0)
        {
            appliedCornerPreference = preference;
        }
    }
    private const int WmNcHitTest = 0x0084;
    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        if (message.Msg != WmNcHitTest || (int)message.Result != 1 || WindowState == FormWindowState.Maximized)
        {
            return;
        }
        var screenPoint = new Point(unchecked((short)(long)message.LParam), unchecked((short)((long)message.LParam >> 16)));
        var point = PointToClient(screenPoint);
        const int grip = 6;
        var left = point.X <= grip;
        var right = point.X >= ClientSize.Width - grip;
        var top = point.Y <= grip;
        var bottom = point.Y >= ClientSize.Height - grip;
        message.Result = (IntPtr)(top && left ? 13 : top && right ? 14 : bottom && left ? 16 : bottom && right ? 17 : left ? 10 : right ? 11 : top ? 12 : bottom ? 15 : 1);
    }
    private Panel BuildSidebar()
    {
        var sidebar = new Panel
        {
            BackColor = AppTheme.HomeSidebar,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
        };
        sidebar.Paint += (_, eventArgs) =>
        {
            using var pen = new Pen(AppTheme.HomeBorder);
            eventArgs.Graphics.DrawLine(pen, sidebar.ClientSize.Width - 1, 0, sidebar.ClientSize.Width - 1, sidebar.ClientSize.Height);
        };

        accountPanel = new Panel
        {
            BackColor = AppTheme.HomeSidebar,
            Dock = DockStyle.Bottom,
            Height = 106,
            Margin = Padding.Empty,
        };
        var accountDivider = new Panel
        {
            BackColor = AppTheme.HomeBorder,
            Location = new Point(0, 0),
            Size = new Size(SidebarWidth, 1),
        };
        accountPanel.Controls.Add(accountDivider);
        accountAvatar = new AvatarControl
        {
            Location = new Point(27, 24),
        };
        accountPanel.Controls.Add(accountAvatar);
        accountStatus = AppTheme.Label("Log In", 9.4f, AppTheme.HomeText, FontStyle.Bold, autoSize: false);
        accountStatus.Font = AppFonts.CreateSemibold(9.4f);
        accountStatus.AutoEllipsis = true;
        accountStatus.Bounds = new Rectangle(72, 25, SidebarWidth - 100, 19);
        accountPanel.Controls.Add(accountStatus);
        accountDetail = AppTheme.Label("Start Remote Access", 7.9f, AppTheme.HomeMuted, autoSize: false);
        accountDetail.AutoEllipsis = false;
        accountDetail.Bounds = new Rectangle(72, 44, SidebarWidth - 88, 19);
        accountDetail.TextChanged += (_, _) => accountDetailTip.SetToolTip(accountDetail, accountDetail.Text);
        accountDetailTip.SetToolTip(accountDetail, accountDetail.Text);
        accountPanel.Controls.Add(accountDetail);

        void OpenAccountPanelMenu(Control anchor)
        {
            if (accountApi is null)
            {
                _ = OpenOtherLoginMethodsAsync();
                return;
            }

            accountMenu.Show(anchor, new Point(0, 0));
        }

        accountChevron = AppTheme.Label("⋮", 12f, AppTheme.HomeMuted);
        accountChevron.AutoSize = false;
        accountChevron.Bounds = new Rectangle(SidebarWidth - 34, 31, 24, 24);
        accountChevron.Cursor = Cursors.Hand;
        accountChevron.TextAlign = ContentAlignment.MiddleCenter;
        accountChevron.Click += (_, _) => OpenAccountPanelMenu(accountChevron);
        accountPanel.Controls.Add(accountChevron);
        accountAvatar.Cursor = Cursors.Hand;
        accountAvatar.Click += (_, _) => OpenAccountPanelMenu(accountAvatar);
        accountStatus.Cursor = Cursors.Hand;
        accountStatus.Click += (_, _) => OpenAccountPanelMenu(accountStatus);
        accountDetail.Cursor = Cursors.Hand;
        accountDetail.Click += (_, _) => OpenAccountPanelMenu(accountDetail);
        sidebar.Controls.Add(accountPanel);

        var navHost = new Panel
        {
            AutoScroll = true,
            BackColor = AppTheme.HomeSidebar,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = new Padding(0, 9, 0, 8),
        };
        navFlow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = AppTheme.HomeSidebar,
            Dock = DockStyle.Top,
            FlowDirection = FlowDirection.TopDown,
            Margin = Padding.Empty,
            WrapContents = false,
        };
        navHost.Controls.Add(navFlow);
        sidebar.Controls.Add(navHost);
        navHost.BringToFront();

        remoteAccessNav = new LightSectionHeader("\uE8B9", "Remote Access")
        {
            Cursor = Cursors.Hand,
            Height = 36,
            Margin = Padding.Empty,
            Width = SidebarWidth,
        };
        remoteAccessNav.Click += (_, _) => SetRemoteAccessExpanded(!remoteAccessExpanded);
        navFlow.Controls.Add(remoteAccessNav);

        getStartedNav = new LightNavButton("\uE72A", "Get Started")
        {
            IconCircleColor = AppTheme.HomeAccent,
            Margin = Padding.Empty,
            Visible = false,
            Width = SidebarWidth,
        };
        getStartedNav.ShowStatusDot = false;
        getStartedNav.Click += (_, _) => NavigateTo(AppPage.GetStarted);
        navFlow.Controls.Add(getStartedNav);

        devicesNav = new LightNavButton("\uE8A9", "All Devices")
        {
            Indent = 32,
            Margin = new Padding(0, 6, 0, 0),
            Visible = false,
            Width = SidebarWidth,
        };
        devicesNav.ShowStatusDot = false;
        devicesNav.Click += (_, _) => NavigateTo(AppPage.Devices);
        navFlow.Controls.Add(devicesNav);

        sidebarDeviceHint = AppTheme.MutedLabel("Devices load after you sign in.", 8.2f);
        sidebarDeviceHint.AutoSize = false;
        sidebarDeviceHint.Margin = new Padding(74, 2, 8, 4);
        sidebarDeviceHint.Size = new Size(SidebarWidth - 82, 36);
        sidebarDeviceHint.Visible = false;
        navFlow.Controls.Add(sidebarDeviceHint);

        supportNav = new LightSectionHeader("\uE716", "Remote Support")
        {
            Cursor = Cursors.Hand,
            Height = 36,
            Margin = new Padding(0, 4, 0, 0),
            Width = SidebarWidth,
        };
        supportNav.Click += (_, _) => SetSupportExpanded(!supportExpanded);
        navFlow.Controls.Add(supportNav);

        startSessionNav = new LightNavButton("\uE768", "Start Session")
        {
            IconBackgroundColor = AppTheme.HomeAccent,
            IconSize = 24,
            Margin = Padding.Empty,
            Width = SidebarWidth,
        };
        startSessionNav.ShowStatusDot = false;
        startSessionNav.Click += (_, _) => NavigateTo(AppPage.Support);
        navFlow.Controls.Add(startSessionNav);

        trustedNav = new LightNavButton("\uE735", "Favorite Device")
        {
            IconBackgroundColor = AppTheme.HomeAccent,
            IconSize = 24,
            Margin = Padding.Empty,
            Width = SidebarWidth,
        };
        trustedNav.ShowStatusDot = false;
        trustedNav.Click += (_, _) => NavigateTo(AppPage.Trusted);
        navFlow.Controls.Add(trustedNav);

        navFlow.Resize += (_, _) =>
        {
            var width = Math.Max(120, navFlow.ClientSize.Width);
            foreach (Control control in navFlow.Controls)
            {
                control.Width = width;
            }
        };
        return sidebar;
    }
    private void SetRemoteAccessExpanded(bool expanded)
    {
        remoteAccessExpanded = expanded;
        remoteAccessNav.Collapsed = !expanded;
        ApplyRemoteAccessVisibility();
    }
    private void SetSupportExpanded(bool expanded)
    {
        supportExpanded = expanded;
        supportNav.Collapsed = !expanded;
        startSessionNav.Visible = expanded;
        trustedNav.Visible = expanded;
    }
    private void ApplyRemoteAccessVisibility()
    {
        var signedIn = accountApi is not null;
        getStartedNav.Visible = remoteAccessExpanded && !signedIn;
        devicesNav.Visible = remoteAccessExpanded && signedIn;
        foreach (var row in sidebarDeviceRows)
        {
            row.Visible = remoteAccessExpanded;
        }
        sidebarDeviceHint.Visible = remoteAccessExpanded && signedIn && accountDevices.Count == 0;
    }
    private TableLayoutPanel BuildMainArea()
    {
        var main = new TableLayoutPanel
        {
            BackColor = AppTheme.HomeCanvas,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = new Padding(37, 0, 37, 16),
            RowCount = 2,
        };
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        main.RowStyles.Add(new RowStyle(SizeType.Absolute, 67));
        main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        mainArea = main;

        var header = new Panel
        {
            BackColor = AppTheme.HomeCanvas,
            Dock = DockStyle.Fill,
        };
        headerPanel = header;
        connectionPill = new PillLabel("Ready")
        {
            Location = new Point(0, 21),
            Size = new Size(64, 24),
            PillColor = Color.FromArgb(23, 26, 31),
            TextColor = Color.White,
            DotColor = Color.FromArgb(34, 197, 94),
            BorderColor = Color.Transparent,
            BorderThickness = 0,
            ShowDot = true,
        };
        header.Controls.Add(connectionPill);
        pageTitleFont = AppTheme.Font(17.5f, FontStyle.Bold);
        settingsPageTitleFont = AppTheme.Font(18f, FontStyle.Bold);
        pageTitle = AppTheme.Label(Environment.MachineName, 17.5f, AppTheme.HomeText, FontStyle.Bold, autoSize: false);
        pageTitle.Font = pageTitleFont;
        pageTitle.AutoEllipsis = false;
        pageTitle.Bounds = new Rectangle(0, 14, 300, 40);
        header.Controls.Add(pageTitle);
        pageMenuButton = new FlatButton
        {
            AccessibleName = "Page menu",
            Font = AppTheme.Font(11.5f),
            Size = new Size(30, 30),
            Style = FlatButtonStyle.Ghost,
            Text = "⋮",
        };
        pageMenuButton.Click += (_, _) =>
            applicationMenu.Show(pageMenuButton, new Point(0, pageMenuButton.Height));
        header.Controls.Add(pageMenuButton);
        pageSubtitle = AppTheme.Label("NexaDesk account, devices, and session overview.", 8.6f, AppTheme.HomeMuted, autoSize: false);
        pageSubtitle.Bounds = new Rectangle(1, 58, 560, 18);
        pageSubtitle.Visible = false;
        header.Controls.Add(pageSubtitle);
        updatePill = new FlatButton
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Glyph = "\uE895",
            Size = new Size(150, 32),
            Style = FlatButtonStyle.Secondary,
            Text = "Check for updates",
        };
        updatePill.Click += async (_, _) => await CheckForUpdatesAsync();
        header.Controls.Add(updatePill);
        devicesAddButton = new FlatButton
        {
            AccessibleName = "Add devices",
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            CornerRadius = 7,
            Font = AppFonts.CreateSemibold(9.2f),
            Size = new Size(164, 32),
            Style = FlatButtonStyle.Secondary,
            Text = "Add devices",
            Visible = false,
        };
        devicesAddButton.Click += (_, _) => ShowAddDevicesHint();
        header.Controls.Add(devicesAddButton);
        favoriteAddButton = new FlatButton
        {
            AccessibleName = "Add Favorite Device",
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            CornerRadius = 4,
            Font = AppFonts.CreateSemibold(9.2f),
            Size = new Size(162, 32),
            Style = FlatButtonStyle.Secondary,
            Text = "Add Favorite Device",
            Visible = false,
        };
        favoriteAddButton.Click += (_, _) =>
        {
            if (currentPage != AppPage.Trusted)
            {
                NavigateTo(AppPage.Trusted);
            }
            else
            {
                EnsureTrustedView();
            }

            trustedView?.AddFavorite();
        };
        header.Controls.Add(favoriteAddButton);

        void LayoutPageTitle()
        {
            var left = currentPage == AppPage.GetStarted
                ? Math.Max(0, (header.ClientSize.Width - 600) / 2)
                : connectionPill.Visible
                    ? connectionPill.Right + 4
                    : 0;
            var width = Math.Min(
                520,
                TextRenderer.MeasureText(pageTitle.Text, pageTitle.Font).Width + 4);
            var titleTop = currentPage switch
            {
                AppPage.Settings => 15,
                AppPage.Trusted => 19,
                _ => 14,
            };
            pageTitle.Bounds = new Rectangle(left, titleTop, Math.Max(60, width), 40);
            connectionPill.Location = new Point(0, 21);
            pageMenuButton.Location = new Point(pageTitle.Right - 9, 17);
            devicesAddButton.Location = new Point(
                Math.Max(0, header.ClientSize.Width - devicesAddButton.Width),
                17);
            favoriteAddButton.Location = new Point(
                Math.Max(0, header.ClientSize.Width - favoriteAddButton.Width),
                19);
        }

        pageTitle.TextChanged += (_, _) => LayoutPageTitle();
        connectionPill.VisibleChanged += (_, _) => LayoutPageTitle();
        connectionPill.SizeChanged += (_, _) => LayoutPageTitle();
        header.Resize += (_, _) =>
        {
            updatePill.Location = new Point(
                Math.Max(0, header.ClientSize.Width - updatePill.Width),
                22);
            LayoutPageTitle();
        };
        LayoutPageTitle();
        main.Controls.Add(header, 0, 0);

        pageHost = new Panel
        {
            BackColor = AppTheme.HomeCanvas,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 3, 0, 0),
        };
        getStartedPage = BuildGetStartedPage();
        dashboardPage = BuildDashboardPage();
        devicesPage = BuildDevicesPage();
        supportPage = new Panel
        {
            BackColor = AppTheme.HomeCanvas,
            Dock = DockStyle.Fill,
        };
        trustedPage = BuildTrustedPage();
        settingsPage = new Panel
        {
            BackColor = AppTheme.HomeCanvas,
            Dock = DockStyle.Fill,
        };
        updateOverlay = BuildUpdateOverlay();
        foreach (var page in new[]
                 {
                     getStartedPage,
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
            BackColor = AppTheme.HomeCanvas,
            Dock = DockStyle.Fill,
        };

        var heroCard = new RoundedPanel
        {
            BackColor = AppTheme.Surface,
            BorderColor = AppTheme.HomeBorder,
            BorderThickness = 1,
            CornerRadius = 8,
            Location = new Point(0, 0),
            Padding = Padding.Empty,
            Size = new Size(600, 294),
        };
        page.Controls.Add(heroCard);

        var hero = new DashboardHeroArt
        {
            Location = new Point(0, 0),
            Size = new Size(600, 237),
        };
        hero.Cursor = Cursors.Hand;
        hero.Click += async (_, _) => await ConnectSelectedDeviceAsync(viewOnly: false);
        heroCard.Controls.Add(hero);

        var connectLabel = AppTheme.Label("Connect Desktop", 11.5f, Color.White, FontStyle.Regular);
        connectLabel.Cursor = Cursors.Hand;
        connectLabel.Click += async (_, _) => await ConnectSelectedDeviceAsync(viewOnly: false);
        hero.Controls.Add(connectLabel);
        var connectArrow = AppTheme.Label("\uE72A", 10.5f, Color.White);
        connectArrow.AutoSize = false;
        connectArrow.Font = AppTheme.IconFont(10.5f);
        connectArrow.Size = new Size(24, 24);
        connectArrow.TextAlign = ContentAlignment.MiddleCenter;
        connectArrow.Cursor = Cursors.Hand;
        connectArrow.Click += async (_, _) => await ConnectSelectedDeviceAsync(viewOnly: false);
        hero.Controls.Add(connectArrow);
        void CenterHero()
        {
            var totalWidth = connectLabel.Width + 8 + connectArrow.Width;
            var left = (hero.ClientSize.Width - totalWidth) / 2;
            connectLabel.Location = new Point(left, 181);
            connectArrow.Location = new Point(left + connectLabel.Width + 4, 180);
        }

        hero.Resize += (_, _) => CenterHero();

        var actionBar = new Panel
        {
            BackColor = AppTheme.Surface,
            Location = new Point(0, 237),
            Size = new Size(600, 57),
        };
        actionBar.Paint += (_, eventArgs) =>
        {
            using var pen = new Pen(AppTheme.HomeBorder);
            eventArgs.Graphics.DrawLine(
                pen,
                0,
                0,
                Math.Max(0, actionBar.ClientSize.Width - 1),
                0);
        };
        dashboardActions = new TableLayoutPanel
        {
            BackColor = AppTheme.Surface,
            ColumnCount = 4,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            RowCount = 1,
        };
        dashboardActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36.3f));
        dashboardActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 27f));
        dashboardActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 29.8f));
        dashboardActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 6.9f));
        dashboardActions.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        actionBar.Controls.Add(dashboardActions);
        heroCard.Controls.Add(actionBar);
        RebuildDashboardActions();

        var quickLabel = AppTheme.Label("Quick Launch", 9.4f, AppTheme.HomeText);
        quickLabel.Font = AppFonts.CreateSemibold(9.4f);
        quickLabel.Location = new Point(2, 312);
        page.Controls.Add(quickLabel);
        var quickPanel = new DashedPanel
        {
            Location = new Point(0, 344),
            Size = new Size(600, 170),
        };
        var addLauncher = new AddLauncher();
        addLauncher.Click += (_, _) =>
            NavigateTo(accountApi is null ? AppPage.GetStarted : AppPage.Devices);
        quickPanel.Controls.Add(addLauncher);
        quickPanel.Resize += (_, _) =>
            addLauncher.Location = new Point(
                (quickPanel.ClientSize.Width - addLauncher.Width) / 2,
                (quickPanel.ClientSize.Height - addLauncher.Height) / 2);
        page.Controls.Add(quickPanel);

        void LayoutDashboard()
        {
            var width = Math.Min(600, page.ClientSize.Width);
            var left = Math.Max(0, (page.ClientSize.Width - width) / 2);
            heroCard.Bounds = new Rectangle(left, 0, width, 294);
            hero.Width = width;
            actionBar.Bounds = new Rectangle(0, 237, width, 57);
            quickLabel.Location = new Point(left + 2, 312);
            quickPanel.Bounds = new Rectangle(
                left,
                344,
                width,
                Math.Min(170, Math.Max(120, page.ClientSize.Height - 344 - 16)));
            CenterHero();
        }

        heroCard.Resize += (_, _) =>
        {
            hero.Width = heroCard.ClientSize.Width;
            actionBar.Bounds = new Rectangle(
                0,
                237,
                heroCard.ClientSize.Width,
                Math.Max(40, heroCard.ClientSize.Height - 237));
        };
        page.Resize += (_, _) => LayoutDashboard();
        LayoutDashboard();
        return page;
    }

    private Panel BuildGetStartedPage()
    {
        var page = new Panel
        {
            BackColor = AppTheme.HomeCanvas,
            Dock = DockStyle.Fill,
        };
        var content = new Panel
        {
            BackColor = AppTheme.HomeCanvas,
            Size = new Size(600, 468),
        };
        page.Controls.Add(content);

        var illustration = new GetStartedIllustration
        {
            Location = new Point(100, 0),
            Size = new Size(400, 250),
        };
        content.Controls.Add(illustration);

        var caption = AppTheme.Label(
            "One-click remote control to any device on the same account — drag-and-drop file " +
            "transfer and clipboard sharing for seamless, efficient operation",
            10.2f,
            AppTheme.HomeMuted,
            autoSize: false);
        caption.Bounds = new Rectangle(30, 258, 540, 48);
        caption.TextAlign = ContentAlignment.MiddleCenter;
        content.Controls.Add(caption);

        var dots = new PageDots
        {
            Location = new Point(260, 315),
            Size = new Size(80, 16),
        };
        content.Controls.Add(dots);

        var googleButton = new ProviderButton(SignInProvider.Google, "Google")
        {
            Location = new Point(100, 348),
            Size = new Size(230, 40),
        };
        googleButton.Click += async (_, _) => await SignInWithGoogleAsync();
        content.Controls.Add(googleButton);
        getStartedGoogleButton = googleButton;

        var emailButton = new ProviderButton(SignInProvider.Email, "Email")
        {
            Location = new Point(350, 348),
            Size = new Size(230, 40),
        };
        emailButton.Click += async (_, _) => await OpenEmailCodeLoginAsync();
        content.Controls.Add(emailButton);
        getStartedEmailButton = emailButton;

        var terms = new LinkLabel
        {
            AutoSize = false,
            BackColor = AppTheme.HomeCanvas,
            Font = AppTheme.Font(8.6f),
            ForeColor = AppTheme.HomeMuted,
            LinkColor = AppTheme.HomeAccent,
            ActiveLinkColor = AppTheme.HomeAccent,
            VisitedLinkColor = AppTheme.HomeAccent,
            LinkBehavior = LinkBehavior.HoverUnderline,
            Text = "By continuing, you agree to our Terms of Service and Privacy Policy.",
            TextAlign = ContentAlignment.MiddleCenter,
        };
        var termsIndex = terms.Text.IndexOf("Terms of Service", StringComparison.Ordinal);
        if (termsIndex >= 0)
        {
            terms.Links.Add(termsIndex, "Terms of Service".Length, "terms.html");
        }

        var privacyIndex = terms.Text.IndexOf("Privacy Policy", StringComparison.Ordinal);
        if (privacyIndex >= 0)
        {
            terms.Links.Add(privacyIndex, "Privacy Policy".Length, "privacy.html");
        }

        terms.LinkClicked += (_, eventArgs) =>
        {
            if (eventArgs.Link?.LinkData is string path)
            {
                OpenSitePage(path);
            }
        };
        content.Controls.Add(terms);

        var consent = new ConsentCheckBox
        {
            Checked = preferences.ShareAnonymousUsage,
            LineOne = "Help improve NexaDesk. Share anonymous data on the apps used during remote",
            LineTwoPrefix = "sessions. You can change this in Settings at any time. ",
            LinkText = "Learn more",
            Location = new Point(60, 426),
            Size = new Size(480, 38),
        };
        consent.CheckedChanged += (_, _) =>
        {
            preferences.ShareAnonymousUsage = consent.Checked;
            var error = SavePreferences(preferences);
            if (error is not null)
            {
                SetAccountNotice(error, error: true);
            }
        };
        consent.LearnMoreClicked += (_, _) => OpenSitePage("privacy.html");
        content.Controls.Add(consent);
        getStartedConsent = consent;

        void LayoutGetStarted()
        {
            var available = Math.Max(320, page.ClientSize.Width);
            var width = Math.Min(600, available);
            var left = Math.Max(0, (available - width) / 2);
            content.Bounds = new Rectangle(left, 0, width, Math.Min(468, Math.Max(420, page.ClientSize.Height)));
            var center = width / 2;
            illustration.Location = new Point(center - illustration.Width / 2, 0);
            caption.Bounds = new Rectangle(
                Math.Max(0, center - 270),
                258,
                Math.Min(540, width),
                48);
            dots.Location = new Point(center - dots.Width / 2, 315);
            googleButton.Location = new Point(center - 240, 348);
            emailButton.Location = new Point(center + 10, 348);
            terms.Bounds = new Rectangle(
                Math.Max(0, center - 240),
                400,
                Math.Min(480, width),
                20);
            consent.Location = new Point(Math.Max(0, center - 240), 426);
            consent.Width = Math.Min(480, width);
        }

        page.Resize += (_, _) => LayoutGetStarted();
        LayoutGetStarted();
        return page;
    }

    private void RebuildDashboardActions()
    {
        if (dashboardActions is null)
        {
            return;
        }

        dashboardActions.SuspendLayout();
        var oldControls = dashboardActions.Controls.Cast<Control>().ToArray();
        dashboardActions.Controls.Clear();
        foreach (var control in oldControls)
        {
            control.Dispose();
        }

        var order = MoreToolsCatalog.NormalizeOrder(preferences.MoreToolsOrder);
        for (var index = 0; index < 3; index++)
        {
            var tool = MoreToolsCatalog.Find(order[index]);
            var actionButton = new HomeActionButton(tool.ActionGlyph, tool.Title)
            {
                AccessibleName = tool.Title,
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
            };
            var toolId = tool.Id;
            actionButton.Click += async (_, _) => await InvokeMoreToolAsync(toolId);
            dashboardActions.Controls.Add(actionButton, index, 0);
        }

        var gridAction = new HomeActionButton("\uE8A9", string.Empty)
        {
            AccessibleName = "More tools",
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            ShowSeparator = false,
        };
        gridAction.Click += (_, _) => OpenMoreToolsDialog();
        dashboardActions.Controls.Add(gridAction, 3, 0);
        dashboardActions.ResumeLayout();
    }

    private void OpenMoreToolsDialog()
    {
        if (IsDisposed)
        {
            return;
        }

        using var scrim = new ModalScrim(this);
        using var dialog = new MoreToolsDialog(preferences.MoreToolsOrder, SaveMoreToolsOrder);
        dialog.OrderChanged += (_, _) => RebuildDashboardActions();
        scrim.Show(this);
        string? selectedToolId;
        try
        {
            // Own the dialog to the scrim so the dialog always stacks above it.
            dialog.ShowDialog(scrim);
            selectedToolId = dialog.SelectedToolId;
        }
        finally
        {
            if (scrim.Visible)
            {
                scrim.Close();
            }
        }

        if (selectedToolId is not null)
        {
            _ = InvokeMoreToolAsync(selectedToolId);
        }
    }

    private string? SaveMoreToolsOrder(IReadOnlyList<string> order)
    {
        var updated = preferences.Clone();
        updated.MoreToolsOrder = MoreToolsCatalog.NormalizeOrder(order);
        var error = SavePreferences(updated);
        if (error is null)
        {
            return null;
        }

        const string prefix = "Tidak dapat menyimpan pengaturan:";
        return error.StartsWith(prefix, StringComparison.Ordinal)
            ? $"Could not save settings:{error[prefix.Length..]}"
            : error;
    }

    private async Task InvokeMoreToolAsync(string toolId)
    {
        if (toolId == MoreToolsCatalog.FileTransfer)
        {
            await OpenFileTransferFromHomeAsync();
            return;
        }

        if (toolId == MoreToolsCatalog.Terminal)
        {
            await OpenTerminalFromHomeAsync();
            return;
        }

        if (toolId == MoreToolsCatalog.ViewMode)
        {
            await ConnectSelectedDeviceAsync(viewOnly: true);
            return;
        }

        if (toolId == MoreToolsCatalog.Restart)
        {
            await InvokeRemotePowerActionAsync(restart: true);
            return;
        }

        if (toolId == MoreToolsCatalog.ShutDown)
        {
            await InvokeRemotePowerActionAsync(restart: false);
            return;
        }

        var tool = MoreToolsCatalog.Find(toolId);
        var message = toolId switch
        {
            MoreToolsCatalog.PortForwarding =>
                "Port Forwarding is not available in this build yet.",
            MoreToolsCatalog.WakeOnLan =>
                "Wake-on-LAN is not available in this build yet.",
            _ => $"{tool.Title} is not available in this build yet.",
        };
        MessageBox.Show(
            this,
            message,
            tool.Title,
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private async Task ConnectSelectedDeviceAsync(bool viewOnly = false)
    {
        if (accountApi is null)
        {
            NavigateTo(AppPage.GetStarted);
            return;
        }

        if (selectedDevice is null)
        {
            NavigateTo(AppPage.Devices);
            return;
        }

        if (favoritesById.TryGetValue(selectedDevice.Id, out var favorite))
        {
            ConnectFavoriteDevice(favorite);
            return;
        }

        if (IsCurrentDevice(selectedDevice))
        {
            await RequestAccountSessionAsync(
                selectedDevice,
                viewOnly: viewOnly,
                selfSession: true);
            return;
        }

        if (!IsRemoteDevice(selectedDevice))
        {
            SetAccountNotice("Select another PC registered on this account.");
            NavigateTo(AppPage.Devices);
            return;
        }

        await RequestAccountSessionAsync(selectedDevice, viewOnly: viewOnly);
    }

    private void SelectAccountDeviceForDesktop(
        RemoteApiClient.DeviceResponse device,
        bool navigateToDashboard = false)
    {
        try
        {
            if (IsDisposed || accountApi is null)
            {
                return;
            }

            var current = FindAccountDevice(device.Id) ?? device;
            SelectDevice(current);
            if (navigateToDashboard && currentPage != AppPage.Dashboard)
            {
                NavigateTo(AppPage.Dashboard);
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private async Task InvokeRemotePowerActionAsync(bool restart)
    {
        var title = restart ? "Restart" : "Shut Down";
        if (remotePowerActionInProgress)
        {
            ShowRemotePowerMessage(
                title,
                "A restart or shut down request is already in progress.",
                MessageBoxIcon.Information);
            return;
        }

        remotePowerActionInProgress = true;
        try
        {
            await RunRemotePowerActionAsync(restart, title);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ReportAccountActionStatus($"{title} failed: {ex.Message}", error: true);
            ShowRemotePowerMessage(
                title,
                $"{title} failed: {ex.Message}",
                MessageBoxIcon.Warning);
        }
        finally
        {
            remotePowerActionInProgress = false;
        }
    }

    private async Task RunRemotePowerActionAsync(bool restart, string title)
    {
        var action = restart ? RemotePowerAction.Restart : RemotePowerAction.ShutDown;
        if (accountApi is null || accountIdentity is null)
        {
            ShowRemotePowerMessage(
                title,
                "Sign in to restart or shut down another PC.",
                MessageBoxIcon.Information);
            return;
        }
        if (selectedDevice is null)
        {
            ShowRemotePowerMessage(
                title,
                $"Select another PC registered on this account before choosing {title}.",
                MessageBoxIcon.Information);
            NavigateTo(AppPage.Devices);
            return;
        }

        var device = FindAccountDevice(selectedDevice.Id);
        if (device is null || IsCurrentDevice(device) || !IsRemoteDevice(device))
        {
            ShowRemotePowerMessage(
                title,
                $"{title} is only available for another PC registered on this account.",
                MessageBoxIcon.Information);
            return;
        }
        var deviceName = DisplayDeviceName(device.Name);
        if (!IsDeviceOnline(device))
        {
            ShowRemotePowerMessage(
                title,
                $"{deviceName} is offline. {title} needs the other PC online.",
                MessageBoxIcon.Information);
            return;
        }
        if (activeTransferSessionId is not null ||
            activeTransferCancellation is not null ||
            accountTransferForm is { IsDisposed: false })
        {
            ShowRemotePowerMessage(
                title,
                $"End the active File Transfer session before choosing {title}.",
                MessageBoxIcon.Information);
            return;
        }
        if (requestedAccountSessionId is not null)
        {
            ShowRemotePowerMessage(
                title,
                "A session is still connecting. Wait for it to finish before choosing Restart or Shut Down.",
                MessageBoxIcon.Information);
            return;
        }

        ScreenViewerForm? viewer = null;
        Form dialogOwner = this;
        if (activeControllerSessionId is not null)
        {
            if (accountViewer is not { IsDisposed: false } activeViewer ||
                activeControllerDeviceId != device.Id)
            {
                ShowRemotePowerMessage(
                    title,
                    $"End the active session before choosing {title} for {deviceName}.",
                    MessageBoxIcon.Information);
                return;
            }
            viewer = activeViewer;
            dialogOwner = activeViewer;
            if (!activeViewer.CanRequestPowerAction)
            {
                ReportAccountActionStatus(
                    "Full control is not active for this session.",
                    error: true);
                ShowRemotePowerMessage(
                    title,
                    "Full control is not active for this session. End the view-only session or reconnect with full control before choosing Restart or Shut Down.",
                    MessageBoxIcon.Warning,
                    owner: activeViewer);
                return;
            }
        }

        var confirmation = restart
            ? $"Restart {deviceName}?\n\nThis will restart the remote PC, close all open apps, and discard unsaved work.\n\nOnly continue if you have permission to restart this PC."
            : $"Shut down {deviceName}?\n\nThis will turn off the remote PC, close all open apps, and discard unsaved work.\n\nOnly continue if you have permission to shut down this PC.";
        var confirmOwner = dialogOwner is { IsDisposed: false, Visible: true } ? dialogOwner : this;
        var confirm = MessageBox.Show(
            confirmOwner,
            confirmation,
            title,
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (confirm != DialogResult.Yes)
        {
            ReportAccountActionStatus($"{title} cancelled.");
            return;
        }

        var startedForAction = viewer is null;
        var result = RemotePowerResult.Failure($"{title} was not sent.");
        try
        {
            if (viewer is null)
            {
                powerSessionStartError = null;
                ReportAccountActionStatus($"Starting a full-control session with {deviceName}...");
                await RequestAccountSessionAsync(device, hideViewer: true);
                if (accountViewer is not { IsDisposed: false } startedViewer ||
                    activeControllerDeviceId != device.Id ||
                    activeControllerSessionId is null)
                {
                    await AbandonPendingPowerSessionAsync(device.Id);
                    result = RemotePowerResult.Failure(powerSessionStartError is { Length: > 0 } startError
                        ? $"Could not start a full-control session with {deviceName}: {startError} {title} was not sent."
                        : $"Could not start a full-control session with {deviceName}. {title} was not sent.");
                }
                else
                {
                    viewer = startedViewer;
                    if (!await viewer.WaitForControlEnabledAsync(TimeSpan.FromSeconds(15)))
                    {
                        result = RemotePowerResult.Failure(
                            $"Full control was not granted for the session. {title} was not sent.");
                    }
                    else
                    {
                        ReportAccountActionStatus(restart
                            ? $"Sending restart request to {deviceName}..."
                            : $"Sending shut down request to {deviceName}...");
                        result = await viewer.RequestPowerActionAsync(
                            action,
                            TimeSpan.FromSeconds(15));
                    }
                }
            }
            else
            {
                ReportAccountActionStatus(restart
                    ? $"Sending restart request to {deviceName}..."
                    : $"Sending shut down request to {deviceName}...");
                result = await viewer.RequestPowerActionAsync(
                    action,
                    TimeSpan.FromSeconds(15));
            }
        }
        finally
        {
            if (startedForAction &&
                viewer is { IsDisposed: false } &&
                ReferenceEquals(accountViewer, viewer))
            {
                suppressViewerClosedNoticeSessionId = activeControllerSessionId;
                viewer.CloseWithoutPrompt();
            }
        }

        var resultOwner = viewer is { IsDisposed: false, Visible: true } ? viewer : null;
        ShowRemotePowerMessage(
            title,
            result.Message,
            result.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning,
            owner: resultOwner);
        ReportAccountActionStatus(result.Message, error: !result.Ok);
        UpdateDashboard();
    }

    private void ShowRemotePowerMessage(
        string title,
        string message,
        MessageBoxIcon icon,
        Form? owner = null)
    {
        if (IsDisposed || Disposing || accountClosing)
        {
            return;
        }
        var dialogOwner = owner is { IsDisposed: false, Visible: true } ? owner : this;
        MessageBox.Show(dialogOwner, message, title, MessageBoxButtons.OK, icon);
    }

    private async Task AbandonPendingPowerSessionAsync(Guid deviceId)
    {
        if (requestedAccountSessionId is not { } pendingId ||
            requestedAccountDeviceId != deviceId)
        {
            return;
        }
        requestedAccountSessionId = null;
        requestedAccountDeviceId = null;
        requestedAccountFullAccess = false;
        hiddenPowerSessions.Remove(pendingId);
        selfSessionModes.Remove(pendingId);
        await EndAccountControllerSessionAsync(pendingId);
    }

    private async Task OpenTerminalFromHomeAsync()
    {
        if (accountViewer is { IsDisposed: false } activeViewer)
        {
            activeViewer.BringToFront();
            if (!activeViewer.TryShowTerminalWindow(out var viewerError))
            {
                SetAccountNotice(viewerError, error: true);
                Form owner = activeViewer.Visible ? activeViewer : this;
                MessageBox.Show(
                    owner,
                    viewerError,
                    "Terminal",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            return;
        }

        if (accountApi is null || accountIdentity is null)
        {
            SetAccountNotice("Sign in to use Remote terminal with another device.");
            return;
        }

        if (selectedDevice is null)
        {
            SetAccountNotice("Select a remote device first for Terminal.");
            NavigateTo(AppPage.Devices);
            return;
        }

        var device = FindAccountDevice(selectedDevice.Id) ?? selectedDevice;
        if (IsCurrentDevice(device) || !IsRemoteDevice(device))
        {
            SetAccountNotice("Select another PC registered on this account for Terminal.");
            return;
        }

        if (requestedAccountSessionId is not null)
        {
            SetAccountNotice("A session is still connecting. Wait for it to finish before starting Terminal.");
            return;
        }

        if (activeControllerSessionId is not null)
        {
            SetAccountNotice("End the active view session before starting Terminal.");
            return;
        }

        if (activeTransferSessionId is not null || activeTransferCancellation is not null ||
            accountTransferForm is { IsDisposed: false })
        {
            SetAccountNotice("End the active File Transfer session before starting Terminal.");
            return;
        }

        if (!IsDeviceOnline(device))
        {
            SetAccountNotice($"{DisplayDeviceName(device.Name)} is offline. Terminal needs the other PC online.");
            return;
        }

        await RequestAccountSessionAsync(device);
        if (accountViewer is not { IsDisposed: false } startedViewer ||
            activeControllerSessionId is null ||
            activeControllerDeviceId != device.Id ||
            !activeControllerFullAccess)
        {
            return;
        }

        startedViewer.Show();
        startedViewer.Activate();
        if (await startedViewer.WaitForTerminalReadyAsync(TimeSpan.FromSeconds(15)))
        {
            if (!startedViewer.IsDisposed && !startedViewer.TryShowTerminalWindow(out var readyError))
            {
                SetAccountNotice(readyError, error: true);
            }
            return;
        }

        if (!startedViewer.IsDisposed && !accountClosing)
        {
            var message = "Remote terminal needs full control and an open data connection. Check the other PC and try again.";
            SetAccountNotice(message, error: true);
            MessageBox.Show(
                startedViewer,
                message,
                "Terminal",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private async Task OpenFileTransferFromHomeAsync()
    {
        if (accountViewer is { IsDisposed: false })
        {
            accountViewer.BringToFront();
            accountViewer.ShowTransferWindow();
            return;
        }

        if (hostNotices.FirstOrDefault(notice => !notice.IsDisposed) is { } hostNotice)
        {
            hostNotice.BringToFront();
            hostNotice.ShowFileTransfer();
            return;
        }

        if (accountTransferForm is { IsDisposed: false } activeTransfer)
        {
            activeTransfer.ShowWindow();
            return;
        }

        if (accountApi is null || accountIdentity is null)
        {
            SetAccountNotice("Sign in to transfer files with another device.");
            return;
        }

        if (selectedDevice is null)
        {
            SetAccountNotice("Select a remote device first for File Transfer.");
            NavigateTo(AppPage.Devices);
            return;
        }

        var device = FindAccountDevice(selectedDevice.Id) ?? selectedDevice;
        if (IsCurrentDevice(device) || !IsRemoteDevice(device))
        {
            SetAccountNotice("Select another PC registered on this account for File Transfer.");
            return;
        }

        if (requestedAccountSessionId is not null || activeControllerSessionId is not null)
        {
            SetAccountNotice("End the active view session before starting File Transfer.");
            return;
        }

        if (activeTransferSessionId is not null)
        {
            SetAccountNotice("A File Transfer session is already starting.");
            return;
        }

        if (!IsDeviceOnline(device))
        {
            SetAccountNotice($"{DisplayDeviceName(device.Name)} is offline. File Transfer needs the other PC online.");
            return;
        }

        await StartStandaloneFileTransferAsync(device);
    }

    private async Task StartStandaloneFileTransferAsync(RemoteApiClient.DeviceResponse device)
    {
        if (accountApi is null || accountIdentity is null)
        {
            return;
        }

        var api = accountApi;
        var identity = accountIdentity;
        var cancellation = new CancellationTokenSource();
        activeTransferCancellation = cancellation;
        var sessionId = Guid.Empty;
        FileTransferForm? transferForm = null;
        try
        {
            ReportAccountActionStatus($"Requesting file transfer with {DisplayDeviceName(device.Name)}...");
            var session = await api.RequestSessionAsync(
                device.Id,
                identity,
                requestFullAccess: false,
                cancellationToken: cancellation.Token,
                selfSession: false,
                transferOnly: true);
            sessionId = session.Id;
            if (session.Status != "Approved")
            {
                await AbortStandaloneTransferStartupAsync(sessionId, cancellation);
                ReportAccountActionStatus("The Host did not approve the file transfer session.", error: true);
                return;
            }

            activeTransferSessionId = session.Id;
            ReportAccountActionStatus("Preparing the file transfer channel...");
            FileTransferForm? form = null;
            SessionDataChannel? dataChannel = null;
            var attachError = "File transfer is unavailable.";
            var attached = await SessionDataBootstrap.AttachAsync(
                api,
                identity,
                DeviceKeyRole.Controller,
                session.Id,
                channel =>
                {
                    dataChannel = channel;
                    form = new FileTransferForm(
                        channel,
                        DisplayDeviceName(device.Name),
                        closeEndsSession: true);
                },
                message => attachError = message,
                cancellation.Token,
                preferDirect: true);
            if (attached is null || form is null || dataChannel is null)
            {
                form?.Dispose();
                dataChannel?.Dispose();
                await AbortStandaloneTransferStartupAsync(session.Id, cancellation, form);
                ReportAccountActionStatus(attachError, error: true);
                return;
            }

            var readyForm = form;
            var readyChannel = dataChannel;
            transferForm = readyForm;
            accountTransferForm = readyForm;
            accountTransferChannel = readyChannel;
            readyForm.FormClosed += async (_, _) =>
            {
                try
                {
                    cancellation.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
                if (ReferenceEquals(accountTransferForm, readyForm))
                {
                    accountTransferForm = null;
                }
                if (ReferenceEquals(accountTransferChannel, readyChannel))
                {
                    accountTransferChannel = null;
                }
                if (ReferenceEquals(activeTransferCancellation, cancellation))
                {
                    activeTransferCancellation = null;
                }
                readyChannel.Dispose();
                if (activeTransferSessionId == session.Id)
                {
                    activeTransferSessionId = null;
                }
                if (!accountClosing)
                {
                    await EndAccountControllerSessionAsync(session.Id);
                    ReportAccountActionStatus("File transfer session ended.");
                }
                cancellation.Dispose();
                UpdateDashboard();
            };
            _ = SessionLiveness.WatchAsync(
                api,
                session.Id,
                () => PostToUi(() =>
                {
                    if (!accountClosing && !readyForm.IsDisposed)
                    {
                        readyForm.Shutdown();
                    }
                }),
                cancellation.Token);
            readyForm.Show();
            readyForm.Activate();
            ReportAccountActionStatus("File Transfer session is ready.");
            UpdateDashboard();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            await AbortStandaloneTransferStartupAsync(sessionId, cancellation, transferForm);
            ReportAccountActionStatus("File Transfer was cancelled.", error: true);
        }
        catch (RemoteApiException ex)
        {
            await AbortStandaloneTransferStartupAsync(sessionId, cancellation, transferForm);
            ReportAccountActionStatus($"Could not start File Transfer: {ex.Message}", error: true);
        }
        catch (HttpRequestException ex)
        {
            await AbortStandaloneTransferStartupAsync(sessionId, cancellation, transferForm);
            ReportAccountActionStatus($"The server is unavailable for File Transfer: {ex.Message}", error: true);
        }
        catch (TaskCanceledException ex)
        {
            await AbortStandaloneTransferStartupAsync(sessionId, cancellation, transferForm);
            ReportAccountActionStatus($"The File Transfer request timed out: {ex.Message}", error: true);
        }
        catch (InvalidOperationException ex)
        {
            await AbortStandaloneTransferStartupAsync(sessionId, cancellation, transferForm);
            ReportAccountActionStatus($"File Transfer could not start: {ex.Message}", error: true);
        }
    }

    private async Task AbortStandaloneTransferStartupAsync(
        Guid sessionId,
        CancellationTokenSource cancellation,
        FileTransferForm? startupForm = null)
    {
        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        if (activeTransferSessionId == sessionId)
        {
            activeTransferSessionId = null;
        }
        if (ReferenceEquals(activeTransferCancellation, cancellation))
        {
            activeTransferCancellation = null;
        }
        if (startupForm is not null)
        {
            if (ReferenceEquals(accountTransferForm, startupForm))
            {
                accountTransferForm = null;
                accountTransferChannel?.Dispose();
                accountTransferChannel = null;
            }
            if (!startupForm.IsDisposed)
            {
                startupForm.Dispose();
            }
        }
        if (sessionId != Guid.Empty && !accountClosing)
        {
            await EndAccountControllerSessionAsync(sessionId);
        }
        cancellation.Dispose();
    }

    private void ShowAddDevicesHint()
    {
        MessageBox.Show(
            this,
            "Install NexaDesk on another PC, phone, or tablet and sign in with the same account. " +
            "Each PC appears once and can act as both host and controller.",
            "Add devices",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private void OpenSitePage(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo($"https://nexa-remote.cslink.web.id/{path}")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            SetAccountNotice($"Halaman tidak dapat dibuka: {ex.Message}", error: true);
        }
    }

    private Panel BuildDevicesPage()
    {
        var page = new Panel
        {
            BackColor = AppTheme.HomeCanvas,
            Dock = DockStyle.Fill,
            Padding = Padding.Empty,
        };

        deviceList = new FlowLayoutPanel
        {
            AutoScroll = true,
            BackColor = AppTheme.HomeCanvas,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            Margin = Padding.Empty,
            Padding = new Padding(0, 8, 0, 4),
            WrapContents = false,
        };
        deviceList.Resize += (_, _) => ResizeDeviceSections();
        page.Controls.Add(deviceList);

        devicesActionStatus = new Label
        {
            AutoSize = false,
            BackColor = AppTheme.HomeCanvas,
            Dock = DockStyle.Bottom,
            Font = AppTheme.Font(8.2f),
            ForeColor = AppTheme.HomeMuted,
            Height = 22,
            Padding = new Padding(2, 0, 0, 2),
            TextAlign = ContentAlignment.MiddleLeft,
            Visible = false,
        };
        page.Controls.Add(devicesActionStatus);

        devicesSummary = AppTheme.MutedLabel(string.Empty, 8.4f);
        devicesSummary.AutoSize = false;
        devicesSummary.BackColor = AppTheme.HomeCanvas;
        devicesSummary.Dock = DockStyle.Top;
        devicesSummary.Height = 22;
        devicesSummary.Padding = new Padding(2, 2, 0, 0);
        devicesSummary.Visible = false;
        page.Controls.Add(devicesSummary);

        devicesEmptyState = new Label
        {
            AutoSize = false,
            BackColor = AppTheme.HomeCanvas,
            Font = AppTheme.Font(9.3f),
            ForeColor = AppTheme.HomeMuted,
            Text = "No devices yet.\nSign in on another PC with the same account to add it here.",
            TextAlign = ContentAlignment.MiddleCenter,
        };
        page.Controls.Add(devicesEmptyState);
        devicesEmptyState.BringToFront();
        page.Resize += (_, _) =>
        {
            devicesEmptyState.Bounds = new Rectangle(
                0,
                44,
                page.ClientSize.Width,
                Math.Max(120, page.ClientSize.Height - 88));
        };

        return page;
    }

    private void ResizeDeviceSections()
    {
        var width = DeviceListWidth();
        foreach (Control control in deviceList.Controls)
        {
            control.Width = width;
        }
    }

    private int DeviceListWidth() =>
        Math.Max(
            320,
            deviceList.ClientSize.Width -
            (deviceList.VerticalScroll.Visible ? SystemInformation.VerticalScrollBarWidth : 0) -
            1);
    private Panel BuildTrustedPage()
    {
        var page = new Panel
        {
            BackColor = AppTheme.FavoriteCanvas,
            Dock = DockStyle.Fill
        };
        trustedBody = new Panel
        {
            BackColor = AppTheme.FavoriteCanvas,
            Dock = DockStyle.Fill
        };
        trustedSignedOut = new Panel
        {
            BackColor = AppTheme.FavoriteCanvas,
            Dock = DockStyle.Fill
        };
        var card = new RoundedPanel
        {
            BackColor = AppTheme.Surface,
            BorderColor = Color.FromArgb(230, 235, 241),
            CornerRadius = 10,
            Padding = Padding.Empty,
            Size = new Size(460, 214),
        };
        var icon = new RoundedPanel
        {
            BackColor = Color.FromArgb(234, 244, 254),
            BorderThickness = 0,
            CornerRadius = 10,
            Location = new Point(30, 26),
            Padding = Padding.Empty,
            Size = new Size(46, 46),
        };
        icon.Controls.Add(new Label
        {
            BackColor = Color.Transparent,
            Dock = DockStyle.Fill,
            Font = AppTheme.IconFont(18f),
            ForeColor = Color.FromArgb(59, 130, 246),
            Text = "\uE7F4",
            TextAlign = ContentAlignment.MiddleCenter,
        });
        card.Controls.Add(icon);
        var title = AppTheme.Label("Sign in to save remote devices", 13.5f, AppTheme.HomeText, FontStyle.Bold);
        title.Location = new Point(30, 86);
        card.Controls.Add(title);
        var description = AppTheme.MutedLabel("Save devices for quicker Remote Support.", 9.5f);
        description.Location = new Point(31, 114);
        card.Controls.Add(description);
        var signIn = new FlatButton
        {
            CornerRadius = 6,
            Font = AppTheme.Font(9.6f),
            Location = new Point(30, 148),
            Size = new Size(126, 36),
            Style = FlatButtonStyle.Primary,
            Text = "Sign In",
        };
        signIn.Click += async (_, _) => await OpenEmailCodeLoginAsync();
        card.Controls.Add(signIn);
        trustedSignedOut.Controls.Add(card);
        trustedSignedOut.Resize += (_, _) => card.Location = new Point(
            Math.Max(0, (trustedSignedOut.ClientSize.Width - card.Width) / 2),
            Math.Max(0, (trustedSignedOut.ClientSize.Height - card.Height) / 2 - 20));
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
        updateTitle = AppTheme.Label("Memperbarui NexaDesk", 14f, AppTheme.Text, FontStyle.Bold);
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
        var note = AppTheme.MutedLabel("Installer diverifikasi dengan SHA-256 sebelum dibuka. Pemasangan tetap meminta konfirmasi Windows.", 8.1f);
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
        overlay.Resize += (_, _) => card.Location = new Point(Math.Max(0, (overlay.ClientSize.Width - card.Width) / 2), Math.Max(0, (overlay.ClientSize.Height - card.Height) / 2));
        return overlay;
    }
    private void EnsureSupportView()
    {
        if (supportView is null)
        {
            supportView = new RemoteSupportView(
                accountApi,
                accountDevice,
                accountIdentity,
                SavePreferences)
            {
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
            };
            supportView.LoginRequested += HandleSupportLoginRequested;
            supportView.AccountDeviceConnectRequested += HandleSupportAccountDeviceRequested;
            supportPage.Controls.Add(supportView);
            supportView.UpdateAccountDevices(accountDevices);
            return;
        }

        supportView.UpdateAccount(accountApi, accountDevice, accountIdentity);
        supportView.UpdateAccountDevices(accountDevices);
    }

    private void HandleSupportAccountDeviceRequested(
        object? sender,
        RemoteApiClient.DeviceResponse device)
    {
        if (IsDisposed || accountApi is null || accountIdentity is null)
        {
            return;
        }

        var current = FindAccountDevice(device.Id) ?? device;
        SelectAccountDeviceForDesktop(current);
    }
    private async void HandleSupportLoginRequested(object? sender, RemoteSupportLoginReason reason)
    {
        if (accountRequestInProgress)
        {
            supportView?.CancelPendingAction();
            return;
        }

        await OpenOtherLoginMethodsAsync(returnToSupport: true);
        if (accountApi is null)
        {
            supportView?.CancelPendingAction();
        }
    }
    private void EnsureSettingsView()
    {
        if (settingsView is not null)
        {
            settingsView.RefreshFromPreferences(preferences);
            return;
        }
        settingsView = new SettingsView(preferences, SavePreferences)
        {
            Dock = DockStyle.Fill
        };
        settingsPage.Controls.Add(settingsView);
    }
    private void EnsureTrustedView()
    {
        if (accountApi is null || accountIdentity is null)
        {
            ResetTrustedView();
            trustedBody.Visible = false;
            trustedSignedOut.Visible = true;
            return;
        }
        trustedSignedOut.Visible = false;
        trustedBody.Visible = true;
        if (trustedView is null)
        {
            trustedView = new FavoriteDeviceView(
                preferences,
                SavePreferences,
                ConnectFavoriteDevice)
            {
                Dock = DockStyle.Fill
            };
            trustedBody.Controls.Add(trustedView);
        }
        else
        {
            trustedView.RefreshFavorites();
        }
    }

    private async void ConnectFavoriteDevice(FavoriteDevice favorite)
    {
        try
        {
            NavigateTo(AppPage.Support);
            if (supportView is not null)
            {
                await supportView.ConnectToFavoriteAsync(
                    favorite.DeviceId,
                    favorite.VerificationCode);
            }
        }
        catch (Exception ex) when (
            ex is ObjectDisposedException or InvalidOperationException)
        {
            MessageBox.Show(
                this,
                $"Could not start the remote session.\n\n{ex.Message}",
                "Favorite Device",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void ResetTrustedView()
    {
        if (trustedView is not null)
        {
            trustedBody.Controls.Remove(trustedView);
            trustedView.Dispose();
            trustedView = null;
        }
    }
    private void NavigateTo(AppPage page)
    {
        currentPage = page;
        if (headerPanel is not null)
        {
            var headerMargin = page == AppPage.Settings
                ? new Padding(0, 3, 3, 3)
                : new Padding(3);
            if (headerPanel.Margin != headerMargin)
            {
                headerPanel.Margin = headerMargin;
            }
        }
        var targetPadding = page == AppPage.Settings
            ? new Padding(37, 0, 0, 16)
            : new Padding(37, 0, 37, 16);
        if (mainArea is not null && mainArea.Padding != targetPadding)
        {
            mainArea.Padding = targetPadding;
        }

        var canvas = page switch
        {
            AppPage.Settings => SettingsView.SettingsCanvas,
            AppPage.Trusted => AppTheme.FavoriteCanvas,
            _ => AppTheme.HomeCanvas,
        };
        if (mainArea is not null)
        {
            mainArea.BackColor = canvas;
        }
        if (headerPanel is not null)
        {
            headerPanel.BackColor = canvas;
        }
        if (pageHost is not null)
        {
            pageHost.BackColor = canvas;
        }
        if (settingsPage is not null)
        {
            settingsPage.BackColor = canvas;
        }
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
        getStartedPage.Visible = page == AppPage.GetStarted;
        dashboardPage.Visible = page == AppPage.Dashboard;
        devicesPage.Visible = page == AppPage.Devices;
        supportPage.Visible = page == AppPage.Support;
        trustedPage.Visible = page == AppPage.Trusted;
        if (settingsPage is not null)
        {
            settingsPage.Visible = page == AppPage.Settings;
        }
        getStartedNav.Selected = page == AppPage.GetStarted;
        devicesNav.Selected = page == AppPage.Devices;
        startSessionNav.Selected = page == AppPage.Support;
        trustedNav.Selected = page == AppPage.Trusted;
        foreach (var row in sidebarDeviceRowsById)
        {
            row.Value.Selected = selectedDevice?.Id == row.Key;
        }
        var (title, subtitle) = page switch
        {
            AppPage.GetStarted => ("Get Started", "Sign in to access all your devices."),
            AppPage.Devices => ("All Devices", "One entry per PC, ready for host and controller use."),
            AppPage.Support => ("Remote Support", "Share your screen with a temporary code; the host stays in control."),
            AppPage.Trusted => ("Favorite Device", "Devices you can start sessions with quickly."),
            AppPage.Settings => ("Settings", "App preferences, security, and updates."),
            _ => (DisplayDeviceName(selectedDevice?.Name ?? Environment.MachineName), "Remote Access overview."),
        };
        pageTitle.Font = page == AppPage.Settings ? settingsPageTitleFont : pageTitleFont;
        pageTitle.Text = title;
        pageSubtitle.Text = subtitle;
        pageSubtitle.Visible = false;
        connectionPill.Visible = page == AppPage.Dashboard;
        pageMenuButton.Visible = page == AppPage.Dashboard;
        devicesAddButton.Visible = page == AppPage.Devices;
        favoriteAddButton.Visible = page == AppPage.Trusted && accountApi is not null;
        updatePill.Visible = false;
        UpdateConnectionState();
        if (page == AppPage.Dashboard)
        {
            UpdateDashboard();
        }
        else if (page == AppPage.Devices)
        {
            UpdateDevicesSummary();
            if (accountApi is not null && !accountSessionPolling)
            {
                _ = RefreshDevicesAsync();
            }
        }
    }
    private void RebuildAccountActions()
    {
        accountPanel.Height = 106;
        UpdateGoogleButtons();
        UpdateDashboard();
    }
    private void UpdateGoogleButtons()
    {
        if (getStartedGoogleButton is not null)
        {
            getStartedGoogleButton.Enabled = !accountRequestInProgress;
            getStartedGoogleButton.Text = "Google";
        }
        if (getStartedEmailButton is not null)
        {
            getStartedEmailButton.Enabled = !accountRequestInProgress;
        }
    }
    private void UpdateDashboard()
    {
        var signedIn = accountApi is not null;
        accountAvatar.Initials = signedIn ? InitialsFor(accountEmail) : string.Empty;
        accountStatus.Text = signedIn ? accountEmail ?? "Account" : "Log In";
        accountDetail.Text = signedIn ? "Open source" : "Start Remote Access";
        accountDetail.ForeColor = AppTheme.HomeMuted;
        ApplyRemoteAccessVisibility();
        UpdateConnectionState();
    }
    private void UpdateConnectionState()
    {
        if (accountApi is null)
        {
            connectionPill.Text = "Not signed in";
            connectionPill.Width = 88;
            connectionPill.PillColor = Color.FromArgb(243, 244, 246);
            connectionPill.TextColor = AppTheme.HomeMuted;
            connectionPill.DotColor = Color.FromArgb(156, 163, 175);
            connectionPill.BorderColor = Color.Transparent;
            connectionPill.ShowDot = false;
            return;
        }

        var isFavorite = selectedDevice is not null && favoritesById.ContainsKey(selectedDevice.Id);
        var current = selectedDevice is null || IsCurrentDevice(selectedDevice);
        var online = current || isFavorite || IsDeviceOnline(selectedDevice!);
        connectionPill.Text = online ? "Ready" : "Offline";
        connectionPill.Width = online ? 64 : 68;
        connectionPill.PillColor = online ? Color.FromArgb(23, 26, 31) : Color.FromArgb(75, 85, 99);
        connectionPill.TextColor = Color.White;
        connectionPill.DotColor = online ? Color.FromArgb(34, 197, 94) : Color.FromArgb(209, 213, 219);
        connectionPill.BorderColor = Color.Transparent;
        connectionPill.ShowDot = true;
    }
    private void UpdateDevicesSummary()
    {
        devicesSummary.Visible = false;
        if (accountApi is null)
        {
            devicesSummary.Text = "Sign in to load the devices on your account.";
            return;
        }

        var count = accountDevices.Count + favoritesById.Count;
        devicesSummary.Text = count == 0
            ? "No other devices registered on this account yet."
            : $"{count} device{(count == 1 ? string.Empty : "s")} · same-account PCs and saved favorites.";
    }
    private async Task InitializeAsync()
    {
        await RestoreAccountSessionAsync();
        await LoadGoogleConfigurationAsync();
        await LoadGitHubConfigurationAsync();
        if (preferences.AutomaticUpdateChecks)
        {
            await CheckForUpdatesAsync(automatic: true);
        }
    }
    private async Task LoadGoogleConfigurationAsync()
    {
        googleConfigLoadFailed = false;
        googleConfigLoadError = null;
        try
        {
            using var client = new RemoteApiClient();
            var config = await client.GetGoogleOAuthConfigAsync();
            googleClientId = config.Enabled ? config.ClientId : null;
        }
        catch (RemoteApiException ex)
        {
            googleClientId = null;
            googleConfigLoadFailed = true;
            googleConfigLoadError = ex.Message;
        }
        catch (HttpRequestException ex)
        {
            googleClientId = null;
            googleConfigLoadFailed = true;
            googleConfigLoadError = ex.Message;
        }
        catch (TaskCanceledException)
        {
            googleClientId = null;
            googleConfigLoadFailed = true;
            googleConfigLoadError = "Permintaan ke server melewati batas waktu.";
        }
        catch (JsonException)
        {
            googleClientId = null;
            googleConfigLoadFailed = true;
            googleConfigLoadError = "Respons konfigurasi server tidak valid.";
        }
        UpdateGoogleButtons();
    }
    private async Task LoadGitHubConfigurationAsync()
    {
        githubConfigLoadFailed = false;
        githubConfigLoadError = null;
        try
        {
            using var client = new RemoteApiClient();
            var config = await client.GetGitHubOAuthConfigAsync();
            githubClientId = config.Enabled ? config.ClientId : null;
        }
        catch (RemoteApiException ex)
        {
            githubClientId = null;
            githubConfigLoadFailed = true;
            githubConfigLoadError = ex.Message;
        }
        catch (HttpRequestException ex)
        {
            githubClientId = null;
            githubConfigLoadFailed = true;
            githubConfigLoadError = ex.Message;
        }
        catch (TaskCanceledException)
        {
            githubClientId = null;
            githubConfigLoadFailed = true;
            githubConfigLoadError = "Permintaan ke server melewati batas waktu.";
        }
        catch (JsonException)
        {
            githubClientId = null;
            githubConfigLoadFailed = true;
            githubConfigLoadError = "Respons konfigurasi server tidak valid.";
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
        UpdateGoogleButtons();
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
            MessageBox.Show(this, ex.Message, "Akun NexaDesk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (HttpRequestException ex)
        {
            SetAccountNotice("Server tidak tersedia.", error: true);
            MessageBox.Show(this, $"Tidak dapat terhubung ke server.\n{ex.Message}", "Akun NexaDesk", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (TaskCanceledException ex)
        {
            SetAccountNotice("Waktu koneksi habis.", error: true);
            MessageBox.Show(this, $"Permintaan ke server melewati batas waktu.\n{ex.Message}", "Akun NexaDesk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (CryptographicException ex)
        {
            SetAccountNotice("Identitas perangkat tidak tersedia.", error: true);
            MessageBox.Show(this, $"Tidak dapat membuka identitas perangkat.\n{ex.Message}", "Akun NexaDesk", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (PlatformNotSupportedException ex)
        {
            SetAccountNotice("Windows diperlukan.", error: true);
            MessageBox.Show(this, ex.Message, "Akun NexaDesk", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            newApi?.Dispose();
            accountRequestInProgress = false;
            UpdateGoogleButtons();
            UpdateDashboard();
        }
    }
    private async Task OpenEmailCodeLoginAsync(bool returnToSupport = false)
    {
        if (accountRequestInProgress)
        {
            return;
        }

        using var dialog = new EmailCodeLoginDialog();
        var dialogResult = dialog.ShowDialog(this);
        if (dialogResult == DialogResult.Retry)
        {
            await OpenOtherLoginMethodsAsync(returnToSupport);
            return;
        }

        if (dialogResult != DialogResult.OK)
        {
            return;
        }

        var newApi = dialog.AuthenticatedApi;
        if (newApi is null)
        {
            return;
        }

        accountRequestInProgress = true;
        UpdateGoogleButtons();
        accountDetail.Text = "Menghubungkan ke server…";
        try
        {
            await CompleteAccountLoginAsync(newApi, dialog.SignedInEmail, returnToSupport);
            newApi = null;
        }
        catch (RemoteApiException ex)
        {
            SetAccountNotice($"Akun belum terhubung: {ex.Message}", error: true);
            MessageBox.Show(this, ex.Message, "Akun NexaDesk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (HttpRequestException ex)
        {
            SetAccountNotice("Server tidak tersedia.", error: true);
            MessageBox.Show(this, $"Tidak dapat terhubung ke server.\n{ex.Message}", "Akun NexaDesk", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (TaskCanceledException ex)
        {
            SetAccountNotice("Waktu koneksi habis.", error: true);
            MessageBox.Show(this, $"Permintaan ke server melewati batas waktu.\n{ex.Message}", "Akun NexaDesk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (CryptographicException ex)
        {
            SetAccountNotice("Identitas perangkat tidak tersedia.", error: true);
            MessageBox.Show(this, $"Tidak dapat membuka identitas perangkat.\n{ex.Message}", "Akun NexaDesk", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (PlatformNotSupportedException ex)
        {
            SetAccountNotice("Windows diperlukan.", error: true);
            MessageBox.Show(this, ex.Message, "Akun NexaDesk", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            newApi?.Dispose();
            accountRequestInProgress = false;
            UpdateGoogleButtons();
            UpdateDashboard();
        }
    }
    private async Task OpenOtherLoginMethodsAsync(bool returnToSupport = false)
    {
        if (accountRequestInProgress)
        {
            return;
        }

        OtherLoginChoice choice;
        bool shareAnonymousUsage;
        using (var dialog = new OtherLoginMethodsDialog(
            preferences.ShareAnonymousUsage))
        {
            var result = dialog.ShowDialog(this);
            choice = dialog.Choice;
            shareAnonymousUsage = dialog.ShareAnonymousUsage;
        }

        if (shareAnonymousUsage != preferences.ShareAnonymousUsage)
        {
            if (getStartedConsent is not null)
            {
                getStartedConsent.Checked = shareAnonymousUsage;
            }
            else
            {
                preferences.ShareAnonymousUsage = shareAnonymousUsage;
                var error = SavePreferences(preferences);
                if (error is not null)
                {
                    SetAccountNotice(error, error: true);
                }
            }
        }

        switch (choice)
        {
            case OtherLoginChoice.Google:
                await SignInWithGoogleAsync(returnToSupport);
                break;
            case OtherLoginChoice.Email:
                await OpenEmailCodeLoginAsync(returnToSupport);
                break;
            case OtherLoginChoice.GitHub:
                await SignInWithGitHubAsync(returnToSupport);
                break;
        }
    }
    private async Task SignInWithGitHubAsync(bool returnToSupport = false)
    {
        if (accountRequestInProgress)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(githubClientId))
        {
            await LoadGitHubConfigurationAsync();
        }
        if (string.IsNullOrWhiteSpace(githubClientId))
        {
            var detail = githubConfigLoadFailed
                ? (string.IsNullOrWhiteSpace(githubConfigLoadError)
                    ? "Periksa koneksi internet lalu coba lagi."
                    : githubConfigLoadError)
                : "Buat GitHub OAuth App dengan callback URL http://127.0.0.1/ lalu atur " +
                  "NEXA_REMOTE_GITHUB_CLIENT_ID dan NEXA_REMOTE_GITHUB_CLIENT_SECRET.";
            MessageBox.Show(
                this,
                (githubConfigLoadFailed
                    ? "Tidak dapat memuat konfigurasi login GitHub dari server.\n\n"
                    : "Login GitHub belum dikonfigurasi pada server.\n\n") + detail,
                "Login GitHub",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        accountRequestInProgress = true;
        UpdateGoogleButtons();
        accountDetail.Text = "Membuka GitHub di browser…";
        RemoteApiClient? newApi = null;
        try
        {
            newApi = new RemoteApiClient();
            var email = await GitHubOAuthClient.SignInAsync(githubClientId, newApi);
            await CompleteAccountLoginAsync(newApi, email, returnToSupport);
            newApi = null;
        }
        catch (RemoteApiException ex)
        {
            SetAccountNotice($"Login GitHub gagal: {ex.Message}", error: true);
            MessageBox.Show(this, ex.Message, "Login GitHub", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (HttpRequestException ex)
        {
            SetAccountNotice("Server GitHub tidak tersedia.", error: true);
            MessageBox.Show(this, ex.Message, "Login GitHub", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (TaskCanceledException ex)
        {
            SetAccountNotice("Login GitHub melewati batas waktu.", error: true);
            MessageBox.Show(this, ex.Message, "Login GitHub", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (TimeoutException ex)
        {
            SetAccountNotice("Login GitHub melewati batas waktu.", error: true);
            MessageBox.Show(this, ex.Message, "Login GitHub", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (InvalidOperationException ex)
        {
            SetAccountNotice("Login GitHub dibatalkan.", error: true);
            MessageBox.Show(this, ex.Message, "Login GitHub", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (CryptographicException ex)
        {
            SetAccountNotice("Identitas perangkat tidak tersedia.", error: true);
            MessageBox.Show(this, ex.Message, "Login GitHub", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (PlatformNotSupportedException ex)
        {
            SetAccountNotice("Windows diperlukan.", error: true);
            MessageBox.Show(this, ex.Message, "Login GitHub", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            newApi?.Dispose();
            accountRequestInProgress = false;
            UpdateGoogleButtons();
            UpdateDashboard();
        }
    }
    private async Task SignInWithGoogleAsync(bool returnToSupport = false)
    {
        if (accountRequestInProgress)
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(googleClientId))
        {
            await LoadGoogleConfigurationAsync();
        }
        if (string.IsNullOrWhiteSpace(googleClientId))
        {
            var detail = googleConfigLoadFailed
                ? (string.IsNullOrWhiteSpace(googleConfigLoadError)
                    ? "Periksa koneksi internet lalu coba lagi."
                    : googleConfigLoadError)
                : "Atur NEXA_REMOTE_GOOGLE_CLIENT_ID dan NEXA_REMOTE_GOOGLE_CLIENT_SECRET, " +
                  "lalu daftarkan callback http://127.0.0.1/ pada Google Cloud Console.";
            MessageBox.Show(
                this,
                (googleConfigLoadFailed
                    ? "Tidak dapat memuat konfigurasi login Google dari server.\n\n"
                    : "Login Google belum dikonfigurasi pada server.\n\n") + detail,
                "Login Google",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }
        accountRequestInProgress = true;
        UpdateGoogleButtons();
        accountDetail.Text = "Membuka Google di browser…";
        RemoteApiClient? newApi = null;
        try
        {
            newApi = new RemoteApiClient();
            var idToken = await GoogleOAuthClient.SignInAsync(googleClientId, newApi);
            var email = await newApi.LoginWithGoogleAsync(idToken);
            await CompleteAccountLoginAsync(newApi, email, returnToSupport);
            newApi = null;
        }
        catch (RemoteApiException ex)
        {
            SetAccountNotice($"Login Google gagal: {ex.Message}", error: true);
            MessageBox.Show(this, ex.Message, "Login Google", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (HttpRequestException ex)
        {
            SetAccountNotice("Server Google tidak tersedia.", error: true);
            MessageBox.Show(this, ex.Message, "Login Google", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (TaskCanceledException ex)
        {
            SetAccountNotice("Login Google melewati batas waktu.", error: true);
            MessageBox.Show(this, ex.Message, "Login Google", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (TimeoutException ex)
        {
            SetAccountNotice("Login Google melewati batas waktu.", error: true);
            MessageBox.Show(this, ex.Message, "Login Google", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (InvalidOperationException ex)
        {
            SetAccountNotice("Login Google dibatalkan.", error: true);
            MessageBox.Show(this, ex.Message, "Login Google", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (CryptographicException ex)
        {
            SetAccountNotice("Identitas perangkat tidak tersedia.", error: true);
            MessageBox.Show(this, ex.Message, "Login Google", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (PlatformNotSupportedException ex)
        {
            SetAccountNotice("Windows diperlukan.", error: true);
            MessageBox.Show(this, ex.Message, "Login Google", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            newApi?.Dispose();
            accountRequestInProgress = false;
            UpdateGoogleButtons();
            UpdateDashboard();
        }
    }
    private async Task CompleteAccountLoginAsync(
        RemoteApiClient newApi,
        string email,
        bool returnToSupport = false)
    {
        var identity = DeviceIdentity.LoadOrCreate(DeviceKeyRole.Host);
        var device = await newApi.RegisterDeviceAsync(Environment.MachineName, DeviceKeyRole.Host, identity);
        var devices = await newApi.GetDevicesAsync(identity);
        var previousApi = accountApi;
        accountApi = newApi;
        accountEmail = email;
        accountIdentity = identity;
        accountDevice = device;
        accountSessionRefreshRetryAfter = default;
        previousApi?.Dispose();
        ResetTrustedView();
        DisplayDevices(devices);
        RebuildAccountActions();
        accountSessionTimer.Start();
        if (returnToSupport)
        {
            NavigateTo(AppPage.Support);
            if (supportView is not null)
            {
                await supportView.ResumeAfterSignInAsync();
            }
        }
        else
        {
            NavigateTo(AppPage.Dashboard);
        }
        SetAccountNotice($"{accountDevices.Count + favoritesById.Count} device{(accountDevices.Count + favoritesById.Count == 1 ? string.Empty : "s")} loaded. Remote sessions keep running when the window is closed.");
        SaveAccountSession();
    }
    private void SaveAccountSession()
    {
        if (accountApi?.RefreshToken is not
            {
                Length: > 0
            }
        refreshToken || string.IsNullOrWhiteSpace(accountEmail))
        {
            return;
        }
        try
        {
            AccountSessionStore.Save(accountEmail, refreshToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or NotSupportedException)
        {
            SetAccountNotice($"Login berhasil, tetapi sesi tidak dapat disimpan: {ex.Message}", error: true);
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
            if (restoredApi.RefreshToken is
                {
                    Length: > 0
                }
            rotatedToken)
            {
                try
                {
                    AccountSessionStore.Save(stored.Email, rotatedToken);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
            await CompleteAccountLoginAsync(restoredApi, stored.Email);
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
            SetAccountNotice("Tidak dapat memulihkan sesi karena server tidak tersedia. Sesi tersimpan dipertahankan.", error: true);
        }
        catch (TaskCanceledException)
        {
            SetAccountNotice("Pemulihan sesi melewati batas waktu. Sesi tersimpan dipertahankan.", error: true);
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
        if (accountApi is null || accountSessionRefreshRunning || accountApi.AccessTokenExpiresAt - DateTimeOffset.UtcNow > TimeSpan.FromMinutes(5) || DateTimeOffset.UtcNow < accountSessionRefreshRetryAfter || accountApi.RefreshToken is not
            {
                Length: > 0
            }
        refreshToken)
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
            SetAccountNotice("Sesi login tidak dapat diperbarui karena server tidak tersedia. Mencoba lagi…", error: true);
        }
        catch (TaskCanceledException)
        {
            accountSessionRefreshRetryAfter = DateTimeOffset.UtcNow.AddSeconds(30);
            SetAccountNotice("Pembaruan sesi login melewati batas waktu. Mencoba lagi…", error: true);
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
        if (requestedAccountSessionId is not null || activeControllerSessionId is not null ||
            activeTransferSessionId is not null || accountTransferForm is { IsDisposed: false } ||
            activeTransferCancellation is not null || accountShareCancellations.Count > 0)
        {
            SetAccountNotice("Sesi login berakhir. Akhiri sesi remote yang aktif lalu masuk lagi.", error: true);
            return;
        }
        await ChangeAccountAsync();
        SetAccountNotice("Sesi login berakhir. Silakan masuk lagi.", error: true);
    }
    private Task ChangeAccountAsync()
    {
        if (requestedAccountSessionId is not null || activeControllerSessionId is not null ||
            activeTransferSessionId is not null || accountTransferForm is { IsDisposed: false } ||
            activeTransferCancellation is not null || accountShareCancellations.Count > 0)
        {
            MessageBox.Show(this, "Akhiri sesi remote yang sedang berlangsung sebelum keluar atau mengganti akun.", "Sesi masih aktif", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return Task.CompletedTask;
        }
        accountSessionTimer.Stop();
        AccountSessionStore.Clear();
        accountSessionRefreshRetryAfter = default;
        supportView?.CancelPendingAction();
        supportView?.UpdateAccount(null, null, null);
        accountApi?.Dispose();
        accountApi = null;
        accountEmail = null;
        accountIdentity = null;
        accountDevice = null;
        selectedDevice = null;
        ResetTrustedView();
        DisplayDevices([]);
        RebuildAccountActions();
        NavigateTo(AppPage.GetStarted);
        return Task.CompletedTask;
    }
    private async Task RefreshDevicesAsync()
    {
        if (accountApi is null)
        {
            MessageBox.Show(this, "Masuk ke akun terlebih dahulu untuk melihat perangkat.", "Perangkat Saya", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        devicesSummary.Text = "Memuat perangkat…";
        devicesSummary.Visible = true;
        try
        {
            var devices = accountIdentity is null
                ? await accountApi.GetDevicesAsync()
                : await accountApi.GetDevicesAsync(accountIdentity);
            DisplayDevices(devices);
        }
        catch (RemoteApiException ex)
        {
            devicesSummary.Text = $"Tidak dapat memuat perangkat: {ex.Message}";
            devicesSummary.Visible = true;
        }
        catch (HttpRequestException ex)
        {
            devicesSummary.Text = $"Server tidak tersedia: {ex.Message}";
            devicesSummary.Visible = true;
        }
        catch (TaskCanceledException ex)
        {
            devicesSummary.Text = $"Waktu permintaan habis: {ex.Message}";
            devicesSummary.Visible = true;
        }
    }
    private void DisplayDevices(IReadOnlyList<RemoteApiClient.DeviceResponse> devices)
    {
        var visibleDevices = devices
            .Where(device => !IsLegacyControllerDevice(device) && !IsCurrentDevice(device))
            .OrderBy(device => DisplayDeviceName(device.Name), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var knownSupportIds = visibleDevices.Select(device => device.SupportId).ToHashSet();
        var favoriteDevices = preferences.FavoriteDevices
            .Where(favorite => favorite.NormalizedDeviceId.Length == 9)
            .Where(favorite => !knownSupportIds.Contains(FavoriteSupportId(favorite)))
            .GroupBy(favorite => favorite.NormalizedDeviceId, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(favorite => favorite.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(favorite => new KeyValuePair<FavoriteDevice, RemoteApiClient.DeviceResponse>(
                favorite,
                new RemoteApiClient.DeviceResponse(
                    FavoriteDeviceRowId(favorite),
                    favorite.DisplayName,
                    string.Empty,
                    FavoriteSupportId(favorite),
                    DateTimeOffset.MinValue)))
            .ToArray();

        accountDevices.Clear();
        accountDevices.AddRange(visibleDevices);
        supportView?.UpdateAccountDevices(accountDevices);
        favoritesById.Clear();
        deviceRowsById.Clear();
        deviceList.SuspendLayout();
        deviceList.Controls.Clear();
        ResizeDeviceSections();
        var width = DeviceListWidth();
        if (visibleDevices.Length > 0)
        {
            var section = new DeviceSection("PC", visibleDevices.Length)
            {
                Width = width,
            };
            deviceList.Controls.Add(section);
            foreach (var device in visibleDevices)
            {
                var row = new DeviceRow(
                    device,
                    DisplayDeviceName(device.Name),
                    isCurrent: false,
                    IsDeviceOnline(device))
                {
                    Width = width,
                };
                row.RowClicked += (_, _) =>
                {
                    SelectAccountDeviceForDesktop(FindAccountDevice(device.Id) ?? device);
                };
                row.InfoClicked += (_, _) =>
                {
                    var current = FindAccountDevice(device.Id) ?? device;
                    SelectDevice(current);
                    ShowDeviceInfoMenu(current);
                };
                deviceRowsById[device.Id] = row;
                section.AddDevice(row);
            }
        }
        if (favoriteDevices.Length > 0)
        {
            var section = new DeviceSection("Favorite devices", favoriteDevices.Length)
            {
                Width = width,
            };
            deviceList.Controls.Add(section);
            foreach (var entry in favoriteDevices)
            {
                var favorite = entry.Key;
                var device = entry.Value;
                favoritesById[device.Id] = favorite;
                var row = new DeviceRow(
                    device,
                    favorite.DisplayName,
                    isCurrent: false,
                    online: false)
                {
                    Width = width,
                };
                row.RowClicked += (_, _) =>
                {
                    SelectDevice(device);
                    NavigateTo(AppPage.Dashboard);
                };
                row.InfoClicked += (_, _) =>
                {
                    SelectDevice(device);
                    ShowFavoriteDeviceInfoMenu(favorite);
                };
                deviceRowsById[device.Id] = row;
                section.AddDevice(row);
            }
        }
        deviceList.ResumeLayout();
        RefreshSidebarDevices();
        devicesEmptyState.Text = accountApi is null
            ? "Not signed in.\nSign in to see the devices on your account."
            : "No other devices yet.\nInstall NexaDesk on another PC and sign in with the same account, or save a Favorite Device.";
        devicesEmptyState.Visible = visibleDevices.Length == 0 && favoriteDevices.Length == 0;
        var allRows = visibleDevices
            .Concat(favoriteDevices.Select(entry => entry.Value))
            .ToArray();
        var keep = selectedDevice is not null
            ? allRows.FirstOrDefault(device => device.Id == selectedDevice.Id)
            : null;
        if (keep is not null)
        {
            SelectDevice(keep);
        }
        else if (allRows.Length > 0)
        {
            SelectDevice(allRows[0]);
        }
        else
        {
            selectedDevice = null;
            SetDeviceActionStatus(accountApi is null
                ? "Sign in so other devices can be discovered."
                : "Install NexaDesk on another PC with the same account, or save a Favorite Device.");
        }
        UpdateDevicesSummary();
        UpdateDashboard();
        nextDevicePresenceRefresh = DateTimeOffset.UtcNow + DevicePresenceRefreshInterval;
    }
    private RemoteApiClient.DeviceResponse? FindAccountDevice(Guid id)
    {
        foreach (var device in accountDevices)
        {
            if (device.Id == id)
            {
                return device;
            }
        }

        return null;
    }
    private static long FavoriteSupportId(FavoriteDevice favorite) =>
        long.TryParse(favorite.NormalizedDeviceId, out var supportId) ? supportId : 0;
    private static Guid FavoriteDeviceRowId(FavoriteDevice favorite)
    {
        var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            $"nexadesk-favorite:{favorite.NormalizedDeviceId}"));
        return new Guid(hash.AsSpan(0, 16));
    }
    private void RefreshSidebarDevices()
    {
        foreach (var existing in sidebarDeviceRows)
        {
            navFlow.Controls.Remove(existing);
            existing.Dispose();
        }

        sidebarDeviceRows.Clear();
        sidebarDeviceRowsById.Clear();
        var devicesIndex = navFlow.Controls.GetChildIndex(devicesNav);
        var insertIndex = devicesIndex >= 0 ? devicesIndex : navFlow.Controls.Count;
        var ordered = accountDevices
            .OrderBy(device => DisplayDeviceName(device.Name), StringComparer.OrdinalIgnoreCase)
            .Take(8);
        foreach (var device in ordered)
        {
            var online = IsDeviceOnline(device);
            var row = new LightNavButton("\uE7F4", DisplayDeviceName(device.Name))
            {
                Margin = Padding.Empty,
                Selected = selectedDevice?.Id == device.Id,
                ShowSelectedAccent = true,
                ShowStatusDot = true,
                IconBackgroundColor = Color.FromArgb(156, 163, 175),
                StatusColor = online ? AppTheme.HomeAccent : Color.FromArgb(156, 163, 175),
                Width = Math.Max(120, navFlow.ClientSize.Width),
            };
            row.Click += (_, _) =>
            {
                SelectAccountDeviceForDesktop(
                    FindAccountDevice(device.Id) ?? device,
                    navigateToDashboard: true);
            };
            navFlow.Controls.Add(row);
            navFlow.Controls.SetChildIndex(row, insertIndex++);
            sidebarDeviceRows.Add(row);
            sidebarDeviceRowsById[device.Id] = row;
        }

        ApplyRemoteAccessVisibility();
    }
    private static string InitialsFor(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return "NR";
        }
        var name = email.Split('@')[0].Replace('.', ' ').Replace('_', ' ').Trim();
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return "NR";
        }
        var initials = parts.Length == 1 ? parts[0][..Math.Min(2, parts[0].Length)] : string.Concat(parts[0][0], parts[^1][0]);
        return initials.ToUpperInvariant();
    }
    private void ShowDeviceInfoMenu(RemoteApiClient.DeviceResponse device)
    {
        var menu = new ContextMenuStrip
        {
            BackColor = Color.White,
            Font = AppTheme.Font(9f),
            Padding = new Padding(0, 4, 0, 4),
            ShowCheckMargin = false,
            ShowImageMargin = false,
        };
        var header = new ToolStripMenuItem(DisplayDeviceName(device.Name))
        {
            Font = AppFonts.CreateSemibold(9.2f),
            ForeColor = AppTheme.HomeText,
        };
        menu.Items.Add(header);
        var meta = new ToolStripMenuItem(
            IsCurrentDevice(device)
                ? "This device"
                : IsDeviceOnline(device)
                    ? "Online"
                    : $"Offline · last active {device.LastSeenAt.ToLocalTime():g}")
        {
            Font = AppTheme.Font(8.2f),
            ForeColor = AppTheme.HomeMuted,
        };
        menu.Items.Add(meta);
        menu.Items.Add(new ToolStripSeparator());

        var isCurrent = IsCurrentDevice(device);
        var isRemote = accountApi is not null && IsRemoteDevice(device);
        var viewMode = new ToolStripMenuItem("View mode")
        {
            Enabled = accountApi is not null && accountIdentity is not null && (isRemote || isCurrent),
        };
        viewMode.Click += async (_, _) => await RequestAccountSessionAsync(
            device,
            viewOnly: true,
            selfSession: isCurrent);
        menu.Items.Add(viewMode);

        var fullAccess = new ToolStripMenuItem("Connect with full control")
        {
            Enabled = isRemote,
        };
        fullAccess.Click += async (_, _) => await RequestAccountSessionAsync(device);
        menu.Items.Add(fullAccess);

        var remoteSupport = new ToolStripMenuItem("Remote Support");
        remoteSupport.Click += (_, _) => NavigateTo(AppPage.Support);
        menu.Items.Add(remoteSupport);

        menu.Items.Add(new ToolStripSeparator());
        var copyId = new ToolStripMenuItem("Copy device ID");
        copyId.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(device.SupportId.ToString(CultureInfo.InvariantCulture));
                SetAccountNotice("Device ID copied.");
            }
            catch (ExternalException)
            {
                SetAccountNotice("The clipboard is busy. Try again.", error: true);
            }
        };
        menu.Items.Add(copyId);

        menu.Closed += (_, _) =>
        {
            if (IsDisposed || menu.IsDisposed)
            {
                return;
            }

            try
            {
                BeginInvoke(new Action(menu.Dispose));
            }
            catch (InvalidOperationException)
            {
                menu.Dispose();
            }
        };
        menu.Show(Cursor.Position);
    }
    private void ShowFavoriteDeviceInfoMenu(FavoriteDevice favorite)
    {
        var menu = new ContextMenuStrip
        {
            BackColor = Color.White,
            Font = AppTheme.Font(9f),
            Padding = new Padding(0, 4, 0, 4),
            ShowCheckMargin = false,
            ShowImageMargin = false,
        };
        menu.Items.Add(new ToolStripMenuItem(favorite.DisplayName)
        {
            Font = AppFonts.CreateSemibold(9.2f),
            ForeColor = AppTheme.HomeText,
        });
        menu.Items.Add(new ToolStripMenuItem($"Saved device · ID {favorite.FormattedDeviceId}")
        {
            Font = AppTheme.Font(8.2f),
            ForeColor = AppTheme.HomeMuted,
        });
        menu.Items.Add(new ToolStripSeparator());

        var connect = new ToolStripMenuItem("Connect with saved code")
        {
            Enabled = accountApi is not null,
        };
        connect.Click += (_, _) => ConnectFavoriteDevice(favorite);
        menu.Items.Add(connect);

        var copyId = new ToolStripMenuItem("Copy device ID");
        copyId.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(favorite.DeviceId);
                SetAccountNotice("Device ID copied.");
            }
            catch (ExternalException)
            {
                SetAccountNotice("The clipboard is busy. Try again.", error: true);
            }
        };
        menu.Items.Add(copyId);

        var openFavorites = new ToolStripMenuItem("Open Favorite Device");
        openFavorites.Click += (_, _) => NavigateTo(AppPage.Trusted);
        menu.Items.Add(openFavorites);

        menu.Closed += (_, _) =>
        {
            if (IsDisposed || menu.IsDisposed)
            {
                return;
            }

            try
            {
                BeginInvoke(new Action(menu.Dispose));
            }
            catch (InvalidOperationException)
            {
                menu.Dispose();
            }
        };
        menu.Show(Cursor.Position);
    }

    private void SelectDevice(RemoteApiClient.DeviceResponse device)
    {
        selectedDevice = device;
        foreach (var row in deviceRowsById.Values)
        {
            row.Selected = row.Device.Id == device.Id;
        }
        foreach (var row in sidebarDeviceRowsById)
        {
            row.Value.Selected = row.Key == device.Id;
        }
        accountAvatar.Initials = InitialsFor(accountEmail);
        var isCurrent = IsCurrentDevice(device);
        var isFavorite = favoritesById.ContainsKey(device.Id);
        SetDeviceActionStatus(accountApi is null
            ? "Sign in to use this device."
            : isFavorite
                ? "Desktop ready. Saved device ready for an explicit connection."
                : isCurrent
                    ? "Desktop ready. This PC is selected."
                    : $"Desktop ready: {DisplayDeviceName(device.Name)}. Choose View mode or full control when ready.");
        UpdateDashboard();
    }
    internal static string DisplayDeviceName(string name)
    {
        var trimmed = name.Trim();
        foreach (var suffix in new[] { " (Host)", " (Controller)" })
        {
            if (trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return trimmed[..^suffix.Length].TrimEnd();
            }
        }
        return trimmed;
    }
    private static bool IsLegacyControllerDevice(RemoteApiClient.DeviceResponse device) =>
        device.Name.EndsWith(" (Controller)", StringComparison.OrdinalIgnoreCase);
    private bool IsCurrentDevice(RemoteApiClient.DeviceResponse device) =>
        accountIdentity is not null &&
        string.Equals(
            device.Fingerprint.Replace(":", "", StringComparison.Ordinal),
            accountIdentity.Fingerprint.Replace(":", "", StringComparison.Ordinal),
            StringComparison.OrdinalIgnoreCase);
    private bool IsRemoteDevice(RemoteApiClient.DeviceResponse device) =>
        !IsCurrentDevice(device) && !IsLegacyControllerDevice(device);
    private static bool IsDeviceOnline(RemoteApiClient.DeviceResponse device) =>
        DateTimeOffset.UtcNow - device.LastSeenAt < DeviceOnlineWindow;
    private async Task RequestAccountSessionAsync(
        RemoteApiClient.DeviceResponse device,
        bool viewOnly = false,
        bool selfSession = false,
        bool hideViewer = false)
    {
        var wantsFullAccess = !selfSession && !viewOnly;
        if (accountApi is null || accountIdentity is null)
        {
            MessageBox.Show(this, "Sign in to start a device session.", "View mode", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!selfSession && !IsRemoteDevice(device))
        {
            MessageBox.Show(this, "Select another PC registered on this account.", "View mode", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (requestedAccountSessionId is not null || activeControllerSessionId is not null)
        {
            MessageBox.Show(this, "End the active view session before starting another one.", "View mode", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (activeTransferSessionId is not null || activeTransferCancellation is not null ||
            accountTransferForm is { IsDisposed: false })
        {
            MessageBox.Show(this, "End the active File Transfer session before starting view mode.", "View mode", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (selfSession)
        {
            SetAccountNotice(viewOnly
                ? "Starting local view mode..."
                : "Starting the local desktop...");
            ReportAccountActionStatus(viewOnly
                ? "Opening this PC in view mode..."
                : "Opening this PC in desktop view...");
        }
        else
        {
            ReportAccountActionStatus(wantsFullAccess
                ? "Starting a session with full control..."
                : "Starting a view-only session...");
        }

        requestedAccountFullAccess = false;
        try
        {
            var session = await accountApi.RequestSessionAsync(
                device.Id,
                accountIdentity,
                wantsFullAccess && !selfSession,
                selfSession: selfSession);
            if (hideViewer && !selfSession)
            {
                hiddenPowerSessions.Add(session.Id);
            }

            if (selfSession && session.Status == "Approved")
            {
                selfSessionModes[session.Id] = viewOnly;
                StartAccountHostShare(
                    session.Id,
                    "This PC",
                    grantFullAccess: false,
                    selfSession: true);
                requestedAccountSessionId = session.Id;
                requestedAccountDeviceId = device.Id;
                ReportAccountActionStatus(viewOnly
                    ? "Local view mode started. Opening the preview..."
                    : "Local desktop started. Opening the preview...");
                await PollControllerAccountSessionAsync();
                return;
            }

            requestedAccountFullAccess = wantsFullAccess && !selfSession;
            requestedAccountSessionId = session.Id;
            requestedAccountDeviceId = device.Id;
            ReportAccountActionStatus(session.Status == "Approved"
                ? wantsFullAccess
                    ? "Session approved with full control. Connecting..."
                    : "View-only session approved. Connecting..."
                : "Waiting for the Host to approve the session...");
            if (session.Status == "Approved")
            {
                // Same-account sessions are approved immediately, so open the
                // screen without waiting for the next one-second timer tick.
                await PollControllerAccountSessionAsync();
            }
        }
        catch (RemoteApiException ex)
        {
            if (hideViewer)
            {
                powerSessionStartError = ex.Message;
            }
            ReportAccountActionStatus($"Could not request the session: {ex.Message}", error: true);
        }
        catch (HttpRequestException ex)
        {
            if (hideViewer)
            {
                powerSessionStartError = ex.Message;
            }
            ReportAccountActionStatus($"The server is unavailable: {ex.Message}", error: true);
        }
        catch (TaskCanceledException ex)
        {
            if (hideViewer)
            {
                powerSessionStartError = ex.Message;
            }
            ReportAccountActionStatus($"The session request timed out: {ex.Message}", error: true);
        }
        finally
        {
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
            await PollDevicePresenceAsync();
            await PollTrustedAccountSessionsAsync();
            await PollControllerAccountSessionAsync();
        }
        finally
        {
            accountSessionPolling = false;
        }
    }
    private async Task PollDevicePresenceAsync()
    {
        if (accountApi is null || accountIdentity is null)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (now < nextDevicePresenceRefresh)
        {
            return;
        }
        nextDevicePresenceRefresh = now + DevicePresenceRefreshInterval;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var devices = await accountApi.GetDevicesAsync(accountIdentity, timeout.Token);
            if (accountClosing || accountApi is null)
            {
                return;
            }
            ApplyDevicePresence(devices);
        }
        catch (Exception ex) when (
            ex is RemoteApiException or HttpRequestException or TaskCanceledException or
                OperationCanceledException)
        {
            // Presence is best-effort; the next timer tick retries.
        }
    }
    private void ApplyDevicePresence(IReadOnlyList<RemoteApiClient.DeviceResponse> devices)
    {
        var visible = devices
            .Where(device => !IsLegacyControllerDevice(device) && !IsCurrentDevice(device))
            .OrderBy(device => DisplayDeviceName(device.Name), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var structureChanged = visible.Length != accountDevices.Count;
        if (!structureChanged)
        {
            for (var i = 0; i < visible.Length; i++)
            {
                var existing = accountDevices[i];
                var updated = visible[i];
                if (existing.Id != updated.Id ||
                    existing.Name != updated.Name ||
                    existing.Fingerprint != updated.Fingerprint ||
                    existing.SupportId != updated.SupportId)
                {
                    structureChanged = true;
                    break;
                }
            }
        }

        if (structureChanged)
        {
            DisplayDevices(devices);
            return;
        }

        for (var i = 0; i < visible.Length; i++)
        {
            var existing = accountDevices[i];
            var updated = visible[i];
            var deviceChanged = existing != updated;
            var online = IsDeviceOnline(updated);
            if (deviceChanged)
            {
                accountDevices[i] = updated;
            }

            if (deviceRowsById.TryGetValue(updated.Id, out var row))
            {
                // Re-evaluate presence even when LastSeenAt did not change: a
                // device that stopped polling becomes offline once the online
                // window elapses.
                if (deviceChanged || row.Online != online)
                {
                    row.UpdatePresence(deviceChanged ? updated : row.Device, online);
                }
            }

            if (sidebarDeviceRowsById.TryGetValue(updated.Id, out var sidebarRow))
            {
                var color = online
                    ? AppTheme.HomeAccent
                    : Color.FromArgb(156, 163, 175);
                if (sidebarRow.StatusColor != color)
                {
                    sidebarRow.StatusColor = color;
                    sidebarRow.Invalidate();
                }
            }

            if (selectedDevice is not null && selectedDevice.Id == updated.Id)
            {
                var wasOnline = IsDeviceOnline(selectedDevice);
                if (deviceChanged)
                {
                    selectedDevice = updated;
                }

                if (deviceChanged || wasOnline != online)
                {
                    UpdateConnectionState();
                }
            }
        }

        supportView?.UpdateAccountDevices(accountDevices);
    }
    private async Task PollTrustedAccountSessionsAsync()
    {
        if (accountApi is null || accountIdentity is null)
        {
            return;
        }
        try
        {
            var trustedSessions = await accountApi.GetTrustedActiveSessionsAsync(accountIdentity.Fingerprint);
            blockedAccountSessions.IntersectWith(trustedSessions.Select(session => session.Id));
            if (!preferences.AllowSameAccountAccess)
            {
                foreach (var session in trustedSessions)
                {
                    if (blockedAccountSessions.Add(session.Id))
                    {
                        _ = EndBlockedAccountSessionAsync(session.Id);
                    }
                }
                return;
            }
            foreach (var session in trustedSessions)
            {
                if (!accountShareTasks.ContainsKey(session.Id))
                {
                    StartAccountHostShare(
                        session.Id,
                        session.ControllerName,
                        session.FullAccess,
                        transferOnly: session.TransferOnly);
                }
            }
            if (accountDetail.Text.StartsWith("Could not check trusted sessions:", StringComparison.Ordinal) || accountDetail.Text.StartsWith("The server is unavailable while checking trusted sessions:", StringComparison.Ordinal) || accountDetail.Text.StartsWith("Checking trusted sessions timed out.", StringComparison.Ordinal))
            {
                SetAccountNotice("Server reconnected.");
            }
        }
        catch (RemoteApiException ex)
        {
            SetAccountNotice($"Could not check trusted sessions: {ex.Message}", error: true);
        }
        catch (HttpRequestException ex)
        {
            SetAccountNotice($"The server is unavailable while checking trusted sessions: {ex.Message}", error: true);
        }
        catch (TaskCanceledException)
        {
            SetAccountNotice("Checking trusted sessions timed out.", error: true);
        }
    }
    private async Task EndBlockedAccountSessionAsync(Guid sessionId)
    {
        if (accountApi is null || accountIdentity is null)
        {
            return;
        }
        try
        {
            await accountApi.EndSessionAsync(
                sessionId,
                accountIdentity.Fingerprint,
                accountIdentity,
                DeviceKeyRole.Host);
        }
        catch (Exception ex) when (ex is RemoteApiException or HttpRequestException or TaskCanceledException)
        {
        }
    }
    private async Task PollControllerAccountSessionAsync()
    {
        if (accountApi is null || accountIdentity is null)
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
                var requestedDeviceId = requestedAccountDeviceId;
                requestedAccountSessionId = null;
                requestedAccountDeviceId = null;
                activeControllerSessionId = sessionId;
                activeControllerDeviceId = requestedDeviceId;
                var isSelfSession = selfSessionModes.TryGetValue(sessionId.Value, out var selfViewOnly);
                var hideViewer = hiddenPowerSessions.Remove(sessionId.Value);
                var requestedDevice = requestedDeviceId is { } deviceId
                    ? FindAccountDevice(deviceId)
                    : null;
                var controllerFullAccess = !isSelfSession && requestedAccountFullAccess;
                requestedAccountFullAccess = false;
                activeControllerFullAccess = controllerFullAccess;
                ReportAccountActionStatus(isSelfSession
                    ? selfViewOnly
                        ? "Local view ready. Opening the preview..."
                        : "Local desktop ready. Opening the preview..."
                    : hideViewer
                        ? "Session approved. Connecting..."
                        : "Session approved. Opening the screen...");
                var viewer = new ScreenViewerForm(
                    accountApi,
                    accountIdentity,
                    sessionId.Value,
                    localPreview: isSelfSession,
                    localViewOnly: selfViewOnly,
                    hostLabel: isSelfSession ? "this PC" : "the Host",
                    startHidden: hideViewer,
                    allowTerminal: controllerFullAccess && !hideViewer,
                    deviceName: requestedDevice is null
                        ? null
                        : DisplayDeviceName(requestedDevice.Name));
                accountViewer = viewer;
                viewer.FormClosed += async (_, _) =>
               {
                   var suppressClosedNotice = suppressViewerClosedNoticeSessionId == sessionId.Value;
                   if (suppressClosedNotice)
                   {
                       suppressViewerClosedNoticeSessionId = null;
                   }
                   var wasSelfSession = selfSessionModes.Remove(sessionId.Value);
                   if (wasSelfSession &&
                       accountShareCancellations.TryGetValue(sessionId.Value, out var shareCancellation))
                   {
                       shareCancellation.Cancel();
                   }
                   if (ReferenceEquals(accountViewer, viewer))
                   {
                       accountViewer = null;
                   }
                   if (!accountClosing)
                   {
                       await EndAccountControllerSessionAsync(sessionId.Value);
                   }
                   if (activeControllerSessionId == sessionId)
                   {
                       activeControllerSessionId = null;
                       activeControllerDeviceId = null;
                       activeControllerFullAccess = false;
                   }
                   if (!accountClosing)
                   {
                       if (!suppressClosedNotice)
                       {
                           ReportAccountActionStatus(wasSelfSession
                               ? selfViewOnly
                                   ? "Local view session ended."
                                   : "Local desktop session ended."
                               : "The view session has ended. Choose View mode to connect again.");
                       }
                       UpdateDashboard();
                   }
               };
                if (hideViewer)
                {
                    viewer.StartHiddenSession();
                }
                else
                {
                    viewer.Show();
                    viewer.Activate();
                }
                UpdateDashboard();
            }
            else if (session.Status is "Ended" or "Rejected")
            {
                requestedAccountSessionId = null;
                requestedAccountDeviceId = null;
                requestedAccountFullAccess = false;
                hiddenPowerSessions.Remove(sessionId.Value);
                selfSessionModes.Remove(sessionId.Value);
                if (activeControllerSessionId == sessionId)
                {
                    activeControllerSessionId = null;
                    activeControllerDeviceId = null;
                    activeControllerFullAccess = false;
                    accountViewer?.CloseWithoutPrompt();
                }
                ReportAccountActionStatus(
                    session.Status == "Rejected" ? "The Host declined the session request." : "The view session has ended.",
                    error: session.Status == "Rejected");
                UpdateDashboard();
            }
            else if (session.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                requestedAccountSessionId = null;
                requestedAccountDeviceId = null;
                requestedAccountFullAccess = false;
                hiddenPowerSessions.Remove(sessionId.Value);
                selfSessionModes.Remove(sessionId.Value);
                ReportAccountActionStatus("The session request expired before it was approved.", error: true);
                UpdateDashboard();
            }
        }
        catch (RemoteApiException ex)
        {
            requestedAccountSessionId = null;
            requestedAccountDeviceId = null;
            requestedAccountFullAccess = false;
            if (sessionId is { } failedSessionId)
            {
                hiddenPowerSessions.Remove(failedSessionId);
            }
            ReportAccountActionStatus($"Could not check the session: {ex.Message}", error: true);
            UpdateDashboard();
        }
        catch (HttpRequestException ex)
        {
            ReportAccountActionStatus($"The server is unavailable while checking the session: {ex.Message}", error: true);
        }
        catch (TaskCanceledException)
        {
            ReportAccountActionStatus("Checking the session timed out.", error: true);
        }
    }
    private void StartAccountHostShare(
        Guid sessionId,
        string controllerName,
        bool grantFullAccess = false,
        bool selfSession = false,
        bool transferOnly = false)
    {
        if (accountIdentity is null || accountShareCancellations.ContainsKey(sessionId))
        {
            return;
        }
        var cancellation = new CancellationTokenSource();
        accountShareCancellations.Add(sessionId, cancellation);
        accountShareTasks.Add(
            sessionId,
            RunAccountHostShareAsync(
                sessionId,
                controllerName,
                grantFullAccess,
                selfSession,
                cancellation,
                transferOnly));
        UpdateDashboard();
    }
    private async Task RunAccountHostShareAsync(
        Guid sessionId,
        string controllerName,
        bool grantFullAccess,
        bool selfSession,
        CancellationTokenSource cancellation,
        bool transferOnly = false)
    {
        if (accountApi is null || accountIdentity is null)
        {
            return;
        }
        if (transferOnly)
        {
            await RunTransferOnlyHostShareAsync(sessionId, controllerName, selfSession, cancellation);
            return;
        }
        var api = accountApi;
        var identity = accountIdentity;
        var autoControl = grantFullAccess && !selfSession;
        var viewOnly = !grantFullAccess && !selfSession;
        var allowTerminal = grantFullAccess && !selfSession && !transferOnly;
        var preferences = AppPreferences.LoadOrDefault();
        var notice = new HostScreenShareForm(
            controllerName,
            cancellation.Cancel,
            selfSession || autoControl || viewOnly
                ? null
                : async token => await api.TrustControllerAsync(
                    sessionId,
                    identity.Fingerprint,
                    identity,
                    token),
            autoControl,
            viewOnly,
            startHidden: !selfSession,
            localSession: selfSession,
            allowPowerActions: grantFullAccess && !selfSession,
            allowTerminal: allowTerminal,
            allowFileTransfer: preferences.AllowFileTransferDuringRemoteSupport);
        using var noticeScope = notice;
        if (selfSession)
        {
            notice.ShowInTaskbar = false;
            _ = notice.Handle;
        }
        else
        {
            hostNotices.Add(notice);
        }
        using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        try
        {
            using var link = await HostSessionLink.ConnectScreenAsync(
                api,
                identity,
                sessionId,
                sessionCancellation.Token);
            var connection = link.Connection;
            SessionLiveness.CancelWhenCompleted(link.ReceiveTask, sessionCancellation);
            _ = SessionLiveness.WatchAsync(
                api,
                sessionId,
                () =>
                {
                    notice.SetStatus("The session was ended. Closing...");
                    sessionCancellation.Cancel();
                },
                sessionCancellation.Token);
            notice.AttachConnection(connection);
            if (preferences.AllowFileTransferDuringRemoteSupport || allowTerminal)
            {
                // Terminal needs the data channel even when file transfer is
                // turned off; AttachDataChannel keeps the file transfer UI
                // disabled in that case.
                _ = link.AttachDataAsync(
                    api,
                    identity,
                    sessionId,
                    notice.AttachDataChannel,
                    notice.SetFileStatus,
                    sessionCancellation.Token,
                    preferences.AllowFileTransferDuringRemoteSupport ? "File transfer" : "Terminal");
            }
            else
            {
                notice.SetFileStatus("File transfer is turned off in Settings.");
            }
            notice.SetStatus(grantFullAccess ? "Connected. Full control is active for this session." : "Connected. Close this window to stop the session.");
            if (grantFullAccess)
            {
                try
                {
                    await connection.RequestControlAsync(true, sessionCancellation.Token);
                }
                catch (Exception ex) when (ex is InvalidOperationException or WebSocketException)
                {
                    notice.SetStatus($"Connected, but full access could not be requested: {ex.Message}");
                }
            }
            VirtualDisplayLease? virtualDisplay = null;
            DisplayConfigPrimarySwitch? layoutSwitch = null;
            try
            {
                if (!selfSession && preferences.VirtualDisplayEnabled)
                {
                    virtualDisplay = NexaDeskVirtualDisplay.TryStartForSession();
                    if (virtualDisplay is not null)
                    {
                        layoutSwitch = DisplayConfigPrimarySwitch.TryApply(virtualDisplay);
                    }
                }
                await ScreenFrameStreamer.StreamAsync(connection, notice, sessionCancellation.Token);
            }
            finally
            {
                layoutSwitch?.Restore();
                virtualDisplay?.Dispose();
                layoutSwitch?.RestoreAfterUnplug();
                sessionCancellation.Cancel();
                try
                {
                    await link.ReceiveTask;
                }
                catch (Exception ex) when (
                    ex is OperationCanceledException or WebSocketException or
                        ObjectDisposedException or IOException)
                {
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (OperationCanceledException ex) when (!cancellation.IsCancellationRequested)
        {
            if (!sessionCancellation.IsCancellationRequested && ex is TaskCanceledException)
            {
                SetAccountNotice($"The Host session connection timed out: {ex.Message}", error: true);
            }
            else
            {
                // The linked session token is cancelled when the peer closes the
                // connection or the server reports the session ended.
                SetAccountNotice("The Host session ended.");
            }
        }
        catch (RemoteApiException ex)
        {
            SetAccountNotice($"The Host session was declined: {ex.Message}", error: true);
        }
        catch (HttpRequestException ex)
        {
            SetAccountNotice($"The server is unavailable for the Host session: {ex.Message}", error: true);
        }
        catch (WebSocketException ex)
        {
            if (!cancellation.IsCancellationRequested)
            {
                SetAccountNotice($"The Host session disconnected: {ex.Message}", error: true);
            }
        }
        catch (InvalidOperationException ex)
        {
            SetAccountNotice($"Screen sharing failed: {ex.Message}", error: true);
        }
        finally
        {
            hostNotices.Remove(notice);
            if (accountApi is not null && accountIdentity is not null)
            {
                try
                {
                    await accountApi.EndSessionAsync(sessionId, accountIdentity.Fingerprint, accountIdentity, DeviceKeyRole.Host);
                }
                catch (RemoteApiException ex)
                {
                    SetAccountNotice($"The Host session did not end cleanly: {ex.Message}", error: true);
                }
                catch (HttpRequestException ex)
                {
                    SetAccountNotice($"The server is unavailable while ending the Host session: {ex.Message}", error: true);
                }
                catch (TaskCanceledException)
                {
                    SetAccountNotice("Ending the Host session timed out.", error: true);
                }
            }
            accountShareCancellations.Remove(sessionId);
            accountShareTasks.Remove(sessionId);
            cancellation.Dispose();
            UpdateDashboard();
        }
    }
    private async Task RunTransferOnlyHostShareAsync(
        Guid sessionId,
        string controllerName,
        bool selfSession,
        CancellationTokenSource cancellation)
    {
        if (accountApi is null || accountIdentity is null)
        {
            return;
        }
        var api = accountApi;
        var identity = accountIdentity;
        var notice = new HostScreenShareForm(
            controllerName,
            cancellation.Cancel,
            trustController: null,
            autoControl: false,
            viewOnly: false,
            startHidden: !selfSession,
            localSession: selfSession,
            transferOnly: true);
        using var noticeScope = notice;
        if (selfSession)
        {
            notice.ShowInTaskbar = false;
            _ = notice.Handle;
        }
        else
        {
            hostNotices.Add(notice);
        }
        using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        try
        {
            var preferences = AppPreferences.LoadOrDefault();
            if (!preferences.AllowFileTransferDuringRemoteSupport)
            {
                notice.SetFileStatus("File transfer is turned off in Settings.");
                notice.SetStatus("File transfer is turned off in Settings.");
                cancellation.Cancel();
                return;
            }

            using var link = await HostDataLink.ConnectAsync(
                api,
                identity,
                sessionId,
                sessionCancellation.Token);
            notice.AttachDataChannel(link.Channel);
            link.StartReceive();
            SessionLiveness.CancelWhenCompleted(link.ReceiveTask, sessionCancellation);
            _ = SessionLiveness.WatchAsync(
                api,
                sessionId,
                () =>
                {
                    notice.SetStatus("The session has ended. Closing...");
                    sessionCancellation.Cancel();
                },
                sessionCancellation.Token);
            notice.SetStatus("Connected. File transfer session is active.");
            try
            {
                await Task.Delay(Timeout.Infinite, sessionCancellation.Token);
            }
            catch (OperationCanceledException)
            {
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            if (!sessionCancellation.IsCancellationRequested)
            {
                SetAccountNotice("The Host file transfer connection timed out.", error: true);
            }
            else
            {
                SetAccountNotice("The file transfer session ended.");
            }
        }
        catch (RemoteApiException ex)
        {
            SetAccountNotice($"The file transfer session was declined: {ex.Message}", error: true);
        }
        catch (HttpRequestException ex)
        {
            SetAccountNotice($"The server is unavailable for file transfer: {ex.Message}", error: true);
        }
        catch (WebSocketException ex)
        {
            if (!cancellation.IsCancellationRequested)
            {
                SetAccountNotice($"The file transfer channel disconnected: {ex.Message}", error: true);
            }
        }
        catch (InvalidOperationException ex)
        {
            SetAccountNotice($"File transfer is unavailable: {ex.Message}", error: true);
        }
        finally
        {
            hostNotices.Remove(notice);
            if (accountApi is not null && accountIdentity is not null)
            {
                try
                {
                    await accountApi.EndSessionAsync(sessionId, accountIdentity.Fingerprint, accountIdentity, DeviceKeyRole.Host);
                }
                catch (RemoteApiException ex)
                {
                    SetAccountNotice($"The Host session did not end cleanly: {ex.Message}", error: true);
                }
                catch (HttpRequestException ex)
                {
                    SetAccountNotice($"The server is unavailable while ending the Host session: {ex.Message}", error: true);
                }
                catch (TaskCanceledException)
                {
                    SetAccountNotice("Ending the Host session timed out.", error: true);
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
        if (accountApi is null || accountIdentity is null)
        {
            return;
        }
        try
        {
            await accountApi.EndSessionAsync(sessionId, accountIdentity.Fingerprint, accountIdentity, DeviceKeyRole.Controller);
        }
        catch (RemoteApiException ex)
        {
            SetDeviceActionStatus($"Sesi Controller tidak dapat diakhiri: {ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            SetDeviceActionStatus($"Server tidak tersedia saat mengakhiri sesi: {ex.Message}");
        }
        catch (TaskCanceledException)
        {
            SetDeviceActionStatus("Pengakhiran sesi Controller melewati batas waktu.");
        }
    }
    private void PostToUi(Action action)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        if (InvokeRequired)
        {
            try
            {
                if (IsHandleCreated)
                {
                    BeginInvoke(action);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
            }
            return;
        }

        action();
    }

    private void ReportAccountActionStatus(string text, bool error = false)
    {
        SetDeviceActionStatus(text);
        if (currentPage == AppPage.Support)
        {
            supportView?.SetAccountConnectStatus(text, error);
        }
    }
    private void SetDeviceActionStatus(string text)
    {
        var routine = string.IsNullOrWhiteSpace(text) ||
            text.StartsWith("This PC is ready", StringComparison.Ordinal) ||
            text.StartsWith("Ready to request", StringComparison.Ordinal) ||
            text.StartsWith("Sign in to start", StringComparison.Ordinal);
        devicesActionStatus.Text = text;
        devicesActionStatus.Visible = !routine;
    }
    private void SetAccountNotice(string message, bool error = false)
    {
        accountDetail.Text = message;
        accountDetail.ForeColor = error ? Color.FromArgb(248, 113, 113) : AppTheme.HomeMuted;
    }
    private void HandleWindowClosing(object? sender, FormClosingEventArgs e)
    {
        if (exitRequested || !preferences.MinimizeToTray || e.CloseReason != CloseReason.UserClosing)
        {
            return;
        }
        EnsureTrayIcon();
        e.Cancel = true;
        Hide();
        if (!balloonShown && trayIcon is not null)
        {
            balloonShown = true;
            trayIcon.ShowBalloonTip(3000, "NexaDesk tetap berjalan", "Akun, Remote Support, dan sesi aktif tetap tersedia di latar belakang.", ToolTipIcon.Info);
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
        requestedAccountFullAccess = false;
        activeControllerFullAccess = false;
        accountSessionTimer.Stop();
        var controllerSessionId = activeControllerSessionId ?? requestedAccountSessionId;
        var transferSessionId = activeTransferSessionId;
        activeTransferSessionId = null;
        var transferCancellation = activeTransferCancellation;
        activeTransferCancellation = null;
        transferCancellation?.Cancel();
        foreach (var cancellation in accountShareCancellations.Values.ToArray())
        {
            cancellation.Cancel();
        }
        var hasWork = controllerSessionId is not null || transferSessionId is not null ||
            transferCancellation is not null || accountTransferForm is not null ||
            accountTransferChannel is not null || accountShareTasks.Count > 0 || supportView is not null;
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
                accountViewer.CloseWithoutPrompt();
                accountViewer = null;
            }
            if (accountTransferForm is not null)
            {
                accountTransferForm.Shutdown();
                accountTransferForm = null;
            }
            accountTransferChannel?.Dispose();
            accountTransferChannel = null;
            if (controllerSessionId is not null)
            {
                await EndAccountControllerSessionAsync(controllerSessionId.Value);
            }
            if (transferSessionId is not null)
            {
                await EndAccountControllerSessionAsync(transferSessionId.Value);
            }
            if (accountShareTasks.Count > 0)
            {
                try
                {
                    await Task.WhenAll(accountShareTasks.Values.ToArray());
                }
                catch (Exception ex) when (ex is RemoteApiException or HttpRequestException or TaskCanceledException or WebSocketException or InvalidOperationException)
                {
                }
            }
            if (supportView is not null)
            {
                try
                {
                    await supportView.ShutdownAsync();
                }
                catch (Exception ex) when (ex is RemoteApiException or HttpRequestException or TaskCanceledException)
                {
                }
            }
        }
        finally
        {
            transferCancellation?.Dispose();
            exitRequested = true;
            Close();
        }
    }
    private void CleanupOnClosed()
    {
        requestedAccountFullAccess = false;
        activeControllerFullAccess = false;
        accountSessionTimer.Stop();
        accountSessionTimer.Dispose();
        applicationMenu.Dispose();
        activeTransferCancellation?.Cancel();
        activeTransferCancellation?.Dispose();
        activeTransferCancellation = null;
        accountTransferForm?.Shutdown();
        accountTransferForm = null;
        accountTransferChannel?.Dispose();
        accountTransferChannel = null;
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
        menu.Items.Add("Buka NexaDesk", null, (_, _) => RestoreFromTray());
        menu.Items.Add("Remote Support", null, (_, _) =>
       {
           RestoreFromTray();
           NavigateTo(AppPage.Support);
       })
       ;
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Periksa pembaruan", null, async (_, _) => await CheckForUpdatesAsync());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Keluar", null, (_, _) =>
       {
           exitRequested = true;
           Close();
       })
       ;
        trayIcon = new NotifyIcon
        {
            ContextMenuStrip = menu,
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application,
            Text = "NexaDesk",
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
    private ContextMenuStrip CreateAccountMenu()
    {
        var menu = AppTheme.ContextMenu();
        menu.Items.Add("Manage devices", null, (_, _) => NavigateTo(AppPage.Devices));
        menu.Items.Add("Remote Support", null, (_, _) => NavigateTo(AppPage.Support));
        menu.Items.Add("Settings", null, (_, _) => NavigateTo(AppPage.Settings));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Log Out", null, async (_, _) => await ChangeAccountAsync());
        return menu;
    }

    private ContextMenuStrip CreateApplicationMenu()
    {
        var menu = AppTheme.TopMenu();
        menu.Items.Add(TopMenuItem("Settings", "settings", (_, _) => NavigateTo(AppPage.Settings)));
        menu.Items.Add(TopMenuItem("Contact Us", "contact", (_, _) => OpenContactPage()));
        menu.Items.Add(TopMenuItem("About", "about", (_, _) => ShowAbout()));
        menu.Items.Add(new ToolStripSeparator
        {
            AutoSize = false,
            Height = 9,
            Width = 272,
        });
        updateMenuItem.Tag = "update";
        StyleTopMenuItem(updateMenuItem);
        updateMenuItem.Click += async (_, _) => await CheckForUpdatesAsync();
        menu.Items.Add(updateMenuItem);
        menu.AutoSize = false;
        menu.Size = new Size(272, 165);
        return menu;
    }

    private static ToolStripMenuItem TopMenuItem(string text, string icon, EventHandler onClick)
    {
        var item = new ToolStripMenuItem(text)
        {
            Tag = icon,
        };
        StyleTopMenuItem(item);
        item.Click += onClick;
        return item;
    }

    private static void StyleTopMenuItem(ToolStripMenuItem item)
    {
        item.AutoSize = false;
        item.Height = 36;
        item.Padding = Padding.Empty;
        item.TextAlign = ContentAlignment.MiddleLeft;
        item.Width = 272;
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
            ProxyRuntime.Apply(updated);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or System.Security.SecurityException)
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
            catch (Exception revertException) when (revertException is Win32Exception or InvalidOperationException or UnauthorizedAccessException or System.Security.SecurityException)
            {
            }
            return $"Tidak dapat menyimpan pengaturan: {ex.Message}";
        }
    }
    private void OpenContactPage()
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://cslink.web.id/")
            {
                UseShellExecute = true
            })
           ;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, $"Tidak dapat membuka halaman kontak.\n{ex.Message}", "Hubungi kami", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
    private void ShowAbout()
    {
        MessageBox.Show(this, $"NexaDesk\nVersi {Application.ProductVersion.Split('+')[0]}\nBuild {AppBuildInfo.BuildNumber}\n\n" + "Aplikasi remote access Windows dengan sumber terbuka.\n" + "Stream layar berjalan di jendela terpisah dan mengikuti resolusi Host.", "Tentang NexaDesk", MessageBoxButtons.OK, MessageBoxIcon.Information);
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
                updateMenuItem.Text = "Check for updates";
                if (!automatic)
                {
                    MessageBox.Show(this, $"NexaDesk sudah versi terbaru (build {AppBuildInfo.BuildNumber}).", "Periksa pembaruan", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return;
            }
            updatePill.Text = $"Build {update.BuildNumber} tersedia";
            updateMenuItem.Text = $"Update build {update.BuildNumber}";
            if (automatic)
            {
                return;
            }
            var confirmation = MessageBox.Show(this, "Build baru tersedia.\n\n" + $"Build terpasang: {AppBuildInfo.BuildNumber}\n" + $"Build baru: {update.BuildNumber} ({update.Version})\n\n" + $"Catatan rilis:\n{update.ReleaseNotes}\n\n" + "Installer belum ditandatangani Authenticode. Windows dapat menampilkan " + "peringatan publisher tidak dikenal. Lanjutkan hanya jika Anda memercayai cslink.web.id.\n\n" + "Unduh dan buka installer?", "Pembaruan NexaDesk", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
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
            var installerPath = await client.DownloadInstallerAsync(update, progress, updateCancellation.Token);
            updateProgressLocked = true;
            updateProgress.Value = 1;
            updatePercent.Text = "100%";
            updateStage.Text = "Membuka installer…";
            updateDetail.Text = "Ikuti petunjuk Windows. Installer dapat menutup NexaDesk untuk mengganti berkas.";
            var installer = Process.Start(new ProcessStartInfo(installerPath)
            {
                UseShellExecute = true
            })
           ;
            if (installer is null)
            {
                throw new InvalidOperationException("Windows tidak membuka installer pembaruan.");
            }
            updateStage.Text = "Installer telah dibuka.";
            updateDetail.Text = "Selesaikan pemasangan di jendela Windows. Setelah selesai, buka NexaDesk kembali.";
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
                var fraction = update.TotalBytes is > 0 ? Math.Clamp(update.ReceivedBytes / (double)update.TotalBytes.Value, 0d, 1d) : 0d;
                updateProgress.Value = fraction;
                updatePercent.Text = update.TotalBytes is > 0 ? $"{fraction * 100:0}%" : "…";
                updateDetail.Text = update.TotalBytes is > 0 ? $"{FormatBytes(update.ReceivedBytes)} dari {FormatBytes(update.TotalBytes.Value)}" : $"{FormatBytes(update.ReceivedBytes)} terunduh";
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
            MessageBox.Show(this, message, "Pembaruan gagal", MessageBoxButtons.OK, MessageBoxIcon.Error);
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
    GetStarted,
    Dashboard,
    Devices,
    Support,
    Trusted,
    Settings,
}
internal static class NativeMethods
{
    [DllImport("user32.dll")] internal static extern bool ReleaseCapture();
    [DllImport("user32.dll", CharSet = CharSet.Auto)] internal static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("dwmapi.dll")] internal static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
