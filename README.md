# FileGuard

FileGuard is a local .NET 10 file integrity monitor built for Group 6, Topic 16. File and folder registrations, SHA-256 baselines, observed file states, alerts, settings, and activity history are stored in `data/fileguard.db`.

## Mở ứng dụng Windows

Nhấp đúp `FileGuard.exe` tại thư mục gốc dự án. Bản Windows x64 đã đóng gói .NET và dùng Microsoft Edge WebView2 Runtime. Không cần mở Terminal hoặc trình duyệt. Giao diện gọi API ngay trong tiến trình qua `TestServer`, không mở cổng mạng.

- Đặt tệp thực thi cạnh `AN_NINH_MANG.csproj` để dùng lại `data/` của dự án. Muốn mở từ Desktop, hãy tạo lối tắt đến tệp này.
- Khi mang riêng `FileGuard.exe` ra ngoài thư mục dự án, ứng dụng dùng `%LOCALAPPDATA%\FileGuard\Workspace` cho dữ liệu và tài khoản riêng. Tệp thực thi không chứa tài liệu hay cơ sở dữ liệu cá nhân.
- Thu nhỏ cửa sổ để tiếp tục giám sát. Đóng cửa sổ sẽ dừng giám sát. Tránh chạy đồng thời bản web và ứng dụng với cùng cơ sở dữ liệu.

### Khóa tệp bằng mật khẩu trên Windows

1. Đóng tệp trong Word hoặc chương trình đang sử dụng. Lưu bản dự phòng ở nơi an toàn trước khi thử lần đầu.
2. Chọn **Tập tin → 🔓 Khóa** bên cạnh một tệp đang được giám sát. Kiểm tra đúng đường dẫn trong cửa sổ FileGuard. Nếu tệp vừa di chuyển, hãy xác nhận đường dẫn mới trước.
3. Nhập hai lần mật khẩu riêng từ 12 đến 128 ký tự, lưu mật khẩu ở nơi an toàn, đánh dấu xác nhận và bấm **Khóa tệp**. Tệp `BaoCao.docx` sẽ được thay bằng `BaoCao.docx.fguard` trong cùng thư mục. FileGuard không lưu mật khẩu tệp. **Quên mật khẩu thì không khôi phục được tệp mã hóa.**
4. Để đọc lại, nhấp đúp tệp `.fguard` trong File Explorer hoặc chọn **+ Giám sát → Mở tệp .fguard…** trong FileGuard. Nhập mật khẩu riêng của tệp, đánh dấu xác nhận và bấm **Mở khóa**. Không cần mật khẩu đăng nhập FileGuard để giải mã từ Explorer.
5. Mở khóa sẽ khôi phục tệp đọc được tại cùng thư mục. FileGuard không tự mở tài liệu hoặc tự khóa lại. Hãy khóa lại sau khi sửa xong. Nếu tên đích đã tồn tại, thao tác dừng để tránh ghi đè.

Từ bản 1.1.1, hãy chạy bản đóng gói `FileGuard.exe` một lần từ vị trí bạn muốn giữ ứng dụng. FileGuard đăng ký đuôi riêng `.fguard` cho tài khoản Windows hiện tại và giữ lựa chọn mặc định đã có. Nếu Word hiện **File Conversion**, bấm **Cancel** và không lưu đè. Nhấp phải tệp `.fguard` trong File Explorer → **Open with → Choose another app → FileGuard → Always**. Chỉ mở tệp `.xlsx` bằng Excel sau khi đã mở khóa.

FileGuard hỗ trợ từng tệp cục bộ tối đa 128 MiB, có đường dẫn duy nhất trên Windows. Tệp mã hóa dùng AES-256-GCM, khóa dẫn xuất bằng PBKDF2-HMAC-SHA256 với 600.000 vòng, salt ngẫu nhiên 16 byte và nonce 12 byte. Ứng dụng thử giải mã dữ liệu đã ghi trước khi thay tệp và tiếp tục kiểm tra SHA-256 của bản mã. Mở khóa trong cùng cơ sở dữ liệu sẽ dùng lại mốc nội dung đã lưu trước đó.

