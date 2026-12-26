using System.Diagnostics;
using System.Globalization;
using System.Net.WebSockets;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class FileTransferForm : Form
{
    private const int TransferSectionHeight = 246;
    private static readonly Color FolderIconColor = Color.FromArgb(217, 119, 6);
    private static readonly Color FileIconColor = Color.FromArgb(100, 116, 139);
    private static readonly Color DriveIconColor = Color.FromArgb(37, 99, 235);
    private readonly FileTransferSession session;
    private readonly PaneControls localPane;
    private readonly PaneControls remotePane;
    private readonly FlatButton sendToRemote;
    private readonly FlatButton sendToLocal;
    private readonly FlatButton pauseAllButton;
    private readonly FlatButton startAllButton;
    private readonly FlatButton cancelAllButton;
    private readonly FlatButton clearFinishedButton;
    private readonly Label windowStatus;
    private readonly Label transferCount;
    private readonly ListView transferList;
    private readonly ImageList rowHeight;
    private readonly Bitmap rowSpacer;
    private readonly CancellationTokenSource lifetime = new();
    private readonly HashSet<Guid> finishedSeen = [];
    private readonly int uiThreadId = Environment.CurrentManagedThreadId;
    private readonly object pendingUiGate = new();
    private readonly Queue<Action> pendingUiActions = new();
    private string localPath = FileListing.RootPath;
    private string remotePath = FileListing.RootPath;
    private int localLoadVersion;
    private int remoteLoadVersion;
    private readonly bool closeEndsSession;
    private readonly bool autoAcceptOffers;
    private bool channelOpen = true;
    private bool allowClose;
    private bool closing;
    private bool initialLoaded;

    public FileTransferForm(
        SessionDataChannel channel,
        string peerLabel,
        Func<long>? budgetBytesPerSecond = null,
        bool closeEndsSession = false,
        bool autoAcceptOffers = false)
    {
        this.closeEndsSession = closeEndsSession;
        this.autoAcceptOffers = autoAcceptOffers;
        session = new FileTransferSession(channel, budgetBytesPerSecond);
        Text = "NexaDesk - File Transfer";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(948, 640);
        MinimumSize = new Size(830, 560);
        BackColor = AppTheme.Surface;
        Font = AppTheme.Font(9.5f);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
        ShowInTaskbar = true;
        KeyPreview = true;

        rowHeight = new ImageList
        {
            ColorDepth = ColorDepth.Depth32Bit,
            ImageSize = new Size(1, 26),
            TransparentColor = Color.Transparent,
        };
        rowSpacer = new Bitmap(1, 26);
        rowHeight.Images.Add(rowSpacer);

        var root = new TableLayoutPanel
        {
            BackColor = AppTheme.Surface,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Padding = Padding.Empty,
            RowCount = 3,
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, TransferSectionHeight));
        Controls.Add(root);

        var header = new Panel
        {
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
        };
        header.Paint += (_, eventArgs) =>
        {
            using var pen = new Pen(AppTheme.Border);
            eventArgs.Graphics.DrawLine(
                pen,
                0,
                header.Height - 1,
                header.Width,
                header.Height - 1);
        };
        root.Controls.Add(header, 0, 0);

        var title = AppTheme.Label("File Transfer", 13.5f, AppTheme.Text, FontStyle.Bold);
        title.Location = new Point(20, 13);
        header.Controls.Add(title);
        var subtitle = AppTheme.Label(
            "Browse the Local and Remote devices, then send files in either direction.",
            9f,
            AppTheme.Muted);
        subtitle.Location = new Point(20, 38);
        header.Controls.Add(subtitle);

        var content = new TableLayoutPanel
        {
            BackColor = AppTheme.Surface,
            ColumnCount = 3,
            Dock = DockStyle.Fill,
            Padding = new Padding(18, 10, 18, 10),
            RowCount = 1,
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 118));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        root.Controls.Add(content, 0, 1);

        localPane = CreatePane("Local", Environment.MachineName, isLocal: true);
        remotePane = CreatePane("Remote", peerLabel, isLocal: false);
        content.Controls.Add(localPane.Host, 0, 0);
        content.Controls.Add(remotePane.Host, 2, 0);

        var bridge = new TableLayoutPanel
        {
            BackColor = AppTheme.Surface,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Padding = new Padding(10, 0, 10, 0),
            RowCount = 4,
        };
        bridge.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        bridge.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        bridge.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        bridge.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        content.Controls.Add(bridge, 1, 0);
        sendToRemote = new FlatButton
        {
            Anchor = AnchorStyles.None,
            CornerRadius = 8,
            Font = AppTheme.Font(9f, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, 10),
            Size = new Size(98, 34),
            Style = FlatButtonStyle.Primary,
            Text = "Send \u2192",
        };
        sendToRemote.Click += (_, _) => SendSelectedToRemote();
        sendToLocal = new FlatButton
        {
            Anchor = AnchorStyles.None,
            CornerRadius = 8,
            Font = AppTheme.Font(9f, FontStyle.Bold),
            Margin = Padding.Empty,
            Size = new Size(98, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "\u2190 Send",
        };
        sendToLocal.Click += (_, _) => SendSelectedToLocal();
        bridge.Controls.Add(sendToRemote, 0, 1);
        bridge.Controls.Add(sendToLocal, 0, 2);

        var transferSection = new Panel
        {
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
            Padding = new Padding(18, 0, 18, 10),
        };
        root.Controls.Add(transferSection, 0, 2);

        var transferGrid = new TableLayoutPanel
        {
            BackColor = AppTheme.Surface,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            RowCount = 3,
        };
        transferGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        transferGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        transferGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        transferSection.Controls.Add(transferGrid);

        var transferHeader = new Panel
        {
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
        };
        transferHeader.Paint += (_, eventArgs) =>
        {
            using var pen = new Pen(AppTheme.Border);
            eventArgs.Graphics.DrawLine(pen, 0, 0, transferHeader.Width, 0);
        };
        transferGrid.Controls.Add(transferHeader, 0, 0);

        var transfersTitle = AppTheme.Label("Transfers", 11f, AppTheme.Text, FontStyle.Bold);
        transfersTitle.Location = new Point(0, 11);
        transferHeader.Controls.Add(transfersTitle);
        transferCount = AppTheme.Label("No transfers yet", 8.6f, AppTheme.Muted);
        transferCount.Location = new Point(76, 14);
        transferHeader.Controls.Add(transferCount);

        var transferActions = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Right,
            FlowDirection = FlowDirection.RightToLeft,
            Margin = Padding.Empty,
            Padding = new Padding(0, 5, 0, 0),
            WrapContents = false,
        };
        transferHeader.Controls.Add(transferActions);
        clearFinishedButton = TransferActionButton("Clear finished", 106);
        clearFinishedButton.Click += (_, _) => session.ClearFinished();
        cancelAllButton = TransferActionButton("Cancel all", 88);
        cancelAllButton.Click += (_, _) => session.CancelAll();
        startAllButton = TransferActionButton("Start all", 80);
        startAllButton.Click += (_, _) => session.ResumeAll();
        pauseAllButton = TransferActionButton("Pause all", 84);
        pauseAllButton.Click += (_, _) => session.PauseAll();
        transferActions.Controls.Add(clearFinishedButton);
        transferActions.Controls.Add(cancelAllButton);
        transferActions.Controls.Add(startAllButton);
        transferActions.Controls.Add(pauseAllButton);

        transferList = new ListView
        {
            BackColor = AppTheme.Surface,
            BorderStyle = BorderStyle.FixedSingle,
            Dock = DockStyle.Fill,
            Font = AppTheme.Font(9f),
            ForeColor = AppTheme.Text,
            FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            HideSelection = false,
            MultiSelect = false,
            ShowItemToolTips = true,
            SmallImageList = rowHeight,
            UseCompatibleStateImageBehavior = false,
            View = View.Details,
        };
        transferList.Columns.Add("Name", 185);
        transferList.Columns.Add("Status", 150);
        transferList.Columns.Add("Size", 70, HorizontalAlignment.Right);
        transferList.Columns.Add("Send path", 205);
        transferList.Columns.Add("Receive path", 205);
        transferList.Columns.Add("Action", 65);
        transferList.Resize += (_, _) => LayoutTransferColumns();
        transferList.MouseClick += HandleTransferMouseClick;
        transferList.DoubleClick += (_, _) => OpenSelectedReceivedFile();
        transferGrid.Controls.Add(transferList, 0, 1);

        windowStatus = new Label
        {
            AutoEllipsis = true,
            AutoSize = false,
            Dock = DockStyle.Fill,
            Font = AppTheme.Font(8.6f),
            ForeColor = AppTheme.Muted,
            Padding = new Padding(0, 0, 0, 0),
            Text = "Ready.",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        transferGrid.Controls.Add(windowStatus, 0, 2);

        WireEvents();
        session.Changed += HandleSessionChanged;
        session.OfferReceived += HandleOffer;
        session.StatusMessage += HandleStatusMessage;
        session.ChannelClosed += HandleChannelClosed;
        FormClosing += HandleFormClosing;
        Shown += (_, _) =>
        {
            if (initialLoaded || closing)
            {
                return;
            }

            initialLoaded = true;
            _ = LoadLocalAsync(localPath, announce: false);
            _ = LoadRemoteAsync(remotePath, announce: false);
            LayoutFileColumns(localPane.List);
            LayoutFileColumns(remotePane.List);
            LayoutTransferColumns();
            UpdateSendButtons();
        };
        RefreshTransferList();
        UpdateNavigationButtons();
        _ = Handle;
    }

    public FileTransferSession Session => session;

    public void ShowWindow() => PostToUi(ShowWindowCore);

    private void ShowWindowCore()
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
    }

    public void Shutdown()
    {
        allowClose = true;
        PostToUi(() =>
        {
            if (!IsDisposed)
            {
                Close();
            }
        });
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
            lock (pendingUiGate)
            {
                if (!IsHandleCreated)
                {
                    if (!closing)
                    {
                        pendingUiActions.Enqueue(action);
                    }
                    return true;
                }
            }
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

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        while (true)
        {
            Action[] actions;
            lock (pendingUiGate)
            {
                if (pendingUiActions.Count == 0)
                {
                    break;
                }

                actions = pendingUiActions.ToArray();
                pendingUiActions.Clear();
            }

            foreach (var action in actions)
            {
                if (IsDisposed || Disposing || closing)
                {
                    return;
                }

                action();
            }
        }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible || !initialLoaded || closing || IsDisposed || Disposing)
        {
            return;
        }

        _ = LoadLocalAsync(localPath, announce: false);
        _ = LoadRemoteAsync(remotePath, announce: false);
        RefreshTransferList();
    }

    private static FlatButton TransferActionButton(string text, int width) => new()
    {
        CornerRadius = 7,
        Font = AppTheme.Font(8.8f),
        Margin = new Padding(6, 0, 0, 0),
        Size = new Size(width, 30),
        Style = FlatButtonStyle.Ghost,
        Text = text,
    };

    private PaneControls CreatePane(string titleText, string deviceName, bool isLocal)
    {
        var host = new OutlinedPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(1),
        };
        var grid = new TableLayoutPanel
        {
            BackColor = AppTheme.Surface,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Padding = Padding.Empty,
            RowCount = 4,
        };
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        host.Controls.Add(grid);

        var header = new Panel
        {
            BackColor = AppTheme.SurfaceAlt,
            Dock = DockStyle.Fill,
        };
        header.Paint += (_, eventArgs) =>
        {
            using var pen = new Pen(AppTheme.Border);
            eventArgs.Graphics.DrawLine(
                pen,
                0,
                header.Height - 1,
                header.Width,
                header.Height - 1);
        };
        grid.Controls.Add(header, 0, 0);

        var title = new Label
        {
            AutoSize = true,
            BackColor = Color.Transparent,
            Font = AppTheme.Font(9.5f, FontStyle.Bold),
            ForeColor = AppTheme.Text,
            Location = new Point(9, 9),
            Text = titleText,
        };
        header.Controls.Add(title);
        var device = new Label
        {
            AutoEllipsis = true,
            AutoSize = false,
            BackColor = Color.Transparent,
            Dock = DockStyle.Right,
            Font = AppTheme.Font(8.6f),
            ForeColor = AppTheme.Muted,
            Padding = new Padding(0, 0, 9, 0),
            Text = deviceName,
            TextAlign = ContentAlignment.MiddleRight,
            Width = 210,
        };
        header.Controls.Add(device);

        var toolbar = new Panel
        {
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
        };
        grid.Controls.Add(toolbar, 0, 1);

        var up = new FlatButton
        {
            CornerRadius = 6,
            Glyph = "\uE74A",
            GlyphSize = 9.5f,
            Location = new Point(4, 5),
            ShowFocusRing = false,
            Size = new Size(28, 28),
            Style = FlatButtonStyle.Ghost,
            TabStop = false,
            Text = string.Empty,
        };
        var refresh = new FlatButton
        {
            CornerRadius = 6,
            Glyph = "\uE72C",
            GlyphSize = 9.5f,
            Location = new Point(34, 5),
            ShowFocusRing = false,
            Size = new Size(28, 28),
            Style = FlatButtonStyle.Ghost,
            TabStop = false,
            Text = string.Empty,
        };
        var newFolder = new FlatButton
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            CornerRadius = 6,
            Glyph = "\uE8F4",
            GlyphSize = 9.5f,
            Location = new Point(340, 5),
            ShowFocusRing = false,
            Size = new Size(28, 28),
            Style = FlatButtonStyle.Ghost,
            TabStop = false,
            Text = string.Empty,
        };
        var path = new ComboBox
        {
            Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right,
            DropDownStyle = ComboBoxStyle.DropDown,
            FlatStyle = FlatStyle.Flat,
            Font = AppTheme.Font(9f),
            IntegralHeight = false,
            Location = new Point(66, 7),
            Text = "This PC",
            Width = 280,
        };
        toolbar.Controls.Add(up);
        toolbar.Controls.Add(refresh);
        toolbar.Controls.Add(path);
        toolbar.Controls.Add(newFolder);
        toolbar.Resize += (_, _) =>
        {
            path.Width = Math.Max(60, toolbar.ClientSize.Width - 66 - 38);
            newFolder.Location = new Point(
                Math.Max(66, toolbar.ClientSize.Width - 34),
                newFolder.Top);
        };

        var list = new FileListView
        {
            BackColor = AppTheme.Surface,
            BorderStyle = BorderStyle.None,
            Dock = DockStyle.Fill,
            Font = AppTheme.Font(9.3f),
            ForeColor = AppTheme.Text,
            FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            HideSelection = false,
            MultiSelect = true,
            OwnerDraw = true,
            ShowItemToolTips = true,
            SmallImageList = rowHeight,
            UseCompatibleStateImageBehavior = false,
            View = View.Details,
        };
        list.Columns.Add("Name", 150);
        list.Columns.Add("Date modified", 95);
        list.Columns.Add("Type", 70);
        list.Columns.Add("Size", 55, HorizontalAlignment.Right);
        list.DrawColumnHeader += (_, eventArgs) => eventArgs.DrawDefault = true;
        list.DrawItem += DrawFileRow;
        list.DrawSubItem += DrawFileCell;
        list.Resize += (_, _) => LayoutFileColumns(list);
        list.HandleCreated += (_, _) => LayoutFileColumns(list);
        list.DoubleClick += (_, _) => OpenSelectedFolder(list, isLocal);
        list.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Enter)
            {
                eventArgs.SuppressKeyPress = true;
                OpenSelectedFolder(list, isLocal);
            }
        };
        grid.Controls.Add(list, 0, 2);

        var footer = new Panel
        {
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
        };
        grid.Controls.Add(footer, 0, 3);
        var status = new Label
        {
            AutoEllipsis = true,
            AutoSize = false,
            BackColor = Color.Transparent,
            Dock = DockStyle.Fill,
            Font = AppTheme.Font(8.6f),
            ForeColor = AppTheme.Muted,
            Padding = new Padding(8, 0, 8, 0),
            Text = "Loading…",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        footer.Controls.Add(status);

        return new PaneControls(host, list, path, status, up, refresh, newFolder);
    }

    private void WireEvents()
    {
        localPane.Up.Click += (_, _) =>
        {
            var parent = FileListing.Parent(localPath);
            if (parent is not null)
            {
                _ = LoadLocalAsync(parent);
            }
        };
        localPane.Refresh.Click += (_, _) => _ = LoadLocalAsync(localPath, announce: false);
        localPane.NewFolder.Click += (_, _) => _ = CreateFolderAsync(isLocal: true);
        localPane.Path.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode != Keys.Enter)
            {
                return;
            }

            eventArgs.SuppressKeyPress = true;
            _ = LoadLocalAsync(localPane.Path.Text);
        };
        localPane.Path.SelectionChangeCommitted += (_, _) =>
        {
            if (localPane.Path.SelectedItem is string path)
            {
                _ = LoadLocalAsync(path);
            }
        };

        remotePane.Up.Click += (_, _) =>
        {
            var parent = FileListing.Parent(remotePath);
            if (parent is not null)
            {
                _ = LoadRemoteAsync(parent);
            }
        };
        remotePane.Refresh.Click += (_, _) => _ = LoadRemoteAsync(remotePath, announce: false);
        remotePane.NewFolder.Click += (_, _) => _ = CreateFolderAsync(isLocal: false);
        remotePane.Path.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode != Keys.Enter)
            {
                return;
            }

            eventArgs.SuppressKeyPress = true;
            _ = LoadRemoteAsync(remotePane.Path.Text);
        };
        remotePane.Path.SelectionChangeCommitted += (_, _) =>
        {
            if (remotePane.Path.SelectedItem is string path)
            {
                _ = LoadRemoteAsync(path);
            }
        };
    }

    private async Task LoadLocalAsync(string path, bool announce = true)
    {
        if (closing)
        {
            return;
        }

        string normalized;
        try
        {
            normalized = FileListing.Normalize(path);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetPaneMessage(localPane, ex.Message, isError: true);
            return;
        }

        var version = Interlocked.Increment(ref localLoadVersion);
        if (announce)
        {
            SetPaneMessage(localPane, "Loading…", isError: false);
        }

        try
        {
            var entries = await Task.Run(
                () => FileListing.List(normalized),
                lifetime.Token);
            if (closing || version != localLoadVersion)
            {
                return;
            }

            localPath = normalized;
            PopulatePane(localPane, entries);
            PopulatePathChoices(localPane, normalized, includeDrives: true);
            UpdateNavigationButtons();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!closing && version == localLoadVersion)
            {
                SetPaneMessage(localPane, ex.Message, isError: true);
                localPane.Path.Text = FileListing.DisplayPath(localPath);
            }
        }
        finally
        {
            UpdateSendButtons();
        }
    }

    private async Task LoadRemoteAsync(string path, bool announce = true)
    {
        if (closing)
        {
            return;
        }

        string normalized;
        try
        {
            normalized = FileListing.Normalize(path);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetPaneMessage(remotePane, ex.Message, isError: true);
            return;
        }

        if (!channelOpen)
        {
            SetPaneMessage(remotePane, "The remote device is disconnected.", isError: true);
            remotePane.Path.Text = FileListing.DisplayPath(remotePath);
            UpdateSendButtons();
            return;
        }

        var version = Interlocked.Increment(ref remoteLoadVersion);
        if (announce)
        {
            SetPaneMessage(remotePane, "Loading…", isError: false);
        }

        try
        {
            var entries = await session.ListRemoteAsync(normalized, lifetime.Token);
            if (closing || version != remoteLoadVersion)
            {
                return;
            }

            remotePath = normalized;
            PopulatePane(remotePane, entries);
            PopulatePathChoices(remotePane, normalized, includeDrives: false);
            UpdateNavigationButtons();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!closing && version == remoteLoadVersion)
            {
                SetPaneMessage(remotePane, ex.Message, isError: true);
                remotePane.Path.Text = FileListing.DisplayPath(remotePath);
            }
        }
        finally
        {
            UpdateSendButtons();
        }
    }

    private static void PopulatePane(PaneControls pane, IReadOnlyList<FileEntry> entries)
    {
        var selected = pane.List.SelectedItems
            .Cast<ListViewItem>()
            .Select(item => (item.Tag as FileEntry)?.FullPath)
            .Where(path => path is not null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        pane.List.BeginUpdate();
        try
        {
            pane.List.Items.Clear();
            foreach (var entry in entries)
            {
                var item = new ListViewItem(entry.Name)
                {
                    Tag = entry,
                    ToolTipText = entry.FullPath,
                };
                item.SubItems.Add(entry.Modified == DateTime.MinValue
                    ? "\u2014"
                    : entry.Modified.ToString("M/d/yyyy", CultureInfo.InvariantCulture));
                item.SubItems.Add(entry.Type);
                item.SubItems.Add(entry.IsDirectory ? "\u2014" : FormatSize(entry.Size));
                pane.List.Items.Add(item);
                if (selected.Contains(entry.FullPath))
                {
                    item.Selected = true;
                }
            }
        }
        finally
        {
            pane.List.EndUpdate();
        }

        SetPaneMessage(
            pane,
            entries.Count == 0
                ? "This folder is empty."
                : $"{entries.Count} item{(entries.Count == 1 ? string.Empty : "s")}",
            isError: false);
        LayoutFileColumns(pane.List);
    }

    private static void PopulatePathChoices(
        PaneControls pane,
        string current,
        bool includeDrives)
    {
        pane.Path.BeginUpdate();
        try
        {
            pane.Path.Items.Clear();
            pane.Path.Items.Add("This PC");
            if (includeDrives)
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (drive.IsReady)
                        {
                            pane.Path.Items.Add(drive.RootDirectory.FullName);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }
                }
            }

            var display = FileListing.DisplayPath(current);
            if (!FileListing.IsRoot(current) && !pane.Path.Items.Contains(display))
            {
                pane.Path.Items.Insert(0, display);
            }

            pane.Path.Text = display;
        }
        finally
        {
            pane.Path.EndUpdate();
        }
    }

    private static void SetPaneMessage(PaneControls pane, string message, bool isError)
    {
        pane.Status.ForeColor = isError ? AppTheme.Danger : AppTheme.Muted;
        pane.Status.Text = message;
    }

    private static void LayoutFileColumns(ListView list)
    {
        if (list.Columns.Count < 4)
        {
            return;
        }

        var width = Math.Max(240, list.ClientSize.Width - 12);
        var name = (int)(width * 0.36);
        var modified = (int)(width * 0.26);
        var type = (int)(width * 0.20);
        list.Columns[0].Width = Math.Max(100, name);
        list.Columns[1].Width = Math.Max(96, modified);
        list.Columns[2].Width = Math.Max(62, type);
        list.Columns[3].Width = Math.Max(60, width - name - modified - type);
    }

    private void LayoutTransferColumns()
    {
        if (transferList.Columns.Count < 6)
        {
            return;
        }

        var width = Math.Max(400, transferList.ClientSize.Width - 4);
        const int action = 68;
        const int size = 80;
        const int status = 165;
        var rest = Math.Max(220, width - action - size - status);
        var name = (int)(rest * 0.36);
        var send = (int)(rest * 0.32);
        transferList.Columns[0].Width = Math.Max(120, name);
        transferList.Columns[1].Width = status;
        transferList.Columns[2].Width = size;
        transferList.Columns[3].Width = Math.Max(100, send);
        transferList.Columns[4].Width = Math.Max(100, rest - name - send);
        transferList.Columns[5].Width = action;
    }

    private void DrawFileRow(object? sender, DrawListViewItemEventArgs eventArgs)
    {
        if (sender is not ListView list)
        {
            eventArgs.DrawDefault = true;
            return;
        }

        var bounds = eventArgs.Item.GetBounds(ItemBoundsPortion.Entire);
        using var brush = new SolidBrush(
            eventArgs.Item.Selected ? AppTheme.AccentSoft : AppTheme.Surface);
        eventArgs.Graphics.FillRectangle(
            brush,
            new Rectangle(0, bounds.Y, list.ClientSize.Width, bounds.Height));
        using var line = new Pen(Color.FromArgb(241, 245, 249));
        eventArgs.Graphics.DrawLine(
            line,
            0,
            bounds.Bottom - 1,
            list.ClientSize.Width,
            bounds.Bottom - 1);
    }

    private void DrawFileCell(object? sender, DrawListViewSubItemEventArgs eventArgs)
    {
        if (sender is not ListView list ||
            eventArgs.Item?.Tag is not FileEntry entry ||
            eventArgs.SubItem is null)
        {
            eventArgs.DrawDefault = true;
            return;
        }

        var bounds = eventArgs.Bounds;
        var flags = TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis |
                    TextFormatFlags.NoPrefix |
                    TextFormatFlags.Left;
        if (eventArgs.ColumnIndex == 0)
        {
            var glyph = entry.IsDrive ? "\uEDA2" : entry.IsDirectory ? "\uE8B7" : "\uE7C3";
            var glyphColor = entry.IsDrive
                ? DriveIconColor
                : entry.IsDirectory ? FolderIconColor : FileIconColor;
            using var iconFont = AppTheme.IconFont(10.5f);
            TextRenderer.DrawText(
                eventArgs.Graphics,
                glyph,
                iconFont,
                new Rectangle(bounds.X + 6, bounds.Y, 20, bounds.Height),
                glyphColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(
                eventArgs.Graphics,
                entry.Name,
                list.Font,
                new Rectangle(
                    bounds.X + 28,
                    bounds.Y,
                    Math.Max(10, bounds.Width - 30),
                    bounds.Height),
                AppTheme.Text,
                flags);
            return;
        }

        var cellFlags = eventArgs.ColumnIndex == 3
            ? flags | TextFormatFlags.Right
            : flags;
        TextRenderer.DrawText(
            eventArgs.Graphics,
            eventArgs.SubItem.Text,
            list.Font,
            new Rectangle(
                bounds.X + 6,
                bounds.Y,
                Math.Max(10, bounds.Width - 12),
                bounds.Height),
            AppTheme.Text,
            cellFlags);
    }

    private void OpenSelectedFolder(ListView list, bool isLocal)
    {
        if (list.SelectedItems.Count != 1 ||
            list.SelectedItems[0].Tag is not FileEntry entry ||
            !entry.IsDirectory)
        {
            return;
        }

        if (isLocal)
        {
            _ = LoadLocalAsync(entry.FullPath);
        }
        else
        {
            _ = LoadRemoteAsync(entry.FullPath);
        }
    }

    private async Task CreateFolderAsync(bool isLocal)
    {
        var parent = isLocal ? localPath : remotePath;
        if (FileListing.IsRoot(parent))
        {
            windowStatus.Text = "Open a drive or folder first.";
            return;
        }
        if (!isLocal && !channelOpen)
        {
            windowStatus.Text = "The transfer channel is closed. Start a new session to create folders on the remote device.";
            return;
        }

        using var dialog = new NewFolderDialog();
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            if (isLocal)
            {
                Directory.CreateDirectory(FileListing.Combine(parent, dialog.FolderName));
                await LoadLocalAsync(localPath, announce: false);
            }
            else
            {
                await session.CreateRemoteFolderAsync(parent, dialog.FolderName, lifetime.Token);
                await LoadRemoteAsync(remotePath, announce: false);
            }

            windowStatus.Text = $"Created folder \"{dialog.FolderName}\".";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            windowStatus.Text = $"The folder could not be created: {ex.Message}";
        }
    }

    private void SendSelectedToRemote()
    {
        var files = GetSelectedFiles(localPane.List);
        if (files.Count == 0)
        {
            windowStatus.Text = "Select one or more files in the Local pane to send.";
            return;
        }

        if (FileListing.IsRoot(remotePath))
        {
            windowStatus.Text = "Open a folder in the Remote pane before sending files.";
            return;
        }

        _ = SendFilesToRemoteAsync(files.Select(file => file.FullPath).ToList());
    }

    private async Task SendFilesToRemoteAsync(IReadOnlyList<string> paths)
    {
        if (!channelOpen)
        {
            windowStatus.Text = "The transfer channel is closed. Start a new session to send files again.";
            return;
        }

        windowStatus.Text =
            $"Sending {paths.Count} file{(paths.Count == 1 ? string.Empty : "s")} to the Remote device…";
        try
        {
            await session.SendFilesAsync(paths, remotePath, lifetime.Token);
            if (!closing)
            {
                windowStatus.Text = "The send queue finished.";
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!closing)
            {
                windowStatus.Text = $"Transfer failed: {ex.Message}";
            }
        }
        finally
        {
            UpdateSendButtons();
        }
    }

    private void SendSelectedToLocal()
    {
        var files = GetSelectedFiles(remotePane.List);
        if (files.Count == 0)
        {
            windowStatus.Text = "Select one or more files in the Remote pane to receive.";
            return;
        }

        _ = ReceiveFilesToLocalAsync(files.Select(file => file.FullPath).ToList());
    }

    private async Task ReceiveFilesToLocalAsync(IReadOnlyList<string> paths)
    {
        if (!channelOpen)
        {
            windowStatus.Text = "The transfer channel is closed. Start a new session to download files again.";
            return;
        }

        var destination = localPath;
        if (FileListing.IsRoot(destination))
        {
            destination = session.DownloadDirectory;
            await LoadLocalAsync(destination, announce: false);
        }

        try
        {
            await session.RequestDownloadAsync(paths, destination);
            windowStatus.Text =
                $"Downloading {paths.Count} file{(paths.Count == 1 ? string.Empty : "s")} to this device…";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            windowStatus.Text = $"Download failed: {ex.Message}";
        }
    }

    private static IReadOnlyList<FileEntry> GetSelectedFiles(ListView list) =>
        list.SelectedItems
            .Cast<ListViewItem>()
            .Select(item => item.Tag as FileEntry)
            .Where(entry => entry is { IsDirectory: false })
            .Cast<FileEntry>()
            .ToList();

    private void UpdateSendButtons()
    {
        sendToRemote.Enabled = channelOpen && !FileListing.IsRoot(remotePath);
        sendToLocal.Enabled = channelOpen;
    }

    private void UpdateNavigationButtons()
    {
        localPane.Up.Enabled = !FileListing.IsRoot(localPath);
        remotePane.Up.Enabled = !FileListing.IsRoot(remotePath);
    }

    private void RefreshTransferList()
    {
        if (IsDisposed || Disposing || closing)
        {
            return;
        }

        var snapshots = session.GetSnapshots();
        var selected = transferList.SelectedItems.Count > 0
            ? transferList.SelectedItems[0].Tag as Guid?
            : null;
        transferList.BeginUpdate();
        try
        {
            transferList.Items.Clear();
            foreach (var snapshot in snapshots)
            {
                var item = new ListViewItem(snapshot.FileName)
                {
                    ForeColor = snapshot.IsError ? AppTheme.Danger : AppTheme.Text,
                    Tag = snapshot.Id,
                    ToolTipText = $"Send: {snapshot.SendPath}\nReceive: {snapshot.ReceivePath}",
                    UseItemStyleForSubItems = false,
                };
                item.SubItems.Add(TransferStatus(snapshot));
                item.SubItems.Add(FormatSize(snapshot.Size));
                item.SubItems.Add(snapshot.SendPath);
                item.SubItems.Add(snapshot.ReceivePath);
                var action = TransferAction(snapshot);
                var actionItem = item.SubItems.Add(action);
                actionItem.Font = AppTheme.Font(
                    action.Length == 0 ? 8.9f : 8.9f,
                    action.Length == 0 ? FontStyle.Regular : FontStyle.Bold);
                actionItem.ForeColor = action.Length == 0 ? AppTheme.Muted : AppTheme.Accent;
                transferList.Items.Add(item);
                if (selected == snapshot.Id)
                {
                    item.Selected = true;
                }
            }
        }
        finally
        {
            transferList.EndUpdate();
        }

        var active = snapshots.Count(snapshot => !snapshot.IsFinished);
        transferCount.Text = snapshots.Count == 0
            ? "No transfers yet"
            : active > 0
                ? $"{active} active \u00b7 {snapshots.Count} total"
                : $"{snapshots.Count} finished";
        LayoutTransferColumns();
        DetectCompletedTransfers(snapshots);
    }

    private void DetectCompletedTransfers(IReadOnlyList<FileTransferSnapshot> snapshots)
    {
        var completed = false;
        foreach (var snapshot in snapshots)
        {
            if (!snapshot.IsFinished || !finishedSeen.Add(snapshot.Id))
            {
                continue;
            }

            if (snapshot.Status != "Completed")
            {
                continue;
            }

            completed = true;
            var displayName = snapshot.Direction == "Receive"
                ? Path.GetFileName(snapshot.ReceivePath)
                : snapshot.FileName;
            windowStatus.Text = snapshot.Direction == "Receive"
                ? $"Received {displayName}."
                : $"Sent {displayName}.";
        }

        if (!completed || closing)
        {
            return;
        }

        if (snapshots.Any(snapshot =>
            snapshot.Status == "Completed" &&
            snapshot.Direction == "Receive" &&
            IsInFolder(localPath, snapshot.ReceivePath)))
        {
            _ = LoadLocalAsync(localPath, announce: false);
        }

        if (snapshots.Any(snapshot =>
            snapshot.Status == "Completed" &&
            snapshot.Direction == "Send" &&
            IsInFolder(remotePath, snapshot.ReceivePath)))
        {
            _ = LoadRemoteAsync(remotePath, announce: false);
        }
    }

    private static bool IsInFolder(string folder, string filePath)
    {
        try
        {
            var directory = Path.GetDirectoryName(filePath);
            return !string.IsNullOrEmpty(directory) &&
                string.Equals(
                    FileListing.Normalize(directory),
                    FileListing.Normalize(folder),
                    StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (
            ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static string TransferStatus(FileTransferSnapshot snapshot)
    {
        if (!snapshot.IsFinished &&
            snapshot.Size > 0 &&
            snapshot.Transferred > 0)
        {
            return $"{snapshot.Status} {snapshot.Percent}%";
        }

        return snapshot.Status;
    }

    private static string TransferAction(FileTransferSnapshot snapshot)
    {
        if (!snapshot.IsFinished)
        {
            return "Cancel";
        }

        return snapshot.Status == "Completed" &&
            snapshot.Direction == "Receive" &&
            File.Exists(snapshot.ReceivePath)
            ? "Open"
            : string.Empty;
    }

    private void HandleTransferMouseClick(object? sender, MouseEventArgs eventArgs)
    {
        if (eventArgs.Button != MouseButtons.Left)
        {
            return;
        }

        var hit = transferList.HitTest(eventArgs.Location);
        if (hit.Item?.Tag is not Guid id ||
            hit.SubItem is null ||
            hit.Item.SubItems.IndexOf(hit.SubItem) != 5)
        {
            return;
        }

        InvokeTransferAction(id);
    }

    private void OpenSelectedReceivedFile()
    {
        if (transferList.SelectedItems.Count != 1 ||
            transferList.SelectedItems[0].Tag is not Guid id)
        {
            return;
        }

        InvokeTransferAction(id);
    }

    private void InvokeTransferAction(Guid id)
    {
        var snapshot = session.GetSnapshots().FirstOrDefault(item => item.Id == id);
        if (snapshot is null)
        {
            return;
        }

        if (!snapshot.IsFinished)
        {
            session.Cancel(id);
            return;
        }

        if (snapshot.Status == "Completed" &&
            snapshot.Direction == "Receive" &&
            File.Exists(snapshot.ReceivePath))
        {
            try
            {
                Process.Start(new ProcessStartInfo(snapshot.ReceivePath)
                {
                    UseShellExecute = true,
                });
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                windowStatus.Text = $"The file could not be opened: {ex.Message}";
            }
        }
    }

    private void HandleSessionChanged() => PostToUi(RefreshTransferList);

    private void HandleOffer(FileOffer offer) => PostToUi(() =>
    {
        if (closing || IsDisposed || Disposing)
        {
            return;
        }

        var destination = string.IsNullOrWhiteSpace(offer.DestinationFolder)
            ? session.DownloadDirectory
            : offer.DestinationFolder;
        if (autoAcceptOffers)
        {
            // A transfer-only Host session runs in the background: accept the
            // file into the requested folder without showing a window or prompt.
            _ = session.RespondToOfferAsync(
                offer.Id,
                accept: true,
                destination,
                lifetime.Token);
            return;
        }

        ShowWindowCore();
        var result = MessageBox.Show(
            this,
            $"The other device wants to send a file:\n\n" +
            $"{offer.FileName}\n{FormatSize(offer.Size)}\n\n" +
            $"Save to:\n{destination}",
            "Incoming File Transfer",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2);
        _ = session.RespondToOfferAsync(
            offer.Id,
            result == DialogResult.Yes,
            destination,
            lifetime.Token);
    });

    private void HandleStatusMessage(string message) => PostToUi(() =>
    {
        if (!closing && !IsDisposed && !Disposing)
        {
            windowStatus.Text = message;
        }
    });

    private void HandleChannelClosed() => PostToUi(() =>
    {
        if (closing || IsDisposed || Disposing)
        {
            return;
        }

        channelOpen = false;
        UpdateSendButtons();
        SetPaneMessage(remotePane, "The remote device is disconnected.", isError: true);
        windowStatus.Text =
            "The transfer channel is closed. Start a new session to transfer files again.";
    });

    private void HandleFormClosing(object? sender, FormClosingEventArgs eventArgs)
    {
        if (allowClose || closeEndsSession)
        {
            allowClose = true;
            return;
        }

        eventArgs.Cancel = true;
        Hide();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            closing = true;
            lifetime.Cancel();
            session.Changed -= HandleSessionChanged;
            session.OfferReceived -= HandleOffer;
            session.StatusMessage -= HandleStatusMessage;
            session.ChannelClosed -= HandleChannelClosed;
            session.Dispose();
            lifetime.Dispose();
            rowHeight.Dispose();
            rowSpacer.Dispose();
        }

        base.Dispose(disposing);
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }
        if (bytes < 1024L * 1024)
        {
            return $"{bytes / 1024d:0.0} KB";
        }
        if (bytes < 1024L * 1024 * 1024)
        {
            return $"{bytes / (1024d * 1024):0.0} MB";
        }

        return $"{bytes / (1024d * 1024 * 1024):0.00} GB";
    }

    private sealed record PaneControls(
        Panel Host,
        ListView List,
        ComboBox Path,
        Label Status,
        FlatButton Up,
        FlatButton Refresh,
        FlatButton NewFolder);
}

internal sealed class OutlinedPanel : Panel
{
    public OutlinedPanel()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint,
            true);
        BackColor = AppTheme.Surface;
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        base.OnPaint(eventArgs);
        using var pen = new Pen(AppTheme.Border);
        eventArgs.Graphics.DrawRectangle(
            pen,
            0,
            0,
            Math.Max(0, Width - 1),
            Math.Max(0, Height - 1));
    }
}

