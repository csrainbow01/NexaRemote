using System.Net.WebSockets;
using System.Text;

namespace NexaRemote.App;

internal sealed class TerminalForm : Form
{
    private const int MaximumScrollbackChars = 200_000;
    private const int TrimScrollbackChars = 150_000;
    private const int MaximumHistoryEntries = 100;
    private const int InputColumns = 120;
    private const int InputRows = 30;
    private readonly SessionDataChannel channel;
    private readonly string peerLabel;
    private readonly TextBox output;
    private readonly TextBox input;
    private readonly ComboBox shellCombo;
    private readonly FlatButton connectButton;
    private readonly FlatButton disconnectButton;
    private readonly FlatButton clearButton;
    private readonly FlatButton sendButton;
    private readonly Label statusLabel;
    private readonly Label noteLabel;
    private readonly List<string> history = [];
    private readonly int uiThreadId = Environment.CurrentManagedThreadId;
    private TerminalSession? session;
    private bool available;
    private string? unavailableReason;
    private string pendingDraft = string.Empty;
    private int historyIndex;
    private bool closing;
    private bool skipLeadingLf;

    public TerminalForm(SessionDataChannel channel, string peerLabel)
    {
        this.channel = channel;
        this.peerLabel = peerLabel;
        Text = "NexaDesk - Terminal";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(920, 620);
        MinimumSize = new Size(720, 480);
        BackColor = AppTheme.Canvas;
        Font = AppTheme.Font(9.5f);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
        ShowInTaskbar = true;
        KeyPreview = false;

        var root = new TableLayoutPanel
        {
            BackColor = AppTheme.Canvas,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            RowCount = 5,
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        Controls.Add(root);

        var header = new Panel
        {
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
        };
        header.Paint += (_, eventArgs) =>
        {
            using var pen = new Pen(AppTheme.Border);
            eventArgs.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
        };
        header.Controls.Add(new Label
        {
            AutoSize = true,
            Font = AppTheme.Font(13.5f, FontStyle.Bold),
            ForeColor = AppTheme.Text,
            Location = new Point(20, 11),
            Text = "Interactive Terminal",
        });
        header.Controls.Add(new Label
        {
            AutoEllipsis = true,
            Font = AppTheme.Font(9f),
            ForeColor = AppTheme.Muted,
            Location = new Point(20, 38),
            Size = new Size(860, 18),
            Text = $"Commands run on {peerLabel}. Full control is required for this session.",
        });
        root.Controls.Add(header, 0, 0);

        var toolbar = new FlowLayoutPanel
        {
            BackColor = AppTheme.Canvas,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(18, 8, 18, 6),
            WrapContents = false,
        };
        toolbar.Controls.Add(new Label
        {
            AutoSize = false,
            ForeColor = AppTheme.Muted,
            Margin = new Padding(0, 7, 8, 0),
            Size = new Size(42, 22),
            Text = "Shell",
            TextAlign = ContentAlignment.MiddleLeft,
        });
        shellCombo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Font = AppTheme.Font(9.5f),
            Margin = new Padding(0, 4, 12, 0),
            Size = new Size(196, 28),
        };
        shellCombo.Items.AddRange(new object[]
        {
            new ShellChoice("Windows PowerShell", TerminalShell.PowerShell),
            new ShellChoice("Command Prompt (ANSI)", TerminalShell.CommandPrompt),
        });
        shellCombo.SelectedIndex = 0;
        shellCombo.SelectedIndexChanged += (_, _) => UpdateShellNote();
        toolbar.Controls.Add(shellCombo);

        connectButton = CreateToolbarButton("Connect", 96, FlatButtonStyle.Primary);
        connectButton.Click += async (_, _) => await ConnectAsync();
        toolbar.Controls.Add(connectButton);

        disconnectButton = CreateToolbarButton("Disconnect", 104, FlatButtonStyle.Secondary);
        disconnectButton.Click += (_, _) => DisconnectByUser();
        toolbar.Controls.Add(disconnectButton);

        clearButton = CreateToolbarButton("Clear", 84, FlatButtonStyle.Secondary);
        clearButton.Click += (_, _) => ClearOutput();
        toolbar.Controls.Add(clearButton);
        root.Controls.Add(toolbar, 0, 1);

        var outputHost = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(18, 4, 18, 8),
        };
        output = new TextBox
        {
            AcceptsReturn = true,
            BackColor = Color.FromArgb(15, 23, 42),
            BorderStyle = BorderStyle.FixedSingle,
            Dock = DockStyle.Fill,
            Font = new Font("Consolas", 9.8f),
            ForeColor = Color.FromArgb(226, 232, 240),
            HideSelection = false,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            ShortcutsEnabled = true,
            TabStop = false,
            WordWrap = false,
        };
        outputHost.Controls.Add(output);
        root.Controls.Add(outputHost, 0, 2);

