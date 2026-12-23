using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PercivalMM.Core.Models;

namespace PercivalMM.Core.Services
{
    public sealed record RigLoadEstimate(
        int OverallPercent,
        string TierLabel,
        string PrimaryColorHex,
        string BadgeBackgroundHex,
        string SubtitleText,
        int VramPercent,
        int DrawCallPercent,
        int PluginSlotPercent,
        string DetailedTooltip);

    public static class SystemLoadEstimatorService
    {
        private sealed record ModFootprint(
            long TextureAndMeshBytes,
            int HighResTextureFiles,
            int MeshFiles,
            int RegularPlugins,
            int LightPlugins,
            bool HasEnbOrReshade,
            bool IsHeavyDrawCallMod);

        private static readonly ConcurrentDictionary<string, ModFootprint> _footprintCache =
            new(StringComparer.OrdinalIgnoreCase);

        public static void InvalidateCache() => _footprintCache.Clear();

        public static RigLoadEstimate ComputeRigLoad(
            IEnumerable<InstalledModItem> coreMods,
            IEnumerable<InstalledModItem> assetMods,
            string steamAppId)
        {
            double totalRamGb = 16.0;
            double vramGb = 8.0;
            int cpuCores = Math.Max(4, Environment.ProcessorCount);

            if (OperatingSystem.IsLinux())
            {
                try
                {
                    var hw = LinuxHardwareProfileService.DetectHardwareProfile();
                    if (hw.TotalRamGb > 0) totalRamGb = hw.TotalRamGb;
                    double detectedVram = LinuxHardwareProfileService.ReadPrimaryGpuVramGb();
                    if (detectedVram > 0) vramGb = detectedVram;
                }
                catch { }
            }

            var allCore = coreMods.Where(m => !m.IsSeparator).ToList();
            var allRoot = assetMods.Where(m => !m.IsSeparator).ToList();

            long totalTexMeshBytes = 0;
            int total4kFiles = 0;
            int totalMeshes = 0;
            int regularSlots = 0;
            int lightSlots = 0;
            int heavyDrawMods = 0;
            bool hasEnb = false;

            foreach (var mod in allCore.Concat(allRoot))
            {
                var fp = GetOrScanFootprint(mod);
                ApplyPerModPipRating(mod, fp, vramGb, totalRamGb, cpuCores, steamAppId);

                if (!mod.IsEnabled) continue;

                totalTexMeshBytes += fp.TextureAndMeshBytes;
                total4kFiles += fp.HighResTextureFiles;
                totalMeshes += fp.MeshFiles;
                regularSlots += fp.RegularPlugins;
                lightSlots += fp.LightPlugins;
                if (fp.IsHeavyDrawCallMod) heavyDrawMods++;
                if (fp.HasEnbOrReshade) hasEnb = true;
            }

            var activeCore = allCore.Where(m => m.IsEnabled).ToList();
            var activeRoot = allRoot.Where(m => m.IsEnabled).ToList();

            int totalInstalled = coreMods.Count(m => !m.IsSeparator) + assetMods.Count(m => !m.IsSeparator);
            int totalActive = activeCore.Count + activeRoot.Count;

            double baseVramGb = steamAppId == "489830" ? 2.2 : 1.8;
            double assetWorkingSetGb = (totalTexMeshBytes / (1024.0 * 1024.0 * 1024.0)) * 0.085;
            double enbVramOverheadGb = hasEnb ? 2.4 : 0.0;
            double estimatedVramGb = baseVramGb + assetWorkingSetGb + enbVramOverheadGb;

            int vramPct = (int)Math.Clamp(Math.Round((estimatedVramGb / Math.Max(4.0, vramGb)) * 100.0), 4, 100);

            double cpuCapacityScore = Math.Max(6.0, cpuCores) * 18.0 + Math.Min(totalRamGb, 64.0) * 1.5;
            double drawDemandScore =
                (activeCore.Count * 0.28) +
                (heavyDrawMods * 4.2) +
                (totalMeshes / 450.0) +
                (hasEnb ? 28.0 : 0.0);

            int drawPct = (int)Math.Clamp(Math.Round((drawDemandScore / cpuCapacityScore) * 100.0), 4, 100);

            int slotPct = steamAppId == "489830"
                ? (int)Math.Clamp(Math.Round((regularSlots / 254.0) * 100.0), 2, 100)
                : (int)Math.Clamp(Math.Round((totalActive / 450.0) * 100.0), 2, 100);

            int weightedAvg = (int)Math.Round(vramPct * 0.45 + drawPct * 0.35 + slotPct * 0.20);
            int peakSubsystem = Math.Max(vramPct, Math.Max(drawPct, slotPct));
            int overallPct = Math.Clamp(Math.Max(weightedAvg, (int)(peakSubsystem * 0.88)), 4, 100);

            string tierLabel;
            string primaryColor;
            string badgeBg;
            string advice;

            if (overallPct <= 65)
            {
                tierLabel = "SMOOTH";
                primaryColor = "#4ADE80";
                badgeBg = "#12261C";
                advice = "Your rig has healthy headroom for this active load order.";
            }
            else if (overallPct <= 85)
            {
                tierLabel = "HEAVY";
                primaryColor = "#FBBF24";
                badgeBg = "#261E12";
                advice = "Approaching your GPU VRAM or city draw-call ceiling — expect minor FPS dips in dense hubs.";
            }
            else
            {
                tierLabel = "OVERLOAD";
                primaryColor = "#EF4444";
                badgeBg = "#2A1215";
                advice = "High stutter or CTD risk for your hardware! Consider 2K textures instead of 4K, or trim heavy city/ENB mods.";
            }

            string subtitle = steamAppId == "489830"
                ? $"{totalActive}/{totalInstalled} Mods • ~{estimatedVramGb:F1}/{vramGb:F0} GB • {regularSlots}/254 ESP"
                : $"{totalActive}/{totalInstalled} Mods Active • ~{estimatedVramGb:F1}/{vramGb:F0} GB VRAM";

            string tooltip =
                $"⚔️ GRAIL RIG LOAD: {overallPct}% ({tierLabel})\n" +
                $"Hardware: {vramGb:F0} GB VRAM • {totalRamGb:F0} GB RAM • {cpuCores} Threads\n" +
                $"• GPU VRAM Pressure: {vramPct}% (~{estimatedVramGb:F1} GB est.{(hasEnb ? ", ENB active" : "")})\n" +
                $"• CPU / Draw-Calls: {drawPct}% ({heavyDrawMods} heavy overhaul(s), {total4kFiles} large 4K+ textures)\n" +
                $"• Engine Plugin Cap: {slotPct}% ({regularSlots}/254 ESM+ESP, {lightSlots} ESL)\n" +
                $"Tip: {advice}";

            return new RigLoadEstimate(
                overallPct,
                tierLabel,
                primaryColor,
                badgeBg,
                subtitle,
                vramPct,
                drawPct,
                slotPct,
                tooltip);
        }

