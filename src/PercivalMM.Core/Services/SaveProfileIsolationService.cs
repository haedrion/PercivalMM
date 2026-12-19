using System;
using System.IO;
using System.Linq;

namespace PercivalMM.Core.Services
{
    public static class SaveProfileIsolationService
    {
        public static string SwitchProfileSaves(
            string gameInstallPath,
            string steamAppId,
            string? previousProfileName,
            string nextProfileName)
        {
            string? liveSavesDir = ResolveLiveSavesDirectory(gameInstallPath, steamAppId);
            if (string.IsNullOrEmpty(liveSavesDir))
                return "Save isolation skipped (save directory not initialized yet — launch game once first).";

            Directory.CreateDirectory(liveSavesDir);

            // 1. Back up current live saves into the outgoing profile's Saves/ folder
            if (!string.IsNullOrWhiteSpace(previousProfileName) &&
                !previousProfileName.Equals(nextProfileName, StringComparison.OrdinalIgnoreCase))
            {
                string outgoingVault = ProfileService.GetProfileSavesDirectory(gameInstallPath, previousProfileName);
                CopyDirectoryContents(liveSavesDir, outgoingVault, cleanTargetFirst: true);
            }

            string incomingVault = ProfileService.GetProfileSavesDirectory(gameInstallPath, nextProfileName);
            Directory.CreateDirectory(incomingVault);

            // 2. If switching profiles, swap live saves with the incoming profile's Saves/ folder
            if (!string.IsNullOrWhiteSpace(previousProfileName) &&
                !previousProfileName.Equals(nextProfileName, StringComparison.OrdinalIgnoreCase))
            {
                ClearDirectoryContents(liveSavesDir);
                CopyDirectoryContents(incomingVault, liveSavesDir, cleanTargetFirst: false);

                int restoredCount = Directory.GetFiles(liveSavesDir, "*", SearchOption.AllDirectories).Length;
                return $"💾 [Save Isolation] Swapped live saves -> 'Profiles/{ModContainerService.SanitizeName(nextProfileName)}/Saves' ({restoredCount} file(s)).";
            }

            // 3. First load / active profile sync: copy any staged saves not yet in liveSavesDir, and mirror back
            CopyDirectoryContents(incomingVault, liveSavesDir, cleanTargetFirst: false);
            CopyDirectoryContents(liveSavesDir, incomingVault, cleanTargetFirst: false);

            return $"💾 [Save Isolation] Active save vault locked to 'Profiles/{ModContainerService.SanitizeName(nextProfileName)}/Saves'.";
        }

        public static void DeleteProfileSaveVault(string gameInstallPath, string profileName)
        {
            if (string.IsNullOrWhiteSpace(gameInstallPath) || string.IsNullOrWhiteSpace(profileName)) return;
            string vault = ProfileService.GetProfileSavesDirectory(gameInstallPath, profileName);
            if (Directory.Exists(vault))
            {
                try { Directory.Delete(vault, true); } catch { }
            }
        }

        private static string? ResolveLiveSavesDirectory(string gameInstallPath, string steamAppId)
        {
            string? driveC = ResolveProtonDriveC(gameInstallPath, steamAppId);
            if (string.IsNullOrEmpty(driveC)) return null;

            string docs = Path.Combine(driveC, "users", "steamuser", "Documents");
            string localAppData = Path.Combine(driveC, "users", "steamuser", "AppData", "Local");

            return steamAppId switch
            {
                "489830" => Path.Combine(docs, "My Games", "Skyrim Special Edition", "Saves"),
                "292030" => Path.Combine(docs, "The Witcher 3", "gamesaves"),
                "435150" => Path.Combine(docs, "Larian Studios", "Divinity Original Sin 2 Definitive Edition", "PlayerProfiles"),
                "1091500" => Path.Combine(driveC, "users", "steamuser", "Saved Games", "CD Projekt Red", "Cyberpunk 2077"),
                "892970" => Path.Combine(localAppData, "..", "LocalLow", "IronGate", "Valheim", "worlds_local"),
                _ => null
            };
        }

        private static string? ResolveProtonDriveC(string gameInstallPath, string steamAppId)
        {
            var dir = new DirectoryInfo(gameInstallPath);
            while (dir != null)
            {
                if (dir.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase))
                {
                    string driveC = Path.Combine(dir.FullName, "compatdata", steamAppId, "pfx", "drive_c");
                    if (Directory.Exists(driveC)) return driveC;
                    break;
                }
                dir = dir.Parent;
            }

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] fallbacks =
            {
                Path.Combine(home, ".steam", "debian-installation", "steamapps", "compatdata", steamAppId, "pfx", "drive_c"),
                Path.Combine(home, ".local", "share", "Steam", "steamapps", "compatdata", steamAppId, "pfx", "drive_c"),
                Path.Combine(home, ".steam", "steam", "steamapps", "compatdata", steamAppId, "pfx", "drive_c"),
                Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam", "steamapps", "compatdata", steamAppId, "pfx", "drive_c")
            };

            return fallbacks.FirstOrDefault(Directory.Exists);
        }

        private static void ClearDirectoryContents(string dir)
        {
            if (!Directory.Exists(dir)) return;
            foreach (var file in Directory.GetFiles(dir))
                File.Delete(file);
            foreach (var sub in Directory.GetDirectories(dir))
                Directory.Delete(sub, true);
        }

        private static void CopyDirectoryContents(string sourceDir, string targetDir, bool cleanTargetFirst)
        {
            if (cleanTargetFirst && Directory.Exists(targetDir))
                ClearDirectoryContents(targetDir);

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
    }
}
