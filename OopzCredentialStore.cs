using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

sealed class OopzLoginCredentials(string phone, string password)
{
    public string Phone { get; } = phone;
    public string Password { get; } = password;
}

sealed class OopzCredentialStore(string profileRoot)
{
    const int GenericCredential = 1;
    const int PersistOnThisComputer = 2;
    const int NotFound = 1168;
    readonly string target = "OopzMoviesPlayer/Oopz/" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(profileRoot).ToUpperInvariant())));

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Credential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public long Written;
        public uint BlobSize;
        public IntPtr Blob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredRead(string target, int type, int flags, out IntPtr credential);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredWrite(ref Credential credential, int flags);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredDelete(string target, int type, int flags);
    [DllImport("advapi32.dll")]
    static extern void CredFree(IntPtr credential);

    public OopzLoginCredentials? Load()
    {
        if (!CredRead(target, GenericCredential, 0, out var pointer))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == NotFound) return null;
            throw new Win32Exception(error, "无法读取当前 Windows 用户保存的 Oopz 登录凭据。");
        }
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            if (credential.BlobSize is 0 or > 512 || credential.BlobSize % 2 != 0 || string.IsNullOrEmpty(credential.UserName)) return null;
            var password = Marshal.PtrToStringUni(credential.Blob, (int)credential.BlobSize / 2);
            return password is { Length: > 0 } ? new(credential.UserName, password) : null;
        }
        finally { CredFree(pointer); }
    }

    public void Save(OopzLoginCredentials login)
    {
        if (login.Password.Length is 0 or > 256 || login.Password.Contains('\0')) throw new InvalidOperationException("请输入有效的 Oopz 密码。");
        var blob = Marshal.StringToCoTaskMemUni(login.Password);
        try
        {
            var credential = new Credential
            {
                Type = GenericCredential, TargetName = target, UserName = login.Phone, Blob = blob,
                BlobSize = (uint)login.Password.Length * 2, Persist = PersistOnThisComputer
            };
            if (!CredWrite(ref credential, 0)) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法保存 Oopz 登录凭据。");
        }
        finally { Marshal.ZeroFreeCoTaskMemUnicode(blob); }
    }

    public void Forget()
    {
        if (CredDelete(target, GenericCredential, 0)) return;
        var error = Marshal.GetLastWin32Error();
        if (error != NotFound) throw new Win32Exception(error, "无法清除已保存的 Oopz 登录凭据。");
    }
}

sealed class OopzLoginDialog : Form
{
    static readonly Color Paper = Color.FromArgb(255, 254, 249);
    static readonly Color Ink = Color.FromArgb(32, 48, 49);
    static readonly Color Muted = Color.FromArgb(86, 100, 94);
    static readonly Color Line = Color.FromArgb(194, 206, 195);
    static readonly Color Green = Color.FromArgb(19, 92, 76);
    readonly TextBox phone = new() { MaxLength = 11 };
    readonly TextBox password = new() { MaxLength = 256, UseSystemPasswordChar = true };
    readonly OopzLoginCredentials? saved;
    readonly Func<OopzLoginCredentials, Task<string?>> authenticate;
    readonly Label loginStatus = new() { AutoSize = true, Margin = new Padding(0, 0, 0, 12), Visible = false };
    bool signingIn;
    bool authenticated;

    public bool ForgetRequested { get; private set; }

    public OopzLoginDialog(OopzLoginCredentials? saved, Func<OopzLoginCredentials, Task<string?>> authenticate)
    {
        this.saved = saved;
        this.authenticate = authenticate;
        Text = "指令账号 · 后台登录";
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ClientSize = new Size(484, 384);
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        Icon = Program.BrandIcon;
        BackColor = Paper;
        ForeColor = Ink;
        Font = new Font("Microsoft YaHei UI", 10F);
        phone.PlaceholderText = saved is { Phone.Length: >= 4 } ? "使用已保存的手机号 · 尾号 " + saved.Phone[^4..] : "输入 11 位手机号";
        password.PlaceholderText = saved is null ? "输入 Oopz 密码" : "留空使用已保存的密码";
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(26, 22, 26, 18) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Row(Control control)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(control);
        }
        Row(new Label { Text = "指令账号", AutoSize = true, Font = new Font("Microsoft YaHei UI", 16F, FontStyle.Bold), Margin = new Padding(0, 0, 0, 4) });
        Row(new Label { Text = "监听和回复文字指令。请使用与客户端放映账号不同的账号。", AutoSize = true, MaximumSize = new Size(426, 0), ForeColor = Muted, Margin = new Padding(0, 0, 0, 15) });
        Row(new Label { Text = "中国大陆手机号", AutoSize = true, Margin = new Padding(0, 0, 0, 5) });
        Row(Field(phone, "中国大陆手机号"));
        Row(new Label { Text = "Oopz 密码", AutoSize = true, Margin = new Padding(0, 11, 0, 5) });
        Row(Field(password, "Oopz 密码"));
        Row(new Label { Text = "密码保存在当前 Windows 用户的凭据管理器。", AutoSize = true, ForeColor = Muted, Margin = new Padding(0, 12, 0, 14) });
        loginStatus.MaximumSize = new Size(426, 0);
        Row(loginStatus);

