using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using PercivalMM.Core.Models;

namespace PercivalMM.Core.Services
{
    public class ProtonToolEntry
    {
        public string Name { get; set; } = string.Empty;
        public string ExePath { get; set; } = string.Empty;
        public string Arguments { get; set; } = string.Empty;
        public string OutputContainerName { get; set; } = string.Empty;
        public bool IsLoot { get; set; }
        public bool IsNativeLinux { get; set; }
        public bool IsAutoInstallLoot { get; set; }
        public override string ToString() => Name;
    }

    public static class ProtonToolRunnerService
    {
        public static List<ProtonToolEntry> DiscoverTools(string gameInstallPath, string steamAppId)
        {
            var results = new List<ProtonToolEntry>();
            if (string.IsNullOrWhiteSpace(gameInstallPath) || !Directory.Exists(gameInstallPath))
                return results;

            string dataDir = Path.Combine(gameInstallPath, "Data");
            string? pfxDriveC = ResolveProtonDriveC(gameInstallPath, steamAppId);

            // 1. Creation Kit (Game Root)
            AddIfExists(results, "Creation Kit", Path.Combine(gameInstallPath, "CreationKit.exe"), "", "_generated_Creation_Kit_Output");

            // 2. FNIS SE
            AddIfExists(results, "FNIS (GenerateFNISforUsers)", Path.Combine(dataDir, "tools", "GenerateFNIS_for_Users", "GenerateFNISforUsers.exe"), "", "_generated_FNIS_Output");

            // 3. Nemesis & Pandora Behavior Engines
            AddIfExists(results, "Nemesis Behavior Engine", Path.Combine(dataDir, "Nemesis_Engine", "Nemesis Unlimited Behavior Engine.exe"), "", "_generated_Nemesis_Output");
            AddIfExists(results, "Pandora Behaviour Engine+", Path.Combine(dataDir, "Pandora Behaviour Engine+.exe"), "", "_generated_Pandora_Output");
            AddIfExists(results, "Pandora Behaviour Engine+ (Subfolder)", Path.Combine(dataDir, "Pandora", "Pandora Behaviour Engine+.exe"), "", "_generated_Pandora_Output");

            // 4. BodySlide & Outfit Studio
            AddIfExists(results, "BodySlide x64", Path.Combine(dataDir, "CalienteTools", "BodySlide", "BodySlide x64.exe"), "", "_generated_BodySlide_Output");
            AddIfExists(results, "BodySlide (32-bit)", Path.Combine(dataDir, "CalienteTools", "BodySlide", "BodySlide.exe"), "", "_generated_BodySlide_Output");

            // 5. SSEEdit / xEdit
            AddIfExists(results, "SSEEdit", Path.Combine(gameInstallPath, "SSEEdit.exe"), "", "_generated_SSEEdit_Output");
            AddIfExists(results, "SSEEdit QuickAutoClean", Path.Combine(gameInstallPath, "SSEEditQuickAutoClean.exe"), "-quickautoclean", "_generated_SSEEdit_Output");

         // 6A. Native Linux LOOT (Flatpak io.github.loot.loot or /usr/bin/LOOT) or 1-Click Auto-Setup
         string? nativeLootBin = ResolveNativeLinuxLootCommand();
         if (!string.IsNullOrEmpty(nativeLootBin))
         {
             string lootDataDir = !string.IsNullOrEmpty(pfxDriveC)
                 ? Path.Combine(pfxDriveC, "users", "steamuser", "AppData", "Local", "LOOT")
                 : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "LOOT");
             Directory.CreateDirectory(lootDataDir);

                string nativeLootArgs = steamAppId == "489830"
                    ? $"--game=\"Skyrim Special Edition\" --loot-data-path=\"{lootDataDir}\""
                    : $"--loot-data-path=\"{lootDataDir}\"";

             results.Add(new ProtonToolEntry
             {
                 Name = "LOOT (Native Linux)",
                 ExePath = nativeLootBin,
                 Arguments = nativeLootArgs,
                 IsLoot = true,
                 IsNativeLinux = true
             });
         }
         else
         {
             results.Add(new ProtonToolEntry
             {
                 Name = "⬇️ Install LOOT (1-Click Auto-Setup)",
                 ExePath = "flatpak",
                 IsLoot = true,
                 IsAutoInstallLoot = true
             });
         }

