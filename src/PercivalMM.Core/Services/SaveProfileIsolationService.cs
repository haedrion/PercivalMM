using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PercivalMM.Core.Services
{
    public static class SaveProfileIsolationService
    {
        public static string SwitchProfileSaves(
            string gameInstallPath,
            string steamAppId,
            string? previousProfileId,
            string nextProfileId,
            string nextProfileName)
        {
            string? liveSavesDir = ResolveLiveSavesDirectory(gameInstallPath, steamAppId);
            if (string.IsNullOrEmpty(liveSavesDir))
                return "Save isolation skipped (save directory not initialized yet — launch game once first).";

            Directory.CreateDirectory(liveSavesDir);

            string profilesSavesRoot = Path.Combine(gameInstallPath, ".percival_staging", "ProfileSaves");
            Directory.CreateDirectory(profilesSavesRoot);

            // 1. Back up current live saves into the outgoing profile's vault (or bootstrap first profile)
            string outgoingId = !string.IsNullOrWhiteSpace(previousProfileId) ? previousProfileId : nextProfileId;
            string outgoingVault = Path.Combine(profilesSavesRoot, outgoingId);

            if (!string.IsNullOrWhiteSpace(previousProfileId) || !Directory.Exists(outgoingVault))
            {
                CopyDirectoryContents(liveSavesDir, outgoingVault, cleanTargetFirst: true);
            }

            // 2. If switching to a different profile, clear live saves and restore the incoming profile's vault
            if (!string.IsNullOrWhiteSpace(previousProfileId) && previousProfileId != nextProfileId)
            {
                ClearDirectoryContents(liveSavesDir);

                string incomingVault = Path.Combine(profilesSavesRoot, nextProfileId);
                if (Directory.Exists(incomingVault))
                {
                    CopyDirectoryContents(incomingVault, liveSavesDir, cleanTargetFirst: false);
                }

                int restoredCount = Directory.Exists(liveSavesDir)
                    ? Directory.GetFiles(liveSavesDir, "*", SearchOption.AllDirectories).Length
                    : 0;

                return $"💾 [Save Isolation] Swapped live saves -> '{nextProfileName}' ({restoredCount} save file(s)).";
            }

            return $"💾 [Save Isolation] Active save vault locked to '{nextProfileName}'.";
        }

        public static void DeleteProfileSaveVault(string gameInstallPath, string profileId)
        {
            if (string.IsNullOrWhiteSpace(gameInstallPath) || string.IsNullOrWhiteSpace(profileId)) return;
            string vault = Path.Combine(gameInstallPath, ".percival_staging", "ProfileSaves", profileId);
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
