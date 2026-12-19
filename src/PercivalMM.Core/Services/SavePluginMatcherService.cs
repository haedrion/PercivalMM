using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using K4os.Compression.LZ4;
using PercivalMM.Core.Models;

namespace PercivalMM.Core.Services;

public static class SavePluginMatcherService
{
    public sealed class SaveMatchResult
    {
        public string SaveFileName { get; init; } = string.Empty;
        public List<string> RequiredPlugins { get; init; } = new();
        public int EnabledModsCount { get; init; }
        public int AlreadyEnabledCount { get; init; }
        public List<string> MissingPlugins { get; init; } = new();
    }

    private static readonly HashSet<string> VanillaAndCreationClubPlugins = new(StringComparer.OrdinalIgnoreCase)
    {
        "Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm",
        "ccBGSSSE001-Fish.esm", "ccBGSSSE025-AdvDSGS.esm", "ccBGSSSE037-Curios.esl", "ccQDRSSE001-SurvivalMode.esl"
    };

    public static List<string> ExtractPluginsFromEss(string essFilePath)
    {
        if (!File.Exists(essFilePath))
            throw new FileNotFoundException("Save file not found.", essFilePath);

        byte[] data = File.ReadAllBytes(essFilePath);
        var plugins = new List<string>();

        try
        {
            using var ms = new MemoryStream(data);
            using var br = new BinaryReader(ms, Encoding.UTF8);

            // 1. Magic "TESV_SAVEGAME" (13 bytes)
            byte[] magic = br.ReadBytes(13);
            if (Encoding.ASCII.GetString(magic) != "TESV_SAVEGAME")
                return FallbackExtractPlugins(data);

            uint headerSize = br.ReadUInt32();
            long afterHeaderPos = ms.Position + headerSize;

            uint saveVersion = br.ReadUInt32(); // 12 = Skyrim SE / AE
            uint saveNumber = br.ReadUInt32();
            SkipWString(br); // playerName
            uint playerLevel = br.ReadUInt32();
            SkipWString(br); // playerLocation
            SkipWString(br); // gameDate
            SkipWString(br); // playerRaceEditorId
            br.ReadUInt16(); // playerSex
            br.ReadSingle(); // playerCurExp
            br.ReadSingle(); // playerLvlUpExp
            br.ReadUInt64(); // filetime
            uint shotWidth = br.ReadUInt32();
            uint shotHeight = br.ReadUInt32();

            // SSE / AE adds a 2-byte compressionType field right after shotHeight (0 = None, 1 = zlib, 2 = LZ4)
            ushort compressionType = 0;
            if (saveVersion >= 12 && ms.Position + 2 <= afterHeaderPos)
                compressionType = br.ReadUInt16();

            ms.Position = afterHeaderPos;

            // Skyrim SE / AE (saveVersion >= 12) stores 4 bytes per pixel (RGBA); Skyrim LE uses 3 bytes per pixel (RGB)
            int bytesPerPixel = saveVersion >= 12 ? 4 : 3;
            long screenshotBytes = (long)shotWidth * shotHeight * bytesPerPixel;
            if (ms.Position + screenshotBytes >= ms.Length)
                return FallbackExtractPlugins(data);

            ms.Position += screenshotBytes;

            byte[]? bodyBytes = null;
            if (compressionType == 0 && ms.Position + 6 < ms.Length)
            {
                bodyBytes = br.ReadBytes((int)(ms.Length - ms.Position));
            }
            else if (compressionType == 2 && ms.Position + 8 < ms.Length)
            {
                // Skyrim SE / AE LZ4 block: uint32 uncompressedLength, uint32 compressedLength, followed by raw LZ4 block
                int uncompressedLength = br.ReadInt32();
                int compressedLength = br.ReadInt32();
                if (uncompressedLength > 0 && compressedLength > 0 && ms.Position + compressedLength <= ms.Length)
                {
                    byte[] compressed = br.ReadBytes(compressedLength);
                    byte[] decompressed = new byte[uncompressedLength];
                    int decoded = LZ4Codec.Decode(compressed, 0, compressed.Length, decompressed, 0, decompressed.Length);
                    if (decoded > 0)
                        bodyBytes = decompressed;
                }
            }

            if (bodyBytes != null && bodyBytes.Length > 6)
            {
                using var bodyMs = new MemoryStream(bodyBytes);
                using var bodyBr = new BinaryReader(bodyMs, Encoding.UTF8);

                byte formVersion = bodyBr.ReadByte();
                uint pluginInfoSize = bodyBr.ReadUInt32();
                long endOfPluginInfo = bodyMs.Position + pluginInfoSize;

                if (endOfPluginInfo <= bodyMs.Length)
                {
                    byte pluginCount = bodyBr.ReadByte();
                    for (int i = 0; i < pluginCount && bodyMs.Position < endOfPluginInfo; i++)
                    {
                        string name = ReadWString(bodyBr);
                        if (!string.IsNullOrWhiteSpace(name))
                            plugins.Add(name);
                    }

                    if (formVersion >= 78 && bodyMs.Position + 2 <= endOfPluginInfo)
                    {
                        ushort lightCount = bodyBr.ReadUInt16();
                        for (int i = 0; i < lightCount && bodyMs.Position < endOfPluginInfo; i++)
                        {
                            string name = ReadWString(bodyBr);
                            if (!string.IsNullOrWhiteSpace(name))
                                plugins.Add(name);
                        }
                    }

                    if (plugins.Count > 0)
                        return plugins.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                }

                // Fallback scan against the decompressed save body if header layout differs
                var decompressedMatches = FallbackExtractPlugins(bodyBytes);
                if (decompressedMatches.Count > 0)
                    return decompressedMatches;
            }
        }
        catch
        {
            // Fall through to binary string scanner for LZ4/zlib compressed saves
        }

        return FallbackExtractPlugins(data);
    }

