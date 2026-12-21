using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace PercivalMM.Core.Services
{
    public record SkseGuardReport(List<string> Logs, HashSet<int> OutdatedNexusModIds);

    public static class SksePluginGuardService
    {
        public static List<string> GuardIncompatibleSksePlugins(
            string gameInstallPath, bool autoAlignAndBypass)
            => GuardAndDiagnoseSksePlugins(gameInstallPath, autoAlignAndBypass).Logs;

        public static SkseGuardReport GuardAndDiagnoseSksePlugins(
            string gameInstallPath, bool autoAlignAndBypass)
        {
            var logs = new List<string>();
            var outdatedNexusIds = new HashSet<int>();

            EnsureSkseLauncherRouting(
                gameInstallPath, autoAlignAndBypass, logs);

            string? pluginsDir = ResolveCaseInsensitivePath(
                gameInstallPath, "Data", "SKSE", "Plugins");
            if (string.IsNullOrEmpty(pluginsDir) ||
                !Directory.Exists(pluginsDir))
                return new SkseGuardReport(logs, outdatedNexusIds);

            var rejectedByLastSkseLog = ReadRejectedDllsFromSkseLog(
                gameInstallPath, out string detectedGameVer);
            string exeVer = ReadSkyrimExeVersion(gameInstallPath);
            if (!string.IsNullOrEmpty(exeVer))
                detectedGameVer = exeVer;
            string blacklistFile = Path.Combine(
                ModContainerService.GetContainersRootDirectory(gameInstallPath),
                $".percival_skse_rejected_{exeVer}.txt");

            if (!autoAlignAndBypass && File.Exists(blacklistFile))
            {
                try { File.Delete(blacklistFile); } catch { }
            }

            if (autoAlignAndBypass && File.Exists(blacklistFile))
            {
                foreach (var savedDll in File.ReadAllLines(blacklistFile))
                {
                    if (!string.IsNullOrWhiteSpace(savedDll))
                        rejectedByLastSkseLog.Add(savedDll.Trim());
                }
            }

            if (autoAlignAndBypass && rejectedByLastSkseLog.Count > 0)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(blacklistFile)!);
                    File.WriteAllLines(blacklistFile, rejectedByLastSkseLog.OrderBy(x => x));
                }
                catch { }
            }
            uint currentGamePacked = !string.IsNullOrEmpty(detectedGameVer)
                ? PackRuntimeVersion(detectedGameVer) : 0;

            foreach (var dllFile in Directory.GetFiles(
                pluginsDir, "*.dll", SearchOption.TopDirectoryOnly))
            {
                string dllName = Path.GetFileName(dllFile);
                string realTarget = new FileInfo(dllFile).LinkTarget ?? dllFile;
                if (!File.Exists(realTarget)) continue;

                string origBackup = realTarget + ".orig";
                if (!autoAlignAndBypass && File.Exists(origBackup))
                {
                    try
                    {
                        File.Copy(origBackup, realTarget, overwrite: true);
                        File.Delete(origBackup);
                        logs.Add($"↩️ [SKSE Aligner] Restored '{dllName}'.");
                    }
                    catch { }
                }

                bool rejectedByLog = rejectedByLastSkseLog.Contains(dllName);
                string targetVerSummary = string.Empty;
                bool versionMismatch = currentGamePacked != 0 &&
                    TryInspectOrPatchPeSkseVersion(
                        realTarget, currentGamePacked,
                        applyPatch: false, out targetVerSummary);

                if (autoAlignAndBypass && versionMismatch && !rejectedByLog)
                {
                    if (TryInspectOrPatchPeSkseVersion(
                        realTarget, currentGamePacked,
                        applyPatch: true, out string patchedFrom))
                    {
                        logs.Add(
                            $"🧬 [SKSE Aligner] Aligned '{dllName}' " +
                            $"({patchedFrom} -> v{detectedGameVer}).");
                        continue;
                    }
                }

                if (rejectedByLog || versionMismatch)
                {
                    var (modName, nexusId, nexusUrl) = ResolveOwningModMetadata(gameInstallPath, realTarget);
                    if (nexusId.HasValue && nexusId.Value > 0)
                        outdatedNexusIds.Add(nexusId.Value);

                    string ownerSuffix = !string.IsNullOrEmpty(modName)
                        ? (!string.IsNullOrEmpty(nexusUrl)
                            ? $" — Mod: '{modName}' ({nexusUrl})"
                            : $" — Mod: '{modName}'")
                        : string.Empty;

                    string reason = rejectedByLog
                        ? (string.IsNullOrEmpty(detectedGameVer)
                            ? "rejected by SKSE loader (000003E6 / incompatible)"
                            : $"rejected by SKSE for v{detectedGameVer}")
                        : $"compiled for {targetVerSummary}, " +
                          $"active game is v{detectedGameVer}";

                    if (autoAlignAndBypass)
                    {
                        try
                        {
                            if (new FileInfo(dllFile).LinkTarget != null)
                                File.Delete(dllFile);
                            else
                                File.Move(
                                    dllFile,
                                    dllFile + ".percival_bypassed",
                                    overwrite: true);

                            logs.Add(
                                $"🛡️ [SKSE Guard] Auto-bypassed " +
                                $"'{dllName}' ({reason}){ownerSuffix}");
                        }
                        catch (Exception ex)
                        {
                            logs.Add(
                                $"⚠️ [SKSE Guard] Could not bypass " +
                                $"'{dllName}': {ex.Message}");
                        }
                    }
                    else
                    {
                        logs.Add(
                            $"⚠️ [SKSE Guard] Incompatible plugin " +
                            $"'{dllName}' ({reason}){ownerSuffix}");
                    }
                }
            }

            return new SkseGuardReport(logs, outdatedNexusIds);
        }

        private static (string? ModName, int? NexusId, string? NexusUrl) ResolveOwningModMetadata(
            string gameInstallPath, string realTargetPath)
        {
            try
            {
                string containersRoot = ModContainerService.GetContainersRootDirectory(gameInstallPath);
                string fullTarget = Path.GetFullPath(realTargetPath);
                string fullRoot = Path.GetFullPath(containersRoot) + Path.DirectorySeparatorChar;

                if (!fullTarget.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                    return (null, null, null);

                string rel = fullTarget.Substring(fullRoot.Length);
                string containerFolderName = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
                string containerDir = Path.Combine(containersRoot, containerFolderName);

                var manifest = ModContainerService.LoadManifest(containerDir);
                string displayName = !string.IsNullOrWhiteSpace(manifest?.DisplayName)
                    ? manifest.DisplayName
                    : containerFolderName;

                var (autoId, autoUrl) = ModContainerService.TryExtractNexusLink(displayName, "Skyrim Special Edition");
                int? modId = manifest?.NexusModId ?? autoId;
                string? url = !string.IsNullOrWhiteSpace(manifest?.ModPageUrl) ? manifest.ModPageUrl : autoUrl;

                return (displayName, modId, url);
            }
            catch
            {
                return (null, null, null);
            }
        }

        private static string ReadSkyrimExeVersion(string gameInstallPath)
        {
            string skyrimExe = Path.Combine(
                gameInstallPath, "SkyrimSE.exe");
            if (!File.Exists(skyrimExe)) return string.Empty;

            try
            {
                var ver = FileVersionInfo.GetVersionInfo(skyrimExe);
                if (ver.FileMajorPart > 0)
                    return $"{ver.FileMajorPart}." +
                           $"{ver.FileMinorPart}." +
                           $"{ver.FileBuildPart}";
            }
            catch { }

            return string.Empty;
        }

        private static void EnsureSkseLauncherRouting(
            string gameInstallPath,
            bool autoManageLauncher,
            List<string> logs)
        {
            string skyrimExe = Path.Combine(
                gameInstallPath, "SkyrimSE.exe");
            string skseLoader = Path.Combine(
                gameInstallPath, "skse64_loader.exe");
            string launcherPath = Path.Combine(
                gameInstallPath, "SkyrimSELauncher.exe");
            string launcherBackup = Path.Combine(
                gameInstallPath, "SkyrimSELauncher.exe.bak");

            if (!File.Exists(skyrimExe) || !File.Exists(skseLoader))
                return;

            string activeVer = ReadSkyrimExeVersion(gameInstallPath);
            if (!string.IsNullOrEmpty(activeVer))
            {
                var p = activeVer.Split('.');
                string expectedDll =
                    $"skse64_{p}_{p}_{p}.dll";
                if (!File.Exists(Path.Combine(
                    gameInstallPath, expectedDll)))
                {
                    var foundDll = Directory.GetFiles(
                            gameInstallPath,
                            "skse64_1_*.dll",
                            SearchOption.TopDirectoryOnly)
                        .Select(Path.GetFileName)
                        .FirstOrDefault() ?? "none";

                    logs.Add(
                        $"⚠️ [SKSE Mismatch] Skyrim is v{activeVer} " +
                        $"(needs '{expectedDll}'), found '{foundDll}'.");
                    if (autoManageLauncher &&
                        File.Exists(launcherBackup))
                    {
                        File.Copy(
                            launcherBackup, launcherPath, overwrite: true);
                        logs.Add(
                            "🛡️ [SKSE Guard] Restored vanilla " +
                            "launcher until SKSE64 is updated.");
                    }
                    return;
                }
            }

            try
            {
                long loaderSize = new FileInfo(skseLoader).Length;
                long launcherSize = File.Exists(launcherPath)
                    ? new FileInfo(launcherPath).Length : -1;

                if (launcherSize != loaderSize)
                {
                    if (File.Exists(launcherPath) &&
                        new FileInfo(launcherPath).LinkTarget == null)
                    {
                        File.Copy(
                            launcherPath, launcherBackup, overwrite: true);
                    }

                    File.Copy(skseLoader, launcherPath, overwrite: true);
                    logs.Add(
                        $"🔧 [SKSE Launcher Guard] Routed " +
                        $"SkyrimSELauncher.exe -> skse64_loader.exe " +
                        $"(v{activeVer}).");
                }
            }
            catch (Exception ex)
            {
                logs.Add(
                    $"⚠️ [SKSE Launcher Guard] Error: {ex.Message}");
            }
        }
        private static string? ResolveCaseInsensitivePath(
            string root, params string[] segments)
        {
            string current = root;
            foreach (var seg in segments)
            {
                if (!Directory.Exists(current)) return null;
                string exact = Path.Combine(current, seg);
                if (Directory.Exists(exact))
                {
                    current = exact;
                    continue;
                }
                var match = Directory.GetDirectories(current)
                    .FirstOrDefault(d => Path.GetFileName(d)
                        .Equals(seg, StringComparison.OrdinalIgnoreCase));
                if (match == null) return null;
                current = match;
            }
            return current;
        }

        private static HashSet<string> ReadRejectedDllsFromSkseLog(
            string gameInstallPath, out string runtimeVersion)
        {
            runtimeVersion = string.Empty;
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var dir = new DirectoryInfo(gameInstallPath);
            while (dir != null &&
                !dir.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase))
                dir = dir.Parent;

            if (dir == null) return set;

            string skseLogPath = Path.Combine(
                dir.FullName, "compatdata", "489830", "pfx", "drive_c",
                "users", "steamuser", "Documents", "My Games",
                "Skyrim Special Edition", "SKSE", "skse64.log");

            if (!File.Exists(skseLogPath)) return set;

            try
            {
                foreach (var line in File.ReadLines(skseLogPath))
                {
                    int runtimeIdx = line.IndexOf(
                        "runtime: initialize",
                        StringComparison.OrdinalIgnoreCase);
                    if (runtimeIdx >= 0)
                    {
                        var tokens = line.Split(
                            ' ', StringSplitOptions.RemoveEmptyEntries);
                        for (int t = 0; t < tokens.Length - 1; t++)
                        {
                            if (tokens[t].Length == 8 &&
                                uint.TryParse(
                                    tokens[t],
                                    System.Globalization.NumberStyles.HexNumber,
                                    null,
                                    out uint packed) &&
                                packed > 0x01000000)
                            {
                                runtimeVersion = UnpackRuntimeVersion(packed);
                            }
                        }
                    }

                        if (line.Contains("disabled, incompatible",
                            StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("disabled, fatal error",
                            StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("not compatible with runtime",
                            StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("couldn't load plugin",
                            StringComparison.OrdinalIgnoreCase))

                    {
                        var seps = new[] { ' ', '(', ')', ':', '\t' };
                        foreach (var token in line.Split(
                            seps, StringSplitOptions.RemoveEmptyEntries))
                        {
                            if (token.EndsWith(
                                ".dll", StringComparison.OrdinalIgnoreCase))
                                set.Add(Path.GetFileName(token));
                        }
                    }
                }
            }
            catch { }

            return set;
        }

        public static uint PackRuntimeVersion(string versionString)
        {
            var parts = versionString.Split(
                '.', StringSplitOptions.RemoveEmptyEntries);
            uint major = parts.Length > 0 &&
                uint.TryParse(parts.ElementAt(0), out var m) ? m : 0;
            uint minor = parts.Length > 1 &&
                uint.TryParse(parts.ElementAt(1), out var n) ? n : 0;
            uint build = parts.Length > 2 &&
                uint.TryParse(parts.ElementAt(2), out var b) ? b : 0;
            uint sub = parts.Length > 3 &&
                uint.TryParse(parts.ElementAt(3), out var s) ? s : 0;
            return ((major & 0xFF) << 24) |
                   ((minor & 0xFF) << 16) |
                   ((build & 0xFFF) << 4) |
                   (sub & 0xF);
        }

        public static string UnpackRuntimeVersion(uint packed)
        {
            uint major = (packed >> 24) & 0xFF;
            uint minor = (packed >> 16) & 0xFF;
            uint build = (packed >> 4) & 0xFFF;
            uint sub = packed & 0xF;
            return sub > 0
                ? $"{major}.{minor}.{build}.{sub}"
                : $"{major}.{minor}.{build}";
        }
        private static bool TryInspectOrPatchPeSkseVersion(
            string dllPath,
            uint currentGamePacked,
            bool applyPatch,
            out string targetVersionsSummary)
        {
            targetVersionsSummary = string.Empty;
            try
            {
                byte[] bytes = File.ReadAllBytes(dllPath);
                if (bytes.Length < 0x100 ||
                    bytes.ElementAt(0) != 'M' ||
                    bytes.ElementAt(1) != 'Z')
                    return false;

                int peOffset = BitConverter.ToInt32(bytes, 0x3C);
                if (peOffset <= 0 || peOffset + 0x90 >= bytes.Length)
                    return false;
                if (BitConverter.ToUInt16(bytes, peOffset + 0x18) != 0x20B)
                    return false;

                uint exportRva = BitConverter.ToUInt32(bytes, peOffset + 0x88);
                if (exportRva == 0) return false;

                ushort numSections = BitConverter.ToUInt16(
                    bytes, peOffset + 0x06);
                ushort optHeaderSize = BitConverter.ToUInt16(
                    bytes, peOffset + 0x14);
                int sectionTableOffset = peOffset + 0x18 + optHeaderSize;

                int RvaToFileOffset(uint rva)
                {
                    for (int i = 0; i < numSections; i++)
                    {
                        int secOff = sectionTableOffset + (i * 40);
                        if (secOff + 40 > bytes.Length) break;
                        uint virtualSize = BitConverter.ToUInt32(
                            bytes, secOff + 8);
                        uint virtualAddr = BitConverter.ToUInt32(
                            bytes, secOff + 12);
                        uint rawSize = BitConverter.ToUInt32(
                            bytes, secOff + 16);
                        uint rawPtr = BitConverter.ToUInt32(
                            bytes, secOff + 20);
                        uint span = Math.Max(virtualSize, rawSize);
                        if (rva >= virtualAddr && rva < virtualAddr + span)
                            return (int)(rawPtr + (rva - virtualAddr));
                    }
                    return -1;
                }

                int exportFileOff = RvaToFileOffset(exportRva);
                if (exportFileOff < 0 || exportFileOff + 40 > bytes.Length)
                    return false;

                uint numNames = BitConverter.ToUInt32(
                    bytes, exportFileOff + 24);
                uint addrFunctionsRva = BitConverter.ToUInt32(
                    bytes, exportFileOff + 28);
                uint addrNamesRva = BitConverter.ToUInt32(
                    bytes, exportFileOff + 32);
                uint addrOrdinalsRva = BitConverter.ToUInt32(
                    bytes, exportFileOff + 36);

                int namesOff = RvaToFileOffset(addrNamesRva);
                int ordinalsOff = RvaToFileOffset(addrOrdinalsRva);
                int funcsOff = RvaToFileOffset(addrFunctionsRva);
                if (namesOff < 0 || ordinalsOff < 0 || funcsOff < 0)
                    return false;

                bool hasVersionStruct = false;
                bool hasLegacyQueryOnly = false;

                for (uint i = 0; i < numNames; i++)
                {
                    uint nameRva = BitConverter.ToUInt32(
                        bytes, namesOff + (int)(i * 4));
                    int nameFileOff = RvaToFileOffset(nameRva);
                    if (nameFileOff < 0) continue;

                    int end = nameFileOff;
                    while (end < bytes.Length && bytes[end] != 0) end++;
                    string exportName = System.Text.Encoding.ASCII.GetString(
                        bytes, nameFileOff, end - nameFileOff);

                    if (exportName == "SKSEPlugin_Query")
                        hasLegacyQueryOnly = true;

                    if (exportName == "SKSEPlugin_Version")
                    {
                        hasVersionStruct = true;
                    {
                        ushort ordinal = BitConverter.ToUInt16(
                            bytes, ordinalsOff + (int)(i * 2));
                        uint dataRva = BitConverter.ToUInt32(
                            bytes, funcsOff + (ordinal * 4));
                        int dataFileOff = RvaToFileOffset(dataRva);
                        if (dataFileOff < 0 || dataFileOff + 848 > bytes.Length)
                            return false;

                        uint versionIndependence = BitConverter.ToUInt32(
                            bytes, dataFileOff + 776);
                        var compatList = new List<uint>();
                        for (int c = 0; c < 16; c++)
                        {
                            uint ver = BitConverter.ToUInt32(
                                bytes, dataFileOff + 780 + (c * 4));
                            if (ver == 0) break;
                            compatList.Add(ver);
                        }

                        if ((versionIndependence & 1) == 0 &&
                            compatList.Count > 0 &&
                            !compatList.Contains(currentGamePacked))
                        {
                            targetVersionsSummary = string.Join(
                                ", ",
                                compatList.Select(
                                    v => "v" + UnpackRuntimeVersion(v)));

                            if (applyPatch)
                            {
                                uint major = (compatList.ElementAt(0) >> 24) & 0xFF;
                                uint minor = (compatList.ElementAt(0) >> 16) & 0xFF;
                                if (major == 1 && minor >= 6)
                                {
                                    string backupPath = dllPath + ".orig";
                                    if (!File.Exists(backupPath))
                                        File.Copy(
                                            dllPath,
                                            backupPath,
                                            overwrite: false);

                                    int targetSlot = compatList.Count < 16
                                        ? compatList.Count : 0;
                                    byte[] packedBytes = BitConverter.GetBytes(
                                        currentGamePacked);
                                    Buffer.BlockCopy(
                                        packedBytes,
                                        0,
                                        bytes,
                                        dataFileOff + 780 + (targetSlot * 4),
                                        4);
                                    if (targetSlot + 1 < 16)
                                        Array.Clear(
                                            bytes,
                                            dataFileOff + 780 + ((targetSlot + 1) * 4),
                                            4);

                                    File.WriteAllBytes(dllPath, bytes);
                                    return true;
                                }
                                return false;
                            }

                            return true;
                        }
                    }
                    }
                }

                if (hasLegacyQueryOnly && !hasVersionStruct)
                {
                    targetVersionsSummary = "Legacy pre-AE SKSEPlugin_Query (1.5.97 / LE only)";
                    return true;
                }
            }
            catch { }

            return false;
        }

        public static bool TryDiagnoseIncompatibleDll(
            string dllPath,
            uint currentGamePacked,
            string activeRuntimeVersion,
            out string reason)
        {
            reason = string.Empty;
            if (TryInspectOrPatchPeSkseVersion(dllPath, currentGamePacked, applyPatch: false, out string summary))
            {
                reason = summary.StartsWith("Legacy", StringComparison.OrdinalIgnoreCase)
                    ? summary
                    : $"compiled for {summary}, active runtime is v{activeRuntimeVersion}";
                return true;
            }
            return false;
        }
    }
}

