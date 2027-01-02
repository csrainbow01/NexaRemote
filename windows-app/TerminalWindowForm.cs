#pragma warning disable WFO1000

using System.Drawing.Drawing2D;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;

namespace NexaRemote.App;

internal static class TerminalTheme
{
    public static readonly Color Chrome = Color.FromArgb(17, 24, 39);
    public static readonly Color TabStrip = Color.FromArgb(15, 23, 42);
    public static readonly Color Background = Color.FromArgb(9, 14, 26);
    public static readonly Color InputBackground = Color.FromArgb(17, 24, 39);
    public static readonly Color Border = Color.FromArgb(31, 41, 55);
    public static readonly Color Text = Color.FromArgb(226, 232, 240);
    public static readonly Color Muted = Color.FromArgb(148, 163, 184);
    public static readonly Color Dim = Color.FromArgb(100, 116, 139);
    public static readonly Color Accent = Color.FromArgb(96, 165, 250);
    public static readonly Color Prompt = Color.FromArgb(125, 211, 252);
    public static readonly Color Error = Color.FromArgb(252, 165, 165);
    public static readonly Color Hover = Color.FromArgb(30, 41, 59);
    public static readonly Color CloseHover = Color.FromArgb(127, 29, 29);
    public static readonly Color CloseHoverGlyph = Color.FromArgb(254, 202, 202);
}

/// <summary>
/// Dark tabbed terminal window. Each tab binds to one live or finished
/// <see cref="TerminalSessionDocument"/> from the Remote terminal manager.
/// Closing the window hides it so running sessions stay available from the
/// manager; closing a tab ends and removes that session.
/// </summary>
internal sealed class TerminalWindowForm : Form
{
    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmUseImmersiveDarkModeBefore20H1 = 19;
    private readonly TerminalManagerForm manager;
    private readonly TableLayoutPanel topBar;
    private readonly FlowLayoutPanel tabFlow;
    private readonly FlowLayoutPanel rightTools;
    private readonly DarkIconButton plusButton;
    private readonly DarkIconButton dropdownButton;
    private readonly ContextMenuStrip tabMenu;
    private readonly Panel contentHost;
    private readonly Dictionary<Guid, TerminalPane> panes = new();
    private readonly Dictionary<Guid, TerminalTab> tabs = new();
    private readonly ToolTip toolTip = new();
    private Guid? activeId;
    private bool allowClose;
    private bool shuttingDown;

    public TerminalWindowForm(TerminalManagerForm manager)
    {
        this.manager = manager;
        Text = "NexaDesk - Terminal";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1000, 640);
        MinimumSize = new Size(680, 420);
        BackColor = TerminalTheme.Background;
        ForeColor = TerminalTheme.Text;
        Font = AppTheme.Font(9.5f);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
        ShowInTaskbar = true;
        KeyPreview = false;

        topBar = new TableLayoutPanel
        {
            BackColor = TerminalTheme.TabStrip,
            ColumnCount = 2,
            Dock = DockStyle.Top,
            Height = 42,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            RowCount = 1,
        };
        topBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        topBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        topBar.Paint += (_, eventArgs) =>
        {
            using var pen = new Pen(TerminalTheme.Border);
            eventArgs.Graphics.DrawLine(pen, 0, topBar.Height - 1, topBar.Width, topBar.Height - 1);
        };

        tabFlow = new FlowLayoutPanel
        {
            AutoScroll = false,
            BackColor = TerminalTheme.TabStrip,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = Padding.Empty,
            Padding = new Padding(8, 0, 0, 0),
            WrapContents = false,
        };
        tabFlow.Resize += (_, _) => LayoutTabs();
        topBar.Controls.Add(tabFlow, 0, 0);

        rightTools = new FlowLayoutPanel
        {
            AutoSize = true,
            BackColor = TerminalTheme.TabStrip,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = Padding.Empty,
            Padding = new Padding(2, 5, 8, 5),
            WrapContents = false,
        };
        rightTools.Paint += (_, eventArgs) =>
        {
            using var pen = new Pen(TerminalTheme.Border);
            eventArgs.Graphics.DrawLine(
                pen,
                0,
                rightTools.Height - 1,
                rightTools.Width,
                rightTools.Height - 1);
        };
        plusButton = new DarkIconButton
        {
            AccessibleName = "New terminal session",
            Glyph = "\uE710",
            GlyphSize = 10.5f,
            Margin = new Padding(0, 0, 4, 0),
            Size = new Size(32, 32),
        };
        plusButton.Click += (_, _) => CreateNewFromChrome(TerminalShell.PowerShell);
        rightTools.Controls.Add(plusButton);
        dropdownButton = new DarkIconButton
        {
            AccessibleName = "Terminal sessions",
            Glyph = "\uE70D",
            GlyphSize = 9f,
            Size = new Size(32, 32),
        };
        dropdownButton.Click += (_, _) => ShowSessionMenu();
        rightTools.Controls.Add(dropdownButton);
        topBar.Controls.Add(rightTools, 1, 0);

