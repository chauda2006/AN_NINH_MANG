# Dịch vụ gửi mã của FileGuard

Phần này dành cho người quản lý dự án. Triển khai một lần trên máy chủ. Không cài dịch vụ hoặc phát mật khẩu Gmail cho người dùng FileGuard.

## 1. Chuẩn bị máy chủ

Dùng máy chủ có ASP.NET Core Runtime 10 và tên miền HTTPS. Nếu dùng gói máy chủ đã biên dịch, giải nén và chạy các lệnh bên dưới tại thư mục chứa `FileGuard.MailService.dll`. Nếu dùng mã nguồn, chạy lệnh sau tại thư mục gốc dự án, sau đó chuyển sang thư mục đầu ra.

```powershell
dotnet publish MailService/FileGuard.MailService.csproj -c Release --no-self-contained -p:UseAppHost=false -o MailService/bin/package
```

Đặt hai biến môi trường bằng trình quản lý bí mật của máy chủ. Không lưu giá trị trong mã nguồn, ZIP hoặc dòng lệnh.

| Biến | Giá trị |
|---|---|
| `FILEGUARD_SENDER` | Gmail riêng của dự án dùng để gửi mã |
| `FILEGUARD_APP_PASSWORD` | [Mật khẩu ứng dụng Google](https://myaccount.google.com/apppasswords) của hộp thư gửi sau khi bật xác minh hai bước |

Máy chủ cần kết nối được [Gmail SMTP qua STARTTLS cổng 587](https://support.google.com/mail/answer/7104828). Hạn chế người có quyền đọc hộp thư gửi vì thư trong mục Đã gửi có thể còn chứa mã.

## 2. Chạy dịch vụ

```powershell
dotnet FileGuard.MailService.dll --urls http://127.0.0.1:5087
```

Dùng reverse proxy HTTPS trên cùng máy để chuyển yêu cầu tới cổng nội bộ 5087. Không công khai cổng HTTP. Chặn lưu nội dung yêu cầu và phản hồi trong nhật ký. Giới hạn lưu lượng tại proxy theo IP nguồn. Nếu proxy chuyển tất cả kết nối từ localhost, dịch vụ sẽ áp dụng cùng hạn mức IP cho các kết nối đó.

- `GET /health` trả 204 khi dịch vụ đang chạy. Đường dẫn này không gửi thư và không kiểm tra đăng nhập Gmail.
- `POST /v1/request` nhận Gmail, tạo mã một lần và gửi thư cố định. Phản hồi chỉ chứa mã định danh ngẫu nhiên của yêu cầu. Không có mật khẩu người dùng, tên đăng nhập hay đường dẫn tệp gửi lên máy chủ.
- `POST /v1/verify` kiểm tra mã định danh và 6 chữ số. Trả 204 nếu đúng, 400 nếu sai. Mỗi mã có hiệu lực tối đa 5 phút, chỉ dùng được một lần và bị hủy sau 5 lần sai.

Chạy một phiên dịch vụ vì trạng thái nằm trong bộ nhớ. Khởi động lại sẽ hủy mã đang chờ và đặt lại hạn mức. Giới hạn mặc định là 1 thư mỗi phút và 5 thư mỗi giờ cho từng hộp thư, 20 yêu cầu mỗi 10 phút cho từng IP và 100 thư mỗi giờ cho toàn dịch vụ. Đây là cấu hình cho nhóm nhỏ. Trước khi mở rộng công khai, cần quản lý hạn mức và chống lạm dụng ở lớp tiếp nhận yêu cầu.

## 3. Kết nối ứng dụng

Ứng dụng đã được cấu hình sẵn với URL triển khai Apps Script của dự án. Nếu dùng dịch vụ hoặc bản triển khai Apps Script khác, tại máy đóng gói hãy đặt biến môi trường `FileGuardMailUrl` thành URL HTTPS tương ứng. Giá trị này được nhúng trong ứng dụng khi biên dịch và không chứa thông tin đăng nhập. Chạy tại thư mục gốc dự án.

```powershell
$env:FileGuardMailUrl = "https://script.google.com/macros/s/DEPLOYMENT_ID/exec"
.\CapNhatApp.bat
```

Đối với bản web, đặt cùng biến trước khi biên dịch ứng dụng web nếu cần ghi đè URL mặc định. Không thay đổi URL chỉ bằng cách sửa biến lúc chạy. Khi phát hành, kiểm tra nhận thư trên Gmail thử nghiệm của dự án rồi đóng gói lại tệp chạy mới. Máy người dùng không cần biến môi trường hoặc mật khẩu ứng dụng Google.
