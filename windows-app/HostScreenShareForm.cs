namespace NexaRemote.App;

internal sealed class HostScreenShareForm : Form
{
    private readonly Label shareStatus;
    private readonly Label controlStatus;
    private readonly Button controlButton;
    private readonly Action stop;
    private HostShareConnection? connection;
    private bool controlEnabled;
    private bool controlRequestPending;

    public HostScreenShareForm(string controllerName, Action stop)
    {
        this.stop = stop;
        Text = "Nexa Remote - Berbagi Layar";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        ClientSize = new Size(520, 270);
        BackColor = Color.FromArgb(245, 247, 251);
        Font = new Font("Segoe UI", 10);

        Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 12, FontStyle.Bold),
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
            Font = new Font("Segoe UI Semibold", 10, FontStyle.Bold),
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
        Controls.Add(new Label
        {
            AutoSize = false,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(20, 196),
            Size = new Size(330, 40),
            Text = "Izin hanya berlaku untuk sesi ini dan berakhir saat sesi berhenti atau koneksi terputus.",
        });

        var stopButton = new Button
        {
            Location = new Point(360, 218),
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
        if (disposing && connection is not null)
        {
            connection.ControlStateChanged -= HandleControlStateChanged;
            connection.StatusMessage -= HandleStatusMessage;
            connection = null;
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

        if (!controlEnabled)
        {
            controlStatus.Text = message;
        }
    }
}