internal sealed class FileListView : ListView
{
    public FileListView()
    {
        SetStyle(
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.AllPaintingInWmPaint,
            true);
    }
}

internal sealed class NewFolderDialog : Form
{
    private readonly Label validation;
    private readonly TextBox nameBox;

    public NewFolderDialog()
    {
        Text = "New folder";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(380, 168);
        BackColor = AppTheme.Surface;
        Font = AppTheme.Font(9.5f);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;

        var title = AppTheme.Label("New folder", 12f, AppTheme.Text, FontStyle.Bold);
        title.Location = new Point(18, 14);
        Controls.Add(title);
        var label = AppTheme.Label("Folder name", 9f, AppTheme.Muted);
        label.Location = new Point(18, 46);
        Controls.Add(label);
        nameBox = new TextBox
        {
            BorderStyle = BorderStyle.FixedSingle,
            Font = AppTheme.Font(10),
            Location = new Point(18, 66),
            Width = 344,
        };
        nameBox.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Enter)
            {
                eventArgs.SuppressKeyPress = true;
                TryAccept();
            }
        };
        Controls.Add(nameBox);

        validation = new Label
        {
            AutoEllipsis = true,
            AutoSize = false,
            ForeColor = AppTheme.Danger,
            Location = new Point(18, 94),
            Size = new Size(344, 18),
            Text = string.Empty,
        };
        Controls.Add(validation);

        var cancel = new FlatButton
        {
            CornerRadius = 8,
            DialogResult = DialogResult.Cancel,
            Location = new Point(174, 120),
            Size = new Size(90, 32),
            Style = FlatButtonStyle.Secondary,
            Text = "Cancel",
        };
        var create = new FlatButton
        {
            CornerRadius = 8,
            Location = new Point(272, 120),
            Size = new Size(90, 32),
            Style = FlatButtonStyle.Primary,
            Text = "Create",
        };
        create.Click += (_, _) => TryAccept();
        Controls.Add(cancel);
        Controls.Add(create);
        CancelButton = cancel;
        AcceptButton = create;
        Shown += (_, _) => nameBox.Focus();
    }

    public string FolderName { get; private set; } = string.Empty;

    private void TryAccept()
    {
        var name = nameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name) ||
            name is "." or ".." ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            validation.Text = "Enter a valid folder name.";
            nameBox.Focus();
            nameBox.SelectAll();
            return;
        }

        FolderName = name;
        DialogResult = DialogResult.OK;
        Close();
    }
}

