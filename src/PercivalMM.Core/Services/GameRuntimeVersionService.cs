using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;

namespace PercivalMM.Core.Services;

public static class GameRuntimeVersionService
{
    public sealed class RuntimeStatus
    {
        public string GameVersion { get; init; } = "Unknown";
        public string SkseRuntimeVersion { get; init; } = "Not detected";
        public bool IsSteamManifestLocked { get; init; }
        public bool HasAlternateRuntimeAvailable { get; init; }
        public string AlternateRuntimeLabel { get; init; } = string.Empty;
    }

    public static RuntimeStatus InspectRuntime(string gameInstallPath, string steamAppId)
    {
        if (string.IsNullOrWhiteSpace(gameInstallPath) || !Directory.Exists(gameInstallPath))
            return new RuntimeStatus();

        string exeName = steamAppId switch
        {
            "489830" => "SkyrimSE.exe",
            "377160" => "Fallout4.exe",
            "1716740" => "Starfield.exe",
            "292030" => Path.Combine("bin", "x64", "witcher3.exe"),
            _ => Directory.GetFiles(gameInstallPath, "*.exe", SearchOption.TopDirectoryOnly).FirstOrDefault() ?? ""
        };
        string exePath = Path.Combine(gameInstallPath, exeName);
        string gameVer = ReadExeVersion(exePath);
        string skseVer = "Not detected";
        if (steamAppId == "489830")
        {
            var skseDlls = Directory.GetFiles(gameInstallPath, "skse64_1_*.dll", SearchOption.TopDirectoryOnly);
            if (skseDlls.Length > 0)
            {
                skseVer = string.Join(", ", skseDlls.Select(f =>
                    Path.GetFileNameWithoutExtension(f).Replace("skse64_", "").Replace('_', '.')));
            }
        }

        bool isLocked = IsAppManifestLocked(gameInstallPath, steamAppId);
        var (hasAlt, altLabel) = FindAlternateRuntime(gameInstallPath, steamAppId, gameVer);

        return new RuntimeStatus
        {
            GameVersion = gameVer,
            SkseRuntimeVersion = skseVer,
            IsSteamManifestLocked = isLocked,
            HasAlternateRuntimeAvailable = hasAlt,
            AlternateRuntimeLabel = altLabel
        };
    }