        var inputHost = new TableLayoutPanel
        {
            BackColor = AppTheme.Canvas,
            ColumnCount = 3,
            Dock = DockStyle.Fill,
            Padding = new Padding(18, 4, 18, 6),
            RowCount = 1,
        };
        inputHost.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72));
        inputHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        inputHost.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 86));
        inputHost.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        inputHost.Controls.Add(new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            ForeColor = AppTheme.Muted,
            Margin = Padding.Empty,
            Text = "Command",
            TextAlign = ContentAlignment.MiddleLeft,
        }, 0, 0);
        input = new TextBox
        {
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            BackColor = AppTheme.Surface,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Consolas", 10f),
            MaxLength = 2000,
            Margin = new Padding(0, 4, 10, 4),
        };
        input.KeyDown += HandleInputKeyDown;
        inputHost.Controls.Add(input, 1, 0);
        sendButton = new FlatButton
        {
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 2, 0, 2),
            Style = FlatButtonStyle.Secondary,
            Text = "Send",
        };
        sendButton.Click += (_, _) => SendCurrentLine();
        inputHost.Controls.Add(sendButton, 2, 0);
        root.Controls.Add(inputHost, 0, 3);

        var footer = new TableLayoutPanel
        {
            BackColor = AppTheme.Surface,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Padding = new Padding(18, 3, 18, 3),
            RowCount = 2,
        };
        footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        statusLabel = new Label
        {
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            Font = AppTheme.Font(8.8f),
            ForeColor = AppTheme.Muted,
            Margin = Padding.Empty,
            Text = "Terminal is not ready.",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        footer.Controls.Add(statusLabel, 0, 0);
        noteLabel = new Label
        {
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            Font = AppTheme.Font(8.2f),
            ForeColor = AppTheme.Muted,
            Margin = Padding.Empty,
            Text = "Line-based input · Enter sends the command.",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        footer.Controls.Add(noteLabel, 0, 1);
        root.Controls.Add(footer, 0, 4);

        FormClosing += HandleFormClosing;
        Shown += (_, _) =>
        {
            if (!closing && available && session is null)
            {
                _ = ConnectAsync();
            }
        };
        _ = Handle;
        UpdateControls();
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

    private static FlatButton CreateToolbarButton(string text, int width, FlatButtonStyle style) =>
        new()
        {
            Margin = new Padding(0, 2, 8, 0),
            Size = new Size(width, 34),
            Style = style,
            Text = text,
        };

    private void UpdateShellNote()
    {
        noteLabel.Text = SelectedShell == TerminalShell.PowerShell
            ? "Line-based input · Enter sends the command. PowerShell runs with UTF-8 input and output."
            : "Line-based input · Enter sends the command. Command Prompt is best-effort for non-ANSI text.";
    }

    private TerminalShell SelectedShell =>
        shellCombo.SelectedItem is ShellChoice choice
            ? choice.Shell
            : TerminalShell.PowerShell;

    private static string ShellDisplay(TerminalShell shell) =>
        shell == TerminalShell.PowerShell ? "Windows PowerShell" : "Command Prompt";

    private void ApplyAvailability(bool isAvailable, string? reason)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        available = isAvailable;
        unavailableReason = reason;
        if (!available)
        {
            var active = session;
            if (active is not null)
            {
                ReleaseSession(active, sendClose: false);
                AppendLogLine(reason ?? "Terminal disconnected.");
            }
            if (session is null)
            {
                statusLabel.Text = reason ?? "Interactive Terminal is not available for this session.";
            }
        }
        else if (session is null)
        {
            statusLabel.Text = "Ready. Click Connect to start a terminal on the Host.";
        }

        UpdateControls();
    }

    private async Task ConnectAsync()
    {
        if (closing || IsDisposed || session is not null)
        {
            return;
        }
        if (!available || !channel.IsOpen)
        {
            statusLabel.Text = unavailableReason ?? "The data connection is not ready.";
            UpdateControls();
            return;
        }

        var shell = SelectedShell;
        var terminalId = Guid.NewGuid();
        var newSession = new TerminalSession(channel, terminalId);
        newSession.OutputReceived += (isError, text) => HandleOutput(newSession, isError, text);
        newSession.Exited += (code, message) => HandleExited(newSession, code, message);
        newSession.ErrorReceived += message => HandleError(newSession, message);
        newSession.ChannelClosed += reason => HandleChannelClosed(newSession, reason);
        session = newSession;
        statusLabel.Text = $"Starting {ShellDisplay(shell)} on the Host...";
        UpdateControls();

        try
        {
            await newSession.StartAsync(
                shell,
                InputColumns,
                InputRows,
                CancellationToken.None);
        }
        catch (Exception ex) when (
            ex is WebSocketException or ObjectDisposedException or InvalidOperationException or
                OperationCanceledException or IOException)
        {
            if (ReferenceEquals(session, newSession))
            {
                ReleaseSession(newSession, sendClose: false);
                AppendLogLine($"Could not start the terminal: {ex.Message}");
                statusLabel.Text = $"Could not start the terminal: {ex.Message}";
                UpdateControls();
            }
            return;
        }

        if (!ReferenceEquals(session, newSession) || newSession.IsFinished)
        {
            return;
        }

        statusLabel.Text = $"Terminal running · {ShellDisplay(shell)} on {peerLabel}.";
        UpdateControls();
        input.Focus();
    }

    private void DisconnectByUser()
    {
        var active = session;
        if (active is null)
        {
            return;
        }

        ReleaseSession(active, sendClose: true);
        AppendLogLine("Disconnected.");
        statusLabel.Text = available
            ? "Disconnected. Click Connect to start a new terminal."
            : unavailableReason ?? "Disconnected.";
        UpdateControls();
    }

    private void HandleOutput(TerminalSession source, bool isError, string text)
    {
        if (closing || !ReferenceEquals(session, source))
        {
            return;
        }

        AppendOutput(text);
        UpdateControls();
    }

    private void HandleExited(TerminalSession source, int code, string? message)
    {
        if (!ReferenceEquals(session, source))
        {
            return;
        }

        ReleaseSession(source, sendClose: false);
        var detail = string.IsNullOrWhiteSpace(message) ? string.Empty : $": {message}";
        AppendLogLine($"Terminal exited with code {code}{detail}");
        statusLabel.Text = available
            ? $"The terminal exited with code {code}. Click Connect to start a new terminal."
            : unavailableReason ?? $"The terminal exited with code {code}.";
        UpdateControls();
    }

    private void HandleError(TerminalSession source, string message)
    {
        if (!ReferenceEquals(session, source))
        {
            return;
        }

        ReleaseSession(source, sendClose: false);
        AppendLogLine($"Terminal error: {message}");
        statusLabel.Text = message;
        UpdateControls();
    }

    private void HandleChannelClosed(TerminalSession source, string reason)
    {
        if (!ReferenceEquals(session, source))
        {
            return;
        }

        ReleaseSession(source, sendClose: false);
        available = false;
        unavailableReason = reason;
        AppendLogLine(reason);
        statusLabel.Text = reason;
        UpdateControls();
    }

    private void ReleaseSession(TerminalSession active, bool sendClose)
    {
        if (!ReferenceEquals(session, active))
        {
            return;
        }

        session = null;
        if (sendClose)
        {
            _ = CloseSessionAsync(active);
        }
        else
        {
            active.Dispose();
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

    private void UpdateControls()
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        var active = session is not null;
        connectButton.Enabled = available && !active;
        disconnectButton.Enabled = active;
        clearButton.Enabled = output.TextLength > 0;
        sendButton.Enabled = active && available;
        input.Enabled = active && available;
        shellCombo.Enabled = available && !active;
        if (!closing)
        {
            UpdateShellNote();
        }
    }

    private void SendCurrentLine()
    {
        var active = session;
        if (closing || active is null || !available)
        {
            return;
        }

        var line = input.Text;
        var bytes = Encoding.UTF8.GetBytes(line + "\r\n");
        if (bytes.Length > TerminalProtocol.MaximumInputBytes)
        {
            statusLabel.Text = "The command is too long to send.";
            return;
        }

        RememberHistory(line);
        input.Clear();
        historyIndex = history.Count;
        pendingDraft = string.Empty;
        _ = SendInputAsync(active, bytes);
    }

    private async Task SendInputAsync(TerminalSession active, byte[] bytes)
    {
        try
        {
            await active
                .SendInputAsync(bytes, CancellationToken.None)
                .ConfigureAwait(true);
        }
        catch (Exception ex) when (
            ex is WebSocketException or ObjectDisposedException or InvalidOperationException or
                OperationCanceledException or IOException)
        {
            if (ReferenceEquals(session, active) && !closing)
            {
                AppendLogLine($"The command could not be sent: {ex.Message}");
                statusLabel.Text = $"The command could not be sent: {ex.Message}";
                if (!channel.IsOpen)
                {
                    ApplyAvailability(false, "The data connection is closed.");
                }
            }
        }
    }

    private void RememberHistory(string line)
    {
        if (line.Length == 0)
        {
            return;
        }
        if (history.Count == 0 || !string.Equals(history[^1], line, StringComparison.Ordinal))
        {
            history.Add(line);
            if (history.Count > MaximumHistoryEntries)
            {
                history.RemoveAt(0);
            }
        }
        historyIndex = history.Count;
        pendingDraft = string.Empty;
    }

    private void HandleInputKeyDown(object? sender, KeyEventArgs eventArgs)
    {
        if (eventArgs.KeyCode == Keys.Enter)
        {
            eventArgs.SuppressKeyPress = true;
            SendCurrentLine();
            return;
        }
        if (eventArgs.KeyCode == Keys.Up)
        {
            eventArgs.SuppressKeyPress = true;
            MoveHistory(-1);
            return;
        }
        if (eventArgs.KeyCode == Keys.Down)
        {
            eventArgs.SuppressKeyPress = true;
            MoveHistory(1);
        }
    }

    private void MoveHistory(int direction)
    {
        if (history.Count == 0)
        {
            return;
        }

        if (historyIndex == history.Count)
        {
            pendingDraft = input.Text;
        }
        var next = Math.Clamp(historyIndex + direction, 0, history.Count);
        if (next == historyIndex)
        {
            return;
        }
        historyIndex = next;
        input.Text = historyIndex == history.Count
            ? pendingDraft
            : history[historyIndex];
        input.SelectionStart = input.TextLength;
        input.SelectionLength = 0;
    }

    private void ClearOutput()
    {
        output.Clear();
        skipLeadingLf = false;
        UpdateControls();
    }

    private void AppendLogLine(string line)
    {
        var prefix = output.TextLength > 0 && output.Text[^1] is not ('\n' or '\r')
            ? "\r\n"
            : string.Empty;
        AppendOutput(prefix + line + "\r\n");
    }

    private void AppendOutput(string text)
    {
        if (string.IsNullOrEmpty(text) || IsDisposed || Disposing)
        {
            return;
        }

        var normalized = NormalizeNewlines(text);
        if (normalized.Length > 0)
        {
            output.AppendText(normalized);
        }

        if (output.TextLength > MaximumScrollbackChars)
        {
            var all = output.Text;
            var remove = Math.Max(0, all.Length - TrimScrollbackChars);
            if (remove > 0 && remove < all.Length &&
                char.IsLowSurrogate(all[remove]))
            {
                remove++;
            }
            output.Text = remove > 0 && remove < all.Length ? all[remove..] : string.Empty;
        }

        if (output.TextLength > 0)
        {
            output.SelectionStart = output.TextLength;
            output.SelectionLength = 0;
            output.ScrollToCaret();
        }
    }

    private string NormalizeNewlines(string text)
    {
        var builder = new StringBuilder(text.Length + 16);
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (character == '\r')
            {
                builder.Append("\r\n");
                if (index + 1 < text.Length && text[index + 1] == '\n')
                {
                    index++;
                    skipLeadingLf = false;
                }
                else if (index + 1 == text.Length)
                {
                    skipLeadingLf = true;
                }
                else
                {
                    skipLeadingLf = false;
                }
            }
            else if (character == '\n')
            {
                if (skipLeadingLf)
                {
                    skipLeadingLf = false;
                    continue;
                }
                builder.Append("\r\n");
            }
            else
            {
                skipLeadingLf = false;
                if (character != '\0')
                {
                    builder.Append(character);
                }
            }
        }

        return builder.ToString();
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

    private void HandleFormClosing(object? sender, FormClosingEventArgs eventArgs)
    {
        closing = true;
        CleanupActive();
    }

    private void CleanupActive()
    {
        var active = session;
        if (active is not null)
        {
            ReleaseSession(active, sendClose: true);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            closing = true;
            CleanupActive();
        }
        base.Dispose(disposing);
    }

    private sealed class ShellChoice
    {
        public ShellChoice(string label, TerminalShell shell)
        {
            Label = label;
            Shell = shell;
        }

        public string Label { get; }

        public TerminalShell Shell { get; }

        public override string ToString() => Label;
    }
}
