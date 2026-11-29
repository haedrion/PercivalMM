using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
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
                    string endpoint = $"https://nexusmods.com{gameSlug}/mods/{mod.NexusModId.Value}.json";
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
                                // Seed baseline version if none was parsed from archive filename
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
    }
}
