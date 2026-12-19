using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using PercivalMM.Core.Models;

namespace PercivalMM.Core.Services
{
    public static class NexusUpdateService
    {
        private static readonly HttpClient Http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };

        public static async Task<(int checkedCount, int updatesFound, int rateLimitRemaining)> CheckForUpdatesAsync(
            IEnumerable<InstalledModItem> mods,
            string gameNameOrAppId,
            string apiKey,
            Action<string>? log = null)
        {
            string? gameSlug = ModContainerService.GetNexusGameSlug(gameNameOrAppId);
            if (string.IsNullOrWhiteSpace(gameSlug))
            {
                log?.Invoke($"⚠️ [Update Check] Unsupported Nexus game domain for '{gameNameOrAppId}'.");
                return (0, 0, -1);
            }

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                log?.Invoke("⚠️ [Update Check] Please authorize Nexus Mods or enter your Personal API Key first.");
                return (0, 0, -1);
            }

            int checkedCount = 0;
            int updatesFound = 0;
            int rateLimitRemaining = -1;

            foreach (var mod in mods)
            {
                if (mod.IsSeparator || !mod.NexusModId.HasValue || mod.NexusModId.Value <= 0)
                    continue;

                try
                {
                    string endpoint = "https://api." + "nexusmods.com" + $"/v1/games/{gameSlug}/mods/{mod.NexusModId.Value}.json";
                    using var req = new HttpRequestMessage(HttpMethod.Get, endpoint);
                    req.Headers.TryAddWithoutValidation("apikey", apiKey.Trim());
                    req.Headers.TryAddWithoutValidation("Application-Name", "PercivalMM");
                    req.Headers.TryAddWithoutValidation("Application-Version", "1.0.0");

                    using var resp = await Http.SendAsync(req);

                    if (resp.Headers.TryGetValues("X-RL-Daily-Remaining", out var remVals))
                    {
                        foreach (var v in remVals)
                        {
                            if (int.TryParse(v, out int rem))
                                rateLimitRemaining = rem;
                        }
                    }

                    if (!resp.IsSuccessStatusCode)
                    {
                        log?.Invoke($"⚠️ [Update Check] HTTP {(int)resp.StatusCode} for '{mod.Name}' (ID {mod.NexusModId.Value}).");
                        continue;
                    }

                    string json = await resp.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(json);

                    if (doc.RootElement.TryGetProperty("version", out var verProp))
                    {
                        string? latestVer = verProp.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(latestVer))
                        {
                            checkedCount++;
                            mod.LatestVersion = latestVer;

                            if (string.IsNullOrWhiteSpace(mod.InstalledVersion))
                            {
                                mod.InstalledVersion = latestVer;
                                if (!string.IsNullOrEmpty(mod.StagingPath))
                                {
                                    var manifest = ModContainerService.LoadManifest(mod.StagingPath);
                                    if (manifest != null)
                                    {
                                        manifest.InstalledVersion = latestVer;
                                        ModContainerService.SaveManifest(mod.StagingPath, manifest);
                                    }
                                }
                            }
                            else if (mod.HasUpdateAvailable)
                            {
                                updatesFound++;
                                log?.Invoke($"⬆️ [Update Available] '{mod.Name}': {mod.InstalledVersion} → {latestVer}");
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    log?.Invoke($"⚠️ [Update Check] Error checking '{mod.Name}': {ex.Message}");
                }
            }

            return (checkedCount, updatesFound, rateLimitRemaining);
        }

        public static bool IsNewerVersion(string? installedRaw, string? latestRaw)
        {
            if (string.IsNullOrWhiteSpace(installedRaw) || string.IsNullOrWhiteSpace(latestRaw))
                return false;

            var inst = ParseVersionTokens(installedRaw);
            var lat = ParseVersionTokens(latestRaw);

            int maxLen = Math.Max(inst.Numbers.Count, lat.Numbers.Count);
            for (int i = 0; i < maxLen; i++)
            {
                int a = i < inst.Numbers.Count ? inst.Numbers[i] : 0;
                int b = i < lat.Numbers.Count ? lat.Numbers[i] : 0;
                if (b > a) return true;
                if (b < a) return false;
            }

            if (!string.Equals(inst.Suffix, lat.Suffix, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(inst.Suffix) && string.IsNullOrEmpty(lat.Suffix))
                    return false;

                return string.Compare(lat.Suffix, inst.Suffix, StringComparison.OrdinalIgnoreCase) > 0;
            }

            return false;
        }

        private static (List<int> Numbers, string Suffix) ParseVersionTokens(string raw)
        {
            string s = raw.Trim();
            s = Regex.Replace(s, @"^(?:ver(?:sion)?\.?\s*|v\.?\s*)", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"[-_](?:alpha|beta|rc|dev|hotfix).*$", "", RegexOptions.IgnoreCase);

            var numbers = new List<int>();
            foreach (Match m in Regex.Matches(s, @"\d+"))
            {
                if (int.TryParse(m.Value, out int num))
                    numbers.Add(num);
            }

            string suffix = string.Empty;
            var suffixMatch = Regex.Matches(s, @"\d+([a-zA-Z]+)$");
            if (suffixMatch.Count > 0)
                suffix = suffixMatch[0].Groups[1].Value;

            return (numbers, suffix);
        }
    }
}
