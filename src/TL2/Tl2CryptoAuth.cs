namespace Amib
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Web.Script.Serialization;

    public sealed class AmibCreds : IDisposable
    {
        public char[] TelegramToken;
        public char[] TelegramChatId;
        public char[] RefreshToken;
        public char[] ClientId;
        public char[] ClientSecret;
        private bool _disposed;

        public AmibCreds(char[] telegramToken, char[] telegramChatId, char[] refreshToken, char[] clientId, char[] clientSecret)
        {
            TelegramToken = telegramToken;
            TelegramChatId = telegramChatId;
            RefreshToken = refreshToken;
            ClientId = clientId;
            ClientSecret = clientSecret;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            ClearChars(ref TelegramToken);
            ClearChars(ref TelegramChatId);
            ClearChars(ref RefreshToken);
            ClearChars(ref ClientId);
            ClearChars(ref ClientSecret);
        }

        private static void ClearChars(ref char[] buffer)
        {
            if (buffer != null)
            {
                Array.Clear(buffer, 0, buffer.Length);
                buffer = null;
            }
        }
    }

    public static class Tl2CryptoAuth
    {
        private const int MaxAttempts = 4;

        public static AmibCreds AuthenticateAndDecrypt(string repoDir)
        {
            if (string.IsNullOrEmpty(repoDir))
            {
                NetClient.LogError("Repo directory is empty.");
                return null;
            }

            string nothingEncPath = Path.Combine(Path.Combine(repoDir, "TL2"), "nothing.enc");
            byte[] payload = null;
            try
            {
                if (File.Exists(nothingEncPath))
                {
                    byte[] raw = File.ReadAllBytes(nothingEncPath);
                    payload = ParseRawOrBase64Bytes(raw);
                }
                else
                {
                    lock (NetClient.ConsoleLock)
                    {
                        Console.Write("Nhap duong dan file nothing.enc hoac dan chuoi Base64: ");
                    }

                    string input = ReadPasswordLine();
                    if (input == null)
                    {
                        NetClient.LogError("Khong co du lieu dau vao.");
                        return null;
                    }

                    input = input.Trim().Trim('"', '\'').Trim();
                    if (string.IsNullOrEmpty(input))
                    {
                        NetClient.LogError("Du lieu nothing.enc khong duoc de trong.");
                        return null;
                    }

                    if (File.Exists(input))
                    {
                        byte[] raw = File.ReadAllBytes(input);
                        payload = ParseRawOrBase64Bytes(raw);
                    }
                    else
                    {
                        payload = Convert.FromBase64String(input);
                    }
                }
            }
            catch (Exception ex)
            {
                NetClient.LogError("Loi doc nothing.enc: " + ex.Message);
                return null;
            }

            if (!IsValidAmibPayload(payload))
            {
                NetClient.LogError("Du lieu nothing.enc khong hop le (sai dinh dang AMIB hoac kich thuoc).");
                return null;
            }

            for (int attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                lock (NetClient.ConsoleLock)
                {
                    Console.Write("Nhap ma bao mat: ");
                }

                string password = ReadPasswordLine();
                if (password == null)
                {
                    NetClient.LogError("Khong co du lieu dau vao.");
                    return null;
                }

                password = password.Trim();
                if (string.IsNullOrEmpty(password))
                {
                    NetClient.LogError(string.Format("Lan {0}/{1}: Ma bao mat khong duoc de trong.", attempt, MaxAttempts));
                    continue;
                }

                byte[] plainBytes = null;
                char[] plainChars = null;
                try
                {
                    plainBytes = DecryptAmibPayload(payload, password);
                    if (plainBytes == null || plainBytes.Length == 0)
                    {
                        NetClient.LogError(string.Format("Lan {0}/{1}: Sai ma hoac du lieu giai ma rong.", attempt, MaxAttempts));
                        continue;
                    }

                    plainChars = Encoding.UTF8.GetChars(plainBytes);
                    string jsonText = new string(plainChars);

                    JavaScriptSerializer serializer = new JavaScriptSerializer();
                    serializer.MaxJsonLength = int.MaxValue;
                    Dictionary<string, object> data = serializer.Deserialize<Dictionary<string, object>>(jsonText);
                    if (data == null)
                    {
                        NetClient.LogError(string.Format("Lan {0}/{1}: JSON khong hop le.", attempt, MaxAttempts));
                        continue;
                    }

                    string telegramToken;
                    string telegramChatId;
                    string refreshToken;
                    string clientId;
                    string clientSecret;
                    string missingKey;
                    if (!TryGetRequiredString(data, "telegram_token", out telegramToken))
                    {
                        missingKey = "telegram_token";
                        NetClient.LogError(string.Format("Lan {0}/{1}: JSON thieu hoac rong key '{2}'.", attempt, MaxAttempts, missingKey));
                        continue;
                    }
                    if (!TryGetRequiredString(data, "telegram_chat_id", out telegramChatId))
                    {
                        missingKey = "telegram_chat_id";
                        NetClient.LogError(string.Format("Lan {0}/{1}: JSON thieu hoac rong key '{2}'.", attempt, MaxAttempts, missingKey));
                        continue;
                    }
                    if (!TryGetRequiredString(data, "refresh_token", out refreshToken))
                    {
                        missingKey = "refresh_token";
                        NetClient.LogError(string.Format("Lan {0}/{1}: JSON thieu hoac rong key '{2}'.", attempt, MaxAttempts, missingKey));
                        continue;
                    }
                    if (!TryGetRequiredString(data, "client_id", out clientId))
                    {
                        missingKey = "client_id";
                        NetClient.LogError(string.Format("Lan {0}/{1}: JSON thieu hoac rong key '{2}'.", attempt, MaxAttempts, missingKey));
                        continue;
                    }
                    if (!TryGetRequiredString(data, "client_secret", out clientSecret))
                    {
                        missingKey = "client_secret";
                        NetClient.LogError(string.Format("Lan {0}/{1}: JSON thieu hoac rong key '{2}'.", attempt, MaxAttempts, missingKey));
                        continue;
                    }

                    if (!TestTelegramToken(telegramToken))
                    {
                        NetClient.LogError(string.Format("Lan {0}/{1}: Telegram Bot token khong hop le hoac khong ket noi duoc.", attempt, MaxAttempts));
                        continue;
                    }

                    NetClient.Log("Giai ma thanh cong!");
                    return new AmibCreds(
                        telegramToken.ToCharArray(),
                        telegramChatId.ToCharArray(),
                        refreshToken.ToCharArray(),
                        clientId.ToCharArray(),
                        clientSecret.ToCharArray()
                    );
                }
                catch (CryptographicException)
                {
                    NetClient.LogError(string.Format("Lan {0}/{1}: Sai ma bao mat hoac loi padding.", attempt, MaxAttempts));
                }
                catch (Exception ex)
                {
                    NetClient.LogError(string.Format("Lan {0}/{1}: Loi giai ma ({2}).", attempt, MaxAttempts, ex.Message));
                }
                finally
                {
                    if (plainBytes != null)
                    {
                        Array.Clear(plainBytes, 0, plainBytes.Length);
                    }
                    if (plainChars != null)
                    {
                        Array.Clear(plainChars, 0, plainChars.Length);
                    }
                }
            }

            NetClient.LogError("Het so lan thu. Quay lai menu chinh.");
            return null;
        }

        public static bool VerifyTelegramCode(AmibCreds creds)
        {
            if (creds == null || creds.TelegramToken == null || creds.TelegramToken.Length == 0 || creds.TelegramChatId == null || creds.TelegramChatId.Length == 0)
            {
                NetClient.LogError("Thieu thong tin Telegram Bot.");
                return false;
            }

            string token = new string(creds.TelegramToken);
            string chatId = new string(creds.TelegramChatId);

            for (int attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                string shuffledCode = GenerateShuffledFourDigitCode();

                if (!SendTelegramCode(token, chatId, shuffledCode))
                {
                    NetClient.LogError(string.Format("Loi gui ma xac thuc toi Telegram ({0}/{1}). Huy xac thuc.", attempt, MaxAttempts));
                    return false;
                }

                NetClient.Log(string.Format("Da gui ma xac thuc toi Telegram ({0}/{1}).", attempt, MaxAttempts));
                lock (NetClient.ConsoleLock)
                {
                    Console.Write("Nhap ma xac thuc (theo thu tu hien thi tren Telegram): ");
                }

                string userInput = ReadPasswordLine();
                if (userInput == null)
                {
                    NetClient.LogError("Khong co du lieu dau vao.");
                    return false;
                }

                if (string.Equals(userInput.Trim(), shuffledCode, StringComparison.Ordinal))
                {
                    NetClient.Log("Xac thuc thanh cong!");
                    return true;
                }

                NetClient.LogError(string.Format("Ma sai ({0}/{1}).", attempt, MaxAttempts));
            }

            NetClient.LogError("Het so lan thu. Quay lai menu chinh.");
            return false;
        }

        private static bool StartsWithMagic(byte[] data)
        {
            return data != null
                && data.Length >= 4
                && data[0] == (byte)'A'
                && data[1] == (byte)'M'
                && data[2] == (byte)'I'
                && data[3] == (byte)'B';
        }

        private static byte[] ParseRawOrBase64Bytes(byte[] rawBytes)
        {
            if (StartsWithMagic(rawBytes))
            {
                return rawBytes;
            }
            if (rawBytes == null || rawBytes.Length == 0)
            {
                return null;
            }
            string text = Encoding.UTF8.GetString(rawBytes);
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }
            text = text.Trim('\uFEFF').Trim();
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }
            return Convert.FromBase64String(text);
        }

        private static bool IsValidAmibPayload(byte[] payload)
        {
            if (payload == null || payload.Length < 84 || !StartsWithMagic(payload))
            {
                return false;
            }
            int cipherLen = payload.Length - 68;
            return cipherLen >= 16 && (cipherLen % 16) == 0;
        }

        private static byte[] DecryptAmibPayload(byte[] payload, string password)
        {
            byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
            byte[] salt = new byte[16];
            byte[] iv = new byte[16];
            byte[] dk = null;
            byte[] encKey = new byte[32];
            byte[] macKey = new byte[32];
            byte[] computedMac = null;

            try
            {
                Buffer.BlockCopy(payload, 4, salt, 0, 16);
                Buffer.BlockCopy(payload, 20, iv, 0, 16);

                int cipherOffset = 36;
                int macOffset = payload.Length - 32;
                int cipherLen = macOffset - cipherOffset;

                using (Rfc2898DeriveBytes kdf = new Rfc2898DeriveBytes(passwordBytes, salt, 300000))
                {
                    dk = kdf.GetBytes(64);
                }

                Buffer.BlockCopy(dk, 0, encKey, 0, 32);
                Buffer.BlockCopy(dk, 32, macKey, 0, 32);

                using (HMACSHA256 hmac = new HMACSHA256(macKey))
                {
                    computedMac = hmac.ComputeHash(payload, 0, macOffset);
                }

                if (computedMac == null || computedMac.Length != 32)
                {
                    throw new CryptographicException("Invalid HMAC length.");
                }

                int diff = 0;
                for (int i = 0; i < 32; i++)
                {
                    diff |= computedMac[i] ^ payload[macOffset + i];
                }
                if (diff != 0)
                {
                    throw new CryptographicException("HMAC verification failed.");
                }

                using (Aes aes = Aes.Create())
                {
                    aes.KeySize = 256;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    aes.Key = encKey;
                    aes.IV = iv;

                    using (ICryptoTransform decryptor = aes.CreateDecryptor())
                    using (MemoryStream ms = new MemoryStream(payload, cipherOffset, cipherLen))
                    using (CryptoStream cs = new CryptoStream(ms, decryptor, CryptoStreamMode.Read))
                    using (MemoryStream plainMs = new MemoryStream())
                    {
                        byte[] buf = new byte[4096];
                        int read;
                        while ((read = cs.Read(buf, 0, buf.Length)) > 0)
                        {
                            plainMs.Write(buf, 0, read);
                        }
                        Array.Clear(buf, 0, buf.Length);
                        return plainMs.ToArray();
                    }
                }
            }
            finally
            {
                Array.Clear(passwordBytes, 0, passwordBytes.Length);
                Array.Clear(salt, 0, salt.Length);
                Array.Clear(iv, 0, iv.Length);
                if (dk != null)
                {
                    Array.Clear(dk, 0, dk.Length);
                }
                Array.Clear(encKey, 0, encKey.Length);
                Array.Clear(macKey, 0, macKey.Length);
                if (computedMac != null)
                {
                    Array.Clear(computedMac, 0, computedMac.Length);
                }
            }
        }

        private static bool TryGetRequiredString(Dictionary<string, object> dict, string key, out string value)
        {
            value = null;
            object raw;
            if (!dict.TryGetValue(key, out raw) || raw == null)
            {
                return false;
            }
            string str = raw as string;
            if (string.IsNullOrEmpty(str))
            {
                return false;
            }
            value = str;
            return true;
        }

        private static bool TestTelegramToken(string token)
        {
            try
            {
                string url = "https://api.telegram.org/bot" + token + "/getMe";
                using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
                    using (HttpResponseMessage resp = NetClient.SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult())
                    {
                        int code = (int)resp.StatusCode;
                        return code >= 200 && code < 400;
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool SendTelegramCode(string token, string chatId, string code)
        {
            try
            {
                string url = "https://api.telegram.org/bot" + token + "/sendMessage";
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                Dictionary<string, object> payload = new Dictionary<string, object>();
                payload["chat_id"] = chatId;
                payload["text"] = "Mã xác thực: " + code;
                string json = serializer.Serialize(payload);

                using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
                    req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                    using (HttpResponseMessage resp = NetClient.SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult())
                    {
                        return resp.IsSuccessStatusCode;
                    }
                }
            }
            catch (Exception ex)
            {
                NetClient.LogError("Loi ket noi Telegram: " + ex.Message);
                return false;
            }
        }

        private static string GenerateShuffledFourDigitCode()
        {
            char[] digits = new char[4];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                byte[] single = new byte[1];
                for (int i = 0; i < 4; i++)
                {
                    int val;
                    while (true)
                    {
                        rng.GetBytes(single);
                        if (single[0] < 250)
                        {
                            val = single[0] % 10;
                            break;
                        }
                    }
                    digits[i] = (char)('0' + val);
                }

                for (int i = digits.Length - 1; i > 0; i--)
                {
                    int j;
                    int limit = 256 - (256 % (i + 1));
                    while (true)
                    {
                        rng.GetBytes(single);
                        if (single[0] < limit)
                        {
                            j = single[0] % (i + 1);
                            break;
                        }
                    }
                    char tmp = digits[i];
                    digits[i] = digits[j];
                    digits[j] = tmp;
                }
            }
            return new string(digits);
        }

        private static string ReadPasswordLine()
        {
            if (Console.IsInputRedirected)
            {
                return Console.ReadLine();
            }

            StringBuilder sb = new StringBuilder();
            while (true)
            {
                ConsoleKeyInfo key = Console.ReadKey(true);
                if (key.Key == ConsoleKey.Enter)
                {
                    Console.WriteLine();
                    break;
                }
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (sb.Length > 0)
                    {
                        sb.Length = sb.Length - 1;
                    }
                    continue;
                }
                if (!char.IsControl(key.KeyChar))
                {
                    sb.Append(key.KeyChar);
                }
            }
            return sb.ToString();
        }
    }
}