        contentHost = new Panel
        {
            BackColor = TerminalTheme.Background,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
        };
        var root = new TableLayoutPanel
        {
            BackColor = TerminalTheme.Background,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            RowCount = 2,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        topBar.Dock = DockStyle.Fill;
        root.Controls.Add(topBar, 0, 0);
        root.Controls.Add(contentHost, 0, 1);
        Controls.Add(root);

        tabMenu = TerminalDarkMenu.Create();
        tabMenu.ShowCheckMargin = false;
        tabMenu.ShowImageMargin = false;

        toolTip.SetToolTip(plusButton, "New Windows PowerShell session");
        toolTip.SetToolTip(dropdownButton, "Show terminal sessions");

        FormClosing += (_, eventArgs) =>
        {
            if (!allowClose)
            {
                eventArgs.Cancel = true;
                Hide();
            }
        };
        plusButton.Enabled = manager.IsAvailable;
    }

    internal bool HasTab(TerminalSessionDocument document) => tabs.ContainsKey(document.Id);

    internal bool HasPane(TerminalSessionDocument document) => panes.ContainsKey(document.Id);

    public void OpenDocument(TerminalSessionDocument document)
    {
        if (shuttingDown || IsDisposed || Disposing || document.Removed)
        {
            return;
        }
        if (!panes.ContainsKey(document.Id))
        {
            AddDocument(document);
        }
        else if (!tabs.ContainsKey(document.Id))
        {
            AddTab(document);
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
        SelectDocument(document);
        FocusDocument(document);
    }

    public void RemoveDocument(TerminalSessionDocument document)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        var wasActive = activeId == document.Id;
        if (panes.Remove(document.Id, out var pane))
        {
            contentHost.Controls.Remove(pane);
            pane.Dispose();
            if (ReferenceEquals(document.Pane, pane))
            {
                document.Pane = null;
            }
        }
        DetachTab(document);
        if (wasActive)
        {
            SelectAfterRemoval();
        }
        else
        {
            UpdateWindowTitle();
        }
    }

