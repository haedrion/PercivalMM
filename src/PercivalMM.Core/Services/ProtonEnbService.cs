using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace PercivalMM.Core.Services
{
    public static class ProtonEnbService
    {
        private const string DllOverridesHeader = "[Software\\\\Wine\\\\DllOverrides]";

        public static string? ResolveProtonPrefixPath(string gameInstallPath, string steamAppId)
        {
            if (string.IsNullOrWhiteSpace(gameInstallPath) || string.IsNullOrWhiteSpace(steamAppId))
                return null;

            // .../steamapps/common/<GameFolder> -> .../steamapps/compatdata/<AppId>/pfx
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
                if (enableD3d11) lines.Add("\"d3d11\"=\"native,builtin\"");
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
                lines.Insert(insertIndex, "\"d3d11\"=\"native,builtin\"");
        }
    }
}