        var buttons = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, AutoSize = true, Margin = Padding.Empty };
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var login = Action("保存并登录", primary: true);
        var cancel = Action("取消");
        cancel.DialogResult = DialogResult.Cancel;
        buttons.Controls.Add(cancel, 1, 0);
        buttons.Controls.Add(login, 2, 0);
        Button? forget = null;
        if (saved is not null)
        {
            forget = Action("清除已保存密码");
            forget.Margin = Padding.Empty;
            forget.Click += (_, _) => { ForgetRequested = true; DialogResult = DialogResult.OK; };
            buttons.Controls.Add(forget, 0, 0);
        }
        Row(buttons);
        Controls.Add(layout);
        AcceptButton = login;
        CancelButton = cancel;
        login.Click += async (_, _) =>
        {
            if (authenticated) { DialogResult = DialogResult.OK; return; }
            await Submit(login, cancel, forget);
        };
        FormClosing += (_, args) =>
        {
            if (signingIn && args.CloseReason == CloseReason.UserClosing) args.Cancel = true;
        };
    }

    static Panel Field(TextBox box, string label)
    {
        var frame = new Panel { Dock = DockStyle.Fill, Height = 39, BackColor = Color.White, Margin = Padding.Empty };
        box.AccessibleName = label;
        box.BorderStyle = BorderStyle.None;
        box.BackColor = Color.White;
        box.ForeColor = Ink;
        frame.Controls.Add(box);
        frame.Resize += (_, _) => box.SetBounds(11, (frame.Height - box.PreferredHeight) / 2, Math.Max(1, frame.Width - 22), box.PreferredHeight);
        frame.Paint += (_, args) =>
        {
            using var pen = new Pen(box.Focused ? Green : Line);
            args.Graphics.DrawRectangle(pen, 0, 0, frame.Width - 1, frame.Height - 1);
        };
        frame.Click += (_, _) => box.Focus();
        box.Enter += (_, _) => frame.Invalidate();
        box.Leave += (_, _) => frame.Invalidate();
        return frame;
    }

    static Button Action(string label, bool primary = false)
    {
        var button = new Button
        {
            Text = label, FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false, AutoSize = true,
            MinimumSize = new Size(74, 37), Padding = new Padding(12, 0, 12, 0), Margin = new Padding(8, 0, 0, 0),
            BackColor = primary ? Green : Paper, ForeColor = primary ? Color.White : Ink
        };
        button.FlatAppearance.BorderColor = primary ? Green : Line;
        return button;
    }

    async Task Submit(Button login, Button cancel, Button? forget)
    {
        if (signingIn) return;
        var account = phone.Text.Trim();
        if (account.Length == 0) account = saved?.Phone ?? "";
        var secret = password.Text.Length == 0 && saved?.Phone == account ? saved.Password : password.Text;
        if (account.Length != 11 || account[0] != '1' || !account.All(char.IsAsciiDigit) || string.IsNullOrEmpty(secret))
        {
            SetStatus("请输入有效的大陆手机号和 Oopz 密码。", error: true);
            return;
        }
        signingIn = true;
        phone.Enabled = password.Enabled = login.Enabled = cancel.Enabled = false;
        if (forget is not null) forget.Enabled = false;
        SetStatus("正在后台登录…");
        try
        {
            var failure = await authenticate(new(account, secret));
            if (failure is not null) { SetStatus(failure, error: true); return; }
            authenticated = true;
            password.Clear();
            login.Text = "完成";
            cancel.Visible = false;
            SetStatus("登录成功。");
        }
        catch (TimeoutException) { SetStatus("打开 Oopz 后台会话超时。请检查网络后重试。", error: true); }
        catch (Exception error) { SetStatus(error.Message, error: true); }
        finally
        {
            signingIn = false;
            login.Enabled = true;
            if (!authenticated)
            {
                phone.Enabled = password.Enabled = cancel.Enabled = true;
                if (forget is not null) forget.Enabled = true;
            }
        }
    }

    void SetStatus(string message, bool error = false)
    {
        loginStatus.ForeColor = error ? Color.FromArgb(142, 47, 40) : Green;
        loginStatus.Text = message;
        loginStatus.Visible = true;
    }
}
