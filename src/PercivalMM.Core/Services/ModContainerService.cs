using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        public int SeparatorLevel { get; set; } = 1; // 1 = Major (L1), 2 = Sub (L2), 3 = Category (L3), 4 = Micro (L4)
        public bool DeployToGameRoot { get; set; }
        public bool RequiresD3d11Override { get; set; }
        public bool RequiresDxgiOverride { get; set; }
        public int? NexusModId { get; set; }
        public string? ModPageUrl { get; set; }
        public int? NexusFileId { get; set; }
        public string? InstalledVersion { get; set; }
        public List<string> DeployedSymlinks { get; set; } = new();
    }

    public static class ModContainerService
    {
        public const string StagingRootName = ".percival_staging";
        public const string ModsSubdir = "Mods";
        private const string ManifestFileName = "manifest.json";
        private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

        public static string GetContainersRootDirectory(string gameInstallPath)
            => Path.Combine(gameInstallPath, StagingRootName, ModsSubdir);

        public static string GetContainerDirectory(string gameInstallPath, string containerName)
            => Path.Combine(GetContainersRootDirectory(gameInstallPath), SanitizeName(containerName));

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

                public static string SyncDeployedContainers(
            string gameInstallPath,
            string gameSteamAppId,
            IEnumerable<InstalledModItem> allItems)
        {
            NormalizeCaseCollisionsInGameRoot(gameInstallPath);

            string containersRoot = GetContainersRootDirectory(gameInstallPath);
            if (!Directory.Exists(containersRoot))
                return "No staged mod containers yet.";

            var gameDef = GameRegistryService.GetByAppId(gameSteamAppId);
            string defaultDeployRoot = gameDef?.ResolveDeploymentRoot(gameInstallPath) ?? gameInstallPath;

            // 1. Remove previously tracked symlinks from every container manifest (Data or GameRoot)
            foreach (var dir in Directory.GetDirectories(containersRoot))
            {
                var manifest = LoadManifest(dir);
                if (manifest == null) continue;

                string prevRoot = manifest.DeployToGameRoot ? gameInstallPath : defaultDeployRoot;
                foreach (var relLink in manifest.DeployedSymlinks)
                {
                    RemoveSymlinkIfOwned(Path.Combine(prevRoot, relLink));
                    RemoveSymlinkIfOwned(Path.Combine(defaultDeployRoot, relLink));
                }
                manifest.DeployedSymlinks.Clear();
                SaveManifest(dir, manifest);
            }

            // 2. Sweep any orphaned symlinks in known target directories
            SweepOrphanSymlinksInGameDirs(defaultDeployRoot, gameDef);

            // 3. Deploy active containers in ascending Priority order
            var activeContainers = allItems
                .Where(m => m.IsEnabled && !m.IsSeparator && !string.IsNullOrEmpty(m.StagingPath) && Directory.Exists(m.StagingPath))
                .Where(m => !m.StagingPath!.Replace('\\', '/').Contains($"/{StagingRootName}/{ValheimAssetPackService.PacksSubdir}/"))
                .OrderBy(m => m.Priority)
                .ToList();

            int deployedCount = 0;
            bool enableD3d11 = false;
            bool enableDxgi = false;

            foreach (var item in activeContainers)
            {
                string containerDir = item.StagingPath!;
                var manifest = LoadManifest(containerDir) ?? new ModContainerManifest
                {
                    DisplayName = item.Name,
                    Tier = item.Tier,
                    IsEnabled = item.IsEnabled,
                    Priority = item.Priority
                };

                manifest.IsEnabled = item.IsEnabled;
                manifest.Priority = item.Priority;
                manifest.Tier = item.Tier;
                manifest.DeployToGameRoot = item.DeployToGameRoot || manifest.DeployToGameRoot;
                manifest.RequiresD3d11Override = item.RequiresD3d11Override || manifest.RequiresD3d11Override;
                manifest.RequiresDxgiOverride = item.RequiresDxgiOverride || manifest.RequiresDxgiOverride;

                item.DeployToGameRoot = manifest.DeployToGameRoot;
                item.RequiresD3d11Override = manifest.RequiresD3d11Override;
                item.RequiresDxgiOverride = manifest.RequiresDxgiOverride;

                if (manifest.RequiresD3d11Override) enableD3d11 = true;
                if (manifest.RequiresDxgiOverride) enableDxgi = true;

                string targetBaseRoot = manifest.DeployToGameRoot ? gameInstallPath : defaultDeployRoot;
                DeployContainerTree(targetBaseRoot, containerDir, manifest.DeployedSymlinks, manifest.DeployToGameRoot ? null : gameDef);
                SaveManifest(containerDir, manifest);
                deployedCount++;
            }

            // 4. Sync Proton prefix DllOverrides (d3d11 / dxgi) for active ENB/ReShade containers
            ProtonEnbService.SyncDllOverridesForGame(gameInstallPath, gameSteamAppId, enableD3d11, enableDxgi);

            return $"Deployed {deployedCount} active mod container(s) via symlinks.";
        }

        private static void DeployContainerTree(
            string deployRoot,
            string containerDir,
            List<string> trackedLinks,
            GameDefinition? gameDef)
        {
            foreach (var file in Directory.GetFiles(containerDir, "*", SearchOption.AllDirectories))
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
                    string sourceDir = Path.Combine(containerDir, dirLinkRel);
                    string targetLink = ResolveCaseInsensitiveTargetPath(deployRoot, dirLinkRel);
                    string actualRel = Path.GetRelativePath(deployRoot, targetLink);

                    if (!trackedLinks.Any(x => x.Equals(actualRel, StringComparison.OrdinalIgnoreCase)))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(targetLink)!);
                        RemoveSymlinkIfOwned(targetLink);
                        if (!Directory.Exists(targetLink))
                        {
                            Directory.CreateSymbolicLink(targetLink, sourceDir);
                            trackedLinks.Add(actualRel);
                        }
                    }
                }
                else
                {
                    string targetLink = ResolveCaseInsensitiveTargetPath(deployRoot, relFilePath);
                    string actualRel = Path.GetRelativePath(deployRoot, targetLink);

                    if (!trackedLinks.Any(x => x.Equals(actualRel, StringComparison.OrdinalIgnoreCase)))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(targetLink)!);
                        RemoveSymlinkIfOwned(targetLink);
                        if (!File.Exists(targetLink))
                        {
                            File.CreateSymbolicLink(targetLink, file);
                            trackedLinks.Add(actualRel);
                        }
                    }
                }
            }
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

        private static void SweepOrphanSymlinksInGameDirs(string deployRoot, GameDefinition? gameDef)
        {
            if (gameDef == null) return;

            var dirsToSweep = gameDef.SweepRelPaths
                .Select(rel => Path.Combine(deployRoot, rel.Replace('/', Path.DirectorySeparatorChar)));

            foreach (var dir in dirsToSweep.Where(Directory.Exists))
            {
                foreach (var sub in Directory.GetDirectories(dir))
                {
                    if (new DirectoryInfo(sub).LinkTarget != null)
                        Directory.Delete(sub, false);
                }
                foreach (var file in Directory.GetFiles(dir))
                {
                    if (new FileInfo(file).LinkTarget != null)
                        File.Delete(file);
                }
            }
        }

        private static void RemoveSymlinkIfOwned(string fullPath)
        {
            var dirInfo = new DirectoryInfo(fullPath);
            if (dirInfo.Exists && dirInfo.LinkTarget != null)
            {
                dirInfo.Delete(false);
                return;
            }

            var fileInfo = new FileInfo(fullPath);
            if (fileInfo.Exists && fileInfo.LinkTarget != null)
            {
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

        private static string ResolveCaseInsensitiveTargetPath(string baseRoot, string relativePath)
        {
            string[] parts = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string current = baseRoot;

            for (int i = 0; i < parts.Length - 1; i++)
            {
                string segment = parts[i];
                if (Directory.Exists(current))
                {
                    string? existing = Directory.GetDirectories(current)
                        .FirstOrDefault(d => Path.GetFileName(d).Equals(segment, StringComparison.OrdinalIgnoreCase));
                    current = existing ?? Path.Combine(current, segment);
                }
                else
                {
                    current = Path.Combine(current, segment);
                }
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
            // Match standard Nexus archive pattern (hyphenated OR space-separated):
            // e.g. "Title-41863-3-0f-1612286321" OR "Title 266 4.3.9c 2026-08-22T..."
            // Strip trailing ISO timestamp (e.g. "2026-08-22T...") before matching Mod ID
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

            // 1. Standard Nexus archive pattern: <Title>-<ModId>-<VersionTokens>-<Timestamp>
            var nexusMatch = System.Text.RegularExpressions.Regex.Match(
                baseName,
                @"-\d{1,8}-([0-9]+(?:-[0-9a-zA-Z]+)*)-\d{9,11}$");
            if (nexusMatch.Success)
            {
                return nexusMatch.Groups[1].Value.Replace('-', '.');
            }

            // 2. Standalone version token like "v1.4" or "1.4.2" in display name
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
                    RemoveSymlinkIfOwned(Path.Combine(deployRoot, relLink));
            }

            if (Directory.Exists(mod.StagingPath))
                Directory.Delete(mod.StagingPath, recursive: true);
        }
    }
}
