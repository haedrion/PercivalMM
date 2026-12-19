using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PercivalMM.Core.Models;

namespace PercivalMM.Core.Services;

public static partial class ValheimLayeredTextureMergerService
{
    public const string MergedPackFolderName = "_PercivalMergedAssetPack";

    public static string GetMergedPackDirectory(string gameInstallPath)
        => Path.Combine(ValheimAssetPackService.GetStagingRootDirectory(gameInstallPath), MergedPackFolderName);

    public static async Task<string> BuildOrReuseMergedPackAsync(
        string gameInstallPath,
        IEnumerable<InstalledModItem> orderedAssetPacks,
        bool shrinkForLowVram,
        int maxTextureDimension = 2048,
        Action<string>? telemetryLog = null,
        CancellationToken cancellationToken = default)
    {
        var activePacks = orderedAssetPacks
            .Where(p => p.IsEnabled && !p.IsSeparator &&
                        (p.StagingPath != null || p.FolderPath.Replace('\\', '/').Contains($"/{ValheimAssetPackService.StagingRootName}/{ValheimAssetPackService.PacksSubdir}/")))
            .OrderBy(p => p.Priority)
            .ToList();

        string mergedDir = GetMergedPackDirectory(gameInstallPath);
        string manifestPath = Path.Combine(mergedDir, ".percival_merge_fingerprint.txt");

        string fingerprint = ComputeMergeFingerprint(activePacks, shrinkForLowVram, maxTextureDimension);

        if (Directory.Exists(mergedDir) && File.Exists(manifestPath))
        {
            string existingFingerprint = await File.ReadAllTextAsync(manifestPath, cancellationToken);
            if (existingFingerprint.Trim() == fingerprint)
            {
                telemetryLog?.Invoke($"⚡ [Texture Merger] Reusing cached merged HD pack ({activePacks.Count} layer(s) combined).");
                return mergedDir;
            }
        }

        telemetryLog?.Invoke($"🧬 [Texture Merger] Building unified layered pack from {activePacks.Count} active pack(s)...");

        await Task.Run(() =>
        {
            if (Directory.Exists(mergedDir))
                Directory.Delete(mergedDir, recursive: true);

            Directory.CreateDirectory(mergedDir);

            foreach (var pack in activePacks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string sourceDir = pack.StagingPath ?? pack.FolderPath;
                if (!Directory.Exists(sourceDir)) continue;

                telemetryLog?.Invoke($"   ↳ Layering [{pack.Priority}] {pack.Name}...");

                foreach (string srcFile in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
                {
                    if (Path.GetFileName(srcFile).StartsWith(".percival", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string relPath = Path.GetRelativePath(sourceDir, srcFile);
                    string destFile = Path.Combine(mergedDir, relPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);
                    File.Copy(srcFile, destFile, overwrite: true);
                }
            }
        }, cancellationToken);

        if (shrinkForLowVram)
        {
            telemetryLog?.Invoke($"🔧 [Texture Merger] Shrinking >{maxTextureDimension}px textures to fit <=8 GB VRAM...");
            await ValheimAssetPackService.DownscalePackTexturesAsync(mergedDir, maxTextureDimension, telemetryLog, cancellationToken);
            await DownscaleUnityAssetBundlesAsync(mergedDir, maxTextureDimension, telemetryLog, cancellationToken);
        }

        await File.WriteAllTextAsync(manifestPath, fingerprint, cancellationToken);
        telemetryLog?.Invoke("✅ [Texture Merger] Unified layered texture pack ready for deployment.");

        return mergedDir;
    }

    private static string ComputeMergeFingerprint(
        List<InstalledModItem> activePacks,
        bool shrinkForLowVram,
        int maxDimension)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"shrink={shrinkForLowVram};maxDim={maxDimension}");
        foreach (var p in activePacks)
        {
            string dir = p.StagingPath ?? p.FolderPath;
            long fileCount = Directory.Exists(dir) ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length : 0;
            sb.AppendLine($"{p.Priority}|{p.Name}|{dir}|{fileCount}");
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash);
    }
}
