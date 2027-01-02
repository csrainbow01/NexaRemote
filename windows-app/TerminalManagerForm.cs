#pragma warning disable WFO1000

using System.Drawing.Drawing2D;
using System.Net.WebSockets;
using System.Text;

namespace NexaRemote.App;

/// <summary>
/// Remote terminal manager for one eligible full-control session. It lists the
/// terminal sessions created for the connected remote PC, starts new Windows
/// PowerShell or Command Prompt shells, and opens them in the dark tabbed
/// terminal window. All shells stop when full control ends or the manager
/// closes.
/// </summary>
internal sealed class TerminalManagerForm : Form
{
    private const int InputColumns = 120;
    private const int InputRows = 30;
    private const int MaximumNameLength = 32;
    private readonly SessionDataChannel channel;
    private readonly string deviceName;
    private readonly int uiThreadId = Environment.CurrentManagedThreadId;
    private readonly List<TerminalSessionDocument> documents = [];
    private readonly Dictionary<Guid, TerminalSessionRow> rows = new();
    private readonly ToolTip toolTip = new();
    private readonly Label deviceLabel;
    private readonly TerminalStatusPill deviceStatus;
    private readonly ComboBox shellCombo;
    private readonly FlatButton newSessionButton;
    private readonly FlowLayoutPanel sessionList;
    private readonly Panel emptyState;
    private readonly Label emptyGlyph;
    private readonly Label emptyTitle;
    private readonly Label emptyHint;
    private readonly Label footerStatus;
    private TerminalWindowForm? terminalWindow;
    private string? transientStatus;
    private string? unavailableReason;
    private bool available;
    private bool closing;
    private bool cleanedUp;
    private int nextSessionNumber = 1;

