using System.Globalization;
using System.Net.Http;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class TrustedControllersView : UserControl
{
    private readonly RemoteApiClient api;
    private readonly DeviceIdentity hostIdentity;
    private readonly ListView devices;
    private readonly Label emptyState;
    private readonly Label status;
    private readonly FlatButton revokeButton;
    private readonly FlatButton refreshButton;
    private bool loading;

    public TrustedControllersView(RemoteApiClient api, DeviceIdentity hostIdentity)
    {
        this.api = api;
        this.hostIdentity = hostIdentity;
        BackColor = AppTheme.Canvas;
        Dock = DockStyle.Fill;
        Font = AppTheme.Font(10);

        var root = new TableLayoutPanel
        {
            BackColor = AppTheme.Canvas,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            RowCount = 3,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        Controls.Add(root);

        var header = new Panel { Dock = DockStyle.Fill };
        var title = AppTheme.Label("Kontrol Terpercaya", 15f, AppTheme.Text, FontStyle.Bold);
        title.Location = new Point(0, 0);
        header.Controls.Add(title);
        var subtitle = AppTheme.MutedLabel(
            "Controller terpercaya dapat menyetujui sesi tampilan secara otomatis. Izin selalu dapat dicabut.");
        subtitle.Location = new Point(1, 29);
        header.Controls.Add(subtitle);
        refreshButton = new FlatButton
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Glyph = "\uE72C",
            Size = new Size(120, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Muat ulang",
        };
        refreshButton.Click += async (_, _) => await RefreshAsync();
        header.Controls.Add(refreshButton);
        header.Resize += (_, _) =>
            refreshButton.Location = new Point(Math.Max(0, header.Width - refreshButton.Width), 2);
        root.Controls.Add(header, 0, 0);

        var listCard = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 12),
            Padding = new Padding(14, 12, 14, 12),
        };
        devices = new ListView
        {
            BackColor = AppTheme.Surface,
            BorderStyle = BorderStyle.None,
            Dock = DockStyle.Fill,
            Font = AppTheme.Font(9.2f),
            FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            HideSelection = false,
            MultiSelect = false,
            View = View.Details,
        };
        devices.Columns.Add("Controller", 200);
        devices.Columns.Add("Fingerprint", 360);
        devices.Columns.Add("Dipercaya sejak", 170);
        listCard.Controls.Add(devices);

        emptyState = new Label
        {
            AutoSize = false,
            BackColor = AppTheme.Surface,
            Font = AppTheme.Font(9.5f),
            ForeColor = AppTheme.Muted,
            Text = "Belum ada Controller terpercaya.\nIzin akan muncul di sini setelah Anda mencentang \"Percayai Controller\" saat menyetujui sesi akun, atau menekan tombol \"Percayai Controller\" di jendela berbagi.",
            TextAlign = ContentAlignment.MiddleCenter,
            Visible = false,
        };
        emptyState.BringToFront();
        listCard.Controls.Add(emptyState);
        listCard.Resize += (_, _) =>
        {
            emptyState.Bounds = new Rectangle(
                20,
                50,
                Math.Max(100, listCard.ClientSize.Width - 40),
                Math.Max(80, listCard.ClientSize.Height - 80));
        };
        root.Controls.Add(listCard, 0, 1);

        var footer = new Panel { Dock = DockStyle.Fill };
        status = new Label
        {
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            Font = AppTheme.Font(8.8f),
            ForeColor = AppTheme.Muted,
            Padding = new Padding(2, 0, 220, 0),
            Text = "Memuat Controller terpercaya…",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        footer.Controls.Add(status);
        revokeButton = new FlatButton
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Enabled = false,
            Size = new Size(120, 34),
            Style = FlatButtonStyle.Danger,
            Text = "Cabut izin",
        };
        revokeButton.Click += async (_, _) => await RevokeSelectedAsync();
        devices.SelectedIndexChanged += (_, _) =>
            revokeButton.Enabled = devices.SelectedItems.Count > 0 && !loading;
        footer.Controls.Add(revokeButton);
        footer.Resize += (_, _) =>
            revokeButton.Location = new Point(Math.Max(0, footer.Width - revokeButton.Width), 4);
        root.Controls.Add(footer, 0, 2);

        Load += async (_, _) => await RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (loading)
        {
            return;
        }

        loading = true;
        refreshButton.Enabled = false;
        revokeButton.Enabled = false;
        status.ForeColor = AppTheme.Muted;
        status.Text = "Memuat Controller terpercaya…";
        try
        {
            var trustedControllers = await api.GetTrustedControllersAsync(hostIdentity.Fingerprint);
            devices.Items.Clear();
            foreach (var controller in trustedControllers)
            {
                var item = new ListViewItem(controller.ControllerName) { Tag = controller };
                item.SubItems.Add(controller.ControllerFingerprint);
                item.SubItems.Add(DateTimeOffset
                    .FromUnixTimeMilliseconds(controller.GrantedAtUnixMs)
                    .ToLocalTime()
                    .ToString("g", CultureInfo.CurrentCulture));
                devices.Items.Add(item);
            }

            emptyState.Visible = trustedControllers.Count == 0;
            status.Text = trustedControllers.Count == 0
                ? "Tidak ada Controller terpercaya untuk Host ini."
                : $"{trustedControllers.Count} Controller terpercaya.";
        }
        catch (RemoteApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            devices.Items.Clear();
            emptyState.Visible = true;
            emptyState.Text = "Fitur ini memerlukan server Nexa Remote versi terbaru.\n" +
                              "Perbarui server, lalu tekan Muat ulang.";
            status.ForeColor = AppTheme.Warning;
            status.Text = "Fitur Controller terpercaya belum tersedia di server ini.";
        }
        catch (RemoteApiException ex)
        {
            devices.Items.Clear();
            emptyState.Visible = true;
            emptyState.Text = "Fitur ini memerlukan server Nexa Remote versi terbaru.\n" +
                              "Perbarui server, lalu tekan Muat ulang.";
            status.ForeColor = AppTheme.Danger;
            status.Text = $"Tidak dapat memuat Controller terpercaya: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            status.ForeColor = AppTheme.Danger;
            status.Text = $"Server tidak tersedia: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            status.ForeColor = AppTheme.Danger;
            status.Text = $"Waktu pemuatan habis: {ex.Message}";
        }
        finally
        {
            loading = false;
            refreshButton.Enabled = true;
            revokeButton.Enabled = devices.SelectedItems.Count > 0;
        }
    }

    private async Task RevokeSelectedAsync()
    {
        if (devices.SelectedItems.Count == 0 ||
            devices.SelectedItems[0].Tag is not RemoteApiClient.TrustedControllerResponse selected)
        {
            return;
        }

        var confirmation = MessageBox.Show(
            FindForm(),
            $"Cabut izin {selected.ControllerName} pada Host ini?\n\n" +
            "Sesi tampilan yang sedang aktif dengan Controller ini juga akan diakhiri.",
            "Cabut Controller terpercaya",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (confirmation != DialogResult.Yes)
        {
            return;
        }

        loading = true;
        refreshButton.Enabled = false;
        revokeButton.Enabled = false;
        status.ForeColor = AppTheme.Muted;
        status.Text = "Mencabut izin dan mengakhiri sesi aktif…";
        try
        {
            await api.RevokeTrustedControllerAsync(
                hostIdentity.Fingerprint,
                hostIdentity,
                selected.ControllerFingerprint);
            devices.Items.Remove(devices.SelectedItems[0]);
            emptyState.Visible = devices.Items.Count == 0;
            status.ForeColor = AppTheme.Success;
            status.Text = $"Izin untuk {selected.ControllerName} telah dicabut.";
        }
        catch (RemoteApiException ex)
        {
            status.ForeColor = AppTheme.Danger;
            status.Text = $"Tidak dapat mencabut izin: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            status.ForeColor = AppTheme.Danger;
            status.Text = $"Server tidak tersedia saat mencabut izin: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            status.ForeColor = AppTheme.Danger;
            status.Text = $"Waktu pencabutan izin habis: {ex.Message}";
        }
        finally
        {
            loading = false;
            refreshButton.Enabled = true;
            revokeButton.Enabled = devices.SelectedItems.Count > 0;
        }
    }
}
