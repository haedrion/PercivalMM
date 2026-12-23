using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace PercivalMM.Core.Services
{
    public static class LootPluginSortService
    {
        public sealed class PluginSortReport
        {
            public List<string> SortedPlugins { get; init; } = new();
            public List<string> MissingMasterWarnings { get; init; } = new();
            public HashSet<string> AutoDisabledPlugins { get; init; } = new(StringComparer.OrdinalIgnoreCase);
            public int MasterlistRulesApplied { get; init; }
            public bool UsedMasterlist { get; init; }
        }

        private sealed class LootPluginMetadata
        {
            public string? Group { get; set; }
            public HashSet<string> After { get; } = new(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> Requirements { get; } = new(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class PluginBinaryInfo
        {
            public string FileName { get; init; } = string.Empty;
            public bool IsEsmFlagged { get; init; }
            public bool IsEslFlagged { get; init; }
            public List<string> Masters { get; } = new();
        }

        private static readonly string[] OfficialBaseMasters =
        {
            "Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm"
        };

        private static readonly Dictionary<string, int> LootGroupWeights = new(StringComparer.OrdinalIgnoreCase)
        {
            ["default"] = 50, ["early_loaders"] = 10, ["bugfixes"] = 15, ["utilities"] = 20, ["skse"] = 22,
            ["ui"] = 25, ["hud"] = 26, ["interface"] = 26, ["gameplay"] = 35, ["magic"] = 38,
            ["perks"] = 40, ["overhauls"] = 42, ["combat"] = 45, ["animations"] = 46, ["npcs"] = 55,
            ["followers"] = 56, ["appearance"] = 58, ["worldspace"] = 62, ["towns"] = 64, ["cities"] = 64,
            ["locations"] = 65, ["interiors"] = 68, ["lighting"] = 72, ["weather"] = 74, ["visuals"] = 75,
            ["audio"] = 78, ["water"] = 80, ["patches"] = 88, ["late_loaders"] = 95, ["dynamic_patches"] = 98
        };

        private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(12) };

        public static Task EnsureMasterlistCachedAsync(string gameInstallPath, string steamAppId = "489830") =>
            UpdateMasterlistOnlineAsync(gameInstallPath, steamAppId, forceRefresh: false);

        public static async Task<string> UpdateMasterlistOnlineAsync(
            string gameInstallPath,
            string steamAppId = "489830",
            bool forceRefresh = false)
        {
            string? repoSlug = steamAppId switch
            {
                "489830" => "skyrimse",
                "377160" => "fallout4",
                "1716740" => "starfield",
                _ => null
            };
            if (repoSlug == null || string.IsNullOrWhiteSpace(gameInstallPath))
                return "ℹ️ [LOOT Masterlist] No LOOT repository mapped for this title.";

            string cacheDir = Path.Combine(gameInstallPath, ModContainerService.StagingRootName, "Cache");
            Directory.CreateDirectory(cacheDir);
            string cacheFile = Path.Combine(cacheDir, $"loot_{repoSlug}_masterlist.yaml");
            EnsureDefaultUserlistExists(cacheDir, repoSlug);

            if (!forceRefresh && File.Exists(cacheFile) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile)).TotalHours < 24)
            {
                int cachedCount = LoadCachedMasterlistMetadata(gameInstallPath, repoSlug).Count;
                return $"✅ [LOOT Masterlist] Cached loot/{repoSlug} rules current ({cachedCount} plugins + userlist.yaml).";
            }

            string host = "raw" + ".githubusercontent.com";
            foreach (var branch in new[] { "v0.26", "v0.25", "v0.21", "master" })
            {
                try
                {
                    string url = new UriBuilder("https", host, -1, $"loot/{repoSlug}/{branch}/masterlist.yaml").Uri.ToString();
                    string yaml = await SharedHttp.GetStringAsync(url);
                    if (!string.IsNullOrWhiteSpace(yaml) && yaml.Contains("plugins:", StringComparison.OrdinalIgnoreCase))
                    {
                        await File.WriteAllTextAsync(cacheFile, yaml);
                        int totalRules = LoadCachedMasterlistMetadata(gameInstallPath, repoSlug).Count;
                        return $"🌐 [LOOT Masterlist] Updated loot/{repoSlug} ({branch}) — {totalRules} plugin rules + userlist.yaml active.";
                    }
                }
                catch { }
            }

            return File.Exists(cacheFile)
                ? "⚠️ [LOOT Masterlist] Offline — using cached masterlist + userlist.yaml rules."
                : "⚠️ [LOOT Masterlist] Could not reach GitHub — using TES4 header + userlist.yaml rules.";
        }

        private static void EnsureDefaultUserlistExists(string cacheDir, string repoSlug)
        {
            string userlistFile = Path.Combine(cacheDir, $"loot_{repoSlug}_userlist.yaml");
            if (File.Exists(userlistFile) || repoSlug != "skyrimse") return;

            const string defaultSkyrimUserlist =
@"# PercivalMM Custom LOOT Userlist Rules (never overwritten by online masterlist updates)
plugins:
  - name: 'ELFX Fixes.esp'
    group: lighting
    after:
      - 'EnhancedLightsandFX.esp'
  - name: 'ELFXShadows.esp'
    group: lighting
    after:
      - 'EnhancedLightsandFX.esp'
      - 'ELFX Fixes.esp'
  - name: 'Water for ENB.esp'
    group: water
  - name: 'Alternate Start - Live Another Life.esp'
    group: late_loaders
";
            try { File.WriteAllText(userlistFile, defaultSkyrimUserlist); } catch { }
        }
        public static PluginSortReport SortSkyrimPlugins(
            string gameInstallPath,
            IReadOnlyDictionary<string, string> pluginSourcePaths,
            IReadOnlyList<string> initialOrder,
            IReadOnlyDictionary<string, bool> enabledStates)
        {
            var metadata = LoadCachedMasterlistMetadata(gameInstallPath, "skyrimse");
            var binaryMap = new Dictionary<string, PluginBinaryInfo>(StringComparer.OrdinalIgnoreCase);

            foreach (var plugin in initialOrder)
            {
                binaryMap[plugin] = (pluginSourcePaths.TryGetValue(plugin, out string? fullPath) && File.Exists(fullPath))
                    ? ReadTes4Header(fullPath, plugin)
                    : new PluginBinaryInfo
                    {
                        FileName = plugin,
                        IsEsmFlagged = plugin.EndsWith(".esm", StringComparison.OrdinalIgnoreCase),
                        IsEslFlagged = plugin.EndsWith(".esl", StringComparison.OrdinalIgnoreCase)
                    };
            }

            var initialIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < initialOrder.Count; i++) initialIndex[initialOrder[i]] = i;

            int GetTier(string p)
            {
                if (OfficialBaseMasters.Contains(p, StringComparer.OrdinalIgnoreCase)) return 0;
                if (p.StartsWith("cc", StringComparison.OrdinalIgnoreCase) ||
                    p.Equals("ResourcePack.esl", StringComparison.OrdinalIgnoreCase) ||
                    p.Equals("Marketplace.esm", StringComparison.OrdinalIgnoreCase)) return 1;
                if (p.Equals("Unofficial Skyrim Special Edition Patch.esp", StringComparison.OrdinalIgnoreCase)) return 2;

                var bin = binaryMap[p];
                if (bin.IsEsmFlagged) return 2;
                if (bin.IsEslFlagged) return 3;

                if (p.Equals("Alternate Start - Live Another Life.esp", StringComparison.OrdinalIgnoreCase) ||
                    p.Equals("Synthesis.esp", StringComparison.OrdinalIgnoreCase) ||
                    p.StartsWith("Bashed Patch", StringComparison.OrdinalIgnoreCase)) return 5;
                return 4;
            }

            int GetGroupScore(string p)
            {
                if (p.Equals("Unofficial Skyrim Special Edition Patch.esp", StringComparison.OrdinalIgnoreCase)) return 5;
                if (metadata.TryGetValue(p, out var meta) && !string.IsNullOrEmpty(meta.Group) &&
                    LootGroupWeights.TryGetValue(meta.Group, out int w)) return w;
                return 50;
            }

            var warnings = new List<string>();
            var effectiveEnabled = new Dictionary<string, bool>(enabledStates, StringComparer.OrdinalIgnoreCase);
            var autoDisabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int rulesApplied = 0;

            bool changed;
            do
            {
                changed = false;
                foreach (var plugin in initialOrder)
                {
                    if (!effectiveEnabled.TryGetValue(plugin, out bool isOn) || !isOn) continue;
                    foreach (var reqMaster in binaryMap[plugin].Masters)
                    {
                        if (!initialIndex.ContainsKey(reqMaster))
                        {
                            warnings.Add($"🛡️ [CTD Guard] Auto-excluded '{plugin}' from Plugins.txt (requires missing master '{reqMaster}').");
                            effectiveEnabled[plugin] = false;
                            autoDisabled.Add(plugin);
                            changed = true;
                            break;
                        }
                        if (!effectiveEnabled.TryGetValue(reqMaster, out bool masterOn) || !masterOn)
                        {
                            warnings.Add($"🛡️ [CTD Guard] Auto-excluded '{plugin}' from Plugins.txt (requires disabled master '{reqMaster}').");
                            effectiveEnabled[plugin] = false;
                            autoDisabled.Add(plugin);
                            changed = true;
                            break;
                        }
                    }
                }
            } while (changed);

            var edges = initialOrder.ToDictionary(p => p, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
            var inDegree = initialOrder.ToDictionary(p => p, _ => 0, StringComparer.OrdinalIgnoreCase);

            void AddEdge(string before, string after)
            {
                if (before.Equals(after, StringComparison.OrdinalIgnoreCase)) return;
                if (!edges.ContainsKey(before) || !edges.ContainsKey(after)) return;
                if (GetTier(before) > GetTier(after)) return;
                if (edges[before].Add(after)) { inDegree[after]++; rulesApplied++; }
            }

            foreach (var plugin in initialOrder)
            {
                foreach (var master in binaryMap[plugin].Masters) AddEdge(master, plugin);
                if (metadata.TryGetValue(plugin, out var meta))
                    foreach (var afterTarget in meta.After) AddEdge(afterTarget, plugin);
            }
            var ready = initialOrder.Where(p => inDegree[p] == 0)
                .OrderBy(GetTier).ThenBy(GetGroupScore).ThenBy(p => initialIndex[p]).ToList();

            var sorted = new List<string>(initialOrder.Count);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            while (ready.Count > 0)
            {
                string current = ready[0];
                ready.RemoveAt(0);
                if (!visited.Add(current)) continue;
                sorted.Add(current);

                foreach (var dependent in edges[current])
                {
                    inDegree[dependent]--;
                    if (inDegree[dependent] == 0)
                    {
                        ready.Add(dependent);
                        ready = ready.OrderBy(GetTier).ThenBy(GetGroupScore).ThenBy(p => initialIndex[p]).ToList();
                    }
                }
            }

            if (sorted.Count < initialOrder.Count)
                sorted.AddRange(initialOrder.Where(p => !visited.Contains(p)).OrderBy(GetTier).ThenBy(GetGroupScore).ThenBy(p => initialIndex[p]));

             return new PluginSortReport
            {
                SortedPlugins = sorted,
                MissingMasterWarnings = warnings.Distinct().ToList(),
                AutoDisabledPlugins = autoDisabled,
                MasterlistRulesApplied = rulesApplied,
                UsedMasterlist = metadata.Count > 0
            };
        }

        private static PluginBinaryInfo ReadTes4Header(string filePath, string fileName)
        {
            bool isEsm = fileName.EndsWith(".esm", StringComparison.OrdinalIgnoreCase);
            bool isEsl = fileName.EndsWith(".esl", StringComparison.OrdinalIgnoreCase);
            var masters = new List<string>();
            try
            {
                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var br = new BinaryReader(fs, Encoding.UTF8);
                if (fs.Length >= 24 && Encoding.ASCII.GetString(br.ReadBytes(4)) == "TES4")
                {
                    uint dataSize = br.ReadUInt32();
                    uint flags = br.ReadUInt32();
                    if ((flags & 0x00000001) != 0) isEsm = true;
                    if ((flags & 0x00000200) != 0) isEsl = true;
                    fs.Seek(24, SeekOrigin.Begin);
                    long endPos = Math.Min(fs.Length, 24 + dataSize);
                    while (fs.Position + 6 <= endPos)
                    {
                        string subType = Encoding.ASCII.GetString(br.ReadBytes(4));
                        ushort subLen = br.ReadUInt16();
                        if (fs.Position + subLen > endPos) break;
                        if (subType == "MAST" && subLen > 1)
                        {
                            string mastName = Encoding.UTF8.GetString(br.ReadBytes(subLen)).TrimEnd('\0');
                            if (!string.IsNullOrWhiteSpace(mastName)) masters.Add(mastName);
                        }
                        else fs.Seek(subLen, SeekOrigin.Current);
                    }
                }
            }
            catch { }
            var info = new PluginBinaryInfo { FileName = fileName, IsEsmFlagged = isEsm, IsEslFlagged = isEsl };
            info.Masters.AddRange(masters);
            return info;
        }

        private static Dictionary<string, LootPluginMetadata> LoadCachedMasterlistMetadata(string gameInstallPath, string repoSlug)
        {
            var result = new Dictionary<string, LootPluginMetadata>(StringComparer.OrdinalIgnoreCase);
            string cacheDir = Path.Combine(gameInstallPath, ModContainerService.StagingRootName, "Cache");
            EnsureDefaultUserlistExists(cacheDir, repoSlug);

            ParseYamlMetadataFile(Path.Combine(cacheDir, $"loot_{repoSlug}_masterlist.yaml"), result);
            ParseYamlMetadataFile(Path.Combine(cacheDir, $"loot_{repoSlug}_userlist.yaml"), result);
            return result;
        }

        private static void ParseYamlMetadataFile(string yamlFile, Dictionary<string, LootPluginMetadata> result)
        {
            if (!File.Exists(yamlFile)) return;

            LootPluginMetadata? current = null;
            bool inAfter = false, inReq = false;
            foreach (var rawLine in File.ReadLines(yamlFile))
            {
                string trimmed = rawLine.Trim();
                if (trimmed.StartsWith("- name:", StringComparison.OrdinalIgnoreCase))
                {
                    inAfter = inReq = false;
                    string val = trimmed.Substring(7).Trim().Trim('\'', '"');
                    if (val.EndsWith(".esp", StringComparison.OrdinalIgnoreCase) || val.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) || val.EndsWith(".esl", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!result.TryGetValue(val, out current)) result[val] = current = new LootPluginMetadata();
                    }
                    else current = null;
                }
                else if (current != null)
                {
                    if (trimmed.StartsWith("group:", StringComparison.OrdinalIgnoreCase)) { inAfter = inReq = false; current.Group = trimmed.Substring(6).Trim().Trim('\'', '"'); }
                    else if (trimmed.Equals("after:", StringComparison.OrdinalIgnoreCase)) { inAfter = true; inReq = false; }
                    else if (trimmed.Equals("req:", StringComparison.OrdinalIgnoreCase)) { inReq = true; inAfter = false; }
                    else if ((inAfter || inReq) && trimmed.StartsWith("- "))
                    {
                        string dep = trimmed.Substring(2).Trim().Trim('\'', '"');
                        if (dep.StartsWith("name:", StringComparison.OrdinalIgnoreCase)) dep = dep.Substring(5).Trim().Trim('\'', '"');
                        if (dep.EndsWith(".esp", StringComparison.OrdinalIgnoreCase) || dep.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) || dep.EndsWith(".esl", StringComparison.OrdinalIgnoreCase))
                        {
                            if (inAfter) current.After.Add(dep);
                            if (inReq) current.Requirements.Add(dep);
                        }
                    }
                    else if (!trimmed.StartsWith("-")) inAfter = inReq = false;
                }
            }
        }
    }
}

