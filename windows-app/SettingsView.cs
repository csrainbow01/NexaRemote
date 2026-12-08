using System.Diagnostics;

namespace NexaRemote.App;

internal sealed class SettingsView : UserControl
{
    private readonly Func<AppPreferences, string?> savePreferences;
    private readonly ToggleSwitch startWithWindows;
    private readonly ToggleSwitch keepComputerAwake;
    private readonly ToggleSwitch automaticUpdateChecks;
    private readonly ComboBox closingBehavior;
    private readonly Label statusLabel;
    private AppPreferences baseline;
    private bool suppressEvents;

    public SettingsView(
        AppPreferences preferences,
        Func<AppPreferences, string?> savePreferences)
    {
        this.savePreferences = savePreferences;
        baseline = Clone(preferences);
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
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        Controls.Add(root);

        var header = new Panel { Dock = DockStyle.Fill };
        var title = AppTheme.Label("Preferensi aplikasi", 15f, AppTheme.Text, FontStyle.Bold);
        title.Location = new Point(0, 0);
        header.Controls.Add(title);
        var subtitle = AppTheme.MutedLabel(
            "Atur cara Nexa Remote berjalan di perangkat ini. Perubahan langsung disimpan.");
        subtitle.Location = new Point(1, 28);
        header.Controls.Add(subtitle);
        root.Controls.Add(header, 0, 0);

        var scroll = new FlowLayoutPanel
        {
            AutoScroll = true,
            BackColor = AppTheme.Canvas,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            Padding = new Padding(0, 0, 8, 12),
            WrapContents = false,
        };
        root.Controls.Add(scroll, 0, 1);

        startWithWindows = CreateToggle(CheckedValue(preferences.StartWithWindows));
        keepComputerAwake = CreateToggle(CheckedValue(preferences.KeepComputerAwake));
        automaticUpdateChecks = CreateToggle(CheckedValue(preferences.AutomaticUpdateChecks));
        closingBehavior = AppTheme.Combo();
        closingBehavior.Items.AddRange(new object[]
        {
            "Tetap berjalan di tray",
            "Keluar dari aplikasi",
        });
        closingBehavior.SelectedIndex = preferences.MinimizeToTray ? 0 : 1;
        closingBehavior.Width = 235;

        var generalRows = new Control[]
        {
            CreateSettingRow(
                "Mulai dengan Windows",
                "Jalankan Nexa Remote otomatis saat Anda masuk ke Windows.",
                startWithWindows),
            CreateSettingRow(
                "Tetap bangun",
                "Cegah komputer tidur selama Nexa Remote berjalan.",
                keepComputerAwake),
            CreateSettingRow(
                "Periksa pembaruan otomatis",
                "Beri tahu saat build baru tersedia. Pemasangan selalu meminta konfirmasi.",
                automaticUpdateChecks),
            CreateSettingRow(
                "Saat jendela ditutup",
                "Pilih tetap berjalan di tray agar sesi dan Remote Support tidak terputus.",
                closingBehavior),
        };
        var general = CreateSection(
            "Umum",
            "Perilaku dasar aplikasi di perangkat ini.",
            generalRows);
        scroll.Controls.Add(general);

        var supportButton = new FlatButton
        {
            Size = new Size(118, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Buka",
        };
        supportButton.Click += (_, _) => OpenRemoteSupportRequested?.Invoke(this, EventArgs.Empty);
        var trustedButton = new FlatButton
        {
            Size = new Size(118, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Kelola",
        };
        trustedButton.Click += (_, _) => ManageTrustedControllersRequested?.Invoke(this, EventArgs.Empty);
        var securityRows = new Control[]
        {
            CreateSettingRow(
                "Remote Support",
                "Aktifkan atau nonaktifkan penerimaan kode sementara dari halaman Remote Support.",
                supportButton),
            CreateSettingRow(
                "Kontrol Terpercaya",
                "Tinjau atau cabut izin Controller yang boleh menyetujui sesi tampilan secara otomatis.",
                trustedButton),
        };
        var security = CreateSection(
            "Keamanan",
            "Host tetap memegang kendali. Izin dapat dicabut kapan saja.",
            securityRows);
        scroll.Controls.Add(security);

        var checkUpdatesButton = new FlatButton
        {
            Glyph = "\uE895",
            Size = new Size(175, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Periksa sekarang",
        };
        checkUpdatesButton.Click += (_, _) => CheckForUpdatesRequested?.Invoke(this, EventArgs.Empty);
        var updateRows = new Control[]
        {
            CreateSettingRow(
                "Pembaruan aplikasi",
                $"Build terpasang: {AppBuildInfo.BuildNumber} · versi {Application.ProductVersion.Split('+')[0]}",
                checkUpdatesButton),
        };
        scroll.Controls.Add(CreateSection(
            "Pembaruan",
            "Unduhan diperiksa dengan SHA-256 sebelum installer dibuka.",
            updateRows));

        var privacyButton = CreateLinkButton("Kebijakan privasi", "https://nexa-remote.cslink.web.id/privacy.html");
        var websiteButton = CreateLinkButton("Buka situs", "https://nexa-remote.cslink.web.id/");
        var aboutRows = new Control[]
        {
            CreateSettingRow(
                "Nexa Remote",
                "Remote access untuk Windows. Sumber terbuka dan dapat diaudit.",
                websiteButton),
            CreateSettingRow(
                "Privasi",
                "Lihat bagaimana data sesi dan perangkat diperlakukan.",
                privacyButton),
        };
        scroll.Controls.Add(CreateSection("Tentang", "Informasi aplikasi dan tautan penting.", aboutRows));

        var footer = new Panel { Dock = DockStyle.Fill };
        statusLabel = new Label
        {
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            Font = AppTheme.Font(8.8f),
            ForeColor = AppTheme.Muted,
            Text = "Perubahan tersimpan otomatis.",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        footer.Controls.Add(statusLabel);
        root.Controls.Add(footer, 0, 2);

        void FitSections()
        {
            var width = Math.Max(520, scroll.ClientSize.Width - 24);
            foreach (Control control in scroll.Controls)
            {
                control.Width = width;
            }
        }

        scroll.Resize += (_, _) => FitSections();
        Load += (_, _) => FitSections();
        FitSections();
    }

    public event EventHandler? ManageTrustedControllersRequested;

    public event EventHandler? OpenRemoteSupportRequested;

    public event EventHandler? CheckForUpdatesRequested;

    public void SetStatus(string message, bool error = false)
    {
        statusLabel.ForeColor = error ? AppTheme.Danger : AppTheme.Success;
        statusLabel.Text = message;
    }

    public void RefreshFromPreferences(AppPreferences preferences)
    {
        baseline = Clone(preferences);
        suppressEvents = true;
        startWithWindows.Checked = preferences.StartWithWindows;
        keepComputerAwake.Checked = preferences.KeepComputerAwake;
        automaticUpdateChecks.Checked = preferences.AutomaticUpdateChecks;
        closingBehavior.SelectedIndex = preferences.MinimizeToTray ? 0 : 1;
        suppressEvents = false;
    }

    private static bool CheckedValue(bool value) => value;

    private void SaveCurrent()
    {
        if (suppressEvents)
        {
            return;
        }

        var updated = new AppPreferences
        {
            StartWithWindows = startWithWindows.Checked,
            KeepComputerAwake = keepComputerAwake.Checked,
            AutomaticUpdateChecks = automaticUpdateChecks.Checked,
            MinimizeToTray = closingBehavior.SelectedIndex == 0,
            DownloadDirectory = baseline.DownloadDirectory,
        };
        var error = savePreferences(updated);
        if (error is null)
        {
            baseline = updated;
            SetStatus("Tersimpan otomatis.");
            return;
        }

        SetStatus(error, error: true);
        RefreshFromPreferences(baseline);
    }

    private ToggleSwitch CreateToggle(bool value)
    {
        var toggle = new ToggleSwitch { Checked = value };
        toggle.CheckedChanged += (_, _) => SaveCurrent();
        return toggle;
    }

    private FlatButton CreateLinkButton(string text, string address)
    {
        var button = new FlatButton
        {
            Size = new Size(150, 34),
            Style = FlatButtonStyle.Secondary,
            Text = text,
        };
        button.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                SetStatus($"Tidak dapat membuka tautan: {ex.Message}", error: true);
            }
        };
        return button;
    }

    private static RoundedPanel CreateSection(
        string title,
        string description,
        IReadOnlyList<Control> rows)
    {
        const int rowHeight = 70;
        var card = new RoundedPanel
        {
            Margin = new Padding(0, 0, 0, 14),
            Padding = new Padding(20, 16, 20, 12),
            Size = new Size(760, 28 + 24 + (rows.Count * rowHeight) + 28),
        };
        var layout = new TableLayoutPanel
        {
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            RowCount = rows.Count + 2,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        for (var index = 0; index < rows.Count; index++)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, rowHeight));
        }
        card.Controls.Add(layout);

        var heading = AppTheme.Label(title, 11.5f, AppTheme.Text, FontStyle.Bold);
        heading.Dock = DockStyle.Fill;
        layout.Controls.Add(heading, 0, 0);

        var subheading = new Label
        {
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            Font = AppTheme.Font(8.6f),
            ForeColor = AppTheme.Muted,
            Text = description,
        };
        layout.Controls.Add(subheading, 0, 1);

        for (var index = 0; index < rows.Count; index++)
        {
            layout.Controls.Add(rows[index], 0, index + 2);
        }

        return card;
    }

