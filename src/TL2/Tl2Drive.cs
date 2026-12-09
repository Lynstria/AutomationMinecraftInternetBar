namespace Amib
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.IO.Compression;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Threading;
    using System.Web.Script.Serialization;

    public static class Tl2Drive
    {
        private const string DriveFileId = "1_JH04cXYbWSbhTmn3Y9jQFAf57DayWNM";
        private const string OAuthTokenUrl = "https://oauth2.googleapis.com/token";
        private const int ChunkSizeBytes = 8 * 1024 * 1024;
        private const int MaxChunkRetries = 3;
        private static readonly string[] ExcludedDirNames = new string[]
        {
            "simplebackups",
            "particular_cache",
            "logs",
            "crash-reports",
            "natives",
            ".physics_mod_cache",
            "dynamic-resource-pack-cache",
            "dynamic-data-pack-cache"
        };

        private sealed class RevisionItem
        {
            public string Id;
            public string ModifiedTime;
            public string FormattedTime;
            public string SizeDisplay;
        }

        public static int RunMenu(AmibCreds creds)
        {
            if (creds == null)
            {
                NetClient.LogError("Thieu thong tin xac thuc TL2.");
                return 1;
            }

            while (true)
            {
                lock (NetClient.ConsoleLock)
                {
                    Console.WriteLine();
                    Console.WriteLine("=== TL2 Menu ===");
                    Console.WriteLine("1. Upload versions to Drive");
                    Console.WriteLine("2. Manager - Quan ly versions");
                    Console.WriteLine("3. Thoat ve Menu chinh");
                    Console.Write("Chon (1-3): ");
                }

                string choice = Console.ReadLine();
                if (choice == null)
                {
                    return 1;
                }
                choice = choice.Trim();

                if (choice == "1")
                {
                    int rc = RunUpload(creds);
                    if (rc != 0)
                    {
                        NetClient.LogError("Upload that bai.");
                    }
                }
                else if (choice == "2")
                {
                    int rc = RunManager(creds);
                    if (rc != 0)
                    {
                        NetClient.LogError("Manager that bai.");
                    }
                }
                else if (choice == "3")
                {
                    return 0;
                }
                else
                {
                    NetClient.Log("Vui long chon 1-3.");
                }
            }
        }

        private static string GetAccessToken(AmibCreds creds)
        {
            if (creds == null || creds.RefreshToken == null || creds.ClientId == null || creds.ClientSecret == null)
            {
                NetClient.LogError("Thieu OAuth2 credentials.");
                return null;
            }

            Dictionary<string, string> formFields = new Dictionary<string, string>();
            formFields["client_id"] = new string(creds.ClientId);
            formFields["client_secret"] = new string(creds.ClientSecret);
            formFields["refresh_token"] = new string(creds.RefreshToken);
            formFields["grant_type"] = "refresh_token";

            try
            {
                using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, OAuthTokenUrl))
                {
                    req.Content = new FormUrlEncodedContent(formFields);
                    using (HttpResponseMessage resp = NetClient.SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult())
                    {
                        string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                        if (!resp.IsSuccessStatusCode)
                        {
                            NetClient.LogError(string.Format("Loi lay access_token (HTTP {0}): {1}", (int)resp.StatusCode, body));
                            return null;
                        }

                        JavaScriptSerializer serializer = new JavaScriptSerializer();
                        serializer.MaxJsonLength = int.MaxValue;
                        Dictionary<string, object> parsed = serializer.Deserialize<Dictionary<string, object>>(body);
                        object tokenObj;
                        if (parsed == null || !parsed.TryGetValue("access_token", out tokenObj) || tokenObj == null)
                        {
                            NetClient.LogError("Phan hoi OAuth2 khong co access_token.");
                            return null;
                        }
                        string token = tokenObj as string;
                        if (string.IsNullOrEmpty(token))
                        {
                            NetClient.LogError("access_token rong.");
                            return null;
                        }
                        return token;
                    }
                }
            }
            catch (Exception ex)
            {
                NetClient.LogError("Loi ket noi OAuth2: " + ex.Message);
                return null;
            }
        }

        private static int RunUpload(AmibCreds creds)
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(appData))
            {
                NetClient.LogError("Khong xac dinh duoc thu muc %APPDATA%.");
                return 1;
            }

            string minecraftDir = Path.Combine(appData, ".minecraft");
            string versionsDir = Path.Combine(minecraftDir, "versions");
            if (!Directory.Exists(versionsDir))
            {
                NetClient.LogError("Khong tim thay thu muc: " + versionsDir);
                return 1;
            }

            string zipName = string.Format("versions-{0:dd-MM-yyyy}.zip", DateTime.Now);
            string zipPath = Path.Combine(minecraftDir, zipName);

            try
            {
                if (File.Exists(zipPath))
                {
                    File.Delete(zipPath);
                }

                NetClient.Log(string.Format("Dang nen {0} -> {1} (Optimal)...", versionsDir, zipPath));
                int archivedCount = CreateVersionsZip(versionsDir, minecraftDir, zipPath);

                if (archivedCount <= 0)
                {
                    NetClient.LogError("Khong co file nao duoc nen sau khi loc. Huy upload.");
                    return 1;
                }

                FileInfo zipInfo = new FileInfo(zipPath);
                long totalBytes = zipInfo.Length;
                double totalMb = (double)totalBytes / (1024.0 * 1024.0);
                NetClient.Log(string.Format(CultureInfo.InvariantCulture, "Nen xong: {0} ({1} files, {2:F2} MB)", zipPath, archivedCount, totalMb));

                if (totalBytes <= 0)
                {
                    NetClient.LogError("File zip tao ra bi rong.");
                    return 1;
                }

                string accessToken = GetAccessToken(creds);
                if (string.IsNullOrEmpty(accessToken))
                {
                    return 1;
                }

                Uri sessionUri = InitiateResumableUpload(accessToken, totalBytes);
                if (sessionUri == null)
                {
                    return 1;
                }

                bool uploaded = UploadFileInChunks(sessionUri, zipPath, totalBytes);
                if (!uploaded)
                {
                    return 1;
                }

                NetClient.Log("Upload hoan thanh!");
                return 0;
            }
            catch (Exception ex)
            {
                NetClient.LogError("Loi trong qua trinh upload: " + ex.Message);
                return 1;
            }
            finally
            {
                try
                {
                    if (File.Exists(zipPath))
                    {
                        File.Delete(zipPath);
                    }
                }
                catch
                {
                }
            }
        }

        private static bool ShouldExcludeFromArchive(string versionsDir, string filePath)
        {
            if (string.IsNullOrEmpty(versionsDir) || string.IsNullOrEmpty(filePath))
            {
                return false;
            }

            string normalizedVersionsDir = versionsDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!filePath.StartsWith(normalizedVersionsDir, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string relativePath = filePath.Substring(normalizedVersionsDir.Length);
            string[] segments = relativePath.Split(new char[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
            {
                return false;
            }

            // Inspect directory segments relative to each pack root (versions\<PackName>\...)
            for (int i = 1; i < segments.Length - 1; i++)
            {
                string dirName = segments[i];
                if (dirName.StartsWith("XaeroWaypoints_BACKUP", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                for (int j = 0; j < ExcludedDirNames.Length; j++)
                {
                    if (string.Equals(dirName, ExcludedDirNames[j], StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            string fileName = segments[segments.Length - 1];
            if (string.Equals(fileName, "command_history.txt", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (segments.Length == 2 && fileName.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        private static int CreateVersionsZip(string versionsDir, string minecraftDir, string zipPath)
        {
            string baseDir = minecraftDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string[] allFiles = Directory.GetFiles(versionsDir, "*", SearchOption.AllDirectories);
            int archivedCount = 0;

            using (FileStream fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (ZipArchive archive = new ZipArchive(fs, ZipArchiveMode.Create, false))
            {
                byte[] copyBuf = new byte[81920];
                for (int i = 0; i < allFiles.Length; i++)
                {
                    string filePath = allFiles[i];
                    if (ShouldExcludeFromArchive(versionsDir, filePath))
                    {
                        continue;
                    }

                    string entryName;
                    if (filePath.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase))
                    {
                        entryName = filePath.Substring(baseDir.Length);
                    }
                    else
                    {
                        entryName = Path.Combine("versions", Path.GetFileName(filePath));
                    }
                    entryName = entryName.Replace('\\', '/');

                    ZipArchiveEntry entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                    using (FileStream src = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (Stream dst = entry.Open())
                    {
                        int read;
                        while ((read = src.Read(copyBuf, 0, copyBuf.Length)) > 0)
                        {
                            dst.Write(copyBuf, 0, read);
                        }
                    }
                    archivedCount++;
                }
            }

            return archivedCount;
        }

        private static Uri InitiateResumableUpload(string accessToken, long totalBytes)
        {
            string initUrl = string.Format("https://www.googleapis.com/upload/drive/v3/files/{0}?uploadType=resumable", DriveFileId);
            try
            {
                using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
                using (HttpRequestMessage req = new HttpRequestMessage(new HttpMethod("PATCH"), initUrl))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                    req.Headers.TryAddWithoutValidation("X-Upload-Content-Type", "application/zip");
                    req.Headers.TryAddWithoutValidation("X-Upload-Content-Length", totalBytes.ToString(CultureInfo.InvariantCulture));
                    req.Content = new StringContent("{}", Encoding.UTF8, "application/json");

                    using (HttpResponseMessage resp = NetClient.SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult())
                    {
                        if (!resp.IsSuccessStatusCode)
                        {
                            string errBody = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                            NetClient.LogError(string.Format("Khoi tao resumable upload that bai (HTTP {0}): {1}", (int)resp.StatusCode, errBody));
                            return null;
                        }

                        Uri locationUri = resp.Headers.Location;
                        if (locationUri == null)
                        {
                            IEnumerable<string> locValues;
                            if (resp.Headers.TryGetValues("Location", out locValues))
                            {
                                foreach (string val in locValues)
                                {
                                    Uri parsed;
                                    if (Uri.TryCreate(val, UriKind.Absolute, out parsed))
                                    {
                                        locationUri = parsed;
                                        break;
                                    }
                                }
                            }
                        }

                        if (locationUri == null || !locationUri.IsAbsoluteUri || !string.Equals(locationUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                        {
                            NetClient.LogError("Drive API khong tra ve Location URI hop le cho phien upload.");
                            return null;
                        }

                        return locationUri;
                    }
                }
            }
            catch (Exception ex)
            {
                NetClient.LogError("Loi khoi tao phien upload: " + ex.Message);
                return null;
            }
        }

        private static bool UploadFileInChunks(Uri sessionUri, string zipPath, long totalBytes)
        {
            byte[] buffer = new byte[ChunkSizeBytes];
            using (FileStream fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                long offset = 0;
                while (offset < totalBytes)
                {
                    int bytesToRead = (int)Math.Min((long)ChunkSizeBytes, totalBytes - offset);
                    int totalRead = 0;
                    while (totalRead < bytesToRead)
                    {
                        int n = fs.Read(buffer, totalRead, bytesToRead - totalRead);
                        if (n <= 0)
                        {
                            break;
                        }
                        totalRead += n;
                    }

                    if (totalRead <= 0)
                    {
                        NetClient.LogError("Doc file zip bi ket thuc som ngoai du kien.");
                        return false;
                    }

                    long rangeEnd = offset + totalRead - 1;
                    bool isFinalChunk = (offset + totalRead) >= totalBytes;

                    if (!UploadSingleChunkWithRetry(sessionUri, buffer, totalRead, offset, rangeEnd, totalBytes, isFinalChunk))
                    {
                        return false;
                    }

                    offset += totalRead;
                    double pct = (double)offset * 100.0 / (double)totalBytes;
                    NetClient.Log(string.Format("Da upload: {0:F1}% ({1}/{2} MB)", pct, offset / (1024 * 1024), totalBytes / (1024 * 1024)));
                }
            }
            return true;
        }

        private static bool UploadSingleChunkWithRetry(Uri sessionUri, byte[] buffer, int count, long rangeStart, long rangeEnd, long totalBytes, bool isFinalChunk)
        {
            for (int attempt = 1; attempt <= MaxChunkRetries; attempt++)
            {
                try
                {
                    using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(600)))
                    using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Put, sessionUri))
                    {
                        ByteArrayContent content = new ByteArrayContent(buffer, 0, count);
                        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
                        content.Headers.ContentRange = new ContentRangeHeaderValue(rangeStart, rangeEnd, totalBytes);
                        req.Content = content;

                        using (HttpResponseMessage resp = NetClient.SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult())
                        {
                            int statusCode = (int)resp.StatusCode;
                            if (!isFinalChunk && statusCode == 308)
                            {
                                return true;
                            }
                            if (isFinalChunk && (statusCode == 200 || statusCode == 201))
                            {
                                return true;
                            }

                            string errBody = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                            NetClient.LogError(string.Format("Chunk [{0}-{1}] tra ve HTTP {2} (lan {3}/{4}): {5}", rangeStart, rangeEnd, statusCode, attempt, MaxChunkRetries, errBody));
                        }
                    }
                }
                catch (Exception ex)
                {
                    NetClient.LogError(string.Format("Loi upload chunk [{0}-{1}] (lan {2}/{3}): {4}", rangeStart, rangeEnd, attempt, MaxChunkRetries, ex.Message));
                }

                if (attempt < MaxChunkRetries)
                {
                    Thread.Sleep(2000 * attempt);
                }
            }

            return false;
        }

        private static int RunManager(AmibCreds creds)
        {
            if (Console.IsInputRedirected)
            {
                NetClient.LogError("Manager TUI yeu cau terminal tuong tac (khong ho tro input redirect).");
                return 1;
            }

            string accessToken = GetAccessToken(creds);
            if (string.IsNullOrEmpty(accessToken))
            {
                return 1;
            }

            List<RevisionItem> revisions = FetchRevisions(accessToken);
            if (revisions == null)
            {
                return 1;
            }

            HashSet<string> selectedIds = new HashSet<string>(StringComparer.Ordinal);
            int cursor = 0;
            string statusMessage = string.Empty;

            while (true)
            {
                if (revisions.Count == 0)
                {
                    cursor = 0;
                }
                else if (cursor >= revisions.Count)
                {
                    cursor = revisions.Count - 1;
                }
                else if (cursor < 0)
                {
                    cursor = 0;
                }

                RenderManagerUi(revisions, selectedIds, cursor, statusMessage);
                statusMessage = string.Empty;

                ConsoleKeyInfo keyInfo = Console.ReadKey(true);
                if (keyInfo.Key == ConsoleKey.UpArrow)
                {
                    if (cursor > 0)
                    {
                        cursor--;
                    }
                }
                else if (keyInfo.Key == ConsoleKey.DownArrow)
                {
                    if (cursor < revisions.Count - 1)
                    {
                        cursor++;
                    }
                }
                else if (keyInfo.Key == ConsoleKey.Spacebar)
                {
                    if (revisions.Count > 0)
                    {
                        string revId = revisions[cursor].Id;
                        if (selectedIds.Contains(revId))
                        {
                            selectedIds.Remove(revId);
                        }
                        else
                        {
                            selectedIds.Add(revId);
                        }
                    }
                }
                else if (keyInfo.Key == ConsoleKey.Delete)
                {
                    if (revisions.Count == 0)
                    {
                        statusMessage = "Khong co revision nao de xoa.";
                        continue;
                    }
                    if (selectedIds.Count == 0)
                    {
                        statusMessage = "Chua chon revision nao (nhan Space de chon).";
                        continue;
                    }
                    if (revisions.Count - selectedIds.Count < 1)
                    {
                        statusMessage = "Khong the xoa tat ca revisions (phai giu lai it nhat 1 revision).";
                        continue;
                    }

                    string freshToken = GetAccessToken(creds);
                    if (string.IsNullOrEmpty(freshToken))
                    {
                        statusMessage = "Khong lay duoc access_token moi.";
                        continue;
                    }
                    accessToken = freshToken;

                    List<string> toDelete = new List<string>(selectedIds);
                    int deletedCount = 0;
                    string lastError = null;
                    for (int i = 0; i < toDelete.Count; i++)
                    {
                        string rid = toDelete[i];
                        string err;
                        if (DeleteRevision(accessToken, rid, out err))
                        {
                            selectedIds.Remove(rid);
                            deletedCount++;
                        }
                        else
                        {
                            lastError = err;
                        }
                    }

                    List<RevisionItem> refreshed = FetchRevisions(accessToken);
                    if (refreshed != null)
                    {
                        revisions = refreshed;
                    }

                    if (revisions.Count == 0)
                    {
                        cursor = 0;
                    }
                    else if (cursor >= revisions.Count)
                    {
                        cursor = revisions.Count - 1;
                    }

                    if (lastError != null)
                    {
                        statusMessage = string.Format("Da xoa {0} revision. Loi: {1}", deletedCount, lastError);
                    }
                    else
                    {
                        statusMessage = string.Format("Da xoa {0} revision.", deletedCount);
                    }
                }
                else if (keyInfo.Key == ConsoleKey.Q || keyInfo.Key == ConsoleKey.Escape)
                {
                    Console.Clear();
                    return 0;
                }
            }
        }

        private static List<RevisionItem> FetchRevisions(string accessToken)
        {
            string url = string.Format("https://www.googleapis.com/drive/v3/files/{0}/revisions?fields=revisions(id,modifiedTime,size)", DriveFileId);
            try
            {
                using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                    using (HttpResponseMessage resp = NetClient.SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult())
                    {
                        string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                        if (!resp.IsSuccessStatusCode)
                        {
                            NetClient.LogError(string.Format("Loi lay danh sach revisions (HTTP {0}): {1}", (int)resp.StatusCode, body));
                            return null;
                        }

                        JavaScriptSerializer serializer = new JavaScriptSerializer();
                        serializer.MaxJsonLength = int.MaxValue;
                        Dictionary<string, object> root = serializer.Deserialize<Dictionary<string, object>>(body);
                        List<RevisionItem> items = new List<RevisionItem>();

                        object revObj;
                        if (root != null && root.TryGetValue("revisions", out revObj) && revObj != null)
                        {
                            IEnumerable revList = revObj as IEnumerable;
                            if (revList != null)
                            {
                                foreach (object entryObj in revList)
                                {
                                    Dictionary<string, object> entry = entryObj as Dictionary<string, object>;
                                    if (entry == null)
                                    {
                                        continue;
                                    }

                                    string id = GetStringOrDefault(entry, "id", "unknown");
                                    string modTime = GetStringOrDefault(entry, "modifiedTime", string.Empty);
                                    string sizeRaw = GetStringOrDefault(entry, "size", "0");

                                    RevisionItem item = new RevisionItem();
                                    item.Id = id;
                                    item.ModifiedTime = modTime;
                                    item.FormattedTime = FormatIsoTime(modTime);
                                    item.SizeDisplay = FormatSizeMb(sizeRaw);
                                    items.Add(item);
                                }
                            }
                        }

                        items.Sort(delegate(RevisionItem a, RevisionItem b)
                        {
                            return string.Compare(b.ModifiedTime, a.ModifiedTime, StringComparison.Ordinal);
                        });

                        return items;
                    }
                }
            }
            catch (Exception ex)
            {
                NetClient.LogError("Loi tai danh sach revisions: " + ex.Message);
                return null;
            }
        }

        private static bool DeleteRevision(string accessToken, string revisionId, out string errorMsg)
        {
            errorMsg = null;
            string url = string.Format("https://www.googleapis.com/drive/v3/files/{0}/revisions/{1}", DriveFileId, Uri.EscapeDataString(revisionId));
            try
            {
                using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Delete, url))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                    using (HttpResponseMessage resp = NetClient.SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult())
                    {
                        if (resp.IsSuccessStatusCode)
                        {
                            return true;
                        }

                        string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                        int code = (int)resp.StatusCode;
                        if (code == 400 || code == 403)
                        {
                            errorMsg = string.Format("Drive API tu choi xoa revision {0} (HTTP {1} - co the la revision cuoi cung).", revisionId, code);
                        }
                        else
                        {
                            errorMsg = string.Format("HTTP {0}: {1}", code, body);
                        }
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                errorMsg = ex.Message;
                return false;
            }
        }

        private static void RenderManagerUi(List<RevisionItem> revisions, HashSet<string> selectedIds, int cursor, string statusMessage)
        {
            Console.Clear();
            Console.WriteLine("=== Drive Revisions Manager (versions.zip) ===");
            Console.WriteLine(string.Format("Tong so: {0} | Da chon: {1}", revisions.Count, selectedIds.Count));
            Console.WriteLine(new string('-', 60));

            if (revisions.Count == 0)
            {
                Console.WriteLine("(Khong co revision nao)");
            }
            else
            {
                for (int i = 0; i < revisions.Count; i++)
                {
                    RevisionItem rev = revisions[i];
                    string pointer = (i == cursor) ? ">" : " ";
                    string check = selectedIds.Contains(rev.Id) ? "[x]" : "[ ]";
                    Console.WriteLine(string.Format("{0} {1} {2,-20} | {3,8} | rev {4}", pointer, check, rev.FormattedTime, rev.SizeDisplay, rev.Id));
                }
            }

            Console.WriteLine(new string('-', 60));
            Console.WriteLine("[Up/Down] Di chuyen  [Space] Chon  [Delete] Xoa da chon  [Q] Thoat");
            if (!string.IsNullOrEmpty(statusMessage))
            {
                Console.WriteLine("Trang thai: " + statusMessage);
            }
        }

        private static string GetStringOrDefault(Dictionary<string, object> dict, string key, string fallback)
        {
            object val;
            if (dict.TryGetValue(key, out val) && val != null)
            {
                return val.ToString();
            }
            return fallback;
        }

        private static string FormatIsoTime(string isoStr)
        {
            if (string.IsNullOrEmpty(isoStr))
            {
                return "unknown";
            }
            DateTime dt;
            if (DateTime.TryParse(isoStr, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt))
            {
                return dt.ToString("HH:mm-dd-MM_yyyy", CultureInfo.InvariantCulture);
            }
            return isoStr;
        }

        private static string FormatSizeMb(string sizeRaw)
        {
            long bytes;
            if (long.TryParse(sizeRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out bytes))
            {
                double mb = (double)bytes / (1024.0 * 1024.0);
                return string.Format(CultureInfo.InvariantCulture, "{0:F1}MB", mb);
            }
            return sizeRaw;
        }
    }

    public static class App
    {
        public static int Run(string repoDir)
        {
            if (string.IsNullOrEmpty(repoDir) || !Directory.Exists(repoDir))
            {
                NetClient.LogError("Thu muc repo khong hop le: " + (repoDir ?? "(null)"));
                return 1;
            }

            while (true)
            {
                lock (NetClient.ConsoleLock)
                {
                    Console.WriteLine();
                    Console.WriteLine("=== Automation Minecraft Internet Bar ===");
                    Console.WriteLine("1. Download (TL1)");
                    Console.WriteLine("2. Upload / Manager (TL2)");
                    Console.WriteLine("3. Exit");
                    Console.Write("Select option (1-3): ");
                }

                string choice = Console.ReadLine();
                if (choice == null)
                {
                    return 1;
                }
                choice = choice.Trim();

                if (choice == "1")
                {
                    try
                    {
                        int rc = Tl1Pipeline.Run(repoDir);
                        if (rc == 0)
                        {
                            NetClient.Log("Branch 1 done! You can open Tlauncher and play Minecraft.");
                        }
                        else
                        {
                            NetClient.LogError(string.Format("TL1 pipeline failed with exit code {0}.", rc));
                        }
                    }
                    catch (Exception ex)
                    {
                        NetClient.LogError("TL1 pipeline error: " + ex.Message);
                    }
                }
                else if (choice == "2")
                {
                    try
                    {
                        using (AmibCreds creds = Tl2CryptoAuth.AuthenticateAndDecrypt(repoDir))
                        {
                            if (creds != null && Tl2CryptoAuth.VerifyTelegramCode(creds))
                            {
                                Tl2Drive.RunMenu(creds);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        NetClient.LogError("TL2 pipeline error: " + ex.Message);
                    }
                }
                else if (choice == "3")
                {
                    return 0;
                }
                else
                {
                    NetClient.Log("Vui long chon 1-3.");
                }
            }
        }
    }
}