    public TerminalManagerForm(SessionDataChannel channel, string deviceName)
    {
        this.channel = channel;
        this.deviceName = string.IsNullOrWhiteSpace(deviceName) ? "the remote PC" : deviceName.Trim();
        Text = "NexaDesk - Remote terminal";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(780, 580);
        MinimumSize = new Size(640, 460);
        BackColor = AppTheme.Canvas;
        Font = AppTheme.Font(9.5f);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
        ShowInTaskbar = true;

        var root = new TableLayoutPanel
        {
            BackColor = AppTheme.Canvas,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            RowCount = 3,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        Controls.Add(root);

        var header = new Panel
        {
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
        };
        header.Paint += (_, eventArgs) =>
        {
            using var pen = new Pen(AppTheme.Border);
            eventArgs.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
        };
        header.Controls.Add(new Label
        {
            AutoSize = true,
            Font = AppTheme.Font(14.5f, FontStyle.Bold),
            ForeColor = AppTheme.Text,
            Location = new Point(24, 13),
            Text = "Remote terminal",
        });
        header.Controls.Add(new TerminalDeviceBadge
        {
            Location = new Point(24, 52),
            Size = new Size(42, 42),
        });
        deviceLabel = new Label
        {
            AutoEllipsis = true,
            Font = AppTheme.Font(11.5f, FontStyle.Bold),
            ForeColor = AppTheme.Text,
            Location = new Point(78, 46),
            Size = new Size(500, 22),
            Text = this.deviceName,
        };
        header.Controls.Add(deviceLabel);
        deviceStatus = new TerminalStatusPill
        {
            Location = new Point(78, 72),
            Size = new Size(132, 24),
        };
        header.Controls.Add(deviceStatus);
        header.Resize += (_, _) =>
        {
            deviceLabel.Width = Math.Max(120, header.ClientSize.Width - 78 - 24);
        };
        root.Controls.Add(header, 0, 0);

        var body = new Panel
        {
            BackColor = AppTheme.Canvas,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = new Padding(24, 16, 24, 10),
        };
        var bodyLayout = new TableLayoutPanel
        {
            BackColor = AppTheme.Canvas,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            RowCount = 3,
        };
        bodyLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bodyLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        bodyLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        bodyLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.Controls.Add(bodyLayout);
        root.Controls.Add(body, 0, 1);

        var toolbar = new TableLayoutPanel
        {
            BackColor = AppTheme.Canvas,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            RowCount = 1,
        };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var shellArea = new FlowLayoutPanel
        {
            BackColor = AppTheme.Canvas,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            WrapContents = false,
        };
        shellArea.Controls.Add(new Label
        {
            AutoSize = true,
            ForeColor = AppTheme.Muted,
            Margin = new Padding(0, 12, 8, 0),
            Text = "Shell",
        });
        shellCombo = AppTheme.Combo();
        shellCombo.Items.AddRange(new object[]
        {
            "Windows PowerShell",
            "Command Prompt",
        });
        shellCombo.SelectedIndex = 0;
        shellCombo.Margin = new Padding(0, 8, 0, 0);
        shellCombo.Size = new Size(204, 28);
        shellArea.Controls.Add(shellCombo);
        toolTip.SetToolTip(
            shellCombo,
            "Windows PowerShell runs with UTF-8 input and output. Command Prompt is best-effort for non-ANSI characters.");
        toolbar.Controls.Add(shellArea, 0, 0);

        newSessionButton = new FlatButton
        {
            Anchor = AnchorStyles.Right,
            Glyph = "\uE710",
            Margin = new Padding(0, 4, 0, 2),
            Size = new Size(206, 38),
            Style = FlatButtonStyle.Primary,
            Text = "New terminal session",
        };
        newSessionButton.Click += (_, _) => CreateNewSession(SelectedShell);
        toolbar.Controls.Add(newSessionButton, 1, 0);
        bodyLayout.Controls.Add(toolbar, 0, 0);

        bodyLayout.Controls.Add(new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            Font = AppTheme.Font(9.2f, FontStyle.Bold),
            ForeColor = AppTheme.Text,
            Margin = new Padding(2, 0, 0, 0),
            Text = "Sessions",
            TextAlign = ContentAlignment.MiddleLeft,
        }, 0, 1);

        var listContainer = new Panel
        {
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = new Padding(1),
        };
        listContainer.Paint += (_, eventArgs) =>
        {
            using var pen = new Pen(AppTheme.Border);
            eventArgs.Graphics.DrawRectangle(
                pen,
                0,
                0,
                listContainer.ClientSize.Width - 1,
                listContainer.ClientSize.Height - 1);
        };
        sessionList = new FlowLayoutPanel
        {
            AutoScroll = true,
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            WrapContents = false,
        };
        sessionList.ClientSizeChanged += (_, _) => ResizeRows();
        listContainer.Controls.Add(sessionList);

        emptyState = new Panel
        {
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
        };
        emptyGlyph = new Label
        {
            AutoSize = false,
            BackColor = Color.Transparent,
            Font = AppTheme.IconFont(23f),
            ForeColor = Color.FromArgb(203, 213, 225),
            Size = new Size(48, 48),
            Text = "\uE756",
            TextAlign = ContentAlignment.MiddleCenter,
        };
        emptyState.Controls.Add(emptyGlyph);
        emptyTitle = new Label
        {
            AutoSize = true,
            BackColor = Color.Transparent,
            Font = AppTheme.Font(11.5f, FontStyle.Bold),
            ForeColor = AppTheme.Text,
            Text = "No terminal sessions",
        };
        emptyState.Controls.Add(emptyTitle);
        emptyHint = new Label
        {
            AutoSize = false,
            BackColor = Color.Transparent,
            Font = AppTheme.Font(9f),
            ForeColor = AppTheme.Muted,
            Size = new Size(440, 40),
            TextAlign = ContentAlignment.TopCenter,
        };
        emptyState.Controls.Add(emptyHint);
        emptyState.Resize += (_, _) => PositionEmptyState();
        listContainer.Controls.Add(emptyState);
        listContainer.Resize += (_, _) => PositionEmptyState();
        bodyLayout.Controls.Add(listContainer, 0, 2);

        var footer = new Panel
        {
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = new Padding(22, 0, 22, 0),
        };
        footer.Paint += (_, eventArgs) =>
        {
            using var pen = new Pen(AppTheme.Border);
            eventArgs.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };
        footerStatus = new Label
        {
            AutoEllipsis = true,
            BackColor = Color.Transparent,
            Dock = DockStyle.Fill,
            Font = AppTheme.Font(8.8f),
            ForeColor = AppTheme.Muted,
            Text = "Remote terminal is not available for this session.",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        footer.Controls.Add(footerStatus);
        root.Controls.Add(footer, 0, 2);

        FormClosing += (_, _) =>
        {
            closing = true;
            CleanupAll();
        };
        FormClosed += (_, _) =>
        {
            toolTip.Dispose();
        };
        _ = Handle;
        ApplyAvailability(false, "Remote terminal is not available for this session.");
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (newSessionButton.Enabled)
        {
            ActiveControl = newSessionButton;
        }
    }

    public void SetAvailability(bool isAvailable, string? reason)
    {
        PostToUi(() => ApplyAvailability(isAvailable, reason));
    }

    public void ShowWindow()
    {
        PostToUi(() =>
        {
            if (IsDisposed || Disposing)
            {
                return;
            }
            if (!Visible)
            {
                Show();
            }
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }
            BringToFront();
            Activate();
        });
    }

