using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class SessionApprovalDialog : Form
{
    private readonly CheckBox trustController;
    private readonly CheckBox fullAccess;

    public SessionApprovalDialog(RemoteApiClient.PendingSessionResponse session)
    {
        Text = "Permintaan koneksi";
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
                ? $"{session.ControllerName} meminta akses penuh ke layar ini"
                : $"{session.ControllerName} meminta untuk melihat layar ini",
        });
        Controls.Add(new Label
        {
            AutoSize = false,
            ForeColor = Color.FromArgb(84, 99, 130),
            Location = new Point(24, 62),
            Size = new Size(450, 60),
            Text = $"Fingerprint Controller:\n{session.ControllerFingerprint}",
        });
        trustController = new CheckBox
        {
            AutoSize = false,
            Location = new Point(24, 132),
            Size = new Size(450, 56),
            Text = "Percayai Controller ini di Host ini. Permintaan tampilan berikutnya akan disetujui otomatis sampai izin dicabut.",
        };
        Controls.Add(trustController);
        fullAccess = new CheckBox
        {
            AutoSize = false,
            Checked = session.FullAccessRequested,
            Location = new Point(24, 194),
            Size = new Size(450, 56),
            Text = "Berikan akses penuh untuk sesi ini (tampilan + kendali keyboard/mouse).",
        };
        Controls.Add(fullAccess);
        Controls.Add(new Label
        {
            AutoSize = false,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(24, 254),
            Size = new Size(450, 40),
            Text = "Akses penuh hanya berlaku untuk sesi ini dan berakhir saat sesi berhenti. Host tetap dapat mencabut kendali kapan saja.",
        });

        var rejectButton = new Button
        {
            DialogResult = DialogResult.No,
            Location = new Point(268, 316),
            Size = new Size(100, 36),
            Text = "Tolak",
        };
        var approveButton = new Button
        {
            DialogResult = DialogResult.Yes,
            Location = new Point(376, 316),
            Size = new Size(100, 36),
            Text = "Setujui",
        };
        Controls.Add(rejectButton);
        Controls.Add(approveButton);
        AcceptButton = approveButton;
        CancelButton = rejectButton;
    }

    public bool TrustController => trustController.Checked;
    public bool GrantFullAccess => fullAccess.Checked;
}
