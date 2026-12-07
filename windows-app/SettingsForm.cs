namespace NexaRemote.App;

internal enum SettingsNavigationAction
{
    None,
    ManageTrustedControllers,
    OpenRemoteSupport,
}

internal sealed class SettingsForm : Form
{
    private readonly CheckBox startWithWindows;
    private readonly CheckBox keepComputerAwake;
    private readonly TextBox downloadDirectory;
    private readonly ComboBox closingBehavior;
    private readonly CheckBox automaticUpdateChecks;

    public SettingsForm(AppPreferences preferences)
    {
        Text = "Settings - Nexa Remote";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(800, 620);
        ClientSize = new Size(920, 760);
        BackColor = Color.FromArgb(248, 250, 252);
        Font = new Font("Segoe UI", 10);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Padding = new Padding(20),
            RowCount = 3,
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        Controls.Add(root);

        root.Controls.Add(new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI Semibold", 21, FontStyle.Bold),
            ForeColor = Color.FromArgb(32, 40, 58),
            Text = "Settings",
            TextAlign = ContentAlignment.MiddleLeft,
        }, 0, 0);

        var tabs = new TabControl { Dock = DockStyle.Fill };
        var generalPage = new TabPage("General");
        startWithWindows = CreateToggle(preferences.StartWithWindows, enabled: true);
        keepComputerAwake = CreateToggle(preferences.KeepComputerAwake, enabled: true);
        downloadDirectory = new TextBox
        {
            ReadOnly = true,
            Text = preferences.DownloadDirectory,
            Width = 235,
        };
        closingBehavior = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 170,
        };
        closingBehavior.Items.AddRange(["Exit application", "Minimize to Tray"]);
        closingBehavior.SelectedIndex = preferences.MinimizeToTray ? 1 : 0;
        automaticUpdateChecks = CreateToggle(preferences.AutomaticUpdateChecks, enabled: true);
        BuildGeneralPage(generalPage);
        tabs.TabPages.Add(generalPage);

        var securityPage = new TabPage("Security");
        BuildSecurityPage(securityPage);
        tabs.TabPages.Add(securityPage);

        var keyboardPage = new TabPage("Keyboard");
        BuildKeyboardPage(keyboardPage);
        tabs.TabPages.Add(keyboardPage);

        var networkPage = new TabPage("Network");
        BuildNetworkPage(networkPage);
        tabs.TabPages.Add(networkPage);
        root.Controls.Add(tabs, 0, 1);

        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
        };
        var cancelButton = new Button
        {
            DialogResult = DialogResult.Cancel,
            Margin = new Padding(8, 4, 0, 4),
            Size = new Size(100, 34),
            Text = "Cancel",
        };
        var saveButton = new Button
        {
            Margin = new Padding(8, 4, 0, 4),
            Size = new Size(100, 34),
            Text = "Save",
        };
        saveButton.Click += (_, _) =>
        {
            DialogResult = DialogResult.OK;
            Close();
        };
        footer.Controls.Add(cancelButton);
        footer.Controls.Add(saveButton);
        root.Controls.Add(footer, 0, 2);
        AcceptButton = saveButton;
        CancelButton = cancelButton;
    }

    public AppPreferences Preferences => new()
    {
        StartWithWindows = startWithWindows.Checked,
        KeepComputerAwake = keepComputerAwake.Checked,
        DownloadDirectory = downloadDirectory.Text,
        MinimizeToTray = closingBehavior.SelectedIndex == 1,
        AutomaticUpdateChecks = automaticUpdateChecks.Checked,
    };

    public SettingsNavigationAction RequestedAction { get; private set; }

    private void BuildGeneralPageContent(FlowLayoutPanel flow)
    {
        flow.Controls.Add(CreateSettingRow(
            "Start with Windows",
            "Launch Nexa Remote automatically when you sign in.",
            startWithWindows));
        flow.Controls.Add(CreateSettingRow(
            "Allow Remote Boot",
            "Wake-on-LAN requires a device on the Host's local network.",
            CreateToggle(false, enabled: false)));
        flow.Controls.Add(CreateSettingRow(
            "Keep computer awake",
            "Prevent this computer from sleeping while Nexa Remote is running.",
            keepComputerAwake));
        flow.Controls.Add(CreateSettingRow(
            "Check for updates on startup",
            "Notify when a newer build is available. Installation always asks for confirmation.",
            automaticUpdateChecks));
        flow.Controls.Add(CreateSettingRow(
            "Show file drop overlay while controlled",
            "File transfer is not available yet.",
            CreateToggle(false, enabled: false)));
        flow.Controls.Add(CreateSettingRow(
            "Remote Support clipboard detection",
            "Clipboard-based invitation detection is not available yet.",
            CreateToggle(false, enabled: false)));
        flow.Controls.Add(CreateSettingRow(
            "Path for transferred files",
            "Used when encrypted file transfer is implemented.",
            CreateDownloadDirectoryControl()));
        flow.Controls.Add(CreateSettingRow(
            "On closing window",
            "Choose whether closing the main window exits or minimizes to the tray.",
            closingBehavior));
        flow.Controls.Add(CreateSettingRow(
            "Language",
            "Only the current interface language is supported.",
            CreateReadOnlyCombo("English")));
        flow.Controls.Add(CreateSettingRow(
            "Enable pen tablet",
            "Tablet input is not available until remote input is implemented.",
            CreateToggle(false, enabled: false)));
        flow.Controls.Add(CreateSettingRow(
            "Help improve Nexa Remote",
            "Optional diagnostic sharing is not implemented; no usage analytics are collected.",
            CreateToggle(false, enabled: false)));
        flow.Controls.Add(CreateSettingRow(
            "Delete account",
            "Account deletion is not available in the app yet.",
            CreateDisabledButton("Unavailable")));
    }

    private void BuildSecurityPage(TabPage page)
    {
        var flow = CreatePageFlow();
        page.Controls.Add(flow);
        var manageTrustedControllers = new Button { Size = new Size(110, 32), Text = "Manage" };
        manageTrustedControllers.Click += (_, _) => NavigateTo(SettingsNavigationAction.ManageTrustedControllers);
        flow.Controls.Add(CreateSettingRow(
            "Trusted Controllers",
            "Review or revoke devices allowed to auto-approve screen-view sessions on this Host.",
            manageTrustedControllers));
        var manageSupport = new Button { Size = new Size(110, 32), Text = "Manage" };
        manageSupport.Click += (_, _) => NavigateTo(SettingsNavigationAction.OpenRemoteSupport);
        flow.Controls.Add(CreateSettingRow(
            "Allow Remote Support",
            "Manage the temporary-code Host settings from Start Session.",
            manageSupport));
        flow.Controls.Add(CreateSettingRow(
            "Verification method",
            "The current login-free flow uses a verification code.",
            CreateReadOnlyCombo("Verification code")));
        flow.Controls.Add(CreateSettingRow(
            "Connect via Code",
            "Only temporary verification codes are supported.",
            CreateReadOnlyCombo("Temporary Code Only")));
        flow.Controls.Add(CreateSettingRow(
            "Allow file transfer during remote assistance",
            "Disabled until encrypted file transfer is implemented.",
            CreateToggle(false, enabled: false)));
    }

    private void NavigateTo(SettingsNavigationAction action)
    {
        RequestedAction = action;
        DialogResult = DialogResult.Retry;
        Close();
    }

    private static void BuildKeyboardPage(TabPage page)
    {
        var flow = CreatePageFlow();
        page.Controls.Add(flow);
        flow.Controls.Add(CreateSettingRow(
            "Shortcuts handled by controller only",
            "Remote keyboard input is not available yet.",
            CreateDisabledButton("Add")));
        flow.Controls.Add(CreateSettingRow(
            "Function shortcuts",
            "Custom remote key mappings are not available yet.",
            CreateDisabledButton("Restore Defaults")));

        string[] shortcuts =
        [
            "Use remote mouse / Release mouse",
            "Exit Privacy Mode (Host)",
            "Switch to previous monitor",
            "Switch to next monitor",
            "Toggle fullscreen",
            "Show / Hide floating toolbar",
            "Mute / Unmute controller audio",
            "Send Ctrl+Alt+Delete",
            "Open file transfer",
            "Toggle Privacy Overlay",
            "Disconnect immediately",
            "Switch between view and control modes",
            "Toggle annotation",
        ];
        foreach (var shortcut in shortcuts)
        {
            flow.Controls.Add(CreateSettingRow(
                shortcut,
                "Not available until remote input and the related tool are implemented.",
                CreateDisabledButton("Edit"),
                height: 62));
        }

        flow.Controls.Add(CreateSettingRow(
            "macOS Key Mapping",
            "This Windows build does not provide macOS controller mapping.",
            CreateReadOnlyCombo("Not available")));
    }

    private static void BuildNetworkPage(TabPage page)
    {
        var flow = CreatePageFlow();
        page.Controls.Add(flow);
        flow.Controls.Add(CreateSettingRow(
            "Proxy Settings",
            "Connections currently use the Windows system proxy configuration.",
            CreateReadOnlyCombo("System default")));
    }

    private void BuildGeneralPage(TabPage page)
    {
        var flow = CreatePageFlow();
        page.Controls.Add(flow);
        BuildGeneralPageContent(flow);
    }

    private Control CreateDownloadDirectoryControl()
    {
        var container = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            Margin = Padding.Empty,
            Size = new Size(330, 34),
            WrapContents = false,
        };
        var browseButton = new Button
        {
            Margin = new Padding(6, 0, 0, 0),
            Size = new Size(88, 30),
            Text = "Browse…",
        };
        browseButton.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "Choose the destination folder for transferred files.",
                SelectedPath = Directory.Exists(downloadDirectory.Text)
                    ? downloadDirectory.Text
                    : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                UseDescriptionForTitle = true,
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                downloadDirectory.Text = dialog.SelectedPath;
            }
        };
        container.Controls.Add(downloadDirectory);
        container.Controls.Add(browseButton);
        return container;
    }

    private static FlowLayoutPanel CreatePageFlow() => new()
    {
        AutoScroll = true,
        Dock = DockStyle.Fill,
        FlowDirection = FlowDirection.TopDown,
        Padding = new Padding(8),
        WrapContents = false,
    };

    private static Panel CreateSettingRow(
        string title,
        string description,
        Control control,
        int height = 76)
    {
        var row = new Panel
        {
            BackColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 0, 0, 8),
            Size = new Size(820, height),
        };
        row.Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 10, FontStyle.Bold),
            ForeColor = Color.FromArgb(32, 40, 58),
            Location = new Point(18, 12),
            Text = title,
        });
        row.Controls.Add(new Label
        {
            AutoEllipsis = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(18, 36),
            Size = new Size(560, Math.Max(20, height - 42)),
            Text = description,
        });
        control.Location = new Point(
            row.ClientSize.Width - control.Width - 16,
            Math.Max(8, (height - control.Height) / 2));
        control.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        row.Controls.Add(control);
        return row;
    }

    private static CheckBox CreateToggle(bool value, bool enabled)
    {
        var toggle = new CheckBox
        {
            Appearance = Appearance.Button,
            Checked = value,
            Enabled = enabled,
            Size = new Size(68, 32),
            Text = value ? "On" : "Off",
            TextAlign = ContentAlignment.MiddleCenter,
        };
        toggle.CheckedChanged += (_, _) => toggle.Text = toggle.Checked ? "On" : "Off";
        return toggle;
    }

    private static ComboBox CreateReadOnlyCombo(string value)
    {
        var combo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Enabled = false,
            Size = new Size(190, 30),
        };
        combo.Items.Add(value);
        combo.SelectedIndex = 0;
        return combo;
    }

    private static Button CreateDisabledButton(string text) => new()
    {
        Enabled = false,
        Size = new Size(120, 32),
        Text = text,
    };
}