    public void Shutdown()
    {
        closing = true;
        PostToUi(() =>
        {
            if (!IsDisposed)
            {
                Close();
            }
        });
    }

    internal bool IsAvailable => available && !closing && !IsDisposed && !Disposing && channel.IsOpen;

    internal IReadOnlyList<TerminalSessionDocument> Documents => documents;

    internal string? CreationBlockedReason()
    {
        if (closing || IsDisposed || Disposing)
        {
            return "The Remote terminal window is closing.";
        }
        if (!available || !channel.IsOpen)
        {
            return unavailableReason ?? "The connection is not ready yet.";
        }
        if (documents.Count(document => document.IsLive) >= HostTerminalManager.MaximumConcurrentTerminals)
        {
            return $"Up to {HostTerminalManager.MaximumConcurrentTerminals} terminal sessions can run at once on this PC.";
        }
        return null;
    }

    internal TerminalSessionDocument? CreateNewSession(TerminalShell shell)
    {
        if (InvokeRequired)
        {
            return (TerminalSessionDocument?)Invoke(
                new Func<TerminalShell, TerminalSessionDocument?>(CreateNewSession),
                shell);
        }
        if (closing || IsDisposed || Disposing)
        {
            return null;
        }
        var blocked = CreationBlockedReason();
        if (blocked is not null)
        {
            SetStatus(blocked);
            return null;
        }

        var document = new TerminalSessionDocument(NextSessionName(), shell);
        documents.Add(document);
        var row = new TerminalSessionRow(this, document);
        rows[document.Id] = row;
        sessionList.Controls.Add(row);
        ResizeRows();

        var session = new TerminalSession(channel, document.Id);
        document.Session = session;
        session.OutputReceived += (isError, text) => HandleOutput(document, session, isError, text);
        session.Exited += (code, message) => HandleExited(document, session, code, message);
        session.ErrorReceived += message => HandleError(document, session, message);
        session.ChannelClosed += reason => HandleChannelClosed(document, session, reason);

        var window = EnsureTerminalWindow();
        window.OpenDocument(document);
        RefreshDocument(document);
        UpdateEmptyState();
        SetStatus($"Starting {document.ShellDisplay} for {document.Name} on {deviceName}...");
        _ = StartDocumentAsync(document, session, shell);
        return document;
    }

    internal void OpenDocument(TerminalSessionDocument document)
    {
        if (closing || IsDisposed || Disposing || document.Removed)
        {
            return;
        }
        EnsureTerminalWindow().OpenDocument(document);
    }

    internal void RemoveDocument(TerminalSessionDocument document)
    {
        if (closing || IsDisposed || Disposing || document.Removed)
        {
            return;
        }
        document.Removed = true;
        var hadSession = document.Session is not null;
        ReleaseSession(document, sendClose: hadSession);
        documents.Remove(document);
        if (rows.Remove(document.Id, out var row))
        {
            sessionList.Controls.Remove(row);
            row.Dispose();
        }
        terminalWindow?.RemoveDocument(document);
        ResizeRows();
        UpdateEmptyState();
        SetStatus($"Removed {document.Name}.");
    }

    internal bool SendCommand(TerminalSessionDocument document, string line, byte[] bytes)
    {
        if (closing || IsDisposed || Disposing || document.Removed)
        {
            return false;
        }
        if (!available || !channel.IsOpen)
        {
            document.Pane?.AppendSystem(unavailableReason ?? "The connection is not ready yet.");
            return false;
        }
        var session = document.Session;
        if (session is null || document.State != TerminalDocumentState.Running)
        {
            document.Pane?.AppendSystem("The terminal is not running.");
            return false;
        }

        document.Pane?.AppendCommand(line);
        _ = SendInputAsync(document, session, bytes);
        return true;
    }