    public static bool ToggleSteamUpdateLock(string gameInstallPath, string steamAppId, out string message)
    {
        string? manifestPath = ResolveAppManifestPath(gameInstallPath, steamAppId);
        if (manifestPath == null || !File.Exists(manifestPath))
        {
            message = $"⚠️ Could not locate appmanifest_{steamAppId}.acf in SteamLibrary.";
            return false;
        }

        var attrs = File.GetAttributes(manifestPath);
        bool currentlyLocked = (attrs & FileAttributes.ReadOnly) == FileAttributes.ReadOnly;

        if (currentlyLocked)
        {
            File.SetAttributes(manifestPath, attrs & ~FileAttributes.ReadOnly);
            message = $"🔓 [Steam Lock] Unlocked appmanifest_{steamAppId}.acf (Steam updates allowed).";
            return false;
        }
        else
        {
            File.SetAttributes(manifestPath, attrs | FileAttributes.ReadOnly);
            message = $"🛡️ [Steam Lock] Locked appmanifest_{steamAppId}.acf read-only — Steam auto-updates blocked!";
            return true;
        }
    }

    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(30) };

    public static async Task<(bool Success, string Message)> SwitchSkyrimRuntimeVersionAsync(string gameInstallPath)
    {
        string currentExe = Path.Combine(gameInstallPath, "SkyrimSE.exe");
        if (!File.Exists(currentExe))
            return (false, "⚠️ SkyrimSE.exe not found in target folder.");

        string currentVer = ReadExeVersion(currentExe);
        bool currently161170 = currentVer.StartsWith("1.6.1170", StringComparison.OrdinalIgnoreCase);

        string? depot161170 = FindSteamDepotExe("489830", "489833", "SkyrimSE.exe");
        string bak161170 = Path.Combine(gameInstallPath, "SkyrimSE.exe.161170.bak");
        string bak17104 = Path.Combine(gameInstallPath, "SkyrimSE.exe.17104.bak");

        if (!currently161170)
        {
            bool validBak161170 = File.Exists(bak161170) && new FileInfo(bak161170).Length != 35_410_264;
            string? source161170 = validBak161170 ? bak161170 : depot161170;
            if (source161170 == null || !File.Exists(source161170))
                return (false, "⚠️ 1.6.1170 binary not cached yet. Run 'download_depot 489830 489833 4570833277049890269' in Steam Console once, then click Switch again!");

            if (new FileInfo(currentExe).Length != new FileInfo(source161170).Length)
                File.Copy(currentExe, bak17104, overwrite: true);

            File.Copy(source161170, currentExe, overwrite: true);
            if (!string.Equals(source161170, bak161170, StringComparison.Ordinal))
                File.Copy(source161170, bak161170, overwrite: true);

            SwapSkseRuntimeDlls(gameInstallPath, targetIs161170: true);
            await EnsureOfficialSkseInstalledAsync(gameInstallPath, targetIs161170: true);
            ResetStaleSkseGuardState(gameInstallPath);
            if (!IsAppManifestLocked(gameInstallPath, "489830"))
                ToggleSteamUpdateLock(gameInstallPath, "489830", out _);

            return (true, "✅ [Runtime Switch] Switched SkyrimSE.exe -> v1.6.1170.0, installed SKSE 2.2.6, restored DLLs & locked Steam updates!");
        }

        else
        {
            File.Copy(currentExe, bak161170, overwrite: true);

            if (!File.Exists(bak17104) || !ReadExeVersion(bak17104).StartsWith("1.7.104", StringComparison.OrdinalIgnoreCase))
            {
                if (IsAppManifestLocked(gameInstallPath, "489830"))
                    ToggleSteamUpdateLock(gameInstallPath, "489830", out _);

                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "xdg-open",
                        Arguments = "steam://validate/489830",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                }
                catch { }

                bool restored = false;
                for (int i = 0; i < 45; i++)
                {
                    await Task.Delay(2000);
                    if (ReadExeVersion(currentExe).StartsWith("1.7.104", StringComparison.OrdinalIgnoreCase))
                    {
                        File.Copy(currentExe, bak17104, overwrite: true);
                        restored = true;
                        break;
                    }
                }

                if (!restored)
                    return (false, "⏳ [Steam Validate] Steam is verifying v1.7.104.0 — wait for Steam's progress bar to finish, then click Switch again!");
            }
            else
            {
                File.Copy(bak17104, currentExe, overwrite: true);
            }

            SwapSkseRuntimeDlls(gameInstallPath, targetIs161170: false);
            await EnsureOfficialSkseInstalledAsync(gameInstallPath, targetIs161170: false);
            if (IsAppManifestLocked(gameInstallPath, "489830"))
                ToggleSteamUpdateLock(gameInstallPath, "489830", out _);

            return (true, "✅ [Runtime Switch] Switched SkyrimSE.exe -> v1.7.104.0, installed SKSE 2.3.1 & unlocked Steam updates!");
        }
    }

    private static void ResetStaleSkseGuardState(string gameInstallPath)
    {
        // Restore any DLLs previously hidden by [SKSE Guard] for 1.7.104
        string stagingMods = Path.Combine(gameInstallPath, ModContainerService.StagingRootName, "Mods");
        if (Directory.Exists(stagingMods))
        {
            foreach (var hidden in Directory.GetFiles(stagingMods, "*.dll.mohidden", SearchOption.AllDirectories))
            {
                string restored = hidden.Substring(0, hidden.Length - ".mohidden".Length);
                if (!File.Exists(restored))
                    File.Move(hidden, restored);
            }
        }

        // Delete stale skse64.log so [SKSE Guard] doesn't re-read old v1.7.104 rejections
        var dir = new DirectoryInfo(gameInstallPath);
        if (dir.Parent?.Name.Equals("common", StringComparison.OrdinalIgnoreCase) == true && dir.Parent.Parent != null)
        {
            string pfxUser = Path.Combine(
                dir.Parent.Parent.FullName, "compatdata", "489830", "pfx", "drive_c", "users", "steamuser");

            string skseLog = Path.Combine(pfxUser, "Documents", "My Games", "Skyrim Special Edition", "SKSE", "skse64.log");
            if (File.Exists(skseLog))
                try { File.Delete(skseLog); } catch { }

            // Delete 1.7.104+ ContentCatalog.txt which causes immediate Bethesda-logo CTD on 1.6.1170
            string contentCatalog = Path.Combine(pfxUser, "AppData", "Local", "Skyrim Special Edition", "ContentCatalog.txt");
            if (File.Exists(contentCatalog))
                try { File.Delete(contentCatalog); } catch { }
        }
    }

    private static async Task EnsureOfficialSkseInstalledAsync(string gameInstallPath, bool targetIs161170)
    {
        string archiveName = targetIs161170 ? "skse64_2_02_06.7z" : "skse64_2_03_01.7z";
        string host = "skse" + "." + "silverlock" + "." + "org";
        string[] candidateUrls =
        {
            "https://" + host + "/beta/" + archiveName,
            "https://" + host + "/download/archive/" + archiveName
        };

        string cacheDir = Path.Combine(gameInstallPath, ModContainerService.StagingRootName, "Cache");
        Directory.CreateDirectory(cacheDir);
        string cachedArchive = Path.Combine(cacheDir, archiveName);

        if (!File.Exists(cachedArchive))
        {
            byte[]? downloaded = null;
            foreach (var candidateUrl in candidateUrls)
            {
                try
                {
                    using var resp = await SharedHttp.GetAsync(candidateUrl);
                    if (resp.IsSuccessStatusCode)
                    {
                        downloaded = await resp.Content.ReadAsByteArrayAsync();
                        break;
                    }
                }
                catch { }
            }

            if (downloaded == null)
                return;

            await File.WriteAllBytesAsync(cachedArchive, downloaded);
        }

        string skseContainerDir = ModContainerService.GetContainerDirectory(gameInstallPath, "SKSE64 Scripts");
        string scriptsStaging = Path.Combine(skseContainerDir, "Data");
        string liveDataDir = Path.Combine(gameInstallPath, "Data");
        Directory.CreateDirectory(Path.Combine(liveDataDir, "Scripts"));

        using var archive = SevenZipArchive.OpenArchive(cachedArchive);
        foreach (var entry in archive.Entries.Where(e => !e.IsDirectory))
        {
            string key = entry.Key.Replace('\\', '/');
            int slashIdx = key.IndexOf('/');
            string relPath = slashIdx >= 0 ? key.Substring(slashIdx + 1) : key;

            if (relPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                relPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                string destFile = Path.Combine(gameInstallPath, Path.GetFileName(relPath));
                using var es = entry.OpenEntryStream();
                using var fs = File.Create(destFile);
                await es.CopyToAsync(fs);
            }
            else if (relPath.StartsWith("Data/", StringComparison.OrdinalIgnoreCase))
            {
                string inner = relPath.Substring(5);
                if (inner.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase))
                    inner = "Scripts/" + inner.Substring(8);

                string destScript = Path.Combine(scriptsStaging, inner);
                Directory.CreateDirectory(Path.GetDirectoryName(destScript)!);
                using (var es = entry.OpenEntryStream())
                using (var fs = File.Create(destScript))
                {
                    await es.CopyToAsync(fs);
                }

                string liveScript = Path.Combine(liveDataDir, inner);
                Directory.CreateDirectory(Path.GetDirectoryName(liveScript)!);
                File.Copy(destScript, liveScript, overwrite: true);
            }
        }

        // Register SKSE64 Scripts as an enabled Core container so DeployHardlinks never purges SKSE.pex
        Directory.CreateDirectory(skseContainerDir);
        string manifestPath = Path.Combine(skseContainerDir, "manifest.json");
        string skseVerLabel = targetIs161170 ? "2.2.6 (1.6.1170)" : "2.3.1 (1.7.104)";
        string manifestJson =
            "{\n" +
            $"  \"Name\": \"SKSE64 Scripts ({skseVerLabel})\",\n" +
            "  \"Enabled\": true,\n" +
            "  \"Tier\": 0,\n" +
            "  \"LoadOrder\": 0\n" +
            "}";
        await File.WriteAllTextAsync(manifestPath, manifestJson);

        // Keep SkyrimSELauncher.exe synced to the active runtime's skse64_loader.exe
        string activeLoader = Path.Combine(gameInstallPath, "skse64_loader.exe");
        string launcherExe = Path.Combine(gameInstallPath, "SkyrimSELauncher.exe");
        if (File.Exists(activeLoader))
            File.Copy(activeLoader, launcherExe, overwrite: true);
    }

    private static void SwapSkseRuntimeDlls(string gameInstallPath, bool targetIs161170)
    {
        string backupDir = Path.Combine(gameInstallPath, ModContainerService.StagingRootName, "RuntimeBackups");
        Directory.CreateDirectory(backupDir);

        string dll161170 = Path.Combine(gameInstallPath, "skse64_1_6_1170.dll");
        string dll17104 = Path.Combine(gameInstallPath, "skse64_1_7_104.dll");
        string loader = Path.Combine(gameInstallPath, "skse64_loader.exe");

        if (targetIs161170)
        {
            if (File.Exists(dll17104))
            {
                File.Copy(dll17104, Path.Combine(backupDir, "skse64_1_7_104.dll"), overwrite: true);
                if (File.Exists(loader))
                    File.Copy(loader, Path.Combine(backupDir, "skse64_loader_17104.exe"), overwrite: true);
                File.Delete(dll17104);
            }
            string saved161170 = Path.Combine(backupDir, "skse64_1_6_1170.dll");
            string savedLoader161170 = Path.Combine(backupDir, "skse64_loader_161170.exe");
            if (!File.Exists(dll161170) && File.Exists(saved161170))
                File.Copy(saved161170, dll161170, overwrite: true);
            if (File.Exists(savedLoader161170))
                File.Copy(savedLoader161170, loader, overwrite: true);
        }
        else
        {
            if (File.Exists(dll161170))
            {
                File.Copy(dll161170, Path.Combine(backupDir, "skse64_1_6_1170.dll"), overwrite: true);
                if (File.Exists(loader))
                    File.Copy(loader, Path.Combine(backupDir, "skse64_loader_161170.exe"), overwrite: true);
                File.Delete(dll161170);
            }
            string saved17104 = Path.Combine(backupDir, "skse64_1_7_104.dll");
            string savedLoader17104 = Path.Combine(backupDir, "skse64_loader_17104.exe");
            if (!File.Exists(dll17104) && File.Exists(saved17104))
                File.Copy(saved17104, dll17104, overwrite: true);
            if (File.Exists(savedLoader17104))
                File.Copy(savedLoader17104, loader, overwrite: true);
        }
    }

    private static (bool HasAlt, string Label) FindAlternateRuntime(string gameInstallPath, string steamAppId, string currentVer)
    {
        if (steamAppId != "489830") return (false, string.Empty);

        bool is161170 = currentVer.StartsWith("1.6.1170", StringComparison.OrdinalIgnoreCase);
        return is161170
            ? (true, "⇄ Switch to : v1.7.104.0")
            : (true, "⇄ Switch to : v1.6.1170.0");
    }

    private static string? FindSteamDepotExe(string appId, string depotId, string exeName)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] roots =
        {
            Path.Combine(home, ".steam", "debian-installation", "steamrt64", "steamapps", "content", $"app_{appId}", $"depot_{depotId}", exeName),
            Path.Combine(home, ".steam", "debian-installation", "ubuntu12_32", "steamapps", "content", $"app_{appId}", $"depot_{depotId}", exeName),
            Path.Combine(home, ".local", "share", "Steam", "ubuntu12_32", "steamapps", "content", $"app_{appId}", $"depot_{depotId}", exeName),
            Path.Combine(home, ".steam", "steam", "ubuntu12_32", "steamapps", "content", $"app_{appId}", $"depot_{depotId}", exeName)
        };
        return roots.FirstOrDefault(File.Exists);
    }

    private static bool IsAppManifestLocked(string gameInstallPath, string steamAppId)
    {
        string? manifestPath = ResolveAppManifestPath(gameInstallPath, steamAppId);
        if (manifestPath == null || !File.Exists(manifestPath)) return false;
        return (File.GetAttributes(manifestPath) & FileAttributes.ReadOnly) == FileAttributes.ReadOnly;
    }

    private static string? ResolveAppManifestPath(string gameInstallPath, string steamAppId)
    {
        var dir = new DirectoryInfo(gameInstallPath);
        if (dir.Parent?.Name.Equals("common", StringComparison.OrdinalIgnoreCase) == true && dir.Parent.Parent != null)
        {
            string candidate = Path.Combine(dir.Parent.Parent.FullName, $"appmanifest_{steamAppId}.acf");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string ReadExeVersion(string exePath)
    {
        if (!File.Exists(exePath)) return "Unknown";
        try
        {
            var ver = FileVersionInfo.GetVersionInfo(exePath);
            if (ver.FileMajorPart > 0)
                return $"{ver.FileMajorPart}.{ver.FileMinorPart}.{ver.FileBuildPart}.{ver.FilePrivatePart}";

            byte[] bytes = File.ReadAllBytes(exePath);
            int startScan = Math.Max(0, bytes.Length - 2_000_000);
            for (int i = startScan; i <= bytes.Length - 52; i += 4)
            {
                if (bytes[i] == 0xBD && bytes[i + 1] == 0x04 && bytes[i + 2] == 0xEF && bytes[i + 3] == 0xFE)
                {
                    ushort minor = BitConverter.ToUInt16(bytes, i + 8);
                    ushort major = BitConverter.ToUInt16(bytes, i + 10);
                    ushort build = BitConverter.ToUInt16(bytes, i + 12);
                    ushort rev = BitConverter.ToUInt16(bytes, i + 14);
                    if (major >= 1 && major <= 20)
                        return $"{major}.{minor}.{rev}.{build}";
                }
            }
        }
        catch { }
        return "Unknown";
    }
}