            // 6. LOOT (Proton prefix Program Files, ~/Games/LOOT, or Game Root)
            string lootArgs = steamAppId == "489830"
                ? "--game=\"Skyrim Special Edition\" --no-sandbox --disable-gpu"
                : "--no-sandbox --disable-gpu";

            var lootCandidates = new List<string>
            {
                Path.Combine(gameInstallPath, "LOOT", "LOOT.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Games", "LOOT", "LOOT.exe")
            };
            if (!string.IsNullOrEmpty(pfxDriveC))
            {
                lootCandidates.Add(Path.Combine(pfxDriveC, "Program Files", "LOOT", "LOOT.exe"));
                lootCandidates.Add(Path.Combine(pfxDriveC, "Program Files (x86)", "LOOT", "LOOT.exe"));
            }

            foreach (var lootPath in lootCandidates)
            {
                if (File.Exists(lootPath))
                {
                    results.Add(new ProtonToolEntry
                    {
                        Name = "LOOT (Load Order Optimisation Tool)",
                        ExePath = lootPath,
                        Arguments = lootArgs,
                        IsLoot = true
                    });
                    break;
                }
            }

            // 7. Load user-added custom tools from .percival_staging/custom_tools.json
            string customJsonPath = GetCustomToolsJsonPath(gameInstallPath);
            if (File.Exists(customJsonPath))
            {
                try
                {
                    var saved = JsonSerializer.Deserialize<List<ProtonToolEntry>>(File.ReadAllText(customJsonPath));
                    if (saved != null)
                    {
                        foreach (var tool in saved.Where(t => File.Exists(t.ExePath)))
                        {
                            if (!results.Any(r => r.ExePath.Equals(tool.ExePath, StringComparison.OrdinalIgnoreCase)))
                            {
                                if (Path.GetFileName(tool.ExePath).Equals("LOOT.exe", StringComparison.OrdinalIgnoreCase))
                                {
                                    tool.IsLoot = true;
                                    tool.Arguments = lootArgs;
                                }
                                results.Add(tool);
                            }
                        }
                    }
                }
                catch { }
            }

            return results;
        }