    private async Task StartDocumentAsync(
        TerminalSessionDocument document,
        TerminalSession session,
        TerminalShell shell)
    {
        try
        {
            await session.StartAsync(shell, InputColumns, InputRows, CancellationToken.None)
                .ConfigureAwait(true);
        }
        catch (Exception ex) when (
            ex is WebSocketException or ObjectDisposedException or InvalidOperationException or
                OperationCanceledException or IOException)
        {
            if (document.Removed || !ReferenceEquals(document.Session, session))
            {
                return;
            }
            ReleaseSession(document, sendClose: false);
            document.State = TerminalDocumentState.Error;
            document.StatusMessage = $"Could not start the terminal: {ex.Message}";
            document.Pane?.AppendSystem(document.StatusMessage);
            RefreshDocument(document);
            SetStatus(document.StatusMessage);
            if (!channel.IsOpen && available)
            {
                ApplyAvailability(false, "The data connection was closed.");
            }
            return;
        }

        if (document.Removed || !ReferenceEquals(document.Session, session) || session.IsFinished)
        {
            return;
        }

        if (document.Shell == TerminalShell.CommandPrompt)
        {
            // Command Prompt prints its native prompt before the first
            // command. HandleOutput marks the session Running once that prompt
            // arrives so echoed commands continue directly after it.
            return;
        }

        MarkRunning(document, session);
    }

    private void MarkRunning(TerminalSessionDocument document, TerminalSession session)
    {
        if (document.Removed || !ReferenceEquals(document.Session, session) ||
            session.IsFinished || document.State != TerminalDocumentState.Starting)
        {
            return;
        }
        document.State = TerminalDocumentState.Running;
        document.StatusMessage = null;
        RefreshDocument(document);
        SetStatus($"{document.Name} is running {document.ShellDisplay} on {deviceName}.");
        terminalWindow?.FocusDocument(document);
    }

    private async Task SendInputAsync(
        TerminalSessionDocument document,
        TerminalSession session,
        byte[] bytes)
    {
        try
        {
            await session.SendInputAsync(bytes, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (
            ex is WebSocketException or ObjectDisposedException or InvalidOperationException or
                OperationCanceledException or IOException)
        {
            if (closing || document.Removed || !ReferenceEquals(document.Session, session))
            {
                return;
            }
            var message = $"The command could not be sent: {ex.Message}";
            document.Pane?.AppendSystem(message);
            SetStatus(message);
            if (!channel.IsOpen && available)
            {
                ApplyAvailability(false, "The data connection was closed.");
            }
        }
    }

    private void HandleOutput(
        TerminalSessionDocument document,
        TerminalSession source,
        bool isError,
        string text)
    {
        if (document.Removed || !ReferenceEquals(document.Session, source))
        {
            return;
        }
        document.Pane?.AppendOutput(text, isError);
        if (document.State == TerminalDocumentState.Starting &&
            document.Shell == TerminalShell.CommandPrompt)
        {
            MarkRunning(document, source);
        }
    }

    private void HandleExited(
        TerminalSessionDocument document,
        TerminalSession source,
        int code,
        string? message)
    {
        if (document.Removed || !ReferenceEquals(document.Session, source))
        {
            return;
        }
        ReleaseSession(document, sendClose: false);
        document.State = TerminalDocumentState.Exited;
        var detail = string.IsNullOrWhiteSpace(message) ? string.Empty : $": {message}";
        document.StatusMessage = $"Process exited with code {code}{detail}";
        document.Pane?.AppendSystem(document.StatusMessage);
        RefreshDocument(document);
        SetStatus($"{document.Name} exited with code {code}{detail}.");
    }

    private void HandleError(
        TerminalSessionDocument document,
        TerminalSession source,
        string message)
    {
        if (document.Removed || !ReferenceEquals(document.Session, source))
        {
            return;
        }
        ReleaseSession(document, sendClose: false);
        document.State = TerminalDocumentState.Error;
        document.StatusMessage = message;
        document.Pane?.AppendSystem($"Terminal error: {message}");
        RefreshDocument(document);
        SetStatus(message);
    }

    private void HandleChannelClosed(
        TerminalSessionDocument document,
        TerminalSession source,
        string reason)
    {
        if (document.Removed || !ReferenceEquals(document.Session, source))
        {
            return;
        }
        ReleaseSession(document, sendClose: false);
        document.State = TerminalDocumentState.Disconnected;
        document.StatusMessage = reason;
        document.Pane?.AppendSystem(reason);
        RefreshDocument(document);
        if (available || !closing)
        {
            ApplyAvailability(false, reason);
        }
    }

    private void ApplyAvailability(bool isAvailable, string? reason)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        available = isAvailable;
        unavailableReason = reason;
        transientStatus = null;
        if (available)
        {
            deviceStatus.SetStatus(
                "Connected",
                Color.FromArgb(16, 185, 129),
                Color.FromArgb(220, 252, 231),
                Color.FromArgb(4, 120, 87));
        }
        else
        {
            deviceStatus.SetStatus(
                "Disconnected",
                Color.FromArgb(239, 68, 68),
                Color.FromArgb(254, 226, 226),
                Color.FromArgb(185, 28, 28));
        }
        shellCombo.Enabled = available && !closing;
        newSessionButton.Enabled = available && !closing;

        if (!available)
        {
            var message = reason ?? "Remote terminal is not available for this session.";
            foreach (var document in documents.ToArray())
            {
                if (document.IsLive)
                {
                    DisconnectDocument(document, message);
                }
            }
        }

        UpdateEmptyState();
        UpdateFooter();
        terminalWindow?.NotifyAvailabilityChanged();
    }

    private void DisconnectDocument(TerminalSessionDocument document, string reason)
    {
        ReleaseSession(document, sendClose: false);
        document.State = TerminalDocumentState.Disconnected;
        document.StatusMessage = reason;
        document.Pane?.AppendSystem(reason);
        RefreshDocument(document);
    }

    private void ReleaseSession(TerminalSessionDocument document, bool sendClose)
    {
        var session = document.Session;
        if (session is null)
        {
            return;
        }
        document.Session = null;
        if (sendClose)
        {
            _ = CloseSessionAsync(session);
        }
        else
        {
            session.Dispose();
        }
    }

    private static async Task CloseSessionAsync(TerminalSession active)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await active
                .CloseAsync(timeout.Token)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (
            ex is WebSocketException or ObjectDisposedException or InvalidOperationException or
                OperationCanceledException or IOException)
        {
        }
        finally
        {
            active.Dispose();
        }
    }