Với DOCX, FileGuard loại bỏ bản chữ hiện tại khỏi bộ nhớ đệm và bảo vệ bản chữ của mốc đối chiếu đang dùng nếu có. Tên tệp, đường dẫn, các bản sao lưu, lịch sử phiên bản cũ, tệp tạm của ứng dụng khác và các bản đã đồng bộ lên đám mây có thể vẫn còn. Chức năng này không mã hóa toàn bộ cơ sở dữ liệu. Khi đang xử lý, tránh tắt máy hoặc ngắt ổ đĩa.

Kiểm thử mã hóa với tệp mẫu trên Windows từ thư mục gốc bằng `dotnet run --project tests/Protection/FileGuard.ProtectionTests.csproj -c Release`.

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

Mở ứng dụng hoặc truy cập http://localhost:5286 nếu dùng bản web. Lần đầu, bấm **Đăng ký**, điền tên, địa chỉ Gmail khôi phục và nhập mật khẩu hai lần rồi chọn **Tạo tài khoản**. Kiểm tra kỹ địa chỉ vì ứng dụng chỉ kiểm tra định dạng lúc tạo tài khoản. Tùy chọn **Ghi nhớ tên đăng nhập** chỉ lưu tên trên thiết bị này. Tài khoản lưu trong `data/users.db`. Mật khẩu được băm bằng PBKDF2-SHA256 kèm salt. Sai 5 lần thì khóa 1 phút.

### Quên mật khẩu và đổi mật khẩu

- Khi còn nhớ mật khẩu, chọn **Cài đặt → Đổi mật khẩu** hoặc **Quên mật khẩu? → Đổi mật khẩu**. Nhập mật khẩu hiện tại và mật khẩu mới hai lần. Cách này không cần Internet hoặc Gmail.
- Nếu quên mật khẩu, điền tên tài khoản rồi bấm **Quên mật khẩu?**. Nếu chưa điền tên, nhập tên và bấm **Gửi mã qua Gmail**. FileGuard chỉ dùng Gmail đã liên kết. Tài khoản cũ cần liên kết trước trong **Cài đặt → Gmail khôi phục**.
- Khi dịch vụ gửi thư của dự án hoạt động, nhập mã 6 chữ số và mật khẩu mới hai lần trong cùng phiên FileGuard. Mã hết hạn sau 5 phút hoặc 5 lần sai. Có thể yêu cầu mã mới sau 60 giây. Đăng nhập lại sau khi đổi thành công. Mật khẩu riêng của tệp `.fguard` không thay đổi.

Bản đóng gói mặc định đã kết nối Apps Script gửi mã của dự án. Người quản lý có thể đổi URL khi biên dịch theo hướng dẫn [dịch vụ gửi mã](MailService/README.md). Ứng dụng không yêu cầu người dùng cấu hình hộp thư gửi. Khi dịch vụ không khả dụng, FileGuard hiển thị thông báo và vẫn cho đổi bằng mật khẩu hiện tại.

## Kiểm tra toàn vẹn khi chuyển tệp

Trong **Tập tin**, chọn **So sánh mã hash** ở dòng cần kiểm tra. Chọn **Chọn tệp nhận được…** hoặc dán mã SHA-256 gồm 64 ký tự từ bên gửi rồi bấm **So sánh**. FileGuard đọc lại tệp đang giám sát tại thời điểm kiểm tra, không phụ thuộc vào lần quét gần nhất. Kết quả đối chiếu không thay đổi tệp, cảnh báo hay mốc giám sát.

