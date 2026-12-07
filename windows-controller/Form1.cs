using System.Security.Cryptography;
using System.Net.Http;
using NexaRemote.Windows.Shared;

namespace NexaRemote.Controller;

public partial class Form1 : Form
{
    private readonly Label identityValue;
    private readonly Label identityStatus;
    private readonly Label accountStatus;
    private readonly Label connectionStatus;
    private readonly Button loginButton;
    private readonly Button refreshDevicesButton;
    private readonly Button requestButton;
    private readonly ComboBox hostDevices;
    private readonly System.Windows.Forms.Timer sessionTimer;
    private DeviceIdentity? identity;
    private RemoteApiClient? api;
    private Guid? requestedSessionId;
    private bool polling;

    public Form1()
    {
        InitializeComponent();
        Text = "Nexa Remote Controller";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(640, 560);
        ClientSize = new Size(760, 650);
        BackColor = Color.FromArgb(245, 247, 251);
        Font = new Font("Segoe UI", 10);

        var root = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Dock = DockStyle.Top,
            Padding = new Padding(28),
            RowCount = 6,
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 92));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 132));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 132));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 132));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        Controls.Add(root);

        root.Controls.Add(new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI Semibold", 22, FontStyle.Bold),
            ForeColor = Color.FromArgb(32, 40, 58),
            Text = "Nexa Remote",
            TextAlign = ContentAlignment.MiddleLeft,
        }, 0, 0);

        var statusCard = CreateCard();
        statusCard.Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold),
            ForeColor = Color.FromArgb(145, 100, 34),
            Location = new Point(18, 14),
            Text = "●  Login tersedia · desktop jarak jauh belum aktif",
        });
        statusCard.Controls.Add(new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(18, 43),
            Text = "Controller Windows · sesi memerlukan persetujuan host",
        });
        root.Controls.Add(statusCard, 0, 1);

        var accountCard = CreateCard();
        accountCard.Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold),
            ForeColor = Color.FromArgb(40, 49, 69),
            Location = new Point(18, 14),
            Text = "Akun",
        });
        accountCard.Controls.Add(new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(18, 45),
            Text = "Login ke server akun Nexa Remote.",
        });
        accountStatus = new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(400, 18),
            Text = "Belum login",
        };
        accountCard.Controls.Add(accountStatus);
        loginButton = new Button
        {
            Location = new Point(18, 79),
            Size = new Size(150, 32),
            Text = "Masuk / buat akun",
        };
        loginButton.Click += async (_, _) => await LoginAsync();
        accountCard.Controls.Add(loginButton);
        root.Controls.Add(accountCard, 0, 2);

        var identityCard = CreateCard();
        identityCard.Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold),
            ForeColor = Color.FromArgb(40, 49, 69),
            Location = new Point(18, 13),
            Text = "Identitas controller",
        });
        identityValue = new Label
        {
            AutoSize = true,
            Font = new Font("Consolas", 9),
            ForeColor = Color.FromArgb(84, 99, 130),
            Location = new Point(18, 45),
            Text = "Membuat kunci perangkat lokal...",
        };
        identityStatus = new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(18, 78),
            Text = "Kunci privat disimpan oleh Windows dan tidak diekspor.",
        };
        identityCard.Controls.Add(identityValue);
        identityCard.Controls.Add(identityStatus);
        root.Controls.Add(identityCard, 0, 3);

        var devicesCard = CreateCard();
        devicesCard.Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold),
            ForeColor = Color.FromArgb(40, 49, 69),
            Location = new Point(18, 14),
            Text = "Perangkat host",
        });
        devicesCard.Controls.Add(new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(18, 42),
            Text = "Host lain yang terdaftar pada akun yang sama:",
        });
        hostDevices = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Enabled = false,
            Location = new Point(18, 70),
            Size = new Size(300, 30),
        };
        devicesCard.Controls.Add(hostDevices);
        refreshDevicesButton = new Button
        {
            Enabled = false,
            Location = new Point(490, 69),
            Size = new Size(92, 32),
            Text = "Muat ulang",
        };
        refreshDevicesButton.Click += async (_, _) => await ReloadDevicesAsync();
        devicesCard.Controls.Add(refreshDevicesButton);
        requestButton = new Button
        {
            Enabled = false,
            Location = new Point(330, 69),
            Size = new Size(152, 32),
            Text = "Minta persetujuan host",
        };
        requestButton.Click += async (_, _) => await RequestSessionAsync();
        devicesCard.Controls.Add(requestButton);
        connectionStatus = new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(18, 105),
            Text = "Login dan pilih host untuk meminta sesi.",
        };
        devicesCard.Controls.Add(connectionStatus);
        root.Controls.Add(devicesCard, 0, 4);

        root.Controls.Add(new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(130, 139, 156),
            Text = "Windows Controller · berbagi layar belum tersedia",
            TextAlign = ContentAlignment.MiddleLeft,
        }, 0, 5);

        var scrollContainer = new Panel
        {
            AutoScroll = true,
            Dock = DockStyle.Fill,
        };
        Controls.Add(scrollContainer);
        scrollContainer.Controls.Add(root);

        sessionTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        sessionTimer.Tick += async (_, _) => await PollSessionAsync();
        FormClosed += (_, _) =>
        {
            sessionTimer.Stop();
            sessionTimer.Dispose();
            api?.Dispose();
        };
        LoadIdentity();
    }

    private static Panel CreateCard() => new()
    {
        BackColor = Color.White,
        BorderStyle = BorderStyle.FixedSingle,
        Dock = DockStyle.Fill,
        Margin = new Padding(0, 0, 0, 12),
    };

    private void LoadIdentity()
    {
        try
        {
            identity = DeviceIdentity.LoadOrCreate(DeviceKeyRole.Controller);
            identityValue.Text = identity.Fingerprint;
            identityStatus.Text = "Kunci ECDSA perangkat tersimpan di Windows CNG.";
        }
        catch (CryptographicException ex)
        {
            identityValue.Text = "Identitas perangkat tidak tersedia.";
            identityStatus.Text = $"Windows gagal membuka kunci perangkat: {ex.Message}";
            identityStatus.ForeColor = Color.FromArgb(176, 63, 63);
        }
        catch (PlatformNotSupportedException ex)
        {
            identityValue.Text = "Identitas perangkat tidak tersedia.";
            identityStatus.Text = $"Penyimpanan kunci ini memerlukan Windows: {ex.Message}";
            identityStatus.ForeColor = Color.FromArgb(176, 63, 63);
        }
    }

    private async Task LoginAsync()
    {
        using var dialog = new AccountLoginDialog();
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        if (identity is null)
        {
            MessageBox.Show(this, "Identitas perangkat belum tersedia.", "Login gagal",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        loginButton.Enabled = false;
        accountStatus.Text = "Menghubungkan ke server…";
        sessionTimer.Stop();
        requestedSessionId = null;
        hostDevices.Items.Clear();
        hostDevices.Enabled = false;
        refreshDevicesButton.Enabled = false;
        requestButton.Enabled = false;
        api?.Dispose();
        api = null;
        try
        {
            api = new RemoteApiClient();
            var credentials = dialog.Credentials;
            await api.LoginAsync(credentials.Email, credentials.Password, credentials.CreateAccount);
            await api.RegisterDeviceAsync(
                Environment.MachineName,
                DeviceKeyRole.Controller,
                identity);
            accountStatus.Text = $"Login sebagai {credentials.Email}";
            loginButton.Text = "Ganti akun";
            refreshDevicesButton.Enabled = true;
            await RefreshDevicesAsync();
            sessionTimer.Start();
        }
        catch (RemoteApiException ex)
        {
            accountStatus.Text = "Login gagal";
            MessageBox.Show(this, ex.Message, "Login gagal",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (HttpRequestException ex)
        {
            accountStatus.Text = "Server tidak terjangkau";
            MessageBox.Show(this,
                $"Tidak dapat terhubung ke server Nexa Remote.\n{ex.Message}",
                "Server tidak tersedia", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (TaskCanceledException ex)
        {
            accountStatus.Text = "Server tidak merespons";
            MessageBox.Show(this, $"Permintaan ke server melewati batas waktu.\n{ex.Message}",
                "Server tidak tersedia", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            loginButton.Enabled = true;
        }
    }

    private async Task RefreshDevicesAsync()
    {
        if (api is null || identity is null)
        {
            return;
        }

        var devices = await api.GetDevicesAsync(identity);
        hostDevices.BeginUpdate();
        hostDevices.Items.Clear();
        foreach (var device in devices)
        {
            hostDevices.Items.Add(device);
        }
        if (hostDevices.Items.Count > 0)
        {
            hostDevices.SelectedIndex = 0;
        }
        hostDevices.EndUpdate();
        hostDevices.Enabled = hostDevices.Items.Count > 0;
        requestButton.Enabled = hostDevices.Items.Count > 0 && requestedSessionId is null;
        connectionStatus.Text = hostDevices.Items.Count == 0
            ? "Daftarkan akun yang sama pada komputer host terlebih dahulu."
            : $"{hostDevices.Items.Count} host tersedia. Host harus menyetujui sebelum sesi dimulai.";
    }

    private async Task ReloadDevicesAsync()
    {
        refreshDevicesButton.Enabled = false;
        try
        {
            await RefreshDevicesAsync();
        }
        catch (RemoteApiException ex)
        {
            connectionStatus.Text = $"Gagal memuat host: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            connectionStatus.Text = $"Server tidak terjangkau: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            connectionStatus.Text = $"Batas waktu memuat host: {ex.Message}";
        }
        finally
        {
            refreshDevicesButton.Enabled = api?.IsAuthenticated == true;
        }
    }

    private async Task RequestSessionAsync()
    {
        if (api is null || identity is null ||
            hostDevices.SelectedItem is not RemoteApiClient.DeviceResponse host)
        {
            return;
        }

        requestButton.Enabled = false;
        try
        {
            var session = await api.RequestSessionAsync(host.Id, identity);
            requestedSessionId = session.Id;
            connectionStatus.Text = "Permintaan dikirim. Menunggu persetujuan manual di host…";
            sessionTimer.Start();
        }
        catch (RemoteApiException ex)
        {
            requestButton.Enabled = true;
            MessageBox.Show(this, ex.Message, "Permintaan sesi gagal",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (HttpRequestException ex)
        {
            requestButton.Enabled = true;
            MessageBox.Show(this, $"Tidak dapat menghubungi server.\n{ex.Message}",
                "Server tidak tersedia", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (TaskCanceledException ex)
        {
            requestButton.Enabled = true;
            MessageBox.Show(this, $"Permintaan ke server melewati batas waktu.\n{ex.Message}",
                "Server tidak tersedia", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async Task PollSessionAsync()
    {
        if (polling || api is null || requestedSessionId is null)
        {
            return;
        }

        polling = true;
        try
        {
            var session = await api.GetSessionAsync(requestedSessionId.Value);
            if (session.Status == "Approved")
            {
                sessionTimer.Stop();
                requestedSessionId = null;
                connectionStatus.Text = "Host menyetujui. Streaming layar belum diimplementasikan.";
            }
            else if (session.Status == "Rejected")
            {
                sessionTimer.Stop();
                requestedSessionId = null;
                connectionStatus.Text = "Host menolak permintaan sesi.";
                requestButton.Enabled = hostDevices.Items.Count > 0;
            }
            else if (session.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                sessionTimer.Stop();
                requestedSessionId = null;
                connectionStatus.Text = "Permintaan kedaluwarsa. Anda dapat meminta ulang.";
                requestButton.Enabled = hostDevices.Items.Count > 0;
            }
        }
        catch (RemoteApiException ex)
        {
            sessionTimer.Stop();
            connectionStatus.Text = "Status sesi tidak dapat diperiksa.";
            MessageBox.Show(this, ex.Message, "Pemeriksaan sesi gagal",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (HttpRequestException ex)
        {
            connectionStatus.Text = $"Server tidak terjangkau: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            connectionStatus.Text = $"Batas waktu memeriksa status sesi: {ex.Message}";
        }
        finally
        {
            polling = false;
        }
    }
}
