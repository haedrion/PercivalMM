using SkiaSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PercivalMM.Core.Models;

namespace PercivalMM.Core.Services;

public class ValheimAssetPackService
{
    public const string StagingRootName = ".percival_staging";
    public const string PacksSubdir = "AssetPacks";
    public const string VanillaBackupSubdir = "VanillaBackup";

    public static string GetStagingRootDirectory(string gameInstallPath)
        => Path.Combine(gameInstallPath, StagingRootName, PacksSubdir);

    public static string GetStagingPackDirectory(string gameInstallPath, string packName)
        => Path.Combine(GetStagingRootDirectory(gameInstallPath), packName);

    public static string GetVanillaBackupDirectory(string gameInstallPath)
        => Path.Combine(gameInstallPath, StagingRootName, VanillaBackupSubdir);

    public static bool IsValheimTextureAssetPack(string extractedTempDir)
    {
        if (!Directory.Exists(extractedTempDir))
            return false;

        var relativePaths = Directory.GetFiles(extractedTempDir, "*.*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(extractedTempDir, f));

        return IsValheimTextureAssetPack(relativePaths);
    }

    public static bool IsValheimTextureAssetPack(IEnumerable<string> normalizedArchivePaths)
    {
        var paths = normalizedArchivePaths
            .Select(p => p.Replace('\\', '/').TrimStart('/'))
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

        bool hasTextureDataFolder = paths.Any(p =>
            p.Contains("HDValheimTexturesData/", StringComparison.OrdinalIgnoreCase) ||
            p.Contains("HDTerrainData/", StringComparison.OrdinalIgnoreCase) ||
            p.Contains("CustomTextures/", StringComparison.OrdinalIgnoreCase));

        bool hasRawAssetFiles = paths.Any(p =>
            p.Contains("valheim_Data/", StringComparison.OrdinalIgnoreCase) ||
            p.EndsWith(".assets", StringComparison.OrdinalIgnoreCase) ||
            p.EndsWith(".ress", StringComparison.OrdinalIgnoreCase) ||
            p.EndsWith(".resource", StringComparison.OrdinalIgnoreCase));

        bool hasNonTextureDll = paths.Any(p =>
            p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
            !p.Contains("valheim_Data/Managed/", StringComparison.OrdinalIgnoreCase) &&
            !p.Contains("Texture", StringComparison.OrdinalIgnoreCase) &&
            !p.Contains("Terrain", StringComparison.OrdinalIgnoreCase));

        if (hasNonTextureDll && !hasTextureDataFolder)
            return false;

        return hasTextureDataFolder || hasRawAssetFiles;
    }

    public static void NormalizeStagedPackLayout(string stagingPackDir)
    {
        if (!Directory.Exists(stagingPackDir))
            return;

        var topDirs = Directory.GetDirectories(stagingPackDir);
        var topFiles = Directory.GetFiles(stagingPackDir);

        if (topFiles.Length == 0 && topDirs.Length == 1)
        {
            string innerDir = topDirs[0];
            string innerName = Path.GetFileName(innerDir);

            if (!innerName.Equals("valheim_Data", StringComparison.OrdinalIgnoreCase) &&
                !innerName.Equals("BepInEx", StringComparison.OrdinalIgnoreCase) &&
                !innerName.Equals("CustomTextures", StringComparison.OrdinalIgnoreCase) &&
                !innerName.EndsWith("Data", StringComparison.OrdinalIgnoreCase))
            {
                string tempDir = stagingPackDir + "_unwrap_tmp";
                Directory.Move(innerDir, tempDir);
                Directory.Delete(stagingPackDir, recursive: true);
                Directory.Move(tempDir, stagingPackDir);
            }
        }

        string nestedPlugins = Path.Combine(stagingPackDir, "BepInEx", "plugins");
        if (Directory.Exists(nestedPlugins))
        {
            foreach (var dir in Directory.GetDirectories(nestedPlugins))
            {
                string dest = Path.Combine(stagingPackDir, Path.GetFileName(dir));
                if (!Directory.Exists(dest))
                    Directory.Move(dir, dest);
            }
            foreach (var file in Directory.GetFiles(nestedPlugins))
            {
                string dest = Path.Combine(stagingPackDir, Path.GetFileName(file));
                if (!File.Exists(dest))
                    File.Move(file, dest);
            }
            try { Directory.Delete(Path.Combine(stagingPackDir, "BepInEx"), recursive: true); } catch { }
        }
    }
    public static string SyncDeployedAssetPacks(string gameInstallPath, IEnumerable<InstalledModItem> orderedAssetPacks)
    {
        string backupRoot = GetVanillaBackupDirectory(gameInstallPath);
        Directory.CreateDirectory(backupRoot);

        foreach (string backupFile in Directory.EnumerateFiles(backupRoot, "*", SearchOption.AllDirectories))
        {
            string relPath = Path.GetRelativePath(backupRoot, backupFile);
            string targetFile = Path.Combine(gameInstallPath, relPath);
            Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
            File.Copy(backupFile, targetFile, overwrite: true);
        }

        string pluginsDir = Path.Combine(gameInstallPath, "BepInEx", "plugins");
        if (Directory.Exists(pluginsDir))
        {
            foreach (var dir in Directory.GetDirectories(pluginsDir))
            {
                if (new DirectoryInfo(dir).LinkTarget != null)
                    Directory.Delete(dir, false);
            }
            foreach (var file in Directory.GetFiles(pluginsDir))
            {
                if (new FileInfo(file).LinkTarget != null)
                    File.Delete(file);
            }
        }

        var activePacks = orderedAssetPacks
            .Where(p => p.IsEnabled && !p.IsSeparator &&
                        (p.StagingPath != null || p.FolderPath.Replace('\\', '/').Contains($"/{StagingRootName}/{PacksSubdir}/")))
            .OrderBy(p => p.Priority)
            .ToList();

        int totalAppliedFiles = 0;

        foreach (var pack in activePacks)
        {
            string packStageDir = pack.StagingPath ?? pack.FolderPath;
            if (!Directory.Exists(packStageDir))
                continue;

            bool hasRawValheimData = Directory.Exists(Path.Combine(packStageDir, "valheim_Data")) ||
                                     Directory.GetFiles(packStageDir, "*.assets", SearchOption.TopDirectoryOnly).Any();

            if (!hasRawValheimData)
            {
                Directory.CreateDirectory(pluginsDir);

                var topDirs = Directory.GetDirectories(packStageDir);
                var topFiles = Directory.GetFiles(packStageDir)
                    .Where(f => !Path.GetFileName(f).StartsWith(".percival", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (topDirs.Any() || topFiles.Any())
                {
                    foreach (var dir in topDirs)
                    {
                        string dirName = Path.GetFileName(dir);
                        if (dirName.Equals("BepInEx", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string linkPath = Path.Combine(pluginsDir, dirName);
                        if (Directory.Exists(linkPath) && new DirectoryInfo(linkPath).LinkTarget != null)
                            Directory.Delete(linkPath, false);

                        if (!Directory.Exists(linkPath))
                            Directory.CreateSymbolicLink(linkPath, dir);
                    }

                    foreach (var file in topFiles)
                    {
                        string fileName = Path.GetFileName(file);
                        if (!fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                            !fileName.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string linkPath = Path.Combine(pluginsDir, fileName);
                        if (File.Exists(linkPath) && new FileInfo(linkPath).LinkTarget != null)
                            File.Delete(linkPath);

                        if (!File.Exists(linkPath))
                            File.CreateSymbolicLink(linkPath, file);
                    }

                    totalAppliedFiles += Directory.GetFiles(packStageDir, "*", SearchOption.AllDirectories).Length;
                    continue;
                }
            }

            foreach (string stagedFile in Directory.EnumerateFiles(packStageDir, "*", SearchOption.AllDirectories))
            {
                if (Path.GetFileName(stagedFile).StartsWith(".percival", StringComparison.OrdinalIgnoreCase))
                    continue;

                string relPath = Path.GetRelativePath(packStageDir, stagedFile);
                string targetFile = Path.Combine(gameInstallPath, relPath);
                string backupFile = Path.Combine(backupRoot, relPath);

                if (File.Exists(targetFile) && !File.Exists(backupFile))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(backupFile)!);
                    File.Copy(targetFile, backupFile, overwrite: false);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
                File.Copy(stagedFile, targetFile, overwrite: true);
                totalAppliedFiles++;
            }
        }

        return $"Synced {activePacks.Count} Valheim HD asset pack(s) ({totalAppliedFiles} files deployed, vanilla backup intact).";
    }

    public async Task SyncDeployedAssetPacksAsync(
        string gameInstallPath,
        IEnumerable<InstalledModItem> orderedAssetPacks,
        Action<string>? telemetryLog = null)
    {
        string summary = await Task.Run(() => SyncDeployedAssetPacks(gameInstallPath, orderedAssetPacks));
        telemetryLog?.Invoke($"[Asset Sync] {summary}");
    }
    public static async Task PreWarmAssetPacksAsync(
        string gameInstallPath,
        IEnumerable<InstalledModItem> activeAssetPacks,
        Action<string>? telemetryLog = null,
        CancellationToken cancellationToken = default)
    {
        var filesToWarm = new List<string>();

        foreach (var pack in activeAssetPacks.Where(p => p.IsEnabled && !p.IsSeparator))
        {
            string packStageDir = pack.StagingPath ?? pack.FolderPath;
            if (!Directory.Exists(packStageDir))
                continue;

            foreach (string stagedFile in Directory.EnumerateFiles(packStageDir, "*", SearchOption.AllDirectories))
            {
                if (Path.GetFileName(stagedFile).StartsWith(".percival", StringComparison.OrdinalIgnoreCase))
                    continue;

                filesToWarm.Add(stagedFile);
            }
        }

        if (filesToWarm.Count == 0)
            return;

        long totalBytes = filesToWarm.Sum(f => new FileInfo(f).Length);

        if (!LinuxHardwareProfileService.IsSafeToPreWarmAssets(totalBytes, out string safetyReason))
        {
            telemetryLog?.Invoke($"🛡️ [Asset Pre-Warm Guard] {safetyReason}");
            return;
        }

        double totalGb = totalBytes / (1024.0 * 1024.0 * 1024.0);
        telemetryLog?.Invoke($"⚡ [Asset Pre-Warm] Caching {filesToWarm.Count} HD texture file(s) ({totalGb:F2} GB) into Linux RAM page cache...");

        await Task.Run(async () =>
        {
            byte[] buffer = new byte[4 * 1024 * 1024];
            long bytesReadTotal = 0;
            int lastPercentReported = 0;

            foreach (string file in filesToWarm)
            {
                cancellationToken.ThrowIfCancellationRequested();

                await using var fs = new FileStream(
                    file,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    bufferSize: buffer.Length,
                    options: FileOptions.SequentialScan);

                int read;
                while ((read = await fs.ReadAsync(buffer, 0, buffer.Length, cancellationToken)) > 0)
                {
                    bytesReadTotal += read;
                    if (totalBytes > 0)
                    {
                        int pct = (int)((bytesReadTotal * 100L) / totalBytes);
                        if (pct >= lastPercentReported + 25)
                        {
                            lastPercentReported = pct;
                            telemetryLog?.Invoke($"⚡ [Asset Pre-Warm] RAM cache warm-up: {pct}% ({bytesReadTotal / (1024.0 * 1024.0 * 1024.0):F2} / {totalGb:F2} GB)");
                        }
                    }
                }
            }

            telemetryLog?.Invoke("✅ [Asset Pre-Warm] HD textures cached in RAM. Zero-stall streaming ready.");
        }, cancellationToken);
    }

    public static async Task<int> DownscalePackTexturesAsync(
        string stagingPackDir,
        int maxDimension = 2048,
        Action<string>? telemetryLog = null,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(stagingPackDir))
            return 0;

        var imageFiles = Directory.EnumerateFiles(stagingPackDir, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (imageFiles.Count == 0)
        {
            telemetryLog?.Invoke("ℹ️ [Texture Optimizer] No standalone PNG/JPG textures found (pack uses compiled Unity assets).");
            return 0;
        }

        telemetryLog?.Invoke($"🔧 [Texture Optimizer] Scanning {imageFiles.Count} texture(s) for >{maxDimension}px downscaling...");
        int resizedCount = 0;

        await Task.Run(() =>
        {
            Parallel.ForEach(
                imageFiles,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2),
                    CancellationToken = cancellationToken
                },
                filePath =>
                {
                    try
                    {
                        using var codec = SKCodec.Create(filePath);
                        if (codec == null || (codec.Info.Width <= maxDimension && codec.Info.Height <= maxDimension)) return;
                        double scale = Math.Min((double)maxDimension / codec.Info.Width, (double)maxDimension / codec.Info.Height);
                        int newWidth = Math.Max(4, (int)Math.Round(codec.Info.Width * scale));
                        int newHeight = Math.Max(4, (int)Math.Round(codec.Info.Height * scale));
                        using var srcBitmap = SKBitmap.Decode(filePath);
                        if (srcBitmap == null) return;
                        using var resized = srcBitmap.Resize(new SKImageInfo(newWidth, newHeight), new SKSamplingOptions(SKCubicResampler.Mitchell));
                        if (resized == null) return;
                        using var img = SKImage.FromBitmap(resized);
                        var fmt = filePath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || filePath.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png;
                        using var data = img.Encode(fmt, 92);
                        using var fs = File.Open(filePath, FileMode.Create, FileAccess.Write);
                        data.SaveTo(fs);

                        Interlocked.Increment(ref resizedCount);
                    }
                    catch (Exception ex)
                    {
                        telemetryLog?.Invoke($"⚠️ [Texture Optimizer] Skipped {Path.GetFileName(filePath)}: {ex.Message}");
                    }
                });
        }, cancellationToken);

        telemetryLog?.Invoke($"✅ [Texture Optimizer] Downscaled {resizedCount} oversized texture(s) to <={maxDimension}px.");
        return resizedCount;
    }
}
