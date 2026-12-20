using System;
using System.IO;
using System.Runtime.InteropServices;

namespace PercivalMM.Core.Services
{
    public static class SteamManifestLockService
    {
        public static string? ResolveManifestPath(string gameInstallPath, string steamAppId)
        {
            if (string.IsNullOrWhiteSpace(gameInstallPath) || string.IsNullOrWhiteSpace(steamAppId))
                return null;

            var commonDir = Directory.GetParent(gameInstallPath);
            var steamAppsDir = commonDir?.Parent;
            if (steamAppsDir == null) return null;

            string manifestPath = Path.Combine(steamAppsDir.FullName, $"appmanifest_{steamAppId}.acf");
            return File.Exists(manifestPath) ? manifestPath : null;
        }

        private static string GetLockPreferencePath(string gameInstallPath)
        {
            string stagingDir = Path.Combine(gameInstallPath, ".percival_staging");
            Directory.CreateDirectory(stagingDir);
            return Path.Combine(stagingDir, "steam_lock.txt");
        }

        public static bool GetDesiredLockState(string gameInstallPath)
        {
            if (string.IsNullOrWhiteSpace(gameInstallPath) || !Directory.Exists(gameInstallPath))
                return false;

            try
            {
                string prefPath = GetLockPreferencePath(gameInstallPath);
                if (File.Exists(prefPath))
                {
                    return File.ReadAllText(prefPath).Trim()
                        .Equals("locked", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { }

            return false;
        }

        public static void SaveDesiredLockState(string gameInstallPath, bool locked)
        {
            if (string.IsNullOrWhiteSpace(gameInstallPath) || !Directory.Exists(gameInstallPath))
                return;

            try
            {
                string prefPath = GetLockPreferencePath(gameInstallPath);
                File.WriteAllText(prefPath, locked ? "locked" : "unlocked");
            }
            catch { }
        }

        public static bool IsManifestReadOnly(string gameInstallPath, string steamAppId)
        {
            string? manifestPath = ResolveManifestPath(gameInstallPath, steamAppId);
            if (manifestPath == null) return false;

            try
            {
                if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    UnixFileMode mode = File.GetUnixFileMode(manifestPath);
                    bool ownerWritable = (mode & UnixFileMode.UserWrite) != 0;
                    bool groupWritable = (mode & UnixFileMode.GroupWrite) != 0;
                    return !ownerWritable && !groupWritable;
                }

                var attrs = File.GetAttributes(manifestPath);
                return (attrs & FileAttributes.ReadOnly) != 0;
            }
            catch
            {
                return false;
            }
        }

        public static (bool IsLocked, string Message) SetManifestLock(
            string gameInstallPath,
            string steamAppId,
            bool lockUpdates,
            bool persistPreference = true)
        {
            if (persistPreference)
                SaveDesiredLockState(gameInstallPath, lockUpdates);

            string? manifestPath = ResolveManifestPath(gameInstallPath, steamAppId);
            if (manifestPath == null)
                return (false, $"⚠️ [Steam Lock] appmanifest_{steamAppId}.acf not found.");

            try
            {
                if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    File.SetUnixFileMode(manifestPath, lockUpdates
                        ? (UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead)
                        : (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead));
                }
                else
                {
                    var attrs = File.GetAttributes(manifestPath);
                    File.SetAttributes(manifestPath, lockUpdates
                        ? (attrs | FileAttributes.ReadOnly)
                        : (attrs & ~FileAttributes.ReadOnly));
                }

                bool verifiedLocked = IsManifestReadOnly(gameInstallPath, steamAppId);
                return verifiedLocked
                    ? (true, $"🔒 [Steam Lock] Locked appmanifest_{steamAppId}.acf (chmod 0444) — Steam auto-updates blocked.")
                    : (false, $"🔓 [Steam Lock] Unlocked appmanifest_{steamAppId}.acf (chmod 0644) — Steam updates allowed.");
            }
            catch (Exception ex)
            {
                return (IsManifestReadOnly(gameInstallPath, steamAppId), $"❌ [Steam Lock Error] {ex.Message}");
            }
        }

        public static bool EnsurePersistedLockOnStartup(string gameInstallPath, string steamAppId)
        {
            bool desiredLocked = GetDesiredLockState(gameInstallPath);
            if (desiredLocked)
            {
                var (isLocked, _) = SetManifestLock(gameInstallPath, steamAppId, lockUpdates: true, persistPreference: false);
                return isLocked;
            }

            return IsManifestReadOnly(gameInstallPath, steamAppId);
        }
    }
}
