using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PercivalMM.Core.Models;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace PercivalMM.Core.Services
{
        public class ModInstaller
    {
        public static Func<FomodPackageConfig, Task<bool>>? PromptFomodWizardAsync { get; set; }

        public static void InstallZipMod(string archivePath, string targetGameRootDirectory, string gameName = "The Witcher 3: Wild Hunt")
        {
            InstallZipModAsync(archivePath, targetGameRootDirectory, gameName).GetAwaiter().GetResult();
        }

        public static async Task InstallZipModAsync(string archivePath, string targetGameRootDirectory, string gameName = "The Witcher 3: Wild Hunt")
        {
            Console.WriteLine($"\n📦 [PercivalMM] Staging installation archive: {Path.GetFileName(archivePath)}");

            if (!File.Exists(archivePath))
            {
                Console.WriteLine("❌ Error: Downloaded archive file not found.");
                return;
            }

            string cachedArchivePath = CacheArchiveForFomodRerun(archivePath, targetGameRootDirectory);
            string workingBaseDir = Path.GetDirectoryName(archivePath) ?? Path.GetTempPath();
            string tempExtractionPath = Path.Combine(workingBaseDir, "PercivalMM_Temp_" + Guid.NewGuid().ToString());
            Directory.CreateDirectory(tempExtractionPath);

            try
            {
                if (archivePath.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) && File.Exists("/usr/bin/7z"))
                {
                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "/usr/bin/7z",
                        Arguments = $"x \"{archivePath}\" -o\"{tempExtractionPath}\" -y",
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };

                    using var proc = System.Diagnostics.Process.Start(psi);
                    if (proc != null)
                    {
                        await proc.WaitForExitAsync();
                        if (proc.ExitCode != 0)
                        {
                            string err = await proc.StandardError.ReadToEndAsync();
                            throw new Exception($"Native 7z extraction failed (exit {proc.ExitCode}): {err}");
                        }
                    }
                }
                else
                {
                    using (var archive = ArchiveFactory.OpenArchive(archivePath))
                    {
                        foreach (var entry in archive.Entries.Where(e => !e.IsDirectory && !string.IsNullOrEmpty(e.Key)))
                        {
                            string normalizedRelPath = entry.Key.Replace('\\', '/').TrimStart('/');
                            string fullDestPath = Path.Combine(tempExtractionPath, normalizedRelPath);
                            string? destDir = Path.GetDirectoryName(fullDestPath);
                            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);

                            entry.WriteToFile(fullDestPath, new ExtractionOptions
                            {
                                Overwrite = true
                            });
                        }
                    }
                }

                // --- UNIVERSAL FOMOD INSTALLER PIPELINE (Skyrim, Starfield, Fallout 4, Cyberpunk, BG3, etc.) ---
                string fallbackName = ModContainerService.CleanArchiveDisplayName(archivePath);
                var fomodConfig = FomodParserService.TryParseFomod(tempExtractionPath, fallbackName);
                if (fomodConfig != null)
                {
                    if (PromptFomodWizardAsync != null)
                    {
                        bool confirmed = await PromptFomodWizardAsync(fomodConfig);
                        if (!confirmed)
                        {
                            Console.WriteLine($"🚫 [FOMOD] Installation cancelled by user for '{fomodConfig.ModuleName}'.");
                            return;
                        }
                    }

                                        string displayName = string.IsNullOrWhiteSpace(fomodConfig.ModuleName) ? fallbackName : fomodConfig.ModuleName;

                    var dlMeta = NxmHandlerService.TryReadDownloadMeta(archivePath);
                    var (archiveId, archiveUrl) = ModContainerService.TryExtractNexusLink(
                        Path.GetFileName(archivePath), gameName);
                    int? resolvedFomodId = dlMeta?.ModId ?? fomodConfig.NexusModId ?? archiveId;
                    string? resolvedFomodUrl = !string.IsNullOrWhiteSpace(dlMeta?.ModPageUrl)
                        ? dlMeta.ModPageUrl
                        : (!string.IsNullOrWhiteSpace(fomodConfig.ModWebsite) ? fomodConfig.ModWebsite : archiveUrl);
                    string? resolvedFomodVer = !string.IsNullOrWhiteSpace(dlMeta?.InstalledVersion)
                        ? dlMeta.InstalledVersion
                        : (!string.IsNullOrWhiteSpace(fomodConfig.ModVersion)
                            ? fomodConfig.ModVersion
                            : ModContainerService.TryExtractModVersion(Path.GetFileName(archivePath)));

                    var (containerDir, existingManifest) = ModContainerService.ResolveTargetContainerForInstall(
                        targetGameRootDirectory, archivePath, displayName, resolvedFomodId);
                    ModContainerService.ClearContainerPayloadKeepMetadata(containerDir);

                    string subfolderPrefix = ResolveFomodSubfolderPrefix(gameName);
                    int stagedCount = FomodParserService.StageSelectedFomodFiles(fomodConfig, containerDir, subfolderPrefix);

                    var stagedFiles = Directory.Exists(containerDir)
                        ? Directory.GetFiles(containerDir, "*.*", SearchOption.AllDirectories)
                        : Array.Empty<string>();

                    bool hasCodeOrEsp = stagedFiles.Any(f =>
                        SkyrimPluginExtensions.Contains(Path.GetExtension(f)) ||
                        f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".pex", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".reds", StringComparison.OrdinalIgnoreCase));

                    ModTier tier = hasCodeOrEsp ? ModTier.Core : ModTier.Assets;

                    SaveUpgradedManifest(
                        containerDir,
                        existingManifest,
                        displayName,
                        gameName,
                        tier,
                        nexusModId: resolvedFomodId,
                        nexusFileId: dlMeta?.FileId,
                        modPageUrl: resolvedFomodUrl,
                        installedVersion: resolvedFomodVer,
                        sourceArchivePath: cachedArchivePath);

                    Console.WriteLine($"🧙 [FOMOD] Installed '{displayName}' ({stagedCount} file(s), Tier: {tier}).");
                    return;
                }


                // --- VALHEIM (BepInEx) PIPELINE ---
                if (gameName.Contains("Valheim", StringComparison.OrdinalIgnoreCase))
                {
                    InstallValheimArchive(tempExtractionPath, archivePath, targetGameRootDirectory);
                    return;
                }

                // --- NO MAN'S SKY PIPELINE ---
                if (gameName.Contains("No Man's Sky", StringComparison.OrdinalIgnoreCase))
                {
                    InstallNoMansSkyArchive(tempExtractionPath, archivePath, targetGameRootDirectory);
                    return;
                }

                // --- CLAIR OBSCUR: EXPEDITION 33 (UE5) PIPELINE ---
                if (gameName.Contains("Expedition 33", StringComparison.OrdinalIgnoreCase))
                {
                    InstallExpedition33Archive(tempExtractionPath, archivePath, targetGameRootDirectory);
                    return;
                }

                // --- DIVINITY: ORIGINAL SIN 2 DEFINITIVE EDITION PIPELINE ---
                if (gameName.Contains("Divinity", StringComparison.OrdinalIgnoreCase))
                {
                    InstallDivinityOS2Archive(tempExtractionPath, archivePath, targetGameRootDirectory, gameName);
                    return;
                }

                // --- SKYRIM SPECIAL EDITION PIPELINE ---
                if (gameName.Contains("Skyrim", StringComparison.OrdinalIgnoreCase))
                {
                    InstallSkyrimArchive(tempExtractionPath, archivePath, targetGameRootDirectory, gameName);
                    return;
                }

                // --- THE WITCHER 3 CONTAINER PIPELINE ---
                InstallWitcher3Archive(tempExtractionPath, archivePath, targetGameRootDirectory, gameName);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ Extraction pipeline fault: {ex.Message}");
            }
            finally
            {
                if (Directory.Exists(tempExtractionPath))
                {
                    Directory.Delete(tempExtractionPath, true);
                }
            }
        }
                private static string ResolveFomodSubfolderPrefix(string gameName)
        {
            if (gameName.Contains("Skyrim", StringComparison.OrdinalIgnoreCase) ||
                gameName.Contains("Starfield", StringComparison.OrdinalIgnoreCase) ||
                gameName.Contains("Fallout", StringComparison.OrdinalIgnoreCase) ||
                gameName.Contains("Oblivion", StringComparison.OrdinalIgnoreCase))
            {
                return "Data";
            }

            return string.Empty;
        }
        public static string CacheArchiveForFomodRerun(string archivePath, string targetGameRootDirectory)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(targetGameRootDirectory) || !Directory.Exists(targetGameRootDirectory))
                    return archivePath;

                string archivesDir = Path.Combine(targetGameRootDirectory, ModContainerService.StagingRootName, "Archives");
                Directory.CreateDirectory(archivesDir);

                string destPath = Path.Combine(archivesDir, Path.GetFileName(archivePath));
                if (!string.Equals(Path.GetFullPath(archivePath), Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
                {
                    if (!File.Exists(destPath) || new FileInfo(destPath).Length != new FileInfo(archivePath).Length)
                        File.Copy(archivePath, destPath, overwrite: true);
                }
                return destPath;
            }
            catch
            {
                return archivePath;
            }
        }

        public static string? TryFindArchiveForMod(string gameInstallPath, InstalledModItem mod, string gameName)
        {
            ModContainerManifest? manifest = !string.IsNullOrEmpty(mod.StagingPath)
                ? ModContainerService.LoadManifest(mod.StagingPath)
                : null;

            if (!string.IsNullOrWhiteSpace(manifest?.SourceArchivePath) && File.Exists(manifest.SourceArchivePath))
                return manifest.SourceArchivePath;

            var searchDirs = new List<string>();
            string stagedArchives = Path.Combine(gameInstallPath, ModContainerService.StagingRootName, "Archives");
            if (Directory.Exists(stagedArchives)) searchDirs.Add(stagedArchives);

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string downloads = Path.Combine(home, "Downloads");
            if (Directory.Exists(downloads)) searchDirs.Add(downloads);

            string baseTitle = ModContainerService.ExtractBaseModTitle(mod.Name);
            int? targetModId = mod.NexusModId ?? manifest?.NexusModId;

            foreach (var dir in searchDirs)
            {
                string[] archives;
                try
                {
                    archives = Directory.GetFiles(dir, "*.*", SearchOption.TopDirectoryOnly)
                        .Where(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                                    f.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) ||
                                    f.EndsWith(".rar", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(File.GetLastWriteTimeUtc)
                        .ToArray();
                }
                catch { continue; }

                if (targetModId.HasValue && targetModId.Value > 0)
                {
                    foreach (var arch in archives)
                    {
                        var (archId, _) = ModContainerService.TryExtractNexusLink(Path.GetFileName(arch), gameName);
                        if (archId == targetModId.Value)
                            return arch;
                    }
                }

                if (!string.IsNullOrWhiteSpace(baseTitle))
                {
                    foreach (var arch in archives)
                    {
                        string archBase = ModContainerService.ExtractBaseModTitle(Path.GetFileName(arch));
                        if (string.Equals(archBase, baseTitle, StringComparison.OrdinalIgnoreCase))
                            return arch;
                    }
                }
            }

            return null;
        }

        private static void SaveUpgradedManifest(
            string containerDir,
            ModContainerManifest? existing,
            string displayName,
            string gameName,
            ModTier defaultTier,
            int? nexusModId = null,
            int? nexusFileId = null,
            string? modPageUrl = null,
            string? installedVersion = null,
            bool deployToGameRoot = false,
            bool requiresD3d11 = false,
            bool requiresDxgi = false,
            string? sourceArchivePath = null)
        {
            var manifest = existing ?? new ModContainerManifest();
            manifest.DisplayName = displayName;
            manifest.GameName = gameName;
            manifest.Tier = existing?.Tier ?? defaultTier;
            manifest.IsEnabled = existing?.IsEnabled ?? true;
            manifest.Priority = existing?.Priority ?? 999;
            manifest.CategoryGroup = existing?.CategoryGroup ?? "General";
            manifest.NexusModId = nexusModId ?? existing?.NexusModId;
            manifest.NexusFileId = nexusFileId ?? existing?.NexusFileId;
            manifest.ModPageUrl = !string.IsNullOrWhiteSpace(modPageUrl) ? modPageUrl : existing?.ModPageUrl;
            manifest.InstalledVersion = !string.IsNullOrWhiteSpace(installedVersion) ? installedVersion : existing?.InstalledVersion;
            manifest.DeployToGameRoot = deployToGameRoot;
            manifest.RequiresD3d11Override = requiresD3d11;
            manifest.RequiresDxgiOverride = requiresDxgi;
            manifest.SourceArchivePath = !string.IsNullOrWhiteSpace(sourceArchivePath) ? sourceArchivePath : existing?.SourceArchivePath;
            manifest.InstalledAtUtc = DateTime.UtcNow;

            ModContainerService.SaveManifest(containerDir, manifest);
        }

        private static void InstallWitcher3Archive(string tempExtractionPath, string archivePath, string targetGameRootDirectory, string gameName)
        {
            string displayName = ModContainerService.CleanArchiveDisplayName(archivePath);
            string containerDir = ModContainerService.GetContainerDirectory(targetGameRootDirectory, displayName);
            if (Directory.Exists(containerDir)) Directory.Delete(containerDir, true);

            string containerModsDir = Path.Combine(containerDir, "mods");
            string containerDlcDir = Path.Combine(containerDir, "dlc");
            string containerBinDir = Path.Combine(containerDir, "bin");

            string[] discoveredDirectories = Directory.GetDirectories(tempExtractionPath, "*", SearchOption.AllDirectories);
            var validModFolders = new List<string>();
            var validDlcFolders = new List<string>();
            string? discoveredBinFolder = null;

            foreach (var dir in discoveredDirectories)
            {
                string folderName = Path.GetFileName(dir);
                string lowerName = folderName.ToLowerInvariant();

                if (lowerName != "mods" && lowerName.StartsWith("mod"))
                    validModFolders.Add(dir);
                else if (lowerName != "dlc" && lowerName.StartsWith("dlc"))
                    validDlcFolders.Add(dir);
                else if (lowerName == "bin" && discoveredBinFolder == null)
                    discoveredBinFolder = dir;
            }

            if (validModFolders.Count == 0 && validDlcFolders.Count == 0 && discoveredBinFolder == null)
            {
                string cleanModFolder = "mod_" + ModContainerService.SanitizeName(displayName).Replace("_", "");
                CopyDirectoryCrossDevice(tempExtractionPath, Path.Combine(containerModsDir, cleanModFolder));
            }
            else
            {
                foreach (string sourceFolder in validModFolders)
                {
                    string folderName = Path.GetFileName(sourceFolder);
                    CopyDirectoryCrossDevice(sourceFolder, Path.Combine(containerModsDir, folderName));
                }

                foreach (string sourceFolder in validDlcFolders)
                {
                    string folderName = Path.GetFileName(sourceFolder);
                    CopyDirectoryCrossDevice(sourceFolder, Path.Combine(containerDlcDir, folderName));
                }

                if (discoveredBinFolder != null)
                {
                    CopyDirectoryCrossDevice(discoveredBinFolder, containerBinDir);
                }
            }

            bool isAssetOnly = validModFolders.Count == 0 && validDlcFolders.Count > 0;
            var manifest = new ModContainerManifest
            {
                DisplayName = displayName,
                GameName = gameName,
                Tier = isAssetOnly ? ModTier.Assets : ModTier.Core,
                IsEnabled = true
            };
            ModContainerService.SaveManifest(containerDir, manifest);
            Console.WriteLine($"✅ Staged Witcher 3 container '{displayName}' ({validModFolders.Count} mod, {validDlcFolders.Count} dlc).");
        }
        private static void InstallValheimArchive(string tempExtractionPath, string archivePath, string targetGameRootDirectory)
        {
            var innerArchives = Directory.GetFiles(tempExtractionPath, "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".rar", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (innerArchives.Count > 0 && Directory.GetFiles(tempExtractionPath, "*.dll", SearchOption.AllDirectories).Length == 0)
            {
                string innerExtractDir = Path.Combine(tempExtractionPath, "_inner");
                Directory.CreateDirectory(innerExtractDir);
                foreach (var inner in innerArchives)
                {
                    using var subArchive = ArchiveFactory.OpenArchive(inner);
                    foreach (var entry in subArchive.Entries.Where(e => !e.IsDirectory && !string.IsNullOrEmpty(e.Key)))
                    {
                        string normalizedRelPath = entry.Key.Replace('\\', '/').TrimStart('/');
                        string fullDestPath = Path.Combine(innerExtractDir, normalizedRelPath);
                        string? destDir = Path.GetDirectoryName(fullDestPath);
                        if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);

                        entry.WriteToFile(fullDestPath, new ExtractionOptions
                        {
                            Overwrite = true
                        });
                    }
                }

                tempExtractionPath = innerExtractDir;
            }

            string? bepInExRoot = Directory.GetDirectories(tempExtractionPath, "BepInEx", SearchOption.AllDirectories).FirstOrDefault();
            if (bepInExRoot != null && Directory.Exists(Path.Combine(bepInExRoot, "core")))
            {
                string parentOfBepInEx = Directory.GetParent(bepInExRoot)!.FullName;
                CopyDirectoryCrossDevice(parentOfBepInEx, targetGameRootDirectory);

                if (!OperatingSystem.IsWindows())
                {
                    foreach (var shFile in Directory.GetFiles(targetGameRootDirectory, "*.sh"))
                    {
                        File.SetUnixFileMode(shFile,
                            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                    }
                }

                Console.WriteLine("✅ Installed BepInEx framework and set executable permissions!");
                return;
            }

            if (ValheimAssetPackService.IsValheimTextureAssetPack(tempExtractionPath))
            {
                string packName = Path.GetFileNameWithoutExtension(archivePath).Replace(" ", "_");
                int zipIdx = packName.IndexOf(".zip", StringComparison.OrdinalIgnoreCase);
                if (zipIdx > 0) packName = packName.Substring(0, zipIdx);
                int dateIdx = packName.IndexOf("_202");
                if (dateIdx > 0) packName = packName.Substring(0, dateIdx);

                string stagingPackDir = ValheimAssetPackService.GetStagingPackDirectory(targetGameRootDirectory, packName);
                if (Directory.Exists(stagingPackDir)) Directory.Delete(stagingPackDir, true);

                CopyDirectoryCrossDevice(tempExtractionPath, stagingPackDir);
                ValheimAssetPackService.NormalizeStagedPackLayout(stagingPackDir);
                File.WriteAllText(Path.Combine(stagingPackDir, ".percival_tier"), "Assets");

                Console.WriteLine($"🎨 Staged Valheim HD Texture / Asset Pack: {packName}");
                return;
            }

            string displayName = ModContainerService.CleanArchiveDisplayName(archivePath);
            string containerDir = ModContainerService.GetContainerDirectory(targetGameRootDirectory, displayName);
            if (Directory.Exists(containerDir)) Directory.Delete(containerDir, true);

            string modFolderName = ModContainerService.SanitizeName(displayName);
            if (modFolderName.Length > 30) modFolderName = modFolderName.Substring(0, 30);

            string? nestedPlugins = Directory.GetDirectories(tempExtractionPath, "plugins", SearchOption.AllDirectories).FirstOrDefault();
            string sourcePayload = nestedPlugins ?? tempExtractionPath;

            if (nestedPlugins != null)
            {
                var subDirs = Directory.GetDirectories(nestedPlugins);
                if (subDirs.Length == 1)
                {
                    modFolderName = Path.GetFileName(subDirs[0]);
                    sourcePayload = subDirs[0];
                }
            }

            string containerPluginDest = Path.Combine(containerDir, "BepInEx", "plugins", modFolderName);
            CopyDirectoryCrossDevice(sourcePayload, containerPluginDest);

            ModContainerService.SaveManifest(containerDir, new ModContainerManifest
            {
                DisplayName = displayName,
                GameName = "Valheim",
                Tier = ModTier.Core,
                IsEnabled = true
            });
            Console.WriteLine($"✅ Staged Valheim plugin container: {displayName}");
        }
          private static readonly string[] NmsAssetRoots =
        {
            "METADATA", "MODELS", "TEXTURES", "SHADERS", "AUDIO", "UI", "GLOBALS", "FONTS", "PIPELINES"
        };

        private static void InstallNoMansSkyArchive(string tempExtractionPath, string archivePath, string targetGameRootDirectory)
        {
            string displayName = ModContainerService.CleanArchiveDisplayName(archivePath);
            string containerDir = ModContainerService.GetContainerDirectory(targetGameRootDirectory, displayName);
            if (Directory.Exists(containerDir)) Directory.Delete(containerDir, true);

            string modFolderName = ModContainerService.SanitizeName(displayName);
            string? nestedMods = Directory.GetDirectories(tempExtractionPath, "MODS", SearchOption.AllDirectories).FirstOrDefault();
            string sourcePayload = nestedMods ?? tempExtractionPath;

            // Find the actual mod root folder that directly contains NMS asset folders (METADATA, MODELS, TEXTURES, etc.)
            var nmsRootSubdir = Directory.GetDirectories(sourcePayload, "*", SearchOption.AllDirectories)
                .FirstOrDefault(d => NmsAssetRoots.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase));

            if (nmsRootSubdir != null)
            {
                var actualModDir = Directory.GetParent(nmsRootSubdir);
                if (actualModDir != null && actualModDir.FullName.StartsWith(sourcePayload, StringComparison.OrdinalIgnoreCase))
                {
                    sourcePayload = actualModDir.FullName;
                    if (!actualModDir.FullName.Equals(tempExtractionPath, StringComparison.OrdinalIgnoreCase) &&
                        !actualModDir.Name.Equals("MODS", StringComparison.OrdinalIgnoreCase))
                    {
                        modFolderName = actualModDir.Name;
                    }
                }
            }
            else
            {
                // Fallback: unwrap single inner mod folder ignoring README/docs
                var subDirs = Directory.GetDirectories(sourcePayload);
                var nonDocFiles = Directory.GetFiles(sourcePayload)
                    .Where(f => !f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                             && !f.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                             && !f.EndsWith(".url", StringComparison.OrdinalIgnoreCase)
                             && !f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                             && !f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
                    .ToArray();

                if (subDirs.Length == 1 && nonDocFiles.Length == 0)
                {
                    modFolderName = Path.GetFileName(subDirs[0]);
                    sourcePayload = subDirs[0];
                }
            }

            string containerDest = Path.Combine(containerDir, "GAMEDATA", "MODS", modFolderName);
            CopyDirectoryCrossDevice(sourcePayload, containerDest);

            ModContainerService.SaveManifest(containerDir, new ModContainerManifest
            {
                DisplayName = displayName,
                GameName = "No Man's Sky",
                Tier = ModTier.Core,
                IsEnabled = true
            });
            Console.WriteLine($"✅ Staged No Man's Sky mod container: {displayName} (folder: {modFolderName})");
        }

        private static void InstallExpedition33Archive(string tempExtractionPath, string archivePath, string targetGameRootDirectory)
        {
            string win64Dir = Path.Combine(targetGameRootDirectory, "Sandfall", "Binaries", "Win64");

            if (Directory.GetFiles(tempExtractionPath, "dwmapi.dll", SearchOption.AllDirectories).Length > 0)
            {
                Directory.CreateDirectory(win64Dir);
                string? sandfallRoot = Directory.GetDirectories(tempExtractionPath, "Sandfall", SearchOption.AllDirectories).FirstOrDefault();
                string payload = sandfallRoot != null ? Directory.GetParent(sandfallRoot)!.FullName : tempExtractionPath;
                CopyDirectoryCrossDevice(payload, sandfallRoot != null ? targetGameRootDirectory : win64Dir);
                Console.WriteLine("✅ Deployed UE4SS framework into Sandfall/Binaries/Win64!");
                return;
            }

            string displayName = ModContainerService.CleanArchiveDisplayName(archivePath);
            string containerDir = ModContainerService.GetContainerDirectory(targetGameRootDirectory, displayName);
            if (Directory.Exists(containerDir)) Directory.Delete(containerDir, true);

            string modFolderName = ModContainerService.SanitizeName(displayName);

            string? scriptsDir = Directory.GetDirectories(tempExtractionPath, "Scripts", SearchOption.AllDirectories).FirstOrDefault();
            if (scriptsDir != null && Directory.GetFiles(scriptsDir, "*.lua", SearchOption.AllDirectories).Length > 0)
            {
                string modWrapper = Directory.GetParent(scriptsDir)!.FullName;
                string luaModName = modWrapper != tempExtractionPath ? Path.GetFileName(modWrapper) : modFolderName;
                string destLuaDir = Path.Combine(containerDir, "Sandfall", "Binaries", "Win64", "ue4ss", "Mods", luaModName);

                CopyDirectoryCrossDevice(modWrapper, destLuaDir);
                ModContainerService.SaveManifest(containerDir, new ModContainerManifest
                {
                    DisplayName = displayName,
                    GameName = "Clair Obscur: Expedition 33",
                    Tier = ModTier.Core,
                    IsEnabled = true
                });
                Console.WriteLine($"✅ Staged Expedition 33 Lua script container: {displayName}");
                return;
            }

            bool isLogicMod = Directory.GetDirectories(tempExtractionPath, "LogicMods", SearchOption.AllDirectories).Length > 0;
            string relSubRoot = isLogicMod
                ? Path.Combine("Sandfall", "Content", "Paks", "LogicMods")
                : Path.Combine("Sandfall", "Content", "Paks", "~mods");

            string? nestedTildeMods = Directory.GetDirectories(tempExtractionPath, "~mods", SearchOption.AllDirectories).FirstOrDefault()
                                   ?? Directory.GetDirectories(tempExtractionPath, "LogicMods", SearchOption.AllDirectories).FirstOrDefault();
            string sourcePayload = nestedTildeMods ?? tempExtractionPath;

            var subDirs = Directory.GetDirectories(sourcePayload);
            var rootFiles = Directory.GetFiles(sourcePayload);
            if (subDirs.Length == 1 && rootFiles.Length == 0)
            {
                modFolderName = Path.GetFileName(subDirs[0]);
                sourcePayload = subDirs[0];
            }

            string containerDest = Path.Combine(containerDir, relSubRoot, modFolderName);
            CopyDirectoryCrossDevice(sourcePayload, containerDest);

            ModContainerService.SaveManifest(containerDir, new ModContainerManifest
            {
                DisplayName = displayName,
                GameName = "Clair Obscur: Expedition 33",
                Tier = ModTier.Core,
                IsEnabled = true
            });
            Console.WriteLine($"✅ Staged Expedition 33 UE5 mod container: {displayName}");
        }

        private static void InstallDivinityOS2Archive(string tempExtractionPath, string archivePath, string targetGameRootDirectory, string gameName)
        {
            // 1. Detect Norbyte's Script Extender (DXGI.dll) -> drops directly into DefEd/bin/
            var dxgiFiles = Directory.GetFiles(tempExtractionPath, "DXGI.dll", SearchOption.AllDirectories);
            if (dxgiFiles.Length > 0)
            {
                string defEdBinDir = Path.Combine(targetGameRootDirectory, "DefEd", "bin");
                Directory.CreateDirectory(defEdBinDir);
                foreach (var dll in dxgiFiles)
                {
                    File.Copy(dll, Path.Combine(defEdBinDir, Path.GetFileName(dll)), true);
                }
                Console.WriteLine("✅ Deployed Norbyte Script Extender (DXGI.dll) into DefEd/bin! Remember WINEDLLOVERRIDES=\"dxgi=n,b\" in Steam.");
                return;
            }

            // 2. Stage .pak files into container under Larian Studios/Divinity Original Sin 2 Definitive Edition/Mods/
            string displayName = ModContainerService.CleanArchiveDisplayName(archivePath);
            string containerDir = ModContainerService.GetContainerDirectory(targetGameRootDirectory, displayName);
            if (Directory.Exists(containerDir)) Directory.Delete(containerDir, true);

            string containerModsDir = Path.Combine(
                containerDir,
                "Larian Studios",
                "Divinity Original Sin 2 Definitive Edition",
                "Mods");
            Directory.CreateDirectory(containerModsDir);

            var pakFiles = Directory.GetFiles(tempExtractionPath, "*.pak", SearchOption.AllDirectories);
            foreach (var pak in pakFiles)
            {
                File.Copy(pak, Path.Combine(containerModsDir, Path.GetFileName(pak)), true);
            }

            ModContainerService.SaveManifest(containerDir, new ModContainerManifest
            {
                DisplayName = displayName,
                GameName = gameName,
                Tier = ModTier.Core,
                IsEnabled = true
            });
            Console.WriteLine($"✅ Staged Divinity: OS 2 container '{displayName}' ({pakFiles.Length} .pak file(s)).");
        }
private static readonly string[] SkyrimDataSubfolders =
{
    "meshes", "textures", "skse", "scripts", "interface", "sound",
    "seq", "strings", "music", "shadersfx", "video", "grass", "lodsettings"
};

private static readonly string[] SkyrimPluginExtensions = { ".esp", ".esm", ".esl" };

private static readonly string[] SkyrimRootDllIndicators =
{
    "d3dx9_42.dll", "tbb.dll", "tbbmalloc.dll", "d3d11.dll", "d3dcompiler_46e.dll", "enbhost.exe", "dxgi.dll"
};

private static readonly string[] SkyrimEnbPresetFiles =
{
    "enbseries.ini", "enblocal.ini", "ReShade.ini", "ReShadePreset.ini"
};

private static readonly string[] SkyrimEnbPresetFolders =
{
    "enbseries", "reshade-shaders"
};

private static void InstallSkyrimArchive(string tempExtractionPath, string archivePath, string targetGameRootDirectory, string gameName)
{
    string displayName = ModContainerService.CleanArchiveDisplayName(archivePath);

    // 1. Detect SKSE64 Framework archive (contains skse64_loader.exe)
    var skseLoader = Directory.GetFiles(tempExtractionPath, "skse64_loader.exe", SearchOption.AllDirectories).FirstOrDefault();
    if (skseLoader != null)
    {
        string skseRoot = Directory.GetParent(skseLoader)!.FullName;

        // Copy root SKSE64 files (skse64_loader.exe, skse64_*.dll) to Skyrim root
        foreach (var file in Directory.GetFiles(skseRoot))
        {
            string fileName = Path.GetFileName(file);
            if (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(file, Path.Combine(targetGameRootDirectory, fileName), true);
            }
        }

        // Route Steam launcher to skse64_loader.exe so Steam Play / Percival Launch boots SKSE automatically
        string launcherPath = Path.Combine(targetGameRootDirectory, "SkyrimSELauncher.exe");
        string launcherBackup = Path.Combine(targetGameRootDirectory, "SkyrimSELauncher.exe.bak");
        if (File.Exists(launcherPath) && !File.Exists(launcherBackup) && new FileInfo(launcherPath).LinkTarget == null)
        {
            File.Move(launcherPath, launcherBackup);
        }
        if (!File.Exists(launcherPath))
        {
            File.Copy(skseLoader, launcherPath, true);
        }

        // Stage SKSE Data/Scripts into a managed container
        string skseDataDir = Path.Combine(skseRoot, "Data");
        if (Directory.Exists(skseDataDir))
        {
            string skseContainer = ModContainerService.GetContainerDirectory(targetGameRootDirectory, "SKSE64 Scripts");
            if (Directory.Exists(skseContainer)) Directory.Delete(skseContainer, true);

            CopySkyrimDataNormalized(skseDataDir, Path.Combine(skseContainer, "Data"));
            ModContainerService.SaveManifest(skseContainer, new ModContainerManifest
            {
                DisplayName = "SKSE64 Scripts",
                GameName = gameName,
                Tier = ModTier.Core,
                IsEnabled = true,
                Priority = 1
            });
        }

        Console.WriteLine("✅ Installed SKSE64 framework, routed Steam launcher, and staged SKSE64 Scripts container!");
        return;
    }

    var dlMeta = NxmHandlerService.TryReadDownloadMeta(archivePath);
    var (archiveId, archiveUrl) = ModContainerService.TryExtractNexusLink(Path.GetFileName(archivePath), gameName);
    int? resolvedId = dlMeta?.ModId ?? archiveId;
    string? resolvedUrl = !string.IsNullOrWhiteSpace(dlMeta?.ModPageUrl) ? dlMeta.ModPageUrl : archiveUrl;
    string? resolvedVer = !string.IsNullOrWhiteSpace(dlMeta?.InstalledVersion)
        ? dlMeta.InstalledVersion
        : ModContainerService.TryExtractModVersion(Path.GetFileName(archivePath));

    var (containerDir, existingManifest) = ModContainerService.ResolveTargetContainerForInstall(
        targetGameRootDirectory, archivePath, displayName, resolvedId);
    ModContainerService.ClearContainerPayloadKeepMetadata(containerDir);

    // 2. Detect Game-Root packages: ENB Binaries (WrapperVersion/), ENB/ReShade Presets, or Engine Fixes Part 2
    var allExtractedFiles = Directory.GetFiles(tempExtractionPath, "*.*", SearchOption.AllDirectories);
    var allExtractedDirs = Directory.GetDirectories(tempExtractionPath, "*", SearchOption.AllDirectories);

    bool hasPlugins = allExtractedFiles.Any(f =>
        SkyrimPluginExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));

        var rootBinaryAnchor = allExtractedFiles.FirstOrDefault(f =>
        SkyrimRootDllIndicators.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase) &&
        !f.Contains("InjectorVersion", StringComparison.OrdinalIgnoreCase));

    var enbPresetFileAnchor = allExtractedFiles.FirstOrDefault(f =>
        SkyrimEnbPresetFiles.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase));

    var enbPresetFolderAnchor = allExtractedDirs.FirstOrDefault(d =>
        SkyrimEnbPresetFolders.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase));

    string? gameRootPayload = null;
    if (rootBinaryAnchor != null && !hasPlugins)
    {
        gameRootPayload = Directory.GetParent(rootBinaryAnchor)!.FullName;
    }
    else if ((enbPresetFileAnchor != null || enbPresetFolderAnchor != null) && !hasPlugins)
    {
        gameRootPayload = enbPresetFileAnchor != null
            ? Directory.GetParent(enbPresetFileAnchor)!.FullName
            : Directory.GetParent(enbPresetFolderAnchor!)!.FullName;
    }

    if (gameRootPayload != null)
    {
        CopyDirectoryCrossDevice(gameRootPayload, containerDir);

        var stagedRootFiles = Directory.GetFiles(containerDir, "*.*", SearchOption.AllDirectories)
            .Select(Path.GetFileName)
            .Where(n => n != null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        bool needsD3d11 = stagedRootFiles.Contains("d3d11.dll") ||
                          stagedRootFiles.Contains("enbseries.ini") ||
                          Directory.Exists(Path.Combine(containerDir, "enbseries"));

        bool needsDxgi = stagedRootFiles.Contains("dxgi.dll") ||
                         stagedRootFiles.Contains("ReShade.ini") ||
                         Directory.Exists(Path.Combine(containerDir, "reshade-shaders"));

        SaveUpgradedManifest(
            containerDir,
            existingManifest,
            displayName,
            gameName,
            ModTier.Assets,
            nexusModId: resolvedId,
            nexusFileId: dlMeta?.FileId,
            modPageUrl: resolvedUrl,
            installedVersion: resolvedVer,
            deployToGameRoot: true,
            requiresD3d11: needsD3d11,
            requiresDxgi: needsDxgi);

        Console.WriteLine($"🎨 Staged Game-Root ENB/ReShade/Binary container: {displayName} (d3d11={needsD3d11}, dxgi={needsDxgi}).");
        return;
    }

    // 3. Standard Data/ Mod Normalization (unwraps Data/ or single wrapper folder)
    string sourcePayload = ResolveSkyrimDataPayloadRoot(tempExtractionPath);
    string containerDataDest = Path.Combine(containerDir, "Data");
    CopySkyrimDataNormalized(sourcePayload, containerDataDest);

    // 4. Determine Core vs. Assets tier automatically
    var stagedFiles = Directory.GetFiles(containerDataDest, "*.*", SearchOption.AllDirectories);
    bool hasCodeOrEsp = stagedFiles.Any(f =>
        SkyrimPluginExtensions.Contains(Path.GetExtension(f)) ||
        f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
        f.EndsWith(".pex", StringComparison.OrdinalIgnoreCase));

    ModTier tier = hasCodeOrEsp ? ModTier.Core : ModTier.Assets;

    SaveUpgradedManifest(
        containerDir,
        existingManifest,
        displayName,
        gameName,
        tier,
        nexusModId: resolvedId,
        nexusFileId: dlMeta?.FileId,
        modPageUrl: resolvedUrl,
        installedVersion: resolvedVer,
        sourceArchivePath: CacheArchiveForFomodRerun(archivePath, targetGameRootDirectory));
    Console.WriteLine($"✅ Staged Skyrim SE container '{displayName}' (Tier: {tier}).");
}

