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
        private const string GraalVmUrl = "https://drive.google.com/uc?export=download&id=1xrxfMiLBWOS2ptPOnUClHrNXOuozid_a";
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

        private static bool SetupGraalVm(string graalvmZipPath, string downloadsDir, out string graalvmName, out string graalvmDestPath)
        {
            graalvmName = null;
            graalvmDestPath = null;

            string extractDir = Path.Combine(downloadsDir, "graalvm_extract");
            SafeDeleteDirectory(extractDir);

            try
            {
                NetClient.Log("Extracting GraalVM.zip...");
                if (!ExtractZipOverwrite(graalvmZipPath, extractDir))
                {
                    return false;
                }

                string graalvmFolder = FindFolderCaseInsensitive(extractDir, "graalvm");
                if (string.IsNullOrEmpty(graalvmFolder))
                {
                    NetClient.LogError("Could not find graalvm folder inside extracted archive.");
                    return false;
                }

                string javaRoot = "C:\\Java";
                if (!Directory.Exists(javaRoot))
                {
                    Directory.CreateDirectory(javaRoot);
                }

                string folderName = Path.GetFileName(graalvmFolder);
                string dest = Path.Combine(javaRoot, folderName);
                SafeDeleteDirectory(dest);

                MoveDirectoryWithFallback(graalvmFolder, dest);

                string javaExe = Path.Combine(dest, "bin", "java.exe");
                if (!File.Exists(javaExe))
                {
                    NetClient.LogError("java.exe not found at: " + javaExe);
                    return false;
                }

                graalvmName = folderName;
                graalvmDestPath = dest;
                NetClient.Log("GraalVM installed at: " + dest);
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

        private static bool WriteJavaConfig(string repoDir, string graalvmName, string graalvmDestPath)
        {
            string sourceConfigPath = Path.Combine(Path.Combine(repoDir, "TL1"), "minecraft_tlauncher_java_config.json");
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

                if (!string.IsNullOrEmpty(graalvmName) && !string.IsNullOrEmpty(graalvmDestPath))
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
                                    oneDict["name"] = graalvmName;
                                    oneDict["path"] = graalvmDestPath;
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
                return true;
            }
            catch (Exception ex)
            {
                NetClient.LogError("Failed to write Java config: " + ex.Message);
                return false;
            }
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

        private static int RunFullInstall(string repoDir)
        {
            string downloadsDir = ResolveDownloadsDir();
            NetClient.Log("Using Downloads directory: " + downloadsDir);

            string tlauncherPath = Path.Combine(downloadsDir, "Tlauncher-Installer-1.9.5.1.exe");
            string graalvmZipPath = Path.Combine(downloadsDir, "GraalVM.zip");
            string versionsZipPath = Path.Combine(downloadsDir, "versions.zip");

            string graalvmName = null;
            string graalvmDestPath = null;

            using (SemaphoreSlim sem = new SemaphoreSlim(3, 3))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                Task<bool> tlauncherTask = Task.Run(delegate
                {
                    return DownloadWithSemaphoreAsync(sem, cts.Token, "Tlauncher-Installer-1.9.5.1.exe", TlauncherUrl, tlauncherPath, 300);
                });

                Task<bool> graalvmTask = Task.Run(async delegate
                {
                    bool dlOk = await DownloadWithSemaphoreAsync(sem, cts.Token, "GraalVM.zip", GraalVmUrl, graalvmZipPath, 600).ConfigureAwait(false);
                    if (!dlOk)
                    {
                        return false;
                    }

                    string name;
                    string destPath;
                    bool setupOk = SetupGraalVm(graalvmZipPath, downloadsDir, out name, out destPath);
                    if (setupOk)
                    {
                        graalvmName = name;
                        graalvmDestPath = destPath;
                    }
                    return setupOk;
                });

                Task<bool> versionsTask = Task.Run(delegate
                {
                    return DownloadWithSemaphoreAsync(sem, cts.Token, "versions.zip", VersionsUrl, versionsZipPath, 600);
                });

                bool[] results = Task.WhenAll(tlauncherTask, graalvmTask, versionsTask).GetAwaiter().GetResult();
                if (!results[0] || !results[1] || !results[2])
                {
                    NetClient.LogError("TL1 parallel download/setup stage failed.");
                    return 1;
                }
            }

            if (!InstallVersions(versionsZipPath, downloadsDir))
            {
                return 1;
            }

            if (!WriteJavaConfig(repoDir, graalvmName, graalvmDestPath))
            {
                return 1;
            }

            if (!RunTlauncherInstaller(tlauncherPath))
            {
                return 1;
            }

            if (!WriteJavaConfig(repoDir, graalvmName, graalvmDestPath))
            {
                return 1;
            }

            NetClient.Log("TL1 setup completed successfully.");
            return 0;
        }

        private static int RunReinstallVersionsBranch(string repoDir)
        {
            string existingGraalVmDir = FindFolderCaseInsensitive("C:\\Java", "graalvm");
            bool hasValidGraalVm = false;
            string graalvmName = null;
            string graalvmDestPath = null;

            if (!string.IsNullOrEmpty(existingGraalVmDir))
            {
                string javaExe = Path.Combine(existingGraalVmDir, Path.Combine("bin", "java.exe"));
                if (File.Exists(javaExe))
                {
                    hasValidGraalVm = true;
                    graalvmName = Path.GetFileName(existingGraalVmDir);
                    graalvmDestPath = existingGraalVmDir;
                    NetClient.Log("Found existing GraalVM at: " + existingGraalVmDir);
                }
            }

            string downloadsDir = ResolveDownloadsDir();
            NetClient.Log("Using Downloads directory: " + downloadsDir);

            string graalvmZipPath = Path.Combine(downloadsDir, "GraalVM.zip");
            string versionsZipPath = Path.Combine(downloadsDir, "versions.zip");

            if (!hasValidGraalVm)
            {
                using (SemaphoreSlim sem = new SemaphoreSlim(2, 2))
                using (CancellationTokenSource cts = new CancellationTokenSource())
                {
                    Task<bool> graalvmTask = Task.Run(async delegate
                    {
                        bool dlOk = await DownloadWithSemaphoreAsync(sem, cts.Token, "GraalVM.zip", GraalVmUrl, graalvmZipPath, 600).ConfigureAwait(false);
                        if (!dlOk)
                        {
                            return false;
                        }

                        string name;
                        string destPath;
                        bool setupOk = SetupGraalVm(graalvmZipPath, downloadsDir, out name, out destPath);
                        if (setupOk)
                        {
                            graalvmName = name;
                            graalvmDestPath = destPath;
                        }
                        return setupOk;
                    });

                    Task<bool> versionsTask = Task.Run(delegate
                    {
                        return DownloadWithSemaphoreAsync(sem, cts.Token, "versions.zip", VersionsUrl, versionsZipPath, 600);
                    });

                    bool[] results = Task.WhenAll(graalvmTask, versionsTask).GetAwaiter().GetResult();
                    if (!results[0] || !results[1])
                    {
                        NetClient.LogError("TL1 versions/GraalVM download/setup failed.");
                        return 1;
                    }
                }
            }
            else
            {
                NetClient.Log("Downloading versions.zip...");
                bool dlOk = NetClient.DownloadFileAsync(VersionsUrl, versionsZipPath, 600, CancellationToken.None).GetAwaiter().GetResult();
                if (!dlOk)
                {
                    NetClient.LogError("Failed to download versions.zip.");
                    return 1;
                }
                NetClient.Log("Downloaded versions.zip.");
            }

            if (!InstallVersions(versionsZipPath, downloadsDir))
            {
                return 1;
            }

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string javaConfigPath = Path.Combine(Path.Combine(appData, ".tlauncher"), "minecraft_tlauncher_java_config.json");
            if (!File.Exists(javaConfigPath))
            {
                if (string.IsNullOrEmpty(graalvmName) || string.IsNullOrEmpty(graalvmDestPath))
                {
                    string resolvedGraalVm = FindFolderCaseInsensitive("C:\\Java", "graalvm");
                    if (!string.IsNullOrEmpty(resolvedGraalVm) && File.Exists(Path.Combine(resolvedGraalVm, Path.Combine("bin", "java.exe"))))
                    {
                        graalvmName = Path.GetFileName(resolvedGraalVm);
                        graalvmDestPath = resolvedGraalVm;
                    }
                }

                if (!WriteJavaConfig(repoDir, graalvmName, graalvmDestPath))
                {
                    return 1;
                }
            }
            else
            {
                NetClient.Log("Existing Java config found, skipping WriteJavaConfig.");
            }

            NetClient.Log("TL1 versions reinstall completed successfully.");
            return 0;
        }

        public static int Run(string repoDir)
        {
            if (!IsTlauncherInstalled())
            {
                int fullResult = RunFullInstall(repoDir);
                if (fullResult != 0)
                {
                    return fullResult;
                }

                Tl1HostSwitcher.RunInteractive();
                return 0;
            }

            if (Console.IsInputRedirected)
            {
                return RunReinstallVersionsBranch(repoDir);
            }

            while (true)
            {
                Console.WriteLine();
                Console.WriteLine("TLauncher da duoc cai dat.");
                Console.WriteLine("1. Cai lai versions.zip va chon Host");
                Console.WriteLine("2. Chi quet va chon Host");
                Console.Write("Chon (1-2): ");

                string choice = Console.ReadLine();
                if (choice == null)
                {
                    return 0;
                }

                choice = choice.Trim();
                if (choice == "1")
                {
                    int branchResult = RunReinstallVersionsBranch(repoDir);
                    if (branchResult != 0)
                    {
                        return branchResult;
                    }

                    Tl1HostSwitcher.RunInteractive();
                    return 0;
                }

                if (choice == "2")
                {
                    Tl1HostSwitcher.RunInteractive();
                    return 0;
                }

                NetClient.Log("Lua chon khong hop le. Vui long nhap 1 hoac 2.");
            }
        }
    }
}
