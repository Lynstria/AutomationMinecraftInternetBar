namespace Amib
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.IO.Compression;
    using System.Runtime.InteropServices;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Web.Script.Serialization;

    public static class Tl1Pipeline
    {
        private const string TlauncherUrl = "https://dl1.tlauncher.org/f.php?f=files%2FTLauncher-Installer-1.9.5.1.exe";
        private const string Temurin21Url = "https://api.adoptium.net/v3/binary/latest/21/ga/windows/x64/jdk/hotspot/normal/eclipse?project=jdk";
        private const string VersionsUrl = "https://drive.google.com/uc?export=download&id=1_JH04cXYbWSbhTmn3Y9jQFAf57DayWNM";

        private const uint SEE_MASK_NOCLOSEPROCESS = 0x00000040;
        private const int SW_SHOWNORMAL = 1;
        private const uint INFINITE = 0xFFFFFFFF;
        private const int ERROR_CANCELLED = 1223;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHELLEXECUTEINFO
        {
            public int cbSize;
            public uint fMask;
            public IntPtr hwnd;
            public string lpVerb;
            public string lpFile;
            public string lpParameters;
            public string lpDirectory;
            public int nShow;
            public IntPtr hInstApp;
            public IntPtr lpIDList;
            public string lpClass;
            public IntPtr hkeyClass;
            public uint dwHotKey;
            public IntPtr hIcon;
            public IntPtr hProcess;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO lpExecInfo);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        public static string ResolveDownloadsDir()
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(userProfile))
            {
                string userDownloads = Path.Combine(userProfile, "Downloads");
                if (Directory.Exists(userDownloads))
                {
                    return userDownloads;
                }
            }

            string found = FindDownloadsInRoot("C:\\", 0, 5);
            if (!string.IsNullOrEmpty(found))
            {
                return found;
            }

            return Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static string FindDownloadsInRoot(string currentDir, int depth, int maxDepth)
        {
            if (depth > maxDepth)
            {
                return null;
            }

            string[] subDirs;
            try
            {
                subDirs = Directory.GetDirectories(currentDir);
            }
            catch
            {
                return null;
            }

            for (int i = 0; i < subDirs.Length; i++)
            {
                string name = Path.GetFileName(subDirs[i]);
                if (string.Equals(name, "Downloads", StringComparison.OrdinalIgnoreCase))
                {
                    return subDirs[i];
                }
            }

            if (depth < maxDepth)
            {
                for (int i = 0; i < subDirs.Length; i++)
                {
                    string match = FindDownloadsInRoot(subDirs[i], depth + 1, maxDepth);
                    if (!string.IsNullOrEmpty(match))
                    {
                        return match;
                    }
                }
            }

            return null;
        }

        public static bool ExtractZipOverwrite(string zipPath, string destDir)
        {
            try
            {
                if (!Directory.Exists(destDir))
                {
                    Directory.CreateDirectory(destDir);
                }

                string fullDestDir = Path.GetFullPath(destDir);
                if (!fullDestDir.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                {
                    fullDestDir = fullDestDir + Path.DirectorySeparatorChar;
                }

                using (ZipArchive archive = ZipFile.OpenRead(zipPath))
                {
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name))
                        {
                            continue;
                        }

                        string relativePath = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                        string targetPath = Path.GetFullPath(Path.Combine(fullDestDir, relativePath));

                        if (!targetPath.StartsWith(fullDestDir, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidDataException("Blocked Zip-Slip entry: " + entry.FullName);
                        }

                        string targetParent = Path.GetDirectoryName(targetPath);
                        if (!string.IsNullOrEmpty(targetParent) && !Directory.Exists(targetParent))
                        {
                            Directory.CreateDirectory(targetParent);
                        }

                        entry.ExtractToFile(targetPath, true);
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                NetClient.LogError("Failed to extract " + zipPath + ": " + ex.Message);
                return false;
            }
        }

        private static string FindFolderCaseInsensitive(string parentDir, string pattern)
        {
            if (!Directory.Exists(parentDir))
            {
                return null;
            }

            string[] dirs = Directory.GetDirectories(parentDir);
            for (int i = 0; i < dirs.Length; i++)
            {
                string name = Path.GetFileName(dirs[i]);
                if (!string.IsNullOrEmpty(name) && name.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return dirs[i];
                }
            }
            return null;
        }

        private static void MoveDirectoryWithFallback(string sourceDir, string destDir)
        {
            try
            {
                Directory.Move(sourceDir, destDir);
            }
            catch (IOException)
            {
                CopyDirectoryRecursive(sourceDir, destDir);
                Directory.Delete(sourceDir, true);
            }
        }

        private static void CopyDirectoryRecursive(string sourceDir, string destDir)
        {
            if (!Directory.Exists(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            string[] files = Directory.GetFiles(sourceDir);
            for (int i = 0; i < files.Length; i++)
            {
                string destFile = Path.Combine(destDir, Path.GetFileName(files[i]));
                File.Copy(files[i], destFile, true);
            }

            string[] dirs = Directory.GetDirectories(sourceDir);
            for (int i = 0; i < dirs.Length; i++)
            {
                string destSub = Path.Combine(destDir, Path.GetFileName(dirs[i]));
                CopyDirectoryRecursive(dirs[i], destSub);
            }
        }

        private static void SafeDeleteDirectory(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
                {
                    Directory.Delete(path, true);
                }
            }
            catch
            {
            }
        }

        private static string FindJavaFolderWithExe(string parentDir, bool allowGenericJdkFallback)
        {
            if (!Directory.Exists(parentDir))
            {
                return null;
            }

            string[] dirs = Directory.GetDirectories(parentDir);
            string[] patterns = allowGenericJdkFallback
                ? new string[] { "jdk-21", "temurin", "jdk" }
                : new string[] { "jdk-21", "temurin" };

            for (int p = 0; p < patterns.Length; p++)
            {
                string pattern = patterns[p];
                for (int i = 0; i < dirs.Length; i++)
                {
                    string name = Path.GetFileName(dirs[i]);
                    if (!string.IsNullOrEmpty(name) && name.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        string javaExe = Path.Combine(dirs[i], Path.Combine("bin", "java.exe"));
                        if (File.Exists(javaExe))
                        {
                            return dirs[i];
                        }
                    }
                }
            }

            return null;
        }

        private static bool SetupTemurin21(string temurinZipPath, string downloadsDir, out string temurinName, out string temurinDestPath)
        {
            temurinName = null;
            temurinDestPath = null;

            string extractDir = Path.Combine(downloadsDir, "temurin21_extract");
            SafeDeleteDirectory(extractDir);

            try
            {
                NetClient.Log("Extracting Temurin21.zip...");
                if (!ExtractZipOverwrite(temurinZipPath, extractDir))
                {
                    return false;
                }

                string temurinFolder = FindJavaFolderWithExe(extractDir, true);
                if (string.IsNullOrEmpty(temurinFolder))
                {
                    NetClient.LogError("Could not find Temurin 21 folder inside extracted archive.");
                    return false;
                }

                string javaRoot = "C:\\Java";
                if (!Directory.Exists(javaRoot))
                {
                    Directory.CreateDirectory(javaRoot);
                }

                string folderName = Path.GetFileName(temurinFolder);
                string dest = Path.Combine(javaRoot, folderName);
                SafeDeleteDirectory(dest);

                MoveDirectoryWithFallback(temurinFolder, dest);

                string javaExe = Path.Combine(dest, "bin", "java.exe");
                if (!File.Exists(javaExe))
                {
                    NetClient.LogError("java.exe not found at: " + javaExe);
                    return false;
                }

                temurinName = folderName;
                temurinDestPath = dest;
                NetClient.Log("Temurin 21 installed at: " + dest);
                return true;
            }
            finally
            {
                SafeDeleteDirectory(extractDir);
            }
        }

        private static bool InstallVersions(string versionsZipPath, string downloadsDir)
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string minecraftDir = Path.Combine(appData, ".minecraft");
            if (!Directory.Exists(minecraftDir))
            {
                Directory.CreateDirectory(minecraftDir);
            }

            string extractDir = Path.Combine(downloadsDir, "versions_extract");
            SafeDeleteDirectory(extractDir);

            try
            {
                NetClient.Log("Extracting versions.zip...");
                if (!ExtractZipOverwrite(versionsZipPath, extractDir))
                {
                    return false;
                }

                string versionsFolder = FindFolderCaseInsensitive(extractDir, "versions");
                if (string.IsNullOrEmpty(versionsFolder))
                {
                    versionsFolder = extractDir;
                }

                string dest = Path.Combine(minecraftDir, "versions");
                SafeDeleteDirectory(dest);

                MoveDirectoryWithFallback(versionsFolder, dest);
                NetClient.Log("Versions installed at: " + dest);
                return true;
            }
            finally
            {
                SafeDeleteDirectory(extractDir);
            }
        }

        private static bool WriteJavaConfig(string repoDir, string javaName, string javaDestPath)
        {
            string sourceConfigPath = Path.Combine(Path.Combine(Path.Combine(repoDir, "src"), "TL1"), "minecraft_tlauncher_java_config.json");
            if (!File.Exists(sourceConfigPath))
            {
                NetClient.LogError("Missing config template: " + sourceConfigPath);
                return false;
            }

            try
            {
                string jsonText = File.ReadAllText(sourceConfigPath, Encoding.UTF8);
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = int.MaxValue;

                Dictionary<string, object> root = serializer.Deserialize<Dictionary<string, object>>(jsonText);
                if (root == null)
                {
                    NetClient.LogError("Failed to parse minecraft_tlauncher_java_config.json.");
                    return false;
                }

                if (!string.IsNullOrEmpty(javaName) && !string.IsNullOrEmpty(javaDestPath))
                {
                    object jvmObj;
                    if (root.TryGetValue("jvm", out jvmObj))
                    {
                        Dictionary<string, object> jvmDict = jvmObj as Dictionary<string, object>;
                        if (jvmDict != null)
                        {
                            object oneObj;
                            if (jvmDict.TryGetValue("1", out oneObj))
                            {
                                Dictionary<string, object> oneDict = oneObj as Dictionary<string, object>;
                                if (oneDict != null)
                                {
                                    oneDict["name"] = javaName;
                                    oneDict["path"] = javaDestPath;
                                }
                            }
                        }
                    }
                }

                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string tlauncherDir = Path.Combine(appData, ".tlauncher");
                if (!Directory.Exists(tlauncherDir))
                {
                    Directory.CreateDirectory(tlauncherDir);
                }

                string destConfigPath = Path.Combine(tlauncherDir, "minecraft_tlauncher_java_config.json");
                string serialized = serializer.Serialize(root);
                File.WriteAllText(destConfigPath, serialized, new UTF8Encoding(false));
                NetClient.Log("Java config written to: " + destConfigPath);
                ConfigureTlauncherProperties();
                return true;
            }
            catch (Exception ex)
            {
                NetClient.LogError("Failed to write Java config: " + ex.Message);
                return false;
            }
        }

        private static void ConfigureTlauncherProperties()
        {
            try
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string tlauncherDir = Path.Combine(appData, ".tlauncher");
                if (!Directory.Exists(tlauncherDir))
                {
                    Directory.CreateDirectory(tlauncherDir);
                }

                string v2Path = Path.Combine(tlauncherDir, "tlauncher-2.0.properties");
                UpdateTlauncherPropertiesFile(v2Path);

                string legacyPath = Path.Combine(tlauncherDir, "tlauncher.properties");
                if (File.Exists(legacyPath))
                {
                    UpdateTlauncherPropertiesFile(legacyPath);
                }
            }
            catch (Exception ex)
            {
                NetClient.Log("[WARN] Failed to configure TLauncher properties: " + ex.Message);
            }
        }

        private static void UpdateTlauncherPropertiesFile(string filePath)
        {
            List<string> lines = new List<string>();
            bool foundJavaSelected = false;
            bool foundLanguage = false;
            bool foundRam3 = false;

            if (File.Exists(filePath))
            {
                string[] existingLines = File.ReadAllLines(filePath, Encoding.UTF8);
                for (int i = 0; i < existingLines.Length; i++)
                {
                    string line = existingLines[i];
                    string trimmed = line.TrimStart();
                    if (!trimmed.StartsWith("#", StringComparison.Ordinal) && !trimmed.StartsWith("!", StringComparison.Ordinal))
                    {
                        if (IsPropertyLine(trimmed, "minecraft.java.selected"))
                        {
                            if (!foundJavaSelected)
                            {
                                lines.Add("minecraft.java.selected=1");
                                foundJavaSelected = true;
                            }
                            continue;
                        }
                        if (IsPropertyLine(trimmed, "minecraft.language"))
                        {
                            if (!foundLanguage)
                            {
                                lines.Add("minecraft.language=false");
                                foundLanguage = true;
                            }
                            continue;
                        }
                        if (IsPropertyLine(trimmed, "minecraft.memory.ram3"))
                        {
                            if (!foundRam3)
                            {
                                lines.Add("minecraft.memory.ram3=10240");
                                foundRam3 = true;
                            }
                            continue;
                        }
                    }
                    lines.Add(line);
                }
            }

            if (!foundJavaSelected)
            {
                lines.Add("minecraft.java.selected=1");
            }
            if (!foundLanguage)
            {
                lines.Add("minecraft.language=false");
            }
            if (!foundRam3)
            {
                lines.Add("minecraft.memory.ram3=10240");
            }

            string tmpPath = filePath + ".tmp";
            File.WriteAllLines(tmpPath, lines.ToArray(), new UTF8Encoding(false));
            NetClient.ReplaceFile(tmpPath, filePath);
            NetClient.Log("TLauncher properties configured: " + filePath);
        }

        private static bool IsPropertyLine(string trimmedLine, string key)
        {
            if (!trimmedLine.StartsWith(key, StringComparison.Ordinal))
            {
                return false;
            }
            if (trimmedLine.Length == key.Length)
            {
                return true;
            }
            char next = trimmedLine[key.Length];
            return next == '=' || next == ':' || next == ' ' || next == '\t';
        }

        private static bool RunTlauncherInstaller(string installerPath)
        {
            if (!File.Exists(installerPath))
            {
                NetClient.LogError("TLauncher installer not found: " + installerPath);
                return false;
            }

            NetClient.Log("Launching TLauncher installer (accept UAC prompt if shown)...");
            SHELLEXECUTEINFO sei = new SHELLEXECUTEINFO();
            sei.cbSize = Marshal.SizeOf(typeof(SHELLEXECUTEINFO));
            sei.fMask = SEE_MASK_NOCLOSEPROCESS;
            sei.hwnd = IntPtr.Zero;
            sei.lpVerb = "open";
            sei.lpFile = installerPath;
            sei.lpParameters = null;
            sei.lpDirectory = Path.GetDirectoryName(installerPath);
            sei.nShow = SW_SHOWNORMAL;

            if (!ShellExecuteEx(ref sei))
            {
                int err = Marshal.GetLastWin32Error();
                if (err == ERROR_CANCELLED)
                {
                    NetClient.LogError("TLauncher installer cancelled by user (ERROR_CANCELLED = 1223).");
                }
                else
                {
                    NetClient.LogError("ShellExecuteExW failed with Win32 error: " + err);
                }
                return false;
            }

            if (sei.hProcess != IntPtr.Zero)
            {
                try
                {
                    WaitForSingleObject(sei.hProcess, INFINITE);
                }
                finally
                {
                    CloseHandle(sei.hProcess);
                }
            }

            NetClient.Log("TLauncher installer exited.");
            return true;
        }

        private sealed class Tl1CheckResult
        {
            public bool HasJava21;
            public bool HasValidJavaJson;
            public bool HasVersionsAndPack;
            public bool HasTlauncher;

            public bool AllPassed
            {
                get { return HasJava21 && HasValidJavaJson && HasVersionsAndPack && HasTlauncher; }
            }
        }

        private static bool IsJavaConfigValid()
        {
            try
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (string.IsNullOrEmpty(appData))
                {
                    return false;
                }

                string javaConfigPath = Path.Combine(Path.Combine(appData, ".tlauncher"), "minecraft_tlauncher_java_config.json");
                if (!File.Exists(javaConfigPath))
                {
                    return false;
                }

                string jsonText = File.ReadAllText(javaConfigPath, Encoding.UTF8);
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = int.MaxValue;

                Dictionary<string, object> root = serializer.Deserialize<Dictionary<string, object>>(jsonText);
                if (root == null)
                {
                    return false;
                }

                object jvmObj;
                if (!root.TryGetValue("jvm", out jvmObj))
                {
                    return false;
                }

                Dictionary<string, object> jvmDict = jvmObj as Dictionary<string, object>;
                if (jvmDict == null)
                {
                    return false;
                }

                object oneObj;
                if (!jvmDict.TryGetValue("1", out oneObj))
                {
                    return false;
                }

                Dictionary<string, object> oneDict = oneObj as Dictionary<string, object>;
                if (oneDict == null)
                {
                    return false;
                }

                object nameObj;
                object pathObj;
                if (!oneDict.TryGetValue("name", out nameObj) || !oneDict.TryGetValue("path", out pathObj))
                {
                    return false;
                }

                string nameStr = nameObj as string;
                string pathStr = pathObj as string;
                if (string.IsNullOrEmpty(nameStr) || nameStr.Trim().Length == 0 || string.IsNullOrEmpty(pathStr))
                {
                    return false;
                }

                string javaExe = Path.Combine(pathStr, Path.Combine("bin", "java.exe"));
                return File.Exists(javaExe);
            }
            catch
            {
                return false;
            }
        }

        private static bool HasVersionsWithPack()
        {
            try
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (string.IsNullOrEmpty(appData))
                {
                    return false;
                }

                string versionsDir = Path.Combine(Path.Combine(appData, ".minecraft"), "versions");
                if (!Directory.Exists(versionsDir))
                {
                    return false;
                }

                return Directory.GetDirectories(versionsDir).Length > 0;
            }
            catch
            {
                return false;
            }
        }

        private static Tl1CheckResult VerifyTl1Outputs()
        {
            Tl1CheckResult result = new Tl1CheckResult();
            result.HasJava21 = FindJavaFolderWithExe("C:\\Java", false) != null;
            result.HasValidJavaJson = IsJavaConfigValid();
            result.HasVersionsAndPack = HasVersionsWithPack();
            result.HasTlauncher = IsTlauncherInstalled();

            NetClient.Log((result.HasJava21 ? "[PASS] " : "[FAIL] ") + "Java 21 (C:\\Java)");
            NetClient.Log((result.HasValidJavaJson ? "[PASS] " : "[FAIL] ") + "Java config (minecraft_tlauncher_java_config.json)");
            NetClient.Log((result.HasVersionsAndPack ? "[PASS] " : "[FAIL] ") + "Minecraft versions (%APPDATA%\\.minecraft\\versions)");
            NetClient.Log((result.HasTlauncher ? "[PASS] " : "[FAIL] ") + "TLauncher (TLauncher.exe / tlauncher*.properties)");

            return result;
        }

        private static bool IsTlauncherInstalled()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            List<string> markerPaths = new List<string>();
            if (!string.IsNullOrEmpty(appData))
            {
                markerPaths.Add(Path.Combine(Path.Combine(appData, ".minecraft"), "TLauncher.exe"));
                string appDataTl = Path.Combine(appData, ".tlauncher");
                markerPaths.Add(Path.Combine(appDataTl, "TLauncher.exe"));
                markerPaths.Add(Path.Combine(appDataTl, "tlauncher.properties"));
                markerPaths.Add(Path.Combine(appDataTl, "tlauncher-2.0.properties"));
            }
            if (!string.IsNullOrEmpty(localAppData))
            {
                string localTl = Path.Combine(localAppData, ".tlauncher");
                markerPaths.Add(Path.Combine(localTl, "TLauncher.exe"));
                markerPaths.Add(Path.Combine(localTl, "tlauncher.properties"));
                markerPaths.Add(Path.Combine(localTl, "tlauncher-2.0.properties"));
            }

            for (int i = 0; i < markerPaths.Count; i++)
            {
                if (File.Exists(markerPaths[i]))
                {
                    return true;
                }
            }

            return false;
        }

        private static async Task<bool> DownloadWithSemaphoreAsync(
            SemaphoreSlim sem,
            CancellationToken token,
            string label,
            string url,
            string destPath,
            int timeoutSeconds)
        {
            await sem.WaitAsync(token).ConfigureAwait(false);
            try
            {
                NetClient.Log("Downloading " + label + "...");
                bool ok = await NetClient.DownloadFileAsync(url, destPath, timeoutSeconds, token).ConfigureAwait(false);
                if (ok)
                {
                    NetClient.Log("Downloaded " + label + ".");
                }
                return ok;
            }
            finally
            {
                sem.Release();
            }
        }

        private static bool RunFullInstall(string repoDir)
        {
            string downloadsDir = ResolveDownloadsDir();
            NetClient.Log("Using Downloads directory: " + downloadsDir);

            string tlauncherPath = Path.Combine(downloadsDir, "Tlauncher-Installer-1.9.5.1.exe");
            string temurinZipPath = Path.Combine(downloadsDir, "Temurin21.zip");
            string versionsZipPath = Path.Combine(downloadsDir, "versions.zip");

            string temurinName = null;
            string temurinDestPath = null;

            using (SemaphoreSlim sem = new SemaphoreSlim(3, 3))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                Task<bool> tlauncherTask = Task.Run(delegate
                {
                    return DownloadWithSemaphoreAsync(sem, cts.Token, "Tlauncher-Installer-1.9.5.1.exe", TlauncherUrl, tlauncherPath, 300);
                });

                Task<bool> temurinTask = Task.Run(async delegate
                {
                    bool dlOk = await DownloadWithSemaphoreAsync(sem, cts.Token, "Temurin21.zip", Temurin21Url, temurinZipPath, 600).ConfigureAwait(false);
                    if (!dlOk)
                    {
                        return false;
                    }

                    string name;
                    string destPath;
                    bool setupOk = SetupTemurin21(temurinZipPath, downloadsDir, out name, out destPath);
                    if (setupOk)
                    {
                        temurinName = name;
                        temurinDestPath = destPath;
                    }
                    return setupOk;
                });

                Task<bool> versionsTask = Task.Run(delegate
                {
                    return DownloadWithSemaphoreAsync(sem, cts.Token, "versions.zip", VersionsUrl, versionsZipPath, 600);
                });

                bool[] results = Task.WhenAll(tlauncherTask, temurinTask, versionsTask).GetAwaiter().GetResult();
                if (!results[0] || !results[1] || !results[2])
                {
                    NetClient.LogError("TL1 parallel download/setup stage failed.");
                    return false;
                }
            }

            if (!InstallVersions(versionsZipPath, downloadsDir))
            {
                return false;
            }

            if (!WriteJavaConfig(repoDir, temurinName, temurinDestPath))
            {
                return false;
            }

            if (!RunTlauncherInstaller(tlauncherPath))
            {
                return false;
            }

            if (!WriteJavaConfig(repoDir, temurinName, temurinDestPath))
            {
                return false;
            }

            NetClient.Log("TL1 setup completed successfully.");
            return true;
        }

        private static bool DownloadAndInstallAssets(
            string downloadsDir,
            bool needTemurin,
            bool needVersions,
            out string temurinName,
            out string temurinDestPath)
        {
            temurinName = null;
            temurinDestPath = null;

            if (!needTemurin && !needVersions)
            {
                return true;
            }

            string temurinZipPath = Path.Combine(downloadsDir, "Temurin21.zip");
            string versionsZipPath = Path.Combine(downloadsDir, "versions.zip");

            string extractedName = null;
            string extractedDestPath = null;

            using (SemaphoreSlim sem = new SemaphoreSlim(2, 2))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                List<Task<bool>> tasks = new List<Task<bool>>();

                if (needTemurin)
                {
                    tasks.Add(Task.Run(async delegate
                    {
                        bool dlOk = await DownloadWithSemaphoreAsync(sem, cts.Token, "Temurin21.zip", Temurin21Url, temurinZipPath, 600).ConfigureAwait(false);
                        if (!dlOk)
                        {
                            return false;
                        }

                        string name;
                        string destPath;
                        bool setupOk = SetupTemurin21(temurinZipPath, downloadsDir, out name, out destPath);
                        if (setupOk)
                        {
                            extractedName = name;
                            extractedDestPath = destPath;
                        }
                        return setupOk;
                    }));
                }

                if (needVersions)
                {
                    tasks.Add(Task.Run(delegate
                    {
                        return DownloadWithSemaphoreAsync(sem, cts.Token, "versions.zip", VersionsUrl, versionsZipPath, 600);
                    }));
                }

                bool[] results = Task.WhenAll(tasks.ToArray()).GetAwaiter().GetResult();
                for (int i = 0; i < results.Length; i++)
                {
                    if (!results[i])
                    {
                        NetClient.LogError("TL1 asset download/setup failed.");
                        return false;
                    }
                }
            }

            temurinName = extractedName;
            temurinDestPath = extractedDestPath;

            if (needVersions)
            {
                if (!InstallVersions(versionsZipPath, downloadsDir))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool RunReinstallJavaAndVersions(string repoDir)
        {
            string downloadsDir = ResolveDownloadsDir();
            NetClient.Log("Using Downloads directory: " + downloadsDir);

            string temurinName;
            string temurinDestPath;
            if (!DownloadAndInstallAssets(downloadsDir, true, true, out temurinName, out temurinDestPath))
            {
                return false;
            }

            if (!WriteJavaConfig(repoDir, temurinName, temurinDestPath))
            {
                return false;
            }

            NetClient.Log("TL1 Java and versions reinstall completed successfully.");
            return true;
        }

        private static bool RunRepairBranch(string repoDir, Tl1CheckResult result)
        {
            bool needTemurin = !result.HasJava21;
            bool needVersions = !result.HasVersionsAndPack;

            string temurinName = null;
            string temurinDestPath = null;

            if (needTemurin || needVersions)
            {
                string downloadsDir = ResolveDownloadsDir();
                NetClient.Log("Using Downloads directory: " + downloadsDir);

                if (!DownloadAndInstallAssets(downloadsDir, needTemurin, needVersions, out temurinName, out temurinDestPath))
                {
                    return false;
                }
            }

            if (!result.HasValidJavaJson || needTemurin)
            {
                if (string.IsNullOrEmpty(temurinName) || string.IsNullOrEmpty(temurinDestPath))
                {
                    string existingTemurinDir = FindJavaFolderWithExe("C:\\Java", false);
                    if (string.IsNullOrEmpty(existingTemurinDir))
                    {
                        NetClient.LogError("Could not find Java 21 in C:\\Java to repair Java config.");
                        return false;
                    }

                    temurinName = Path.GetFileName(existingTemurinDir);
                    temurinDestPath = existingTemurinDir;
                }

                if (!WriteJavaConfig(repoDir, temurinName, temurinDestPath))
                {
                    return false;
                }
            }

            NetClient.Log("TL1 repair completed successfully.");
            return true;
        }

        public static int Run(string repoDir)
        {
            Tl1CheckResult result = VerifyTl1Outputs();

            if (result.AllPassed)
            {
                if (Console.IsInputRedirected)
                {
                    return 0;
                }

                while (true)
                {
                    Console.WriteLine();
                    Console.WriteLine("Tat ca kiem tra TL1 deu dat.");
                    Console.WriteLine("1. Vao thang chon Host (bo qua cai dat)");
                    Console.WriteLine("2. Cai lai Java + versions");
                    Console.Write("Chon (1-2): ");

                    string choice = Console.ReadLine();
                    if (choice == null)
                    {
                        return 0;
                    }

                    choice = choice.Trim();
                    if (choice == "1")
                    {
                        Tl1HostSwitcher.RunInteractive();
                        return 0;
                    }

                    if (choice == "2")
                    {
                        if (!RunReinstallJavaAndVersions(repoDir))
                        {
                            return 1;
                        }

                        Tl1HostSwitcher.RunInteractive();
                        return 0;
                    }

                    NetClient.Log("Lua chon khong hop le. Vui long nhap 1 hoac 2.");
                }
            }

            if (!result.HasTlauncher)
            {
                if (!RunFullInstall(repoDir))
                {
                    return 1;
                }

                Tl1HostSwitcher.RunInteractive();
                return 0;
            }

            if (!RunRepairBranch(repoDir, result))
            {
                return 1;
            }

            Tl1HostSwitcher.RunInteractive();
            return 0;
        }
    }
}