    private void CloseDocumentByUser(TerminalSessionDocument document)
    {
        if (closing || IsDisposed || Disposing || document.Removed || !document.IsLive)
        {
            return;
        }
        ReleaseSession(document, sendClose: true);
        document.State = TerminalDocumentState.Closed;
        document.StatusMessage = "Closed by the Controller.";
        document.Pane?.AppendSystem("Terminal closed.");
        RefreshDocument(document);
        SetStatus($"{document.Name} closed.");
    }

    internal void RenameDocumentForMenu(TerminalSessionDocument document) => RenameDocument(document);

    internal void CloseDocumentForMenu(TerminalSessionDocument document) => CloseDocumentByUser(document);

    /// <summary>
    /// Closing a tab ends that shell and removes the tab, while the session
    /// stays listed in the manager as Closed so its output can be reopened.
    /// </summary>
    internal void CloseDocumentFromTab(TerminalSessionDocument document)
    {
        if (closing || IsDisposed || Disposing || document.Removed)
        {
            return;
        }
        if (document.IsLive)
        {
            CloseDocumentByUser(document);
        }
        terminalWindow?.DetachDocument(document);
    }

    internal void RemoveDocumentForMenu(TerminalSessionDocument document) => RemoveDocument(document);

    private void RenameDocument(TerminalSessionDocument document)
    {
        if (closing || IsDisposed || Disposing || document.Removed)
        {
            return;
        }
        using var dialog = new RenameSessionDialog(document.Name, name => ValidateName(document, name));
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result is null)
        {
            return;
        }
        document.Name = dialog.Result;
        RefreshDocument(document);
        SetStatus($"Renamed the session to {document.Name}.");
    }

    private string? ValidateName(TerminalSessionDocument document, string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            return "Enter a session name.";
        }
        if (trimmed.Length > MaximumNameLength)
        {
            return $"Use {MaximumNameLength} characters or fewer.";
        }
        foreach (var character in trimmed)
        {
            if (char.IsControl(character))
            {
                return "The name contains unsupported characters.";
            }
        }
        if (documents.Any(other =>
            !ReferenceEquals(other, document) &&
            string.Equals(other.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            return "Another session already uses this name.";
        }
        return null;
    }

    private string NextSessionName()
    {
        while (true)
        {
            var candidate = $"session{nextSessionNumber++}";
            if (!documents.Any(document =>
                string.Equals(document.Name, candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return candidate;
            }
        }
    }

    private void RefreshDocument(TerminalSessionDocument document)
    {
        if (IsDisposed || Disposing || document.Removed)
        {
            return;
        }
        if (rows.TryGetValue(document.Id, out var row))
        {
            row.RefreshFromDocument();
        }
        document.Pane?.RefreshState();
        terminalWindow?.NotifyDocumentChanged(document);
    }

    private void UpdateEmptyState()
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        var empty = documents.Count == 0;
        emptyState.Visible = empty;
        sessionList.Visible = !empty;
        if (empty)
        {
            emptyHint.Text = available
                ? $"Click New terminal session to start Windows PowerShell or Command Prompt on {deviceName}."
                : unavailableReason ?? "Remote terminal is not available for this session.";
            emptyState.BringToFront();
            PositionEmptyState();
        }
        else
        {
            ResizeRows();
        }
    }

    private void PositionEmptyState()
    {
        if (IsDisposed || Disposing || emptyState.ClientSize.Width <= 0)
        {
            return;
        }
        var centerX = emptyState.ClientSize.Width / 2;
        var centerY = emptyState.ClientSize.Height / 2;
        emptyGlyph.Location = new Point(centerX - emptyGlyph.Width / 2, Math.Max(8, centerY - 86));
        emptyTitle.Location = new Point(
            Math.Max(8, centerX - emptyTitle.PreferredWidth / 2),
            Math.Max(8, centerY - 30));
        emptyHint.Location = new Point(
            Math.Max(8, centerX - emptyHint.Width / 2),
            Math.Max(8, centerY - 2));
    }

    private void ResizeRows()
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        var width = Math.Max(280, sessionList.ClientSize.Width - 2);
        foreach (var row in rows.Values)
        {
            if (row.Width != width)
            {
                row.Width = width;
            }
        }
    }

    private void UpdateFooter()
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        footerStatus.Text = !string.IsNullOrEmpty(transientStatus)
            ? transientStatus
            : available
                ? $"Full control is active. Terminal sessions run on {deviceName}."
                : unavailableReason ?? "Remote terminal is not available for this session.";
    }

    private void SetStatus(string message)
    {
        transientStatus = message;
        UpdateFooter();
    }

    private TerminalShell SelectedShell =>
        shellCombo.SelectedIndex == 1 ? TerminalShell.CommandPrompt : TerminalShell.PowerShell;

    private TerminalWindowForm EnsureTerminalWindow()
    {
        if (terminalWindow is { IsDisposed: false } existing)
        {
            return existing;
        }
        var window = new TerminalWindowForm(this);
        terminalWindow = window;
        window.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(terminalWindow, window))
            {
                terminalWindow = null;
            }
        };
        return window;
    }

    private void CleanupAll()
    {
        if (cleanedUp)
        {
            return;
        }
        cleanedUp = true;
        foreach (var document in documents.ToArray())
        {
            document.Removed = true;
            ReleaseSession(document, sendClose: true);
        }
        documents.Clear();
        rows.Clear();
        if (!IsDisposed && !Disposing)
        {
            sessionList.Controls.Clear();
        }
        var window = terminalWindow;
        terminalWindow = null;
        window?.ShutdownForManager();
    }

    private bool PostToUi(Action action)
    {
        if (IsDisposed || Disposing)
        {
            return false;
        }
        if (Environment.CurrentManagedThreadId == uiThreadId)
        {
            action();
            return true;
        }
        if (!IsHandleCreated)
        {
            return false;
        }

        try
        {
            BeginInvoke(action);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            closing = true;
            CleanupAll();
        }
        base.Dispose(disposing);
    }
}

