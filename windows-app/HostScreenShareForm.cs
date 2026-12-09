using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class HostScreenShareForm : Form
{
    private readonly Label shareStatus;
    private readonly Label controlStatus;
    private readonly Button controlButton;
    private readonly Action stop;
    private readonly Func<CancellationToken, Task>? trustController;
    private readonly Button? trustButton;
    private readonly Label? trustNote;
    private HostShareConnection? connection;
    private bool controlEnabled;
    private bool controlRequestPending;
    private bool trustRequestPending;
    private bool trustSaved;
    private NotifyIcon? controlTrayIcon;
    private ContextMenuStrip? controlTrayMenu;
    private ToolStripMenuItem? trustTrayItem;
    private Form? minimizedOwner;
    private FormWindowState ownerStateBeforeControl;

    public HostScreenShareForm(
        string controllerName,
        Action stop,
        Func<CancellationToken, Task>? trustController = null)
    {
        this.stop = stop;
        this.trustController = trustController;
        Text = "Nexa Remote - Berbagi Layar";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;
        ShowInTaskbar = true;
        ClientSize = new Size(520, 300);
        BackColor = Color.FromArgb(245, 247, 251);
        Font = AppFonts.Create(10f);

        Controls.Add(new Label
        {
            AutoSize = true,
            Font = AppFonts.CreateSemibold(12f),
            Location = new Point(20, 18),
            Text = "Berbagi layar sedang aktif",
        });
        Controls.Add(new Label
        {
            AutoSize = true,
            Location = new Point(20, 50),
            MaximumSize = new Size(480, 0),
            Text = $"Layar utama dibagikan kepada {controllerName}. Tutup jendela ini untuk menghentikannya.",
        });
        shareStatus = new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(84, 99, 130),
            Location = new Point(20, 92),
            Text = "Menghubungkan ke Controller…",
        };
        Controls.Add(shareStatus);

        Controls.Add(new Label
        {
            AutoSize = true,
            Font = AppFonts.CreateSemibold(10f),
            Location = new Point(20, 124),
            Text = "Kendali keyboard & mouse",
        });
        controlStatus = new Label
        {
            AutoSize = false,
            ForeColor = Color.FromArgb(84, 99, 130),
            Location = new Point(20, 146),
            Size = new Size(330, 44),
            Text = "Nonaktif. Controller hanya dapat melihat layar.",
        };
        Controls.Add(controlStatus);
        controlButton = new Button
        {
            Enabled = false,
            Location = new Point(360, 142),
            Size = new Size(140, 36),
            Text = "Izinkan kendali",
        };
        controlButton.Click += async (_, _) => await ToggleControlAsync();
        Controls.Add(controlButton);
        if (trustController is not null)
        {
            trustButton = new Button
            {
                Location = new Point(360, 196),
                Size = new Size(140, 34),
                Text = "Percayai Controller",
            };
            trustButton.Click += async (_, _) => await TrustControllerAsync();
            Controls.Add(trustButton);
            trustNote = new Label
            {
                AutoEllipsis = true,
                AutoSize = false,
                ForeColor = Color.FromArgb(22, 101, 52),
                Location = new Point(360, 232),
                Size = new Size(140, 14),
                Text = string.Empty,
                TextAlign = ContentAlignment.MiddleLeft,
            };
            Controls.Add(trustNote);
        }

        Controls.Add(new Label
        {
            AutoSize = false,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(20, 196),
            Size = new Size(330, 58),
            Text = "Izin hanya berlaku untuk sesi ini. Saat kendali aktif, jendela ini " +
                   "disembunyikan agar tidak menghalangi layar; buka kembali dari ikon tray.",
        });

        var stopButton = new Button
        {
            Location = new Point(360, 248),
            Size = new Size(140, 34),
            Text = "Hentikan",
        };
        stopButton.Click += (_, _) => Close();
        Controls.Add(stopButton);
        FormClosing += (_, _) => stop();
    }

    public void AttachConnection(HostShareConnection shareConnection)
    {
        connection = shareConnection;
        connection.ControlStateChanged += HandleControlStateChanged;
        connection.StatusMessage += HandleStatusMessage;
        controlButton.Enabled = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (connection is not null)
            {
                connection.ControlStateChanged -= HandleControlStateChanged;
                connection.StatusMessage -= HandleStatusMessage;
                connection = null;
            }

            controlTrayIcon?.Dispose();
            controlTrayIcon = null;
            controlTrayMenu?.Dispose();
            controlTrayMenu = null;
            RestoreOwnerWindow();
        }

        base.Dispose(disposing);
    }

    public void SetStatus(string value)
    {
        if (!IsDisposed)
        {
            shareStatus.Text = value;
        }
    }

    private async Task ToggleControlAsync()
    {
        if (connection is null || controlRequestPending)
        {
            return;
        }

        var enable = !controlEnabled;
        controlRequestPending = true;
        controlButton.Enabled = false;
        controlStatus.ForeColor = Color.FromArgb(84, 99, 130);
        controlStatus.Text = enable
            ? "Mengaktifkan kendali…"
            : "Mencabut kendali…";
        try
        {
            await connection.RequestControlAsync(enable, CancellationToken.None);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Net.WebSockets.WebSocketException)
        {
            controlStatus.Text = $"Permintaan kendali gagal: {ex.Message}";
            controlButton.Enabled = true;
        }
        finally
        {
            controlRequestPending = false;
        }
    }

    private async Task TrustControllerAsync()
    {
        if (trustController is null || trustButton is null ||
            trustRequestPending || trustSaved)
        {
            return;
        }

        trustRequestPending = true;
        trustButton.Enabled = false;
        trustButton.Text = "Menyimpan…";
        if (trustNote is not null)
        {
            trustNote.Text = string.Empty;
        }

        var succeeded = false;
        try
        {
            await trustController(CancellationToken.None);
            succeeded = true;
        }
        catch (Exception ex) when (
            ex is RemoteApiException or HttpRequestException or TaskCanceledException or
                OperationCanceledException or InvalidOperationException)
        {
            MessageBox.Show(
                Visible ? this : null,
                $"Tidak dapat mempercayai Controller: {ex.Message}" +
                "\n\nCoba lagi, atau periksa koneksi server.",
                "Percayai Controller",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
        finally
        {
            trustRequestPending = false;
            if (succeeded)
            {
                trustSaved = true;
                trustButton.Text = "Controller terpercaya";
                trustButton.Enabled = false;
                if (trustNote is not null)
                {
                    trustNote.Text = "Tersimpan di Kontrol Terpercaya.";
                }
                if (trustTrayItem is not null)
                {
                    trustTrayItem.Text = "Controller terpercaya";
                    trustTrayItem.Enabled = false;
                }
                if (controlTrayIcon is { Visible: true })
                {
                    controlTrayIcon.ShowBalloonTip(
                        4000,
                        "Controller terpercaya",
                        "Controller ini sekarang dapat menyetujui sesi tampilan berikutnya secara otomatis.",
                        ToolTipIcon.Info);
                }
            }
            else
            {
                trustButton.Text = "Percayai Controller";
                trustButton.Enabled = true;
            }
        }
    }

    private async Task RevokeControlFromTrayAsync()
    {
        RestoreFromControlHide();
        if (connection is null || controlRequestPending)
        {
            return;
        }

        controlRequestPending = true;
        controlButton.Enabled = false;
        controlStatus.ForeColor = Color.FromArgb(84, 99, 130);
        controlStatus.Text = "Mencabut kendali…";
        try
        {
            await connection.RequestControlAsync(false, CancellationToken.None);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Net.WebSockets.WebSocketException)
        {
            controlStatus.Text = $"Permintaan kendali gagal: {ex.Message}";
            controlButton.Enabled = true;
        }
        finally
        {
            controlRequestPending = false;
        }
    }

    private void HandleControlStateChanged(bool enabled)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        if (InvokeRequired)
        {
            if (IsHandleCreated)
            {
                BeginInvoke(() => HandleControlStateChanged(enabled));
            }
            return;
        }

        controlEnabled = enabled;
        controlButton.Enabled = true;
        controlButton.Text = enabled ? "Cabut kendali" : "Izinkan kendali";
        controlStatus.ForeColor = enabled
            ? Color.FromArgb(178, 34, 34)
            : Color.FromArgb(84, 99, 130);
        controlStatus.Text = enabled
            ? "AKTIF. Controller dapat mengendalikan keyboard dan mouse perangkat ini."
            : "Nonaktif. Controller hanya dapat melihat layar.";

        if (enabled)
        {
            MinimizeOwnerWindow();
            ShowControlTrayIcon();
            if (Visible)
            {
                Hide();
            }
        }
        else
        {
            HideControlTrayIcon();
            RestoreOwnerWindow();
            RestoreFromControlHide();
        }
    }

    private void MinimizeOwnerWindow()
    {
        if (Owner is not Form owner ||
            owner.IsDisposed ||
            !owner.Visible ||
            owner.WindowState == FormWindowState.Minimized)
        {
            return;
        }

        minimizedOwner = owner;
        ownerStateBeforeControl = owner.WindowState;
        owner.WindowState = FormWindowState.Minimized;
    }

    private void RestoreOwnerWindow()
    {
        if (minimizedOwner is not { IsDisposed: false } owner)
        {
            return;
        }

        if (owner.WindowState == FormWindowState.Minimized)
        {
            owner.WindowState = ownerStateBeforeControl == FormWindowState.Minimized
                ? FormWindowState.Normal
                : ownerStateBeforeControl;
        }
        minimizedOwner = null;
    }

    private void ShowControlTrayIcon()
    {
        if (controlTrayIcon is null)
        {
            controlTrayMenu = new ContextMenuStrip();
            controlTrayMenu.Items.Add("Tampilkan jendela berbagi", null, (_, _) =>
                RestoreFromControlHide());
            controlTrayMenu.Items.Add("Cabut kendali", null, async (_, _) =>
                await RevokeControlFromTrayAsync());
            if (trustController is not null)
            {
                trustTrayItem = new ToolStripMenuItem(
                    trustSaved ? "Controller terpercaya" : "Percayai Controller",
                    null,
                    async (_, _) => await TrustControllerAsync())
                {
                    Enabled = !trustSaved,
                };
                controlTrayMenu.Items.Add(trustTrayItem);
            }
            controlTrayMenu.Items.Add(new ToolStripSeparator());
            controlTrayMenu.Items.Add("Hentikan sesi", null, (_, _) => Close());

            controlTrayIcon = new NotifyIcon
            {
                ContextMenuStrip = controlTrayMenu,
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application,
                Text = "Nexa Remote · Kendali aktif",
                Visible = true,
            };
            controlTrayIcon.DoubleClick += (_, _) => RestoreFromControlHide();
        }

        controlTrayIcon.Visible = true;
        controlTrayIcon.ShowBalloonTip(
            4000,
            "Kendali aktif",
            "Jendela berbagi disembunyikan agar layar tidak terhalang. " +
            "Klik ikon tray untuk mencabut kendali atau menghentikan sesi.",
            ToolTipIcon.Info);
    }

    private void HideControlTrayIcon()
    {
        if (controlTrayIcon is not null)
        {
            controlTrayIcon.Visible = false;
        }
    }

    private void RestoreFromControlHide()
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        RestoreOwnerWindow();
        Show();
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }
        Activate();
        BringToFront();
    }

    private void HandleStatusMessage(string message)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        if (InvokeRequired)
        {
            if (IsHandleCreated)
            {
                BeginInvoke(() => HandleStatusMessage(message));
            }
            return;
        }

        var isWarning =
            message.Contains("diabaikan", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("gagal", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("tidak valid", StringComparison.OrdinalIgnoreCase);
        if (controlEnabled && isWarning && controlTrayIcon is { Visible: true })
        {
            controlTrayIcon.ShowBalloonTip(4000, "Nexa Remote", message, ToolTipIcon.Warning);
            return;
        }

        controlStatus.Text = message;
    }
}
