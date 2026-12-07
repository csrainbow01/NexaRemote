using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Net.WebSockets;
using System.Security.Cryptography;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class HomeForm : Form
{
    private readonly Label accountStatus;
    private readonly FlowLayoutPanel accountActions;
    private readonly Panel welcomeCard;
    private readonly Panel devicesCard;
    private readonly Label devicesSummary;
    private readonly ListView devicesList;
    private readonly Button refreshDevicesButton;
    private readonly FlowLayoutPanel content;
    private readonly Button sidebarGoogleButton;
    private readonly Button welcomeGoogleButton;
    private readonly Label googleStatus;
    private readonly Label pageTitle;
    private readonly FlowLayoutPanel connectedDevicesMenu;
    private readonly Label selectedDeviceName;
    private readonly Label devicePreviewStatus;
    private readonly Button moreToolsButton;
    private readonly Button viewModeButton;
    private readonly ContextMenuStrip applicationMenu;
    private readonly ToolStripMenuItem updateMenuItem = new("Check for updates");
    private readonly System.Windows.Forms.Timer accountSessionTimer;
    private readonly HashSet<Guid> promptedAccountSessions = [];
    private readonly Dictionary<Guid, CancellationTokenSource> accountShareCancellations = [];
    private readonly Dictionary<Guid, Task> accountShareTasks = [];
    private RemoteApiClient? accountApi;
    private AppPreferences preferences;
    private NotifyIcon? trayIcon;
    private DeviceIdentity? accountHostIdentity;
    private DeviceIdentity? accountControllerIdentity;
    private RemoteApiClient.DeviceResponse? accountHostDevice;
    private Guid? requestedAccountSessionId;
    private Guid? activeControllerSessionId;
    private ScreenViewerForm? accountViewer;
    private string? googleClientId;
    private bool accountRequestInProgress;
    private bool accountSessionPolling;
    private bool accountClosing;
    private bool exitRequested;
    private bool updateCheckRunning;

    public HomeForm(AppPreferences preferences)
    {
        this.preferences = preferences;
        Text = "Nexa Remote";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(860, 640);
        ClientSize = new Size(960, 720);
        BackColor = Color.FromArgb(245, 247, 251);
        Font = new Font("Segoe UI", 10);

        var root = new TableLayoutPanel
        {
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            RowCount = 1,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 245));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(root);

        var sidebar = new Panel
        {
            BackColor = Color.FromArgb(237, 243, 247),
            Dock = DockStyle.Fill,
        };
        sidebar.Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 15, FontStyle.Bold),
            ForeColor = Color.FromArgb(32, 40, 58),
            Location = new Point(20, 20),
            Text = "Nexa Remote",
        });
        applicationMenu = CreateApplicationMenu();
        var applicationMenuButton = new Button
        {
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI Symbol", 16),
            Location = new Point(195, 14),
            Size = new Size(36, 36),
            Text = "☰",
            UseVisualStyleBackColor = true,
        };
        applicationMenuButton.FlatAppearance.BorderSize = 0;
        applicationMenuButton.AccessibleName = "Application menu";
        applicationMenuButton.Click += (_, _) =>
            applicationMenu.Show(
                applicationMenuButton,
                new Point(applicationMenuButton.Width - applicationMenu.Width, applicationMenuButton.Height));
        sidebar.Controls.Add(applicationMenuButton);
        sidebar.Controls.Add(CreateSectionLabel("REMOTE ACCESS", 20, 82));
        sidebar.Controls.Add(CreateNavigationButton(
            "Get Started",
            102,
            isSelected: true,
            (_, _) => ShowGetStarted()));
        sidebar.Controls.Add(CreateSectionLabel("REMOTE SUPPORT", 20, 166));
        sidebar.Controls.Add(CreateNavigationButton(
            "Start Session",
            186,
            isSelected: false,
            (_, _) => OpenRemoteSupport()));
        sidebar.Controls.Add(CreateSectionLabel("DEVICES", 20, 248));
        sidebar.Controls.Add(CreateNavigationButton(
            "All Devices",
            268,
            isSelected: false,
            (_, _) => ShowDevices()));
        connectedDevicesMenu = new FlowLayoutPanel
        {
            AutoScroll = true,
            FlowDirection = FlowDirection.TopDown,
            Location = new Point(14, 310),
            Size = new Size(218, 172),
            WrapContents = false,
        };
        sidebar.Controls.Add(connectedDevicesMenu);

        var accountPanel = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 190,
        };
        accountStatus = new Label
        {
            AutoEllipsis = true,
            ForeColor = Color.FromArgb(84, 99, 130),
            Location = new Point(18, 8),
            Size = new Size(208, 38),
            Text = "Belum masuk",
        };
        accountPanel.Controls.Add(accountStatus);
        accountActions = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            Location = new Point(12, 49),
            Size = new Size(220, 130),
            WrapContents = false,
        };
        accountPanel.Controls.Add(accountActions);
        sidebarGoogleButton = CreateButton(
            "Masuk dengan Google",
            210,
            async (_, _) => await SignInWithGoogleAsync());
        sidebarGoogleButton.Enabled = false;
        accountActions.Controls.Add(sidebarGoogleButton);
        accountActions.Controls.Add(CreateButton(
            "Buat akun dengan Email",
            210,
            async (_, _) => await OpenAccountAsync(createAccount: true)));
        accountActions.Controls.Add(CreateButton(
            "Masuk dengan Email",
            210,
            async (_, _) => await OpenAccountAsync(createAccount: false)));
        sidebar.Controls.Add(accountPanel);
        root.Controls.Add(sidebar, 0, 0);

        var mainPanel = new TableLayoutPanel
        {
            BackColor = Color.FromArgb(248, 250, 252),
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            Padding = new Padding(34, 24, 24, 20),
            RowCount = 2,
        };
        mainPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        mainPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        pageTitle = new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 23, FontStyle.Bold),
            ForeColor = Color.FromArgb(32, 40, 58),
            Anchor = AnchorStyles.Left | AnchorStyles.Bottom,
            Text = "Get Started",
        };
        mainPanel.Controls.Add(pageTitle, 0, 0);
        content = new FlowLayoutPanel
        {
            AutoScroll = true,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            Padding = new Padding(0, 4, 8, 12),
            WrapContents = false,
        };
        mainPanel.Controls.Add(content, 0, 1);
        root.Controls.Add(mainPanel, 1, 0);

        welcomeCard = CreateCard(630, 430);
        welcomeCard.Controls.Add(CreateTitle("Selamat datang di Nexa Remote", 26, 24));
        welcomeCard.Controls.Add(new Label
        {
            AutoSize = false,
            ForeColor = Color.FromArgb(84, 99, 130),
            Location = new Point(28, 68),
            Size = new Size(560, 56),
            Text = "Kelola perangkat Anda dan hubungkan komputer dengan aman. Remote Support dapat digunakan dengan Device ID dan kode sementara tanpa login.",
        });
        welcomeCard.Controls.Add(new Label
        {
            AutoSize = false,
            BackColor = Color.FromArgb(230, 241, 255),
            ForeColor = Color.FromArgb(39, 72, 112),
            Location = new Point(28, 150),
            Size = new Size(560, 86),
            Text = "Akses jarak jauh berbasis kode sementara\nHost tetap menampilkan jendela berbagi layar dan tombol untuk menghentikan sesi.",
            TextAlign = ContentAlignment.MiddleCenter,
        });
        welcomeCard.Controls.Add(CreateTitle("Mulai dengan akun", 28, 263));
        welcomeCard.Controls.Add(new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(28, 294),
            Text = "Pilih Google atau gunakan email sebagai alternatif.",
        });
        welcomeGoogleButton = CreateButton(
            "Lanjutkan dengan Google",
            220,
            async (_, _) => await SignInWithGoogleAsync(),
            new Point(28, 334));
        welcomeGoogleButton.Enabled = false;
        welcomeCard.Controls.Add(welcomeGoogleButton);
        welcomeCard.Controls.Add(CreateButton(
            "Buat akun Email",
            150,
            async (_, _) => await OpenAccountAsync(createAccount: true),
            new Point(262, 334)));
        welcomeCard.Controls.Add(CreateButton(
            "Masuk Email",
            130,
            async (_, _) => await OpenAccountAsync(createAccount: false),
            new Point(424, 334)));
        googleStatus = new Label
        {
            AutoSize = false,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(28, 380),
            Size = new Size(560, 34),
            Text = "Memeriksa konfigurasi Google di server…",
        };
        welcomeCard.Controls.Add(googleStatus);
        content.Controls.Add(welcomeCard);

        devicesCard = CreateCard(630, 520);
        devicesCard.Visible = false;
        devicesCard.Controls.Add(CreateTitle("Perangkat dalam akun", 20, 15));
        refreshDevicesButton = CreateButton("Muat ulang", 115, async (_, _) => await RefreshDevicesAsync());
        refreshDevicesButton.Location = new Point(494, 13);
        devicesCard.Controls.Add(refreshDevicesButton);
        devicesSummary = new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(22, 48),
            Text = "Daftar perangkat terdaftar di akun Anda.",
        };
        devicesCard.Controls.Add(devicesSummary);
        devicesList = new ListView
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            FullRowSelect = true,
            GridLines = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            Height = 130,
            Location = new Point(18, 78),
            Size = new Size(592, 130),
            View = View.Details,
        };
        devicesList.Columns.Add("Nama perangkat", 235);
        devicesList.Columns.Add("Peran", 105);
        devicesList.Columns.Add("Terakhir terhubung", 220);
        devicesList.SelectedIndexChanged += (_, _) => UpdateSelectedDevice();
        devicesList.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Right &&
                devicesList.GetItemAt(e.X, e.Y) is ListViewItem item)
            {
                item.Selected = true;
                UpdateSelectedDevice();
            }
        };
        devicesCard.Controls.Add(devicesList);

        selectedDeviceName = CreateTitle("Pilih perangkat", 20, 224);
        devicesCard.Controls.Add(selectedDeviceName);
        devicePreviewStatus = new Label
        {
            AutoSize = false,
            BackColor = Color.FromArgb(45, 51, 65),
            ForeColor = Color.White,
            Location = new Point(18, 254),
            Size = new Size(592, 118),
            Text = "Pratinjau layar belum aktif.\nPilih Mode tampilan untuk meminta sesi ke perangkat Host; Host harus menyetujui.",
            TextAlign = ContentAlignment.MiddleCenter,
        };
        devicesCard.Controls.Add(devicePreviewStatus);
        devicesCard.Controls.Add(CreateDisabledButton("Transfer file", 112, new Point(18, 382)));
        viewModeButton = CreateButton(
            "Mode tampilan",
            120,
            async (_, _) => await OpenSelectedDeviceViewAsync(),
            new Point(138, 382));
        viewModeButton.Enabled = false;
        devicesCard.Controls.Add(viewModeButton);
        devicesCard.Controls.Add(CreateDisabledButton("Terminal", 95, new Point(266, 382)));
        moreToolsButton = CreateButton(
            "More tools",
            120,
            (_, _) => OpenMoreToolsForSelection(),
            new Point(376, 382));
        moreToolsButton.Enabled = false;
        devicesCard.Controls.Add(moreToolsButton);
        devicesCard.Controls.Add(CreateTitle("Quick Launch", 20, 440));
        devicesCard.Controls.Add(new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(20, 466),
            Text = "Tambahkan pintasan untuk membuka Remote Support.",
        });
        devicesCard.Controls.Add(CreateButton(
            "Tambah pintasan",
            150,
            (_, _) => OpenRemoteSupport(),
            new Point(20, 482)));
        content.Controls.Add(devicesCard);

        accountSessionTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        accountSessionTimer.Tick += async (_, _) => await PollAccountSessionsAsync();
        Load += async (_, _) =>
        {
            await LoadGoogleConfigurationAsync();
            if (preferences.AutomaticUpdateChecks)
            {
                await CheckForUpdatesAsync(automatic: true);
            }
        };
        FormClosing += HandleWindowClosing;
        FormClosing += async (_, e) => await CloseAccountSessionsAsync(e);
        FormClosed += (_, _) =>
        {
            accountSessionTimer.Stop();
            accountSessionTimer.Dispose();
            applicationMenu.Dispose();
            trayIcon?.ContextMenuStrip?.Dispose();
            trayIcon?.Dispose();
            accountApi?.Dispose();
            if (preferences.KeepComputerAwake)
            {
                try
                {
                    AppPreferences.SetKeepComputerAwake(false);
                }
                catch (Win32Exception ex)
                {
                    MessageBox.Show(this, $"Could not restore the computer power setting.\n\n{ex.Message}",
                        "Settings warning", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        };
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
        accountStatus.Text = "Menghubungkan ke server…";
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
            accountStatus.Text = "Akun belum terhubung";
            MessageBox.Show(this, ex.Message, "Akun Nexa Remote",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (HttpRequestException ex)
        {
            accountStatus.Text = "Server tidak tersedia";
            MessageBox.Show(this, $"Tidak dapat terhubung ke server.\n{ex.Message}",
                "Akun Nexa Remote", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (TaskCanceledException ex)
        {
            accountStatus.Text = "Waktu koneksi habis";
            MessageBox.Show(this, $"Permintaan ke server melewati batas waktu.\n{ex.Message}",
                "Akun Nexa Remote", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (CryptographicException ex)
        {
            accountStatus.Text = "Identitas perangkat tidak tersedia";
            MessageBox.Show(this, $"Tidak dapat membuka identitas perangkat.\n{ex.Message}",
                "Akun Nexa Remote", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (PlatformNotSupportedException ex)
        {
            accountStatus.Text = "Windows diperlukan";
            MessageBox.Show(this, ex.Message, "Akun Nexa Remote",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            newApi?.Dispose();
            accountRequestInProgress = false;
            SetAccountActionsEnabled(true);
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
        welcomeGoogleButton.Enabled = false;
        accountStatus.Text = "Membuka Google di browser…";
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
            accountStatus.Text = "Login Google gagal";
            MessageBox.Show(this, ex.Message, "Login Google",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (HttpRequestException ex)
        {
            accountStatus.Text = "Server Google tidak tersedia";
            MessageBox.Show(this, ex.Message, "Login Google",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (TaskCanceledException ex)
        {
            accountStatus.Text = "Login Google melewati batas waktu";
            MessageBox.Show(this, ex.Message, "Login Google",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (TimeoutException ex)
        {
            accountStatus.Text = "Login Google melewati batas waktu";
            MessageBox.Show(this, ex.Message, "Login Google",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (InvalidOperationException ex)
        {
            accountStatus.Text = "Login Google dibatalkan";
            MessageBox.Show(this, ex.Message, "Login Google",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (CryptographicException ex)
        {
            accountStatus.Text = "Identitas perangkat tidak tersedia";
            MessageBox.Show(this, ex.Message, "Login Google",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (PlatformNotSupportedException ex)
        {
            accountStatus.Text = "Windows diperlukan";
            MessageBox.Show(this, ex.Message, "Login Google",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            newApi?.Dispose();
            accountRequestInProgress = false;
            SetAccountActionsEnabled(true);
            welcomeGoogleButton.Enabled = !string.IsNullOrWhiteSpace(googleClientId);
        }
    }

    private async Task CompleteAccountLoginAsync(RemoteApiClient newApi, string email)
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
        accountApi?.Dispose();
        accountApi = newApi;
        accountHostIdentity = hostIdentity;
        accountControllerIdentity = controllerIdentity;
        accountHostDevice = hostDevice;
        accountStatus.Text = $"Masuk sebagai {email}";
        accountActions.Controls.Clear();
        accountActions.Controls.Add(CreateButton("Keluar / ganti akun", 210, async (_, _) => await ChangeAccountAsync()));
        welcomeCard.Visible = false;
        devicesCard.Visible = true;
        DisplayDevices(devices);
        accountSessionTimer.Start();
    }

    private async Task LoadGoogleConfigurationAsync()
    {
        try
        {
            using var client = new RemoteApiClient();
            var config = await client.GetGoogleOAuthConfigAsync();
            googleClientId = config.Enabled ? config.ClientId : null;
            SetGoogleButtonsEnabled(googleClientId is not null);
            googleStatus.Text = googleClientId is null
                ? "Google belum dikonfigurasi pada server. Login Email tetap tersedia."
                : "Login Google akan membuka browser default untuk memilih akun.";
        }
        catch (RemoteApiException ex)
        {
            googleClientId = null;
            SetGoogleButtonsEnabled(false);
            googleStatus.Text = $"Google belum tersedia di server ({ex.Message}). Login Email tetap tersedia.";
        }
        catch (HttpRequestException ex)
        {
            googleClientId = null;
            SetGoogleButtonsEnabled(false);
            googleStatus.Text = $"Tidak dapat memeriksa Google di server: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            googleClientId = null;
            SetGoogleButtonsEnabled(false);
            googleStatus.Text = $"Pemeriksaan Google melewati batas waktu: {ex.Message}";
        }
    }

    private void SetGoogleButtonsEnabled(bool enabled)
    {
        sidebarGoogleButton.Enabled = enabled && !accountRequestInProgress;
        welcomeGoogleButton.Enabled = enabled && !accountRequestInProgress;
        if (!enabled)
        {
            sidebarGoogleButton.Text = "Google belum dikonfigurasi";
            welcomeGoogleButton.Text = "Google belum dikonfigurasi";
        }
        else
        {
            sidebarGoogleButton.Text = "Masuk dengan Google";
            welcomeGoogleButton.Text = "Lanjutkan dengan Google";
        }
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
        accountApi?.Dispose();
        accountApi = null;
        accountHostIdentity = null;
        accountControllerIdentity = null;
        accountHostDevice = null;
        devicesCard.Visible = false;
        welcomeCard.Visible = true;
        devicesList.Items.Clear();
        connectedDevicesMenu.Controls.Clear();
        pageTitle.Text = "Get Started";
        selectedDeviceName.Text = "Pilih perangkat";
        devicePreviewStatus.Text = "Pratinjau layar belum aktif.\nPilih Mode tampilan untuk meminta sesi ke perangkat Host; Host harus menyetujui.";
        moreToolsButton.Enabled = false;
        viewModeButton.Enabled = false;
        accountStatus.Text = "Belum masuk";
        RebuildAccountActions();
        return Task.CompletedTask;
    }

    private void RebuildAccountActions()
    {
        accountActions.Controls.Clear();
        accountActions.Controls.Add(sidebarGoogleButton);
        accountActions.Controls.Add(CreateButton(
            "Buat akun dengan Email",
            210,
            async (_, _) => await OpenAccountAsync(createAccount: true)));
        accountActions.Controls.Add(CreateButton(
            "Masuk dengan Email",
            210,
            async (_, _) => await OpenAccountAsync(createAccount: false)));
    }

    private async Task RefreshDevicesAsync()
    {
        if (accountApi is null)
        {
            return;
        }

        refreshDevicesButton.Enabled = false;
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
        finally
        {
            refreshDevicesButton.Enabled = true;
        }
    }

    private void DisplayDevices(IReadOnlyList<RemoteApiClient.DeviceResponse> devices)
    {
        devicesList.BeginUpdate();
        devicesList.Items.Clear();
        connectedDevicesMenu.Controls.Clear();
        foreach (var device in devices.OrderBy(device => device.Name, StringComparer.OrdinalIgnoreCase))
        {
            var role = device.Name.EndsWith(" (Host)", StringComparison.OrdinalIgnoreCase)
                ? "Host"
                : device.Name.EndsWith(" (Controller)", StringComparison.OrdinalIgnoreCase)
                    ? "Controller"
                    : "Perangkat";
            var item = new ListViewItem(device.Name);
            item.SubItems.Add(role);
            item.SubItems.Add(device.LastSeenAt.ToLocalTime().ToString("g"));
            item.Tag = device;
            devicesList.Items.Add(item);

            var deviceButton = CreateButton(
                device.Name,
                210,
                (_, _) => SelectDevice(device));
            deviceButton.TextAlign = ContentAlignment.MiddleLeft;
            deviceButton.ContextMenuStrip = IsRemoteHostDevice(device)
                ? CreateMoreToolsMenu(device)
                : null;
            connectedDevicesMenu.Controls.Add(deviceButton);
        }
        devicesList.EndUpdate();
        devicesSummary.Text = devices.Count == 0
            ? "Belum ada perangkat terdaftar di akun ini."
            : $"{devices.Count} identitas perangkat terdaftar. Status online langsung belum tersedia.";
        if (devicesList.Items.Count > 0)
        {
            devicesList.Items[0].Selected = true;
            devicesList.Select();
        }
        else
        {
            selectedDeviceName.Text = "Belum ada perangkat";
            devicePreviewStatus.Text = "Masuk dengan akun yang sama di komputer lain untuk mendaftarkan perangkat.";
            moreToolsButton.Enabled = false;
            viewModeButton.Enabled = false;
            connectedDevicesMenu.Controls.Add(CreateSectionLabel("Belum ada perangkat", 4, 4));
        }
    }

    private void SetAccountActionsEnabled(bool enabled)
    {
        foreach (Control control in accountActions.Controls)
        {
            control.Enabled = enabled &&
                (!ReferenceEquals(control, sidebarGoogleButton) ||
                 !string.IsNullOrWhiteSpace(googleClientId));
        }
    }

    private void ShowGetStarted()
    {
        content.AutoScrollPosition = Point.Empty;
        if (accountApi is not null && devicesList.Items.Count > 0)
        {
            devicesList.Items[0].Selected = true;
            content.ScrollControlIntoView(devicesCard);
        }
        else
        {
            pageTitle.Text = "Get Started";
        }
    }

    private void ShowDevices()
    {
        if (accountApi is null)
        {
            MessageBox.Show(this, "Masuk ke akun terlebih dahulu untuk melihat perangkat.",
                "Perangkat Saya", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        pageTitle.Text = "All Devices";
        content.ScrollControlIntoView(devicesCard);
    }

    private void OpenRemoteSupport()
    {
        using var support = new MainForm();
        support.ShowDialog(this);
    }

    private async Task OpenSelectedDeviceViewAsync()
    {
        if (devicesList.SelectedItems.Count > 0 &&
            devicesList.SelectedItems[0].Tag is RemoteApiClient.DeviceResponse device)
        {
            await RequestAccountSessionAsync(device);
        }
    }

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

        devicePreviewStatus.Text = "Mengirim permintaan. Konfirmasi harus diberikan di perangkat Host.";
        viewModeButton.Enabled = false;
        try
        {
            var session = await accountApi.RequestSessionAsync(device.Id, accountControllerIdentity);
            requestedAccountSessionId = session.Id;
            devicePreviewStatus.Text = session.Status == "Approved"
                ? "Perangkat ini dipercaya. Menghubungkan ke sesi tampilan…"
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
            viewModeButton.Enabled = IsHostDevice(device) && device.Id != accountHostDevice?.Id;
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
                    using var approval = new SessionApprovalDialog(pending);
                    var decision = approval.ShowDialog(this);
                    var approved = decision == DialogResult.Yes;
                    var result = await accountApi.DecideSessionAsync(
                        pending.Id,
                        accountHostIdentity.Fingerprint,
                        DeviceKeyRole.Host,
                        approved,
                        trustController: approved && approval.TrustController);
                    if (result.Status == "Approved")
                    {
                        StartAccountHostShare(pending.Id, pending.ControllerName);
                    }
                }
                catch (RemoteApiException ex)
                {
                    accountStatus.Text = $"Permintaan sesi tidak dapat diproses: {ex.Message}";
                }
                catch (HttpRequestException ex)
                {
                    accountStatus.Text = $"Server tidak tersedia saat memproses permintaan: {ex.Message}";
                }
                catch (TaskCanceledException ex)
                {
                    accountStatus.Text = $"Waktu persetujuan sesi habis: {ex.Message}";
                }
                finally
                {
                    promptedAccountSessions.Remove(pending.Id);
                }
            }
        }
        catch (RemoteApiException ex)
        {
            accountStatus.Text = $"Tidak dapat memeriksa permintaan Host: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            accountStatus.Text = $"Server tidak tersedia saat memeriksa permintaan Host: {ex.Message}";
        }
        catch (TaskCanceledException)
        {
            accountStatus.Text = "Pemeriksaan permintaan Host melewati batas waktu.";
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
        }
        catch (RemoteApiException ex)
        {
            accountStatus.Text = $"Could not check trusted sessions: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            accountStatus.Text = $"Server unavailable while checking trusted sessions: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            accountStatus.Text = $"Checking trusted sessions timed out: {ex.Message}";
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
                accountViewer = new ScreenViewerForm(accountApi, accountControllerIdentity, sessionId.Value);
                accountViewer.FormClosed += async (_, _) =>
                {
                    accountViewer = null;
                    if (!accountClosing)
                    {
                        await EndAccountControllerSessionAsync(sessionId.Value);
                    }

                    activeControllerSessionId = null;
                    if (!accountClosing)
                    {
                        devicePreviewStatus.Text = "Sesi tampilan berakhir. Pilih Mode tampilan untuk menyambung lagi.";
                        UpdateSelectedDevice();
                    }
                };
                accountViewer.Show(this);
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
                UpdateSelectedDevice();
            }
            else if (session.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                requestedAccountSessionId = null;
                devicePreviewStatus.Text = "Permintaan sesi kedaluwarsa sebelum disetujui.";
                UpdateSelectedDevice();
            }
        }
        catch (RemoteApiException ex)
        {
            requestedAccountSessionId = null;
            devicePreviewStatus.Text = $"Tidak dapat memeriksa sesi: {ex.Message}";
            UpdateSelectedDevice();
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

    private void StartAccountHostShare(Guid sessionId, string controllerName)
    {
        if (accountHostIdentity is null || accountShareCancellations.ContainsKey(sessionId))
        {
            return;
        }

        var cancellation = new CancellationTokenSource();
        accountShareCancellations.Add(sessionId, cancellation);
        accountShareTasks.Add(sessionId, RunAccountHostShareAsync(sessionId, controllerName, cancellation));
    }

    private async Task RunAccountHostShareAsync(
        Guid sessionId,
        string controllerName,
        CancellationTokenSource cancellation)
    {
        using var notice = new HostScreenShareForm(controllerName, cancellation.Cancel);
        try
        {
            if (accountApi is null || accountHostIdentity is null)
            {
                return;
            }

            notice.Show(this);
            var socket = await accountApi.ConnectScreenAsync(
                sessionId,
                accountHostIdentity,
                DeviceKeyRole.Host,
                cancellation.Token);
            using var connection = new HostShareConnection(socket);
            notice.AttachConnection(connection);
            using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            var receiveTask = connection.ReceiveAsync(sessionCancellation.Token);
            notice.SetStatus("Terhubung · tutup jendela ini untuk menghentikan sesi.");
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
            accountStatus.Text = $"Sesi Host ditolak: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            accountStatus.Text = $"Server tidak tersedia untuk sesi Host: {ex.Message}";
        }
        catch (WebSocketException ex)
        {
            if (!cancellation.IsCancellationRequested)
            {
                accountStatus.Text = $"Sesi Host terputus: {ex.Message}";
            }
        }
        catch (TaskCanceledException ex)
        {
            accountStatus.Text = $"Koneksi sesi Host melewati batas waktu: {ex.Message}";
        }
        catch (InvalidOperationException ex)
        {
            accountStatus.Text = $"Berbagi layar gagal: {ex.Message}";
        }
        finally
        {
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
                    accountStatus.Text = $"Sesi Host tidak dapat diakhiri dengan bersih: {ex.Message}";
                }
                catch (HttpRequestException ex)
                {
                    accountStatus.Text = $"Server tidak tersedia saat mengakhiri sesi Host: {ex.Message}";
                }
                catch (TaskCanceledException)
                {
                    accountStatus.Text = "Pengakhiran sesi Host melewati batas waktu.";
                }
            }

            accountShareCancellations.Remove(sessionId);
            accountShareTasks.Remove(sessionId);
            cancellation.Dispose();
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

    private async Task CloseAccountSessionsAsync(FormClosingEventArgs e)
    {
        if (e.Cancel)
        {
            return;
        }

        if (accountClosing)
        {
            return;
        }

        accountClosing = true;
        accountSessionTimer.Stop();
        var controllerSessionId = activeControllerSessionId ?? requestedAccountSessionId;
        foreach (var cancellation in accountShareCancellations.Values)
        {
            cancellation.Cancel();
        }

        if (controllerSessionId is null && accountShareTasks.Count == 0)
        {
            return;
        }

        e.Cancel = true;
        Enabled = false;
        accountViewer?.Close();
        try
        {
            if (controllerSessionId is not null)
            {
                await EndAccountControllerSessionAsync(controllerSessionId.Value);
            }

            await Task.WhenAll(accountShareTasks.Values.ToArray());
        }
        finally
        {
            accountApi?.Dispose();
            accountApi = null;
            exitRequested = true;
            Close();
        }
    }

    private void SelectDevice(RemoteApiClient.DeviceResponse device)
    {
        content.ScrollControlIntoView(devicesCard);
        foreach (ListViewItem item in devicesList.Items)
        {
            if (item.Tag is RemoteApiClient.DeviceResponse listedDevice &&
                listedDevice.Id == device.Id)
            {
                item.Selected = true;
                devicesList.Select();
                break;
            }
        }
        UpdateSelectedDevice();
    }

    private void UpdateSelectedDevice()
    {
        if (devicesList.SelectedItems.Count == 0 ||
            devicesList.SelectedItems[0].Tag is not RemoteApiClient.DeviceResponse device)
        {
            moreToolsButton.Enabled = false;
            viewModeButton.Enabled = false;
            moreToolsButton.ContextMenuStrip = null;
            devicesList.ContextMenuStrip = null;
            return;
        }

        selectedDeviceName.Text = device.Name;
        pageTitle.Text = device.Name;
        var canView = IsRemoteHostDevice(device);
        devicePreviewStatus.Text = canView
            ? "Perangkat terdaftar; status online langsung belum tersedia.\n" +
              "Pilih Mode tampilan untuk meminta sesi. Host harus menyetujui."
            : device.Id == accountHostDevice?.Id
                ? "Ini adalah Host pada perangkat ini.\nPilih Host dari komputer lain untuk memulai sesi."
                : "More Tools hanya tersedia untuk perangkat berperan sebagai Host.";
        moreToolsButton.Enabled = canView;
        viewModeButton.Enabled = canView;
        var menu = canView ? CreateMoreToolsMenu(device) : null;
        moreToolsButton.ContextMenuStrip = menu;
        devicesList.ContextMenuStrip = menu;
    }

    private void OpenMoreToolsForSelection()
    {
        if (!moreToolsButton.Enabled ||
            devicesList.SelectedItems.Count == 0 ||
            devicesList.ContextMenuStrip is not ContextMenuStrip menu)
        {
            return;
        }

        menu.Show(moreToolsButton, new Point(0, moreToolsButton.Height));
    }

    private ContextMenuStrip CreateMoreToolsMenu(RemoteApiClient.DeviceResponse device)
    {
        var menu = new ContextMenuStrip();
        var viewMode = new ToolStripMenuItem("Mode tampilan")
        {
            Enabled = IsRemoteHostDevice(device) &&
                accountApi is not null &&
                accountControllerIdentity is not null,
        };
        viewMode.Click += async (_, _) => await RequestAccountSessionAsync(device);
        menu.Items.Add(viewMode);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(CreateUnavailableMenuItem("Transfer file"));
        menu.Items.Add(CreateUnavailableMenuItem("Terminal"));
        menu.Items.Add(CreateUnavailableMenuItem("Port forwarding"));
        menu.Items.Add(CreateUnavailableMenuItem("Wake-on-LAN"));
        menu.Items.Add(CreateUnavailableMenuItem("Restart"));
        menu.Items.Add(CreateUnavailableMenuItem("Matikan perangkat"));
        menu.Tag = device.Id;
        return menu;
    }

    private static bool IsHostDevice(RemoteApiClient.DeviceResponse device) =>
        device.Name.EndsWith(" (Host)", StringComparison.OrdinalIgnoreCase);

    private bool IsRemoteHostDevice(RemoteApiClient.DeviceResponse device) =>
        IsHostDevice(device) && device.Id != accountHostDevice?.Id;

    private ContextMenuStrip CreateApplicationMenu()
    {
        var menu = new ContextMenuStrip { Width = 205 };
        menu.Items.Add("Settings", null, (_, _) => ShowSettings());
        menu.Items.Add("Help & Feedback", null, (_, _) => ShowHelpAndFeedback());
        menu.Items.Add("Contact Us", null, (_, _) => OpenContactPage());
        menu.Items.Add("About", null, (_, _) => ShowAbout());
        menu.Items.Add(new ToolStripSeparator());
        updateMenuItem.Click += async (_, _) => await CheckForUpdatesAsync();
        menu.Items.Add(updateMenuItem);
        return menu;
    }

    private void ShowSettings()
    {
        using var settings = new SettingsForm(preferences);
        var result = settings.ShowDialog(this);
        if (result == DialogResult.Retry)
        {
            if (settings.RequestedAction == SettingsNavigationAction.ManageTrustedControllers)
            {
                ShowTrustedControllers();
            }
            else if (settings.RequestedAction == SettingsNavigationAction.OpenRemoteSupport)
            {
                OpenRemoteSupport();
            }

            return;
        }

        if (result != DialogResult.OK)
        {
            return;
        }

        var updatedPreferences = settings.Preferences;
        try
        {
            updatedPreferences.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not save settings.\n\n{ex.Message}",
                "Settings error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        try
        {
            if (updatedPreferences.StartWithWindows != preferences.StartWithWindows)
            {
                AppPreferences.SetStartWithWindows(updatedPreferences.StartWithWindows);
            }
        }
        catch (Exception ex) when (
            ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            updatedPreferences.StartWithWindows = preferences.StartWithWindows;
            try
            {
                updatedPreferences.Save();
            }
            catch (Exception saveException) when (saveException is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this,
                    $"Could not update the Windows startup setting, and the settings file could not be restored.\n\n" +
                    $"{ex.Message}\n\n{saveException.Message}",
                    "Settings error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            MessageBox.Show(this, $"Could not update the Windows startup setting.\n\n{ex.Message}",
                "Settings error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        try
        {
            AppPreferences.SetKeepComputerAwake(updatedPreferences.KeepComputerAwake);
        }
        catch (Win32Exception ex)
        {
            MessageBox.Show(this, $"Could not apply the keep-awake setting.\n\n{ex.Message}",
                "Settings warning", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            updatedPreferences.KeepComputerAwake = preferences.KeepComputerAwake;
            try
            {
                updatedPreferences.Save();
            }
            catch (Exception saveException) when (saveException is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, $"Could not restore the previous keep-awake setting.\n\n{saveException.Message}",
                    "Settings error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        preferences = updatedPreferences;
    }

    private void ShowTrustedControllers()
    {
        if (accountApi is null || accountHostIdentity is null)
        {
            MessageBox.Show(this,
                "Sign in to manage trusted Controllers for this Host.",
                "Trusted Controllers",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        using var trustedDevices = new TrustedDevicesForm(accountApi, accountHostIdentity);
        trustedDevices.ShowDialog(this);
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
    }

    private void EnsureTrayIcon()
    {
        if (trayIcon is not null)
        {
            trayIcon.Visible = true;
            return;
        }

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Nexa Remote", null, (_, _) => RestoreFromTray());
        menu.Items.Add("Exit", null, (_, _) =>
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
    }

    private void ShowHelpAndFeedback()
    {
        MessageBox.Show(
            this,
            "Screen viewing: choose a remote Host device, select Mode tampilan, then approve the request on the Host.\n\n" +
            "Login-free support: open Start Session and enter the Host Device ID and temporary verification code.\n\n" +
            "For feedback, use Contact Us.",
            "Help & Feedback",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private void OpenContactPage()
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://cslink.web.id/") { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            MessageBox.Show(this, $"Could not open the contact page.\n{ex.Message}",
                "Contact Us", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(this, $"Could not open the contact page.\n{ex.Message}",
                "Contact Us", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ShowAbout()
    {
        MessageBox.Show(
            this,
            $"Nexa Remote\nVersion {Application.ProductVersion}\nBuild {AppBuildInfo.BuildNumber}\n\nRemote access for Windows devices.",
            "About Nexa Remote",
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
        try
        {
            using var updateClient = new AppUpdateClient();
            var update = await updateClient.CheckAsync(AppBuildInfo.BuildNumber);
            if (update is null)
            {
                updateMenuItem.Text = "Check for updates";
                if (!automatic)
                {
                    MessageBox.Show(
                        this,
                        $"Nexa Remote is up to date (build {AppBuildInfo.BuildNumber}).",
                        "Check for updates",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }

                return;
            }

            updateMenuItem.Text = $"Update available (build {update.BuildNumber})";
            var confirmation = MessageBox.Show(
                this,
                $"A newer build is available.\n\n" +
                $"Current build: {AppBuildInfo.BuildNumber}\n" +
                $"New build: {update.BuildNumber} ({update.Version})\n\n" +
                $"Release notes:\n{update.ReleaseNotes}\n\n" +
                "The installer is not Authenticode-signed. Windows may show an unverified-publisher warning. " +
                "Continue only if you trust cslink.web.id.\n\nDownload and open the installer?",
                "Nexa Remote update available",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);
            if (confirmation != DialogResult.Yes)
            {
                return;
            }

            var installerPath = await updateClient.DownloadInstallerAsync(update);
            var installer = Process.Start(new ProcessStartInfo(installerPath) { UseShellExecute = true });
            if (installer is null)
            {
                throw new InvalidOperationException("Windows did not start the update installer.");
            }
        }
        catch (RemoteApiException ex)
        {
            ShowUpdateError($"Could not check for updates.\n\n{ex.Message}", automatic);
        }
        catch (HttpRequestException ex)
        {
            ShowUpdateError($"Could not reach the update service.\n\n{ex.Message}", automatic);
        }
        catch (TaskCanceledException ex)
        {
            ShowUpdateError($"The update request timed out.\n\n{ex.Message}", automatic);
        }
        catch (InvalidDataException ex)
        {
            ShowUpdateError($"The update package could not be verified.\n\n{ex.Message}", automatic);
        }
        catch (IOException ex)
        {
            ShowUpdateError($"Could not save the update installer.\n\n{ex.Message}", automatic);
        }
        catch (UnauthorizedAccessException ex)
        {
            ShowUpdateError($"Access was denied while saving the update installer.\n\n{ex.Message}", automatic);
        }
        catch (Win32Exception ex)
        {
            ShowUpdateError($"Windows could not start the update installer.\n\n{ex.Message}", automatic);
        }
        catch (InvalidOperationException ex)
        {
            ShowUpdateError($"The update could not be started.\n\n{ex.Message}", automatic);
        }
        finally
        {
            updateCheckRunning = false;
        }
    }

    private void ShowUpdateError(string message, bool automatic)
    {
        updateMenuItem.Text = "Update check unavailable";
        if (!automatic)
        {
            MessageBox.Show(this, message, "Update error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static ToolStripMenuItem CreateUnavailableMenuItem(string name) =>
        new($"{name} (belum tersedia)") { Enabled = false };

    private static Panel CreateCard(int width, int height) => new()
    {
        BackColor = Color.White,
        BorderStyle = BorderStyle.FixedSingle,
        Margin = new Padding(0, 0, 0, 14),
        Size = new Size(width, height),
    };

    private static Label CreateTitle(string text, int x, int y) => new()
    {
        AutoSize = true,
        Font = new Font("Segoe UI Semibold", 13, FontStyle.Bold),
        ForeColor = Color.FromArgb(32, 40, 58),
        Location = new Point(x, y),
        Text = text,
    };

    private static Label CreateSectionLabel(string text, int x, int y) => new()
    {
        AutoSize = true,
        ForeColor = Color.FromArgb(112, 121, 139),
        Location = new Point(x, y),
        Text = text,
    };

    private static Button CreateNavigationButton(
        string text,
        int y,
        bool isSelected,
        EventHandler onClick)
    {
        var button = new Button
        {
            BackColor = isSelected ? Color.FromArgb(222, 234, 244) : Color.Transparent,
            FlatStyle = FlatStyle.Flat,
            ForeColor = isSelected ? Color.FromArgb(40, 91, 150) : Color.FromArgb(32, 40, 58),
            Location = new Point(8, y),
            Size = new Size(228, 40),
            Text = $"    {text}",
            TextAlign = ContentAlignment.MiddleLeft,
            UseVisualStyleBackColor = false,
        };
        button.FlatAppearance.BorderSize = 0;
        button.Click += onClick;
        return button;
    }

    private static Button CreateButton(
        string text,
        int width,
        EventHandler onClick,
        Point? location = null)
    {
        var button = new Button
        {
            Location = location ?? Point.Empty,
            Size = new Size(width, 36),
            Text = text,
        };
        button.Click += onClick;
        return button;
    }

    private static Button CreateDisabledButton(string text, int width, Point location)
    {
        var button = CreateButton(text, width, (_, _) => { }, location);
        button.Enabled = false;
        return button;
    }
}