internal sealed class TerminalSessionRow : Panel
{
    private readonly TerminalManagerForm owner;
    private readonly TerminalSessionDocument document;
    private readonly TerminalStatusDot statusDot;
    private readonly Label nameLabel;
    private readonly Label detailLabel;
    private readonly FlatButton openButton;
    private readonly FlatButton moreButton;
    private ContextMenuStrip? menu;

    public TerminalSessionRow(TerminalManagerForm owner, TerminalSessionDocument document)
    {
        this.owner = owner;
        this.document = document;
        BackColor = AppTheme.Surface;
        Height = 74;
        Margin = Padding.Empty;

        statusDot = new TerminalStatusDot
        {
            Location = new Point(18, 23),
            Size = new Size(10, 10),
        };
        Controls.Add(statusDot);
        nameLabel = new Label
        {
            AutoEllipsis = true,
            BackColor = Color.Transparent,
            Font = AppTheme.Font(10.5f, FontStyle.Bold),
            ForeColor = AppTheme.Text,
            Location = new Point(36, 12),
            Size = new Size(240, 21),
            Text = document.Name,
        };
        Controls.Add(nameLabel);
        detailLabel = new Label
        {
            AutoEllipsis = true,
            BackColor = Color.Transparent,
            Font = AppTheme.Font(8.7f),
            ForeColor = AppTheme.Muted,
            Location = new Point(36, 37),
            Size = new Size(320, 18),
        };
        Controls.Add(detailLabel);

        openButton = new FlatButton
        {
            CornerRadius = 8,
            Font = AppTheme.Font(9f, FontStyle.Bold),
            Size = new Size(124, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Open terminal",
        };
        openButton.Click += (_, _) => this.owner.OpenDocument(this.document);
        Controls.Add(openButton);
        moreButton = new FlatButton
        {
            CornerRadius = 8,
            Font = AppTheme.Font(10f, FontStyle.Bold),
            Size = new Size(40, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "...",
        };
        moreButton.Click += (_, _) => ShowMoreMenu();
        Controls.Add(moreButton);

        Paint += (_, eventArgs) =>
        {
            using var pen = new Pen(AppTheme.Border);
            eventArgs.Graphics.DrawLine(pen, 16, Height - 1, Width - 16, Height - 1);
        };
        Resize += (_, _) => LayoutRow();
        RefreshFromDocument();
        LayoutRow();
    }

    public void RefreshFromDocument()
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        nameLabel.Text = document.Name;
        detailLabel.Text =
            $"{document.ShellDisplay}  ·  {document.Timestamp}  ·  {document.StateDisplay}";
        statusDot.DotColor = document.State switch
        {
            TerminalDocumentState.Running => Color.FromArgb(16, 185, 129),
            TerminalDocumentState.Starting => Color.FromArgb(217, 119, 6),
            TerminalDocumentState.Error or TerminalDocumentState.Disconnected => Color.FromArgb(220, 38, 38),
            _ => Color.FromArgb(148, 163, 184),
        };
        statusDot.Invalidate();
        openButton.Enabled = true;
        moreButton.Enabled = true;
        Invalidate();
    }

    private void LayoutRow()
    {
        var centerY = Math.Max(6, (Height - 34) / 2);
        moreButton.Location = new Point(Math.Max(8, Width - 16 - moreButton.Width), centerY);
        openButton.Location = new Point(
            Math.Max(8, moreButton.Left - 8 - openButton.Width),
            centerY);
        var textWidth = Math.Max(60, openButton.Left - 36 - 12);
        nameLabel.Width = textWidth;
        detailLabel.Width = textWidth;
    }

    private void ShowMoreMenu()
    {
        menu?.Dispose();
        menu = AppTheme.ContextMenu();
        var rename = new ToolStripMenuItem("Rename...");
        rename.Click += (_, _) => owner.RenameDocumentForMenu(document);
        menu.Items.Add(rename);
        menu.Items.Add(new ToolStripSeparator());
        var close = new ToolStripMenuItem("Close terminal")
        {
            Enabled = document.IsLive,
        };
        close.Click += (_, _) => owner.CloseDocumentForMenu(document);
        menu.Items.Add(close);
        var remove = new ToolStripMenuItem("Remove session");
        remove.Click += (_, _) => owner.RemoveDocumentForMenu(document);
        menu.Items.Add(remove);
        menu.Closed += (_, _) =>
        {
            var toDispose = menu;
            menu = null;
            if (toDispose is not null)
            {
                BeginInvoke(new Action(toDispose.Dispose));
            }
        };
        menu.Show(moreButton, new Point(0, moreButton.Height));
    }
}

internal sealed class TerminalStatusPill : Control
{
    private Color dotColor = Color.FromArgb(239, 68, 68);
    private Color fillColor = Color.FromArgb(254, 226, 226);
    private Color textColor = Color.FromArgb(185, 28, 28);

