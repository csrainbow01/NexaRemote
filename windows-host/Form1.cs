using System.Security.Cryptography;
using System.Net.Http;
using NexaRemote.Windows.Shared;

namespace NexaRemote.Host;

public partial class Form1 : Form
{
    private readonly Label identityValue;
    private readonly Label identityStatus;
    private readonly Label accountStatus;
    private readonly Label requestStatus;
    private readonly Button loginButton;
    private readonly Button approveButton;
    private readonly Button rejectButton;
    private readonly ListBox pendingRequests;
    private readonly System.Windows.Forms.Timer sessionTimer;
    private DeviceIdentity? identity;
    private RemoteApiClient? api;
    private bool polling;

    public Form1()
    {
        InitializeComponent();
        Text = "Nexa Remote Host";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(620, 600);
        ClientSize = new Size(720, 700);
        BackColor = Color.FromArgb(245, 247, 251);
        Font = new Font("Segoe UI", 10);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Padding = new Padding(28),
            RowCount = 5,
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 92));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 136));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        Controls.Add(root);

        root.Controls.Add(new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI Semibold", 22, FontStyle.Bold),
            ForeColor = Color.FromArgb(32, 40, 58),
            Text = "Nexa Remote Host",
            TextAlign = ContentAlignment.MiddleLeft,
        }, 0, 0);

        var statusCard = CreateCard();
        statusCard.Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold),
            ForeColor = Color.FromArgb(145, 100, 34),
            Location = new Point(18, 14),
            Text = "●  Persetujuan sesi aktif · desktop belum tersedia",
        });
        statusCard.Controls.Add(new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(18, 43),
            Text = "Login untuk menerima permintaan sesi; berbagi layar belum tersedia.",
        });
        accountStatus = new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(410, 18),
            Text = "Belum login",
        };
        statusCard.Controls.Add(accountStatus);
        loginButton = new Button
        {
            Location = new Point(465, 49),
            Size = new Size(160, 30),
            Text = "Masuk / buat akun",
        };
        loginButton.Click += async (_, _) => await LoginAsync();
        statusCard.Controls.Add(loginButton);
        root.Controls.Add(statusCard, 0, 1);

        var identityCard = CreateCard();
        identityCard.Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold),
            ForeColor = Color.FromArgb(40, 49, 69),
            Location = new Point(18, 13),
            Text = "Identitas perangkat",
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
            Text = "Kunci privat akan disimpan oleh Windows dan tidak diekspor.",
        };
        identityCard.Controls.Add(identityValue);
        identityCard.Controls.Add(identityStatus);
        root.Controls.Add(identityCard, 0, 2);

        var requestCard = CreateCard();
        requestCard.Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold),
            ForeColor = Color.FromArgb(40, 49, 69),
            Location = new Point(18, 13),
            Text = "Persetujuan sesi",
        });
        requestCard.Controls.Add(new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(18, 44),
            MaximumSize = new Size(600, 0),
            Text = "Permintaan masuk ditampilkan di bawah. Setujui hanya perangkat yang Anda kenali.",
        });

        pendingRequests = new ListBox
        {
            Enabled = false,
            Location = new Point(18, 72),
            Size = new Size(600, 80),
        };
        requestCard.Controls.Add(pendingRequests);
        approveButton = new Button
        {
            Enabled = false,
            Location = new Point(18, 160),
            Size = new Size(130, 32),
            Text = "Setujui",
        };
        approveButton.Click += async (_, _) => await DecideSessionAsync(approved: true);
        rejectButton = new Button
        {
            Enabled = false,
            Location = new Point(158, 160),
            Size = new Size(130, 32),
            Text = "Tolak",
        };
        rejectButton.Click += async (_, _) => await DecideSessionAsync(approved: false);
        requestStatus = new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(18, 202),
            Text = "Login untuk memeriksa permintaan sesi.",
        };
        pendingRequests.SelectedIndexChanged += (_, _) =>
        {
            var selected = pendingRequests.SelectedItem is RemoteApiClient.PendingSessionResponse;
            approveButton.Enabled = selected;
            rejectButton.Enabled = selected;
        };
        requestCard.Controls.Add(approveButton);
        requestCard.Controls.Add(rejectButton);
        requestCard.Controls.Add(requestStatus);
        root.Controls.Add(requestCard, 0, 3);

        root.Controls.Add(new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(130, 139, 156),
            Text = "Windows host · Persetujuan sesi saja; berbagi layar belum tersedia",
            TextAlign = ContentAlignment.MiddleLeft,
        }, 0, 4);

        sessionTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        sessionTimer.Tick += async (_, _) => await PollRequestsAsync();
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
            identity = DeviceIdentity.LoadOrCreate(DeviceKeyRole.Host);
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
        pendingRequests.Items.Clear();
        pendingRequests.Enabled = false;
        approveButton.Enabled = false;
        rejectButton.Enabled = false;
        api?.Dispose();
        api = null;
        try
        {
            api = new RemoteApiClient();
            var credentials = dialog.Credentials;
            await api.LoginAsync(credentials.Email, credentials.Password, credentials.CreateAccount);
            await api.RegisterDeviceAsync(
                Environment.MachineName,
                DeviceKeyRole.Host,
                identity);
            accountStatus.Text = $"Login sebagai {credentials.Email}";
            loginButton.Text = "Ganti akun";
            sessionTimer.Start();
            await PollRequestsAsync();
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

    private async Task PollRequestsAsync()
    {
        if (polling || api is null || identity is null)
        {
            return;
        }

        polling = true;
        try
        {
            var pending = await api.GetPendingSessionsAsync(identity.Fingerprint);
            var selectedId = (pendingRequests.SelectedItem as RemoteApiClient.PendingSessionResponse)?.Id;
            pendingRequests.BeginUpdate();
            pendingRequests.Items.Clear();
            foreach (var request in pending)
            {
                pendingRequests.Items.Add(request);
                if (request.Id == selectedId)
                {
                    pendingRequests.SelectedItem = request;
                }
            }
            pendingRequests.EndUpdate();
            pendingRequests.Enabled = pendingRequests.Items.Count > 0;
            approveButton.Enabled = pendingRequests.SelectedItem is RemoteApiClient.PendingSessionResponse;
            rejectButton.Enabled = approveButton.Enabled;
            requestStatus.Text = pending.Count == 0
                ? "Tidak ada permintaan sesi yang menunggu."
                : $"{pending.Count} permintaan menunggu persetujuan Anda.";
        }
        catch (RemoteApiException ex)
        {
            requestStatus.Text = $"Gagal memeriksa permintaan: {ex.Message}";
            if (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                sessionTimer.Stop();
                accountStatus.Text = "Login kedaluwarsa — masuk kembali.";
            }
        }
        catch (HttpRequestException ex)
        {
            requestStatus.Text = $"Server tidak terjangkau: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            requestStatus.Text = $"Batas waktu memeriksa permintaan: {ex.Message}";
        }
        finally
        {
            polling = false;
        }
    }

    private async Task DecideSessionAsync(bool approved)
    {
        if (api is null ||
            pendingRequests.SelectedItem is not RemoteApiClient.PendingSessionResponse request)
        {
            return;
        }

        approveButton.Enabled = false;
        rejectButton.Enabled = false;
        try
        {
            if (identity is null)
            {
                return;
            }

            var session = await api.DecideSessionAsync(
                request.Id,
                identity.Fingerprint,
                DeviceKeyRole.Host,
                approved);
            requestStatus.Text = approved
                ? "Persetujuan tercatat. Streaming layar belum diimplementasikan."
                : "Permintaan sesi ditolak.";
            pendingRequests.Items.Remove(request);
            requestStatus.AccessibleDescription = $"Status permintaan: {session.Status}";
        }
        catch (RemoteApiException ex)
        {
            requestStatus.Text = $"Keputusan gagal: {ex.Message}";
            await PollRequestsAsync();
        }
        catch (HttpRequestException ex)
        {
            requestStatus.Text = $"Server tidak terjangkau: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            requestStatus.Text = $"Batas waktu menyimpan keputusan: {ex.Message}";
        }
    }
}