        public static void RegisterCustomTool(string gameInstallPath, string exePath)
        {
            if (string.IsNullOrWhiteSpace(gameInstallPath) || !File.Exists(exePath)) return;

            string customJsonPath = GetCustomToolsJsonPath(gameInstallPath);
            Directory.CreateDirectory(Path.GetDirectoryName(customJsonPath)!);

            List<ProtonToolEntry> list = new();
            if (File.Exists(customJsonPath))
            {
                try
                {
                    list = JsonSerializer.Deserialize<List<ProtonToolEntry>>(File.ReadAllText(customJsonPath)) ?? new();
                }
                catch { list = new(); }
            }

            string cleanName = Path.GetFileNameWithoutExtension(exePath);
            if (!list.Any(t => t.ExePath.Equals(exePath, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(new ProtonToolEntry
                {
                    Name = $"{cleanName} (Custom)",
                    ExePath = exePath,
                    OutputContainerName = $"_generated_{ModContainerService.SanitizeName(cleanName)}_Output"
                });
                File.WriteAllText(customJsonPath, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
            }
        }

        public static bool RemoveCustomTool(string gameInstallPath, ProtonToolEntry tool)
        {
            if (string.IsNullOrWhiteSpace(gameInstallPath) || tool == null) return false;

            string customJsonPath = GetCustomToolsJsonPath(gameInstallPath);
            if (!File.Exists(customJsonPath)) return false;

            try
            {
                var list = JsonSerializer.Deserialize<List<ProtonToolEntry>>(File.ReadAllText(customJsonPath)) ?? new();
                int removed = list.RemoveAll(t =>
                    t.ExePath.Equals(tool.ExePath, StringComparison.OrdinalIgnoreCase) ||
                    t.Name.Equals(tool.Name, StringComparison.OrdinalIgnoreCase));

                if (removed == 0) return false;

                File.WriteAllText(customJsonPath, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
                return true;
            }
            catch
            {
                return false;
            }
        }

             public static async Task<string> RunToolAndCaptureOutputAsync(
            ProtonToolEntry tool,
            string gameInstallPath,
            string steamAppId,
            string gameName,
            string profileName,
            Action<string>? onLog = null)

        {
                        if (tool.IsAutoInstallLoot)
            {
                onLog?.Invoke("⬇️ [Auto-Setup] Adding Flathub user remote & installing Native Linux LOOT (no password required)...");
                await RunSimpleProcessAsync("flatpak", "remote-add --user --if-not-exists flathub https://flathub.org");
                int exit = await RunSimpleProcessAsync("flatpak", "install --user -y flathub io.github.loot.loot");
                return exit == 0
                    ? "✅ [Auto-Setup] Native Linux LOOT installed! Click '▶ Run Tool' again to launch LOOT."
                    : $"⚠️ [Auto-Setup] Flatpak returned code {exit}. Ensure 'flatpak' is installed on your distro.";
            }

            if (tool.IsNativeLinux)
            {
                onLog?.Invoke($"🐧 [Native Tool] Launching '{tool.Name}'...");
             if (steamAppId == "489830")
             {
                 EnsureLootSkyrimSettings(gameInstallPath, steamAppId);
             }
                if (tool.ExePath == "flatpak")
                {
                    string mountShare = gameInstallPath.StartsWith("/media/", StringComparison.OrdinalIgnoreCase) ||
                                        gameInstallPath.StartsWith("/mnt/", StringComparison.OrdinalIgnoreCase)
                        ? string.Join("/", gameInstallPath.Split('/').Take(4))
                        : gameInstallPath;
                    await RunSimpleProcessAsync("flatpak", $"override --user --filesystem=\"{mountShare}\" io.github.loot.loot");
                }

                var nativePsi = new ProcessStartInfo
                {
                    FileName = tool.ExePath,
                    WorkingDirectory = gameInstallPath,
                    UseShellExecute = false
                };

                if (tool.ExePath == "flatpak")
                {
                    nativePsi.ArgumentList.Add("run");
                    nativePsi.ArgumentList.Add("io.github.loot.loot");
                }

                foreach (var arg in SplitArguments(tool.Arguments))
                    nativePsi.ArgumentList.Add(arg);

                using var nativeProc = Process.Start(nativePsi);
                if (nativeProc == null)
                    return $"❌ Failed to launch {tool.Name}.";

                await nativeProc.WaitForExitAsync();
                return $"✅ [LOOT] '{tool.Name}' closed (exit code {nativeProc.ExitCode}). Syncing sorted load order...";
            }

            if (!File.Exists(tool.ExePath))
                return $"❌ Tool executable not found: {tool.ExePath}";


            string? protonScript = ResolveProtonExecutable(gameInstallPath, steamAppId);
            if (string.IsNullOrEmpty(protonScript))
                return "❌ Could not locate Proton runtime in Steam libraries. Ensure Proton Experimental or Proton 9 is installed.";

            string? compatDataDir = ResolveCompatDataDirectory(gameInstallPath, steamAppId);
            if (string.IsNullOrEmpty(compatDataDir))
                return $"❌ Could not locate compatdata/{steamAppId} prefix.";

            string steamRoot = ResolveSteamClientRoot(gameInstallPath);
            string dataDir = Path.Combine(gameInstallPath, "Data");
         
            PrepareDataDirectoryForBehaviorTools(dataDir, tool.ExePath, onLog);
            PrepareBodySlideEnvironment(dataDir, tool.ExePath, onLog);
            var beforeFiles = SnapshotRealFiles(dataDir);

            // Resolve symlinked WorkingDirectory to its real target if needed, or use the materialized Data path
            string rawWorkDir = Path.GetDirectoryName(tool.ExePath) ?? gameInstallPath;
            string resolvedWorkDir = new DirectoryInfo(rawWorkDir).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? rawWorkDir;

            onLog?.Invoke($"🛠️ [Proton Tool] Launching '{tool.Name}' inside prefix {steamAppId}...");

            var psi = new ProcessStartInfo
            {
                FileName = protonScript,
                WorkingDirectory = resolvedWorkDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            psi.ArgumentList.Add("run");
            psi.ArgumentList.Add(tool.ExePath);
            if (!string.IsNullOrWhiteSpace(tool.Arguments))
            {
                foreach (var arg in SplitArguments(tool.Arguments))
                    psi.ArgumentList.Add(arg);
            }

            psi.Environment["STEAM_COMPAT_CLIENT_INSTALL_PATH"] = steamRoot;
            psi.Environment["STEAM_COMPAT_DATA_PATH"] = compatDataDir;
            psi.Environment["SteamAppId"] = steamAppId;
            psi.Environment["SteamGameId"] = steamAppId;

            using var proc = Process.Start(psi);
            if (proc == null)
                return $"❌ Failed to spawn Proton process for {tool.Name}.";

            await proc.WaitForExitAsync();

            if (tool.IsLoot)
                return $"✅ [LOOT] '{tool.Name}' closed (exit code {proc.ExitCode}). Syncing sorted load order...";

         string safeProfile = ModContainerService.SanitizeName(string.IsNullOrWhiteSpace(profileName) ? "Base" : profileName);
         string baseToolSlug = string.IsNullOrWhiteSpace(tool.OutputContainerName)
             ? ModContainerService.SanitizeName(tool.Name)
             : tool.OutputContainerName.Replace("_generated_", "").Replace("_Output", "");

         string outputContainerName = $"_generated_{safeProfile}_{baseToolSlug}_Output";
         string friendlyDisplayName = $"[{(string.IsNullOrWhiteSpace(profileName) ? "Base" : profileName)}] {baseToolSlug.Replace('_', ' ').Trim()} Output";

         int capturedCount = CaptureGeneratedFiles(dataDir, beforeFiles, gameInstallPath, gameName, outputContainerName, friendlyDisplayName);
         if (capturedCount > 0)
             return $"✅ [Proton Tool] '{tool.Name}' finished & captured {capturedCount} file(s) into '{friendlyDisplayName}'.";


            return $"✅ [Proton Tool] '{tool.Name}' exited cleanly (code {proc.ExitCode}). No new loose files detected in Data/.";
        }

        private static HashSet<string> SnapshotRealFiles(string dataDir)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!Directory.Exists(dataDir)) return set;

            foreach (var file in Directory.GetFiles(dataDir, "*", SearchOption.AllDirectories))
            {
                if (new FileInfo(file).LinkTarget == null)
                    set.Add(Path.GetRelativePath(dataDir, file));
            }
            return set;
        }
     private static void PrepareDataDirectoryForBehaviorTools(string dataDir, string exePath, Action<string>? onLog)
     {
         if (!Directory.Exists(dataDir)) return;

         string exeName = Path.GetFileName(exePath);
         bool isBehaviorTool =
             exeName.Contains("FNIS", StringComparison.OrdinalIgnoreCase) ||
             exeName.Contains("Nemesis", StringComparison.OrdinalIgnoreCase) ||
             exeName.Contains("Pandora", StringComparison.OrdinalIgnoreCase);

         if (!isBehaviorTool) return;

         int unlinkedCount = 0;
         string actorsDir = Path.Combine(dataDir, "meshes", "actors");
         if (Directory.Exists(actorsDir))
         {
             foreach (var hkx in Directory.GetFiles(actorsDir, "*.hkx", SearchOption.AllDirectories))
             {
                 if (new FileInfo(hkx).LinkTarget != null)
                 {
                     File.Delete(hkx);
                     unlinkedCount++;
                 }
             }
         }

         string fnisToolsDir = Path.Combine(dataDir, "tools", "GenerateFNIS_for_Users");
         if (Directory.Exists(fnisToolsDir))
         {
             // If GenerateFNIS_for_Users itself or files inside it are symlinks into a staged mod container,
             // materialize them as real writable files so Wine/Proton never hits ERROR(5) Access Denied!
             var fnisDirInfo = new DirectoryInfo(fnisToolsDir);
             if (fnisDirInfo.LinkTarget != null)
             {
                 string resolvedTarget = fnisDirInfo.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? fnisDirInfo.LinkTarget;
                 fnisDirInfo.Delete(false);
                 CopyDirectoryReal(resolvedTarget, fnisToolsDir);
             }
             else
             {
                 foreach (var f in Directory.GetFiles(fnisToolsDir, "*", SearchOption.AllDirectories))
                 {
                     var fi = new FileInfo(f);
                     if (fi.LinkTarget != null)
                     {
                         string resolved = fi.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? fi.LinkTarget;
                         fi.Delete();
                         if (File.Exists(resolved))
                             File.Copy(resolved, f, overwrite: true);
                     }
                 }
             }

             string fnisTempLogs = Path.Combine(fnisToolsDir, "temporary_logs");
             if (Directory.Exists(fnisTempLogs))
             {
                 try { Directory.Delete(fnisTempLogs, true); } catch { }
             }
             Directory.CreateDirectory(fnisTempLogs);
         }

         if (unlinkedCount > 0)
         {
             onLog?.Invoke($"🧹 [Behavior Prep] Unlinked {unlinkedCount} symlinked .hkx file(s) & materialized writable FNIS folder so Wine/Proton never hits ERROR(5).");
         }
     }

     private static void PrepareBodySlideEnvironment(string dataDir, string exePath, Action<string>? onLog)
     {
         string exeName = Path.GetFileName(exePath);
         if (!exeName.Contains("BodySlide", StringComparison.OrdinalIgnoreCase) &&
             !exeName.Contains("OutfitStudio", StringComparison.OrdinalIgnoreCase))
         {
             return;
         }

         string bsDir = Path.Combine(dataDir, "CalienteTools", "BodySlide");
         if (!Directory.Exists(bsDir))
             bsDir = Path.GetDirectoryName(exePath) ?? bsDir;

         if (!Directory.Exists(bsDir)) return;

         // 1. Materialize CalienteTools/BodySlide if it or its config files are symlinks into .percival_staging
         var bsDirInfo = new DirectoryInfo(bsDir);
         if (bsDirInfo.LinkTarget != null)
         {
             string resolvedTarget = bsDirInfo.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? bsDirInfo.LinkTarget;
             bsDirInfo.Delete(false);
             CopyDirectoryReal(resolvedTarget, bsDir);
         }
         else
         {
             foreach (var f in Directory.GetFiles(bsDir, "*.*", SearchOption.TopDirectoryOnly))
             {
                 var fi = new FileInfo(f);
                 if (fi.LinkTarget != null)
                 {
                     string resolved = fi.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? fi.LinkTarget;
                     fi.Delete();
                     if (File.Exists(resolved))
                         File.Copy(resolved, f, overwrite: true);
                 }
             }
         }

         // 2. Ensure Config.xml points <GameDataPath> to Z:\...\Data\ so BodySlide finds meshes & presets
         string wineDataPath = "Z:" + dataDir.Replace('/', '\\').TrimEnd('\\') + "\\";
         string configXmlPath = Path.Combine(bsDir, "Config.xml");

         try
         {
             if (!File.Exists(configXmlPath))
             {
                 string defaultXml =
                     "<BodySlideConfig>\n" +
                     $"    <GameDataPath>{wineDataPath}</GameDataPath>\n" +
                     "    <SelectedGame>SkyrimSpecialEdition</SelectedGame>\n" +
                     "</BodySlideConfig>\n";
                 File.WriteAllText(configXmlPath, defaultXml);
             }
             else
             {
                 string xml = File.ReadAllText(configXmlPath);
                if (xml.Contains("<GameDataPath>", StringComparison.OrdinalIgnoreCase))
                {
                    string safeReplacement = $"<GameDataPath>{wineDataPath}</GameDataPath>".Replace("$", "$$");
                    xml = System.Text.RegularExpressions.Regex.Replace(
                        xml,
                        @"<GameDataPath>.*?</GameDataPath>",
                        safeReplacement,
                        System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                }
                 else if (xml.Contains("</BodySlideConfig>", StringComparison.OrdinalIgnoreCase))
                 {
                     xml = xml.Replace(
                         "</BodySlideConfig>",
                         $"    <GameDataPath>{wineDataPath}</GameDataPath>\n</BodySlideConfig>",
                         StringComparison.OrdinalIgnoreCase);
                 }
                 File.WriteAllText(configXmlPath, xml);
             }

             onLog?.Invoke($"👗 [BodySlide Prep] Configured GameDataPath -> {wineDataPath}");
         }
         catch (Exception ex)
         {
             onLog?.Invoke($"⚠️ [BodySlide Prep] Could not update Config.xml: {ex.Message}");
         }
     }

     private static void CopyDirectoryReal(string sourceDir, string targetDir)
     {
         Directory.CreateDirectory(targetDir);
         if (!Directory.Exists(sourceDir)) return;
         foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
         {
             string rel = Path.GetRelativePath(sourceDir, file);
             string dest = Path.Combine(targetDir, rel);
             Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
             File.Copy(file, dest, overwrite: true);
         }
     }
     
                private static int CaptureGeneratedFiles(
            string dataDir,
            HashSet<string> beforeFiles,
            string gameInstallPath,
            string gameName,
            string containerName,
            string friendlyDisplayName)

        {
            if (!Directory.Exists(dataDir)) return 0;

            var newFiles = Directory.GetFiles(dataDir, "*", SearchOption.AllDirectories)
                .Where(f => new FileInfo(f).LinkTarget == null)
                .Select(f => Path.GetRelativePath(dataDir, f))
                .Where(rel => !beforeFiles.Contains(rel))
                .ToList();

            if (newFiles.Count == 0) return 0;

            string containerDir = ModContainerService.GetContainerDirectory(gameInstallPath, containerName);
            Directory.CreateDirectory(containerDir);

            foreach (var rel in newFiles)
            {
                string srcFile = Path.Combine(dataDir, rel);
                string normalizedRel = rel.Replace('\\', '/').ToLowerInvariant();
                string destFile = Path.Combine(containerDir, "Data", normalizedRel.Replace('/', Path.DirectorySeparatorChar));

                Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);
                File.Move(srcFile, destFile, overwrite: true);
            }

            int bottomPriority = GetBottomOutputPriority(containerName);
            var existingManifest = ModContainerService.LoadManifest(containerDir);
            ModContainerService.SaveManifest(containerDir, new ModContainerManifest
            {
                DisplayName = existingManifest?.DisplayName ?? friendlyDisplayName,
                GameName = gameName,
                Tier = ModTier.Core,
                ItemKind = ModItemKind.StandardMod,
                IsEnabled = true,
                Priority = bottomPriority
            });

            return newFiles.Count;
        }

        private static int GetBottomOutputPriority(string containerName)
        {
            if (containerName.Contains("BodySlide", StringComparison.OrdinalIgnoreCase)) return 9991;
            if (containerName.Contains("Nemesis", StringComparison.OrdinalIgnoreCase) ||
                containerName.Contains("Pandora", StringComparison.OrdinalIgnoreCase)) return 9992;
            if (containerName.Contains("FNIS", StringComparison.OrdinalIgnoreCase)) return 9993;
            return 9990;
        }

        private static string GetCustomToolsJsonPath(string gameInstallPath) =>
            Path.Combine(gameInstallPath, ".percival_staging", "custom_tools.json");

        private static void AddIfExists(List<ProtonToolEntry> list, string name, string path, string args, string outputContainer)
        {
            if (File.Exists(path))
                list.Add(new ProtonToolEntry { Name = name, ExePath = path, Arguments = args, OutputContainerName = outputContainer });
        }
        private static async Task<int> RunSimpleProcessAsync(string fileName, string arguments)
        {
            try
            {
                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false
                });
                if (proc == null) return -1;
                await proc.WaitForExitAsync();
                return proc.ExitCode;
            }
            catch { return -1; }
        }

        private static string? ResolveNativeLinuxLootCommand()
        {
            if (File.Exists("/usr/bin/LOOT")) return "/usr/bin/LOOT";
            if (File.Exists("/usr/local/bin/LOOT")) return "/usr/local/bin/LOOT";

            try
            {
                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = "flatpak",
                    Arguments = "info io.github.loot.loot",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false
                });
                if (proc != null)
                {
                    proc.WaitForExit(2000);
                    if (proc.ExitCode == 0) return "flatpak";
                }
            }
            catch { }