    public TerminalStatusPill()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint,
            true);
        BackColor = AppTheme.Surface;
        Font = AppTheme.Font(8.5f, FontStyle.Bold);
        TabStop = false;
    }

    public void SetStatus(string text, Color dot, Color fill, Color foreColor)
    {
        Text = text;
        dotColor = dot;
        fillColor = fill;
        textColor = foreColor;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.Clear(Parent?.BackColor ?? AppTheme.Surface);
        var bounds = new RectangleF(0, 0, Width - 1, Height - 1);
        using var path = AppTheme.RoundedRect(bounds, Height / 2f);
        using var fill = new SolidBrush(fillColor);
        eventArgs.Graphics.FillPath(fill, path);
        using var dotBrush = new SolidBrush(dotColor);
        var dotSize = 8;
        eventArgs.Graphics.FillEllipse(
            dotBrush,
            10,
            (Height - dotSize) / 2,
            dotSize,
            dotSize);
        var textRect = new Rectangle(24, 0, Math.Max(0, Width - 30), Height);
        TextRenderer.DrawText(
            eventArgs.Graphics,
            Text,
            Font,
            textRect,
            textColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }
}

internal sealed class TerminalDeviceBadge : Control
{
    public TerminalDeviceBadge()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint,
            true);
        BackColor = AppTheme.Surface;
        TabStop = false;
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.Clear(Parent?.BackColor ?? AppTheme.Surface);
        var bounds = new RectangleF(0, 0, Width - 1, Height - 1);
        using var path = AppTheme.RoundedRect(bounds, 11);
        using var fill = new SolidBrush(Color.FromArgb(15, 23, 42));
        eventArgs.Graphics.FillPath(fill, path);
        using var iconFont = AppTheme.IconFont(15f);
        var flags = TextFormatFlags.HorizontalCenter |
                    TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPadding;
        TextRenderer.DrawText(
            eventArgs.Graphics,
            "\uE756",
            iconFont,
            new Rectangle(0, 0, Width, Height),
            Color.FromArgb(147, 197, 253),
            flags);
    }
}