private static string ResolveSkyrimDataPayloadRoot(string tempExtractionPath)
{
    // If an explicit "Data" directory exists inside the archive, use it directly
    var explicitDataDir = Directory.GetDirectories(tempExtractionPath, "Data", SearchOption.AllDirectories)
        .OrderBy(d => d.Length)
        .FirstOrDefault();
    if (explicitDataDir != null)
        return explicitDataDir;

    // Look for a directory directly containing .esp/.esm/.esl or canonical Skyrim subfolders (meshes, textures, skse, etc.)
    var candidateDirs = new List<string> { tempExtractionPath };
    candidateDirs.AddRange(Directory.GetDirectories(tempExtractionPath, "*", SearchOption.AllDirectories));

    foreach (var dir in candidateDirs.OrderBy(d => d.Length))
    {
        bool hasDirectPlugin = Directory.GetFiles(dir, "*.*", SearchOption.TopDirectoryOnly)
            .Any(f => SkyrimPluginExtensions.Contains(Path.GetExtension(f)));
        if (hasDirectPlugin)
            return dir;

        bool hasSkyrimSubfolder = Directory.GetDirectories(dir, "*", SearchOption.TopDirectoryOnly)
            .Any(sub => SkyrimDataSubfolders.Contains(Path.GetFileName(sub), StringComparer.OrdinalIgnoreCase));
        if (hasSkyrimSubfolder)
            return dir;
    }

    return tempExtractionPath;
}