    public static SaveMatchResult MatchAndEnableModsForSave(
        string essFilePath,
        string gameInstallPath,
        IList<InstalledModItem> coreMods)
    {
        var allSavePlugins = ExtractPluginsFromEss(essFilePath);
        var modPlugins = allSavePlugins
            .Where(p => !VanillaAndCreationClubPlugins.Contains(p) &&
                        !p.StartsWith("cc", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Map plugin filename -> matching staged container(s)
        var pluginToMods = new Dictionary<string, List<InstalledModItem>>(StringComparer.OrdinalIgnoreCase);

        foreach (var mod in coreMods)
        {
            if (mod.IsSeparator || string.IsNullOrEmpty(mod.StagingPath) || !Directory.Exists(mod.StagingPath))
                continue;

            foreach (var file in Directory.EnumerateFiles(mod.StagingPath, "*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(file);
                if (!ext.Equals(".esp", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".esm", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".esl", StringComparison.OrdinalIgnoreCase))
                    continue;

                string pluginFile = Path.GetFileName(file);
                if (!pluginToMods.TryGetValue(pluginFile, out var list))
                {
                    list = new List<InstalledModItem>();
                    pluginToMods[pluginFile] = list;
                }
                if (!list.Contains(mod))
                    list.Add(mod);
            }
        }

        int enabledNow = 0;
        int alreadyEnabled = 0;
        var missingPlugins = new List<string>();
        var touchedMods = new HashSet<InstalledModItem>();

        foreach (var plugin in modPlugins)
        {
            if (!pluginToMods.TryGetValue(plugin, out var matchingMods) || matchingMods.Count == 0)
            {
                missingPlugins.Add(plugin);
                continue;
            }

            // Prefer the highest-priority (lowest Priority number) container if multiple exist
            var targetMod = matchingMods.OrderBy(m => m.Priority).First();
            if (!touchedMods.Add(targetMod))
                continue;

            if (targetMod.IsEnabled)
            {
                alreadyEnabled++;
            }
            else
            {
                targetMod.IsEnabled = true;
                enabledNow++;

                if (!string.IsNullOrEmpty(targetMod.StagingPath))
                {
                    var manifest = ModContainerService.LoadManifest(targetMod.StagingPath);
                    if (manifest != null)
                    {
                        manifest.IsEnabled = true;
                        ModContainerService.SaveManifest(targetMod.StagingPath, manifest);
                    }
                }
            }
        }

        return new SaveMatchResult
        {
            SaveFileName = Path.GetFileName(essFilePath),
            RequiredPlugins = modPlugins,
            EnabledModsCount = enabledNow,
            AlreadyEnabledCount = alreadyEnabled,
            MissingPlugins = missingPlugins
        };
    }

    private static string ReadWString(BinaryReader br)
    {
        ushort len = br.ReadUInt16();
        if (len == 0) return string.Empty;
        byte[] bytes = br.ReadBytes(len);
        return Encoding.UTF8.GetString(bytes);
    }

    private static void SkipWString(BinaryReader br)
    {
        ushort len = br.ReadUInt16();
        if (len > 0) br.BaseStream.Position += len;
    }

    private static List<string> FallbackExtractPlugins(byte[] data)
    {
        // Scans ASCII/UTF-8 runs for valid *.esm / *.esp / *.esl plugin names in compressed saves
        string ascii = Encoding.Latin1.GetString(data);
        var matches = Regex.Matches(ascii, @"[A-Za-z0-9 _\-\.\(\)\[\]\+&']{1,90}\.(?:esm|esp|esl)", RegexOptions.IgnoreCase);

        return matches
            .Select(m => m.Value.Trim())
            .Where(s => s.Length >= 5 && !s.Contains('\0'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
