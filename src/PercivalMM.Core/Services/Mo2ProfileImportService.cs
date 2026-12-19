using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PercivalMM.Core.Models;

namespace PercivalMM.Core.Services;

public static class Mo2ProfileImportService
{
    public sealed class Mo2ImportResult
    {
        public required PlaythroughProfile Profile { get; init; }
        public int ImportedSavesCount { get; init; }
        public int ImportedActorMeshesCount { get; init; }
        public int ImportedSeparatorsCount { get; init; }
        public int MatchedModsCount { get; init; }
        public List<string> MissingEnabledMods { get; init; } = new();
    }

    public sealed class Mo2BatchModImportResult
    {
        public int ImportedCount { get; init; }
        public int SkippedSeparatorsCount { get; init; }
        public int SkippedAlreadyInstalledCount { get; init; }
    }

    public static Mo2ImportResult ImportProfileFolder(
        string mo2ProfileDir,
        string gameInstallPath,
        string gameName,
        string steamAppId,
        IReadOnlyList<InstalledModItem> existingCoreMods,
        IReadOnlyList<InstalledModItem> existingAssetMods)
    {
        if (!Directory.Exists(mo2ProfileDir))
            throw new DirectoryNotFoundException($"MO2 profile folder not found: {mo2ProfileDir}");

        string profileName = new DirectoryInfo(mo2ProfileDir).Name;
        string profileId = Guid.NewGuid().ToString("N");

        var profile = new PlaythroughProfile
        {
            Id = profileId,
            Name = profileName,
            GameName = gameName,
            LastModifiedUtc = DateTime.UtcNow
        };

        // 1. Import Saves/ -> .percival_staging/Profiles/<SanitizedProfileName>/Saves/
        int importedSaves = ImportSavesToProfileFolder(mo2ProfileDir, gameInstallPath, profileName);

        // 2. Import actors/ -> .percival_staging/Mods/_mo2_actors_<SafeName>/Data/meshes/actors/
        var (actorsContainerDir, actorsDisplayName, importedActorMeshes) =
            ImportActorsContainer(mo2ProfileDir, gameInstallPath, gameName, profileName);

        // 3. Parse modlist.txt (MO2 stores highest priority at the BOTTOM -> reverse for PercivalMM #1..N)
        int separatorsCreated = 0;
        int matchedMods = 0;
        var missingEnabled = new List<string>();

        var existingByName = existingCoreMods.Concat(existingAssetMods)
            .GroupBy(m => m.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        string modlistPath = Path.Combine(mo2ProfileDir, "modlist.txt");
        int priority = 1;

        if (!string.IsNullOrEmpty(actorsContainerDir) && importedActorMeshes > 0)
        {
            profile.Mods.Add(new ProfileModEntry
            {
                Name = actorsDisplayName,
                FolderPath = actorsContainerDir,
                StagingPath = actorsContainerDir,
                IsEnabled = true,
                Priority = priority++,
                IsSeparator = false
            });
        }

        if (File.Exists(modlistPath))
        {
            var rawLines = File.ReadAllLines(modlistPath)
                .Select(l => l.Trim())
                .Where(l => !string.IsNullOrEmpty(l) && !l.StartsWith('#'))
                .Reverse()
                .ToList();

            foreach (string line in rawLines)
            {
                bool isEnabled = line.StartsWith('+');
                bool isDisabled = line.StartsWith('-');
                if (!isEnabled && !isDisabled) continue;

                string rawName = line.Substring(1).Trim();
                if (string.IsNullOrEmpty(rawName)) continue;

                if (rawName.EndsWith("_separator", StringComparison.OrdinalIgnoreCase))
                {
                    string sepTitle = rawName.Substring(0, rawName.Length - "_separator".Length).Trim();
                    if (string.IsNullOrEmpty(sepTitle)) sepTitle = "MO2 SECTION";

                    string sepDir = EnsureSeparatorContainer(gameInstallPath, gameName, sepTitle, priority);
                    profile.Mods.Add(new ProfileModEntry
                    {
                        Name = sepTitle,
                        FolderPath = sepDir,
                        StagingPath = sepDir,
                        IsEnabled = true,
                        Priority = priority++,
                        IsSeparator = true
                    });
                    separatorsCreated++;
                    continue;
                }

                if (existingByName.TryGetValue(rawName, out var matched))
                {
                    var entry = new ProfileModEntry
                    {
                        Name = matched.Name,
                        FolderPath = matched.FolderPath,
                        StagingPath = matched.StagingPath,
                        IsEnabled = isEnabled,
                        Priority = priority++,
                        IsSeparator = false
                    };

                    if (matched.Tier == ModTier.Assets)
                        profile.AssetPacks.Add(entry);
                    else
                        profile.Mods.Add(entry);

                    matchedMods++;
                }
                else
                {
                    if (isEnabled)
                        missingEnabled.Add(rawName);

                    profile.Mods.Add(new ProfileModEntry
                    {
                        Name = rawName,
                        FolderPath = string.Empty,
                        StagingPath = string.Empty,
                        IsEnabled = isEnabled,
                        Priority = priority++,
                        IsSeparator = false
                    });
                }
            }
        }

        new ProfileService().SaveProfile(gameInstallPath, profile);

        return new Mo2ImportResult
        {
            Profile = profile,
            ImportedSavesCount = importedSaves,
            ImportedActorMeshesCount = importedActorMeshes,
            ImportedSeparatorsCount = separatorsCreated,
            MatchedModsCount = matchedMods,
            MissingEnabledMods = missingEnabled
        };
    }
    public static Mo2BatchModImportResult ImportUnpackedModFolders(
        IEnumerable<string> mo2ModFolders,
        string gameInstallPath,
        string gameName,
        PlaythroughProfile? activeProfile = null)
    {
        int imported = 0;
        int skippedSeparators = 0;
        int skippedInstalled = 0;

        string containersRoot = ModContainerService.GetContainersRootDirectory(gameInstallPath);
        Directory.CreateDirectory(containersRoot);

        var existingDirs = Directory.GetDirectories(containersRoot);
        int nextPriority = existingDirs.Length + 1;

        var existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in existingDirs)
        {
            existingNames.Add(Path.GetFileName(dir));
            var m = ModContainerService.LoadManifest(dir);
            if (m != null && !string.IsNullOrWhiteSpace(m.DisplayName))
                existingNames.Add(m.DisplayName.Trim());
        }

        var profileEntryByName = activeProfile?.Mods
            .GroupBy(e => e.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        foreach (string srcDir in mo2ModFolders)
        {
            if (!Directory.Exists(srcDir)) continue;

            string displayName = new DirectoryInfo(srcDir).Name.Trim();
            if (string.IsNullOrEmpty(displayName)) continue;

            // 1. Auto-skip MO2 *_separator folders
            if (displayName.EndsWith("_separator", StringComparison.OrdinalIgnoreCase))
            {
                skippedSeparators++;
                continue;
            }

            string safeFolder = ModContainerService.SanitizeName(displayName);
            string containerDir = ModContainerService.GetContainerDirectory(gameInstallPath, safeFolder);

            // 2. Auto-skip already-installed mod containers
            if (Directory.Exists(containerDir) ||
                existingNames.Contains(displayName) ||
                existingNames.Contains(safeFolder))
            {
                skippedInstalled++;
                continue;
            }

            int? nexusModId = null;
            string? version = null;
            string? modUrl = null;
            string metaIni = Path.Combine(srcDir, "meta.ini");
            if (File.Exists(metaIni))
            {
                foreach (string rawLine in File.ReadAllLines(metaIni))
                {
                    string line = rawLine.Trim();
                    if (line.StartsWith("modid=", StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(line.Substring(6).Trim(), out int id) && id > 0)
                        nexusModId = id;
                    else if (line.StartsWith("version=", StringComparison.OrdinalIgnoreCase))
                        version = line.Substring(8).Trim();
                    else if (line.StartsWith("url=", StringComparison.OrdinalIgnoreCase))
                        modUrl = line.Substring(4).Trim();
                }
            }

            if (string.IsNullOrWhiteSpace(modUrl) && nexusModId.HasValue)
            {
                string? slug = ModContainerService.GetNexusGameSlug(gameName);
                string baseHost = "https://" + "www.nexusmods" + ".com";
                modUrl = !string.IsNullOrEmpty(slug)
                    ? $"{baseHost}/{slug}/mods/{nexusModId.Value}"
                    : $"{baseHost}/mods/{nexusModId.Value}";
            }

            string targetDataDir = Path.Combine(containerDir, "Data");
            Directory.CreateDirectory(targetDataDir);

            foreach (string file in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
            {
                string fileName = Path.GetFileName(file);
                if (fileName.Equals("meta.ini", StringComparison.OrdinalIgnoreCase)) continue;

                string rel = Path.GetRelativePath(srcDir, file);
                if (rel.StartsWith("Data/", StringComparison.OrdinalIgnoreCase) ||
                    rel.StartsWith("Data\\", StringComparison.OrdinalIgnoreCase))
                {
                    rel = rel.Substring(5);
                }

                string dest = Path.Combine(targetDataDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file, dest, overwrite: true);
            }

            // Inherit priority & enabled state if this mod was already queued in the active profile's modlist.txt!
            int assignedPriority = nextPriority++;
            bool assignedEnabled = true;
            if (profileEntryByName != null && profileEntryByName.TryGetValue(displayName, out var profEntry))
            {
                assignedPriority = profEntry.Priority;
                assignedEnabled = profEntry.IsEnabled;
            }

            ModContainerService.SaveManifest(containerDir, new ModContainerManifest
            {
                DisplayName = displayName,
                GameName = gameName,
                Tier = ModTier.Core,
                ItemKind = ModItemKind.StandardMod,
                IsEnabled = assignedEnabled,
                Priority = assignedPriority,
                NexusModId = nexusModId,
                InstalledVersion = version,
                ModPageUrl = modUrl,
                InstalledAtUtc = DateTime.UtcNow
            });

            existingNames.Add(displayName);
            existingNames.Add(safeFolder);
            imported++;
        }

        return new Mo2BatchModImportResult
        {
            ImportedCount = imported,
            SkippedSeparatorsCount = skippedSeparators,
            SkippedAlreadyInstalledCount = skippedInstalled
        };
    }

    private static int ImportSavesToProfileFolder(string mo2ProfileDir, string gameInstallPath, string profileName)
    {
        string? savesDir = Directory.GetDirectories(mo2ProfileDir)
            .FirstOrDefault(d => Path.GetFileName(d).Equals("saves", StringComparison.OrdinalIgnoreCase));

        if (string.IsNullOrEmpty(savesDir) || !Directory.Exists(savesDir))
            return 0;

        string vaultDir = ProfileService.GetProfileSavesDirectory(gameInstallPath, profileName);
        Directory.CreateDirectory(vaultDir);

        int count = 0;
        foreach (string file in Directory.GetFiles(savesDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(savesDir, file);
            string dest = Path.Combine(vaultDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
            count++;
        }

        return count;
    }

    private static (string ContainerDir, string DisplayName, int MeshCount) ImportActorsContainer(
        string mo2ProfileDir,
        string gameInstallPath,
        string gameName,
        string profileName)
    {
        string? actorsDir = Directory.GetDirectories(mo2ProfileDir)
            .FirstOrDefault(d => Path.GetFileName(d).Equals("actors", StringComparison.OrdinalIgnoreCase));

        if (string.IsNullOrEmpty(actorsDir) || !Directory.Exists(actorsDir))
            return (string.Empty, string.Empty, 0);

        var files = Directory.GetFiles(actorsDir, "*", SearchOption.AllDirectories);
        if (files.Length == 0)
            return (string.Empty, string.Empty, 0);

        string safeName = ModContainerService.SanitizeName(profileName).Replace(' ', '_');
        string containerFolder = $"_mo2_actors_{safeName}";
        string displayName = $"[MO2 Character] {profileName}";
        string containerDir = ModContainerService.GetContainerDirectory(gameInstallPath, containerFolder);
        string targetActorsRoot = Path.Combine(containerDir, "Data", "meshes", "actors");

        if (Directory.Exists(containerDir))
            Directory.Delete(containerDir, true);

        Directory.CreateDirectory(targetActorsRoot);

        foreach (string file in files)
        {
            string rel = Path.GetRelativePath(actorsDir, file);
            string dest = Path.Combine(targetActorsRoot, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
        }

        ModContainerService.SaveManifest(containerDir, new ModContainerManifest
        {
            DisplayName = displayName,
            GameName = gameName,
            Tier = ModTier.Core,
            ItemKind = ModItemKind.StandardMod,
            IsEnabled = true,
            Priority = 1
        });

        return (containerDir, displayName, files.Length);
    }

    private static string EnsureSeparatorContainer(string gameInstallPath, string gameName, string title, int priority)
    {
        string safeFolder = "_sep_" + ModContainerService.SanitizeName(title).Replace(' ', '_');
        string containerDir = ModContainerService.GetContainerDirectory(gameInstallPath, safeFolder);
        if (!Directory.Exists(containerDir))
        {
            Directory.CreateDirectory(containerDir);
            ModContainerService.SaveManifest(containerDir, new ModContainerManifest
            {
                DisplayName = title,
                GameName = gameName,
                Tier = ModTier.Core,
                ItemKind = ModItemKind.Separator,
                IsEnabled = true,
                Priority = priority
            });
        }
        return containerDir;
    }
}
