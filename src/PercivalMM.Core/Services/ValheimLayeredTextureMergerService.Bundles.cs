using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using AssetsTools.NET.Texture;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace PercivalMM.Core.Services;

public static partial class ValheimLayeredTextureMergerService
{
    public static async Task<int> DownscaleUnityAssetBundlesAsync(
        string mergedDir,
        int maxDimension = 2048,
        Action<string>? telemetryLog = null,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(mergedDir))
            return 0;

        var candidateFiles = Directory.EnumerateFiles(mergedDir, "*.*", SearchOption.AllDirectories)
            .Where(f => !Path.GetFileName(f).StartsWith(".percival", StringComparison.OrdinalIgnoreCase))
            .Where(f => IsUnityAssetBundleHeader(f))
            .ToList();

        if (candidateFiles.Count == 0)
        {
            telemetryLog?.Invoke("ℹ️ [Bundle Optimizer] No compiled Unity AssetBundles detected in merged pack.");
            return 0;
        }

        telemetryLog?.Invoke($"📦 [Bundle Optimizer] Inspecting {candidateFiles.Count} Unity AssetBundle(s) for >{maxDimension}px Texture2D assets...");
        int totalDownscaledTextures = 0;

        await Task.Run(() =>
        {
            foreach (string bundlePath in candidateFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    int resizedInBundle = ProcessSingleAssetBundle(bundlePath, maxDimension, telemetryLog);
                    totalDownscaledTextures += resizedInBundle;
                }
                catch (Exception ex)
                {
                    telemetryLog?.Invoke($"⚠️ [Bundle Optimizer] Skipped {Path.GetFileName(bundlePath)}: {ex.Message}");
                }
            }
        }, cancellationToken);

        telemetryLog?.Invoke($"✅ [Bundle Optimizer] Downscaled {totalDownscaledTextures} oversized Texture2D asset(s) across Unity bundles.");
        return totalDownscaledTextures;
    }

    private static bool IsUnityAssetBundleHeader(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length < 16) return false;
            Span<byte> header = stackalloc byte[7];
            fs.ReadExactly(header);
            return System.Text.Encoding.ASCII.GetString(header) == "UnityFS";
        }
        catch
        {
            return false;
        }
    }
    private static int ProcessSingleAssetBundle(string bundlePath, int maxDimension, Action<string>? telemetryLog)
    {
        var manager = new AssetsManager();
        string classDataPath = Path.Combine(AppContext.BaseDirectory, "classdata.tpk");
        if (File.Exists(classDataPath))
        {
            manager.LoadClassPackage(classDataPath);
        }

        string unpackedTemp = bundlePath + ".unpacked.tmp";
        string rebuiltTemp = bundlePath + ".rebuilt.tmp";
        int resizedCount = 0;

        try
        {
            var bunInst = manager.LoadBundleFile(bundlePath, unpackIfPacked: false);
            int dirCount = bunInst.file.BlockAndDirInfo.DirectoryInfos.Count;
            if (dirCount == 0)
                return 0;

            using (var unpackFs = new FileStream(unpackedTemp, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                bunInst.file.Unpack(new AssetsFileWriter(unpackFs));
            }
            manager.UnloadAllBundleFiles();

            bunInst = manager.LoadBundleFile(unpackedTemp, unpackIfPacked: false);

            for (int dirIdx = 0; dirIdx < dirCount; dirIdx++)
            {
                var dirEntry = bunInst.file.BlockAndDirInfo.DirectoryInfos[dirIdx];
                if (dirEntry.Name.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) ||
                    dirEntry.Name.EndsWith(".resource", StringComparison.OrdinalIgnoreCase))
                    continue;

                AssetsFileInstance? assetsInst;
                try
                {
                    assetsInst = manager.LoadAssetsFileFromBundle(bunInst, dirIdx, loadDeps: false);
                }
                catch
                {
                    continue;
                }

                if (assetsInst == null) continue;

                if (File.Exists(classDataPath))
                {
                    try { manager.LoadClassDatabaseFromPackage(assetsInst.file.Metadata.UnityVersion); } catch { }
                }

                int resizedInEntry = 0;
                foreach (var texInfo in assetsInst.file.GetAssetsOfType(AssetClassID.Texture2D))
                {
                    var baseField = manager.GetBaseField(assetsInst, texInfo);
                    if (baseField == null) continue;

                    int width = baseField["m_Width"].AsInt;
                    int height = baseField["m_Height"].AsInt;

                    if (width <= maxDimension && height <= maxDimension)
                        continue;

                    var texFile = TextureFile.ReadTextureFile(baseField);
                    texFile.FillPictureData(assetsInst);
                    byte[]? rawBgra = texFile.DecodeTextureRaw(texFile.pictureData);
                    if (rawBgra == null || rawBgra.Length == 0)
                        continue;

                    double scale = Math.Min((double)maxDimension / width, (double)maxDimension / height);
                    int newW = Math.Max(4, ((int)Math.Round(width * scale) / 4) * 4);
                    int newH = Math.Max(4, ((int)Math.Round(height * scale) / 4) * 4);

                using var srcBitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
                Marshal.Copy(rawBgra, 0, srcBitmap.GetPixels(), rawBgra.Length);

                using var dstBitmap = srcBitmap.Resize(new SKImageInfo(newW, newH, SKColorType.Bgra8888, SKAlphaType.Unpremul), new SKSamplingOptions(SKCubicResampler.Mitchell));
                byte[] resizedBgra = new byte[newW * newH * 4];
                if (dstBitmap != null)
                    Marshal.Copy(dstBitmap.GetPixels(), resizedBgra, 0, resizedBgra.Length);

                    texFile.EncodeTextureRaw(resizedBgra, newW, newH, (int)TextureFormat.DXT5);
                    texFile.m_StreamData.offset = 0;
                    texFile.m_StreamData.size = 0;
                    texFile.m_StreamData.path = string.Empty;
                    texFile.WriteTo(baseField);

                    texInfo.SetNewData(baseField);
                    resizedInEntry++;
                }

                if (resizedInEntry > 0)
                {
                    byte[] newAssetsBytes;
                    using (var ms = new MemoryStream())
                    {
                        assetsInst.file.Write(new AssetsFileWriter(ms));
                        newAssetsBytes = ms.ToArray();
                    }

                    bunInst.file.BlockAndDirInfo.DirectoryInfos[dirIdx].SetNewData(newAssetsBytes);
                    resizedCount += resizedInEntry;
                }
            }

            if (resizedCount > 0)
            {
                using (var outFs = new FileStream(rebuiltTemp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    bunInst.file.Write(new AssetsFileWriter(outFs));
                }

                manager.UnloadAll();
                File.Move(rebuiltTemp, bundlePath, overwrite: true);
                telemetryLog?.Invoke($"   ↳ Slimmed {resizedCount} texture(s) in {Path.GetFileName(bundlePath)} to <={maxDimension}px.");
            }
            else
            {
                manager.UnloadAll();
            }
        }
        finally
        {
            try { if (File.Exists(unpackedTemp)) File.Delete(unpackedTemp); } catch { }
            try { if (File.Exists(rebuiltTemp)) File.Delete(rebuiltTemp); } catch { }
        }

        return resizedCount;
    }
}
