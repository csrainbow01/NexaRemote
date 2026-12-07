namespace NexaRemote.Windows.Shared;

public sealed record AccountCredentials(string Email, string Password, bool CreateAccount);

public sealed class AccountLoginDialog : Form
{
    private readonly TextBox email = new();
    private readonly TextBox password = new();
    private readonly TextBox confirmPassword = new();
    private readonly CheckBox createAccount = new();
    private readonly Label error = new();

    public AccountLoginDialog(bool startWithCreateAccount = false)
    {
        Text = "Nexa Remote — Login";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(430, 370);
        Font = new Font("Segoe UI", 9);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Padding = new Padding(22),
            RowCount = 8,
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        Controls.Add(root);

        root.Controls.Add(CreateLabel("Email"), 0, 0);
        email.Dock = DockStyle.Fill;
        email.PlaceholderText = "nama@email.com";
        email.MaxLength = 254;
        root.Controls.Add(email, 0, 1);

        root.Controls.Add(CreateLabel("Password"), 0, 2);
        password.Dock = DockStyle.Fill;
        password.UseSystemPasswordChar = true;
        password.MaxLength = 128;
        root.Controls.Add(password, 0, 3);

        createAccount.Text = "Buat akun baru";
        createAccount.AutoSize = true;
        createAccount.Checked = startWithCreateAccount;
        createAccount.CheckedChanged += (_, _) =>
        {
            confirmPassword.Visible = createAccount.Checked;
            PerformLayout();
        };
        root.Controls.Add(createAccount, 0, 4);

        confirmPassword.Dock = DockStyle.Fill;
        confirmPassword.UseSystemPasswordChar = true;
        confirmPassword.PlaceholderText = "Konfirmasi password";
        confirmPassword.Visible = createAccount.Checked;
        root.Controls.Add(confirmPassword, 0, 5);

        error.AutoSize = true;
        error.ForeColor = Color.FromArgb(176, 63, 63);
        error.Text = "Pembuatan akun mensyaratkan password kuat (min. 12 karakter).";
        error.TextAlign = ContentAlignment.MiddleLeft;
        root.Controls.Add(error, 0, 6);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Height = 42,
        };
        var submit = new Button
        {
            DialogResult = DialogResult.None,
            Size = new Size(120, 32),
            Text = "Lanjutkan",
        };
        submit.Click += (_, _) => ValidateAndClose();
        var cancel = new Button
        {
            DialogResult = DialogResult.Cancel,
            Size = new Size(95, 32),
            Text = "Batal",
        };
        buttons.Controls.Add(submit);
        buttons.Controls.Add(cancel);
        root.Controls.Add(buttons, 0, 7);

        AcceptButton = submit;
        CancelButton = cancel;
    }

    public AccountCredentials Credentials => new(
        email.Text.Trim(),
        password.Text,
        createAccount.Checked);

    private static Label CreateLabel(string text) => new()
    {
        AutoSize = true,
        Dock = DockStyle.Fill,
        Text = text,
        TextAlign = ContentAlignment.MiddleLeft,
    };

    private void ValidateAndClose()
    {
        if (string.IsNullOrWhiteSpace(email.Text) ||
            !email.Text.Contains("@", StringComparison.Ordinal))
        {
            error.Text = "Masukkan alamat email yang valid.";
            return;
        }

        if (password.Text.Length == 0)
        {
            error.Text = "Password wajib diisi.";
            return;
        }

        if (createAccount.Checked &&
            !string.Equals(password.Text, confirmPassword.Text, StringComparison.Ordinal))
        {
            error.Text = "Konfirmasi password tidak cocok.";
            return;
        }

        DialogResult = DialogResult.OK;
        Close();
    }
}
