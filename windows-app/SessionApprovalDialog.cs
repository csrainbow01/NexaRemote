using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class SessionApprovalDialog : Form
{
    private readonly CheckBox trustController;

    public SessionApprovalDialog(RemoteApiClient.PendingSessionResponse session)
    {
        Text = "Session request";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(480, 300);
        Font = new Font("Segoe UI", 10);

        Controls.Add(new Label
        {
            AutoSize = false,
            Font = new Font("Segoe UI Semibold", 12, FontStyle.Bold),
            Location = new Point(24, 20),
            Size = new Size(430, 30),
            Text = $"{session.ControllerName} requests to view this screen",
        });
        Controls.Add(new Label
        {
            AutoSize = false,
            ForeColor = Color.FromArgb(84, 99, 130),
            Location = new Point(24, 62),
            Size = new Size(430, 64),
            Text = $"Controller fingerprint:\n{session.ControllerFingerprint}",
        });
        trustController = new CheckBox
        {
            AutoSize = false,
            Location = new Point(24, 140),
            Size = new Size(430, 56),
            Text = "Trust this Controller on this Host. Future screen-view requests from it will be approved automatically until revoked.",
        };
        Controls.Add(trustController);

        var rejectButton = new Button
        {
            DialogResult = DialogResult.No,
            Location = new Point(248, 238),
            Size = new Size(96, 34),
            Text = "Reject",
        };
        var approveButton = new Button
        {
            DialogResult = DialogResult.Yes,
            Location = new Point(358, 238),
            Size = new Size(96, 34),
            Text = "Approve",
        };
        Controls.Add(rejectButton);
        Controls.Add(approveButton);
        AcceptButton = approveButton;
        CancelButton = rejectButton;
    }

    public bool TrustController => trustController.Checked;
}
