namespace NexaRemote.App;

internal sealed class HostScreenShareForm : Form
{
    private readonly Label status;
    private readonly Action stop;

    public HostScreenShareForm(string controllerName, Action stop)
    {
        this.stop = stop;
        Text = "Nexa Remote - Berbagi Layar";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        ClientSize = new Size(480, 170);
        BackColor = Color.FromArgb(245, 247, 251);
        Font = new Font("Segoe UI", 10);

        Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 12, FontStyle.Bold),
            Location = new Point(20, 18),
            Text = "Berbagi layar sedang aktif",
        });
        Controls.Add(new Label
        {
            AutoSize = true,
            Location = new Point(20, 52),
            MaximumSize = new Size(440, 0),
            Text = $"Layar utama dibagikan kepada {controllerName}. Tutup jendela ini untuk menghentikannya.",
        });
        status = new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(84, 99, 130),
            Location = new Point(20, 96),
            Text = "Menghubungkan ke Controller…",
        };
        Controls.Add(status);

        var stopButton = new Button
        {
            Location = new Point(330, 124),
            Size = new Size(130, 32),
            Text = "Hentikan",
        };
        stopButton.Click += (_, _) => Close();
        Controls.Add(stopButton);
        FormClosing += (_, _) => stop();
    }

    public void SetStatus(string value)
    {
        if (!IsDisposed)
        {
            status.Text = value;
        }
    }
}
