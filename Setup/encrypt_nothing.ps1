param(
    [string]$InputPath = (Join-Path $PSScriptRoot "nothing.txt"),
    [string]$OutEncPath = (Join-Path $PSScriptRoot "nothing.enc"),
    [string]$OutB64Path = (Join-Path $PSScriptRoot "nothing.b64.txt")
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path $InputPath)) {
    Write-Host "Khong tim thay tep dau vao: $InputPath" -ForegroundColor Red
    Write-Host "Hay sao chep nothing.enc.example thanh nothing.txt va dien thong tin JSON." -ForegroundColor Yellow
    exit 1
}

$rawText = [System.IO.File]::ReadAllText($InputPath, [System.Text.Encoding]::UTF8).Trim()
if ([string]::IsNullOrWhiteSpace($rawText)) {
    Write-Host "Tep dau vao dang rong." -ForegroundColor Red
    exit 1
}

Add-Type -AssemblyName System.Web.Extensions
$ser = New-Object System.Web.Script.Serialization.JavaScriptSerializer
$parsed = $ser.DeserializeObject($rawText)
if (-not ($parsed -is [System.Collections.IDictionary])) {
    Write-Host "Noi dung nothing.txt khong phai JSON object hop le." -ForegroundColor Red
    exit 1
}

$requiredKeys = @("telegram_token", "telegram_chat_id", "refresh_token", "client_id", "client_secret")
foreach ($k in $requiredKeys) {
    if (-not $parsed.Contains($k) -or [string]::IsNullOrWhiteSpace([string]$parsed[$k])) {
        Write-Host "Thieu hoac rong khoa bat buoc: $k" -ForegroundColor Red
        exit 1
    }
}

$sec1 = Read-Host "Nhap mat khau ma hoa moi" -AsSecureString
$sec2 = Read-Host "Nhap lai mat khau" -AsSecureString

$bstr1 = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec1)
$bstr2 = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec2)
try {
    $pw1 = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr1)
    $pw2 = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr2)
} finally {
    [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr1)
    [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr2)
}

if ([string]::IsNullOrEmpty($pw1) -or ($pw1 -cne $pw2)) {
    Write-Host "Mat khau rong hoac khong khop." -ForegroundColor Red
    exit 1
}

$pwBytes = [System.Text.Encoding]::UTF8.GetBytes($pw1)
$plainBytes = [System.Text.Encoding]::UTF8.GetBytes($rawText)

$rng = New-Object System.Security.Cryptography.RNGCryptoServiceProvider
$salt = New-Object byte[] 16
$iv = New-Object byte[] 16
$rng.GetBytes($salt)
$rng.GetBytes($iv)
$rng.Dispose()

$kdf = New-Object System.Security.Cryptography.Rfc2898DeriveBytes($pwBytes, $salt, 300000)
$dk = $kdf.GetBytes(64)
$kdf.Dispose()

$encKey = New-Object byte[] 32
$macKey = New-Object byte[] 32
[Array]::Copy($dk, 0, $encKey, 0, 32)
[Array]::Copy($dk, 32, $macKey, 0, 32)

$aes = [System.Security.Cryptography.Aes]::Create()
$aes.KeySize = 256
$aes.Mode = [System.Security.Cryptography.CipherMode]::CBC
$aes.Padding = [System.Security.Cryptography.PaddingMode]::PKCS7
$aes.Key = $encKey
$aes.IV = $iv

$ms = New-Object System.IO.MemoryStream
$cs = New-Object System.Security.Cryptography.CryptoStream($ms, $aes.CreateEncryptor(), [System.Security.Cryptography.CryptoStreamMode]::Write)
$cs.Write($plainBytes, 0, $plainBytes.Length)
$cs.FlushFinalBlock()
$ct = $ms.ToArray()
$cs.Dispose()
$ms.Dispose()
$aes.Dispose()

$magic = [System.Text.Encoding]::ASCII.GetBytes("AMIB")
$payloadNoMac = New-Object byte[] ($magic.Length + $salt.Length + $iv.Length + $ct.Length)
$offset = 0
[Array]::Copy($magic, 0, $payloadNoMac, $offset, $magic.Length); $offset += $magic.Length
[Array]::Copy($salt, 0, $payloadNoMac, $offset, $salt.Length); $offset += $salt.Length
[Array]::Copy($iv, 0, $payloadNoMac, $offset, $iv.Length); $offset += $iv.Length
[Array]::Copy($ct, 0, $payloadNoMac, $offset, $ct.Length)

$hmac = New-Object System.Security.Cryptography.HMACSHA256(,$macKey)
$mac = $hmac.ComputeHash($payloadNoMac)
$hmac.Dispose()

$finalBlob = New-Object byte[] ($payloadNoMac.Length + $mac.Length)
[Array]::Copy($payloadNoMac, 0, $finalBlob, 0, $payloadNoMac.Length)
[Array]::Copy($mac, 0, $finalBlob, $payloadNoMac.Length, $mac.Length)

[System.IO.File]::WriteAllBytes($OutEncPath, $finalBlob)
$b64 = [Convert]::ToBase64String($finalBlob)
[System.IO.File]::WriteAllText($OutB64Path, $b64, [System.Text.Encoding]::UTF8)

[Array]::Clear($pwBytes, 0, $pwBytes.Length)
[Array]::Clear($plainBytes, 0, $plainBytes.Length)
[Array]::Clear($dk, 0, $dk.Length)
[Array]::Clear($encKey, 0, $encKey.Length)
[Array]::Clear($macKey, 0, $macKey.Length)

Write-Host "Ma hoa thanh cong!" -ForegroundColor Green
Write-Host "File nhi phan : $OutEncPath"
Write-Host "File Base64   : $OutB64Path"
Write-Host "Hay xoa Setup\nothing.txt sau khi da luu chuoi Base64 hoac nothing.enc." -ForegroundColor Yellow