            return null;
        }

     private static void EnsureLootSkyrimSettings(string gameInstallPath, string steamAppId)
     {
         string? pfxDriveC = ResolveProtonDriveC(gameInstallPath, steamAppId);
         string lootDataDir = !string.IsNullOrEmpty(pfxDriveC)
             ? Path.Combine(pfxDriveC, "users", "steamuser", "AppData", "Local", "LOOT")
             : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "LOOT");

         string skyrimLocalPath = !string.IsNullOrEmpty(pfxDriveC)
             ? Path.Combine(pfxDriveC, "users", "steamuser", "AppData", "Local", "Skyrim Special Edition")
             : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "Skyrim Special Edition");

         Directory.CreateDirectory(lootDataDir);
         Directory.CreateDirectory(skyrimLocalPath);

         string settingsPath = Path.Combine(lootDataDir, "settings.toml");
         string toml =
             "game = \"Skyrim Special Edition\"\n\n" +
             "[[games]]\n" +
             "name = \"Skyrim Special Edition\"\n" +
             "type = \"Skyrim Special Edition\"\n" +
             "folder = \"Skyrim Special Edition\"\n" +
             $"path = \"{gameInstallPath.Replace("\\", "/")}\"\n" +
             $"local_path = \"{skyrimLocalPath.Replace("\\", "/")}\"\n";

         File.WriteAllText(settingsPath, toml);
     }

        private static string? ResolveCompatDataDirectory(string gameInstallPath, string steamAppId)
        {
            var dir = new DirectoryInfo(gameInstallPath);
            while (dir != null)
            {
                if (dir.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase))
                {
                    string candidate = Path.Combine(dir.FullName, "compatdata", steamAppId);
                    if (Directory.Exists(candidate)) return candidate;
                    break;
                }
                dir = dir.Parent;
            }

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] fallbacks =
            {
                Path.Combine(home, ".steam", "debian-installation", "steamapps", "compatdata", steamAppId),
                Path.Combine(home, ".local", "share", "Steam", "steamapps", "compatdata", steamAppId),
                Path.Combine(home, ".steam", "steam", "steamapps", "compatdata", steamAppId),
                Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam", "steamapps", "compatdata", steamAppId)
            };

            return fallbacks.FirstOrDefault(Directory.Exists);
        }

        private static string? ResolveProtonDriveC(string gameInstallPath, string steamAppId)
        {
            string? compat = ResolveCompatDataDirectory(gameInstallPath, steamAppId);
            if (string.IsNullOrEmpty(compat)) return null;
            string driveC = Path.Combine(compat, "pfx", "drive_c");
            return Directory.Exists(driveC) ? driveC : null;
        }

        private static string ResolveSteamClientRoot(string gameInstallPath)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] candidates =
            {
                Path.Combine(home, ".local", "share", "Steam"),
                Path.Combine(home, ".steam", "steam"),
                Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam")
            };
            return candidates.FirstOrDefault(Directory.Exists) ?? Path.Combine(home, ".local", "share", "Steam");
        }

        private static string? ResolveProtonExecutable(string gameInstallPath, string steamAppId)
        {
            var commonDirs = new List<string>();
            var dir = new DirectoryInfo(gameInstallPath);
            while (dir != null)
            {
                if (dir.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase))
                {
                    commonDirs.Add(Path.Combine(dir.FullName, "common"));
                    break;
                }
                dir = dir.Parent;
            }

            string steamRoot = ResolveSteamClientRoot(gameInstallPath);
            commonDirs.Add(Path.Combine(steamRoot, "steamapps", "common"));

            string[] preferredProtonFolders = { "Proton - Experimental", "Proton 9.0 (Beta)", "Proton 9.0", "Proton 8.0", "Proton 7.0" };

            foreach (var common in commonDirs.Distinct().Where(Directory.Exists))
            {
                foreach (var folder in preferredProtonFolders)
                {
                    string protonBin = Path.Combine(common, folder, "proton");
                    if (File.Exists(protonBin)) return protonBin;
                }

                var anyProton = Directory.GetDirectories(common, "Proton*")
                    .OrderByDescending(d => d)
                    .Select(d => Path.Combine(d, "proton"))
                    .FirstOrDefault(File.Exists);
                if (!string.IsNullOrEmpty(anyProton)) return anyProton;
            }

            string compatToolsDir = Path.Combine(steamRoot, "compatibilitytools.d");
            if (Directory.Exists(compatToolsDir))
            {
                var geProton = Directory.GetDirectories(compatToolsDir)
                    .OrderByDescending(d => d)
                    .Select(d => Path.Combine(d, "proton"))
                    .FirstOrDefault(File.Exists);
                if (!string.IsNullOrEmpty(geProton)) return geProton;
            }

            return null;
        }

        private static IEnumerable<string> SplitArguments(string args)
        {
            bool inQuotes = false;
            var current = new System.Text.StringBuilder();
            foreach (char c in args)
            {
                if (c == '"') { inQuotes = !inQuotes; continue; }
                if (char.IsWhiteSpace(c) && !inQuotes)
                {
                    if (current.Length > 0) { yield return current.ToString(); current.Clear(); }
                }
                else current.Append(c);
            }
            if (current.Length > 0) yield return current.ToString();
        }
    }
}
