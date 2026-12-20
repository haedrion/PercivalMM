using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using PercivalMM.Core.Models;

namespace PercivalMM.Core.Services
{
    public static class ProtonEnbService
    {
        private const string DllOverridesHeader = "[Software\\\\Wine\\\\DllOverrides]";

        public static string? ResolveProtonPrefixPath(string gameInstallPath, string steamAppId)
        {
            if (string.IsNullOrWhiteSpace(gameInstallPath) || string.IsNullOrWhiteSpace(steamAppId))
                return null;

            var commonDir = Directory.GetParent(gameInstallPath);
            var steamAppsDir = commonDir?.Parent;
            if (steamAppsDir == null) return null;

            string pfxPath = Path.Combine(steamAppsDir.FullName, "compatdata", steamAppId, "pfx");
            return Directory.Exists(pfxPath) ? pfxPath : null;
        }

        public static void SyncDllOverridesForGame(
            string gameInstallPath,
            string steamAppId,
            bool enableD3d11,
            bool enableDxgi)
        {
            string? pfxPath = ResolveProtonPrefixPath(gameInstallPath, steamAppId);
            if (pfxPath == null) return;

            string userRegPath = Path.Combine(pfxPath, "user.reg");
            if (!File.Exists(userRegPath)) return;

            string backupPath = userRegPath + ".percival.bak";
            if (!File.Exists(backupPath))
                File.Copy(userRegPath, backupPath, overwrite: false);

            var lines = File.ReadAllLines(userRegPath, Encoding.UTF8).ToList();
            UpdateRegistrySection(lines, enableD3d11, enableDxgi);
            File.WriteAllLines(userRegPath, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        private static void UpdateRegistrySection(List<string> lines, bool enableD3d11, bool enableDxgi)
        {
            int sectionStart = lines.FindIndex(l => l.StartsWith(DllOverridesHeader, StringComparison.OrdinalIgnoreCase));

            if (sectionStart == -1)
            {
                if (!enableD3d11 && !enableDxgi) return;

                lines.Add(string.Empty);
                lines.Add($"{DllOverridesHeader} {DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
                lines.Add("#time=1d9000000000000");
                if (enableD3d11)
                {
                    lines.Add("\"d3d11\"=\"native,builtin\"");
                    lines.Add("\"d3dcompiler_46e\"=\"native,builtin\"");
                }
                if (enableDxgi) lines.Add("\"dxgi\"=\"native,builtin\"");
                return;
            }

            int sectionEnd = sectionStart + 1;
            while (sectionEnd < lines.Count && !lines[sectionEnd].StartsWith("[", StringComparison.Ordinal))
            {
                sectionEnd++;
            }

            for (int i = sectionEnd - 1; i > sectionStart; i--)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.StartsWith("\"d3d11\"=", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("\"d3dcompiler_46e\"=", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("\"dxgi\"=", StringComparison.OrdinalIgnoreCase))
                {
                    lines.RemoveAt(i);
                    sectionEnd--;
                }
            }

            int insertIndex = sectionStart + 1;
            if (insertIndex < sectionEnd && lines[insertIndex].StartsWith("#time=", StringComparison.OrdinalIgnoreCase))
            {
                insertIndex++;
            }

            if (enableDxgi)
                lines.Insert(insertIndex, "\"dxgi\"=\"native,builtin\"");

            if (enableD3d11)
            {
                lines.Insert(insertIndex, "\"d3dcompiler_46e\"=\"native,builtin\"");
                lines.Insert(insertIndex, "\"d3d11\"=\"native,builtin\"");
            }
        }

        public static async Task<(bool Success, string Message)> ImportRootEnbOrReshadeArchiveAsync(
            string archivePath,
            string gameInstallPath,
            string gameName)
        {
            if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
                return (false, "⚠️ [Root ENB/ReShade] Archive file not found.");

            if (string.IsNullOrWhiteSpace(gameInstallPath) || !Directory.Exists(gameInstallPath))
                return (false, "⚠️ [Root ENB/ReShade] Target game directory not verified.");

            string archiveName = Path.GetFileNameWithoutExtension(archivePath);
            string tempExtractDir = Path.Combine(Path.GetTempPath(), "PercivalRootImport_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempExtractDir);

            try
            {
                await ExtractArchiveToTempAsync(archivePath, tempExtractDir);

                string sourceRoot = ResolveRootPayloadDirectory(tempExtractDir);
                bool isEnbCoreBinary = File.Exists(Path.Combine(sourceRoot, "d3d11.dll")) &&
                                       File.Exists(Path.Combine(sourceRoot, "d3dcompiler_46e.dll")) &&
                                       !Directory.Exists(Path.Combine(sourceRoot, "enbseries"));

                string displayName = isEnbCoreBinary
                    ? $"[ENB Core] {archiveName}"
                    : $"[Root] {archiveName}";

                string safeFolderName = string.Concat(displayName.Split(Path.GetInvalidFileNameChars())).Trim();
                string containerDir = ModContainerService.GetContainerDirectory(gameInstallPath, safeFolderName);

                if (Directory.Exists(containerDir))
                    Directory.Delete(containerDir, true);
                Directory.CreateDirectory(containerDir);

                CopyDirectoryRecursive(sourceRoot, containerDir, isEnbCoreBinary);

                var (modId, modUrl) = ModContainerService.TryExtractNexusLink(archiveName, gameName);
                ModContainerService.SaveManifest(containerDir, new ModContainerManifest
                {
                    DisplayName = displayName,
                    GameName = gameName,
                    Tier = ModTier.Assets,
                    ItemKind = ModItemKind.StandardMod,
                    IsEnabled = true,
                    Priority = isEnbCoreBinary ? 1 : 10,
                    NexusModId = modId,
                    ModPageUrl = modUrl,
                    InstalledVersion = ModContainerService.TryExtractModVersion(archiveName),
                    InstalledAtUtc = DateTime.UtcNow
                });

                File.WriteAllText(Path.Combine(containerDir, ".percival_tier"), nameof(ModTier.Assets));

                return (true, $"✨ [Root ENB/ReShade] Staged '{displayName}' -> [Root] Manager.");
            }
            catch (Exception ex)
            {
                return (false, $"❌ [Root ENB/ReShade Error] {ex.Message}");
            }
            finally
            {
                try { if (Directory.Exists(tempExtractDir)) Directory.Delete(tempExtractDir, true); } catch { }
            }
        }

        private static async Task ExtractArchiveToTempAsync(string archivePath, string destDir)
        {
            if (archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                await Task.Run(() => ZipFile.ExtractToDirectory(archivePath, destDir, overwriteFiles: true));
                return;
            }

            string? sevenZip = FindSevenZipExecutable();
            if (sevenZip == null)
                throw new InvalidOperationException("7z / 7zz CLI not found to extract .7z / .rar ENB archives.");

            var psi = new ProcessStartInfo
            {
                FileName = sevenZip,
                Arguments = $"x \"{archivePath}\" -o\"{destDir}\" -y",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start 7z extractor.");
            await proc.WaitForExitAsync();
            if (proc.ExitCode != 0)
            {
                string err = await proc.StandardError.ReadToEndAsync();
                throw new InvalidOperationException($"7z extraction failed ({proc.ExitCode}): {err}");
            }
        }

        private static string? FindSevenZipExecutable()
        {
            string[] candidates = { "/usr/bin/7z", "/usr/bin/7zz", "/usr/local/bin/7z", "/usr/local/bin/7zz", "7z", "7zz" };
            foreach (var c in candidates)
            {
                if (Path.IsPathRooted(c) && File.Exists(c)) return c;
            }
            return "7z";
        }

        private static string ResolveRootPayloadDirectory(string extractRoot)
        {
            // 1. Official ENB zip (enbseries_skyrimse_v0503.zip) puts binaries inside WrapperVersion/
            var wrapperDir = Directory.GetDirectories(extractRoot, "WrapperVersion", SearchOption.AllDirectories)
                .FirstOrDefault();
            if (wrapperDir != null)
                return wrapperDir;

            // 2. Look for the directory containing enbseries/, enblocal.ini, enbseries.ini, reshade-shaders/, or d3d11.dll
            string[] rootMarkers = { "enbseries", "enblocal.ini", "enbseries.ini", "reshade-shaders", "d3d11.dll", "dxgi.dll" };
            var allDirs = new[] { extractRoot }.Concat(Directory.GetDirectories(extractRoot, "*", SearchOption.AllDirectories));

            var bestMatch = allDirs
                .Select(d => new
                {
                    Dir = d,
                    Score = rootMarkers.Count(m =>
                        File.Exists(Path.Combine(d, m)) || Directory.Exists(Path.Combine(d, m)))
                })
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Dir.Length)
                .FirstOrDefault();

            if (bestMatch != null)
                return bestMatch.Dir;

            // 3. Single-folder wrapper unwrap
            string current = extractRoot;
            while (true)
            {
                var subDirs = Directory.GetDirectories(current);
                var files = Directory.GetFiles(current);
                if (files.Length == 0 && subDirs.Length == 1)
                    current = subDirs[0];
                else
                    break;
            }
            return current;
        }

        private static void CopyDirectoryRecursive(string sourceDir, string targetDir, bool onlyCoreBinaries)
        {
            Directory.CreateDirectory(targetDir);

            foreach (var file in Directory.GetFiles(sourceDir))
            {
                string name = Path.GetFileName(file);
                if (onlyCoreBinaries &&
                    !name.Equals("d3d11.dll", StringComparison.OrdinalIgnoreCase) &&
                    !name.Equals("d3dcompiler_46e.dll", StringComparison.OrdinalIgnoreCase) &&
                    !name.Equals("enblocal.ini", StringComparison.OrdinalIgnoreCase) &&
                    !name.Equals("enbseries.ini", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                File.Copy(file, Path.Combine(targetDir, name), overwrite: true);
            }

            if (onlyCoreBinaries) return;

            foreach (var subDir in Directory.GetDirectories(sourceDir))
            {
                string name = Path.GetFileName(subDir);
                if (name.Equals("InjectorVersion", StringComparison.OrdinalIgnoreCase)) continue;
                CopyDirectoryRecursive(subDir, Path.Combine(targetDir, name), false);
            }
        }
    }
}
