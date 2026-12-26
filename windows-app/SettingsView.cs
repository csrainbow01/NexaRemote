#pragma warning disable WFO1000

using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal enum SettingsTab
{
    General,
    Security,
    Keyboard,
    Network,
}

internal sealed class SettingsView : UserControl
{
    internal static readonly Color SettingsCanvas = Color.FromArgb(248, 251, 253);
    internal static readonly Color CardBorder = Color.FromArgb(228, 229, 230);
    internal static readonly Color SettingsAccent = Color.FromArgb(58, 123, 252);
    private const int ContentTop = 55;
    private const int ContentWidth = 600;
    private static readonly Size ToggleSize = new(42, 22);
    private static readonly string[] VerificationMethods =
        ["Verification code", "Host approval", "Two-step verification"];
    private static readonly string[] CodeModes =
        ["Temporary Code Only", "Custom Code Only", "Use Both Codes"];
    private static readonly string[] ProxyModes =
        ["No Proxy", "System Proxy", "Manual"];

    private readonly Func<AppPreferences, string?> savePreferences;
    private readonly ToggleSwitch startWithWindows;
    private readonly ToggleSwitch keepComputerAwake;
    private readonly ToggleSwitch virtualDisplay;
    private readonly ToggleSwitch automaticUpdateChecks;
    private readonly ToggleSwitch showFileDropOverlay;
    private readonly ToggleSwitch clipboardDetection;
    private readonly ToggleSwitch shareAnonymousUsage;
    private readonly ToggleSwitch enablePenTablet;
    private readonly ToggleSwitch allowSameAccountAccess;
    private readonly ToggleSwitch allowRemoteSupport;
    private readonly SettingsSelect verificationMethod;
    private readonly SettingsSelect codeMode;
    private readonly SettingsCard verificationCard;
    private readonly SettingsRow verificationRow;
    private readonly SettingsRow codeModeRow;
    private readonly ToggleSwitch allowFileTransferDuringSupport;
    private readonly ToggleSwitch allowRemoteBoot;
    private readonly SettingsSelect closingBehavior;
    private readonly SettingsSelect language;
    private readonly SettingsSelect proxyMode;
    private readonly ProxyManualPanel proxyManual;
    private readonly SettingsRow proxyHeaderRow;
    private readonly SettingsRow proxyManualRow;
    private readonly SettingsCard proxyCard;
    private readonly SettingsRow downloadRow;
    private readonly Label statusLabel;
    private readonly System.Windows.Forms.Timer statusTimer;
    private readonly List<SettingsTabButton> tabButtons = [];
    private readonly Dictionary<SettingsTab, FlowLayoutPanel> tabContents = [];
    private readonly List<string> controllerShortcuts;
    private readonly Dictionary<string, string> functionShortcuts;
    private readonly Dictionary<string, SettingsRow> functionShortcutRows = [];
    private readonly Dictionary<string, ShortcutAccessory> functionShortcutAccessories = [];
    private SettingsCard controllerShortcutsCard = null!;
    private SettingsCard functionShortcutsCard = null!;
    private readonly string serverUrl;
    private AppPreferences baseline;
    private string downloadDirectory;
    private string customCode = string.Empty;
    private SettingsTab currentTab;
    private bool suppressEvents;
    private bool proxyTesting;

    public SettingsView(
        AppPreferences preferences,
        Func<AppPreferences, string?> savePreferences)
    {
        this.savePreferences = savePreferences;
        baseline = Clone(preferences);
        downloadDirectory = preferences.DownloadDirectory;
        customCode = preferences.CustomCode?.Trim() ?? string.Empty;
        controllerShortcuts = NormalizeControllerShortcuts(preferences.ControllerShortcuts);
        functionShortcuts = KeyboardShortcutCatalog.Resolve(preferences.FunctionShortcuts);
        serverUrl = GetServerUrl();
        BackColor = SettingsCanvas;
        Dock = DockStyle.Fill;
        Font = AppTheme.Font(10);

        startWithWindows = CreateToggle(preferences.StartWithWindows);
        keepComputerAwake = CreateToggle(preferences.KeepComputerAwake);
        virtualDisplay = CreateToggle(preferences.VirtualDisplayEnabled);
        automaticUpdateChecks = CreateToggle(preferences.AutomaticUpdateChecks);
        showFileDropOverlay = CreateToggle(preferences.ShowFileDropOverlay);
        clipboardDetection = CreateToggle(preferences.RemoteSupportClipboardDetection);
        shareAnonymousUsage = CreateToggle(preferences.ShareAnonymousUsage);
        enablePenTablet = CreateToggle(preferences.EnablePenTablet);
        allowSameAccountAccess = CreateToggle(preferences.AllowSameAccountAccess);
        allowRemoteSupport = CreateToggle(preferences.AllowRemoteSupport);
        allowFileTransferDuringSupport = CreateToggle(
            preferences.AllowFileTransferDuringRemoteSupport);
        verificationMethod = new SettingsSelect(
            VerificationMethods,
            Math.Max(0, Array.IndexOf(VerificationMethods, preferences.VerificationMethod)))
        {
            AccessibleName = "Verification method",
            Font = AppTheme.Font(8.4f),
            TextInset = 8,
            Width = 138,
        };
        verificationMethod.SelectedIndexChanged += (_, _) =>
        {
            SaveCurrent();
            UpdateVerificationLayout();
        };
        codeMode = new SettingsSelect(
            CodeModes,
            Math.Max(0, Array.IndexOf(CodeModes, preferences.CodeMode)))
        {
            AccessibleName = "Code mode",
            Font = AppTheme.Font(8.4f),
            TextInset = 8,
            Width = 166,
        };
        codeMode.SelectedIndexChanged += (_, _) => SaveCurrent();
        allowRemoteBoot = new ToggleSwitch
        {
            Checked = false,
            Enabled = false,
            OnColor = SettingsAccent,
            Size = ToggleSize,
        };

        closingBehavior = new SettingsSelect(
            new[] { "Minimize to Tray", "Exit NexaDesk" },
            preferences.MinimizeToTray ? 0 : 1)
        {
            AccessibleName = "On closing window",
            Width = 140,
        };
        closingBehavior.SelectedIndexChanged += (_, _) =>
        {
            if (!suppressEvents)
            {
                SaveCurrent();
            }
        };
        language = new SettingsSelect(new[] { "English" }, 0)
        {
            AccessibleName = "Language",
            Width = 120,
        };

        proxyMode = new SettingsSelect(
            ProxyModes,
            Math.Max(0, Array.IndexOf(ProxyModes, preferences.ProxyMode)),
            menuItemHeight: 30,
            menuItemWidth: 118,
            menuFontSize: 9.2f)
        {
            AccessibleName = "Proxy Settings",
            Font = AppTheme.Font(9.2f),
            Size = new Size(120, 22),
            TextInset = 10,
        };
        proxyManual = new ProxyManualPanel();
        proxyManual.SetValues(
            preferences.ProxyProtocol,
            preferences.ProxyAddress,
            preferences.ProxyPort,
            preferences.ProxyUsername,
            preferences.ProxyPassword);
        proxyManual.TestRequested += async (_, _) => await TestProxyAsync();
        proxyManual.EnableRequested += (_, _) => SaveProxyManual();

        var downloadActions = new SettingsIconPair(
            SettingsIcon.Pencil,
            "Change folder",
            (_, _) => BrowseDownloadDirectory(),
            SettingsIcon.FolderOpen,
            "Open folder",
            (_, _) => OpenDownloadDirectory());

        var general = CreateTabContent(SettingsTab.General);
        var security = CreateTabContent(SettingsTab.Security);
        var keyboard = CreateTabContent(SettingsTab.Keyboard);
        var network = CreateTabContent(SettingsTab.Network);

        var allowRow = CreateRow(
            "Allow Remote Boot",
            "Test the availability of this device to turn-on remotely.",
            SettingsIcon.None,
            new ToggleAccessory(allowRemoteBoot),
            72,
            linkText: "Test the availability",
            linkAction: TestRemoteBootAvailability);
        allowRow.TitleTop = 13;
        AddCard(general, CreateCard(
            CreateRow(
                "Start with Windows",
                null,
                SettingsIcon.StartupCheck,
                new ToggleAccessory(startWithWindows),
                72,
                divider: true),
            allowRow));
        AddCard(general, CreateCard(CreateRow(
            "Keep computer awake",
            "Prevent the system from sleeping while the app is running.",
            SettingsIcon.MonitorSparkle,
            new ToggleAccessory(keepComputerAwake),
            70)));
        var virtualDisplayInstalled = NexaDeskVirtualDisplay.IsDriverInstalled;
        virtualDisplay.Enabled = virtualDisplayInstalled;
        AddCard(general, CreateCard(CreateRow(
            "Virtual display",
            virtualDisplayInstalled
                ? "Automatically create a virtual display during remote sessions."
                : "Not installed. Reinstall NexaDesk with the Virtual display option enabled.",
            SettingsIcon.VirtualDisplay,
            new ToggleAccessory(virtualDisplay),
            78)));
        AddCard(general, CreateCard(CreateRow(
            "Automatic updates",
            "When enabled, updates will install automatically when the computer is idle to " +
            "avoid interruptions (updates are unavailable while the computer is sleeping).",
            SettingsIcon.UpdateA,
            new ToggleAccessory(automaticUpdateChecks),
            83)));
        AddCard(general, CreateCard(CreateRow(
            "Show file drop overlay while controlled",
            "When enabled, you can send files to the controller by dragging",
            SettingsIcon.MonitorOverlay,
            new ToggleAccessory(showFileDropOverlay),
            70)));
        AddCard(general, CreateCard(CreateRow(
            "Remote Support clipboard detection",
            "Detect Remote Support invitations in the clipboard to connect faster",
            SettingsIcon.Clipboard,
            new ToggleAccessory(clipboardDetection),
            70)));

        downloadRow = CreateRow(
            "Path for transferred files",
            downloadDirectory,
            SettingsIcon.Folder,
            downloadActions,
            70);
        AddCard(general, CreateCard(downloadRow));
        AddCard(general, CreateCard(CreateRow(
            "On closing window",
            null,
            SettingsIcon.MonitorPower,
            closingBehavior,
            70)));
        AddCard(general, CreateCard(CreateRow(
            "Language",
            null,
            SettingsIcon.Language,
            language,
            70)));
        AddCard(general, CreateCard(CreateRow(
            "Enable pen tablet",
            null,
            SettingsIcon.Pen,
            new ToggleAccessory(enablePenTablet),
            70)));
        var helpRow = CreateRow(
            "Help improve NexaDesk",
            "Share anonymous data on the apps used during remote sessions. This setting " +
            "applies to devices under your account. Learn more",
            SettingsIcon.ShieldHeart,
            new ToggleAccessory(shareAnonymousUsage),
            75,
            linkText: "Learn more",
            linkAction: ShowUsageInfo,
            inlineLink: true);
        helpRow.TitleTop = 9;
        helpRow.DescriptionTop = 33;
        AddCard(general, CreateCard(helpRow));
        AddCard(general, CreateCard(CreateRow(
            "Delete account",
            null,
            SettingsIcon.PeopleMinus,
            CreateButton("Start", 80, (_, _) => ShowDeleteAccountInfo(), 24),
            70)));

        var sameAccountRow = CreateRow(
            "Allow same-account access to this device",
            null,
            SettingsIcon.LaptopSignal,
            new ToggleAccessory(allowSameAccountAccess, tightSpacing: true),
            70);
        sameAccountRow.TitleTop = 23;
        AddCard(security, CreateCard(sameAccountRow));
        var allowSupportRow = CreateRow(
            "Allow Remote Support",
            null,
            SettingsIcon.Devices,
            new ToggleAccessory(allowRemoteSupport, tightSpacing: true),
            70);
        allowSupportRow.TitleTop = 23;
        AddCard(security, CreateCard(allowSupportRow));
        verificationRow = CreateRow(
            "Verification method",
            "Initiate remote assistance using [Device ID] and [Verification Code].",
            SettingsIcon.VerificationDocument,
            verificationMethod,
            73,
            divider: true);
        verificationRow.TitleTop = 14;
        verificationRow.DescriptionTop = 40;
        verificationRow.AccessoryTop = 23;
        codeModeRow = CreateRow(
            "Connect via Code",
            null,
            SettingsIcon.None,
            codeMode,
            69);
        verificationCard = CreateCard(verificationRow, codeModeRow);
        AddCard(security, verificationCard);
        UpdateVerificationLayout();
        var fileTransferRow = CreateRow(
            "Allow file transfer during remote assistance",
            "When enabled, files can be transferred via copy-paste or drag-and-drop",
            SettingsIcon.FileCopy,
            new ToggleAccessory(allowFileTransferDuringSupport, tightSpacing: true),
            70);
        fileTransferRow.TitleTop = 13;
        fileTransferRow.DescriptionTop = 40;
        AddCard(security, CreateCard(fileTransferRow));

        BuildKeyboardTab(keyboard, preferences);

        var proxyHeaderRow = CreateRow(
            "Proxy Settings",
            null,
            SettingsIcon.ProxyServer,
            proxyMode,
            56,
            divider: true);
        proxyHeaderRow.TitleTop = 17;
        proxyHeaderRow.AccessoryTop = 17;
        this.proxyHeaderRow = proxyHeaderRow;
        proxyManualRow = new SettingsRow(
            string.Empty,
            null,
            SettingsIcon.None,
            null,
            339,
            false,
            null,
            null,
            false);
        proxyManual.Dock = DockStyle.Fill;
        proxyManualRow.Controls.Add(proxyManual);
        proxyManual.BringToFront();
        proxyCard = CreateCard(proxyHeaderRow, proxyManualRow);
        AddCard(network, proxyCard);
        var manualVisible = proxyMode.SelectedIndex == 2;
        proxyCard.SetRowVisible(proxyManualRow, manualVisible);
        proxyHeaderRow.ShowDivider = manualVisible;
        proxyMode.SelectedIndexChanged += (_, _) =>
        {
            if (suppressEvents)
            {
                return;
            }

            var manual = proxyMode.SelectedIndex == 2;
            proxyCard.SetRowVisible(proxyManualRow, manual);
            proxyHeaderRow.ShowDivider = manual;
            SaveCurrent();
        };

        var generalTab = new SettingsTabButton("General", SettingsTab.General);
        var securityTab = new SettingsTabButton("Security", SettingsTab.Security);
        var keyboardTab = new SettingsTabButton("Keyboard", SettingsTab.Keyboard);
        var networkTab = new SettingsTabButton("Network", SettingsTab.Network);
        foreach (var tab in new[] { generalTab, securityTab, keyboardTab, networkTab })
        {
            tab.Selected += (_, _) => SelectTab(tab.Tab);
            tabButtons.Add(tab);
            Controls.Add(tab);
        }

        statusLabel = new Label
        {
            AutoEllipsis = true,
            AutoSize = false,
            BackColor = SettingsCanvas,
            Font = AppTheme.Font(8.7f),
            ForeColor = AppTheme.Success,
            TextAlign = ContentAlignment.MiddleRight,
            Visible = false,
        };
        Controls.Add(statusLabel);
        statusLabel.BringToFront();

        statusTimer = new System.Windows.Forms.Timer { Interval = 4000 };
        statusTimer.Tick += (_, _) =>
        {
            statusTimer.Stop();
            statusLabel.Visible = false;
        };

        Resize += (_, _) => LayoutSettings();
        Load += (_, _) =>
        {
            LayoutSettings();
            SelectTab(currentTab);
        };
        SelectTab(SettingsTab.General);
    }

