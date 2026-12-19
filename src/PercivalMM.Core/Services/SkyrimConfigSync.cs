using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PercivalMM.Core.Models;

namespace PercivalMM.Core.Services
{
    public static class SkyrimConfigSync
    {
        private const string SkyrimAppId = "489830";

        private static readonly string[] OfficialBaseMasters =
        {
            "Skyrim.esm",
            "Update.esm",
            "Dawnguard.esm",
            "HearthFires.esm",
            "Dragonborn.esm"
        };

        public static string SyncLoadOrder(string gameInstallPath, IEnumerable<InstalledModItem> allItems)
        {
            if (string.IsNullOrWhiteSpace(gameInstallPath) || !Directory.Exists(gameInstallPath))
                return "Skipped Skyrim SE sync: game install path not found.";

            string? appDataDir = ResolveSkyrimAppDataDirectory(gameInstallPath);
            if (string.IsNullOrEmpty(appDataDir))
                return "⚠️ Proton prefix for Skyrim SE (489830) not found yet. Launch the game once via Steam to initialize compatdata/489830.";

            Directory.CreateDirectory(appDataDir);

            // 1. Collect all plugins provided by staged containers in ascending Priority order
            var orderedContainers = allItems
                .Where(m => !m.IsSeparator && !string.IsNullOrEmpty(m.StagingPath) && Directory.Exists(m.StagingPath))
                .OrderBy(m => m.Priority)
                .ToList();

            var pluginState = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var orderedModPlugins = new List<string>();

            foreach (var container in orderedContainers)
            {
                string dataDir = Path.Combine(container.StagingPath!, "Data");
                if (!Directory.Exists(dataDir)) continue;

                var pluginsInContainer = Directory.GetFiles(dataDir, "*.*", SearchOption.TopDirectoryOnly)
                    .Select(Path.GetFileName)
                    .Where(f => !string.IsNullOrEmpty(f) && IsPluginFile(f!))
                    .OrderBy(f => GetPluginExtensionWeight(f!))
                    .ThenBy(f => f, StringComparer.OrdinalIgnoreCase);

                foreach (var plugin in pluginsInContainer)
                {
                    if (!pluginState.ContainsKey(plugin!))
                    {
                        orderedModPlugins.Add(plugin!);
                    }
                    // Later container in priority order overrides enabled state if duplicate plugin exists
                    pluginState[plugin!] = container.IsEnabled;
                }
            }

            // 2. Also include any loose plugins sitting directly in Data/ (vanilla, Creation Club, or manual)
            string liveDataDir = Path.Combine(gameInstallPath, "Data");
            var loosePlugins = new List<string>();
            if (Directory.Exists(liveDataDir))
            {
                foreach (var file in Directory.GetFiles(liveDataDir, "*.*", SearchOption.TopDirectoryOnly))
                {
                    string name = Path.GetFileName(file);
                    if (!IsPluginFile(name)) continue;
                    if (OfficialBaseMasters.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                    if (pluginState.ContainsKey(name)) continue;

                    loosePlugins.Add(name);
                    pluginState[name] = true;
                }
            }

            // 3. Build canonical load order: Base Masters -> Creation Club (cc*) -> Loose -> Ordered Mod Plugins
            var finalLoadOrder = new List<string>();

            if (Directory.Exists(liveDataDir))
            {
                foreach (var master in OfficialBaseMasters)
                {
                    string match = Directory.GetFiles(liveDataDir, master, SearchOption.TopDirectoryOnly)
                        .Select(Path.GetFileName)
                        .FirstOrDefault() ?? string.Empty;
                    if (!string.IsNullOrEmpty(match))
                        finalLoadOrder.Add(match);
                }
            }

            var ccPlugins = loosePlugins
                .Where(p => p.StartsWith("cc", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var otherLoose = loosePlugins
                .Except(ccPlugins, StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => GetPluginExtensionWeight(p))
                .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();

            finalLoadOrder.AddRange(ccPlugins);
            finalLoadOrder.AddRange(otherLoose);

            // ESM/ESL masters from mods load before ESP plugins
            var modMasters = orderedModPlugins
                .Where(p => p.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".esl", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var modEsps = orderedModPlugins
                .Where(p => p.EndsWith(".esp", StringComparison.OrdinalIgnoreCase))
                .ToList();

            finalLoadOrder.AddRange(modMasters);
            finalLoadOrder.AddRange(modEsps);

            // 4. Write Plugins.txt (*-prefixed for enabled non-base plugins) and loadorder.txt
            var pluginsTxtLines = new List<string> { "# Automatically generated by Percival Mod Manager (PercivalMM)" };
            int activeCount = 0;

            foreach (var plugin in finalLoadOrder)
            {
                if (OfficialBaseMasters.Contains(plugin, StringComparer.OrdinalIgnoreCase) ||
                    plugin.StartsWith("cc", StringComparison.OrdinalIgnoreCase) ||
                    plugin.Equals("ResourcePack.esl", StringComparison.OrdinalIgnoreCase) ||
                    plugin.Equals("Marketplace.esm", StringComparison.OrdinalIgnoreCase))
                    continue;

                bool isEnabled = pluginState.TryGetValue(plugin, out bool enabled) && enabled;
                if (isEnabled)
                {
                    pluginsTxtLines.Add($"*{plugin}");
                    activeCount++;
                }
                else
                {
                    pluginsTxtLines.Add(plugin);
                }
            }

            var loadOrderLines = new List<string> { "# Automatically generated by Percival Mod Manager (PercivalMM)" };
            loadOrderLines.AddRange(finalLoadOrder);

            string pluginsTxtPath = Path.Combine(appDataDir, "Plugins.txt");
            string loadOrderTxtPath = Path.Combine(appDataDir, "loadorder.txt");

            File.WriteAllText(pluginsTxtPath, string.Join("\r\n", pluginsTxtLines) + "\r\n");
            File.WriteAllText(loadOrderTxtPath, string.Join("\r\n", loadOrderLines) + "\r\n");

            return $"Synced {activeCount} active plugin(s) ({finalLoadOrder.Count} total) -> {pluginsTxtPath}";
        }

        private static bool IsPluginFile(string fileName) =>
            fileName.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith(".esp", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith(".esl", StringComparison.OrdinalIgnoreCase);

        private static int GetPluginExtensionWeight(string fileName)
        {
            if (fileName.EndsWith(".esm", StringComparison.OrdinalIgnoreCase)) return 0;
            if (fileName.EndsWith(".esl", StringComparison.OrdinalIgnoreCase)) return 1;
            return 2;
        }

        private static string? ResolveSkyrimAppDataDirectory(string gameInstallPath)
        {
            var candidates = new List<string>();

            // 1. Check sibling compatdata inside the same SteamLibrary as the game install
            var dir = new DirectoryInfo(gameInstallPath);
            while (dir != null)
            {
                if (dir.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase))
                {
                    candidates.Add(Path.Combine(dir.FullName, "compatdata", SkyrimAppId, "pfx", "drive_c", "users", "steamuser", "AppData", "Local", "Skyrim Special Edition"));
                    break;
                }
                dir = dir.Parent;
            }

            // 2. Standard Linux Steam / Flatpak Steam fallback paths
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            candidates.Add(Path.Combine(home, ".local", "share", "Steam", "steamapps", "compatdata", SkyrimAppId, "pfx", "drive_c", "users", "steamuser", "AppData", "Local", "Skyrim Special Edition"));
            candidates.Add(Path.Combine(home, ".steam", "steam", "steamapps", "compatdata", SkyrimAppId, "pfx", "drive_c", "users", "steamuser", "AppData", "Local", "Skyrim Special Edition"));
            candidates.Add(Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam", "steamapps", "compatdata", SkyrimAppId, "pfx", "drive_c", "users", "steamuser", "AppData", "Local", "Skyrim Special Edition"));

            foreach (var candidate in candidates.Distinct())
            {
                string pfxRoot = Path.GetFullPath(Path.Combine(candidate, "..", "..", "..", "..", ".."));
                if (Directory.Exists(pfxRoot))
                    return candidate;
            }

            return null;
        }
    }
}
