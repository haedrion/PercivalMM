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

    public void SaveProfile(string gameInstallPath, PlaythroughProfile profile)
    {
        string profileDir = GetProfileFolder(gameInstallPath, profile.Name);
        Directory.CreateDirectory(profileDir);
        Directory.CreateDirectory(Path.Combine(profileDir, "Saves"));

        profile.LastModifiedUtc = DateTime.UtcNow;
        string filePath = Path.Combine(profileDir, "profile.json");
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
