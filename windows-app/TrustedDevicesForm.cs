using System.Globalization;
using System.Net.Http;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class TrustedDevicesForm : Form
{
    private readonly RemoteApiClient api;
    private readonly DeviceIdentity hostIdentity;
    private readonly ListView devices;
    private readonly Label status;
    private readonly Button revokeButton;
    private readonly Button refreshButton;

    public TrustedDevicesForm(RemoteApiClient api, DeviceIdentity hostIdentity)
    {
        this.api = api;
        this.hostIdentity = hostIdentity;
        Text = "Trusted Controllers";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(680, 440);
        ClientSize = new Size(760, 500);
        Font = new Font("Segoe UI", 10);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Padding = new Padding(20),
            RowCount = 3,
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
        Controls.Add(root);

        var header = new Panel { Dock = DockStyle.Fill };
        header.Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 17, FontStyle.Bold),
            Location = new Point(0, 0),
            Text = "Trusted Controllers",
        });
        header.Controls.Add(new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(84, 99, 130),
            Location = new Point(1, 34),
            Text = "Trusted devices can auto-approve screen-view sessions on this Host.",
        });
        root.Controls.Add(header, 0, 0);

        devices = new ListView
        {
            Dock = DockStyle.Fill,
            FullRowSelect = true,
            GridLines = true,
            HideSelection = false,
            View = View.Details,
        };
        devices.Columns.Add("Controller", 180);
        devices.Columns.Add("Fingerprint", 330);
        devices.Columns.Add("Trusted since", 160);
        root.Controls.Add(devices, 0, 1);

        var footer = new TableLayoutPanel
        {
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            RowCount = 2,
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        status = new Label
        {
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(84, 99, 130),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        footer.Controls.Add(status, 0, 0);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
        };
        var closeButton = new Button
        {
            DialogResult = DialogResult.Cancel,
            Margin = new Padding(8, 2, 0, 2),
            Size = new Size(94, 32),
            Text = "Close",
        };
        refreshButton = new Button
        {
            Margin = new Padding(8, 2, 0, 2),
            Size = new Size(94, 32),
            Text = "Refresh",
        };
        refreshButton.Click += async (_, _) => await LoadDevicesAsync();
        revokeButton = new Button
        {
            Enabled = false,
            Margin = new Padding(8, 2, 0, 2),
            Size = new Size(100, 32),
            Text = "Revoke",
        };
        revokeButton.Click += async (_, _) => await RevokeSelectedAsync();
        devices.SelectedIndexChanged += (_, _) => revokeButton.Enabled = devices.SelectedItems.Count > 0;
        actions.Controls.Add(closeButton);
        actions.Controls.Add(refreshButton);
        actions.Controls.Add(revokeButton);
        footer.Controls.Add(actions, 0, 1);
        footer.SetColumnSpan(actions, 2);
        root.Controls.Add(footer, 0, 2);

        CancelButton = closeButton;
        Load += async (_, _) => await LoadDevicesAsync();
    }

    private async Task LoadDevicesAsync()
    {
        if (refreshButton.Enabled is false)
        {
            return;
        }

        refreshButton.Enabled = false;
        revokeButton.Enabled = false;
        status.Text = "Loading trusted controllers…";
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

            status.Text = trustedControllers.Count == 0
                ? "No trusted Controllers for this Host."
                : $"{trustedControllers.Count} trusted Controller(s).";
        }
        catch (RemoteApiException ex)
        {
            status.Text = $"Could not load trusted controllers: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            status.Text = $"Server unavailable: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            status.Text = $"Loading trusted controllers timed out: {ex.Message}";
        }
        finally
        {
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
            this,
            $"Revoke {selected.ControllerName}'s trust on this Host?\n\n" +
            "Any active screen-view session with this Controller will also end.",
            "Revoke trusted Controller",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (confirmation != DialogResult.Yes)
        {
            return;
        }

        refreshButton.Enabled = false;
        revokeButton.Enabled = false;
        status.Text = "Revoking trust and ending active sessions…";
        try
        {
            await api.RevokeTrustedControllerAsync(
                hostIdentity.Fingerprint,
                hostIdentity,
                selected.ControllerFingerprint);
            devices.Items.Remove(devices.SelectedItems[0]);
            status.Text = $"Trust revoked for {selected.ControllerName}.";
        }
        catch (RemoteApiException ex)
        {
            status.Text = $"Could not revoke trust: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            status.Text = $"Server unavailable while revoking trust: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            status.Text = $"Revoking trust timed out: {ex.Message}";
        }
        finally
        {
            refreshButton.Enabled = true;
            revokeButton.Enabled = devices.SelectedItems.Count > 0;
        }
    }
}