    public void SetStatus(string message, bool error = false)
    {
        statusLabel.ForeColor = error ? AppTheme.Danger : AppTheme.Success;
        statusLabel.Text = message;
        statusLabel.Visible = !string.IsNullOrEmpty(message);
        statusTimer.Stop();
        if (!error && statusLabel.Visible)
        {
            statusTimer.Start();
        }

        statusLabel.BringToFront();
    }

    public void RefreshFromPreferences(AppPreferences preferences)
    {
        baseline = Clone(preferences);
        downloadDirectory = preferences.DownloadDirectory;
        customCode = preferences.CustomCode?.Trim() ?? string.Empty;
        var normalizedShortcuts = NormalizeControllerShortcuts(preferences.ControllerShortcuts);
        controllerShortcuts.Clear();
        controllerShortcuts.AddRange(normalizedShortcuts);
        functionShortcuts.Clear();
        foreach (var pair in KeyboardShortcutCatalog.Resolve(preferences.FunctionShortcuts))
        {
            functionShortcuts[pair.Key] = pair.Value;
        }

        suppressEvents = true;
        RefreshControllerShortcutRows();
        foreach (var definition in KeyboardShortcutCatalog.Definitions)
        {
            ShortcutChord.TryParse(functionShortcuts[definition.Id], out var chord);
            UpdateFunctionShortcut(definition.Id, chord);
        }
        startWithWindows.Checked = preferences.StartWithWindows;
        keepComputerAwake.Checked = preferences.KeepComputerAwake;
        virtualDisplay.Checked = preferences.VirtualDisplayEnabled;
        automaticUpdateChecks.Checked = preferences.AutomaticUpdateChecks;
        showFileDropOverlay.Checked = preferences.ShowFileDropOverlay;
        clipboardDetection.Checked = preferences.RemoteSupportClipboardDetection;
        shareAnonymousUsage.Checked = preferences.ShareAnonymousUsage;
        enablePenTablet.Checked = preferences.EnablePenTablet;
        allowSameAccountAccess.Checked = preferences.AllowSameAccountAccess;
        allowRemoteSupport.Checked = preferences.AllowRemoteSupport;
        allowFileTransferDuringSupport.Checked =
            preferences.AllowFileTransferDuringRemoteSupport;
        verificationMethod.SelectedIndex = Math.Max(
            0,
            Array.IndexOf(VerificationMethods, preferences.VerificationMethod));
        codeMode.SelectedIndex = Math.Max(0, Array.IndexOf(CodeModes, preferences.CodeMode));
        UpdateVerificationLayout();
        closingBehavior.SelectedIndex = preferences.MinimizeToTray ? 0 : 1;
        downloadRow.Description = downloadDirectory;
        proxyMode.SelectedIndex = ProxyModeIndex(preferences.ProxyMode);
        proxyManual.SetValues(
            preferences.ProxyProtocol,
            preferences.ProxyAddress,
            preferences.ProxyPort,
            preferences.ProxyUsername,
            preferences.ProxyPassword);
        var proxyManualVisible = proxyMode.SelectedIndex == 2;
        proxyCard.SetRowVisible(proxyManualRow, proxyManualVisible);
        proxyHeaderRow.ShowDivider = proxyManualVisible;
        suppressEvents = false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            statusTimer.Dispose();
        }

