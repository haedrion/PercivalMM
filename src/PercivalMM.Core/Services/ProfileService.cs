using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using PercivalMM.Core.Models;

namespace PercivalMM.Core.Services;

public class ProfileService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string GetProfilesDirectory(string gameInstallPath)
        => Path.Combine(gameInstallPath, ModContainerService.StagingRootName, "Profiles");

    public static string GetProfileFolder(string gameInstallPath, string profileName)
        => Path.Combine(GetProfilesDirectory(gameInstallPath), ModContainerService.SanitizeName(profileName));

    public static string GetProfileSavesDirectory(string gameInstallPath, string profileName)
        => Path.Combine(GetProfileFolder(gameInstallPath, profileName), "Saves");

    public List<PlaythroughProfile> LoadProfiles(string gameInstallPath, string gameName)
    {
        string rootDir = GetProfilesDirectory(gameInstallPath);
        Directory.CreateDirectory(rootDir);

        MigrateLegacyFlatProfiles(gameInstallPath, rootDir);

        var profiles = new List<PlaythroughProfile>();
        foreach (string subDir in Directory.GetDirectories(rootDir))
        {
            string profileJsonPath = Path.Combine(subDir, "profile.json");
            if (!File.Exists(profileJsonPath)) continue;

            try
            {
                string json = File.ReadAllText(profileJsonPath);
                var profile = JsonSerializer.Deserialize<PlaythroughProfile>(json, JsonOptions);
                if (profile != null && profile.GameName.Equals(gameName, StringComparison.OrdinalIgnoreCase))
                    profiles.Add(profile);
            }
            catch
            {
                // Skip malformed profile files
            }
        }

        return profiles.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static string GetProfileHistoryDirectory(string gameInstallPath, string profileName)
        => Path.Combine(GetProfileFolder(gameInstallPath, profileName), ".history");

    public sealed class ProfileHistorySnapshot
    {
        public required string FilePath { get; init; }
        public required DateTime TimestampLocal { get; init; }
        public bool IsPinned { get; init; }
        public int EnabledCoreCount { get; init; }
        public int TotalCoreCount { get; init; }
        public List<string> EnabledModNames { get; init; } = new();
        public List<string> EnabledRootNames { get; init; } = new();
        public string DisplayLabel =>
            $"{(IsPinned ? "⭐ " : "")}{TimestampLocal:yyyy-MM-dd HH:mm:ss}  —  {EnabledCoreCount} / {TotalCoreCount} active";
        public override string ToString() => DisplayLabel;
    }

    public List<ProfileHistorySnapshot> ListProfileHistory(string gameInstallPath, string profileName)
    {
        string histDir = GetProfileHistoryDirectory(gameInstallPath, profileName);
        if (!Directory.Exists(histDir)) return new List<ProfileHistorySnapshot>();

        var files = Directory.GetFiles(histDir, "pinned_*.json")
            .Concat(Directory.GetFiles(histDir, "profile_*.json"))
            .ToList();

        var list = new List<ProfileHistorySnapshot>();
        foreach (string file in files)
        {
            try
            {
                var snap = JsonSerializer.Deserialize<PlaythroughProfile>(File.ReadAllText(file), JsonOptions);
                if (snap == null) continue;
                var coreMods = snap.Mods.Where(m => !m.IsSeparator).ToList();
                bool pinned = Path.GetFileName(file).StartsWith("pinned_", StringComparison.OrdinalIgnoreCase);

                list.Add(new ProfileHistorySnapshot
                {
                    FilePath = file,
                    TimestampLocal = File.GetLastWriteTime(file),
                    IsPinned = pinned,
                    EnabledCoreCount = coreMods.Count(m => m.IsEnabled),
                    TotalCoreCount = coreMods.Count,
                    EnabledModNames = coreMods.Where(m => m.IsEnabled).Select(m => m.Name).ToList(),
                    EnabledRootNames = snap.AssetPacks.Where(a => !a.IsSeparator && a.IsEnabled).Select(a => a.Name).ToList()
                });
            }
            catch { }
        }

        return list
            .OrderByDescending(s => s.IsPinned)
            .ThenByDescending(s => s.TimestampLocal)
            .ToList();
    }

    public string TogglePinHistorySnapshot(string snapshotFilePath)
    {
        if (!File.Exists(snapshotFilePath)) return snapshotFilePath;

        string dir = Path.GetDirectoryName(snapshotFilePath)!;
        string name = Path.GetFileName(snapshotFilePath);
        DateTime origTime = File.GetLastWriteTimeUtc(snapshotFilePath);

        string targetPath = name.StartsWith("pinned_", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(dir, "profile_" + name.Substring(7))
            : Path.Combine(dir, name.StartsWith("profile_", StringComparison.OrdinalIgnoreCase)
                ? "pinned_" + name.Substring(8)
                : "pinned_" + name);

        if (!snapshotFilePath.Equals(targetPath, StringComparison.OrdinalIgnoreCase))
        {
            File.Move(snapshotFilePath, targetPath, overwrite: true);
            File.SetLastWriteTimeUtc(targetPath, origTime);
        }

        return targetPath;
    }
    public PlaythroughProfile? RestoreHistorySnapshot(string gameInstallPath, string snapshotFilePath)
    {
        if (!File.Exists(snapshotFilePath)) return null;
        var restored = JsonSerializer.Deserialize<PlaythroughProfile>(File.ReadAllText(snapshotFilePath), JsonOptions);
        if (restored == null) return null;

        SaveProfile(gameInstallPath, restored, skipHistoryBackup: true);
        return restored;
    }

    public void SaveProfile(string gameInstallPath, PlaythroughProfile profile, bool skipHistoryBackup = false, bool forceHistorySnapshot = false)
    {
        string profileDir = GetProfileFolder(gameInstallPath, profile.Name);
        Directory.CreateDirectory(profileDir);
        Directory.CreateDirectory(Path.Combine(profileDir, "Saves"));

        string filePath = Path.Combine(profileDir, "profile.json");
        if (!skipHistoryBackup && File.Exists(filePath))
        {
            try
            {
                string histDir = GetProfileHistoryDirectory(gameInstallPath, profile.Name);
                Directory.CreateDirectory(histDir);

                var existingSnaps = Directory.GetFiles(histDir, "profile_*.json")
                    .OrderByDescending(f => f)
                    .ToList();

                bool isCooldownElapsed = existingSnaps.Count == 0 ||
                    (DateTime.UtcNow - File.GetLastWriteTimeUtc(existingSnaps[0])).TotalMinutes >= 2.0;

                if (forceHistorySnapshot || isCooldownElapsed)
                {
                    string stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss_fff");
                    File.Copy(filePath, Path.Combine(histDir, $"profile_{stamp}.json"), overwrite: true);

                    foreach (var old in Directory.GetFiles(histDir, "profile_*.json").OrderByDescending(f => f).Skip(10))
                    {
                        try { File.Delete(old); } catch { }
                    }
                }
            }
            catch { }
        }

        profile.LastModifiedUtc = DateTime.UtcNow;
        string json = JsonSerializer.Serialize(profile, JsonOptions);
        File.WriteAllText(filePath, json);
    }

    public void DeleteProfile(string gameInstallPath, PlaythroughProfile profile)
    {
        string profileDir = GetProfileFolder(gameInstallPath, profile.Name);
        if (Directory.Exists(profileDir))
            Directory.Delete(profileDir, recursive: true);

        string legacyJson = Path.Combine(GetProfilesDirectory(gameInstallPath), $"{profile.Id}.json");
        if (File.Exists(legacyJson))
            File.Delete(legacyJson);
    }

    private static void MigrateLegacyFlatProfiles(string gameInstallPath, string profilesRoot)
    {
        string stagingRoot = Path.Combine(gameInstallPath, ModContainerService.StagingRootName);
        foreach (string legacyFile in Directory.GetFiles(profilesRoot, "*.json"))
        {
            try
            {
                var profile = JsonSerializer.Deserialize<PlaythroughProfile>(File.ReadAllText(legacyFile), JsonOptions);
                if (profile == null || string.IsNullOrWhiteSpace(profile.Name)) continue;

                string targetDir = GetProfileFolder(gameInstallPath, profile.Name);
                string targetSaves = Path.Combine(targetDir, "Saves");
                Directory.CreateDirectory(targetSaves);

                string targetJson = Path.Combine(targetDir, "profile.json");
                if (!File.Exists(targetJson))
                    File.WriteAllText(targetJson, JsonSerializer.Serialize(profile, JsonOptions));

                foreach (string legacySavesRoot in new[]
                {
                    Path.Combine(stagingRoot, "Saves", profile.Id),
                    Path.Combine(stagingRoot, "ProfileSaves", profile.Id)
                })
                {
                    if (!Directory.Exists(legacySavesRoot)) continue;
                    foreach (string f in Directory.GetFiles(legacySavesRoot, "*", SearchOption.AllDirectories))
                    {
                        string rel = Path.GetRelativePath(legacySavesRoot, f);
                        string dest = Path.Combine(targetSaves, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        if (!File.Exists(dest))
                            File.Copy(f, dest, overwrite: false);
                    }
                    try { Directory.Delete(legacySavesRoot, recursive: true); } catch { }
                }

                File.Delete(legacyFile);
            }
            catch { }
        }
    }

    public PlaythroughProfile CaptureCurrentState(
        string profileName,
        string gameName,
        IEnumerable<InstalledModItem> mods,
        IEnumerable<InstalledModItem> assetPacks,
        string? existingId = null)
    {
        return new PlaythroughProfile
        {
            Id = existingId ?? Guid.NewGuid().ToString("N"),
            Name = profileName.Trim(),
            GameName = gameName,
            LastModifiedUtc = DateTime.UtcNow,
            Mods = mods.Select(m => new ProfileModEntry
            {
                Name = m.Name,
                FolderPath = m.FolderPath,
                StagingPath = m.StagingPath,
                IsEnabled = m.IsEnabled,
                Priority = m.Priority,
                IsSeparator = m.IsSeparator
            }).ToList(),
            AssetPacks = assetPacks.Select(a => new ProfileModEntry
            {
                Name = a.Name,
                FolderPath = a.FolderPath,
                StagingPath = a.StagingPath,
                IsEnabled = a.IsEnabled,
                Priority = a.Priority,
                IsSeparator = a.IsSeparator
            }).ToList()
        };
    }

    public void ApplyProfileToLists(
        PlaythroughProfile profile,
        IList<InstalledModItem> currentMods,
        IList<InstalledModItem> currentAssetPacks)
    {
        ApplyEntries(profile.Mods, currentMods);
        ApplyEntries(profile.AssetPacks, currentAssetPacks);
    }

    private static void ApplyEntries(List<ProfileModEntry> savedEntries, IList<InstalledModItem> liveItems)
    {
        var byName = savedEntries
            .GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        int nextPriority = savedEntries.Count + 1;

        foreach (var item in liveItems)
        {
            if (byName.TryGetValue(item.Name, out var saved))
            {
                item.IsEnabled = saved.IsEnabled;
                item.Priority = saved.Priority;
            }
            else
            {
                item.IsEnabled = false;
                item.Priority = nextPriority++;
            }
        }

        var sorted = liveItems.OrderBy(i => i.Priority).ToList();
        for (int i = 0; i < sorted.Count; i++)
        {
            sorted[i].Priority = i + 1;
            liveItems[i] = sorted[i];
        }
    }
}