internal sealed class TerminalStatusDot : Control
{
    private Color dotColor = Color.FromArgb(148, 163, 184);

    public TerminalStatusDot()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint,
            true);
        BackColor = AppTheme.Surface;
        TabStop = false;
    }

    public Color DotColor
    {
        get => dotColor;
        set
        {
            dotColor = value;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.Clear(Parent?.BackColor ?? AppTheme.Surface);
        using var brush = new SolidBrush(dotColor);
        eventArgs.Graphics.FillEllipse(brush, 0, 0, Width - 1, Height - 1);
    }
}

internal sealed class RenameSessionDialog : Form
{
    private readonly TextBox nameBox;
    private readonly Label errorLabel;
    private readonly Func<string, string?> validate;

    public RenameSessionDialog(string currentName, Func<string, string?> validate)
    {
        this.validate = validate;
        Text = "Rename session";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(380, 190);
        BackColor = AppTheme.Surface;
        Font = AppTheme.Font(9.5f);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;

        Controls.Add(new Label
        {
            AutoSize = true,
            Font = AppTheme.Font(9f, FontStyle.Bold),
            ForeColor = AppTheme.Text,
            Location = new Point(20, 18),
            Text = "Session name",
        });
        errorLabel = new Label
        {
            AutoEllipsis = true,
            Font = AppTheme.Font(8.5f),
            ForeColor = AppTheme.Danger,
            Location = new Point(20, 78),
            Size = new Size(340, 20),
            Text = string.Empty,
        };
        nameBox = new TextBox
        {
            BorderStyle = BorderStyle.FixedSingle,
            Font = AppTheme.Font(10f),
            Location = new Point(20, 44),
            MaxLength = 32,
            Size = new Size(340, 28),
            Text = currentName,
        };
        nameBox.TextChanged += (_, _) => errorLabel.Text = string.Empty;
        Controls.Add(nameBox);
        Controls.Add(errorLabel);

        var cancel = new FlatButton
        {
            DialogResult = DialogResult.Cancel,
            Location = new Point(154, 132),
            Size = new Size(100, 36),
            Style = FlatButtonStyle.Secondary,
            Text = "Cancel",
        };
        Controls.Add(cancel);
        var save = new FlatButton
        {
            Location = new Point(260, 132),
            Size = new Size(100, 36),
            Style = FlatButtonStyle.Primary,
            Text = "Save",
        };
        save.Click += (_, _) => TrySave();
        Controls.Add(save);
        AcceptButton = save;
        CancelButton = cancel;
        Shown += (_, _) =>
        {
            nameBox.Focus();
            nameBox.SelectAll();
        };
    }

    public string? Result { get; private set; }

    private void TrySave()
    {
        var error = validate(nameBox.Text);
        if (error is not null)
        {
            errorLabel.Text = error;
            nameBox.Focus();
            return;
        }
        Result = nameBox.Text.Trim();
        DialogResult = DialogResult.OK;
        Close();
    }
}