- **Toàn vẹn** cho biết hai mã SHA-256 trùng nhau. Tên và vị trí hai tệp có thể khác nhau.
- **Không trùng khớp** cho biết dữ liệu khác nhau. Mã hash không xác định nguyên nhân khác biệt. Nếu bản trên máy đã khác mốc giám sát, ứng dụng hiển thị lưu ý riêng.
- Với tệp đã khóa, đối chiếu cùng bản `.fguard` đã chuyển đi. Không cần mở khóa. Bản giải mã hoặc bản khóa lại có mã khác. Khi chuyển tệp, hãy lưu mã ở thời điểm gửi để kiểm tra lại nếu bản gốc tiếp tục được chỉnh sửa.

## Nhận diện bản tải xuống trùng tên

Sau khi đăng nhập, FileGuard kiểm tra khoảng 5 giây một lần trên Windows. Ví dụ, bạn đã giám sát `BaoCao.docx` rồi tải `BaoCao (1).docx` hoặc `BaoCao (2).docx` vào Downloads hoặc thư mục chứa tệp gốc. FileGuard cũng nhận ra `BaoCao.docx` trong Downloads nếu tệp gốc ở thư mục khác. Tên trùng chỉ là gợi ý, hãy kiểm tra đủ hai đường dẫn.

- Chọn **So sánh nội dung** trong thông báo. Dùng **Trước** và **Tiếp** nếu có nhiều cặp. FileGuard so sánh hai tệp trên đĩa bằng SHA-256. Đối với DOCX đọc được, ứng dụng hiển thị tối đa 100 thay đổi đầu tiên trong đoạn văn và ô bảng.
- Chọn **Bỏ qua** để ẩn đề xuất cho phiên bản đó. Cả hai tệp vẫn còn trên đĩa. Đóng hộp thoại nếu muốn xem lại sau.
- Nếu cần giữ nội dung cũ, hãy sao lưu trước. Đóng tài liệu, chọn **Thay thế tệp gốc** rồi **Xác nhận ghi đè**. FileGuard kiểm tra lại cả hai mã SHA-256, giữ bản tải xuống, thay nội dung tại đường dẫn gốc và quét lại. Mốc đối chiếu vẫn được giữ đến khi bạn chấp nhận thay đổi trong **Cảnh báo**.

Chỉ xét các bản được tạo hoặc sửa từ khi bắt đầu giám sát. Bản tải xuống cần là tệp cục bộ đã tải xong, có nội dung, không bị khóa bằng FileGuard. FileGuard không quét các thư mục con khác của Downloads để tìm bản trùng. Nếu trình duyệt lưu ở nơi khác, hãy chọn lưu cạnh tệp gốc. Khi trình duyệt ghi đè trực tiếp lên tệp gốc, xem cảnh báo chỉnh sửa thông thường.

## Giám sát và so sánh tệp Word

Chọn **+ Giám sát → Giám sát tệp gốc**, chọn tệp `.docx` hoặc dán đường dẫn rồi bấm **Bắt đầu giám sát**. Để theo dõi nhiều tệp tại chỗ, chọn **Giám sát thư mục có sẵn**. FileGuard đọc trực tiếp đường dẫn đã chọn. Bạn chỉ cần lưu thay đổi ở đúng vị trí đó.

FileGuard lưu mã SHA-256 và phần chữ dùng để so sánh Word trong `data/`. Ứng dụng không tạo thêm tệp `.docx`. Tài liệu có mốc 0 byte được đánh dấu **Tệp Word rỗng**.

Khi bật giám sát thời gian thực, đợi khoảng 5–6 giây sau khi lưu hoặc bấm **Quét toàn bộ**. Mục **Cảnh báo** hiển thị thay đổi SHA-256. Nhấp vào cảnh báo của tệp Word để xem phần **Chỗ bị sửa** đối chiếu các đoạn và ô bảng trong thân tài liệu. Thay đổi ảnh, định dạng, đầu trang và chân trang có thể làm đổi mã băm mà không làm đổi phần chữ được so sánh.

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