    private static Panel CreateSettingRow(string title, string description, Control control)
    {
        var row = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
        };
        var titleLabel = AppTheme.Label(title, 9.6f, AppTheme.Text, FontStyle.Bold);
        titleLabel.Location = new Point(0, 10);
        row.Controls.Add(titleLabel);
        var descriptionLabel = new Label
        {
            AutoEllipsis = true,
            Font = AppTheme.Font(8.6f),
            ForeColor = AppTheme.Muted,
            Location = new Point(0, 32),
            Size = new Size(440, 22),
            Text = description,
        };
        row.Controls.Add(descriptionLabel);
        control.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        control.Location = new Point(
            Math.Max(0, row.Width - control.Width),
            Math.Max(4, (60 - control.Height) / 2));
        row.Controls.Add(control);
        row.Resize += (_, _) =>
        {
            descriptionLabel.Width = Math.Max(120, row.Width - control.Width - 34);
            control.Left = Math.Max(0, row.Width - control.Width);
        };
        var line = new Panel
        {
            BackColor = AppTheme.Border,
            Dock = DockStyle.Bottom,
            Height = 1,
        };
        row.Controls.Add(line);
        return row;
    }

    private static AppPreferences Clone(AppPreferences preferences) => new()
    {
        StartWithWindows = preferences.StartWithWindows,
        KeepComputerAwake = preferences.KeepComputerAwake,
        DownloadDirectory = preferences.DownloadDirectory,
        MinimizeToTray = preferences.MinimizeToTray,
        AutomaticUpdateChecks = preferences.AutomaticUpdateChecks,
    };
}
