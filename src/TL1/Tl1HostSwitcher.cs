namespace Amib
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.IO.Compression;
    using System.Security.Cryptography;
    using System.Text;
    using System.Web.Script.Serialization;

    public static class Tl1HostSwitcher
    {
        private const byte TagEnd = 0;
        private const byte TagByte = 1;
        private const byte TagShort = 2;
        private const byte TagInt = 3;
        private const byte TagLong = 4;
        private const byte TagFloat = 5;
        private const byte TagDouble = 6;
        private const byte TagByteArray = 7;
        private const byte TagString = 8;
        private const byte TagList = 9;
        private const byte TagCompound = 10;
        private const byte TagIntArray = 11;
        private const byte TagLongArray = 12;

        private sealed class NbtTag
        {
            public byte Type;
            public string Name;
            public object Value;

            public NbtTag(byte type, string name, object value)
            {
                Type = type;
                Name = name;
                Value = value;
            }
        }

        private sealed class NbtList
        {
            public byte ElementType;
            public List<object> Items;

            public NbtList(byte elementType, List<object> items)
            {
                ElementType = elementType;
                Items = items;
            }
        }

        private sealed class NbtCompound
        {
            public readonly List<NbtTag> Tags = new List<NbtTag>();

            public NbtTag GetTag(string name)
            {
                for (int i = 0; i < Tags.Count; i++)
                {
                    if (string.Equals(Tags[i].Name, name, StringComparison.Ordinal))
                    {
                        return Tags[i];
                    }
                }
                return null;
            }

            public void SetTag(string name, NbtTag tag)
            {
                tag.Name = name;
                for (int i = 0; i < Tags.Count; i++)
                {
                    if (string.Equals(Tags[i].Name, name, StringComparison.Ordinal))
                    {
                        Tags[i] = tag;
                        return;
                    }
                }
                Tags.Add(tag);
            }

            public bool RemoveTag(string name)
            {
                for (int i = 0; i < Tags.Count; i++)
                {
                    if (string.Equals(Tags[i].Name, name, StringComparison.Ordinal))
                    {
                        Tags.RemoveAt(i);
                        return true;
                    }
                }
                return false;
            }
        }

        private sealed class WorldEntry
        {
            public string WorldDir;
            public string GameDir;
            public string DisplayName;
        }

        private sealed class PlayerEntry
        {
            public string Uuid;
            public string Name;
            public bool IsCurrentHost;
        }

        private sealed class TlauncherAccount
        {
            public string Username;
            public string Uuid;
            public bool IsSelected;
        }

        public static void RunInteractive()
        {
            if (Console.IsInputRedirected)
            {
                NetClient.Log("[INFO] Input redirected, bo qua chon Host.");
                return;
            }

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(appData))
            {
                NetClient.Log("[INFO] Khong tim thay thu muc APPDATA, bo qua chon Host.");
                return;
            }

            string minecraftDir = Path.Combine(appData, ".minecraft");
            if (!Directory.Exists(minecraftDir))
            {
                NetClient.Log("[INFO] Khong tim thay thu muc .minecraft, bo qua chon Host.");
                return;
            }

            List<WorldEntry> worlds = DiscoverWorlds(minecraftDir);
            if (worlds.Count == 0)
            {
                NetClient.Log("[INFO] Khong tim thay world nao co level.dat.");
                return;
            }

            WorldEntry selectedWorld = SelectWorld(worlds);
            if (selectedWorld == null)
            {
                return;
            }

            string levelDatPath = Path.Combine(selectedWorld.WorldDir, "level.dat");
            NbtTag levelRoot;
            try
            {
                levelRoot = ReadNbtGzip(levelDatPath);
            }
            catch (Exception ex)
            {
                NetClient.LogError("Khong the doc level.dat: " + ex.Message);
                return;
            }

            NbtCompound rootCompound = levelRoot.Value as NbtCompound;
            NbtTag dataTag = rootCompound != null ? rootCompound.GetTag("Data") : null;
            NbtCompound dataCompound = dataTag != null ? dataTag.Value as NbtCompound : null;
            NbtTag playerTag = dataCompound != null ? dataCompound.GetTag("Player") : null;
            NbtCompound playerCompound = playerTag != null ? playerTag.Value as NbtCompound : null;

            if (dataCompound == null)
            {
                NetClient.LogError("level.dat thieu cau truc Data.");
                return;
            }

            string currentHostUuid = ExtractUuidFromPlayerCompound(playerCompound);
            Dictionary<string, string> uuidToName = LoadUsernameCaches(selectedWorld.GameDir);
            List<PlayerEntry> players = DiscoverPlayers(selectedWorld.WorldDir, currentHostUuid, uuidToName);

            RunHostSelectionLoop(appData, selectedWorld, levelDatPath, levelRoot, dataCompound, playerCompound, currentHostUuid, players, uuidToName);
        }

        private static List<WorldEntry> DiscoverWorlds(string minecraftDir)
        {
            List<WorldEntry> worlds = new List<WorldEntry>();
            HashSet<string> seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string versionsDir = Path.Combine(minecraftDir, "versions");
            if (Directory.Exists(versionsDir))
            {
                string[] packDirs = SafeGetDirectories(versionsDir);
                for (int i = 0; i < packDirs.Length; i++)
                {
                    string packDir = packDirs[i];
                    string packName = Path.GetFileName(packDir);
                    string savesDir = Path.Combine(packDir, "saves");
                    if (!Directory.Exists(savesDir))
                    {
                        continue;
                    }

                    string[] worldDirs = SafeGetDirectories(savesDir);
                    for (int j = 0; j < worldDirs.Length; j++)
                    {
                        string worldDir = worldDirs[j];
                        if (File.Exists(Path.Combine(worldDir, "level.dat")) && seenDirs.Add(worldDir))
                        {
                            WorldEntry entry = new WorldEntry();
                            entry.WorldDir = worldDir;
                            entry.GameDir = packDir;
                            entry.DisplayName = packName + " / " + Path.GetFileName(worldDir);
                            worlds.Add(entry);
                        }
                    }
                }
            }

            string rootSavesDir = Path.Combine(minecraftDir, "saves");
            if (Directory.Exists(rootSavesDir))
            {
                string[] worldDirs = SafeGetDirectories(rootSavesDir);
                for (int i = 0; i < worldDirs.Length; i++)
                {
                    string worldDir = worldDirs[i];
                    if (File.Exists(Path.Combine(worldDir, "level.dat")) && seenDirs.Add(worldDir))
                    {
                        WorldEntry entry = new WorldEntry();
                        entry.WorldDir = worldDir;
                        entry.GameDir = minecraftDir;
                        entry.DisplayName = Path.GetFileName(worldDir);
                        worlds.Add(entry);
                    }
                }
            }

            return worlds;
        }

        private static WorldEntry SelectWorld(List<WorldEntry> worlds)
        {
            if (worlds.Count == 1)
            {
                NetClient.Log("[INFO] Tu dong chon world: " + worlds[0].DisplayName);
                return worlds[0];
            }

            while (true)
            {
                NetClient.Log("");
                NetClient.Log("Danh sach world:");
                for (int i = 0; i < worlds.Count; i++)
                {
                    NetClient.Log(string.Format(CultureInfo.InvariantCulture, "  {0:D2}: {1}", i + 1, worlds[i].DisplayName));
                }
                NetClient.Log("  00: Bo qua");
                Console.Write("Chon world: ");

                string line = Console.ReadLine();
                if (line == null)
                {
                    return null;
                }

                int choice;
                if (!int.TryParse(line.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out choice) ||
                    choice < 0 || choice > worlds.Count)
                {
                    NetClient.Log("Lua chon khong hop le.");
                    continue;
                }

                if (choice == 0)
                {
                    return null;
                }

                return worlds[choice - 1];
            }
        }

        private static List<PlayerEntry> DiscoverPlayers(
            string worldDir,
            string currentHostUuid,
            Dictionary<string, string> uuidToName)
        {
            List<PlayerEntry> players = new List<PlayerEntry>();
            HashSet<string> seenUuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrEmpty(currentHostUuid) && seenUuids.Add(currentHostUuid))
            {
                PlayerEntry hostEntry = new PlayerEntry();
                hostEntry.Uuid = currentHostUuid;
                hostEntry.Name = ResolvePlayerName(currentHostUuid, uuidToName);
                hostEntry.IsCurrentHost = true;
                players.Add(hostEntry);
            }

            string playerdataDir = Path.Combine(worldDir, "playerdata");
            if (Directory.Exists(playerdataDir))
            {
                string[] files;
                try
                {
                    files = Directory.GetFiles(playerdataDir, "*.dat");
                }
                catch
                {
                    files = new string[0];
                }

                Array.Sort(files, StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < files.Length; i++)
                {
                    string filePath = files[i];
                    string fileName = Path.GetFileName(filePath);
                    if (string.IsNullOrEmpty(fileName) ||
                        !fileName.EndsWith(".dat", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string baseName = Path.GetFileNameWithoutExtension(filePath);
                    if (string.IsNullOrEmpty(baseName) || baseName.Length != 36)
                    {
                        continue;
                    }

                    string normalized = NormalizeUuid(baseName);
                    if (normalized == null || !seenUuids.Add(normalized))
                    {
                        continue;
                    }

                    PlayerEntry entry = new PlayerEntry();
                    entry.Uuid = normalized;
                    entry.Name = ResolvePlayerName(normalized, uuidToName);
                    entry.IsCurrentHost = false;
                    players.Add(entry);
                }
            }

            return players;
        }

        private static string ResolvePlayerName(string uuid, Dictionary<string, string> uuidToName)
        {
            string name;
            if (uuidToName != null && uuidToName.TryGetValue(uuid, out name) && !string.IsNullOrEmpty(name))
            {
                return name;
            }
            return "Unknown";
        }

        private static Dictionary<string, string> LoadUsernameCaches(string gameDir)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(gameDir))
            {
                return result;
            }

            JavaScriptSerializer serializer = new JavaScriptSerializer();

            string usercachePath = Path.Combine(gameDir, "usercache.json");
            if (File.Exists(usercachePath))
            {
                try
                {
                    string json = File.ReadAllText(usercachePath, Encoding.UTF8);
                    object parsed = serializer.DeserializeObject(json);
                    IEnumerable items = parsed as IEnumerable;
                    if (items != null)
                    {
                        foreach (object item in items)
                        {
                            Dictionary<string, object> dict = item as Dictionary<string, object>;
                            if (dict == null)
                            {
                                continue;
                            }

                            object uuidObj;
                            object nameObj;
                            if (dict.TryGetValue("uuid", out uuidObj) && dict.TryGetValue("name", out nameObj))
                            {
                                string normalized = NormalizeUuid(uuidObj as string);
                                string name = nameObj as string;
                                if (normalized != null && !string.IsNullOrEmpty(name))
                                {
                                    result[normalized] = name;
                                }
                            }
                        }
                    }
                }
                catch
                {
                }
            }

            string usernamecachePath = Path.Combine(gameDir, "usernamecache.json");
            if (File.Exists(usernamecachePath))
            {
                try
                {
                    string json = File.ReadAllText(usernamecachePath, Encoding.UTF8);
                    Dictionary<string, object> dict = serializer.DeserializeObject(json) as Dictionary<string, object>;
                    if (dict != null)
                    {
                        foreach (KeyValuePair<string, object> kv in dict)
                        {
                            string normalized = NormalizeUuid(kv.Key);
                            string name = kv.Value as string;
                            if (normalized != null && !string.IsNullOrEmpty(name) && !result.ContainsKey(normalized))
                            {
                                result[normalized] = name;
                            }
                        }
                    }
                }
                catch
                {
                }
            }

            return result;
        }

        private static void RunHostSelectionLoop(
            string appData,
            WorldEntry selectedWorld,
            string levelDatPath,
            NbtTag levelRoot,
            NbtCompound dataCompound,
            NbtCompound playerCompound,
            string currentHostUuid,
            List<PlayerEntry> players,
            Dictionary<string, string> uuidToName)
        {
            while (true)
            {
                bool eof;
                bool wantHost = PromptYesNo("Ban co muon mo Host khong? (Y/N): ", out eof);
                if (eof)
                {
                    return;
                }

                if (!wantHost)
                {
                    bool confirmSkip = PromptYesNo("Ban chac chan bo qua mo Host? (Co/Khong): ", out eof);
                    if (eof || confirmSkip)
                    {
                        return;
                    }
                    continue;
                }

                while (true)
                {
                    NetClient.Log("");
                    NetClient.Log("Danh sach nguoi choi trong world (" + selectedWorld.DisplayName + "):");
                    for (int i = 0; i < players.Count; i++)
                    {
                        PlayerEntry p = players[i];
                        string suffix = p.IsCurrentHost ? " [Dang la Host]" : "";
                        NetClient.Log(string.Format(
                            CultureInfo.InvariantCulture,
                            "  {0:D2}: {1} ({2}){3}",
                            i + 1,
                            p.Name,
                            p.Uuid,
                            suffix));
                    }
                    int newHostChoice = players.Count + 1;
                    NetClient.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "  {0:D2}: Tao ho so Host moi (nguoi choi moi chua tung vao world)",
                        newHostChoice));
                    NetClient.Log("  00: Quay lai / Bo qua");
                    Console.Write("Chon so thu tu Host: ");

                    string line = Console.ReadLine();
                    if (line == null)
                    {
                        return;
                    }

                    int choice;
                    if (!int.TryParse(line.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out choice) ||
                        choice < 0 || choice > newHostChoice)
                    {
                        NetClient.Log("Lua chon khong hop le.");
                        continue;
                    }

                    if (choice == 0)
                    {
                        bool confirmCancel = PromptYesNo("Ban chac chan bo qua mo Host? (Co/Khong): ", out eof);
                        if (eof || confirmCancel)
                        {
                            return;
                        }
                        break;
                    }

                    if (choice == newHostChoice)
                    {
                        if (HandleNewHostSelection(
                            appData,
                            selectedWorld,
                            levelDatPath,
                            levelRoot,
                            dataCompound,
                            playerCompound,
                            currentHostUuid,
                            uuidToName))
                        {
                            return;
                        }
                        continue;
                    }

                    PlayerEntry selected = players[choice - 1];
                    string confirmMsg = string.Format(
                        CultureInfo.InvariantCulture,
                        "Xac nhan chuyen Host sang {0} ({1})? (Co/Khong): ",
                        selected.Name,
                        selected.Uuid);

                    bool confirmed = PromptYesNo(confirmMsg, out eof);
                    if (eof)
                    {
                        return;
                    }
                    if (!confirmed)
                    {
                        continue;
                    }

                    PerformHostSwap(
                        selectedWorld,
                        levelDatPath,
                        levelRoot,
                        dataCompound,
                        playerCompound,
                        currentHostUuid,
                        selected);
                    return;
                }
            }
        }

        private static bool HandleNewHostSelection(
            string appData,
            WorldEntry selectedWorld,
            string levelDatPath,
            NbtTag levelRoot,
            NbtCompound dataCompound,
            NbtCompound playerCompound,
            string currentHostUuid,
            Dictionary<string, string> uuidToName)
        {
            List<TlauncherAccount> tlauncherAccounts = LoadTlauncherAccounts(appData);
            TlauncherAccount activeAccount = DetectActiveTlauncherAccount(tlauncherAccounts);

            string username = null;
            string targetUuid = null;
            bool usedDetected = false;

            if (activeAccount != null && !string.IsNullOrEmpty(activeAccount.Username))
            {
                string detectedUuid = ResolveTargetUuid(activeAccount.Username, activeAccount.Uuid, tlauncherAccounts, uuidToName);
                bool eof;
                bool useDetected = PromptYesNo(
                    "Phat hien tai khoan TLauncher: " + activeAccount.Username + " (" + detectedUuid + "). Dung tai khoan nay? (Co/Khong): ",
                    out eof);
                if (eof)
                {
                    return true;
                }
                if (useDetected)
                {
                    username = activeAccount.Username;
                    targetUuid = detectedUuid;
                    usedDetected = true;
                }
            }

            if (!usedDetected)
            {
                while (true)
                {
                    Console.Write("Nhap ten nhan vat TLauncher cua ban: ");
                    string input = Console.ReadLine();
                    if (input == null)
                    {
                        return true;
                    }
                    input = input.Trim();
                    if (string.IsNullOrEmpty(input))
                    {
                        NetClient.Log("Ten nhan vat khong duoc de trong.");
                        continue;
                    }
                    username = input;
                    break;
                }

                targetUuid = ResolveTargetUuid(username, null, tlauncherAccounts, uuidToName);
            }

            string playerdataDir = Path.Combine(selectedWorld.WorldDir, "playerdata");
            string targetDatPath = Path.Combine(playerdataDir, targetUuid + ".dat");
            if (File.Exists(targetDatPath))
            {
                bool eof;
                bool confirmed = PromptYesNo(
                    "Ho so " + username + " (" + targetUuid + ") da ton tai. Chuyen Host sang ho so nay? (Co/Khong): ",
                    out eof);
                if (eof)
                {
                    return true;
                }
                if (!confirmed)
                {
                    return false;
                }

                PlayerEntry existingTarget = new PlayerEntry();
                existingTarget.Uuid = targetUuid;
                existingTarget.Name = username;
                existingTarget.IsCurrentHost = false;

                PerformHostSwap(
                    selectedWorld,
                    levelDatPath,
                    levelRoot,
                    dataCompound,
                    playerCompound,
                    currentHostUuid,
                    existingTarget);
                return true;
            }
            else
            {
                bool eof;
                bool confirmed = PromptYesNo(
                    "Xac nhan cat do Host cu va tao ho so moi cho " + username + " (" + targetUuid + ")? (Co/Khong): ",
                    out eof);
                if (eof)
                {
                    return true;
                }
                if (!confirmed)
                {
                    return false;
                }

                PerformNewHostSetup(
                    selectedWorld,
                    levelDatPath,
                    levelRoot,
                    dataCompound,
                    playerCompound,
                    currentHostUuid,
                    username,
                    targetUuid);
                return true;
            }
        }

        private static void PerformNewHostSetup(
            WorldEntry selectedWorld,
            string levelDatPath,
            NbtTag levelRoot,
            NbtCompound dataCompound,
            NbtCompound playerCompound,
            string currentHostUuid,
            string username,
            string targetUuid)
        {
            string playerdataDir = Path.Combine(selectedWorld.WorldDir, "playerdata");
            try
            {
                File.Copy(levelDatPath, levelDatPath + ".bak", true);

                if (playerCompound != null && !string.IsNullOrEmpty(currentHostUuid))
                {
                    Directory.CreateDirectory(playerdataDir);
                    NbtTag oldHostRoot = new NbtTag(TagCompound, "", playerCompound);
                    string oldHostPath = Path.Combine(playerdataDir, currentHostUuid + ".dat");
                    string oldHostTmp = oldHostPath + ".tmp";
                    WriteNbtGzip(oldHostTmp, oldHostRoot);
                    NetClient.ReplaceFile(oldHostTmp, oldHostPath);
                }

                dataCompound.RemoveTag("Player");

                string levelTmp = levelDatPath + ".tmp";
                WriteNbtGzip(levelTmp, levelRoot);
                NetClient.ReplaceFile(levelTmp, levelDatPath);

                UpdateUserCache(selectedWorld.GameDir, username, targetUuid);

                NetClient.Log("[OK] Da cat do Host cu va tao ho so moi cho " + username + " (" + targetUuid + ").");
            }
            catch (Exception ex)
            {
                NetClient.LogError("Loi khi tao ho so Host moi: " + ex.Message);
            }
        }

        private static void UpdateUserCache(string gameDir, string username, string targetUuid)
        {
            if (string.IsNullOrEmpty(gameDir) || string.IsNullOrEmpty(username) || string.IsNullOrEmpty(targetUuid))
            {
                return;
            }

            try
            {
                string usercachePath = Path.Combine(gameDir, "usercache.json");
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                List<object> entries = new List<object>();
                bool alreadyListed = false;

                if (File.Exists(usercachePath))
                {
                    string json = File.ReadAllText(usercachePath, Encoding.UTF8);
                    IEnumerable parsedItems = serializer.DeserializeObject(json) as IEnumerable;
                    if (parsedItems != null)
                    {
                        foreach (object item in parsedItems)
                        {
                            Dictionary<string, object> dict = item as Dictionary<string, object>;
                            if (dict == null)
                            {
                                continue;
                            }

                            entries.Add(dict);

                            object uuidObj;
                            object nameObj;
                            string existingUuid = dict.TryGetValue("uuid", out uuidObj) ? NormalizeUuid(uuidObj as string) : null;
                            string existingName = dict.TryGetValue("name", out nameObj) ? nameObj as string : null;
                            if (string.Equals(existingUuid, targetUuid, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(existingName, username, StringComparison.OrdinalIgnoreCase))
                            {
                                alreadyListed = true;
                            }
                        }
                    }
                }

                if (!alreadyListed)
                {
                    Dictionary<string, object> newEntry = new Dictionary<string, object>();
                    newEntry["name"] = username;
                    newEntry["uuid"] = targetUuid;
                    entries.Add(newEntry);

                    string outJson = serializer.Serialize(entries);
                    string tmpPath = usercachePath + ".tmp";
                    File.WriteAllText(tmpPath, outJson, Encoding.UTF8);
                    NetClient.ReplaceFile(tmpPath, usercachePath);
                }
            }
            catch
            {
            }
        }

        private static TlauncherAccount DetectActiveTlauncherAccount(List<TlauncherAccount> accounts)
        {
            if (accounts == null || accounts.Count == 0)
            {
                return null;
            }

            for (int i = 0; i < accounts.Count; i++)
            {
                if (accounts[i].IsSelected && !string.IsNullOrEmpty(accounts[i].Username))
                {
                    return accounts[i];
                }
            }

            for (int i = 0; i < accounts.Count; i++)
            {
                if (!string.IsNullOrEmpty(accounts[i].Username))
                {
                    return accounts[i];
                }
            }

            return null;
        }

        private static List<TlauncherAccount> LoadTlauncherAccounts(string appData)
        {
            List<TlauncherAccount> accounts = new List<TlauncherAccount>();
            if (string.IsNullOrEmpty(appData))
            {
                return accounts;
            }

            string tlauncherDir = Path.Combine(appData, ".tlauncher");
            if (!Directory.Exists(tlauncherDir))
            {
                return accounts;
            }

            JavaScriptSerializer serializer = new JavaScriptSerializer();
            string[] jsonFiles = new string[] { "accounts.json", "tlauncher-accounts.json" };
            for (int i = 0; i < jsonFiles.Length; i++)
            {
                string path = Path.Combine(tlauncherDir, jsonFiles[i]);
                if (!File.Exists(path))
                {
                    continue;
                }

                try
                {
                    string json = File.ReadAllText(path, Encoding.UTF8);
                    object parsed = serializer.DeserializeObject(json);
                    ExtractAccountsFromJsonObject(parsed, accounts);
                }
                catch
                {
                }
            }

            string[] propFiles = new string[] { "tlauncher-2.0.properties", "tlauncher.properties" };
            for (int i = 0; i < propFiles.Length; i++)
            {
                string path = Path.Combine(tlauncherDir, propFiles[i]);
                if (!File.Exists(path))
                {
                    continue;
                }

                try
                {
                    ExtractAccountFromProperties(path, accounts);
                }
                catch
                {
                }
            }

            return accounts;
        }

        private static void ExtractAccountsFromJsonObject(object parsed, List<TlauncherAccount> accounts)
        {
            if (parsed == null)
            {
                return;
            }

            Dictionary<string, object> rootDict = parsed as Dictionary<string, object>;
            if (rootDict != null)
            {
                string selectedKey = GetFirstString(rootDict, new string[] { "selectedAccount", "activeAccount", "selected", "current" });

                object accountsObj;
                if (rootDict.TryGetValue("accounts", out accountsObj))
                {
                    ExtractAccountsCollection(accountsObj, selectedKey, accounts);
                    return;
                }

                TlauncherAccount single = ParseAccountDict(rootDict, selectedKey);
                if (single != null)
                {
                    accounts.Add(single);
                }
                return;
            }

            IEnumerable list = parsed as IEnumerable;
            if (list != null)
            {
                ExtractAccountsCollection(list, null, accounts);
            }
        }

        private static void ExtractAccountsCollection(object collectionObj, string selectedKey, List<TlauncherAccount> accounts)
        {
            if (collectionObj == null)
            {
                return;
            }

            Dictionary<string, object> map = collectionObj as Dictionary<string, object>;
            if (map != null)
            {
                foreach (KeyValuePair<string, object> kv in map)
                {
                    Dictionary<string, object> entryDict = kv.Value as Dictionary<string, object>;
                    if (entryDict != null)
                    {
                        TlauncherAccount acc = ParseAccountDict(entryDict, selectedKey);
                        if (acc != null)
                        {
                            if (!acc.IsSelected && !string.IsNullOrEmpty(selectedKey) &&
                                string.Equals(kv.Key, selectedKey, StringComparison.OrdinalIgnoreCase))
                            {
                                acc.IsSelected = true;
                            }
                            accounts.Add(acc);
                        }
                    }
                }
                return;
            }

            IEnumerable items = collectionObj as IEnumerable;
            if (items != null)
            {
                foreach (object item in items)
                {
                    Dictionary<string, object> entryDict = item as Dictionary<string, object>;
                    if (entryDict != null)
                    {
                        TlauncherAccount acc = ParseAccountDict(entryDict, selectedKey);
                        if (acc != null)
                        {
                            accounts.Add(acc);
                        }
                    }
                }
            }
        }

        private static TlauncherAccount ParseAccountDict(Dictionary<string, object> dict, string selectedKey)
        {
            if (dict == null)
            {
                return null;
            }

            string displayName = GetFirstString(dict, new string[] { "displayName", "name", "username", "login", "user" });
            if (string.IsNullOrEmpty(displayName))
            {
                return null;
            }

            string rawUuid = GetFirstString(dict, new string[] { "uuid", "profileId", "userId", "id" });
            string normalizedUuid = NormalizeUuid(rawUuid);

            bool isSelected = GetBool(dict, "selected") || GetBool(dict, "active") || GetBool(dict, "isSelected");
            if (!isSelected && !string.IsNullOrEmpty(selectedKey))
            {
                string username = GetFirstString(dict, new string[] { "username", "displayName", "name", "id" });
                if (string.Equals(selectedKey, displayName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(selectedKey, username, StringComparison.OrdinalIgnoreCase) ||
                    (normalizedUuid != null && string.Equals(NormalizeUuid(selectedKey), normalizedUuid, StringComparison.OrdinalIgnoreCase)))
                {
                    isSelected = true;
                }
            }

            TlauncherAccount acc = new TlauncherAccount();
            acc.Username = displayName.Trim();
            acc.Uuid = normalizedUuid;
            acc.IsSelected = isSelected;
            return acc;
        }

        private static void ExtractAccountFromProperties(string path, List<TlauncherAccount> accounts)
        {
            string[] lines = File.ReadAllLines(path, Encoding.UTF8);
            string username = null;
            string uuid = null;

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (string.IsNullOrEmpty(line))
                {
                    continue;
                }
                string trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed[0] == '#' || trimmed[0] == '!')
                {
                    continue;
                }

                int eqIndex = trimmed.IndexOf('=');
                if (eqIndex <= 0)
                {
                    continue;
                }

                string key = trimmed.Substring(0, eqIndex).Trim().ToLowerInvariant();
                string val = trimmed.Substring(eqIndex + 1).Trim();
                if (string.IsNullOrEmpty(val))
                {
                    continue;
                }

                if (key == "login.account" || key == "auth.username" || key == "username" ||
                    key == "player.name" || key == "tlauncher.account" || key == "account.username")
                {
                    if (username == null &&
                        !string.Equals(val, "null", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(val, "false", StringComparison.OrdinalIgnoreCase))
                    {
                        username = val;
                    }
                }
                else if (key == "auth.uuid" || key == "uuid" || key == "account.uuid")
                {
                    string normalized = NormalizeUuid(val);
                    if (normalized != null && uuid == null)
                    {
                        uuid = normalized;
                    }
                }
            }

            if (!string.IsNullOrEmpty(username))
            {
                TlauncherAccount acc = new TlauncherAccount();
                acc.Username = username;
                acc.Uuid = uuid;
                acc.IsSelected = true;
                accounts.Add(acc);
            }
        }

        private static string GetFirstString(Dictionary<string, object> dict, string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                object val;
                if (dict.TryGetValue(keys[i], out val))
                {
                    string s = val as string;
                    if (!string.IsNullOrEmpty(s))
                    {
                        return s;
                    }
                }
            }
            return null;
        }

        private static bool GetBool(Dictionary<string, object> dict, string key)
        {
            object val;
            if (dict.TryGetValue(key, out val) && val is bool)
            {
                return (bool)val;
            }
            return false;
        }

        private static string ResolveTargetUuid(
            string username,
            string explicitUuid,
            List<TlauncherAccount> tlauncherAccounts,
            Dictionary<string, string> uuidToName)
        {
            if (!string.IsNullOrEmpty(explicitUuid))
            {
                return explicitUuid;
            }

            if (tlauncherAccounts != null)
            {
                for (int i = 0; i < tlauncherAccounts.Count; i++)
                {
                    TlauncherAccount acc = tlauncherAccounts[i];
                    if (!string.IsNullOrEmpty(acc.Uuid) &&
                        string.Equals(acc.Username, username, StringComparison.OrdinalIgnoreCase))
                    {
                        return acc.Uuid;
                    }
                }
            }

            if (uuidToName != null)
            {
                foreach (KeyValuePair<string, string> kv in uuidToName)
                {
                    if (string.Equals(kv.Value, username, StringComparison.OrdinalIgnoreCase))
                    {
                        return kv.Key;
                    }
                }
            }

            return ComputeOfflineUuid(username);
        }

        private static string ComputeOfflineUuid(string username)
        {
            byte[] inputBytes = Encoding.UTF8.GetBytes("OfflinePlayer:" + username);
            byte[] hash;
            using (MD5 md5 = MD5.Create())
            {
                hash = md5.ComputeHash(inputBytes);
            }

            hash[6] = (byte)((hash[6] & 0x0F) | 0x30);
            hash[8] = (byte)((hash[8] & 0x3F) | 0x80);

            StringBuilder sb = new StringBuilder(32);
            for (int i = 0; i < 16; i++)
            {
                sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            }
            return FormatHexAsUuid(sb.ToString());
        }

        private static void PerformHostSwap(
            WorldEntry selectedWorld,
            string levelDatPath,
            NbtTag levelRoot,
            NbtCompound dataCompound,
            NbtCompound playerCompound,
            string currentHostUuid,
            PlayerEntry target)
        {
            if (!string.IsNullOrEmpty(currentHostUuid) &&
                string.Equals(target.Uuid, currentHostUuid, StringComparison.OrdinalIgnoreCase))
            {
                NetClient.Log("Host da la " + target.Name + ", khong can hoan doi.");
                return;
            }

            string playerdataDir = Path.Combine(selectedWorld.WorldDir, "playerdata");
            string targetDatPath = Path.Combine(playerdataDir, target.Uuid + ".dat");
            if (!File.Exists(targetDatPath))
            {
                NetClient.LogError("Khong tim thay file nguoi choi: " + targetDatPath);
                return;
            }

            try
            {
                Directory.CreateDirectory(playerdataDir);

                NbtTag targetRoot = ReadNbtGzip(targetDatPath);
                if (targetRoot.Type != TagCompound || !(targetRoot.Value is NbtCompound))
                {
                    NetClient.LogError("File nguoi choi khong hop le: " + targetDatPath);
                    return;
                }

                File.Copy(levelDatPath, levelDatPath + ".bak", true);
                File.Copy(targetDatPath, targetDatPath + ".bak", true);

                if (playerCompound != null && !string.IsNullOrEmpty(currentHostUuid))
                {
                    NbtTag oldHostRoot = new NbtTag(TagCompound, "", playerCompound);
                    string oldHostPath = Path.Combine(playerdataDir, currentHostUuid + ".dat");
                    string oldHostTmp = oldHostPath + ".tmp";
                    WriteNbtGzip(oldHostTmp, oldHostRoot);
                    NetClient.ReplaceFile(oldHostTmp, oldHostPath);
                }
                else if (playerCompound != null)
                {
                    NetClient.Log("[WARN] Khong xac dinh duoc UUID Host hien tai trong level.dat, bo qua luu Host cu vao playerdata.");
                }

                targetRoot.Name = "Player";
                dataCompound.SetTag("Player", targetRoot);

                string levelTmp = levelDatPath + ".tmp";
                WriteNbtGzip(levelTmp, levelRoot);
                NetClient.ReplaceFile(levelTmp, levelDatPath);

                if (File.Exists(targetDatPath))
                {
                    File.Delete(targetDatPath);
                }

                NetClient.Log("[OK] Da chuyen Host sang " + target.Name + " (" + target.Uuid + ").");
            }
            catch (Exception ex)
            {
                NetClient.LogError("Loi khi hoan doi Host NBT: " + ex.Message);
            }
        }

        private static bool PromptYesNo(string prompt, out bool eof)
        {
            while (true)
            {
                Console.Write(prompt);
                string line = Console.ReadLine();
                if (line == null)
                {
                    eof = true;
                    return false;
                }

                string norm = line.Trim().ToUpperInvariant();
                if (norm == "CO" || norm == "C" || norm == "Y" || norm == "YES")
                {
                    eof = false;
                    return true;
                }
                if (norm == "KHONG" || norm == "K" || norm == "N" || norm == "NO")
                {
                    eof = false;
                    return false;
                }

                NetClient.Log("Vui long nhap Co/Khong (hoac Y/N).");
            }
        }

        private static string ExtractUuidFromPlayerCompound(NbtCompound player)
        {
            if (player == null)
            {
                return null;
            }

            NbtTag uuidTag = player.GetTag("UUID");
            if (uuidTag != null && uuidTag.Type == TagIntArray)
            {
                int[] ints = uuidTag.Value as int[];
                if (ints != null && ints.Length == 4)
                {
                    string hex = string.Format(
                        CultureInfo.InvariantCulture,
                        "{0:x8}{1:x8}{2:x8}{3:x8}",
                        (uint)ints[0],
                        (uint)ints[1],
                        (uint)ints[2],
                        (uint)ints[3]);
                    return FormatHexAsUuid(hex);
                }
            }

            NbtTag mostTag = player.GetTag("UUIDMost");
            NbtTag leastTag = player.GetTag("UUIDLeast");
            if (mostTag != null && mostTag.Type == TagLong && leastTag != null && leastTag.Type == TagLong)
            {
                long most = (long)mostTag.Value;
                long least = (long)leastTag.Value;
                string hex = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0:x16}{1:x16}",
                    (ulong)most,
                    (ulong)least);
                return FormatHexAsUuid(hex);
            }

            return null;
        }

        private static string NormalizeUuid(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return null;
            }

            StringBuilder sb = new StringBuilder(32);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c == '-' || char.IsWhiteSpace(c))
                {
                    continue;
                }
                if (c >= 'A' && c <= 'F')
                {
                    c = (char)(c - 'A' + 'a');
                }
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                {
                    return null;
                }
                sb.Append(c);
            }

            if (sb.Length != 32)
            {
                return null;
            }

            return FormatHexAsUuid(sb.ToString());
        }

        private static string FormatHexAsUuid(string hex32)
        {
            if (string.IsNullOrEmpty(hex32) || hex32.Length != 32)
            {
                return null;
            }

            return hex32.Substring(0, 8) + "-" +
                   hex32.Substring(8, 4) + "-" +
                   hex32.Substring(12, 4) + "-" +
                   hex32.Substring(16, 4) + "-" +
                   hex32.Substring(20, 12);
        }

        private static string[] SafeGetDirectories(string path)
        {
            try
            {
                return Directory.GetDirectories(path);
            }
            catch
            {
                return new string[0];
            }
        }

        private static NbtTag ReadNbtGzip(string path)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (GZipStream gz = new GZipStream(fs, CompressionMode.Decompress))
            {
                int rootType = gz.ReadByte();
                if (rootType < 0)
                {
                    throw new EndOfStreamException("Empty NBT stream.");
                }
                if ((byte)rootType != TagCompound)
                {
                    throw new InvalidDataException("Root NBT tag must be TAG_Compound.");
                }

                string name = ReadNbtString(gz);
                object payload = ReadTagPayload(gz, TagCompound);
                return new NbtTag(TagCompound, name, payload);
            }
        }

        private static void WriteNbtGzip(string path, NbtTag root)
        {
            using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            using (GZipStream gz = new GZipStream(fs, CompressionMode.Compress))
            {
                gz.WriteByte(root.Type);
                WriteNbtString(gz, root.Name ?? "");
                WriteTagPayload(gz, root.Type, root.Value);
            }
        }

        private static object ReadTagPayload(Stream stream, byte tagType)
        {
            switch (tagType)
            {
                case TagByte:
                    {
                        int b = stream.ReadByte();
                        if (b < 0)
                        {
                            throw new EndOfStreamException();
                        }
                        return (byte)b;
                    }
                case TagShort:
                    return ReadInt16BigEndian(stream);
                case TagInt:
                    return ReadInt32BigEndian(stream);
                case TagLong:
                    return ReadInt64BigEndian(stream);
                case TagFloat:
                    return ReadSingleBigEndian(stream);
                case TagDouble:
                    return ReadDoubleBigEndian(stream);
                case TagByteArray:
                    {
                        int len = ReadInt32BigEndian(stream);
                        if (len < 0)
                        {
                            throw new InvalidDataException("Negative TAG_Byte_Array length.");
                        }
                        return ReadExact(stream, len);
                    }
                case TagString:
                    return ReadNbtString(stream);
                case TagList:
                    {
                        int elemTypeByte = stream.ReadByte();
                        if (elemTypeByte < 0)
                        {
                            throw new EndOfStreamException();
                        }
                        byte elemType = (byte)elemTypeByte;
                        int count = ReadInt32BigEndian(stream);
                        List<object> items = new List<object>();
                        if (count <= 0)
                        {
                            return new NbtList(elemType, items);
                        }
                        if (elemType == TagEnd)
                        {
                            throw new InvalidDataException("TAG_List with positive count cannot have TAG_End element type.");
                        }
                        for (int i = 0; i < count; i++)
                        {
                            items.Add(ReadTagPayload(stream, elemType));
                        }
                        return new NbtList(elemType, items);
                    }
                case TagCompound:
                    {
                        NbtCompound compound = new NbtCompound();
                        while (true)
                        {
                            int childTypeByte = stream.ReadByte();
                            if (childTypeByte < 0)
                            {
                                throw new EndOfStreamException();
                            }
                            byte childType = (byte)childTypeByte;
                            if (childType == TagEnd)
                            {
                                break;
                            }
                            string childName = ReadNbtString(stream);
                            object childValue = ReadTagPayload(stream, childType);
                            compound.Tags.Add(new NbtTag(childType, childName, childValue));
                        }
                        return compound;
                    }
                case TagIntArray:
                    {
                        int len = ReadInt32BigEndian(stream);
                        if (len < 0)
                        {
                            throw new InvalidDataException("Negative TAG_Int_Array length.");
                        }
                        int[] arr = new int[len];
                        for (int i = 0; i < len; i++)
                        {
                            arr[i] = ReadInt32BigEndian(stream);
                        }
                        return arr;
                    }
                case TagLongArray:
                    {
                        int len = ReadInt32BigEndian(stream);
                        if (len < 0)
                        {
                            throw new InvalidDataException("Negative TAG_Long_Array length.");
                        }
                        long[] arr = new long[len];
                        for (int i = 0; i < len; i++)
                        {
                            arr[i] = ReadInt64BigEndian(stream);
                        }
                        return arr;
                    }
                default:
                    throw new InvalidDataException("Unknown NBT tag type: " + tagType);
            }
        }

        private static void WriteTagPayload(Stream stream, byte tagType, object value)
        {
            switch (tagType)
            {
                case TagByte:
                    stream.WriteByte((byte)value);
                    break;
                case TagShort:
                    WriteInt16BigEndian(stream, (short)value);
                    break;
                case TagInt:
                    WriteInt32BigEndian(stream, (int)value);
                    break;
                case TagLong:
                    WriteInt64BigEndian(stream, (long)value);
                    break;
                case TagFloat:
                    WriteSingleBigEndian(stream, (float)value);
                    break;
                case TagDouble:
                    WriteDoubleBigEndian(stream, (double)value);
                    break;
                case TagByteArray:
                    {
                        byte[] arr = (byte[])value;
                        WriteInt32BigEndian(stream, arr.Length);
                        if (arr.Length > 0)
                        {
                            stream.Write(arr, 0, arr.Length);
                        }
                        break;
                    }
                case TagString:
                    WriteNbtString(stream, (string)value);
                    break;
                case TagList:
                    {
                        NbtList list = (NbtList)value;
                        stream.WriteByte(list.ElementType);
                        WriteInt32BigEndian(stream, list.Items.Count);
                        for (int i = 0; i < list.Items.Count; i++)
                        {
                            WriteTagPayload(stream, list.ElementType, list.Items[i]);
                        }
                        break;
                    }
                case TagCompound:
                    {
                        NbtCompound compound = (NbtCompound)value;
                        for (int i = 0; i < compound.Tags.Count; i++)
                        {
                            NbtTag child = compound.Tags[i];
                            stream.WriteByte(child.Type);
                            WriteNbtString(stream, child.Name ?? "");
                            WriteTagPayload(stream, child.Type, child.Value);
                        }
                        stream.WriteByte(TagEnd);
                        break;
                    }
                case TagIntArray:
                    {
                        int[] arr = (int[])value;
                        WriteInt32BigEndian(stream, arr.Length);
                        for (int i = 0; i < arr.Length; i++)
                        {
                            WriteInt32BigEndian(stream, arr[i]);
                        }
                        break;
                    }
                case TagLongArray:
                    {
                        long[] arr = (long[])value;
                        WriteInt32BigEndian(stream, arr.Length);
                        for (int i = 0; i < arr.Length; i++)
                        {
                            WriteInt64BigEndian(stream, arr[i]);
                        }
                        break;
                    }
                default:
                    throw new InvalidDataException("Unknown NBT tag type: " + tagType);
            }
        }

        private static string ReadNbtString(Stream stream)
        {
            ushort len = ReadUInt16BigEndian(stream);
            if (len == 0)
            {
                return "";
            }
            byte[] bytes = ReadExact(stream, len);
            return Encoding.UTF8.GetString(bytes);
        }

        private static void WriteNbtString(Stream stream, string value)
        {
            string s = value ?? "";
            byte[] bytes = Encoding.UTF8.GetBytes(s);
            if (bytes.Length > ushort.MaxValue)
            {
                throw new InvalidDataException("TAG_String exceeds 65535 UTF-8 bytes.");
            }
            WriteUInt16BigEndian(stream, (ushort)bytes.Length);
            if (bytes.Length > 0)
            {
                stream.Write(bytes, 0, bytes.Length);
            }
        }

        private static byte[] ReadExact(Stream stream, int count)
        {
            byte[] buf = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buf, offset, count - offset);
                if (read == 0)
                {
                    throw new EndOfStreamException();
                }
                offset += read;
            }
            return buf;
        }

        private static byte[] ReadBigEndianBytes(Stream stream, int count)
        {
            byte[] buf = ReadExact(stream, count);
            if (BitConverter.IsLittleEndian)
            {
                Array.Reverse(buf);
            }
            return buf;
        }

        private static void WriteBigEndianBytes(Stream stream, byte[] bytes)
        {
            if (BitConverter.IsLittleEndian)
            {
                Array.Reverse(bytes);
            }
            stream.Write(bytes, 0, bytes.Length);
        }

        private static short ReadInt16BigEndian(Stream stream)
        {
            return BitConverter.ToInt16(ReadBigEndianBytes(stream, 2), 0);
        }

        private static ushort ReadUInt16BigEndian(Stream stream)
        {
            return BitConverter.ToUInt16(ReadBigEndianBytes(stream, 2), 0);
        }

        private static int ReadInt32BigEndian(Stream stream)
        {
            return BitConverter.ToInt32(ReadBigEndianBytes(stream, 4), 0);
        }

        private static long ReadInt64BigEndian(Stream stream)
        {
            return BitConverter.ToInt64(ReadBigEndianBytes(stream, 8), 0);
        }

        private static float ReadSingleBigEndian(Stream stream)
        {
            return BitConverter.ToSingle(ReadBigEndianBytes(stream, 4), 0);
        }

        private static double ReadDoubleBigEndian(Stream stream)
        {
            return BitConverter.ToDouble(ReadBigEndianBytes(stream, 8), 0);
        }

        private static void WriteInt16BigEndian(Stream stream, short value)
        {
            WriteBigEndianBytes(stream, BitConverter.GetBytes(value));
        }

        private static void WriteUInt16BigEndian(Stream stream, ushort value)
        {
            WriteBigEndianBytes(stream, BitConverter.GetBytes(value));
        }

        private static void WriteInt32BigEndian(Stream stream, int value)
        {
            WriteBigEndianBytes(stream, BitConverter.GetBytes(value));
        }

        private static void WriteInt64BigEndian(Stream stream, long value)
        {
            WriteBigEndianBytes(stream, BitConverter.GetBytes(value));
        }

        private static void WriteSingleBigEndian(Stream stream, float value)
        {
            WriteBigEndianBytes(stream, BitConverter.GetBytes(value));
        }

        private static void WriteDoubleBigEndian(Stream stream, double value)
        {
            WriteBigEndianBytes(stream, BitConverter.GetBytes(value));
        }
    }
}