        base.Dispose(disposing);
    }

    private void SelectTab(SettingsTab tab)
    {
        currentTab = tab;
        for (var index = 0; index < tabButtons.Count; index++)
        {
            tabButtons[index].Active = index == (int)tab;
        }

        foreach (var pair in tabContents)
        {
            pair.Value.Visible = pair.Key == tab;
        }

        if (tabContents.TryGetValue(tab, out var content))
        {
            content.AutoScrollPosition = Point.Empty;
            FitCards(content);
            content.PerformLayout();
        }
    }

    private void LayoutSettings()
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0)
        {
            return;
        }

        foreach (var content in tabContents.Values)
        {
            content.Bounds = new Rectangle(
                0,
                ContentTop,
                ClientSize.Width,
                Math.Max(0, ClientSize.Height - ContentTop));
        }

        var x = -1;
        foreach (var tab in tabButtons)
        {
            tab.Location = new Point(x, 0);
            x += tab.Width + 32;
        }

        statusLabel.Bounds = new Rectangle(
            Math.Max(0, ClientSize.Width - 300),
            10,
            Math.Min(300, ClientSize.Width),
            30);
        statusLabel.BringToFront();
    }

    private FlowLayoutPanel CreateTabContent(SettingsTab tab)
    {
        var flow = new FlowLayoutPanel
        {
            AutoScroll = true,
            BackColor = SettingsCanvas,
            FlowDirection = FlowDirection.TopDown,
            Margin = Padding.Empty,
            Padding = new Padding(0, 0, 18, 0),
            Visible = false,
            WrapContents = false,
        };
        flow.ClientSizeChanged += (_, _) => FitCards(flow);
        Controls.Add(flow);
        tabContents[tab] = flow;
        return flow;
    }

    private static void AddCard(FlowLayoutPanel flow, SettingsCard card)
    {
        flow.Controls.Add(card);
    }

    private static SettingsCard CreateCard(params SettingsRow[] rows) => new(rows);

    private static SettingsRow CreateRow(
        string title,
        string? description,
        SettingsIcon icon,
        Control? accessory,
        int height,
        bool divider = false,
        string? linkText = null,
        Action? linkAction = null,
        bool inlineLink = false) =>
        new(title, description, icon, accessory, height, divider, linkText, linkAction, inlineLink);

    private static FlatButton CreateButton(string text, int width, EventHandler click, int height = 32)
    {
        var button = new FlatButton
        {
            CornerRadius = 7,
            Font = AppTheme.Font(9.2f),
            ShowFocusRing = false,
            Size = new Size(width, height),
            Style = FlatButtonStyle.Secondary,
            Text = text,
        };
        button.Click += click;
        return button;
    }

    private void BuildKeyboardTab(FlowLayoutPanel keyboard, AppPreferences preferences)
    {
        var addShortcut = CreateButton(
            "Add",
            78,
            (_, _) => AddControllerShortcut(),
            26);
        var controllerHeader = CreateRow(
            "Shortcuts handled by controller only",
            "The following shortcuts are handled locally and will not be sent to the remote device.",
            SettingsIcon.Keyboard,
            addShortcut,
            89,
            divider: true);
        controllerHeader.TitleTop = 20;
        controllerHeader.DescriptionTop = 44;
        controllerHeader.DividerInset = 11;
        controllerShortcutsCard = CreateCard(controllerHeader);
        AddCard(keyboard, controllerShortcutsCard);
        RefreshControllerShortcutRows();

        var restoreFunctions = CreateButton(
            "Restore Defaults",
            120,
            (_, _) => RestoreFunctionShortcuts(),
            26);
        var functionHeader = CreateRow(
            "Function Shortcuts",
            "The following shortcuts trigger their functions locally and aren't sent to " +
            "the host device.",
            SettingsIcon.Keyboard,
            restoreFunctions,
            90,
            divider: true);
        functionHeader.TitleTop = 20;
        functionHeader.DescriptionTop = 44;
        functionHeader.DividerInset = 11;

        var functionRows = new List<SettingsRow> { functionHeader };
        foreach (var definition in KeyboardShortcutCatalog.Definitions)
        {
            ShortcutChord.TryParse(functionShortcuts[definition.Id], out var chord);
            var definitionId = definition.Id;
            var accessory = new ShortcutAccessory(
                chord,
                leftAlign: false,
                stretch: false);
            accessory.EditRequested += (_, _) => EditFunctionShortcut(definitionId);
            var row = CreateRow(
                definition.Label,
                null,
                SettingsIcon.None,
                accessory,
                53,
                divider: true);
            row.DividerInset = 11;
            functionShortcutRows[definitionId] = row;
            functionShortcutAccessories[definitionId] = accessory;
            functionRows.Add(row);
        }

        functionRows[^1].ShowDivider = false;
        functionShortcutsCard = CreateCard(functionRows.ToArray());
        AddCard(keyboard, functionShortcutsCard);
    }

    private void RefreshControllerShortcutRows()
    {
        controllerShortcutsCard.RemoveRowsAfter(0);
        if (controllerShortcuts.Count == 0)
        {
            var empty = CreateRow(
                "No shortcuts configured",
                null,
                SettingsIcon.None,
                null,
                44);
            empty.TitleMuted = true;
            controllerShortcutsCard.AddRow(empty);
            return;
        }

        var rows = new List<SettingsRow>();
        foreach (var shortcut in controllerShortcuts)
        {
            var value = shortcut;
            ShortcutChord.TryParse(value, out var chord);
            var accessory = new ShortcutAccessory(
                chord,
                leftAlign: true,
                stretch: true);
            accessory.EditRequested += (_, _) => EditControllerShortcut(value);
            var row = CreateRow(
                string.Empty,
                null,
                SettingsIcon.None,
                accessory,
                44,
                divider: true);
            row.DividerInset = 11;
            rows.Add(row);
            controllerShortcutsCard.AddRow(row);
        }

        if (rows.Count > 0)
        {
            rows[^1].ShowDivider = false;
        }
    }

    private void AddControllerShortcut()
    {
        var prompt = KeyboardShortcutDialog.PromptAddController(
            FindForm(),
            CollectUsedChords(null, null));
        if (prompt is not { } result || result.Delete ||
            !ShortcutChord.TryParse(result.Chord, out var chord) ||
            chord.IsEmpty)
        {
            return;
        }

        var formatted = chord.Format();
        if (controllerShortcuts.Any(existing =>
                string.Equals(existing, formatted, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        controllerShortcuts.Add(formatted);
        RefreshControllerShortcutRows();
        SaveCurrent();
        SetStatus("Shortcut added");
    }

    private void EditControllerShortcut(string current)
    {
        if (!ShortcutChord.TryParse(current, out var initial))
        {
            return;
        }

        var prompt = KeyboardShortcutDialog.PromptEditController(
            FindForm(),
            initial,
            CollectUsedChords(null, current));
        if (prompt is not { } result)
        {
            return;
        }

        if (result.Delete)
        {
            controllerShortcuts.RemoveAll(existing =>
                string.Equals(existing, current, StringComparison.OrdinalIgnoreCase));
            RefreshControllerShortcutRows();
            SaveCurrent();
            SetStatus("Shortcut deleted");
            return;
        }

        if (!ShortcutChord.TryParse(result.Chord, out var updated) || updated.IsEmpty)
        {
            return;
        }

        var formatted = updated.Format();
        var index = controllerShortcuts.FindIndex(existing =>
            string.Equals(existing, current, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return;
        }

        controllerShortcuts[index] = formatted;
        RefreshControllerShortcutRows();
        SaveCurrent();
        SetStatus("Shortcut updated");
    }

    private void EditFunctionShortcut(string definitionId)
    {
        var definition = KeyboardShortcutCatalog.Find(definitionId);
        if (definition is null)
        {
            return;
        }

        ShortcutChord.TryParse(functionShortcuts[definitionId], out var initial);
        ShortcutChord.TryParse(definition.DefaultChord, out var defaultChord);
        var prompt = KeyboardShortcutDialog.PromptFunction(
            FindForm(),
            definition.Label,
            initial,
            defaultChord,
            CollectUsedChords(definitionId, null));
        if (prompt is not { } result)
        {
            return;
        }

        ShortcutChord.TryParse(result.Chord, out var updated);
        functionShortcuts[definitionId] = updated.Format();
        UpdateFunctionShortcut(definitionId, updated);
        SaveCurrent();
        SetStatus("Shortcut updated");
    }

    private void RestoreFunctionShortcuts()
    {
        foreach (var definition in KeyboardShortcutCatalog.Definitions)
        {
            functionShortcuts[definition.Id] = definition.DefaultChord;
            ShortcutChord.TryParse(definition.DefaultChord, out var chord);
            UpdateFunctionShortcut(definition.Id, chord);
        }

        SaveCurrent();
        SetStatus("Function shortcuts restored");
    }

    private void UpdateFunctionShortcut(string definitionId, ShortcutChord chord)
    {
        if (functionShortcutAccessories.TryGetValue(definitionId, out var accessory))
        {
            accessory.SetChord(chord);
        }

        if (functionShortcutRows.TryGetValue(definitionId, out var row))
        {
            row.Relayout();
        }
    }

    private List<ShortcutChord> CollectUsedChords(
        string? excludedFunctionId,
        string? excludedControllerShortcut)
    {
        var used = new List<ShortcutChord>();
        foreach (var value in controllerShortcuts)
        {
            if (excludedControllerShortcut is not null &&
                string.Equals(value, excludedControllerShortcut, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (ShortcutChord.TryParse(value, out var chord) && !chord.IsEmpty)
            {
                used.Add(chord);
            }
        }

        foreach (var definition in KeyboardShortcutCatalog.Definitions)
        {
            if (string.Equals(definition.Id, excludedFunctionId, StringComparison.Ordinal))
            {
                continue;
            }

            if (functionShortcuts.TryGetValue(definition.Id, out var value) &&
                ShortcutChord.TryParse(value, out var chord) &&
                !chord.IsEmpty)
            {
                used.Add(chord);
            }
        }

        return used;
    }

    private static List<string> NormalizeControllerShortcuts(IEnumerable<string>? shortcuts)
    {
        var result = new List<string>();
        if (shortcuts is null)
        {
            return result;
        }

        foreach (var value in shortcuts)
        {
            if (!ShortcutChord.TryParse(value, out var chord) || chord.IsEmpty)
            {
                continue;
            }

            var formatted = chord.Format();
            if (!result.Any(existing =>
                    string.Equals(existing, formatted, StringComparison.OrdinalIgnoreCase)))
            {
                result.Add(formatted);
            }
        }

        return result;
    }

    private ToggleSwitch CreateToggle(bool value)
    {
        var toggle = new ToggleSwitch
        {
            Checked = value,
            OnColor = SettingsAccent,
            Size = ToggleSize,
        };
        toggle.CheckedChanged += (_, _) => SaveCurrent();
        return toggle;
    }

    private void UpdateVerificationLayout()
    {
        var hostApproval = verificationMethod.SelectedIndex ==
            Array.IndexOf(VerificationMethods, "Host approval");
        var twoStep = verificationMethod.SelectedIndex ==
            Array.IndexOf(VerificationMethods, "Two-step verification");
        verificationRow.Description = hostApproval
            ? "No code required. The host must manually approve connection requests."
            : twoStep
                ? "Requires both [Verification Code] and host approval to connect."
                : "Initiate remote assistance using [Device ID] and [Verification Code].";
        verificationRow.DescriptionTop = hostApproval ? 35 : 40;
        verificationRow.AccessoryTop = hostApproval ? 31 : 23;
        verificationCard.SetRowHeight(verificationRow, hostApproval ? 84 : 73);
        verificationRow.ShowDivider = !hostApproval;
        verificationCard.SetRowVisible(codeModeRow, !hostApproval);
    }

    private void SaveCurrent()
    {
        if (suppressEvents)
        {
            return;
        }

        var updated = Clone(baseline);
        updated.StartWithWindows = startWithWindows.Checked;
        updated.KeepComputerAwake = keepComputerAwake.Checked;
        updated.VirtualDisplayEnabled = virtualDisplay.Checked;
        updated.AutomaticUpdateChecks = automaticUpdateChecks.Checked;
        updated.ShowFileDropOverlay = showFileDropOverlay.Checked;
        updated.RemoteSupportClipboardDetection = clipboardDetection.Checked;
        updated.ShareAnonymousUsage = shareAnonymousUsage.Checked;
        updated.EnablePenTablet = enablePenTablet.Checked;
        updated.AllowSameAccountAccess = allowSameAccountAccess.Checked;
        updated.AllowRemoteSupport = allowRemoteSupport.Checked;
        updated.AllowFileTransferDuringRemoteSupport =
            allowFileTransferDuringSupport.Checked;
        updated.VerificationMethod = VerificationMethods[verificationMethod.SelectedIndex];
        updated.CodeMode = CodeModes[codeMode.SelectedIndex];
        updated.CustomCode = customCode;
        updated.MinimizeToTray = closingBehavior.SelectedIndex == 0;
        updated.DownloadDirectory = downloadDirectory;
        updated.ControllerShortcuts = [.. controllerShortcuts];
        updated.FunctionShortcuts = new Dictionary<string, string>(functionShortcuts);
        updated.ProxyMode = ProxyModes[proxyMode.SelectedIndex];
        updated.ProxyProtocol = proxyManual.Protocol;
        updated.ProxyAddress = proxyManual.Address;
        updated.ProxyPort = proxyManual.Port;
        updated.ProxyUsername = proxyManual.Username;
        updated.ProxyPassword = proxyManual.Password;

        var error = savePreferences(updated);
        if (error is null)
        {
            baseline = updated;
            SetStatus("Saved");
            return;
        }

        SetStatus(error, error: true);
        RefreshFromPreferences(baseline);
    }

    private void BrowseDownloadDirectory()
    {
        var initialDirectory = Directory.Exists(downloadDirectory)
            ? downloadDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose the folder for files received during remote sessions.",
            SelectedPath = initialDirectory,
            ShowNewFolderButton = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var updated = Clone(baseline);
        updated.DownloadDirectory = dialog.SelectedPath;
        var error = savePreferences(updated);
        if (error is not null)
        {
            SetStatus(error, error: true);
            return;
        }

        baseline = updated;
        downloadDirectory = dialog.SelectedPath;
        downloadRow.Description = downloadDirectory;
        SetStatus("Download folder updated");
    }

    private void OpenDownloadDirectory()
    {
        try
        {
            Directory.CreateDirectory(downloadDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{downloadDirectory}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (
            ex is Win32Exception or InvalidOperationException or IOException or
            UnauthorizedAccessException or ArgumentException)
        {
            SetStatus($"Cannot open the folder: {ex.Message}", error: true);
        }
    }

    private void ShowUsageInfo()
    {
        MessageBox.Show(
            this,
            "NexaDesk only counts which apps are used during remote sessions when this setting " +
            "is on. Screen contents, keystrokes, and files are never collected.",
            "Help improve NexaDesk",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private void ShowDeleteAccountInfo()
    {
        MessageBox.Show(
            this,
            "Account deletion is not available in this build. Contact support at " +
            "https://cslink.web.id/ to remove your account.",
            "Delete account",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private void TestRemoteBootAvailability()
    {
        MessageBox.Show(
            this,
            "Remote Boot is not available for this device in the current build.",
            "Allow Remote Boot",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private static int ProxyModeIndex(string? mode) =>
        mode switch
        {
            "System Proxy" => 1,
            "Manual" => 2,
            _ => 0,
        };

    private async Task TestProxyAsync()
    {
        if (proxyTesting || !proxyManual.IsValid)
        {
            return;
        }

        var options = new RemoteProxyOptions
        {
            Mode = RemoteProxyMode.Manual,
            Protocol = string.Equals(
                proxyManual.Protocol,
                "SOCKS5",
                StringComparison.OrdinalIgnoreCase)
                ? RemoteProxyProtocol.Socks5
                : RemoteProxyProtocol.Http,
            Host = proxyManual.Address,
            Port = int.TryParse(proxyManual.Port, out var port) ? port : 0,
            Username = proxyManual.Username,
            Password = proxyManual.Password,
        };

        proxyTesting = true;
        proxyManual.SetBusy(true);
        bool available;
        try
        {
            available = await ProxyRuntime.TestAsync(options, serverUrl);
        }
        finally
        {
            proxyTesting = false;
            proxyManual.SetBusy(false);
        }

        if (available)
        {
            SetStatus("Proxy is available");
        }
        else
        {
            ShowProxyWarning();
        }
    }

    private void SaveProxyManual()
    {
        if (proxyManual.IsValid)
        {
            SaveCurrent();
        }
    }

    private void ShowProxyWarning()
    {
        var owner = FindForm();
        if (owner is null)
        {
            return;
        }

        using var scrim = new ModalScrim(owner);
        using var dialog = new ProxyWarningDialog();
        scrim.Show(owner);
        try
        {
            dialog.ShowDialog(owner);
        }
        finally
        {
            if (scrim.Visible)
            {
                scrim.Close();
            }
        }
    }

    private void FitCards(FlowLayoutPanel flow)
    {
        var width = flow.ClientSize.Width - flow.Padding.Horizontal - 1;
        if (width <= 0)
        {
            return;
        }

        foreach (Control control in flow.Controls)
        {
            if (control is SettingsCard card)
            {
                card.Width = Math.Min(width, ContentWidth);
            }
        }
    }

    private static string GetServerUrl()
    {
        var configured = Environment.GetEnvironmentVariable("NEXA_REMOTE_SERVER_URL");
        return string.IsNullOrWhiteSpace(configured)
            ? "https://nexa-remote.cslink.web.id/"
            : configured;
    }

    private static AppPreferences Clone(AppPreferences preferences) => preferences.Clone();
}

internal sealed class SettingsTabButton : Control
{
    private readonly Font font;
    private bool active;
    private bool hovering;

    public SettingsTabButton(string text, SettingsTab tab)
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint,
            true);
        Text = text;
        Tab = tab;
        BackColor = SettingsView.SettingsCanvas;
        Cursor = Cursors.Hand;
        font = AppTheme.Font(9.2f);
        Height = 40;
        using (var metricsFont = AppTheme.Font(9f))
        {
            Width = TextRenderer.MeasureText(text, metricsFont).Width;
        }
        TabStop = true;
    }

    public SettingsTab Tab { get; }

    public bool Active
    {
        get => active;
        set
        {
            if (active == value)
            {
                return;
            }

            active = value;
            Invalidate();
        }
    }

    public event EventHandler? Selected;

    protected override void OnMouseEnter(EventArgs eventArgs)
    {
        hovering = true;
        Invalidate();
        base.OnMouseEnter(eventArgs);
    }

    protected override void OnMouseLeave(EventArgs eventArgs)
    {
        hovering = false;
        Invalidate();
        base.OnMouseLeave(eventArgs);
    }

    protected override void OnClick(EventArgs eventArgs)
    {
        Selected?.Invoke(this, EventArgs.Empty);
        base.OnClick(eventArgs);
    }

    protected override void OnKeyDown(KeyEventArgs eventArgs)
    {
        if (eventArgs.KeyCode is Keys.Enter or Keys.Space)
        {
            eventArgs.SuppressKeyPress = true;
            Selected?.Invoke(this, EventArgs.Empty);
            return;
        }

        base.OnKeyDown(eventArgs);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.Clear(BackColor);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var color = active
            ? Color.FromArgb(25, 25, 25)
            : hovering
                ? Color.FromArgb(17, 24, 39)
                : Color.FromArgb(75, 85, 99);
        var textWidth = TextRenderer.MeasureText(
            graphics,
            Text,
            font,
            new Size(1000, 100),
            TextFormatFlags.NoPadding).Width;
        TextRenderer.DrawText(
            graphics,
            Text,
            font,
            new Rectangle(1, 0, textWidth + 2, 36),
            color,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
                TextFormatFlags.NoPadding);
        if (active)
        {
            var underlineX = 2 + Math.Max(0, (textWidth - 16) / 2);
            var previousMode = graphics.SmoothingMode;
            graphics.SmoothingMode = SmoothingMode.None;
            using (var brush = new SolidBrush(SettingsView.SettingsAccent))
            {
                graphics.FillRectangle(brush, underlineX, 36, 16, 3);
            }
            graphics.SmoothingMode = previousMode;
        }

        if (Focused && ShowFocusCues)
        {
            ControlPaint.DrawFocusRectangle(
                graphics,
                new Rectangle(0, 4, Width, 30));
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            font.Dispose();
        }

        base.Dispose(disposing);
    }
}

internal sealed class SettingsCard : RoundedPanel
{
    private readonly List<SettingsRow> rows;
    private readonly HashSet<SettingsRow> hiddenRows = [];

    public SettingsCard(params SettingsRow[] rows)
    {
        this.rows = [.. rows];
        BackColor = Color.White;
        BorderColor = SettingsView.CardBorder;
        BorderThickness = 1;
        CornerRadius = 8;
        Margin = new Padding(0, 0, 0, 6);
        Padding = Padding.Empty;
        Size = new Size(600, this.rows.Sum(row => row.RowHeight) + 2);
        foreach (var row in this.rows)
        {
            Controls.Add(row);
        }

        LayoutRows();
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        if (BorderThickness <= 0 || BorderColor == Color.Transparent)
        {
            base.OnPaint(eventArgs);
            return;
        }

        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = new GraphicsPath();
        using (var outer = AppTheme.RoundedRect(
                   new RectangleF(
                       -0.5f,
                       -0.5f,
                       Width + 1,
                       Height + 1),
                   CornerRadius + 1))
        using (var inner = AppTheme.RoundedRect(
                   new RectangleF(
                       0.5f,
                       0.5f,
                       Width - 1,
                       Height - 1),
                   CornerRadius))
        {
            path.FillMode = FillMode.Alternate;
            path.AddPath(outer, false);
            path.AddPath(inner, false);
        }

        using var brush = new SolidBrush(BorderColor);
        eventArgs.Graphics.FillPath(brush, path);

        // Pixel-snap the bottom and right edges; the anti-aliased ring only
        // lands on the top and left rows because GDI+ centers pixels on integers.
        var previousMode = eventArgs.Graphics.SmoothingMode;
        eventArgs.Graphics.SmoothingMode = SmoothingMode.None;
        eventArgs.Graphics.FillRectangle(brush, 0, Height - 1, Width, 1);
        eventArgs.Graphics.FillRectangle(brush, Width - 1, 0, 1, Height);
        eventArgs.Graphics.SmoothingMode = previousMode;
    }

    protected override void OnResize(EventArgs eventArgs)
    {
        base.OnResize(eventArgs);
        LayoutRows();
    }

    public void SetRowVisible(SettingsRow row, bool visible)
    {
        if (visible)
        {
            hiddenRows.Remove(row);
        }
        else
        {
            hiddenRows.Add(row);
        }

        row.Visible = visible;
        RecalculateHeight();
    }

    public void SetRowHeight(SettingsRow row, int height)
    {
        row.SetRowHeight(height);
        RecalculateHeight();
    }

    public void AddRow(SettingsRow row)
    {
        rows.Add(row);
        Controls.Add(row);
        RecalculateHeight();
    }

    public void RemoveRowsAfter(int index)
    {
        for (var rowIndex = rows.Count - 1; rowIndex > index; rowIndex--)
        {
            var row = rows[rowIndex];
            Controls.Remove(row);
            hiddenRows.Remove(row);
            rows.RemoveAt(rowIndex);
            row.Dispose();
        }

        RecalculateHeight();
    }

    private void RecalculateHeight()
    {
        Height = rows.Where(candidate => !hiddenRows.Contains(candidate))
            .Sum(candidate => candidate.RowHeight) + 2;
        LayoutRows();
    }

    private void LayoutRows()
    {
        var y = 1;
        var width = Math.Max(0, Width - 2);
        foreach (var row in rows)
        {
            if (hiddenRows.Contains(row))
            {
                continue;
            }

            row.SetBounds(1, y, width, row.RowHeight);
            y += row.RowHeight;
        }
    }
}

internal sealed class SettingsRow : Panel
{
    private static readonly Color TextMuted = Color.FromArgb(101, 101, 101);
    private static readonly Color LinkColor = SettingsView.SettingsAccent;
    private static readonly Color DividerColor = Color.FromArgb(229, 229, 229);

    private readonly Label titleLabel;
    private readonly Control? descriptionControl;
    private readonly LinkLabel? standaloneLink;
    private readonly SettingsIconControl? icon;
    private readonly Control? accessory;
    private readonly Panel? divider;
    private readonly Font descriptionFont;
    private readonly string? descriptionText;

    public SettingsRow(
        string title,
        string? description,
        SettingsIcon icon,
        Control? accessory,
        int height,
        bool divider,
        string? linkText,
        Action? linkAction,
        bool inlineLink)
    {
        RowHeight = height;
        BackColor = Color.White;
        Height = height;
        Margin = Padding.Empty;
        descriptionText = description;
        descriptionFont = AppTheme.Font(8.9f);

        titleLabel = new Label
        {
            AutoSize = false,
            BackColor = Color.Transparent,
            Font = AppFonts.CreateSemibold(9.6f),
            ForeColor = Color.FromArgb(25, 25, 25),
            Text = title,
            TextAlign = ContentAlignment.MiddleLeft,
            Visible = !string.IsNullOrEmpty(title),
        };
        Controls.Add(titleLabel);

        if (!string.IsNullOrEmpty(description))
        {
            if (inlineLink &&
                !string.IsNullOrEmpty(linkText) &&
                description.LastIndexOf(linkText, StringComparison.Ordinal) is var linkIndex &&
                linkIndex >= 0)
            {
                var link = new LinkLabel
                {
                    ActiveLinkColor = LinkColor,
                    AutoSize = false,
                    BackColor = Color.Transparent,
                    Font = descriptionFont,
                    ForeColor = TextMuted,
                    LinkBehavior = LinkBehavior.AlwaysUnderline,
                    LinkColor = LinkColor,
                    Text = description,
                    TextAlign = ContentAlignment.TopLeft,
                    VisitedLinkColor = LinkColor,
                };
                link.LinkArea = new LinkArea(linkIndex, linkText.Length);
                link.LinkClicked += (_, _) => linkAction?.Invoke();
                descriptionControl = link;
            }
            else
            {
                descriptionControl = new Label
                {
                    AutoEllipsis = true,
                    AutoSize = false,
                    BackColor = Color.Transparent,
                    Font = descriptionFont,
                    ForeColor = TextMuted,
                    Text = description,
                    TextAlign = ContentAlignment.TopLeft,
                };

                if (!string.IsNullOrEmpty(linkText) && linkAction is not null)
                {
                    standaloneLink = new LinkLabel
                    {
                        ActiveLinkColor = LinkColor,
                        AutoSize = false,
                        BackColor = Color.Transparent,
                        Font = descriptionFont,
                        LinkBehavior = LinkBehavior.AlwaysUnderline,
                        LinkColor = LinkColor,
                        Text = linkText,
                        TextAlign = ContentAlignment.TopLeft,
                        VisitedLinkColor = LinkColor,
                    };
                    standaloneLink.LinkArea = new LinkArea(0, linkText.Length);
                    standaloneLink.LinkClicked += (_, _) => linkAction();
                    Controls.Add(standaloneLink);
                }
            }

            Controls.Add(descriptionControl);
        }

        if (icon != SettingsIcon.None)
        {
            this.icon = new SettingsIconControl { Icon = icon };
            Controls.Add(this.icon);
        }

        if (accessory is not null)
        {
            this.accessory = accessory;
            Controls.Add(accessory);
        }

        if (divider)
        {
            this.divider = new Panel
            {
                BackColor = DividerColor,
                Height = 1,
            };
            Controls.Add(this.divider);
        }

        Resize += (_, _) => LayoutRow();
        LayoutRow();
    }

    public int RowHeight { get; private set; }

    public void SetRowHeight(int height)
    {
        if (RowHeight == height)
        {
            return;
        }

        RowHeight = height;
        Height = height;
        LayoutRow();
    }

    public int TitleTop { get; set; } = -1;

    public int DescriptionTop { get; set; } = -1;

    public int AccessoryTop { get; set; } = -1;

    public int DividerInset { get; set; }

    public bool ShowDivider
    {
        get => divider?.Visible ?? false;
        set
        {
            if (divider is not null)
            {
                divider.Visible = value;
            }
        }
    }

    public bool TitleMuted
    {
        set
        {
            titleLabel.ForeColor = TextMuted;
            titleLabel.Font = descriptionFont;
        }
    }

    public string Description
    {
        set
        {
            if (descriptionControl is Label label)
            {
                label.Text = value;
            }
        }
    }

    public void Relayout() => LayoutRow();

    private void LayoutRow()
    {
        if (Width <= 0)
        {
            return;
        }

        var hasDescription = descriptionControl is not null;
        var titleTop = TitleTop >= 0
            ? TitleTop
            : hasDescription
                ? 15
                : ((RowHeight - 22) / 2) - 2;
        titleLabel.SetBounds(56, titleTop, 10, 22);

        if (icon is not null)
        {
            icon.SetBounds(
                17,
                Math.Max(0, ((RowHeight - 28) / 2) - 1),
                28,
                28);
        }

        var accessoryMargin = accessory switch
        {
            ToggleAccessory => 14,
            SettingsIconPair => 16,
            SettingsSelect => 17,
            _ => 16,
        };
        if (accessory is not null)
        {
            if (accessory is ShortcutAccessory { Stretch: true } shortcutAccessory)
            {
                shortcutAccessory.Width = Math.Max(80, Width - 72);
            }

            accessory.Location = new Point(
                Math.Max(0, Width - accessory.Width - accessoryMargin),
                AccessoryTop >= 0
                    ? AccessoryTop
                    : Math.Max(0, (RowHeight - accessory.Height) / 2));
        }

        var textRight = accessory is null
            ? Width - 26
            : accessory.Left - (accessory is ToggleAccessory ? 14 : 14);
        var textWidth = Math.Max(80, textRight - 60);
        titleLabel.Width = textWidth;

        if (descriptionControl is not null)
        {
            var top = DescriptionTop >= 0 ? DescriptionTop : 39;
            var height = Math.Max(18, RowHeight - top - 10);
            var width = textWidth;
            var linkLeft = 0;
            if (standaloneLink is not null)
            {
                var measured = TextRenderer.MeasureText(descriptionText, descriptionFont).Width;
                var linkWidth = TextRenderer.MeasureText(standaloneLink.Text, descriptionFont).Width + 6;
                linkLeft = 56 + measured + 10;
                if (linkLeft + linkWidth <= 56 + textWidth)
                {
                    width = Math.Min(textWidth, measured + 2);
                    standaloneLink.SetBounds(linkLeft, top + 2, linkWidth, 20);
                }
                else
                {
                    // Not enough room beside the description; put the link on its own line.
                    height = Math.Min(height, 20);
                    standaloneLink.SetBounds(56, top + 21, linkWidth, 20);
                }
            }

            descriptionControl.SetBounds(56, top, width, height);
        }

        if (divider is not null)
        {
            divider.SetBounds(
                DividerInset,
                RowHeight - 1,
                Math.Max(0, Width - DividerInset * 2),
                1);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            descriptionFont.Dispose();
        }

        base.Dispose(disposing);
    }
}

internal sealed class ToggleAccessory : Panel
{
    private readonly Label stateLabel;

    public ToggleAccessory(ToggleSwitch toggle, bool tightSpacing = false)
    {
        BackColor = Color.White;
        Toggle = toggle;
        var height = Math.Max(22, toggle.Height);
        Size = new Size(86, height);
        stateLabel = new Label
        {
            AutoSize = false,
            BackColor = Color.Transparent,
            Font = AppTheme.Font(10f),
            ForeColor = Color.FromArgb(25, 25, 25),
            Text = toggle.Checked ? "On" : "Off",
            TextAlign = ContentAlignment.MiddleRight,
        };
        stateLabel.SetBounds(tightSpacing ? 14 : 5, -3, 32, height);
        Controls.Add(stateLabel);
        toggle.SetBounds(44, Math.Max(0, (height - toggle.Height) / 2), toggle.Width, toggle.Height);
        Controls.Add(toggle);
        if (tightSpacing)
        {
            toggle.BringToFront();
        }
        toggle.CheckedChanged += (_, _) =>
        {
            stateLabel.Text = toggle.Checked ? "On" : "Off";
        };
    }

    public ToggleSwitch Toggle { get; }
}

internal sealed class SettingsIconPair : Panel
{
    public SettingsIconPair(
        SettingsIcon firstIcon,
        string firstName,
        EventHandler firstClick,
        SettingsIcon secondIcon,
        string secondName,
        EventHandler secondClick)
    {
        BackColor = Color.White;
        Size = new Size(76, 32);
        var first = new SettingsIconControl
        {
            AccessibleName = firstName,
            Cursor = Cursors.Hand,
            Icon = firstIcon,
            Size = new Size(28, 28),
        };
        first.Click += firstClick;
        first.SetBounds(0, 2, 28, 28);
        Controls.Add(first);
        var second = new SettingsIconControl
        {
            AccessibleName = secondName,
            Cursor = Cursors.Hand,
            Icon = secondIcon,
            Size = new Size(28, 28),
        };
        second.Click += secondClick;
        second.SetBounds(46, 2, 28, 28);
        Controls.Add(second);
    }
}

internal sealed class ShortcutAccessory : Control
{
    private readonly Font chipFont = AppTheme.Font(8.6f);
    private readonly SettingsIconControl editButton;
    private readonly bool leftAlign;
    private readonly bool stretch;
    private ShortcutChord chord;

    public ShortcutAccessory(ShortcutChord chord, bool leftAlign, bool stretch)
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint,
            true);
        BackColor = Color.White;
        Height = 32;
        this.leftAlign = leftAlign;
        this.stretch = stretch;
        editButton = new SettingsIconControl
        {
            AccessibleName = "Edit shortcut",
            Cursor = Cursors.Hand,
            Icon = SettingsIcon.Pencil,
            Size = new Size(24, 24),
            TabStop = false,
        };
        editButton.Click += (_, _) => EditRequested?.Invoke(this, EventArgs.Empty);
        Controls.Add(editButton);
        SetChord(chord);
    }

    public event EventHandler? EditRequested;

    public bool Stretch => stretch;

    public void SetChord(ShortcutChord value)
    {
        chord = value;
        if (!stretch)
        {
            var chips = ShortcutChipPainter.TotalWidth(chord.Keycaps(), chipFont);
            Width = (chips > 0 ? chips + 8 : 0) + 24;
        }

        editButton.Location = new Point(Math.Max(0, Width - 24), (Height - 24) / 2);
        Invalidate();
    }

    protected override void OnResize(EventArgs eventArgs)
    {
        base.OnResize(eventArgs);
        if (editButton is not null)
        {
            editButton.Location = new Point(Math.Max(0, Width - 24), (Height - 24) / 2);
        }
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.Clear(Color.White);
        var keycaps = chord.Keycaps();
        if (keycaps.Count == 0)
        {
            return;
        }

        var totalWidth = ShortcutChipPainter.TotalWidth(keycaps, chipFont);
        var x = leftAlign
            ? 0
            : Math.Max(0, Width - 24 - 8 - totalWidth);
        var y = (Height - ShortcutChipPainter.Height) / 2;
        foreach (var keycap in keycaps)
        {
            ShortcutChipPainter.Draw(
                graphics,
                chipFont,
                keycap,
                x,
                y,
                ShortcutChipPainter.Height);
            x += ShortcutChipPainter.Measure(keycap, chipFont) +
                ShortcutChipPainter.Gap;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            chipFont.Dispose();
        }

        base.Dispose(disposing);
    }
}

internal sealed class SettingsSelect : Control
{
    private static readonly Color BorderColor = Color.FromArgb(209, 213, 219);
    private static readonly Color HoverBorderColor = Color.FromArgb(156, 163, 175);
    private static readonly Color TextColor = Color.FromArgb(31, 41, 55);
    private readonly string[] items;
    private readonly ContextMenuStrip menu;
    private int selectedIndex;
    private bool hovering;

    public SettingsSelect(
        string[] items,
        int selectedIndex,
        int menuItemHeight = 36,
        int menuItemWidth = 200,
        float menuFontSize = 10f)
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint,
            true);
        this.items = items;
        this.selectedIndex = Math.Clamp(selectedIndex, 0, items.Length - 1);
        BackColor = Color.White;
        AccessibleRole = AccessibleRole.ComboBox;
        Cursor = Cursors.Hand;
        Font = AppTheme.Font(9.2f);
        Size = new Size(140, 24);
        TabStop = true;

        menu = new ContextMenuStrip
        {
            AutoSize = true,
            BackColor = Color.White,
            DropShadowEnabled = true,
            Font = AppTheme.Font(menuFontSize),
            ForeColor = Color.FromArgb(31, 41, 55),
            Padding = new Padding(4),
            ShowCheckMargin = false,
            ShowImageMargin = false,
            Renderer = new SettingsSelectMenuRenderer(),
        };
        menu.HandleCreated += (_, _) => AppTheme.ApplyMenuRegion(menu);
        menu.SizeChanged += (_, _) => AppTheme.ApplyMenuRegion(menu);
        foreach (var item in items)
        {
            var entry = new ToolStripMenuItem(item)
            {
                AutoSize = false,
                Height = menuItemHeight,
                Width = menuItemWidth,
            };
            entry.Click += (_, _) => SelectedIndex = Array.IndexOf(items, item);
            menu.Items.Add(entry);
        }

        menu.Opening += (_, _) =>
        {
            for (var index = 0; index < menu.Items.Count; index++)
            {
                if (menu.Items[index] is ToolStripMenuItem entry)
                {
                    entry.Checked = index == this.selectedIndex;
                    entry.CheckState = entry.Checked ? CheckState.Checked : CheckState.Unchecked;
                }
            }
        };
    }

    public event EventHandler? SelectedIndexChanged;

    public int SelectedIndex
    {
        get => selectedIndex;
        set
        {
            var clamped = Math.Clamp(value, 0, items.Length - 1);
            if (selectedIndex == clamped)
            {
                return;
            }

            selectedIndex = clamped;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public int TextInset { get; set; } = 10;

    protected override void OnMouseEnter(EventArgs eventArgs)
    {
        hovering = true;
        Invalidate();
        base.OnMouseEnter(eventArgs);
    }

    protected override void OnMouseLeave(EventArgs eventArgs)
    {
        hovering = false;
        Invalidate();
        base.OnMouseLeave(eventArgs);
    }

    protected override void OnClick(EventArgs eventArgs)
    {
        Focus();
        menu.Show(this, new Point(0, Height + 2));
        base.OnClick(eventArgs);
    }

    protected override void OnKeyDown(KeyEventArgs eventArgs)
    {
        if (eventArgs.KeyCode is Keys.Enter or Keys.Space or Keys.Down)
        {
            eventArgs.SuppressKeyPress = true;
            menu.Show(this, new Point(0, Height + 2));
            return;
        }

        base.OnKeyDown(eventArgs);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.Clear(BackColor);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var disabled = !Enabled;
        using (var path = AppTheme.RoundedRect(
                   new RectangleF(0.5f, 0.5f, Width - 1, Height - 1),
                   5f))
        using (var fill = new SolidBrush(disabled ? Color.FromArgb(252, 252, 252) : Color.White))
        using (var pen = new Pen(
                   disabled
                       ? Color.FromArgb(236, 236, 236)
                       : hovering
                           ? HoverBorderColor
                           : BorderColor,
                   1f))
        {
            graphics.FillPath(fill, path);
            graphics.DrawPath(pen, path);
        }

        TextRenderer.DrawText(
            graphics,
            items[selectedIndex],
            Font,
            new Rectangle(TextInset, 1, Math.Max(10, Width - TextInset - 22), Height),
            disabled ? Color.FromArgb(156, 163, 175) : TextColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        using var chevron = new Pen(
            disabled ? Color.FromArgb(209, 213, 219) : Color.FromArgb(107, 114, 128),
            1.4f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        var centerY = Height / 2f;
        graphics.DrawLines(
            chevron,
            new[]
            {
                new PointF(Width - 20, centerY - 2.2f),
                new PointF(Width - 16, centerY + 2f),
                new PointF(Width - 12, centerY - 2.2f),
            });

        if (Focused && ShowFocusCues)
        {
            ControlPaint.DrawFocusRectangle(
                graphics,
                Rectangle.Inflate(ClientRectangle, -3, -3));
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            menu.Dispose();
        }

        base.Dispose(disposing);
    }
}

internal sealed class SettingsSelectMenuRenderer : ToolStripRenderer
{
    private static readonly Color ItemText = Color.FromArgb(31, 41, 55);
    private static readonly Color Hover = Color.FromArgb(243, 244, 246);
    private static readonly Color Line = Color.FromArgb(229, 231, 235);

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) =>
        e.Graphics.Clear(Color.White);

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        var graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = AppTheme.RoundedRect(
            new RectangleF(0.5f, 0.5f, e.ToolStrip.Width - 1f, e.ToolStrip.Height - 1f),
            10);
        using var pen = new Pen(Line);
        graphics.DrawPath(pen, path);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (e.Item is not ToolStripMenuItem item)
        {
            return;
        }

        var graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        if (item.Selected && item.Enabled)
        {
            using var path = AppTheme.RoundedRect(
                new RectangleF(4, 1, item.Width - 8f, item.Height - 2f),
                6);
            using var fill = new SolidBrush(Hover);
            graphics.FillPath(fill, path);
        }

        if (item.Checked)
        {
            using var bar = AppTheme.RoundedRect(
                new RectangleF(9, 9, 3, item.Height - 18f),
                1.5f);
            using var fill = new SolidBrush(AppTheme.Accent);
            graphics.FillPath(fill, bar);
        }
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        TextRenderer.DrawText(
            e.Graphics,
            e.Text,
            e.TextFont,
            new Rectangle(24, 0, e.Item.Width - 32, e.Item.Height),
            e.Item.Enabled ? ItemText : Color.FromArgb(156, 163, 175),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

internal enum SettingsIcon
{
    None,
    StartupCheck,
    Startup,
    Power,
    MonitorSparkle,
    Clock,
    UpdateA,
    Update,
    MonitorOverlay,
    Overlay,
    Clipboard,
    Folder,
    FolderOpen,
    Window,
    MonitorPower,
    Shield,
    ShieldHeart,
    Keyboard,
    Network,
    ProxyServer,
    Info,
    People,
    PeopleMinus,
    Pencil,
    Language,
    Pen,
    LaptopSignal,
    Devices,
    VerificationDocument,
    FileCopy,
    VirtualDisplay,
}

internal sealed class SettingsIconControl : Control
{
    private static readonly Color Stroke = Color.FromArgb(32, 33, 36);
    private static readonly Font GlyphFont = AppTheme.Font(8.4f, FontStyle.Bold);
    private SettingsIcon icon;

    public SettingsIconControl()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.White;
        Size = new Size(24, 24);
    }

    public SettingsIcon Icon
    {
        get => icon;
        set
        {
            icon = value;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.Clear(Color.White);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(Stroke, 1.35f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };

        switch (Icon)
        {
            case SettingsIcon.StartupCheck:
            {
                using (var monitor = AppTheme.RoundedRect(new RectangleF(3f, 5f, 18f, 13f), 2f))
                {
                    graphics.DrawPath(pen, monitor);
                }

                using (var white = new SolidBrush(Color.White))
                {
                    graphics.FillEllipse(white, 10.6f, 10.6f, 13.2f, 13.2f);
                }

                using (var dark = new SolidBrush(Stroke))
                {
                    graphics.FillEllipse(dark, 11.5f, 11.5f, 11f, 11f);
                }

                using var checkPen = new Pen(Color.White, 1.5f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round,
                };
                graphics.DrawLines(
                    checkPen,
                    new[]
                    {
                        new PointF(14.2f, 17.1f),
                        new PointF(16.4f, 19.2f),
                        new PointF(20f, 15f),
                    });
                break;
            }
            case SettingsIcon.MonitorSparkle:
            {
                using (var monitor = AppTheme.RoundedRect(new RectangleF(3f, 5f, 18f, 13f), 2f))
                {
                    graphics.DrawPath(pen, monitor);
                }

                using (var white = new SolidBrush(Color.White))
                {
                    graphics.FillEllipse(white, 11.2f, 11.2f, 12.8f, 12.8f);
                }

                using var sparklePen = new Pen(Stroke, 1.25f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                };
                var center = new PointF(17.6f, 17.6f);
                var rays = new[]
                {
                    new PointF(0f, -5.2f),
                    new PointF(3.7f, -3.7f),
                    new PointF(5.2f, 0f),
                    new PointF(3.7f, 3.7f),
                    new PointF(0f, 5.2f),
                    new PointF(-3.7f, 3.7f),
                    new PointF(-5.2f, 0f),
                    new PointF(-3.7f, -3.7f),
                };
                foreach (var ray in rays)
                {
                    graphics.DrawLine(
                        sparklePen,
                        center.X + (ray.X * 0.48f),
                        center.Y + (ray.Y * 0.48f),
                        center.X + ray.X,
                        center.Y + ray.Y);
                }

                using var sparkleCenter = new SolidBrush(Stroke);
                graphics.FillEllipse(sparkleCenter, center.X - 1.6f, center.Y - 1.6f, 3.2f, 3.2f);
                break;
            }
            case SettingsIcon.UpdateA:
            {
                graphics.DrawArc(pen, 4f, 4f, 16f, 16f, 35, 290);
                using (var brush = new SolidBrush(Stroke))
                {
                    graphics.FillPolygon(
                        brush,
                        new[]
                        {
                            new PointF(19.2f, 3.2f),
                            new PointF(21.6f, 7.1f),
                            new PointF(17.3f, 7.4f),
                        });
                    graphics.FillPolygon(
                        brush,
                        new[]
                        {
                            new PointF(4.8f, 20.8f),
                            new PointF(2.4f, 16.9f),
                            new PointF(6.7f, 16.6f),
                        });
                }

                using var brushText = new SolidBrush(Stroke);
                using var format = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center,
                };
                graphics.DrawString("A", GlyphFont, brushText, new RectangleF(5f, 6f, 14f, 13f), format);
                break;
            }
            case SettingsIcon.MonitorOverlay:
            {
                using (var monitor = AppTheme.RoundedRect(new RectangleF(3f, 4.5f, 18f, 14f), 2f))
                {
                    graphics.DrawPath(pen, monitor);
                }

                using var overlay = AppTheme.RoundedRect(new RectangleF(9f, 13f, 7.5f, 4.6f), 1.4f);
                using var fill = new SolidBrush(Stroke);
                graphics.FillPath(fill, overlay);
                break;
            }
            case SettingsIcon.VirtualDisplay:
            {
                using (var monitor = AppTheme.RoundedRect(new RectangleF(3f, 4.5f, 18f, 14f), 2f))
                {
                    graphics.DrawPath(pen, monitor);
                }

                using (var white = new SolidBrush(Color.White))
                {
                    graphics.FillEllipse(white, 10.4f, 11.4f, 13f, 13f);
                }

                using var plusPen = new Pen(Stroke, 1.55f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                };
                graphics.DrawLine(plusPen, 17f, 14.4f, 17f, 20.6f);
                graphics.DrawLine(plusPen, 13.9f, 17.5f, 20.1f, 17.5f);
                break;
            }
            case SettingsIcon.FolderOpen:
            {
                using (var back = AppTheme.RoundedRect(new RectangleF(2.8f, 6f, 15f, 13f), 1.8f))
                {
                    graphics.DrawPath(pen, back);
                }

                graphics.DrawLines(
                    pen,
                    new[]
                    {
                        new PointF(2.8f, 17.4f),
                        new PointF(7f, 11.2f),
                        new PointF(22f, 11.2f),
                        new PointF(17.8f, 20f),
                        new PointF(2.8f, 20f),
                    });
                break;
            }
            case SettingsIcon.MonitorPower:
            {
                using (var monitor = AppTheme.RoundedRect(new RectangleF(3f, 4f, 18f, 14f), 2f))
                {
                    graphics.DrawPath(pen, monitor);
                }

                using (var white = new SolidBrush(Color.White))
                {
                    graphics.FillEllipse(white, 10.8f, 11.8f, 12.4f, 12.4f);
                }

                graphics.DrawArc(pen, 12.2f, 13.2f, 9.6f, 9.6f, -55, 290);
                graphics.DrawLine(pen, 17f, 12.3f, 17f, 16.3f);
                break;
            }
            case SettingsIcon.ShieldHeart:
            {
                graphics.DrawPolygon(
                    pen,
                    new[]
                    {
                        new PointF(12f, 2.5f),
                        new PointF(20f, 6f),
                        new PointF(19f, 14f),
                        new PointF(12f, 21.5f),
                        new PointF(5f, 14f),
                        new PointF(4f, 6f),
                    });
                using var heart = new GraphicsPath();
                heart.StartFigure();
                heart.AddBezier(12f, 16.2f, 8.2f, 13.2f, 8.7f, 10.2f, 10.6f, 10.2f);
                heart.AddBezier(10.6f, 10.2f, 11.6f, 10.2f, 12f, 11.2f, 12f, 11.2f);
                heart.AddBezier(12f, 11.2f, 12.4f, 10.2f, 13.4f, 10.2f, 13.4f, 10.2f);
                heart.AddBezier(13.4f, 10.2f, 15.3f, 10.2f, 15.8f, 13.2f, 12f, 16.2f);
                heart.CloseFigure();
                using var heartBrush = new SolidBrush(Stroke);
                graphics.FillPath(heartBrush, heart);
                break;
            }
            case SettingsIcon.PeopleMinus:
            {
                graphics.DrawEllipse(pen, 6f, 4.5f, 7f, 7f);
                graphics.DrawArc(pen, 3.5f, 12f, 12f, 10f, 190, 160);
                graphics.DrawLine(pen, 15.5f, 18.5f, 21.5f, 18.5f);
                break;
            }
            case SettingsIcon.Pencil:
            {
                graphics.DrawLines(
                    pen,
                    new[]
                    {
                        new PointF(5.5f, 18.5f),
                        new PointF(5.5f, 15.5f),
                        new PointF(16.3f, 4.7f),
                        new PointF(19.3f, 7.7f),
                        new PointF(8.5f, 18.5f),
                        new PointF(5.5f, 18.5f),
                    });
                graphics.DrawLine(pen, 14.5f, 6.5f, 17.5f, 9.5f);
                break;
            }
            case SettingsIcon.Language:
            {
                using var brushText = new SolidBrush(Stroke);
                using var format = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center,
                };
                graphics.DrawString("A", GlyphFont, brushText, new RectangleF(2f, 2f, 14f, 14f), format);
                graphics.DrawLine(pen, 14.5f, 15.5f, 20.5f, 15.5f);
                graphics.DrawLines(
                    pen,
                    new[]
                    {
                        new PointF(19f, 13.5f),
                        new PointF(21f, 15.5f),
                        new PointF(19f, 17.5f),
                    });
                break;
            }
            case SettingsIcon.Pen:
            {
                using (var frame = AppTheme.RoundedRect(new RectangleF(3f, 3f, 18f, 18f), 3f))
                {
                    graphics.DrawPath(pen, frame);
                }

                graphics.DrawLines(
                    pen,
                    new[]
                    {
                        new PointF(7.5f, 16.5f),
                        new PointF(7.5f, 14.2f),
                        new PointF(14.8f, 6.9f),
                        new PointF(17.1f, 9.2f),
                        new PointF(9.8f, 16.5f),
                        new PointF(7.5f, 16.5f),
                    });
                break;
            }
            case SettingsIcon.LaptopSignal:
            {
                using (var screen = new GraphicsPath())
                {
                    screen.AddLine(13f, 6.4f, 20.2f, 6.4f);
                    screen.AddArc(20.2f, 6.4f, 2.8f, 2.8f, 270, 90);
                    screen.AddLine(23f, 9.2f, 23f, 16.8f);
                    screen.AddArc(20.8f, 16.8f, 2.2f, 2.2f, 0, 90);
                    screen.AddLine(20.8f, 19f, 6.2f, 19f);
                    screen.AddArc(4f, 16.8f, 2.2f, 2.2f, 90, 90);
                    screen.AddLine(4f, 16.8f, 4f, 15f);
                    graphics.DrawPath(pen, screen);
                }

                graphics.DrawLine(pen, 3f, 22f, 24f, 22f);
                using (var signalPen = new Pen(Stroke, 1.65f)
                       {
                           StartCap = LineCap.Round,
                           EndCap = LineCap.Round,
                       })
                {
                    graphics.DrawArc(signalPen, 0.9f, 2.7f, 7.2f, 7.2f, 0, 90);
                    graphics.DrawArc(signalPen, -2.8f, -1f, 14.6f, 14.6f, 0, 84);
                }
                using (var dot = new SolidBrush(Stroke))
                {
                    graphics.FillEllipse(dot, 4.1f, 6.1f, 1.7f, 1.7f);
                }

                break;
            }
            case SettingsIcon.Devices:
            {
                using (var topLeft = new GraphicsPath())
                {
                    topLeft.AddLine(11.5f, 6.6f, 6.5f, 6.6f);
                    topLeft.AddArc(4.5f, 6.6f, 2f, 2f, 270, -90);
                    topLeft.AddLine(4.5f, 8.6f, 4.5f, 13.6f);
                    graphics.DrawPath(pen, topLeft);
                }

                using (var topRight = AppTheme.RoundedRect(
                           new RectangleF(15.5f, 6.5f, 7.5f, 5.4f),
                           1.7f))
                {
                    graphics.DrawPath(pen, topRight);
                }

                using (var bottomLeft = AppTheme.RoundedRect(
                           new RectangleF(4.4f, 16f, 7.6f, 5.7f),
                           1.7f))
                {
                    graphics.DrawPath(pen, bottomLeft);
                }

                using (var bottomRight = new GraphicsPath())
                {
                    bottomRight.AddLine(23f, 15f, 23f, 19.8f);
                    bottomRight.AddArc(21f, 19.8f, 2f, 2f, 0, 90);
                    bottomRight.AddLine(21f, 21.8f, 15.6f, 21.8f);
                    graphics.DrawPath(pen, bottomRight);
                }

                break;
            }
            case SettingsIcon.VerificationDocument:
            {
                using (var page = AppTheme.RoundedRect(
                           new RectangleF(3.2f, 5f, 18.6f, 18f),
                           2f))
                {
                    graphics.DrawPath(pen, page);
                }

                graphics.DrawLine(pen, 7f, 10f, 18f, 10f);
                graphics.DrawLine(pen, 7f, 14f, 13f, 14f);
                using var shield = new GraphicsPath();
                shield.AddPolygon(
                    new[]
                    {
                        new PointF(15.4f, 14.6f),
                        new PointF(18f, 13.2f),
                        new PointF(21f, 13.2f),
                        new PointF(23.9f, 14.6f),
                        new PointF(23.9f, 19f),
                        new PointF(19.5f, 24f),
                        new PointF(15.4f, 19f),
                    });
                using (var halo = new Pen(Color.White, 3.2f) { LineJoin = LineJoin.Round })
                {
                    graphics.DrawPath(halo, shield);
                }

                using (var fill = new SolidBrush(Stroke))
                {
                    graphics.FillPath(fill, shield);
                }

                using var check = new Pen(Color.White, 1.5f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round,
                };
                graphics.DrawLines(
                    check,
                    new[]
                    {
                        new PointF(17.3f, 18.5f),
                        new PointF(19.1f, 20.2f),
                        new PointF(22.2f, 16.7f),
                    });
                break;
            }
            case SettingsIcon.FileCopy:
            {
                using (var topLeft = new GraphicsPath())
                {
                    topLeft.AddLine(11.5f, 6.6f, 6.5f, 6.6f);
                    topLeft.AddArc(4.5f, 6.6f, 2f, 2f, 270, -90);
                    topLeft.AddLine(4.5f, 8.6f, 4.5f, 13.6f);
                    graphics.DrawPath(pen, topLeft);
                }

                DrawFolder(graphics, pen, new RectangleF(15.4f, 5.2f, 7.6f, 7.7f));
                DrawFolder(graphics, pen, new RectangleF(4.4f, 16.1f, 7.6f, 5.9f));
                using (var bottomRight = new GraphicsPath())
                {
                    bottomRight.AddLine(23f, 15f, 23f, 19.8f);
                    bottomRight.AddArc(21f, 19.8f, 2f, 2f, 0, 90);
                    bottomRight.AddLine(21f, 21.8f, 15.6f, 21.8f);
                    graphics.DrawPath(pen, bottomRight);
                }

                break;
            }
            case SettingsIcon.Startup:
            {
                DrawMonitor(graphics, pen);
                graphics.DrawLine(pen, 12f, 8f, 12f, 13f);
                graphics.DrawLine(pen, 7.5f, 10.5f, 16.5f, 10.5f);
                break;
            }
            case SettingsIcon.Power:
            {
                graphics.DrawArc(pen, 4.5f, 4.5f, 15f, 15f, -50, 280);
                graphics.DrawLine(pen, 12f, 3.6f, 12f, 10.8f);
                break;
            }
            case SettingsIcon.Clock:
            {
                graphics.DrawEllipse(pen, 4f, 4f, 16f, 16f);
                graphics.DrawLine(pen, 12f, 7.5f, 12f, 12.3f);
                graphics.DrawLine(pen, 12f, 12.3f, 15.2f, 13.8f);
                break;
            }
            case SettingsIcon.Update:
            {
                graphics.DrawArc(pen, 4f, 4f, 16f, 16f, -40, 285);
                using var brush = new SolidBrush(Stroke);
                graphics.FillPolygon(
                    brush,
                    new[]
                    {
                        new PointF(17.2f, 2.2f),
                        new PointF(21.4f, 4.6f),
                        new PointF(17.4f, 7.4f),
                    });
                break;
            }
            case SettingsIcon.Overlay:
            {
                DrawMonitor(graphics, pen);
                graphics.DrawLine(pen, 12f, 7.5f, 12f, 13f);
                graphics.DrawLine(pen, 9.5f, 10.5f, 12f, 13f);
                graphics.DrawLine(pen, 14.5f, 10.5f, 12f, 13f);
                break;
            }
            case SettingsIcon.Clipboard:
            {
                using (var back = AppTheme.RoundedRect(new RectangleF(5f, 4f, 12f, 16f), 2f))
                {
                    graphics.DrawPath(pen, back);
                }

                using (var front = AppTheme.RoundedRect(new RectangleF(8.5f, 7f, 11.5f, 13f), 2f))
                using (var white = new SolidBrush(Color.White))
                {
                    graphics.FillPath(white, front);
                    graphics.DrawPath(pen, front);
                }

                using (var clip = AppTheme.RoundedRect(new RectangleF(9.5f, 2.4f, 6f, 3.2f), 1.2f))
                using (var white = new SolidBrush(Color.White))
                {
                    graphics.FillPath(white, clip);
                    graphics.DrawPath(pen, clip);
                }

                graphics.DrawLine(pen, 11.3f, 11.2f, 17.8f, 11.2f);
                graphics.DrawLine(pen, 11.3f, 14.2f, 17.8f, 14.2f);
                break;
            }
            case SettingsIcon.Folder:
            {
                graphics.DrawPolygon(
                    pen,
                    new[]
                    {
                        new PointF(2.8f, 7f),
                        new PointF(9f, 7f),
                        new PointF(11f, 9.2f),
                        new PointF(21.2f, 9.2f),
                        new PointF(21.2f, 19f),
                        new PointF(2.8f, 19f),
                    });
                graphics.DrawLine(pen, 2.8f, 9.2f, 21.2f, 9.2f);
                break;
            }
            case SettingsIcon.Window:
            {
                using var path = AppTheme.RoundedRect(new RectangleF(2.5f, 4f, 19f, 16f), 2f);
                graphics.DrawPath(pen, path);
                graphics.DrawLine(pen, 2.5f, 8.2f, 21.5f, 8.2f);
                break;
            }
            case SettingsIcon.Shield:
            {
                graphics.DrawPolygon(
                    pen,
                    new[]
                    {
                        new PointF(12f, 2.5f),
                        new PointF(20f, 6f),
                        new PointF(19f, 14f),
                        new PointF(12f, 21.5f),
                        new PointF(5f, 14f),
                        new PointF(4f, 6f),
                    });
                graphics.DrawLines(
                    pen,
                    new[]
                    {
                        new PointF(8.2f, 11.8f),
                        new PointF(11f, 14.5f),
                        new PointF(16f, 8.8f),
                    });
                break;
            }
            case SettingsIcon.Keyboard:
            {
                using (var path = AppTheme.RoundedRect(new RectangleF(2f, 6f, 20f, 12f), 2f))
                {
                    graphics.DrawPath(pen, path);
                }

                using (var dot = new SolidBrush(Stroke))
                {
                    foreach (var x in new[] { 5.5f, 9f, 12.5f, 16f, 19.5f })
                    {
                        graphics.FillEllipse(dot, x, 9f, 1.8f, 1.8f);
                        graphics.FillEllipse(dot, x, 12.4f, 1.8f, 1.8f);
                    }
                }

                graphics.DrawLine(pen, 8f, 15.6f, 16f, 15.6f);
                break;
            }
            case SettingsIcon.Network:
            {
                graphics.DrawEllipse(pen, 2.8f, 3.2f, 6f, 6f);
                graphics.DrawEllipse(pen, 15.2f, 3.2f, 6f, 6f);
                graphics.DrawEllipse(pen, 9f, 14.5f, 6f, 6f);
                graphics.DrawLine(pen, 8.4f, 8.6f, 12f, 14.8f);
                graphics.DrawLine(pen, 15.6f, 8.6f, 12f, 14.8f);
                graphics.DrawLine(pen, 8.8f, 6.2f, 15.2f, 6.2f);
                break;
            }
            case SettingsIcon.ProxyServer:
            {
                using (var tower = AppTheme.RoundedRect(
                           new RectangleF(7f, 2.6f, 10f, 14f),
                           1.6f))
                {
                    graphics.DrawPath(pen, tower);
                }

                graphics.DrawLine(pen, 9.6f, 6.1f, 14.4f, 6.1f);
                graphics.DrawLine(pen, 9.6f, 8.4f, 14.4f, 8.4f);
                graphics.DrawLines(
                    pen,
                    new[]
                    {
                        new PointF(12f, 16.8f),
                        new PointF(12f, 20.4f),
                    });
                graphics.DrawLines(
                    pen,
                    new[]
                    {
                        new PointF(4.2f, 21.6f),
                        new PointF(19.8f, 21.6f),
                    });
                break;
            }
            case SettingsIcon.Info:
            {
                graphics.DrawEllipse(pen, 3f, 3f, 18f, 18f);
                using var dot = new SolidBrush(Stroke);
                graphics.FillEllipse(dot, 11.2f, 7.2f, 1.8f, 1.8f);
                graphics.DrawLine(pen, 12.1f, 10.5f, 12.1f, 17f);
                break;
            }
            case SettingsIcon.People:
            {
                graphics.DrawEllipse(pen, 4.5f, 5f, 6.5f, 6.5f);
                graphics.DrawArc(pen, 2.5f, 11.5f, 10f, 9f, 190, 160);
                graphics.DrawEllipse(pen, 13f, 5f, 6.5f, 6.5f);
                graphics.DrawArc(pen, 11.5f, 11.5f, 10f, 9f, 190, 160);
                break;
            }
        }
    }

    private static void DrawFolder(Graphics graphics, Pen pen, RectangleF bounds)
    {
        const float Radius = 1.2f;
        const float TabHeight = 1.8f;
        var right = bounds.Right;
        var bottom = bounds.Bottom;
        using var folder = new GraphicsPath();
        folder.AddArc(bounds.Left, bounds.Top, Radius * 2, Radius * 2, 180, -90);
        folder.AddLine(bounds.Left + Radius, bounds.Top, bounds.Left + 3.1f, bounds.Top);
        folder.AddLine(
            bounds.Left + 3.1f,
            bounds.Top,
            bounds.Left + 4.5f,
            bounds.Top + TabHeight);
        folder.AddLine(bounds.Left + 4.5f, bounds.Top + TabHeight, right - Radius, bounds.Top + TabHeight);
        folder.AddArc(right - Radius * 2, bounds.Top + TabHeight, Radius * 2, Radius * 2, 270, 90);
        folder.AddLine(right, bounds.Top + TabHeight + Radius, right, bottom - Radius);
        folder.AddArc(right - Radius * 2, bottom - Radius * 2, Radius * 2, Radius * 2, 0, 90);
        folder.AddLine(right - Radius, bottom, bounds.Left + Radius, bottom);
        folder.AddArc(bounds.Left, bottom - Radius * 2, Radius * 2, Radius * 2, 90, 90);
        folder.AddLine(bounds.Left, bottom - Radius, bounds.Left, bounds.Top + Radius);
        folder.CloseFigure();
        graphics.DrawPath(pen, folder);
    }

    private static void DrawMonitor(Graphics graphics, Pen pen)
    {
        using var path = AppTheme.RoundedRect(new RectangleF(2.5f, 4f, 19f, 13f), 2f);
        graphics.DrawPath(pen, path);
        graphics.DrawLine(pen, 12f, 17f, 12f, 20f);
        graphics.DrawLine(pen, 8f, 20f, 16f, 20f);
    }
}
