# FileGuard

FileGuard is a local .NET 10 file integrity monitor built for Group 6, Topic 16. File and folder registrations, SHA-256 baselines, observed file states, alerts, settings, and activity history are stored in `data/fileguard.db`.

## Mở ứng dụng Windows

Nhấp đúp `FileGuard.exe` tại thư mục gốc dự án. Bản Windows x64 đã đóng gói .NET và dùng Microsoft Edge WebView2 Runtime. Không cần mở Terminal hoặc trình duyệt. Giao diện gọi API ngay trong tiến trình qua `TestServer`, không mở cổng mạng.

- Đặt tệp thực thi cạnh `AN_NINH_MANG.csproj` để dùng lại `data/` của dự án. Muốn mở từ Desktop, hãy tạo lối tắt đến tệp này.
- Khi mang riêng `FileGuard.exe` ra ngoài thư mục dự án, ứng dụng dùng `%LOCALAPPDATA%\FileGuard\Workspace` cho dữ liệu và tài khoản riêng. Tệp thực thi không chứa tài liệu hay cơ sở dữ liệu cá nhân.
- Thu nhỏ cửa sổ để tiếp tục giám sát. Đóng cửa sổ sẽ dừng giám sát. Tránh chạy đồng thời bản web và ứng dụng với cùng cơ sở dữ liệu.

### Cập nhật sau khi sửa mã nguồn

Lưu mã nguồn rồi nhấp đúp [CapNhatApp.bat](CapNhatApp.bat). Tệp này dùng SDK .NET trong `%LOCALAPPDATA%\FileGuard\dotnet` nếu có hoặc dùng `dotnet` trong PATH. Khi đóng gói thành công, trình cập nhật đóng đúng ứng dụng trong thư mục dự án, lưu bản trước ở `Desktop\obj\FileGuard.previous.exe`, thay `FileGuard.exe` và mở lại. Nếu biên dịch lỗi, bản đang chạy được giữ nguyên. Dữ liệu trong `data/` không bị thay thế.

Nếu muốn cập nhật thủ công, đóng ứng dụng rồi chạy hai lệnh sau từ thư mục gốc bằng PowerShell với SDK .NET 10.0.4xx.

```powershell
dotnet publish .\Desktop\FileGuard.csproj -c Release
Copy-Item .\Desktop\bin\Release\net10.0-windows\win-x64\publish\FileGuard.exe .\FileGuard.exe
```

## Run the web version

1. Install the .NET 10 SDK (10.0.4xx, as specified by `global.json`).
2. From this directory, run `dotnet restore` and `dotnet run`.
3. Open the local URL printed by ASP.NET Core in your browser.
4. Select a file or folder using the Windows picker or enter its full path.

FileGuard scans the selected folders and watches for file system events while the application is running. Startup and scheduled scans can be configured in Settings. The Windows folder picker is available when FileGuard runs in the signed-in desktop session. File contents are read locally to calculate SHA-256; they are not uploaded.

## Tài khoản

Mở ứng dụng hoặc truy cập http://localhost:5286 nếu dùng bản web. Nhập tên và mật khẩu rồi bấm "Đăng ký" (lần sau bấm "Đăng nhập"). Tài khoản lưu trong `data/users.db`. Mật khẩu được băm bằng PBKDF2-SHA256 kèm salt. Sai 5 lần thì khóa 1 phút.

## Giám sát và so sánh tệp Word

Chọn **+ Giám sát → Giám sát tệp gốc**, chọn tệp `.docx` hoặc dán đường dẫn rồi bấm **Bắt đầu giám sát**. Để theo dõi nhiều tệp tại chỗ, chọn **Giám sát thư mục có sẵn**. FileGuard đọc trực tiếp đường dẫn đã chọn. Bạn chỉ cần lưu thay đổi ở đúng vị trí đó.

FileGuard lưu mã SHA-256 và phần chữ dùng để so sánh Word trong `data/`. Ứng dụng không tạo thêm tệp `.docx`. Tài liệu có mốc 0 byte được đánh dấu **Tệp Word rỗng**.

Khi bật giám sát thời gian thực, đợi khoảng 5–6 giây sau khi lưu hoặc bấm **Quét toàn bộ**. Mục **Cảnh báo** hiển thị thay đổi SHA-256. **Thay đổi Word** so sánh các đoạn và ô bảng trong thân tài liệu của các cảnh báo sửa đổi đang mở. Thay đổi ảnh, định dạng, đầu trang và chân trang có thể làm đổi mã băm mà không làm đổi phần chữ được so sánh.

### Khi tệp đổi tên hoặc di chuyển

Mở **Cảnh báo** để xem **Vị trí cũ** và **Vị trí mới**. Bấm **Chấp nhận đường dẫn mới** để cập nhật nơi giám sát. Thao tác này giữ mốc SHA-256 cũ. Nếu nội dung cũng thay đổi, FileGuard hiển thị cảnh báo chỉnh sửa riêng. Khi tệp được chuyển ra ngoài thư mục đang theo dõi, FileGuard tiếp tục theo dõi thư mục cũ và đăng ký riêng tệp ở vị trí mới.

FileGuard dùng mã định danh của Windows để tìm tệp trên cùng ổ đĩa khi hệ thống tệp hỗ trợ. Hãy quét một lần sau khi nâng cấp để ghi nhận mã định danh. Nếu di chuyển qua ổ khác hoặc công cụ đồng bộ tạo tệp mới, ứng dụng có thể chỉ báo **Không tìm thấy ở vị trí cũ**. Với tệp được giám sát riêng, bấm **Chọn vị trí mới**, chọn đúng tệp và kiểm tra đường dẫn trước khi xác nhận. FileGuard đối chiếu SHA-256 với mốc gốc cho trường hợp chọn thủ công.

Kiểm thử trên Windows với PowerShell 7 bằng `dotnet build -c Release` rồi `./tests/WordMonitoring.ps1`. Bài thử dùng dữ liệu riêng trong `obj/`.

## Capabilities

- Register and remove monitored folders.
- Create and compare persistent SHA-256 baselines.
- List intact, modified, deleted, and newly added files.
- Review and acknowledge active alerts.
- Search files and folders, filter activity, and export CSV history.
- Configure scheduled scans, recursive monitoring, and startup scans.
- Download SQLite backups and rebuild one or all baselines.

Acknowledging a changed or new file accepts its current SHA-256 as the new baseline. Acknowledging a deleted file removes it from the baseline. Baseline reset trusts current folder contents. SHA-256 detects content changes; it does not encrypt files or prevent a process with access from changing them. `FileSystemWatcher` can coalesce events under load, so scheduled and manual full scans reconcile current state.

## Team

Group 6 · Topic 16 — FileGuard

- Châu Tiến Đạt (team lead) — 24210501011
- Võ Khánh Băng — 24210501052
- Đặng Công Danh — 24210501002
- Trần Vĩnh Thịnh — 24210501042
- Nguyễn Thanh Nhàn — 24210501026
