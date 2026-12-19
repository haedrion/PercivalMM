using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PercivalMM.Core.Models;

namespace PercivalMM.Core.Services
{
    public static class ConflictDetectorService
    {
        private sealed record CachedModFiles(DateTime FolderWriteUtc, string[] RelativeFiles);

        private static readonly ConcurrentDictionary<string, CachedModFiles> _fileCache =
            new(StringComparer.OrdinalIgnoreCase);

        public static void InvalidateCache(string? folderPath = null)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
                _fileCache.Clear();
            else
                _fileCache.TryRemove(folderPath, out _);
        }

        private static string[] GetCachedRelativeFiles(string folderPath)
        {
            DateTime writeUtc;
            try
            {
                writeUtc = Directory.GetLastWriteTimeUtc(folderPath);
            }
            catch
            {
                return Array.Empty<string>();
            }

            if (_fileCache.TryGetValue(folderPath, out var cached) && cached.FolderWriteUtc == writeUtc)
            {
                return cached.RelativeFiles;
            }

            var files = Directory.EnumerateFiles(folderPath, "*", SearchOption.AllDirectories)
                .Where(filePath =>
                {
                    string fileName = Path.GetFileName(filePath);
                    return !fileName.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) &&
                           !fileName.StartsWith(".percival", StringComparison.OrdinalIgnoreCase);
                })
                .Select(filePath => Path.GetRelativePath(folderPath, filePath).Replace('\\', '/'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            _fileCache[folderPath] = new CachedModFiles(writeUtc, files);
            return files;
        }

        public sealed record ModConflictBadge(string BadgeText, string BadgeColorHex, string Tooltip);

        public static (List<string> SummaryLogs, Dictionary<InstalledModItem, ModConflictBadge> Badges) ComputeConflicts(
            IEnumerable<InstalledModItem> mods,
            string steamAppId = "")
        {
            var allMods = mods.ToList();
            bool firstWins = steamAppId == "292030" || steamAppId == "435150";

            var activeMods = allMods
                .Where(m => !m.IsSeparator && m.IsEnabled && Directory.Exists(m.FolderPath))
                .OrderBy(m => m.Priority)
                .ToList();

            var fileOwners = new Dictionary<string, List<InstalledModItem>>(StringComparer.OrdinalIgnoreCase);

            foreach (var mod in activeMods)
            {
                foreach (var relativePath in GetCachedRelativeFiles(mod.FolderPath))
                {
                    if (!fileOwners.TryGetValue(relativePath, out var owners))
                    {
                        owners = new List<InstalledModItem>();
                        fileOwners[relativePath] = owners;
                    }
                    owners.Add(mod);
                }
            }

            var winningFilesByMod = new Dictionary<InstalledModItem, List<string>>();
            var losingFilesByMod = new Dictionary<InstalledModItem, List<string>>();
            var summaryLogs = new List<string>();

            foreach (var kvp in fileOwners.Where(k => k.Value.Count > 1))
            {
                var owners = kvp.Value;
                var winner = firstWins ? owners[0] : owners[^1];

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

            var badges = new Dictionary<InstalledModItem, ModConflictBadge>();

            foreach (var mod in activeMods)
            {
                winningFilesByMod.TryGetValue(mod, out var wins);
                losingFilesByMod.TryGetValue(mod, out var losses);

                int winCount = wins?.Count ?? 0;
                int loseCount = losses?.Count ?? 0;
                if (winCount == 0 && loseCount == 0) continue;

                string badgeText;
                string badgeColor;
                if (winCount > 0 && loseCount > 0)
                {
                    badgeText = $"⚡ ▲{winCount} ▼{loseCount}";
                    badgeColor = "#A855F7";
                }
                else if (winCount > 0)
                {
                    badgeText = $"⚡ ▲{winCount}";
                    badgeColor = "#22C55E";
                }
                else
                {
                    badgeText = $"⚡ ▼{loseCount}";
                    badgeColor = "#F59E0B";
                }

                var lines = new List<string>();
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

                badges[mod] = new ModConflictBadge(badgeText, badgeColor, string.Join("\n", lines));
            }

            return (summaryLogs, badges);
        }

        // Backwards-compatible wrapper if called synchronously anywhere else
        public static List<string> ScanForConflicts(IEnumerable<InstalledModItem> mods, string steamAppId = "")
        {
            var (logs, badges) = ComputeConflicts(mods, steamAppId);
            ApplyBadges(mods, badges);
            return logs;
        }

        public static void ApplyBadges(IEnumerable<InstalledModItem> mods, Dictionary<InstalledModItem, ModConflictBadge> badges)
        {
            foreach (var m in mods)
            {
                if (badges.TryGetValue(m, out var badge))
                {
                    m.ConflictBadgeText = badge.BadgeText;
                    m.ConflictBadgeColorHex = badge.BadgeColorHex;
                    m.ConflictTooltip = badge.Tooltip;
                }
                else if (!string.IsNullOrEmpty(m.ConflictBadgeText))
                {
                    m.ConflictBadgeText = string.Empty;
                    m.ConflictBadgeColorHex = "#38BDF8";
                    m.ConflictTooltip = string.Empty;
                }
            }
        }
    }
}
