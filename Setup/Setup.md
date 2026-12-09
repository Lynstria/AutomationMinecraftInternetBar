# Hướng dẫn tự cấu hình khi Fork

Nếu bạn fork dự án này để dùng cho kho Google Drive và Telegram riêng, cần cập nhật 4 mục sau:

## 1. Đổi URL kho GitHub trong `Main.ps1`
- Mở [Main.ps1](../Main.ps1) và sửa `$repoUrl` sang đường dẫn `.zip` nhánh `main` trên repo fork của bạn:
  ```powershell
  $repoUrl = "https://github.com/<Ten_Tai_Khoan>/<Ten_Repo>/archive/refs/heads/main.zip"
  ```

## 2. Đổi File ID Google Drive của `versions.zip`
- Mở quyền xem theo liên kết cho tệp `versions.zip` trên Google Drive của bạn và lấy File ID.
- Thay ID mới vào 2 vị trí:
  - `VersionsUrl` trong [Tl1Pipeline.cs](../src/TL1/Tl1Pipeline.cs)
  - `DriveFileId` trong [Tl2Drive.cs](../src/TL2/Tl2Drive.cs)

## 3. Điều chỉnh RAM Java (nếu cần)
- Mặc định [minecraft_tlauncher_java_config.json](../src/TL1/minecraft_tlauncher_java_config.json) cấp `-Xms4G -Xmx10G` với Eclipse Temurin 21 + Generational ZGC.
- Nếu máy trạm có ít RAM hơn, sửa lại mức `-Xms` và `-Xmx` cho phù hợp.

## 4. Tạo dữ liệu mã hóa (`nothing.enc` hoặc chuỗi Base64)
1. Sao chép `Setup/nothing.enc.example` thành `Setup/nothing.txt` và điền đủ 5 giá trị:
   - `telegram_token`, `telegram_chat_id` (lấy từ BotFather và `getUpdates`).
   - `client_id`, `client_secret`, `refresh_token` (Google Cloud Console ở trạng thái **In production** để `refresh_token` không hết hạn sau 7 ngày).
2. Chạy script mã hóa bằng PowerShell trên Windows:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\Setup\encrypt_nothing.ps1
   ```
3. Nhập mật khẩu bảo mật (2 lần). Script sẽ tạo 2 tệp theo chuẩn `AMIB` (PBKDF2 300.000 vòng + AES-256-CBC + HMAC-SHA256):
   - `nothing.enc`: tệp nhị phân để **mang theo file** (đặt vào thư mục `TL2\nothing.enc` hoặc nhập đường dẫn khi TL2 hỏi).
   - `nothing.b64.txt`: tệp chứa chuỗi Base64 để **mang theo chuỗi chữ** (lưu vào Google Keep / Telegram Saved Messages rồi copy dán thẳng vào TL2).
4. Sau khi chọn lưu 1 trong 2 cách trên, **xóa `Setup/nothing.txt`** (và `nothing.b64.txt` nếu đã copy xong), không đưa tệp chứa thông tin riêng tư lên GitHub.
