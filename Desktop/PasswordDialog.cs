using System.Security.Cryptography;

namespace FileGuard.Desktop;

internal sealed class PasswordDialog : Form
{
    private readonly TextBox _secret = PasswordField();
    private readonly TextBox _repeat = PasswordField();
    private readonly Label _feedback = new() { AutoSize = true, MaximumSize = new Size(440, 0), ForeColor = Color.Firebrick };
    private readonly Button _submit = new() { AutoSize = true, FlatStyle = FlatStyle.Flat, Padding = new Padding(14, 5, 14, 5) };
    private readonly Button _cancel = new() { Text = "Hủy", DialogResult = DialogResult.Cancel, AutoSize = true, Padding = new Padding(10, 5, 10, 5) };
    private readonly CheckBox _confirm = new() { AutoSize = true, MaximumSize = new Size(440, 0), Margin = new Padding(0, 10, 0, 4) };
    private bool _busy;

    private static TextBox PasswordField() => new()
    {
        Width = 440, UseSystemPasswordChar = true, MaxLength = 128, Margin = new Padding(0, 3, 0, 8)
    };

    public PasswordDialog(string path, FolderMonitor monitor, int? folderId, string? expectedHash)
    {
        var unlock = FileProtection.IsLocked(path);
        var action = unlock ? "Mở khóa" : "Khóa tệp";
        Text = "FileGuard  ·  " + action;
        Font = new Font("Segoe UI", 10);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = MinimizeBox = MaximizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = Color.White;
        ForeColor = Color.FromArgb(25, 54, 40);
        var panel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(24, 18, 24, 18)
        };
        Controls.Add(panel);
        void AddLabel(string text, bool title = false) => panel.Controls.Add(new Label
        {
            Text = text, UseMnemonic = false, AutoSize = true, MaximumSize = new Size(440, 0),
            Font = title ? new Font(Font.FontFamily, 15, FontStyle.Bold) : Font,
            Margin = new Padding(0, 2, 0, 6)
        });
        AddLabel(unlock ? "Mở khóa bằng mật khẩu" : "Khóa tệp bằng mật khẩu", true);
        var filePath = new TextBox
        {
            ReadOnly = true, Multiline = true, Text = path, Width = 440, Height = 52,
            ScrollBars = ScrollBars.Vertical, TabStop = false, Margin = new Padding(0, 4, 0, 10)
        };
        panel.Controls.Add(filePath);
        AddLabel(unlock ? "Mật khẩu của tệp" : "Mật khẩu riêng cho tệp (12–128 ký tự)");
        panel.Controls.Add(_secret);
        if (!unlock)
        {
            AddLabel("Nhập lại mật khẩu");
            panel.Controls.Add(_repeat);
        }
        var show = new CheckBox { Text = "Hiện mật khẩu", AutoSize = true, Margin = new Padding(0, 0, 0, 10) };
        show.CheckedChanged += (_, _) => _secret.UseSystemPasswordChar = _repeat.UseSystemPasswordChar = !show.Checked;
        panel.Controls.Add(show);
        AddLabel(unlock
            ? "Mở khóa sẽ trả tệp về dạng đọc được tại cùng thư mục. Muốn bảo vệ lại, hãy khóa tệp sau khi sử dụng."
            : "AES-256-GCM  ·  Tệp gốc sẽ được thay bằng tệp .fguard sau khi kiểm tra. Không thể lấy lại mật khẩu đã quên. Hãy giữ bản dự phòng ở nơi an toàn.");
        _confirm.Text = unlock ? "Tôi muốn lưu tệp đã giải mã trên máy." : "Tôi đã lưu mật khẩu an toàn và đồng ý thay thế tệp này.";
        panel.Controls.Add(_confirm);
        panel.Controls.Add(_feedback);
        var buttons = new FlowLayoutPanel { Width = 440, Height = 52, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0, 10, 0, 0) };
        _submit.BackColor = Color.FromArgb(36, 77, 54);
        _submit.ForeColor = Color.White;
        _submit.Text = action;
        buttons.Controls.AddRange([_submit, _cancel]);
        panel.Controls.Add(buttons);
        AcceptButton = _submit;
        CancelButton = _cancel;
        Shown += (_, _) => _secret.Focus();
        FormClosing += (_, e) => e.Cancel = _busy;
        _submit.Click += async (_, _) =>
        {
            if (_busy) return;
            if (!_confirm.Checked) { _feedback.Text = "Hãy xác nhận thao tác với tệp đã chọn."; return; }
            if (!unlock && _secret.Text != _repeat.Text) { _feedback.Text = "Hai mật khẩu chưa khớp."; return; }
            var password = _secret.Text.ToCharArray();
            _busy = true;
            _feedback.Text = "";
            _submit.Text = "Đang kiểm tra…";
            _submit.Enabled = _cancel.Enabled = _secret.Enabled = _repeat.Enabled = show.Enabled = _confirm.Enabled = false;
            try
            {
                await Task.Run(() => monitor.ChangeProtectionAsync(path, folderId, expectedHash, password));
                _busy = false;
                DialogResult = DialogResult.OK;
            }
            catch (CryptographicException) { _feedback.Text = "Sai mật khẩu hoặc tệp đã bị thay đổi. Không thể xác thực dữ liệu."; }
            catch (Exception error) when (error is InvalidOperationException or InvalidDataException)
            { _feedback.Text = error.Message; }
            catch (Exception error) { _feedback.Text = "Không thể hoàn tất. Đóng ứng dụng đang dùng tệp và kiểm tra quyền ghi.\n" + error.Message; }
            finally
            {
                Array.Clear(password);
                _secret.Clear(); _repeat.Clear();
                _busy = false; _submit.Text = action;
                _submit.Enabled = _cancel.Enabled = _secret.Enabled = _repeat.Enabled = show.Enabled = _confirm.Enabled = true;
                _secret.Focus();
            }
        };
    }
}
