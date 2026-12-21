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

    public sealed class DiscoveredImportSource
    {
        public required string Kind { get; init; } // "MO2 Profile" | "Percival Profile" | "MO2 Mods Library" | "Percival Mods Library"
        public required string Title { get; init; }
        public required string Path { get; init; }
        public string? AssociatedModsDir { get; init; }
        public string DisplayLabel => $"[{Kind}] {Title} — {Path}";
        public override string ToString() => DisplayLabel;
    }

    public static List<DiscoveredImportSource> DiscoverImportableSources(string? currentGameInstallPath = null)
    {
        var results = new List<DiscoveredImportSource>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var scanRoots = new List<string>();
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (Directory.Exists(home))
        {
            scanRoots.Add(home);
            foreach (var sub in new[] { "Downloads", "Documents", "Desktop", "Games", "Modding", "Backups" })
            {
                string p = Path.Combine(home, sub);
                if (Directory.Exists(p)) scanRoots.Add(p);
            }
        }

        foreach (var mountBase in new[] { "/media", "/mnt", "/run/media" })
        {
            if (!Directory.Exists(mountBase)) continue;
            try
            {
                foreach (var lvl1 in Directory.GetDirectories(mountBase))
                {
                    scanRoots.Add(lvl1);
                    try
                    {
                        foreach (var lvl2 in Directory.GetDirectories(lvl1))
                            scanRoots.Add(lvl2);
                    }
                    catch { }
                }
            }
            catch { }
        }

        string currentStagingNorm = !string.IsNullOrWhiteSpace(currentGameInstallPath)
            ? Path.GetFullPath(Path.Combine(currentGameInstallPath, ModContainerService.StagingRootName))
            : string.Empty;

        foreach (string root in scanRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ScanDirectoryForSources(root, 0, 4, currentStagingNorm, seenPaths, results);
        }

        return results
            .OrderBy(r => r.Kind)
            .ThenBy(r => r.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void ScanDirectoryForSources(
        string dir,
        int depth,
        int maxDepth,
        string currentStagingNorm,
        HashSet<string> seenPaths,
        List<DiscoveredImportSource> results)
    {
        try
        {
            if (depth > maxDepth || !Directory.Exists(dir)) return;

            var dirInfo = new DirectoryInfo(dir);
            if (dirInfo.LinkTarget != null) return; // Never follow symlink loops (e.g. Wine dosdevices/z:)

            string dirName = dirInfo.Name;
            if (dirName.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                dirName.Equals("node_modules", StringComparison.OrdinalIgnoreCase) ||
                dirName.Equals(".cache", StringComparison.OrdinalIgnoreCase) ||
                dirName.Equals("lost+found", StringComparison.OrdinalIgnoreCase) ||
                dirName.Equals("timeshift", StringComparison.OrdinalIgnoreCase) ||
                dirName.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase) ||
                dirName.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase) ||
                dirName.Equals("dosdevices", StringComparison.OrdinalIgnoreCase) ||
                (dirName.Equals(".local", StringComparison.OrdinalIgnoreCase) && depth == 1))
                return;

            string fullDir = dirInfo.FullName;

            // 1. Check for Percival staging or visible backup folder (contains Profiles/ or Mods/)
            bool isCurrentStaging = !string.IsNullOrEmpty(currentStagingNorm) &&
                                    fullDir.Equals(currentStagingNorm, StringComparison.OrdinalIgnoreCase);

            string percivalProfilesDir = Path.Combine(fullDir, "Profiles");
            string percivalModsDir = Path.Combine(fullDir, "Mods");
            if (!isCurrentStaging && (Directory.Exists(percivalProfilesDir) || Directory.Exists(percivalModsDir)))
            {
                if (Directory.Exists(percivalProfilesDir))
                {
                    foreach (var jsonFile in Directory.GetFiles(percivalProfilesDir, "*.json", SearchOption.TopDirectoryOnly))
                    {
                        if (seenPaths.Add(jsonFile))
                        {
                            results.Add(new DiscoveredImportSource
                            {
                                Kind = "Percival Profile",
                                Title = Path.GetFileNameWithoutExtension(jsonFile),
                                Path = jsonFile,
                                AssociatedModsDir = Directory.Exists(percivalModsDir) ? percivalModsDir : null
                            });
                        }
                    }
                }

                if (Directory.Exists(percivalModsDir) && seenPaths.Add(percivalModsDir))
                {
                    results.Add(new DiscoveredImportSource
                    {
                        Kind = "Percival Mods Library",
                        Title = dirInfo.Name,
                        Path = percivalModsDir,
                        AssociatedModsDir = percivalModsDir
                    });
                }
            }

            // 2. Check for MO2 instance / backup root (ModOrganizer.ini or profiles/ + mods/)
            string[] immediateSubDirs = Directory.GetDirectories(fullDir);
            string mo2Ini = Path.Combine(fullDir, "ModOrganizer.ini");
            string mo2ProfilesSub = immediateSubDirs
                .FirstOrDefault(d => Path.GetFileName(d).Equals("profiles", StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
            string mo2ModsSub = immediateSubDirs
                .FirstOrDefault(d => Path.GetFileName(d).Equals("mods", StringComparison.OrdinalIgnoreCase)) ?? string.Empty;

        if (File.Exists(mo2Ini) || (!string.IsNullOrEmpty(mo2ProfilesSub) && Directory.Exists(mo2ProfilesSub)))
        {
            string? resolvedMods = ResolveMo2ModsDirectoryFromIniOrSibling(fullDir, mo2Ini, mo2ModsSub);
            if (!string.IsNullOrEmpty(resolvedMods) && Directory.Exists(resolvedMods) && seenPaths.Add(resolvedMods))
            {
                results.Add(new DiscoveredImportSource
                {
                    Kind = "MO2 Mods Library",
                    Title = new DirectoryInfo(fullDir).Name,
                    Path = resolvedMods,
                    AssociatedModsDir = resolvedMods
                });
            }

            if (!string.IsNullOrEmpty(mo2ProfilesSub) && Directory.Exists(mo2ProfilesSub))
            {
                try
                {
                    foreach (var profDir in Directory.GetDirectories(mo2ProfilesSub))
                    {
                        if (File.Exists(Path.Combine(profDir, "modlist.txt")) && seenPaths.Add(profDir))
                        {
                            results.Add(new DiscoveredImportSource
                            {
                                Kind = "MO2 Profile",
                                Title = $"{new DirectoryInfo(fullDir).Name} / {Path.GetFileName(profDir)}",
                                Path = profDir,
                                AssociatedModsDir = resolvedMods
                            });
                        }
                    }
                }
                catch { }
            }
        }
        else if (File.Exists(Path.Combine(fullDir, "modlist.txt")) && seenPaths.Add(fullDir))
        {
            // Standalone backed-up MO2 profile folder
            string? parentMods = null;
            var parent = Directory.GetParent(fullDir)?.Parent;
            if (parent != null)
            {
                string siblingMods = Path.Combine(parent.FullName, "mods");
                if (Directory.Exists(siblingMods)) parentMods = siblingMods;
            }

            results.Add(new DiscoveredImportSource
            {
                Kind = "MO2 Profile",
                Title = new DirectoryInfo(fullDir).Name,
                Path = fullDir,
                AssociatedModsDir = parentMods
            });
        }

            if (depth >= maxDepth) return;

            foreach (var subDir in immediateSubDirs)
            {
                ScanDirectoryForSources(subDir, depth + 1, maxDepth, currentStagingNorm, seenPaths, results);
            }
        }
        catch { }
    }

    private static string? ResolveMo2ModsDirectoryFromIniOrSibling(string instanceRoot, string mo2IniPath, string siblingModsDir)
    {
        if (File.Exists(mo2IniPath))
        {
            try
            {
                string? baseDir = null;
                string? modDir = null;
                foreach (var raw in File.ReadAllLines(mo2IniPath))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("base_directory=", StringComparison.OrdinalIgnoreCase))
                        baseDir = line.Substring("base_directory=".Length).Trim().Trim('"');
                    else if (line.StartsWith("mod_directory=", StringComparison.OrdinalIgnoreCase))
                        modDir = line.Substring("mod_directory=".Length).Trim().Trim('"');
                }

                foreach (var candidate in new[] { modDir, !string.IsNullOrEmpty(baseDir) ? Path.Combine(baseDir, "mods") : null })
                {
                    if (string.IsNullOrWhiteSpace(candidate)) continue;
                    string normalized = candidate.Replace('\\', '/');
                    if (Directory.Exists(normalized)) return normalized;

                    // Remap wiped-Windows drive paths (e.g. D:/Modding/SkyrimSE/mods -> sibling mods/)
                    string tailName = Path.GetFileName(normalized.TrimEnd('/'));
                    if (!string.IsNullOrEmpty(tailName))
                    {
                        string localMatch = Path.Combine(instanceRoot, tailName);
                        if (Directory.Exists(localMatch)) return localMatch;
                    }
                }
            }
            catch { }
        }

        return !string.IsNullOrEmpty(siblingModsDir) && Directory.Exists(siblingModsDir) ? siblingModsDir : null;
    }

    public static Mo2ImportResult ImportProfileAuto(
        string selectedPath,
        string gameInstallPath,
        string gameName,
        string steamAppId,
        IReadOnlyList<InstalledModItem> existingCoreMods,
        IReadOnlyList<InstalledModItem> existingAssetMods)
    {
        // Detect Percival profile (.json file or folder containing *.json / SaveVaults)
        if (File.Exists(selectedPath) && selectedPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return ImportPercivalProfileJson(selectedPath, gameInstallPath, gameName);

        if (Directory.Exists(selectedPath))
        {
            var jsonFiles = Directory.GetFiles(selectedPath, "*.json", SearchOption.TopDirectoryOnly);
            string profilesSub = Path.Combine(selectedPath, "Profiles");
            if (Directory.Exists(profilesSub))
                jsonFiles = jsonFiles.Concat(Directory.GetFiles(profilesSub, "*.json", SearchOption.TopDirectoryOnly)).ToArray();

            if (jsonFiles.Length > 0 && !File.Exists(Path.Combine(selectedPath, "modlist.txt")))
                return ImportPercivalProfileJson(jsonFiles[0], gameInstallPath, gameName);
        }

        return ImportProfileFolder(
            selectedPath,
            gameInstallPath,
            gameName,
            steamAppId,
            existingCoreMods,
            existingAssetMods);
    }

    private static Mo2ImportResult ImportPercivalProfileJson(
        string profileJsonPath,
        string gameInstallPath,
        string gameName)
    {
        string rawJson = File.ReadAllText(profileJsonPath);
        var imported = System.Text.Json.JsonSerializer.Deserialize<PlaythroughProfile>(rawJson)
            ?? throw new InvalidDataException("Selected Percival profile JSON is invalid.");

        imported.Id = Guid.NewGuid().ToString("N");
        imported.GameName = gameName;
        imported.LastModifiedUtc = DateTime.UtcNow;

        // Locate sibling SaveVaults / Saves & Mods folders in the backup root
        DirectoryInfo? parentDir = Directory.GetParent(profileJsonPath);
        DirectoryInfo? backupRoot = parentDir != null && parentDir.Name.Equals("Profiles", StringComparison.OrdinalIgnoreCase)
            ? parentDir.Parent
            : parentDir;

        int importedSaves = 0;
        if (backupRoot != null)
        {
            string[] saveCandidates =
            {
                Path.Combine(backupRoot.FullName, "SaveVaults", imported.Name),
                Path.Combine(backupRoot.FullName, "Profiles", imported.Name, "Saves")
            };

            foreach (var srcSaves in saveCandidates)
            {
                if (!Directory.Exists(srcSaves)) continue;
                string destVault = ProfileService.GetProfileSavesDirectory(gameInstallPath, imported.Name);
                Directory.CreateDirectory(destVault);
                foreach (var file in Directory.GetFiles(srcSaves, "*", SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(srcSaves, file);
                    string dest = Path.Combine(destVault, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Copy(file, dest, overwrite: true);
                    importedSaves++;
                }
            }

            // Copy any bundled Mods/<Container> that are missing in the target install
            string backupModsDir = Path.Combine(backupRoot.FullName, "Mods");
            if (Directory.Exists(backupModsDir))
            {
                var missingContainers = Directory.GetDirectories(backupModsDir);
                ImportUnpackedModFolders(missingContainers, gameInstallPath, gameName, imported);
            }
        }

        // Re-bind profile entries to matching local staged containers
        string localContainersRoot = ModContainerService.GetContainersRootDirectory(gameInstallPath);
        var localByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(localContainersRoot))
        {
            foreach (var dir in Directory.GetDirectories(localContainersRoot))
            {
                localByName[Path.GetFileName(dir)] = dir;
                var m = ModContainerService.LoadManifest(dir);
                if (m != null && !string.IsNullOrWhiteSpace(m.DisplayName))
                    localByName[m.DisplayName.Trim()] = dir;
            }
        }

        int matched = 0;
        int seps = 0;
        var missing = new List<string>();
        foreach (var entry in imported.Mods.Concat(imported.AssetPacks))
        {
            if (entry.IsSeparator)
            {
                string sepDir = EnsureSeparatorContainer(gameInstallPath, gameName, entry.Name, entry.Priority);
                entry.FolderPath = sepDir;
                entry.StagingPath = sepDir;
                seps++;
                continue;
            }

            if (localByName.TryGetValue(entry.Name.Trim(), out var localDir) ||
                localByName.TryGetValue(ModContainerService.SanitizeName(entry.Name), out localDir))
            {
                entry.FolderPath = localDir;
                entry.StagingPath = localDir;
                matched++;
            }
            else if (entry.IsEnabled)
            {
                missing.Add(entry.Name);
            }
        }

        new ProfileService().SaveProfile(gameInstallPath, imported);

        return new Mo2ImportResult
        {
            Profile = imported,
            ImportedSavesCount = importedSaves,
            ImportedActorMeshesCount = 0,
            ImportedSeparatorsCount = seps,
            MatchedModsCount = matched,
            MissingEnabledMods = missing
        };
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

            // 3. If source folder is already a Percival staged container (has manifest.json), copy verbatim
            string existingManifestPath = Path.Combine(srcDir, "manifest.json");
            if (File.Exists(existingManifestPath))
            {
                Directory.CreateDirectory(containerDir);
                foreach (string file in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(srcDir, file);
                    string dest = Path.Combine(containerDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Copy(file, dest, overwrite: true);
                }

                var copiedManifest = ModContainerService.LoadManifest(containerDir);
                if (copiedManifest != null)
                {
                    copiedManifest.GameName = gameName;
                    copiedManifest.DeployedSymlinks.Clear();
                    ModContainerService.SaveManifest(containerDir, copiedManifest);
                    existingNames.Add(copiedManifest.DisplayName);
                }

                existingNames.Add(displayName);
                existingNames.Add(safeFolder);
                imported++;
                continue;
            }

            // Normalize single wrapper subfolder (e.g. "Main Files/") when unpacked from an archive/MO2
            string payloadSourceDir = ResolveUnpackedPayloadRoot(srcDir);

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

            foreach (string file in Directory.GetFiles(payloadSourceDir, "*", SearchOption.AllDirectories))
            {
                string fileName = Path.GetFileName(file);
                if (fileName.Equals("meta.ini", StringComparison.OrdinalIgnoreCase)) continue;

                string rel = Path.GetRelativePath(payloadSourceDir, file);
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

    private static string ResolveUnpackedPayloadRoot(string srcDir)
    {
        var topFiles = Directory.GetFiles(srcDir)
            .Where(f => !Path.GetFileName(f).Equals("meta.ini", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var topDirs = Directory.GetDirectories(srcDir)
            .Where(d => !Path.GetFileName(d).Equals("fomod", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (topFiles.Length == 0 && topDirs.Length == 1)
        {
            string onlyDirName = Path.GetFileName(topDirs[0]);
            if (onlyDirName.Equals("Main Files", StringComparison.OrdinalIgnoreCase) ||
                onlyDirName.Equals("Core", StringComparison.OrdinalIgnoreCase) ||
                onlyDirName.Equals("00 Core", StringComparison.OrdinalIgnoreCase))
            {
                return topDirs[0];
            }
        }

        return srcDir;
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
