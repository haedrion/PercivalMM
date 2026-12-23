using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using PercivalMM.Core.Models;

namespace PercivalMM.Core.Services
{
    public class ModContainerManifest
    {
        public string DisplayName { get; set; } = string.Empty;
        public string GameName { get; set; } = string.Empty;
        public ModTier Tier { get; set; } = ModTier.Core;
        public bool IsEnabled { get; set; } = true;
        public int Priority { get; set; } = 999;
        public ModItemKind ItemKind { get; set; } = ModItemKind.StandardMod;
        public string CategoryGroup { get; set; } = "General";
        public string AccentColorHex { get; set; } = "#E54E00";
        public int SeparatorLevel { get; set; } = 1;
        public bool DeployToGameRoot { get; set; }
        public bool RequiresD3d11Override { get; set; }
        public bool RequiresDxgiOverride { get; set; }
        public int? NexusModId { get; set; }
        public string? ModPageUrl { get; set; }
        public int? NexusFileId { get; set; }
        public string? InstalledVersion { get; set; }
        public DateTime? InstalledAtUtc { get; set; }
        public string? SourceArchivePath { get; set; }
        public List<string> DeployedSymlinks { get; set; } = new();
    }

    public static class ModContainerService
    {
        public const string StagingRootName = ".percival_staging";
        public const string ModsSubdir = "Mods";
        private const string ManifestFileName = "manifest.json";
        private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

        private sealed record CachedContainerEntries(
            DateTime FolderWriteUtc,
            List<(string RelPath, string FullSourcePath, bool IsDir)> Entries);