private static void CopySkyrimDataNormalized(string sourceDir, string destDataDir)
{
    Directory.CreateDirectory(destDataDir);

        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
    {
        string relPath = Path.GetRelativePath(sourceDir, file);
        string[] parts = relPath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // Canonicalize top-level Skyrim Data subdirectories to lowercase to prevent Linux ext4 case mismatches
        if (parts.Length > 1 && SkyrimDataSubfolders.Contains(parts[0], StringComparer.OrdinalIgnoreCase))
        {
            parts[0] = parts[0].ToLowerInvariant();
        }
        else if (parts.Length > 1 && parts[0].Equals("SKSE", StringComparison.OrdinalIgnoreCase))
        {
            parts[0] = "skse";
        }

        // Also normalize SKSE/Plugins -> skse/plugins
        if (parts.Length > 2 && parts[0] == "skse" && parts[1].Equals("Plugins", StringComparison.OrdinalIgnoreCase))
        {
            parts[1] = "plugins";
        }

        string normalizedRel = Path.Combine(parts);
        string destFile = Path.Combine(destDataDir, normalizedRel);
        Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);
        File.Copy(file, destFile, true);
    }
}

        private static void CopyDirectoryCrossDevice(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);

            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string destFile = Path.Combine(destDir, Path.GetFileName(file));
                File.Copy(file, destFile, true);
            }

            foreach (string subDir in Directory.GetDirectories(sourceDir))
            {
                string destSubDir = Path.Combine(destDir, Path.GetFileName(subDir));
                CopyDirectoryCrossDevice(subDir, destSubDir);
            }
        }
    }
}
