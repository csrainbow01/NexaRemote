using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class SessionApprovalDialog : Form
{
    private readonly CheckBox trustController;
    private readonly CheckBox fullAccess;

    public SessionApprovalDialog(RemoteApiClient.PendingSessionResponse session)
    {
        Text = "Connection request";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(500, 390);
        Font = AppFonts.Create(10f);

        Controls.Add(new Label
        {
            AutoSize = false,
            Font = AppFonts.CreateSemibold(12f),
            Location = new Point(24, 20),
            Size = new Size(450, 30),
            Text = session.FullAccessRequested
                ? $"{session.ControllerName} is requesting full access to this screen"
                : $"{session.ControllerName} is requesting to view this screen",
        });
        Controls.Add(new Label
        {
            AutoSize = false,
            ForeColor = Color.FromArgb(84, 99, 130),
            Location = new Point(24, 62),
            Size = new Size(450, 60),
            Text = $"Controller fingerprint:\n{session.ControllerFingerprint}",
        });
        trustController = new CheckBox
        {
            AutoSize = false,
            Location = new Point(24, 132),
            Size = new Size(450, 56),
            Text = "Trust this Controller on this Host. Later view requests are approved automatically until trust is revoked.",
        };
        Controls.Add(trustController);
        fullAccess = new CheckBox
        {
            AutoSize = false,
            Checked = session.FullAccessRequested,
            Location = new Point(24, 194),
            Size = new Size(450, 56),
            Text = "Grant full access for this session (viewing + keyboard/mouse control).",
        };
        Controls.Add(fullAccess);
        Controls.Add(new Label
        {
            AutoSize = false,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(24, 254),
            Size = new Size(450, 40),
            Text = "Full access applies only to this session and ends when the session stops. The Host can revoke control at any time.",
        });

        var rejectButton = new Button
        {
            DialogResult = DialogResult.No,
            Location = new Point(268, 316),
            Size = new Size(100, 36),
            Text = "Decline",
        };
        var approveButton = new Button
        {
            DialogResult = DialogResult.Yes,
            Location = new Point(376, 316),
            Size = new Size(100, 36),
            Text = "Approve",
        };
        Controls.Add(rejectButton);
        Controls.Add(approveButton);
        AcceptButton = approveButton;
        CancelButton = rejectButton;
    }

    public bool TrustController => trustController.Checked;
    public bool GrantFullAccess => fullAccess.Checked;
}
