# Automation Minecraft Internet Bar

Dự án cá nhân tự động hóa cài đặt Minecraft cho máy trạm (TL1), hoán đổi kho đồ Host Singleplayer qua NBT, và nén/upload/quản lý `versions` trên Google Drive (TL2). Dự án sử dụng PowerShell 5.1+ và C# biên dịch trong RAM trên nền tảng .NET Framework 4.x có sẵn của Windows.

Nếu muốn fork để dùng cho kho Google Drive và Telegram riêng, xem hướng dẫn tại [Setup/Setup.md](Setup/Setup.md).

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

### TL1 — Kiểm tra, Cài đặt & Mở Host
1. **Kiểm tra 4 đầu ra**: Java 21 trong `C:\Java\`, JSON cấu hình Java trong `.tlauncher\`, thư mục `versions\<Tên pack>` và TLauncher.
   - **Đạt cả 4 (`PASS`)**: chọn `1` (vào thẳng chọn Host) hoặc `2` (cài lại Temurin 21 + `versions.zip` và cập nhật JSON).
   - **Thiếu mục nào (`FAIL`)**: tự động cài đầy đủ (tải song song TLauncher, Eclipse Temurin 21 từ Adoptium API, `versions.zip`, ghi cấu hình Generational ZGC `-Xms4G -Xmx10G`, chạy trình cài đặt UAC) hoặc chỉ tải/sửa phần còn thiếu.
2. **Mở Host (NBT Switcher)**: quét thế giới trong `versions\*\saves\*` và `saves\*`, liệt kê người chơi theo số thứ tự (`01..N`) kèm mục tạo hồ sơ Host mới (tự nhận diện tài khoản TLauncher đang đăng nhập hoặc nhập tên thủ công), sao lưu `.bak` và hoán đổi `Data.Player` trong `level.dat` với `playerdata\<UUID>.dat` để người mở Host giữ nguyên kho đồ.

### TL2 — Nén Optimal & Quản lý Google Drive
1. **Xác thực bảo mật**: đọc `TL2\nothing.enc` cục bộ hoặc dán chuỗi Base64 (ẩn ký tự nhập kiểu `sudo`), giải mã trong RAM bằng PBKDF2 (300.000 vòng) + AES-256-CBC + HMAC-SHA256, sau đó xác thực OTP 4 số qua Telegram Bot.
2. **Nén & Upload**: nén `.minecraft\versions\` ở mức `Optimal` bằng thư viện .NET có sẵn, tự động lọc bỏ các thư mục/tệp rác (`simplebackups`, `XaeroWaypoints_BACKUP*`, `particular_cache`, `logs`, `crash-reports`, `natives`, `.physics_mod_cache`, `dynamic-resource-pack-cache`, `dynamic-data-pack-cache`, `command_history.txt`, `*.md` ở gốc modpack) và giữ nguyên `saves/`, `usercache.json`, `usernamecache.json`. Tệp nén được đẩy lên Google Drive theo từng đoạn 8 MB và tự xóa sau khi hoàn tất.
3. **Manager**: liệt kê và chọn xóa các revision cũ trên Google Drive (giữ lại revision cuối cùng).

## Cấu trúc

```text
AutomationMinecraftInternetBar/
├── Main.ps1
├── Setup/
│   ├── Setup.md
│   ├── nothing.enc.example
│   └── encrypt_nothing.ps1
└── src/
    ├── Core/
    │   └── NetClient.cs
    ├── TL1/
    │   ├── Tl1Pipeline.cs
    │   ├── Tl1HostSwitcher.cs
    │   └── minecraft_tlauncher_java_config.json
    └── TL2/
        ├── Tl2CryptoAuth.cs
        └── Tl2Drive.cs
```

- `src/Core/`: phần lõi dùng chung (HTTP client, retry, tải Drive, ghi/thay thế tệp an toàn, đồng bộ log).
- `src/TL1/`: luồng cài đặt máy trạm (kiểm tra 4 đầu ra, Temurin 21 + ZGC, TLauncher, chuyển Host NBT) và mẫu JSON cấu hình Java.
- `src/TL2/`: luồng nén Optimal lọc rác, xác thực bảo mật (PBKDF2/AES-CBC/HMAC + OTP Telegram) và upload/quản lý Google Drive.

## Yêu cầu

- Windows 10/11 với PowerShell 5.1+ và .NET Framework 4.x
- Kết nối Internet và quyền cài đặt khi UAC bật

## Giấy phép

MIT
