# Automation Minecraft Internet Bar

Công cụ tự động hóa cài đặt Minecraft cho máy trạm (TL1), hoán đổi kho đồ Host Singleplayer qua NBT, và nén/upload/quản lý `versions` trên Google Drive (TL2). Chạy trực tiếp bằng PowerShell 5.1+ và C# biên dịch trong RAM (`.NET Framework 4.x`), không cần Python hay tệp `.exe` ngoài.

## Cách dùng

Chạy trực tiếp trên PowerShell (Windows 10/11):

```powershell
irm https://raw.githubusercontent.com/Lynstria/AutomationMinecraftInternetBar/main/Main.ps1 | iex
```

Hoặc chạy từ thư mục mã nguồn:

```powershell
.\Main.ps1
```

## Luồng hoạt động

### TL1 — Cài đặt & Mở Host
1. **Kiểm tra TLauncher**:
   - **Chưa cài**: tải song song TLauncher, GraalVM và `versions.zip`, giải nén GraalVM vào `C:\Java\`, giải nén `versions` vào `.minecraft\`, ghi cấu hình Java vào `.tlauncher\` và chạy trình cài đặt (hỗ trợ UAC).
   - **Đã cài**: chọn `1` (cài lại `versions.zip` và chọn Host) hoặc `2` (chỉ quét và chọn Host).
2. **Mở Host (NBT Switcher)**: quét thế giới trong `versions\*\saves\*` và `saves\*`, liệt kê người chơi (`Name` + `UUID`), sao lưu `.bak` và hoán đổi an toàn `Data.Player` trong `level.dat` với `playerdata\<UUID>.dat` để người mở Host giữ đúng kho đồ của mình.

### TL2 — Upload & Quản lý Google Drive
1. **Xác thực bảo mật**: đọc `TL2\nothing.enc` cục bộ hoặc dán chuỗi Base64 (ẩn ký tự nhập kiểu `sudo`), giải mã trong RAM bằng PBKDF2 (300.000 vòng) + AES-256-CBC + HMAC-SHA256, sau đó xác thực OTP 4 số qua Telegram Bot.
2. **Upload**: nén `.minecraft\versions\` (không nén) và đẩy lên Google Drive dạng stream từng đoạn 8 MB, tự xóa tệp nén tạm sau khi xong.
3. **Manager**: liệt kê và chọn xóa các revision cũ trên Google Drive (chặn xóa revision cuối cùng).

## Cấu trúc

```text
AutomationMinecraftInternetBar/
├── Main.ps1                                 # Bộ nạp PowerShell, biên dịch C# trong RAM
├── src/
│   ├── NetClient.cs                         # HttpClient, retry, tải Drive, thay thế tệp an toàn
│   ├── Tl1Pipeline.cs                       # Kiểm tra TLauncher, tải/cài song song, cấu hình Java
│   ├── Tl1HostSwitcher.cs                   # Đọc/ghi NBT GZip, hoán đổi Host level.dat
│   ├── Tl2CryptoAuth.cs                     # Giải mã PBKDF2/AES-CBC/HMAC trong RAM, OTP Telegram
│   └── Tl2Drive.cs                          # OAuth2, upload resumable 8 MB, TUI quản lý revision
└── TL1/
    └── minecraft_tlauncher_java_config.json # Mẫu cấu hình GraalVM cho TLauncher
```

## Yêu cầu

- Windows 10/11 với PowerShell 5.1+ và .NET Framework 4.x
- Kết nối Internet và quyền cài đặt khi UAC bật

## Giấy phép

MIT