    /// <summary>
    /// Hides a session's tab while keeping its scrollback pane alive so the
    /// manager can reopen the ended session.
    /// </summary>
    public void DetachDocument(TerminalSessionDocument document)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        var wasActive = activeId == document.Id;
        if (panes.TryGetValue(document.Id, out var pane))
        {
            pane.Visible = false;
        }
        DetachTab(document);
        if (wasActive)
        {
            SelectAfterRemoval();
        }
        else
        {
            UpdateWindowTitle();
        }
    }

    public void NotifyDocumentChanged(TerminalSessionDocument document)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        if (tabs.TryGetValue(document.Id, out var tab))
        {
            tab.RefreshFromDocument();
            toolTip.SetToolTip(
                tab,
                $"{document.Name} · {document.ShellDisplay} · {document.StateDisplay}");
            LayoutTabs();
        }
        if (panes.TryGetValue(document.Id, out var pane))
        {
            pane.RefreshState();
        }
        if (activeId == document.Id)
        {
            UpdateWindowTitle();
        }
    }

    public void NotifyAvailabilityChanged()
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        plusButton.Enabled = manager.IsAvailable;
    }

    public void FocusDocument(TerminalSessionDocument document)
    {
        if (IsDisposed || Disposing || activeId != document.Id)
        {
            return;
        }
        if (panes.TryGetValue(document.Id, out var pane))
        {
            pane.FocusInputOrOutput();
        }
    }

    public void ShutdownForManager()
    {
        if (IsDisposed)
        {
            return;
        }
        shuttingDown = true;
        allowClose = true;
        try
        {
            Close();
        }
        catch (ObjectDisposedException)
        {
        }
        if (!IsDisposed)
        {
            Dispose();
        }
    }

    private void AddDocument(TerminalSessionDocument document)
    {
        var pane = new TerminalPane(document, manager.SendCommand)
        {
            Dock = DockStyle.Fill,
            Visible = false,
        };
        document.Pane = pane;
        panes[document.Id] = pane;
        contentHost.Controls.Add(pane);
        AddTab(document);
    }

    private void AddTab(TerminalSessionDocument document)
    {
        var tab = new TerminalTab(document);
        tab.SelectRequested += () => SelectDocument(document);
        tab.CloseRequested += () => manager.CloseDocumentFromTab(document);
        tabs[document.Id] = tab;
        tabFlow.Controls.Add(tab);
        toolTip.SetToolTip(
            tab,
            $"{document.Name} · {document.ShellDisplay} · {document.StateDisplay}");
        LayoutTabs();
    }

    private void DetachTab(TerminalSessionDocument document)
    {
        if (tabs.Remove(document.Id, out var tab))
        {
            tabFlow.Controls.Remove(tab);
            tab.Dispose();
        }
        LayoutTabs();
    }

    private void SelectAfterRemoval()
    {
        activeId = null;
        TerminalSessionDocument? next = null;
        foreach (var candidate in manager.Documents)
        {
            if (tabs.ContainsKey(candidate.Id))
            {
                next = candidate;
            }
        }
        if (next is not null)
        {
            SelectDocument(next);
            return;
        }
        UpdateWindowTitle();
        if (Visible)
        {
            Hide();
        }
    }

    private void SelectDocument(TerminalSessionDocument document)
    {
        if (!panes.TryGetValue(document.Id, out var selected))
        {
            return;
        }
        activeId = document.Id;
        foreach (var pair in panes)
        {
            pair.Value.Visible = pair.Key == document.Id;
        }
        foreach (var pair in tabs)
        {
            pair.Value.Active = pair.Key == document.Id;
        }
        UpdateWindowTitle();
        if (Visible)
        {
            selected.FocusInputOrOutput();
        }
    }

    private void UpdateWindowTitle()
    {
        TerminalSessionDocument? active = null;
        if (activeId is { } id)
        {
            foreach (var document in manager.Documents)
            {
                if (document.Id == id)
                {
                    active = document;
                    break;
                }
            }
        }
        Text = active is null
            ? "NexaDesk - Terminal"
            : $"NexaDesk - Terminal - {active.Name}";
    }

    private void LayoutTabs()
    {
        if (tabFlow.IsDisposed || tabFlow.Disposing)
        {
            return;
        }
        var list = new List<TerminalTab>();
        foreach (Control control in tabFlow.Controls)
        {
            if (control is TerminalTab { IsDisposed: false } tab)
            {
                list.Add(tab);
            }
        }
        if (list.Count == 0)
        {
            return;
        }
        var available = Math.Max(
            120,
            tabFlow.ClientSize.Width - tabFlow.Padding.Horizontal - list.Count * 2);
        var desired = list.Sum(tab => tab.DesiredWidth);
        var widths = new int[list.Count];
        if (desired <= available)
        {
            for (var index = 0; index < list.Count; index++)
            {
                widths[index] = list[index].DesiredWidth;
            }
        }
        else
        {
            var scale = (double)available / desired;
            var used = 0;
            for (var index = 0; index < list.Count; index++)
            {
                widths[index] = Math.Max(56, (int)Math.Floor(list[index].DesiredWidth * scale));
                used += widths[index];
            }
            while (used > available)
            {
                var widestIndex = -1;
                for (var index = 0; index < list.Count; index++)
                {
                    if (widths[index] > 56 &&
                        (widestIndex < 0 || widths[index] > widths[widestIndex]))
                    {
                        widestIndex = index;
                    }
                }
                if (widestIndex < 0)
                {
                    break;
                }
                widths[widestIndex]--;
                used--;
            }
        }
        for (var index = 0; index < list.Count; index++)
        {
            if (list[index].Width != widths[index])
            {
                list[index].Width = widths[index];
            }
        }
    }

    private void CreateNewFromChrome(TerminalShell shell)
    {
        if (shuttingDown || IsDisposed || Disposing)
        {
            return;
        }
        var reason = manager.CreationBlockedReason();
        if (reason is not null)
        {
            MessageBox.Show(
                this,
                reason,
                "Remote terminal",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }
        manager.CreateNewSession(shell);
    }

    private void ShowSessionMenu()
    {
        if (shuttingDown || IsDisposed || Disposing)
        {
            return;
        }
        tabMenu.Items.Clear();
        var documents = manager.Documents;
        if (documents.Count > 0)
        {
            foreach (var document in documents)
            {
                var item = new ToolStripMenuItem(
                    (document.Id == activeId ? "●  " : "    ") + document.Name)
                {
                    ToolTipText = $"{document.ShellDisplay} · {document.StateDisplay}",
                };
                item.Click += (_, _) => OpenDocument(document);
                tabMenu.Items.Add(item);
            }
            tabMenu.Items.Add(new ToolStripSeparator());
        }
        var newPowerShell = new ToolStripMenuItem("New Windows PowerShell session")
        {
            Enabled = manager.IsAvailable,
        };
        newPowerShell.Click += (_, _) => CreateNewFromChrome(TerminalShell.PowerShell);
        tabMenu.Items.Add(newPowerShell);
        var newCommandPrompt = new ToolStripMenuItem("New Command Prompt session")
        {
            Enabled = manager.IsAvailable,
        };
        newCommandPrompt.Click += (_, _) => CreateNewFromChrome(TerminalShell.CommandPrompt);
        tabMenu.Items.Add(newCommandPrompt);
        tabMenu.Show(dropdownButton, new Point(0, dropdownButton.Height + 2));
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        plusButton.Enabled = manager.IsAvailable;
        if (activeId is { } id)
        {
            foreach (var document in manager.Documents)
            {
                if (document.Id == id)
                {
                    FocusDocument(document);
                    break;
                }
            }
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDarkTitleBar();
    }

    private void ApplyDarkTitleBar()
    {
        if (!IsHandleCreated)
        {
            return;
        }
        try
        {
            var enabled = 1;
            if (DwmSetWindowAttribute(Handle, DwmUseImmersiveDarkMode, ref enabled, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(
                    Handle,
                    DwmUseImmersiveDarkModeBefore20H1,
                    ref enabled,
                    sizeof(int));
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int attribute,
        ref int value,
        int size);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            shuttingDown = true;
            toolTip.Dispose();
            tabMenu.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class TerminalPane : UserControl
{
    private const int MaximumScrollbackChars = 200_000;
    private const int TrimScrollbackChars = 150_000;
    private const int MaximumHistoryEntries = 100;
    private readonly TerminalSessionDocument document;
    private readonly Func<TerminalSessionDocument, string, byte[], bool> sendCommand;
    private readonly RichTextBox output;
    private readonly Panel inputHost;
    private readonly Label promptLabel;
    private readonly TextBox input;
    private readonly ContextMenuStrip outputMenu;
    private readonly List<string> history = [];
    private int historyIndex;
    private string pendingDraft = string.Empty;
    private bool skipLeadingLf;

    public TerminalPane(
        TerminalSessionDocument document,
        Func<TerminalSessionDocument, string, byte[], bool> sendCommand)
    {
        this.document = document;
        this.sendCommand = sendCommand;
        BackColor = TerminalTheme.Background;
        Font = new Font("Consolas", 10.5f);

        output = new RichTextBox
        {
            BackColor = TerminalTheme.Background,
            BorderStyle = BorderStyle.None,
            DetectUrls = false,
            Dock = DockStyle.Fill,
            Font = new Font("Consolas", 10.5f),
            ForeColor = TerminalTheme.Text,
            HideSelection = false,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = RichTextBoxScrollBars.Both,
            ShortcutsEnabled = true,
            TabStop = false,
            WordWrap = false,
        };
        outputMenu = TerminalDarkMenu.Create();
        var copyItem = new ToolStripMenuItem("Copy")
        {
            ShortcutKeyDisplayString = "Ctrl+C",
        };
        copyItem.Click += (_, _) => output.Copy();
        outputMenu.Items.Add(copyItem);
        var selectAllItem = new ToolStripMenuItem("Select all");
        selectAllItem.Click += (_, _) => output.SelectAll();
        outputMenu.Items.Add(selectAllItem);
        var clearItem = new ToolStripMenuItem("Clear");
        clearItem.Click += (_, _) => ClearOutput();
        outputMenu.Items.Add(clearItem);
        outputMenu.Opening += (_, _) =>
        {
            copyItem.Enabled = output.SelectionLength > 0;
            selectAllItem.Enabled = output.TextLength > 0;
            clearItem.Enabled = output.TextLength > 0;
        };
        output.ContextMenuStrip = outputMenu;
        output.Margin = Padding.Empty;

        inputHost = new Panel
        {
            BackColor = TerminalTheme.InputBackground,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
        };
        inputHost.Paint += (_, eventArgs) =>
        {
            using var pen = new Pen(TerminalTheme.Border);
            eventArgs.Graphics.DrawLine(pen, 0, 0, inputHost.Width, 0);
        };
        promptLabel = new Label
        {
            AutoSize = true,
            BackColor = TerminalTheme.InputBackground,
            Font = new Font("Consolas", 10.5f, FontStyle.Bold),
            ForeColor = TerminalTheme.Prompt,
            Text = document.Prompt + " ",
        };
        inputHost.Controls.Add(promptLabel);
        input = new TextBox
        {
            BackColor = TerminalTheme.InputBackground,
            BorderStyle = BorderStyle.None,
            Font = new Font("Consolas", 10.5f),
            ForeColor = TerminalTheme.Text,
            MaxLength = 2000,
        };
        input.KeyDown += HandleInputKeyDown;
        inputHost.Controls.Add(input);
        inputHost.Resize += (_, _) => LayoutInput();
        inputHost.HandleCreated += (_, _) => LayoutInput();
        var layout = new TableLayoutPanel
        {
            BackColor = TerminalTheme.Background,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            RowCount = 2,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        var outputHost = new Panel
        {
            BackColor = TerminalTheme.Background,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = new Padding(12, 8, 6, 4),
        };
        outputHost.Controls.Add(output);
        layout.Controls.Add(outputHost, 0, 0);
        layout.Controls.Add(inputHost, 0, 1);
        Controls.Add(layout);
        RefreshState();
        LayoutInput();
    }

    public void RefreshState()
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        var live = document.State == TerminalDocumentState.Running;
        input.ReadOnly = !live;
        promptLabel.ForeColor = live ? TerminalTheme.Prompt : TerminalTheme.Dim;
        input.PlaceholderText = document.State switch
        {
            TerminalDocumentState.Starting => "Starting...",
            TerminalDocumentState.Running => string.Empty,
            TerminalDocumentState.Disconnected => "Disconnected",
            TerminalDocumentState.Error => "Session ended",
            TerminalDocumentState.Exited or TerminalDocumentState.Closed => "Session ended",
            _ => string.Empty,
        };
        if (!live && input.Focused)
        {
            output.Focus();
        }
    }

    public void FocusInputOrOutput()
    {
        if (IsDisposed || Disposing || !IsHandleCreated)
        {
            return;
        }
        if (document.State == TerminalDocumentState.Running && !input.ReadOnly)
        {
            input.Focus();
            input.SelectionStart = input.TextLength;
            input.SelectionLength = 0;
        }
        else
        {
            output.Focus();
        }
    }

    public void AppendCommand(string line)
    {
        if (document.Shell == TerminalShell.CommandPrompt)
        {
            // Command Prompt prints its own native prompt (for example
            // "C:\Users\Name>") without a trailing newline, so the echoed
            // command continues directly after it like an interactive console.
            AppendSegment(line + "\r\n", TerminalTheme.Text);
        }
        else
        {
            // Windows PowerShell in redirected mode does not print a prompt.
            AppendSegment(document.Prompt + " ", TerminalTheme.Prompt);
            AppendSegment(line + "\r\n", TerminalTheme.Text);
        }
        TrimScrollback();
        ScrollToEnd();
    }

    public void AppendOutput(string text, bool isError)
    {
        if (string.IsNullOrEmpty(text) || IsDisposed || Disposing)
        {
            return;
        }
        var normalized = NormalizeNewlines(text);
        if (normalized.Length == 0)
        {
            return;
        }
        AppendSegment(normalized, isError ? TerminalTheme.Error : TerminalTheme.Text);
        TrimScrollback();
        ScrollToEnd();
    }

    public void AppendSystem(string message)
    {
        if (string.IsNullOrEmpty(message) || IsDisposed || Disposing)
        {
            return;
        }
        var needsBreak = false;
        if (output.TextLength > 0)
        {
            var current = output.Text;
            var last = current[^1];
            needsBreak = last != '\n' && last != '\r';
        }
        if (needsBreak)
        {
            AppendSegment("\r\n", TerminalTheme.Muted);
        }
        AppendSegment(message + "\r\n", TerminalTheme.Muted);
        TrimScrollback();
        ScrollToEnd();
    }

    private void SendCurrentLine()
    {
        if (input.ReadOnly)
        {
            return;
        }
        var line = input.Text;
        var bytes = Encoding.UTF8.GetBytes(line + "\r\n");
        if (bytes.Length > TerminalProtocol.MaximumInputBytes)
        {
            AppendSystem("The command is too long to send.");
            return;
        }
        if (!sendCommand(document, line, bytes))
        {
            return;
        }
        RememberHistory(line);
        input.Clear();
        historyIndex = history.Count;
        pendingDraft = string.Empty;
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
        if (history.Count == 0 || input.ReadOnly)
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

    private void LayoutInput()
    {
        if (inputHost.IsDisposed || inputHost.Disposing)
        {
            return;
        }
        var promptY = Math.Max(2, (inputHost.ClientSize.Height - promptLabel.Height) / 2 - 1);
        promptLabel.Location = new Point(14, promptY);
        var inputY = Math.Max(2, (inputHost.ClientSize.Height - input.Height) / 2 - 1);
        input.Location = new Point(promptLabel.Right + 6, inputY);
        input.Width = Math.Max(40, inputHost.ClientSize.Width - input.Left - 14);
    }

    private void AppendSegment(string text, Color color)
    {
        if (string.IsNullOrEmpty(text) || IsDisposed || Disposing)
        {
            return;
        }
        var readOnly = output.ReadOnly;
        if (readOnly)
        {
            output.ReadOnly = false;
        }
        try
        {
            output.SelectionStart = output.TextLength;
            output.SelectionLength = 0;
            output.SelectionColor = color;
            output.AppendText(text);
        }
        finally
        {
            if (readOnly)
            {
                output.ReadOnly = true;
            }
        }
    }

    private void TrimScrollback()
    {
        var length = output.TextLength;
        if (length <= MaximumScrollbackChars)
        {
            return;
        }
        var remove = length - TrimScrollbackChars;
        if (remove <= 0)
        {
            return;
        }
        var current = output.Text;
        if (remove < current.Length && char.IsLowSurrogate(current[remove]))
        {
            remove++;
        }
        if (remove <= 0 || remove >= current.Length)
        {
            output.Clear();
            skipLeadingLf = false;
            return;
        }
        var readOnly = output.ReadOnly;
        if (readOnly)
        {
            output.ReadOnly = false;
        }
        try
        {
            output.Select(0, remove);
            output.SelectedText = string.Empty;
        }
        finally
        {
            if (readOnly)
            {
                output.ReadOnly = true;
            }
        }
    }

    private void ScrollToEnd()
    {
        if (output.IsDisposed || output.Disposing)
        {
            return;
        }
        output.SelectionStart = output.TextLength;
        output.SelectionLength = 0;
        output.ScrollToCaret();
    }

    private void ClearOutput()
    {
        output.Clear();
        skipLeadingLf = false;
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

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            outputMenu.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class TerminalTab : Control
{
    private readonly TerminalSessionDocument document;
    private bool hover;
    private bool closeHover;

    public TerminalTab(TerminalSessionDocument document)
    {
        this.document = document;
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint,
            true);
        BackColor = TerminalTheme.TabStrip;
        Cursor = Cursors.Hand;
        Font = AppTheme.Font(9f);
        Height = 42;
        Margin = new Padding(0, 0, 2, 0);
        Width = DesiredWidth;
        AccessibleName = document.Name;
        TabStop = false;
    }

    public event Action? SelectRequested;

    public event Action? CloseRequested;

    public bool Active { get; set; }

    public int DesiredWidth
    {
        get
        {
            var textWidth = TextRenderer.MeasureText(document.Name, Font).Width;
            return Math.Clamp(textWidth + 58, 108, 190);
        }
    }

    public void RefreshFromDocument()
    {
        AccessibleName = document.Name;
        Invalidate();
    }

    private Rectangle CloseBounds => new(Width - 29, (Height - 22) / 2, 22, 22);

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var background = Active
            ? TerminalTheme.Background
            : hover
                ? TerminalTheme.Hover
                : TerminalTheme.TabStrip;
        graphics.Clear(background);
        if (Active)
        {
            using var accent = new SolidBrush(TerminalTheme.Accent);
            graphics.FillRectangle(accent, 0, 0, Width, 2);
        }

        var closeBounds = CloseBounds;
        var textRect = new Rectangle(12, 0, Math.Max(0, closeBounds.Left - 14), Height);
        TextRenderer.DrawText(
            graphics,
            document.Name,
            Font,
            textRect,
            Active ? TerminalTheme.Text : TerminalTheme.Muted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        if (closeHover)
        {
            using var path = AppTheme.RoundedRect(closeBounds, 5);
            using var fill = new SolidBrush(TerminalTheme.CloseHover);
            graphics.FillPath(fill, path);
        }
        var closeColor = closeHover
            ? TerminalTheme.CloseHoverGlyph
            : Active
                ? TerminalTheme.Text
                : TerminalTheme.Dim;
        using var pen = new Pen(closeColor, 1.4f);
        var centerX = closeBounds.Left + closeBounds.Width / 2f;
        var centerY = closeBounds.Top + closeBounds.Height / 2f;
        const float arm = 4f;
        graphics.DrawLine(pen, centerX - arm, centerY - arm, centerX + arm, centerY + arm);
        graphics.DrawLine(pen, centerX - arm, centerY + arm, centerX + arm, centerY - arm);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        hover = false;
        closeHover = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var overClose = CloseBounds.Contains(e.Location);
        if (overClose != closeHover)
        {
            closeHover = overClose;
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            if (CloseBounds.Contains(e.Location))
            {
                CloseRequested?.Invoke();
            }
            else
            {
                SelectRequested?.Invoke();
            }
        }
        else if (e.Button == MouseButtons.Middle)
        {
            CloseRequested?.Invoke();
        }
        base.OnMouseDown(e);
    }
}

internal sealed class DarkIconButton : Control
{
    private bool hover;
    private bool pressing;

    public DarkIconButton()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint,
            true);
        BackColor = TerminalTheme.TabStrip;
        Cursor = Cursors.Hand;
        TabStop = false;
    }

    public string Glyph { get; set; } = string.Empty;

    public float GlyphSize { get; set; } = 10f;

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Parent?.BackColor ?? TerminalTheme.TabStrip);
        if ((hover || pressing) && Enabled)
        {
            var bounds = new RectangleF(0, 0, Width - 1, Height - 1);
            using var path = AppTheme.RoundedRect(bounds, 6);
            using var fill = new SolidBrush(
                pressing ? Color.FromArgb(51, 65, 85) : TerminalTheme.Hover);
            graphics.FillPath(fill, path);
        }
        using var iconFont = AppTheme.IconFont(GlyphSize);
        TextRenderer.DrawText(
            graphics,
            Glyph,
            iconFont,
            new Rectangle(0, 0, Width, Height),
            Enabled ? TerminalTheme.Text : Color.FromArgb(71, 85, 105),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        hover = false;
        pressing = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        pressing = true;
        Invalidate();
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        pressing = false;
        Invalidate();
        base.OnMouseUp(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Invalidate();
        base.OnEnabledChanged(e);
    }
}

internal static class TerminalDarkMenu
{
    public static ContextMenuStrip Create() =>
        new()
        {
            BackColor = TerminalTheme.TabStrip,
            ForeColor = TerminalTheme.Text,
            Font = AppTheme.Font(9.5f),
            Renderer = new ToolStripProfessionalRenderer(new TerminalDarkMenuColorTable())
            {
                RoundedEdges = false,
            },
            ShowImageMargin = false,
            Padding = new Padding(2),
        };

    private sealed class TerminalDarkMenuColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => TerminalTheme.TabStrip;

        public override Color ImageMarginGradientBegin => TerminalTheme.TabStrip;

        public override Color ImageMarginGradientMiddle => TerminalTheme.TabStrip;

        public override Color ImageMarginGradientEnd => TerminalTheme.TabStrip;

        public override Color MenuBorder => Color.FromArgb(51, 65, 85);

        public override Color MenuItemBorder => Color.FromArgb(51, 65, 85);

        public override Color MenuItemSelected => TerminalTheme.Hover;

        public override Color MenuItemSelectedGradientBegin => TerminalTheme.Hover;

        public override Color MenuItemSelectedGradientEnd => TerminalTheme.Hover;

        public override Color MenuItemPressedGradientBegin => TerminalTheme.Hover;

        public override Color MenuItemPressedGradientEnd => TerminalTheme.Hover;

        public override Color SeparatorDark => Color.FromArgb(51, 65, 85);

        public override Color SeparatorLight => Color.FromArgb(51, 65, 85);
    }
}