internal static class SessionDataBootstrap
{
    public static async Task<SessionDataChannel?> AttachAsync(
        RemoteApiClient api,
        DeviceIdentity identity,
        DeviceKeyRole role,
        Guid sessionId,
        Action<SessionDataChannel> attach,
        Action<string> status,
        CancellationToken cancellationToken,
        bool preferDirect = false,
        TimeSpan? registrationWait = null)
    {
        WebSocket? socket = null;
        try
        {
            if (preferDirect)
            {
                socket = await DirectSessionClient.TryConnectAsync(
                    api,
                    sessionId,
                    identity,
                    "data",
                    waitForRegistration: true,
                    registrationWait: registrationWait ?? TimeSpan.FromMilliseconds(2200),
                    cancellationToken);
            }

            socket ??= await api.ConnectDataAsync(
                sessionId,
                identity,
                role,
                cancellationToken);
            var channel = new SessionDataChannel(socket);
            attach(channel);
            _ = channel.ReceiveAsync(cancellationToken);
            return channel;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex) when (
            ex is RemoteApiException or HttpRequestException or WebSocketException or
                TaskCanceledException or InvalidOperationException or IOException or
                ObjectDisposedException)
        {
            status($"File transfer is unavailable: {ex.Message}");
            return null;
        }
    }
}
