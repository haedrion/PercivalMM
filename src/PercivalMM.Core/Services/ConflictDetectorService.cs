using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PercivalMM.Core.Models;

namespace PercivalMM.Core.Services
{
    public static class ConflictDetectorService
    {
        public static List<string> ScanForConflicts(IEnumerable<InstalledModItem> mods, string steamAppId = "")
        {
            var allMods = mods.ToList();

            // Clear previous conflict badges on all items first
            foreach (var m in allMods)
            {
                m.ConflictBadgeText = string.Empty;
                m.ConflictBadgeColorHex = "#38BDF8";
                m.ConflictTooltip = string.Empty;
            }

            // Witcher 3 (292030) and DOS2 (435150) give priority to Rank #1 (first in list).
            // Skyrim SE (489830) and standard symlink-deployed games give priority to the highest Rank # (last in list).
            bool firstWins = steamAppId == "292030" || steamAppId == "435150";

            var activeMods = allMods
                .Where(m => !m.IsSeparator && m.IsEnabled && Directory.Exists(m.FolderPath))
                .OrderBy(m => m.Priority)
                .ToList();

            // Normalized lowercase relative path -> ordered list of active mods touching that file
            var fileOwners = new Dictionary<string, List<InstalledModItem>>(StringComparer.OrdinalIgnoreCase);

            foreach (var mod in activeMods)
            {
                foreach (var filePath in Directory.GetFiles(mod.FolderPath, "*", SearchOption.AllDirectories))
                {
                    string fileName = Path.GetFileName(filePath);
                    if (fileName.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) ||
                        fileName.StartsWith(".percival", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string relativePath = Path.GetRelativePath(mod.FolderPath, filePath).Replace('\\', '/');

                    if (!fileOwners.TryGetValue(relativePath, out var owners))
                    {
                        owners = new List<InstalledModItem>();
                        fileOwners[relativePath] = owners;
                    }

                    if (!owners.Contains(mod))
                    {
                        owners.Add(mod);
                    }
                }
            }

            var winningFilesByMod = new Dictionary<InstalledModItem, List<string>>();
            var losingFilesByMod = new Dictionary<InstalledModItem, List<string>>();
            var summaryLogs = new List<string>();

            foreach (var kvp in fileOwners.Where(k => k.Value.Count > 1))
            {
                var owners = kvp.Value;
                var winner = firstWins ? owners.First() : owners.Last();

                if (!winningFilesByMod.TryGetValue(winner, out var winList))
                {
                    winList = new List<string>();
                    winningFilesByMod[winner] = winList;
                }

                var losers = owners.Where(o => o != winner).Select(o => o.Name).ToList();
                winList.Add($"{kvp.Key} (overwrites {string.Join(", ", losers)})");

                foreach (var loser in owners.Where(o => o != winner))
                {
                    if (!losingFilesByMod.TryGetValue(loser, out var loseList))
                    {
                        loseList = new List<string>();
                        losingFilesByMod[loser] = loseList;
                    }
                    loseList.Add($"{kvp.Key} (overwritten by {winner.Name})");
                }

                if (summaryLogs.Count < 15)
                {
                    string involved = string.Join(" vs. ", owners.Select(o => o.Name));
                    summaryLogs.Add($"⚠️ Overlap on '{kvp.Key}' ({involved}) -> '{winner.Name}' wins.");
                }
            }

            foreach (var mod in activeMods)
            {
                winningFilesByMod.TryGetValue(mod, out var wins);
                losingFilesByMod.TryGetValue(mod, out var losses);

                int winCount = wins?.Count ?? 0;
                int loseCount = losses?.Count ?? 0;

                if (winCount == 0 && loseCount == 0) continue;

                var lines = new List<string>();
                if (winCount > 0 && loseCount > 0)
                {
                    mod.ConflictBadgeText = $"⚡ ▲{winCount} ▼{loseCount}";
                    mod.ConflictBadgeColorHex = "#A855F7"; // Violet: mixed overwrites
                }
                else if (winCount > 0)
                {
                    mod.ConflictBadgeText = $"⚡ ▲{winCount}";
                    mod.ConflictBadgeColorHex = "#22C55E"; // Emerald: winning overwrites
                }
                else
                {
                    mod.ConflictBadgeText = $"⚡ ▼{loseCount}";
                    mod.ConflictBadgeColorHex = "#F59E0B"; // Amber: overwritten by higher priority
                }

                if (winCount > 0)
                {
                    lines.Add($"▲ Overwrites ({winCount}):");
                    lines.AddRange(wins!.Take(8).Select(w => $"  • {w}"));
                    if (winCount > 8) lines.Add($"  ...and {winCount - 8} more");
                }

                if (loseCount > 0)
                {
                    if (lines.Count > 0) lines.Add(string.Empty);
                    lines.Add($"▼ Overwritten ({loseCount}):");
                    lines.AddRange(losses!.Take(8).Select(l => $"  • {l}"));
                    if (loseCount > 8) lines.Add($"  ...and {loseCount - 8} more");
                }

                mod.ConflictTooltip = string.Join("\n", lines);
            }

            return summaryLogs;
        }
    }
}