        private static readonly ConcurrentDictionary<string, CachedContainerEntries> _containerEntriesCache =
            new(StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> _ccProtectedPaths =
            new(StringComparer.OrdinalIgnoreCase);

        public static void InvalidateContainerCache(string? containerDir = null)
        {
            if (string.IsNullOrWhiteSpace(containerDir))
                _containerEntriesCache.Clear();
            else
                _containerEntriesCache.TryRemove(containerDir, out _);
        }

        public static string GetContainersRootDirectory(string gameInstallPath)
            => Path.Combine(gameInstallPath, StagingRootName, ModsSubdir);

        public static string GetContainerDirectory(string gameInstallPath, string containerName)
            => Path.Combine(GetContainersRootDirectory(gameInstallPath), SanitizeName(containerName));

        public static string ExtractBaseModTitle(string rawNameOrArchive)
        {
            string baseName = Path.GetFileNameWithoutExtension(rawNameOrArchive).Trim();
            foreach (var ext in new[] { ".zip", ".7z", ".rar" })
            {
                if (baseName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                    baseName = baseName[..^ext.Length];
            }

            baseName = System.Text.RegularExpressions.Regex.Replace(
                baseName,
                @"-\d{1,8}-[0-9a-zA-Z]+(?:-[0-9a-zA-Z]+)*-\d{9,11}$",
                string.Empty);

            baseName = System.Text.RegularExpressions.Regex.Replace(
                baseName,
                @"\s+\d{1,8}\s+v?\d+(?:\.\d+)+[a-zA-Z]?(?:\s+20\d{2}-\d{2}-\d{2}.*)?$",
                string.Empty,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            baseName = System.Text.RegularExpressions.Regex.Replace(
                baseName,
                @"\s*20\d{2}-\d{2}-\d{2}[T_ -].*$",
                string.Empty);

            return baseName.Replace('_', ' ').Trim();
        }

        public static (string ContainerDir, ModContainerManifest? ExistingManifest) ResolveTargetContainerForInstall(
            string targetGameRootDirectory,
            string archivePath,
            string displayName,
            int? incomingNexusModId)
        {
            string containersRoot = GetContainersRootDirectory(targetGameRootDirectory);
            if (Directory.Exists(containersRoot))
            {
                string incomingBaseTitle = ExtractBaseModTitle(displayName);

                foreach (var dir in Directory.GetDirectories(containersRoot))
                {
                    var manifest = LoadManifest(dir);
                    if (manifest == null || manifest.ItemKind == ModItemKind.Separator)
                        continue;

                    if (incomingNexusModId.HasValue && incomingNexusModId.Value > 0 &&
                        manifest.NexusModId.HasValue && manifest.NexusModId.Value == incomingNexusModId.Value)
                    {
                        return (dir, manifest);
                    }

                    string existingBaseTitle = ExtractBaseModTitle(
                        !string.IsNullOrWhiteSpace(manifest.DisplayName) ? manifest.DisplayName : Path.GetFileName(dir));

                    if (!string.IsNullOrWhiteSpace(incomingBaseTitle) &&
                        string.Equals(incomingBaseTitle, existingBaseTitle, StringComparison.OrdinalIgnoreCase))
                    {
                        return (dir, manifest);
                    }
                }
            }

            string freshDir = GetContainerDirectory(targetGameRootDirectory, displayName);
            var freshManifest = Directory.Exists(freshDir) ? LoadManifest(freshDir) : null;
            return (freshDir, freshManifest);
        }

        public static void ClearContainerPayloadKeepMetadata(string containerDir)
        {
            if (!Directory.Exists(containerDir)) return;

            foreach (var file in Directory.GetFiles(containerDir))
            {
                if (Path.GetFileName(file).Equals(ManifestFileName, StringComparison.OrdinalIgnoreCase))
                    continue;
                File.Delete(file);
            }

            foreach (var subDir in Directory.GetDirectories(containerDir))
            {
                Directory.Delete(subDir, recursive: true);
            }
            InvalidateContainerCache(containerDir);
        }

        public static string CleanArchiveDisplayName(string archivePath)
        {
            string name = Path.GetFileNameWithoutExtension(archivePath).Trim();
            foreach (var ext in new[] { ".zip", ".7z", ".rar" })
            {
                if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                    name = name[..^ext.Length];
            }

            int dateIdx = name.IndexOf("_202", StringComparison.Ordinal);
            if (dateIdx > 0) name = name[..dateIdx];

            return name.Replace('_', ' ').Trim();
        }

        public static string SanitizeName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            string cleaned = string.Join("_", name.Split(invalid, StringSplitOptions.RemoveEmptyEntries)).Trim();
            return string.IsNullOrWhiteSpace(cleaned) ? "ModContainer" : cleaned;
        }

        public static ModContainerManifest? LoadManifest(string containerDir)
        {
            string path = Path.Combine(containerDir, ManifestFileName);
            if (!File.Exists(path)) return null;

            try
            {
                var manifest = JsonSerializer.Deserialize<ModContainerManifest>(File.ReadAllText(path));
                string brokenPrefix = "nexusmods" + ".com";
                string fixedPrefix = brokenPrefix + "/";
                if (manifest?.ModPageUrl != null &&
                    manifest.ModPageUrl.Contains(brokenPrefix, StringComparison.OrdinalIgnoreCase) &&
                    !manifest.ModPageUrl.Contains(fixedPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    manifest.ModPageUrl = manifest.ModPageUrl.Replace(
                        brokenPrefix, fixedPrefix, StringComparison.OrdinalIgnoreCase);
                }
                return manifest;
            }
            catch
            {
                return null;
            }
        }

        public static void SaveManifest(string containerDir, ModContainerManifest manifest)
        {
            if (string.IsNullOrWhiteSpace(manifest.ModPageUrl))
            {
                string candidate = !string.IsNullOrWhiteSpace(manifest.DisplayName)
                    ? manifest.DisplayName
                    : Path.GetFileName(containerDir);
                var (detectedId, detectedUrl) = TryExtractNexusLink(candidate, manifest.GameName);
                if (detectedId.HasValue) manifest.NexusModId ??= detectedId;
                if (!string.IsNullOrWhiteSpace(detectedUrl)) manifest.ModPageUrl = detectedUrl;
                if (string.IsNullOrWhiteSpace(manifest.InstalledVersion))
                {
                    string verCandidate = !string.IsNullOrWhiteSpace(manifest.DisplayName)
                        ? manifest.DisplayName
                        : Path.GetFileName(containerDir);
                    manifest.InstalledVersion = TryExtractModVersion(verCandidate);
                }
            }

            Directory.CreateDirectory(containerDir);
            string path = Path.Combine(containerDir, ManifestFileName);
            File.WriteAllText(path, JsonSerializer.Serialize(manifest, JsonOpts));
        }
        private static List<(string RelPath, string FullSourcePath, bool IsDir)> GetCachedContainerEntries(
            string containerDir,
            GameDefinition? gameDef)
        {
            DateTime writeUtc;
            try { writeUtc = Directory.GetLastWriteTimeUtc(containerDir); }
            catch { return new List<(string, string, bool)>(); }

            string cacheKey = $"{containerDir}|{gameDef?.SteamAppId ?? "root"}";
            if (_containerEntriesCache.TryGetValue(cacheKey, out var cached) && cached.FolderWriteUtc == writeUtc)
                return cached.Entries;

            var entries = new List<(string RelPath, string FullSourcePath, bool IsDir)>();
            var seenRel = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var file in Directory.EnumerateFiles(containerDir, "*", SearchOption.AllDirectories))
            {
                string fileName = Path.GetFileName(file);
                if (fileName.Equals(ManifestFileName, StringComparison.OrdinalIgnoreCase) ||
                    fileName.StartsWith(".percival", StringComparison.OrdinalIgnoreCase))
                    continue;

                string relFilePath = Path.GetRelativePath(containerDir, file);
                string[] parts = relFilePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string? dirLinkRel = GetDirectorySymlinkBoundary(parts, gameDef);

                if (dirLinkRel != null)
                {
                    if (seenRel.Add(dirLinkRel))
                        entries.Add((dirLinkRel, Path.Combine(containerDir, dirLinkRel), true));
                }
                else
                {
                    if (seenRel.Add(relFilePath))
                        entries.Add((relFilePath, file, false));
                }
            }

            _containerEntriesCache[cacheKey] = new CachedContainerEntries(writeUtc, entries);
            return entries;
        }

        public static string SyncDeployedContainers(
            string gameInstallPath,
            string gameSteamAppId,
            IEnumerable<InstalledModItem> allItems)
        {
            NormalizeCaseCollisionsInGameRoot(gameInstallPath);
            ProtectSkyrimCreationClubFiles(gameInstallPath, gameSteamAppId);

            string containersRoot = GetContainersRootDirectory(gameInstallPath);
            if (!Directory.Exists(containersRoot))
                return "No staged mod containers yet.";

            var gameDef = GameRegistryService.GetByAppId(gameSteamAppId);
            string defaultDeployRoot = gameDef?.ResolveDeploymentRoot(gameInstallPath) ?? gameInstallPath;

            var activeContainers = allItems
                .Where(m => m.IsEnabled && !m.IsSeparator && !string.IsNullOrEmpty(m.StagingPath) && Directory.Exists(m.StagingPath))
                .Where(m => !m.StagingPath!.Replace('\\', '/').Contains($"/{StagingRootName}/{ValheimAssetPackService.PacksSubdir}/"))
                .OrderBy(m => m.Priority)
                .ToList();

            var activeDirSet = new HashSet<string>(
                activeContainers.Select(c => Path.GetFullPath(c.StagingPath!)),
                StringComparer.OrdinalIgnoreCase);

            var caseCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var ensuredDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var desiredLinks = new Dictionary<string, (string SourcePath, bool IsDir)>(StringComparer.OrdinalIgnoreCase);
            var desiredByContainer = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            bool enableD3d11 = false;
            bool enableDxgi = false;

            foreach (var item in activeContainers)
            {
                string containerDir = Path.GetFullPath(item.StagingPath!);
                var manifest = LoadManifest(containerDir) ?? new ModContainerManifest
                {
                    DisplayName = item.Name,
                    Tier = item.Tier,
                    IsEnabled = item.IsEnabled,
                    Priority = item.Priority
                };

                bool deployToRoot = item.DeployToGameRoot || manifest.DeployToGameRoot;
                bool reqD3d11 = item.RequiresD3d11Override || manifest.RequiresD3d11Override;
                bool reqDxgi = item.RequiresDxgiOverride || manifest.RequiresDxgiOverride;

                item.DeployToGameRoot = deployToRoot;
                item.RequiresD3d11Override = reqD3d11;
                item.RequiresDxgiOverride = reqDxgi;

                if (reqD3d11) enableD3d11 = true;
                if (reqDxgi) enableDxgi = true;

                string targetBaseRoot = deployToRoot ? gameInstallPath : defaultDeployRoot;
                bool targetEndsWithData = !deployToRoot &&
                    Path.GetFileName(targetBaseRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                        .Equals("Data", StringComparison.OrdinalIgnoreCase);

                var entries = GetCachedContainerEntries(containerDir, deployToRoot ? null : gameDef);
                var containerRelLinks = new List<string>(entries.Count);

                foreach (var (relPath, fullSourcePath, isDir) in entries)
                {
                    string effectiveRelPath = relPath;
                    if (targetEndsWithData &&
                        (effectiveRelPath.StartsWith("Data/", StringComparison.OrdinalIgnoreCase) ||
                         effectiveRelPath.StartsWith("Data\\", StringComparison.OrdinalIgnoreCase)))
                    {
                        effectiveRelPath = effectiveRelPath.Substring(5);
                    }

                    if (!deployToRoot && gameSteamAppId == "489830" && IsNonGameSkyrimMetadataPath(effectiveRelPath))
                        continue;

                    string targetLink = ResolveCaseInsensitiveTargetPathCached(targetBaseRoot, effectiveRelPath, caseCache);
                    string actualRel = Path.GetRelativePath(targetBaseRoot, targetLink);

                    desiredLinks[targetLink] = (fullSourcePath, isDir);
                    containerRelLinks.Add(actualRel);
                }

                desiredByContainer[containerDir] = containerRelLinks;
            }

            foreach (var rawDir in Directory.GetDirectories(containersRoot))
            {
                string dir = Path.GetFullPath(rawDir);
                var manifest = LoadManifest(dir);
                if (manifest == null) continue;

                bool isActive = activeDirSet.Contains(dir);
                string prevRoot = manifest.DeployToGameRoot ? gameInstallPath : defaultDeployRoot;

                foreach (var relLink in manifest.DeployedSymlinks)
                {
                    string candidatePrev = Path.Combine(prevRoot, relLink);
                    string stagedPrev = Path.Combine(dir, relLink);
                    if (!desiredLinks.TryGetValue(candidatePrev, out var want) ||
                        !IsDeployedLinkMatching(candidatePrev, want.SourcePath))
                    {
                        RemoveDeployedLinkIfOwned(candidatePrev, stagedPrev);
                    }

                    if (!prevRoot.Equals(defaultDeployRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        string candidateDef = Path.Combine(defaultDeployRoot, relLink);
                        if (!desiredLinks.TryGetValue(candidateDef, out var wantDef) ||
                            !IsDeployedLinkMatching(candidateDef, wantDef.SourcePath))
                        {
                            RemoveDeployedLinkIfOwned(candidateDef, stagedPrev);
                        }
                    }
                }

                var newLinks = isActive && desiredByContainer.TryGetValue(dir, out var list)
                    ? list
                    : new List<string>();

                bool linksChanged = manifest.DeployedSymlinks.Count != newLinks.Count ||
                                    !manifest.DeployedSymlinks.SequenceEqual(newLinks, StringComparer.OrdinalIgnoreCase);

                if (linksChanged || manifest.IsEnabled != isActive)
                {
                    manifest.IsEnabled = isActive;
                    manifest.DeployedSymlinks = newLinks;
                    SaveManifest(dir, manifest);
                }
            }

            foreach (var (targetLink, (sourcePath, isDir)) in desiredLinks)
            {
                if (IsDeployedLinkMatching(targetLink, sourcePath))
                    continue;

                string? parentDir = Path.GetDirectoryName(targetLink);
                if (!string.IsNullOrEmpty(parentDir) && ensuredDirs.Add(parentDir))
                    Directory.CreateDirectory(parentDir);

                RemoveDeployedLinkIfOwned(targetLink, sourcePath);

                if (isDir)
                {
                    if (!Directory.Exists(targetLink))
                        Directory.CreateSymbolicLink(targetLink, sourcePath);
                }
                else
                {
                    if (!File.Exists(targetLink))
                        CreateHardLinkOrSymlink(sourcePath, targetLink);
                }
            }
            // Sweep any orphaned SKSE plugin DLLs case-insensitively (handles Data/SKSE/Plugins and Data/skse/plugins on Linux)
            if (Directory.Exists(defaultDeployRoot))
            {
                var skseDirs = Directory.GetDirectories(defaultDeployRoot)
                    .Where(d => Path.GetFileName(d).Equals("SKSE", StringComparison.OrdinalIgnoreCase));

                foreach (var skseDir in skseDirs)
                {
                    var pluginDirs = Directory.GetDirectories(skseDir)
                        .Where(d => Path.GetFileName(d).Equals("Plugins", StringComparison.OrdinalIgnoreCase));

                    foreach (var pluginDir in pluginDirs)
                    {
                        foreach (var liveDll in Directory.GetFiles(pluginDir, "*.dll", SearchOption.TopDirectoryOnly))
                        {
                            if (!desiredLinks.ContainsKey(liveDll))
                                try { File.Delete(liveDll); } catch { }
                        }
                    }
                }
            }

            // Sweep any orphaned .esp/.esm/.esl plugins in Data/ not owned by an active mod container or vanilla/CC
            if (gameSteamAppId == "489830" && Directory.Exists(defaultDeployRoot))
            {
                var vanillaSkyrimPlugins = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm", "_ResourcePack.esl"
                };

                foreach (var livePlugin in Directory.GetFiles(defaultDeployRoot, "*.*", SearchOption.TopDirectoryOnly)
                    .Where(f => f.EndsWith(".esp", StringComparison.OrdinalIgnoreCase) ||
                                f.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) ||
                                f.EndsWith(".esl", StringComparison.OrdinalIgnoreCase)))
                {
                    string fileName = Path.GetFileName(livePlugin);
                    if (vanillaSkyrimPlugins.Contains(fileName))
                        continue;

                    // Official Creation Club plugins start with cc + 6 uppercase/lowercase alphanumeric ID + hyphen (e.g. ccBGSSSE001-Fish.esm)
                    if (System.Text.RegularExpressions.Regex.IsMatch(fileName, @"^cc[a-z0-9]{6}-", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                        continue;

                    if (!desiredLinks.ContainsKey(livePlugin))
                        try { File.Delete(livePlugin); } catch { }
                }
            }

            // Global deployment manifest diffing + Skyrim SE loose-asset & BSA orphan sweep
            string globalManifestPath = Path.Combine(gameInstallPath, StagingRootName, "deployed_files.json");
            if (File.Exists(globalManifestPath))
            {
                try
                {
                    var prevDeployed = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(globalManifestPath));
                    if (prevDeployed != null)
                    {
                        foreach (var oldPath in prevDeployed)
                        {
                            if (!desiredLinks.ContainsKey(oldPath))
                            {
                                try
                                {
                                    if (Directory.Exists(oldPath) && new DirectoryInfo(oldPath).LinkTarget != null)
                                        Directory.Delete(oldPath, false);
                                    else if (File.Exists(oldPath))
                                        File.Delete(oldPath);
                                }
                                catch { }
                            }
                        }
                    }
                }
                catch { }
            }

            if (gameSteamAppId == "489830" && Directory.Exists(defaultDeployRoot))
            {
                // Vanilla Skyrim SE ships all assets inside official BSAs—no loose files exist in these folders
                string[] modOnlyDataFolders =
                {
                    "Interface", "Meshes", "Textures", "Sound", "Music",
                    "Strings", "Seq", "Grass", "ShadersFX", "CalienteTools",
                    "Nemesis_Engine", "OAR", "DynamicAnimationReplacer"
                };

                foreach (var folderName in modOnlyDataFolders)
                {
                    string folderPath = Path.Combine(defaultDeployRoot, folderName);
                    if (!Directory.Exists(folderPath)) continue;

                    if (new DirectoryInfo(folderPath).LinkTarget != null)
                    {
                        if (!desiredLinks.ContainsKey(folderPath))
                            try { Directory.Delete(folderPath, false); } catch { }
                        continue;
                    }

                    foreach (var liveFile in Directory.EnumerateFiles(folderPath, "*", SearchOption.AllDirectories))
                    {
                        if (!desiredLinks.ContainsKey(liveFile) && !IsInsideDesiredDirSymlink(liveFile, desiredLinks))
                        {
                            try { File.Delete(liveFile); } catch { }
                        }
                    }

                    PruneEmptyDirectories(folderPath);
                }

                // Sweep orphaned mod .bsa files not belonging to vanilla/CC or active containers
                foreach (var liveBsa in Directory.GetFiles(defaultDeployRoot, "*.bsa", SearchOption.TopDirectoryOnly))
                {
                    string bsaName = Path.GetFileName(liveBsa);
                    bool isVanillaBsa =
                        bsaName.StartsWith("Skyrim - ", StringComparison.OrdinalIgnoreCase) ||
                        bsaName.Equals("Dawnguard.bsa", StringComparison.OrdinalIgnoreCase) ||
                        bsaName.Equals("HearthFires.bsa", StringComparison.OrdinalIgnoreCase) ||
                        bsaName.Equals("Dragonborn.bsa", StringComparison.OrdinalIgnoreCase) ||
                        bsaName.Equals("_ResourcePack.bsa", StringComparison.OrdinalIgnoreCase) ||
                        System.Text.RegularExpressions.Regex.IsMatch(bsaName, @"^cc[a-z0-9]{6}-", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

                    if (!isVanillaBsa && !desiredLinks.ContainsKey(liveBsa))
                        try { File.Delete(liveBsa); } catch { }
                }
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(globalManifestPath)!);
                File.WriteAllText(globalManifestPath, JsonSerializer.Serialize(desiredLinks.Keys.ToList(), JsonOpts));
            }
            catch { }

            // Ensure Skyrim SE runtime script-extender data folders & staged empty SKSE/Plugins subdirs exist
            // (prevents PapyrusUtil / Wearable Lanterns / JContainers / dMenu Read/Write failures under Wine/Proton)
            if (gameSteamAppId == "489830" && Directory.Exists(defaultDeployRoot))
            {
                string sksePluginsDir = Path.Combine(defaultDeployRoot, "SKSE", "Plugins");
                Directory.CreateDirectory(sksePluginsDir);

                foreach (var item in activeContainers)
                {
                    if (string.IsNullOrEmpty(item.StagingPath)) continue;
                    string stagedSksePlugins = Path.Combine(item.StagingPath, "Data", "SKSE", "Plugins");
                    if (!Directory.Exists(stagedSksePlugins)) continue;

                    foreach (var subDir in Directory.EnumerateDirectories(stagedSksePlugins, "*", SearchOption.AllDirectories))
                    {
                        string relSub = Path.GetRelativePath(stagedSksePlugins, subDir);
                        string liveSub = ResolveCaseInsensitiveTargetPathCached(sksePluginsDir, Path.Combine(relSub, "_"), caseCache);
                        string? liveSubDir = Path.GetDirectoryName(liveSub);
                        if (!string.IsNullOrEmpty(liveSubDir))
                            Directory.CreateDirectory(liveSubDir);
                    }
                }

                string[] writableSkseDataDirs =
                {
                    "WearableLanternsData",
                    "StorageUtilData",
                    "JCUser"
                };

                foreach (var subName in writableSkseDataDirs)
                {
                    string subPath = Path.Combine(sksePluginsDir, subName);
                    try
                    {
                        var dirInfo = new DirectoryInfo(subPath);
                        if (dirInfo.Exists && dirInfo.LinkTarget != null)
                        {
                            string linkTarget = dirInfo.LinkTarget;
                            dirInfo.Delete(false);
                            Directory.CreateDirectory(subPath);
                            if (Directory.Exists(linkTarget))
                            {
                                foreach (var srcFile in Directory.GetFiles(linkTarget))
                                {
                                    string dstFile = Path.Combine(subPath, Path.GetFileName(srcFile));
                                    if (!File.Exists(dstFile))
                                        File.Copy(srcFile, dstFile);
                                }
                            }
                        }
                        else
                        {
                            Directory.CreateDirectory(subPath);
                        }
                    }
                    catch { }
                }
            }

            // Normalize MCM translation files to UTF-16 LE with BOM (FF FE) required by Skyrim SE Scaleform
            if (gameSteamAppId == "489830" && Directory.Exists(defaultDeployRoot))
            {
                string transDir = Path.Combine(defaultDeployRoot, "Interface", "Translations");
                if (Directory.Exists(transDir))
                {
                    foreach (var txtFile in Directory.GetFiles(transDir, "*.txt", SearchOption.TopDirectoryOnly))
                    {
                        try
                        {
                            byte[] raw = File.ReadAllBytes(txtFile);
                            if (raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE)
                                continue; // Already UTF-16 LE with BOM

                            string decoded = System.Text.Encoding.UTF8.GetString(raw).TrimStart('\uFEFF');
                            byte[] utf16LeBom = new System.Text.UTF8Encoding(false).GetBytes(string.Empty); // placeholder
                            using var ms = new MemoryStream();
                            ms.WriteByte(0xFF);
                            ms.WriteByte(0xFE);
                            byte[] body = System.Text.Encoding.Unicode.GetBytes(decoded);
                            ms.Write(body, 0, body.Length);

                            // Replace symlink/hardlink with a real UTF-16 LE BOM file in Data/Interface/Translations
                            if (new FileInfo(txtFile).LinkTarget != null)
                                File.Delete(txtFile);

                            File.WriteAllBytes(txtFile, ms.ToArray());
                        }
                        catch { }
                    }
                }
            }

            ProtonEnbService.SyncDllOverridesForGame(gameInstallPath, gameSteamAppId, enableD3d11, enableDxgi);
            return $"Synced {activeContainers.Count} active mod container(s) ({desiredLinks.Count} links).";
        }

        private static bool IsNonGameSkyrimMetadataPath(string relativePath)
        {
            string[] parts = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            int idx = parts.Length > 1 && parts[0].Equals("Data", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            if (idx >= parts.Length - 1) return false;

            string topFolder = parts[idx].Trim();
            return topFolder.Equals("fomod", StringComparison.OrdinalIgnoreCase) ||
                   topFolder.Equals("docs", StringComparison.OrdinalIgnoreCase) ||
                   topFolder.StartsWith("docs -", StringComparison.OrdinalIgnoreCase) ||
                   topFolder.Equals("readme", StringComparison.OrdinalIgnoreCase) ||
                   topFolder.Equals("readmes", StringComparison.OrdinalIgnoreCase) ||
                   topFolder.Equals("modderresource", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsInsideDesiredDirSymlink(
            string filePath,
            Dictionary<string, (string SourcePath, bool IsDir)> desiredLinks)
        {
            string? dir = Path.GetDirectoryName(filePath);
            while (!string.IsNullOrEmpty(dir))
            {
                if (desiredLinks.TryGetValue(dir, out var entry) && entry.IsDir)
                    return true;
                dir = Path.GetDirectoryName(dir);
            }
            return false;
        }

        private static void PruneEmptyDirectories(string rootDir)
        {
            if (!Directory.Exists(rootDir)) return;
            foreach (var subDir in Directory.GetDirectories(rootDir))
            {
                if (new DirectoryInfo(subDir).LinkTarget == null)
                    PruneEmptyDirectories(subDir);
            }
            try
            {
                if (!Directory.EnumerateFileSystemEntries(rootDir).Any())
                    Directory.Delete(rootDir, false);
            }
            catch { }
        }
        [DllImport("libc", EntryPoint = "link", SetLastError = true)]
        private static extern int PosixLink(string oldpath, string newpath);

        private static void CreateHardLinkOrSymlink(string sourcePath, string targetLink)
        {
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                if (PosixLink(sourcePath, targetLink) == 0)
                    return;
            }
            File.CreateSymbolicLink(targetLink, sourcePath);
        }

        private static bool IsDeployedLinkMatching(string linkPath, string expectedSource)
        {
            try
            {
                var dInfo = new DirectoryInfo(linkPath);
                if (dInfo.Exists && dInfo.LinkTarget != null)
                    return string.Equals(dInfo.LinkTarget, expectedSource, StringComparison.OrdinalIgnoreCase);

                var fInfo = new FileInfo(linkPath);
                if (!fInfo.Exists) return false;

                if (fInfo.LinkTarget != null)
                    return string.Equals(fInfo.LinkTarget, expectedSource, StringComparison.OrdinalIgnoreCase);

                // Check if targetLink is already a hardlink to expectedSource (matching size & timestamp)
                var sInfo = new FileInfo(expectedSource);
                return sInfo.Exists &&
                       fInfo.Length == sInfo.Length &&
                       fInfo.LastWriteTimeUtc == sInfo.LastWriteTimeUtc;
            }
            catch { }
            return false;
        }

        private static string? GetDirectorySymlinkBoundary(string[] parts, GameDefinition? gameDef)
        {
            if (gameDef == null || gameDef.DirectorySymlinkPrefixes.Count == 0) return null;

            foreach (var prefix in gameDef.DirectorySymlinkPrefixes)
            {
                var prefixParts = prefix.Split('/', '\\');
                if (parts.Length > prefixParts.Length + 1 &&
                    prefixParts.Select((p, idx) => parts[idx].Equals(p, StringComparison.OrdinalIgnoreCase)).All(x => x))
                {
                    return Path.Combine(parts.Take(prefixParts.Length + 1).ToArray());
                }
            }

            return null;
        }

        private static void RemoveDeployedLinkIfOwned(string fullPath, string? expectedStagedSource = null)
        {
            var dirInfo = new DirectoryInfo(fullPath);
            if (dirInfo.Exists && dirInfo.LinkTarget != null)
            {
                dirInfo.Delete(false);
                return;
            }

            var fileInfo = new FileInfo(fullPath);
            if (!fileInfo.Exists) return;

            if (fileInfo.LinkTarget != null)
            {
                fileInfo.Delete();
                return;
            }

            if (!string.IsNullOrEmpty(expectedStagedSource) && File.Exists(expectedStagedSource))
            {
                var sInfo = new FileInfo(expectedStagedSource);
                if (fileInfo.Length == sInfo.Length && fileInfo.LastWriteTimeUtc == sInfo.LastWriteTimeUtc)
                    fileInfo.Delete();
            }
        }

        public static void NormalizeCaseCollisionsInGameRoot(string gameInstallPath)
        {
            if (!Directory.Exists(gameInstallPath)) return;

            string upperData = Path.Combine(gameInstallPath, "Data");
            string lowerData = Path.Combine(gameInstallPath, "data");

            if (Directory.Exists(upperData) && Directory.Exists(lowerData))
            {
                MergeDirectoryCaseInsensitive(lowerData, upperData);
            }

            if (Directory.Exists(upperData))
            {
                string[] canonicalFolders = { "Meshes", "Textures", "Scripts", "SKSE", "Source", "CalienteTools", "Interface", "Strings", "Sound", "Music", "Seq" };
                foreach (var canonical in canonicalFolders)
                {
                    string canonicalPath = Path.Combine(upperData, canonical);
                    var duplicates = Directory.GetDirectories(upperData)
                        .Where(d => Path.GetFileName(d).Equals(canonical, StringComparison.OrdinalIgnoreCase)
                                 && !Path.GetFileName(d).Equals(canonical, StringComparison.Ordinal))
                        .ToList();

                    foreach (var dup in duplicates)
                    {
                        MergeDirectoryCaseInsensitive(dup, canonicalPath);
                    }
                }
            }
        }

        private static void ProtectSkyrimCreationClubFiles(string gameInstallPath, string gameSteamAppId)
        {
            if (gameSteamAppId != "489830" || !_ccProtectedPaths.Add(gameInstallPath)) return;

            string liveDataDir = Path.Combine(gameInstallPath, "Data");
            if (!Directory.Exists(liveDataDir)) return;

            string ccBackupDir = Path.Combine(gameInstallPath, StagingRootName, "AE_CC_Backup");
            Directory.CreateDirectory(ccBackupDir);

            foreach (var file in Directory.GetFiles(liveDataDir, "cc*.*", SearchOption.TopDirectoryOnly))
            {
                if (new FileInfo(file).LinkTarget != null) continue;
                string destBackup = Path.Combine(ccBackupDir, Path.GetFileName(file));
                if (!File.Exists(destBackup))
                {
                    try { File.Copy(file, destBackup, overwrite: false); } catch { }
                }
            }

            foreach (var backupFile in Directory.GetFiles(ccBackupDir, "cc*.*", SearchOption.TopDirectoryOnly))
            {
                string targetDataFile = Path.Combine(liveDataDir, Path.GetFileName(backupFile));
                if (!File.Exists(targetDataFile))
                {
                    try { File.Copy(backupFile, targetDataFile, overwrite: false); } catch { }
                }
            }
        }

        private static void MergeDirectoryCaseInsensitive(string sourceDir, string targetDir)
        {
            Directory.CreateDirectory(targetDir);

            foreach (var file in Directory.GetFiles(sourceDir))
            {
                string destFile = Path.Combine(targetDir, Path.GetFileName(file));
                if (!File.Exists(destFile) && new FileInfo(destFile).LinkTarget == null)
                {
                    File.Move(file, destFile);
                }
                else
                {
                    File.Delete(file);
                }
            }

            foreach (var subDir in Directory.GetDirectories(sourceDir))
            {
                string subName = Path.GetFileName(subDir);
                string? existingMatch = Directory.GetDirectories(targetDir)
                    .FirstOrDefault(d => Path.GetFileName(d).Equals(subName, StringComparison.OrdinalIgnoreCase));

                string destSub = existingMatch ?? Path.Combine(targetDir, subName);
                MergeDirectoryCaseInsensitive(subDir, destSub);
            }

            if (Directory.Exists(sourceDir) && !Directory.EnumerateFileSystemEntries(sourceDir).Any())
                Directory.Delete(sourceDir, false);
        }

        private static string ResolveCaseInsensitiveTargetPathCached(
            string baseRoot,
            string relativePath,
            Dictionary<string, string> dirCache)
        {
            string[] parts = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string current = baseRoot;

            for (int i = 0; i < parts.Length - 1; i++)
            {
                string segment = parts[i];
                string lookupKey = $"{current}/{segment}";

                if (!dirCache.TryGetValue(lookupKey, out string? resolved))
                {
                    if (Directory.Exists(current))
                    {
                        string? existing = Directory.GetDirectories(current)
                            .FirstOrDefault(d => Path.GetFileName(d).Equals(segment, StringComparison.OrdinalIgnoreCase));
                        resolved = existing ?? Path.Combine(current, segment);
                    }
                    else
                    {
                        resolved = Path.Combine(current, segment);
                    }
                    dirCache[lookupKey] = resolved;
                }

                current = resolved;
            }

            return Path.Combine(current, parts[^1]);
        }
                public static string? GetNexusGameSlug(string? gameNameOrAppId)
        {
            if (string.IsNullOrWhiteSpace(gameNameOrAppId)) return null;
            string key = gameNameOrAppId.Trim().ToLowerInvariant();
            if (key.Contains("skyrim") || key == "489830") return "skyrimspecialedition";
            if (key.Contains("witcher") || key == "292030") return "witcher3";
            if (key.Contains("valheim") || key == "892970") return "valheim";
            if (key.Contains("no man") || key == "275850") return "nomanssky";
            if (key.Contains("divinity") || key == "435150") return "divinityoriginalsin2definitiveedition";
            if (key.Contains("expedition") || key == "1903340") return "clairobscurexpedition33";
            if (key.Contains("cyberpunk") || key == "1091500") return "cyberpunk2077";
            return null;
        }

        public static (int? modId, string? url) TryExtractNexusLink(string? rawNameOrArchive, string? gameNameOrAppId)
        {
            if (string.IsNullOrWhiteSpace(rawNameOrArchive))
                return (null, null);

            string baseName = Path.GetFileNameWithoutExtension(rawNameOrArchive);
            string strippedName = System.Text.RegularExpressions.Regex.Replace(
                baseName,
                @"\s*20\d{2}-\d{2}-\d{2}[T_ -].*$",
                string.Empty);

            var match = System.Text.RegularExpressions.Regex.Match(
                strippedName,
                @"(?:-| )(\d{2,8})(?:-| )(?=[0-9])");

            if (match.Success && int.TryParse(match.Groups[1].Value, out int parsedId) && parsedId > 0)
            {
                string? slug = GetNexusGameSlug(gameNameOrAppId);
                string baseHost = "https://" + "www.nexusmods" + ".com";
                string url = !string.IsNullOrEmpty(slug)
                    ? $"{baseHost}/{slug}/mods/{parsedId}"
                    : $"{baseHost}/mods/{parsedId}";
                return (parsedId, url);
            }

            return (null, null);
        }

        public static string? TryExtractModVersion(string? rawNameOrArchive)
        {
            if (string.IsNullOrWhiteSpace(rawNameOrArchive))
                return null;

            string baseName = Path.GetFileNameWithoutExtension(rawNameOrArchive);

            var nexusMatch = System.Text.RegularExpressions.Regex.Match(
                baseName,
                @"-\d{1,8}-([0-9]+(?:-[0-9a-zA-Z]+)*)-\d{9,11}$");
            if (nexusMatch.Success)
            {
                return nexusMatch.Groups[1].Value.Replace('-', '.');
            }

            var verMatch = System.Text.RegularExpressions.Regex.Match(
                baseName,
                @"(?:^|[\s_\-])v?(\d+\.\d+(?:\.\d+)?[a-zA-Z]?)(?:$|[\s_\-])",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (verMatch.Success)
            {
                return verMatch.Groups[1].Value;
            }

            return null;
        }

        public static void UpdateContainerModLink(string? containerDir, int? nexusModId, string? modPageUrl)
        {
            if (string.IsNullOrWhiteSpace(containerDir) || !Directory.Exists(containerDir))
                return;

            var manifest = LoadManifest(containerDir) ?? new ModContainerManifest();
            manifest.NexusModId = nexusModId;
            manifest.ModPageUrl = string.IsNullOrWhiteSpace(modPageUrl) ? null : modPageUrl.Trim();
            SaveManifest(containerDir, manifest);
        }

        public static void DeleteContainer(string gameInstallPath, InstalledModItem mod, string? gameSteamAppId = null)
        {
            if (string.IsNullOrEmpty(mod.StagingPath)) return;

            var gameDef = !string.IsNullOrEmpty(gameSteamAppId)
                ? GameRegistryService.GetByAppId(gameSteamAppId)
                : null;
            string deployRoot = gameDef?.ResolveDeploymentRoot(gameInstallPath) ?? gameInstallPath;

            var manifest = LoadManifest(mod.StagingPath);
            if (manifest != null)
            {
                foreach (var relLink in manifest.DeployedSymlinks)
                RemoveDeployedLinkIfOwned(Path.Combine(deployRoot, relLink), Path.Combine(mod.StagingPath, relLink));
            }

            if (Directory.Exists(mod.StagingPath))
                Directory.Delete(mod.StagingPath, recursive: true);
        }
    }
}