        private static ModFootprint GetOrScanFootprint(InstalledModItem mod)
        {
            string? path = !string.IsNullOrEmpty(mod.StagingPath) ? mod.StagingPath : mod.FolderPath;
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
            {
                return new ModFootprint(0, 0, 0, 0, 0, mod.Tier == ModTier.Assets, false);
            }

            return _footprintCache.GetOrAdd(path, dir =>
            {
                long texMeshBytes = 0;
                int highResTex = 0;
                int meshes = 0;
                int regPlugins = 0;
                int eslPlugins = 0;

                string name = mod.Name;
                bool hasEnb = mod.Tier == ModTier.Assets &&
                              (name.Contains("ENB", StringComparison.OrdinalIgnoreCase) ||
                               name.Contains("Pi-CHO", StringComparison.OrdinalIgnoreCase) ||
                               name.Contains("eisVogel", StringComparison.OrdinalIgnoreCase) ||
                               name.Contains("ReShade", StringComparison.OrdinalIgnoreCase));

                bool isPatchOnly = name.Contains("Patch", StringComparison.OrdinalIgnoreCase);
                bool heavyDraw = !isPatchOnly && (
                    name.Contains("JK's", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Northern Roads", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("DynDOLOD", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("HDT-SMP", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Faster HDT", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Lux", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Skyrim 202X", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Parallax", StringComparison.OrdinalIgnoreCase));

                try
                {
                    foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    {
                        string ext = Path.GetExtension(file);
                        if (ext.Equals(".dds", StringComparison.OrdinalIgnoreCase) ||
                            ext.Equals(".png", StringComparison.OrdinalIgnoreCase))
                        {
                            long len = new FileInfo(file).Length;
                            texMeshBytes += len;
                            if (ext.Equals(".dds", StringComparison.OrdinalIgnoreCase) && len >= 10 * 1024 * 1024)
                                highResTex++;
                        }
                        else if (ext.Equals(".bsa", StringComparison.OrdinalIgnoreCase))
                        {
                            long len = new FileInfo(file).Length;
                            texMeshBytes += (long)(len * 0.35);
                        }
                        else if (ext.Equals(".nif", StringComparison.OrdinalIgnoreCase))
                        {
                            texMeshBytes += new FileInfo(file).Length;
                            meshes++;
                        }
                        else if (ext.Equals(".esl", StringComparison.OrdinalIgnoreCase))
                        {
                            eslPlugins++;
                        }
                        else if (ext.Equals(".esm", StringComparison.OrdinalIgnoreCase) ||
                                 ext.Equals(".esp", StringComparison.OrdinalIgnoreCase))
                        {
                            if (IsEslFlaggedPlugin(file))
                                eslPlugins++;
                            else
                                regPlugins++;
                        }
                    }
                }
                catch { }

                return new ModFootprint(texMeshBytes, highResTex, meshes, regPlugins, eslPlugins, hasEnb, heavyDraw);
            });
        }

        private static bool IsEslFlaggedPlugin(string pluginPath)
        {
            try
            {
                using var fs = new FileStream(pluginPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                Span<byte> header = stackalloc byte[12];
                if (fs.Read(header) < 12) return false;
                if (header[0] != 'T' || header[1] != 'E' || header[2] != 'S' || header[3] != '4') return false;
                uint flags = BitConverter.ToUInt32(header.Slice(8, 4));
                return (flags & 0x00000200) != 0;
            }
            catch
            {
                return false;
            }
        }

        private static void ApplyPerModPipRating(
            InstalledModItem mod,
            ModFootprint fp,
            double vramGb,
            double totalRamGb,
            int cpuCores,
            string steamAppId)
        {
            double sizeMb = fp.TextureAndMeshBytes / (1024.0 * 1024.0);
            bool isCoreFix = mod.Name.Contains("Unofficial Skyrim", StringComparison.OrdinalIgnoreCase);

            // Exact marginal % impact on the top Rig Load HUD bar
            double modVramGb = isCoreFix ? 0.05 : ((fp.TextureAndMeshBytes / (1024.0 * 1024.0 * 1024.0)) * 0.085) + (fp.HasEnbOrReshade ? 2.4 : 0.0);
            double vramDeltaPct = (modVramGb / Math.Max(4.0, vramGb)) * 100.0;

            double cpuCapacityScore = Math.Max(6.0, cpuCores) * 18.0 + Math.Min(totalRamGb, 64.0) * 1.5;
            double modDrawScore = 0.28 + (fp.IsHeavyDrawCallMod ? 4.2 : 0.0) + (fp.MeshFiles / 450.0) + (fp.HasEnbOrReshade ? 28.0 : 0.0);
            double drawDeltaPct = (modDrawScore / cpuCapacityScore) * 100.0;

            double slotDeltaPct = steamAppId == "489830"
                ? (fp.RegularPlugins / 254.0) * 100.0
                : (1.0 / 450.0) * 100.0;

            double headerImpactPct = Math.Round((vramDeltaPct * 0.45) + (drawDeltaPct * 0.35) + (slotDeltaPct * 0.20), 2);

            int blocks;
            string colorHex;
            string label;

            if (headerImpactPct < 0.45)
            {
                blocks = headerImpactPct < 0.15 ? 1 : 2;
                colorHex = "#4ADE80"; // Green
                label = "LIGHT";
            }
            else if (headerImpactPct < 1.35)
            {
                blocks = headerImpactPct < 0.85 ? 2 : 3;
                colorHex = "#FBBF24"; // Yellow
                label = "HEAVY";
            }
            else
            {
                blocks = headerImpactPct < 2.40 ? 2 : 3;
                colorHex = "#EF4444"; // Red
                label = "EXTREME";
            }

            mod.RigImpactBlocks = blocks;
            mod.RigImpactColorHex = colorHex;
            mod.RigImpactTooltip =
                $"⚖️ Mod Rig Impact: {label} (+{headerImpactPct:F2}% Rig Load)\n" +
                $"Assets: {sizeMb:F0} MB • 4K+ Textures: {fp.HighResTextureFiles} • Meshes: {fp.MeshFiles}\n" +
                $"Plugins: {fp.RegularPlugins} ESP/ESM, {fp.LightPlugins} ESL" +
                (fp.IsHeavyDrawCallMod ? "\nNote: High city/physics draw-call footprint" : "") +
                (fp.HasEnbOrReshade ? "\nNote: Full-screen shader/ENB GPU overhead" : "");
        }
    }
}

