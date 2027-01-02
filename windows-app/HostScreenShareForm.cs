using System.ComponentModel;
using System.Diagnostics;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class HostScreenShareForm : Form
{
    private static readonly TimeSpan PowerCommandTimeout = TimeSpan.FromSeconds(8);
    private readonly Label shareStatus;
    private readonly Label controlStatus;
    private readonly Button controlButton;
    private readonly Button transferButton;
    private readonly Label fileStatus = null!;
    private readonly Action stop;
    private readonly Func<CancellationToken, Task>? trustController;
    private readonly Button? trustButton;
    private readonly Label? trustNote;
    private readonly bool autoControl;
    private readonly bool viewOnly;
    private readonly bool startHidden;
    private readonly bool localSession;
    private readonly bool transferOnly;
    private readonly bool allowPowerActions;
    private readonly bool allowTerminal;
    private readonly bool allowFileTransfer;
    private readonly HashSet<string> processedPowerRequests = new(StringComparer.Ordinal);
    private readonly Queue<string> processedPowerRequestOrder = new();
    private bool HideControlControls => autoControl || viewOnly || transferOnly;
    private HostShareConnection? connection;
    private SessionDataChannel? dataChannel;
    private HostTerminalManager? terminalManager;
    private FileTransferForm? transferForm;
    private ClipboardFileSync? clipboardSync;
    private bool pendingTransferShow;
    private bool fileTransferUnavailable;
    private bool controlEnabled;
    private bool controlRequestPending;
    private bool trustRequestPending;
    private bool trustSaved;
    private bool powerActionInProgress;
    private RemotePowerAction? acceptedPowerAction;
    private NotifyIcon? controlTrayIcon;
    private ContextMenuStrip? controlTrayMenu;
    private ToolStripMenuItem? trustTrayItem;
    private ToolStripMenuItem? revokeTrayItem;
    private ToolStripMenuItem? fileTrayItem;
    private Form? minimizedOwner;
    private FormWindowState ownerStateBeforeControl;
    private int stopSignaled;

    public HostScreenShareForm(
        string controllerName,
        Action stop,
        Func<CancellationToken, Task>? trustController = null,
        bool autoControl = false,
        bool viewOnly = false,
        bool startHidden = false,
        bool localSession = false,
        bool transferOnly = false,
        bool allowPowerActions = false,
        bool allowTerminal = false,
        bool allowFileTransfer = true)
    {
        this.stop = stop;
        this.trustController = trustController;
        this.autoControl = autoControl;
        this.viewOnly = viewOnly;
        this.startHidden = startHidden;
        this.localSession = localSession;
        this.transferOnly = transferOnly;
        this.allowPowerActions = allowPowerActions && !transferOnly && !viewOnly && !localSession;
        this.allowTerminal = allowTerminal && !transferOnly && !viewOnly && !localSession;
        this.allowFileTransfer = allowFileTransfer;
        Text = transferOnly ? "NexaDesk - File Transfer" : "NexaDesk - Screen Sharing";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;
        ShowInTaskbar = true;
        ClientSize = new Size(520, transferOnly ? 264 : 340);
        BackColor = Color.FromArgb(245, 247, 251);
        Font = AppFonts.Create(10f);

        Controls.Add(new Label
        {
            AutoSize = true,
            Font = AppFonts.CreateSemibold(12f),
            Location = new Point(20, 18),
            Text = transferOnly ? "File transfer is active" : "Screen sharing is active",
        });
        Controls.Add(new Label
        {
            AutoSize = true,
            Location = new Point(20, 50),
            MaximumSize = new Size(480, 0),
            Text = transferOnly
                ? $"Files can be exchanged with {controllerName}. Close this window to stop the session."
                : $"The main screen is shared with {controllerName}. Close this window to stop sharing.",
        });
        shareStatus = new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(84, 99, 130),
            Location = new Point(20, 92),
            Text = "Connecting to the Controller...",
        };
        Controls.Add(shareStatus);

        if (!transferOnly)
        {
            Controls.Add(new Label
            {
                AutoSize = true,
                Font = AppFonts.CreateSemibold(10f),
                Location = new Point(20, 124),
                Text = "Keyboard & mouse control",
            });
        }
        controlStatus = new Label
        {
            AutoSize = false,
            ForeColor = Color.FromArgb(84, 99, 130),
            Location = new Point(20, 146),
            Size = new Size(330, 44),
            Visible = !transferOnly,
            Text = autoControl
                ? "Control starts automatically when the Controller connects."
                : viewOnly
                    ? "View only. Control is off for this session."
                    : "Off. The Controller can only view the screen.",
        };
        Controls.Add(controlStatus);
        controlButton = new Button
        {
            Enabled = false,
            Location = new Point(360, 142),
            Size = new Size(140, 36),
            Text = "Allow control",
            Visible = !HideControlControls,
        };
        controlButton.Click += async (_, _) => await ToggleControlAsync();
        Controls.Add(controlButton);
        if (trustController is not null && !HideControlControls && !transferOnly)
        {
            trustButton = new Button
            {
                Location = new Point(360, 196),
                Size = new Size(140, 34),
                Text = "Trust Controller",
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

        if (!transferOnly)
        {
            Controls.Add(new Label
            {
                AutoSize = false,
                ForeColor = Color.FromArgb(112, 121, 139),
                Location = new Point(20, 186),
                Size = new Size(330, 54),
                Text = startHidden
                    ? "Permission applies only to this session. The sharing window stays in the " +
                      "system tray during the session so it does not cover the screen."
                    : "Permission applies only to this session. While control is active, this window " +
                      "is hidden so it does not block the screen; reopen it from the tray icon.",
            });
        }
        transferButton = new Button
        {
            Enabled = false,
            Location = transferOnly ? new Point(20, 164) : new Point(20, 248),
            Size = new Size(150, 34),
            Text = "File Transfer",
        };
        transferButton.Click += (_, _) => ShowFileTransfer();
        Controls.Add(transferButton);
        fileStatus = new Label
        {
            AutoEllipsis = true,
            AutoSize = false,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = transferOnly ? new Point(20, 208) : new Point(20, 292),
            Size = new Size(480, 18),
            Text = "Preparing the file transfer channel…",
        };
        Controls.Add(fileStatus);

        var stopButton = new Button
        {
            Location = transferOnly ? new Point(360, 164) : new Point(360, 248),
            Size = new Size(140, 34),
            Text = "Stop",
        };
        stopButton.Click += (_, _) => Close();
        Controls.Add(stopButton);
        FormClosing += (_, _) => RequestStop();
        if (startHidden)
        {
            ShowInTaskbar = false;
            _ = Handle;
            ShowTrayIcon(
                transferOnly ? "File transfer session active" : "Screen sharing is active",
                transferOnly
                    ? $"File transfer session with {controllerName}. Click the tray icon to open the file transfer window or stop the session."
                    : HideControlControls
                        ? $"Sharing this PC's screen with {controllerName}. Click the tray icon to view status or stop sharing."
                        : $"Sharing this PC's screen with {controllerName}. Click the tray icon to allow control or stop sharing.");
        }
    }

    public void AttachConnection(HostShareConnection shareConnection)
    {
        connection = shareConnection;
        connection.ControlStateChanged += HandleControlStateChanged;
        connection.StatusMessage += HandleStatusMessage;
        connection.PowerRequested += HandlePowerRequested;
        controlButton.Enabled = !HideControlControls;
        if (connection.ControlEnabled)
        {
            HandleControlStateChanged(enabled: true);
        }
    }

    public void AttachDataChannel(SessionDataChannel channel)
    {
        if (IsDisposed || Disposing)
        {
            channel.Dispose();
            return;
        }

        if (InvokeRequired)
        {
            // View-mode sessions attach the data channel from an async
            // continuation; the FileTransferForm and its UI-bound session
            // context must be created on the form's UI thread.
            if (IsHandleCreated)
            {
                try
                {
                    BeginInvoke(() => AttachDataChannel(channel));
                    return;
                }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
                {
                }
            }

            channel.Dispose();
            return;
        }

        if (dataChannel is not null)
        {
            return;
        }

        dataChannel = channel;
        channel.Closed += HandleDataChannelClosed;
        if (allowTerminal)
        {
            terminalManager = new HostTerminalManager(
                channel,
                allowTerminal: true,
                () => connection is { ControlEnabled: true });
        }

        if (!allowFileTransfer)
        {
            // The data channel stays attached for Terminal even when file
            // transfer is turned off in Settings. Do not expose the file
            // transfer UI or clipboard sync against that preference.
            fileTransferUnavailable = true;
            pendingTransferShow = false;
            transferButton.Enabled = false;
            fileStatus.Text = "File transfer is turned off in Settings.";
            UpdateTrayMenu();
            return;
        }

        fileTransferUnavailable = false;
        transferButton.Enabled = true;
        fileStatus.Text = "File transfer is ready.";
        Func<long>? budgetProvider = connection is null
            ? null
            : connection.GetSuggestedTransferBudgetBytesPerSecond;
        transferForm = new FileTransferForm(
            channel,
            "Controller",
            budgetProvider,
            autoAcceptOffers: transferOnly);
        if (!localSession)
        {
            // The Host announces its current clipboard once the channel is up so
            // files copied before the session can be pasted on the Controller.
            clipboardSync = new ClipboardFileSync(transferForm.Session, SetFileStatus);
            clipboardSync.Start(announceCurrent: true);
        }

        if (pendingTransferShow)
        {
            pendingTransferShow = false;
            transferForm.ShowWindow();
        }
    }

    public bool ShowFileTransfer()
    {
        if (IsDisposed || Disposing)
        {
            return false;
        }

        if (transferForm is not null && !transferForm.IsDisposed)
        {
            pendingTransferShow = false;
            transferForm.ShowWindow();
            return true;
        }

        if (fileTransferUnavailable)
        {
            return false;
        }

        pendingTransferShow = true;
        fileStatus.Text = "Preparing the file transfer window…";
        return false;
    }

    public string FileTransferStatus => fileStatus.Text;

    public void SetFileTransferUnavailable(string message)
    {
        pendingTransferShow = false;
        fileTransferUnavailable = true;
        SetFileStatus(message);
    }

    public void SetFileStatus(string value)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        if (InvokeRequired)
        {
            if (IsHandleCreated)
            {
                BeginInvoke(() => SetFileStatus(value));
            }
            return;
        }

        if (value.StartsWith("File transfer is unavailable", StringComparison.Ordinal) ||
            value.StartsWith("File transfer is turned off", StringComparison.Ordinal) ||
            value.StartsWith("Terminal is unavailable", StringComparison.Ordinal))
        {
            pendingTransferShow = false;
            fileTransferUnavailable = true;
        }

        fileStatus.Text = value;
        UpdateTrayMenu();
    }

    private void HandleDataChannelClosed()
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        if (InvokeRequired)
        {
            if (IsHandleCreated)
            {
                BeginInvoke(new Action(HandleDataChannelClosed));
            }
            return;
        }

        terminalManager?.Dispose();
        terminalManager = null;
        clipboardSync?.Dispose();
        clipboardSync = null;
        pendingTransferShow = false;
        fileTransferUnavailable = true;
        transferButton.Enabled = false;
        fileStatus.Text = allowFileTransfer
            ? "The file transfer channel is closed."
            : "The connection to the Controller is closed.";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (connection is not null)
            {
                connection.ControlStateChanged -= HandleControlStateChanged;
                connection.StatusMessage -= HandleStatusMessage;
                connection.PowerRequested -= HandlePowerRequested;
                connection = null;
            }

            terminalManager?.Dispose();
            terminalManager = null;
            if (dataChannel is not null)
            {
                dataChannel.Closed -= HandleDataChannelClosed;
                dataChannel.Dispose();
                dataChannel = null;
            }

            clipboardSync?.Dispose();
            clipboardSync = null;
            transferForm?.Shutdown();
            transferForm = null;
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
        if (IsDisposed || Disposing)
        {
            return;
        }
        if (InvokeRequired)
        {
            if (IsHandleCreated)
            {
                BeginInvoke(() => SetStatus(value));
            }
            return;
        }

        shareStatus.Text = value;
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
            ? "Enabling control..."
            : "Revoking control...";
        try
        {
            await connection.RequestControlAsync(enable, CancellationToken.None);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Net.WebSockets.WebSocketException)
        {
            controlStatus.Text = $"The control request failed: {ex.Message}";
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
        trustButton.Text = "Saving...";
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
                $"Could not trust the Controller: {ex.Message}" +
                "\n\nTry again, or check the server connection.",
                "Trust Controller",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
        finally
        {
            trustRequestPending = false;
            if (succeeded)
            {
                trustSaved = true;
                trustButton.Text = "Controller trusted";
                trustButton.Enabled = false;
                if (trustNote is not null)
                {
                    trustNote.Text = "Saved to Trusted Control.";
                }
                if (trustTrayItem is not null)
                {
                    trustTrayItem.Text = "Controller trusted";
                    trustTrayItem.Enabled = false;
                }
                if (controlTrayIcon is { Visible: true })
                {
                    controlTrayIcon.ShowBalloonTip(
                        4000,
                        "Controller trusted",
                        "This Controller can now have later view sessions approved automatically.",
                        ToolTipIcon.Info);
                }
            }
            else
            {
                trustButton.Text = "Trust Controller";
                trustButton.Enabled = true;
            }
        }
    }

    private async Task RevokeControlFromTrayAsync()
    {
        if (connection is null || controlRequestPending)
        {
            return;
        }

        var enable = !controlEnabled;
        controlRequestPending = true;
        controlButton.Enabled = false;
        controlStatus.ForeColor = Color.FromArgb(84, 99, 130);
        controlStatus.Text = enable ? "Enabling control..." : "Revoking control...";
        try
        {
            await connection.RequestControlAsync(enable, CancellationToken.None);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Net.WebSockets.WebSocketException)
        {
            controlStatus.Text = $"The control request failed: {ex.Message}";
            controlButton.Enabled = true;
        }
        finally
        {
            controlRequestPending = false;
            if (!IsDisposed && IsHandleCreated)
            {
                UpdateTrayMenu();
            }
        }
    }

    private void HandleControlStateChanged(bool enabled)
    {
        if (!enabled)
        {
            // ControlStateChanged fires synchronously on the receive loop right
            // after ControlEnabled flips. Kill remote shells before any UI
            // marshalling so a revoked Controller cannot keep typing.
            terminalManager?.TerminateAll("Full control was turned off.");
        }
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
        controlButton.Enabled = !HideControlControls;
        if (!HideControlControls)
        {
            controlButton.Text = enabled ? "Revoke control" : "Allow control";
        }
        controlStatus.ForeColor = enabled
            ? Color.FromArgb(178, 34, 34)
            : Color.FromArgb(84, 99, 130);
        controlStatus.Text = enabled
            ? "ACTIVE. The Controller can use this device's keyboard and mouse."
            : autoControl
                ? "Control is off for this session."
                : viewOnly
                    ? "View only. The Controller can only view the screen."
                    : "Off. The Controller can only view the screen.";

        if (enabled)
        {
            MinimizeOwnerWindow();
            ShowTrayIcon(
                "Control active",
                autoControl
                    ? "The sharing window stays in the tray so it does not cover the screen. " +
                        "Click the tray icon to view or stop the session."
                    : "The sharing window stays in the tray so it does not cover the screen. " +
                        "Click the tray icon to revoke control or stop the session.");
            if (Visible)
            {
                Hide();
            }
        }
        else
        {
            if (!startHidden)
            {
                HideControlTrayIcon();
            }

            RestoreOwnerWindow();
            if (!startHidden)
            {
                RestoreFromControlHide();
            }
            else
            {
                UpdateTrayMenu();
            }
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

    private void EnsureTrayIcon()
    {
        if (controlTrayIcon is not null)
        {
            return;
        }

        controlTrayMenu = new ContextMenuStrip();
        controlTrayMenu.Items.Add(
            transferOnly ? "Show file transfer window" : "Show sharing window",
            null,
            (_, _) => ShowTrayWindow());
        if (!transferOnly)
        {
            // The transfer-only window's first menu entry already opens File Transfer.
            fileTrayItem = new ToolStripMenuItem("File Transfer…", null, (_, _) =>
            {
                if (!ShowFileTransfer())
                {
                    ShowSharingWindow();
                }
                UpdateTrayMenu();
            });
            controlTrayMenu.Items.Add(fileTrayItem);
        }
        revokeTrayItem = new ToolStripMenuItem("Revoke control", null, async (_, _) =>
            await RevokeControlFromTrayAsync());
        controlTrayMenu.Items.Add(revokeTrayItem);
        if (trustController is not null && !HideControlControls)
        {
            trustTrayItem = new ToolStripMenuItem(
                "Trust Controller",
                null,
                async (_, _) => await TrustControllerAsync());
            controlTrayMenu.Items.Add(trustTrayItem);
        }

        controlTrayMenu.Items.Add(new ToolStripSeparator());
        controlTrayMenu.Items.Add("Stop session", null, (_, _) => StopFromTray());
        controlTrayMenu.Opening += (_, _) => UpdateTrayMenu();
        controlTrayIcon = new NotifyIcon
        {
            ContextMenuStrip = controlTrayMenu,
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application,
            Text = "NexaDesk · Screen sharing",
            Visible = false,
        };
        if (transferOnly)
        {
            controlTrayIcon.Text = "NexaDesk - File transfer";
        }
        controlTrayIcon.DoubleClick += (_, _) => ShowTrayWindow();
    }

    private void ShowTrayWindow()
    {
        if (transferOnly && ShowFileTransfer())
        {
            return;
        }
        ShowSharingWindow();
    }

    private void UpdateTrayMenu()
    {
        if (controlTrayIcon is not null)
        {
            controlTrayIcon.Text = controlEnabled
                ? "NexaDesk - Control active"
                : "NexaDesk - Screen sharing";
            if (transferOnly)
            {
                controlTrayIcon.Text = "NexaDesk - File transfer";
            }
        }

        if (revokeTrayItem is not null)
        {
            revokeTrayItem.Text = controlEnabled ? "Revoke control" : "Allow control";
            revokeTrayItem.Visible = !HideControlControls;
            revokeTrayItem.Enabled = !controlRequestPending;
        }

        if (trustTrayItem is not null)
        {
            trustTrayItem.Text = trustSaved ? "Controller trusted" : "Trust Controller";
            trustTrayItem.Enabled = !trustSaved && !trustRequestPending;
        }

        if (fileTrayItem is not null)
        {
            fileTrayItem.Enabled =
                (transferForm is not null && !transferForm.IsDisposed) ||
                !fileTransferUnavailable;
        }
    }

    private void ShowTrayIcon(string? balloonTitle, string? balloonText)
    {
        EnsureTrayIcon();
        UpdateTrayMenu();
        if (controlTrayIcon is null)
        {
            return;
        }

        controlTrayIcon.Visible = true;
        if (!string.IsNullOrEmpty(balloonTitle))
        {
            controlTrayIcon.ShowBalloonTip(
                4000,
                balloonTitle,
                balloonText ?? string.Empty,
                ToolTipIcon.Info);
        }
    }

    private void HideControlTrayIcon()
    {
        if (controlTrayIcon is not null)
        {
            controlTrayIcon.Visible = false;
        }
    }

    public void ShowSharingWindow()
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        if (InvokeRequired)
        {
            if (IsHandleCreated)
            {
                BeginInvoke(new Action(ShowSharingWindow));
            }
            return;
        }

        RestoreOwnerWindow();
        if (!ShowInTaskbar)
        {
            ShowInTaskbar = true;
        }
        Show();
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }
        Activate();
        BringToFront();
    }

    private void RestoreFromControlHide() => ShowSharingWindow();

    private void RequestStop()
    {
        if (Interlocked.Exchange(ref stopSignaled, 1) != 0)
        {
            return;
        }

        try
        {
            stop();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void StopFromTray()
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        if (InvokeRequired)
        {
            if (IsHandleCreated)
            {
                BeginInvoke(new Action(StopFromTray));
            }
            return;
        }

        RequestStop();
        HideControlTrayIcon();
        if (Visible)
        {
            Close();
        }
        else
        {
            shareStatus.Text = "Stopping the session...";
        }
    }

    private void HandlePowerRequested(string requestId, RemotePowerAction action)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        if (InvokeRequired)
        {
            if (IsHandleCreated)
            {
                try
                {
                    BeginInvoke(() => HandlePowerRequested(requestId, action));
                }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
                {
                }
            }
            return;
        }

        var shareConnection = connection;
        if (shareConnection is null)
        {
            return;
        }
        if (!allowPowerActions || localSession || viewOnly || transferOnly)
        {
            _ = SendPowerResultSafeAsync(
                shareConnection,
                requestId,
                action,
                ok: false,
                "Restart and Shut Down are only available for another PC registered on the same account.");
            return;
        }
        if (!shareConnection.ControlEnabled)
        {
            _ = SendPowerResultSafeAsync(
                shareConnection,
                requestId,
                action,
                ok: false,
                "Full control is not active for this session.");
            return;
        }
        if (processedPowerRequests.Contains(requestId))
        {
            return;
        }
        if (powerActionInProgress || acceptedPowerAction is not null)
        {
            _ = SendPowerResultSafeAsync(
                shareConnection,
                requestId,
                action,
                ok: false,
                "Another restart or shutdown is already in progress for this PC.");
            return;
        }

        processedPowerRequests.Add(requestId);
        processedPowerRequestOrder.Enqueue(requestId);
        while (processedPowerRequestOrder.Count > 32)
        {
            processedPowerRequests.Remove(processedPowerRequestOrder.Dequeue());
        }
        _ = ExecutePowerActionAsync(shareConnection, requestId, action);
    }

    private async Task ExecutePowerActionAsync(
        HostShareConnection shareConnection,
        string requestId,
        RemotePowerAction action)
    {
        var label = action == RemotePowerAction.Restart ? "Restart" : "Shut Down";
        var ok = false;
        var message = string.Empty;
        powerActionInProgress = true;
        try
        {
            SetStatusSafe($"{label} requested by the Controller...");
            try
            {
                var shutdownPath = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
                if (!File.Exists(shutdownPath))
                {
                    message = $"{label} failed: Windows shutdown.exe was not found.";
                }
                else
                {
                    var startInfo = new ProcessStartInfo
                    {
                        FileName = shutdownPath,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        WorkingDirectory = Environment.SystemDirectory,
                    };
                    startInfo.ArgumentList.Add(action == RemotePowerAction.Restart ? "/r" : "/s");
                    // Windows defaults to a 30-second delay when /t is omitted.
                    // /t 0 executes the restart or shutdown immediately.
                    startInfo.ArgumentList.Add("/t");
                    startInfo.ArgumentList.Add("0");
                    startInfo.ArgumentList.Add("/f");
                    startInfo.ArgumentList.Add("/c");
                    startInfo.ArgumentList.Add(action == RemotePowerAction.Restart
                        ? "Restart requested through NexaDesk."
                        : "Shut down requested through NexaDesk.");

                    try
                    {
                        using var process = new Process { StartInfo = startInfo };
                        if (!process.Start())
                        {
                            message = $"{label} failed: Windows did not start the shutdown command.";
                        }
                        else
                        {
                            var stdoutTask = process.StandardOutput.ReadToEndAsync();
                            var stderrTask = process.StandardError.ReadToEndAsync();
                            var timedOut = false;
                            using (var timeout = new CancellationTokenSource(PowerCommandTimeout))
                            {
                                try
                                {
                                    await process.WaitForExitAsync(timeout.Token);
                                }
                                catch (OperationCanceledException)
                                {
                                    timedOut = !process.HasExited;
                                }
                            }

                            if (timedOut)
                            {
                                ObserveShutdownOutput(stdoutTask);
                                ObserveShutdownOutput(stderrTask);
                                try
                                {
                                    if (!process.HasExited)
                                    {
                                        process.Kill(entireProcessTree: true);
                                        using var killWait = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                                        await process.WaitForExitAsync(killWait.Token);
                                    }
                                }
                                catch (Exception ex) when (
                                    ex is InvalidOperationException or Win32Exception or NotSupportedException or
                                        OperationCanceledException)
                                {
                                }
                                message = $"{label} failed: the Windows shutdown command did not finish in time.";
                            }
                            else
                            {
                                var output = await WaitForShutdownOutputAsync(stdoutTask);
                                var error = await WaitForShutdownOutputAsync(stderrTask);
                                if (process.ExitCode == 0)
                                {
                                    ok = true;
                                    acceptedPowerAction = action;
                                    message = action == RemotePowerAction.Restart
                                        ? "Restart started. The PC is restarting now."
                                        : "Shut Down started. The PC is shutting down now.";
                                }
                                else
                                {
                                    message = $"{label} failed: {FormatShutdownError(process.ExitCode, output, error)}";
                                }
                            }
                        }
                    }
                    catch (Exception ex) when (
                        ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
                    {
                        message = $"{label} failed: {ex.Message}";
                    }
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ok = false;
                message = $"{label} failed: {ex.Message}";
            }
        }
        finally
        {
            powerActionInProgress = false;
        }

        message = RemotePowerProtocol.LimitMessage(message, ok);
        SetStatusSafe(message);
        try
        {
            if (controlTrayIcon is { Visible: true } trayIcon)
            {
                trayIcon.ShowBalloonTip(
                    6000,
                    ok ? $"{label} requested by Controller" : $"{label} request failed",
                    message,
                    ok ? ToolTipIcon.Info : ToolTipIcon.Warning);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
        }
        await SendPowerResultSafeAsync(shareConnection, requestId, action, ok, message);
    }

    private void SetStatusSafe(string value)
    {
        try
        {
            SetStatus(value);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
        }
    }

    private static async Task<string> WaitForShutdownOutputAsync(Task<string> readTask)
    {
        try
        {
            return await readTask.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (TimeoutException)
        {
            ObserveShutdownOutput(readTask);
            return string.Empty;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            return string.Empty;
        }
    }

    private static void ObserveShutdownOutput(Task<string> readTask)
    {
        _ = readTask.ContinueWith(
            static task => _ = task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static string FormatShutdownError(int exitCode, string output, string error)
    {
        var lines = new List<string>();
        foreach (var text in new[] { output, error })
        {
            foreach (var rawLine in (text ?? string.Empty).Split(
                new[] { '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries))
            {
                var line = rawLine.Trim();
                if (line.Length > 0)
                {
                    lines.Add(line);
                }
            }
        }

        if (lines.Count == 0)
        {
            return $"Windows shutdown.exe exited with code {exitCode}.";
        }

        var details = string.Join(' ', lines);
        if (details.Length > 220)
        {
            details = $"{details[..217]}...";
        }
        return $"Windows shutdown.exe exited with code {exitCode}: {details}";
    }

    private static async Task SendPowerResultSafeAsync(
        HostShareConnection shareConnection,
        string requestId,
        RemotePowerAction action,
        bool ok,
        string message)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await shareConnection.SendPowerResultAsync(
                requestId,
                action,
                ok,
                message,
                timeout.Token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
        }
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
            message.Contains("ignored", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("invalid", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("unavailable", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("diabaikan", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("gagal", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("tidak valid", StringComparison.OrdinalIgnoreCase);
        if (controlEnabled && isWarning && controlTrayIcon is { Visible: true })
        {
            controlTrayIcon.ShowBalloonTip(4000, "NexaDesk", message, ToolTipIcon.Warning);
            return;
        }

        controlStatus.Text = message;
    }
}
