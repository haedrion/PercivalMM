using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using PercivalMM.Core.Models;

namespace PercivalMM.Core.Services;

public static class ModCategoryOrganizerService
{
    public sealed class OrganizeResult
    {
        public int CategorizedCount { get; init; }
        public int CreatedSeparatorsCount { get; init; }
        public int LootMatchedCount { get; init; }
        public bool UsedOnlineMasterlist { get; init; }
    }

    private static readonly (string SectionTitle, string AccentHex, string[] LootGroups)[] CanonicalSections =
    {
        ("01. CORE & ENGINE FIXES", "#EF4444", new[] { "early_loaders", "bugfixes", "utilities", "skse" }),
        ("02. USER INTERFACE & HUD", "#38BDF8", new[] { "ui", "hud", "interface", "menus" }),
        ("03. GAMEPLAY, COMBAT & MAGIC", "#A855F7", new[] { "gameplay", "magic", "perks", "overhauls", "immersion", "combat" }),
        ("04. ANIMATIONS & SKELETONS (OAR / DAR / NEMESIS)", "#F97316", new[] { "animations", "behavior", "movement" }),
        ("05. CHARACTERS, BODY, HAIR & NPCS", "#EC4899", new[] { "npcs", "followers", "appearance", "character", "body" }),
        ("06. ARMOR, WEAPONS & GEAR", "#F59E0B", new[] { "armor", "weapons", "items", "clothing", "equipment" }),
        ("07. CITIES, TOWNS & WORLDSPACE", "#22C55E", new[] { "worldspace", "towns", "cities", "locations", "interiors", "dungeons" }),
        ("08A. BASE TEXTURES, SMIM & ARCHITECTURE", "#EAB308", new[] { "models", "textures", "architecture" }),
        ("08B. FLORA, TREES, LANDSCAPE & WATER", "#14B8A6", new[] { "water", "landscape", "flora", "grass" }),
        ("08C. WEATHER, ATMOSPHERE & VOLUMETRICS", "#06B6D4", new[] { "weather", "atmosphere" }),
        ("08D. LIGHTING, EMBERS, ENB LIGHTS & PATCHES", "#FB923C", new[] { "lighting", "enb" }),
        ("09. AUDIO, QUESTS & CONFLICT PATCHES", "#94A3B8", new[] { "audio", "quests", "patches", "late_loaders", "post_process", "dynamic_patches" }),
        ("10. GENERATED OUTPUTS", "#38BDF8", new[] { "generated_outputs" })
    };

    private static readonly HashSet<string> ManagedSectionTitles = new(
        CanonicalSections.Select(s => s.SectionTitle).Concat(new[]
        {
            "03. GAMEPLAY, MAGIC & PERKS",
            "04. ANIMATIONS & COMBAT",
            "05. NPCs, FOLLOWERS & CHARACTER",
            "06. CITIES, TOWNS & WORLDSPACE",
            "07. VISUALS, LIGHTING & TEXTURES",
            "08. PATCHES & LATE LOADERS",
            "08. OVERWRITE",
            "09. GENERATED OUTPUTS",
            "04. NPCS, FOLLOWERS & QUESTS",
            "05. VISUALS, LIGHTING & TEXTURES",
            "06. AUDIO & CONFLICT PATCHES"
        }),
        StringComparer.OrdinalIgnoreCase);

    public static bool IsManagedTemplateSection(string sectionName) =>
        ManagedSectionTitles.Contains(sectionName.Trim());

    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(12) };

    public static async Task<OrganizeResult> AutoOrganizeCoreModsAsync(
        string gameInstallPath,
        string gameName,
        string steamAppId,
        IList<InstalledModItem> coreMods)
    {
        var (pluginGroups, usedOnline) = await LoadLootMasterlistGroupsAsync(gameInstallPath, steamAppId);

        var pinnedTop = new List<InstalledModItem>();
        var existingSeparators = new Dictionary<string, InstalledModItem>(StringComparer.OrdinalIgnoreCase);
        var modsToOrganize = new List<InstalledModItem>();
        var customSectionBlocks = new List<(InstalledModItem Header, List<InstalledModItem> Children)>();

        var buckets = CanonicalSections.ToDictionary(
            s => s.SectionTitle,
            _ => new List<InstalledModItem>(),
            StringComparer.OrdinalIgnoreCase);

        string? currentCanonicalTitle = null;
        List<InstalledModItem>? currentCustomChildren = null;

        foreach (var item in coreMods.OrderBy(m => m.Priority))
        {
            if (item.IsSeparator)
            {
                string key = item.Name.Trim();
                if (IsManagedTemplateSection(key))
                {
                    currentCustomChildren = null;

                    var matchedCanonical = CanonicalSections.FirstOrDefault(c =>
                        c.SectionTitle.Equals(key, StringComparison.OrdinalIgnoreCase));

                    if (!string.IsNullOrEmpty(matchedCanonical.SectionTitle))
                    {
                        currentCanonicalTitle = matchedCanonical.SectionTitle;
                        if (!existingSeparators.ContainsKey(key))
                            existingSeparators[key] = item;
                    }
                    else
                    {
                        currentCanonicalTitle = null;
                        if (!string.IsNullOrEmpty(item.StagingPath) && Directory.Exists(item.StagingPath))
                        {
                            try { Directory.Delete(item.StagingPath, recursive: true); } catch { }
                        }
                    }
                }
                else
                {
                    currentCanonicalTitle = null;
                    currentCustomChildren = new List<InstalledModItem>();
                    customSectionBlocks.Add((item, currentCustomChildren));
                }
                continue;
            }

            if (IsPinnedFoundation(item.Name))
            {
                pinnedTop.Add(item);
                continue;
            }

            // Checked (enabled) mods inside a CUSTOM user section stay LOCKED there;
            // Unchecked mods (or mods in built-in template sections) route to their suggested sub-section.
            if (item.IsEnabled && currentCustomChildren != null)
            {
                currentCustomChildren.Add(item);
                continue;
            }

            modsToOrganize.Add(item);
        }

        int lootMatches = 0;

        foreach (var mod in modsToOrganize)
        {
            var (sectionTitle, matchedLoot) = ClassifyModContainer(mod, pluginGroups);
            if (matchedLoot) lootMatches++;
            buckets[sectionTitle].Add(mod);
        }

        var finalOrdered = new List<InstalledModItem>();
        int createdSeparators = 0;

        finalOrdered.AddRange(pinnedTop);

        foreach (var (sectionTitle, accentHex, _) in CanonicalSections)
        {
            var sectionMods = buckets[sectionTitle];
            if (sectionMods.Count == 0 && !existingSeparators.ContainsKey(sectionTitle))
                continue;

            if (!existingSeparators.TryGetValue(sectionTitle, out var sepItem))
            {
                string safeFolder = "_sep_" + ModContainerService.SanitizeName(sectionTitle).Replace(' ', '_');
                string sepDir = ModContainerService.GetContainerDirectory(gameInstallPath, safeFolder);
                Directory.CreateDirectory(sepDir);

                sepItem = new InstalledModItem
                {
                    Name = sectionTitle,
                    FolderPath = sepDir,
                    StagingPath = sepDir,
                    Tier = ModTier.Core,
                    ItemKind = ModItemKind.Separator,
                    IsEnabled = true,
                    AccentColorHex = accentHex,
                    SeparatorLevel = 1
                };
                createdSeparators++;
            }

            sepItem.SeparatorLevel = 1;
            sepItem.IsCollapsed = false;
            finalOrdered.Add(sepItem);

            var sortedSectionMods = sectionTitle.Equals("10. GENERATED OUTPUTS", StringComparison.OrdinalIgnoreCase)
                ? sectionMods.OrderBy(GetGeneratedOutputOrder).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                : sectionMods.OrderBy(GetIntraSectionWeight).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase);

            foreach (var m in sortedSectionMods)
                finalOrdered.Add(m);
        }

        // Preserve all user-created custom sections & their mods untouched at the bottom
        foreach (var (customHeader, customChildren) in customSectionBlocks)
        {
            finalOrdered.Add(customHeader);
            finalOrdered.AddRange(customChildren);
        }

        for (int i = 0; i < finalOrdered.Count; i++)
        {
            int newPrio = i + 1;
            var item = finalOrdered[i];
            item.Priority = newPrio;

            if (!string.IsNullOrEmpty(item.StagingPath))
            {
                var manifest = ModContainerService.LoadManifest(item.StagingPath) ?? new ModContainerManifest
                {
                    DisplayName = item.Name,
                    GameName = gameName,
                    Tier = item.Tier,
                    ItemKind = item.ItemKind,
                    IsEnabled = item.IsEnabled,
                    AccentColorHex = item.AccentColorHex,
                    SeparatorLevel = 1
                };
                manifest.Priority = newPrio;
                if (item.IsSeparator)
                    manifest.SeparatorLevel = 1;
                ModContainerService.SaveManifest(item.StagingPath, manifest);
            }
        }

        return new OrganizeResult
        {
            CategorizedCount = modsToOrganize.Count,
            CreatedSeparatorsCount = createdSeparators,
            LootMatchedCount = lootMatches,
            UsedOnlineMasterlist = usedOnline
        };
    }
    private static (string SectionTitle, bool MatchedLoot) ClassifyModContainer(
        InstalledModItem mod,
        Dictionary<string, string> pluginGroups)
    {
        string name = mod.Name;
        bool hasDll = false;
        bool hasSwf = false;
        bool hasHkx = false;
        bool hasEsp = false;
        bool hasTexturesOrMeshes = false;

        if (!string.IsNullOrEmpty(mod.StagingPath) && Directory.Exists(mod.StagingPath))
        {
            foreach (var file in Directory.EnumerateFiles(mod.StagingPath, "*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(file);
                if (ext.Equals(".esp", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".esm", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".esl", StringComparison.OrdinalIgnoreCase))
                {
                    hasEsp = true;
                    string pluginName = Path.GetFileName(file);
                    if (pluginGroups.TryGetValue(pluginName, out string? lootGroup))
                        return (MapLootGroupToSection(lootGroup), true);
                }
                else if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase)) hasDll = true;
                else if (ext.Equals(".swf", StringComparison.OrdinalIgnoreCase)) hasSwf = true;
                else if (ext.Equals(".hkx", StringComparison.OrdinalIgnoreCase)) hasHkx = true;
                else if (ext.Equals(".dds", StringComparison.OrdinalIgnoreCase) ||
                         ext.Equals(".nif", StringComparison.OrdinalIgnoreCase)) hasTexturesOrMeshes = true;
            }
        }

        // 10. Generated Tool Outputs
        if (ContainsAny(name, "fnis output", "nemesis output", "pandora output", "bodyslide output", "[generated]", "overwrite"))
            return ("10. GENERATED OUTPUTS", false);

        // 08D. Lighting, Embers & ENB Lights (must come before generic "patch" check so ELFX Shadows/Fixes stay in 08D)
        if (ContainsAny(name, "elfx", "lux", "embers", "enb light", "enb helper", "enb extender", "particle light", "particle enabled", "window shadows", "relighting", "luminosity", "luxon beacon"))
            return ("08D. LIGHTING, EMBERS, ENB LIGHTS & PATCHES", false);

        // 08C. Weather, Atmosphere & Volumetrics
        if (ContainsAny(name, "weather", "dolomite", "obsidian", "cathedral", "nat.", "evlas", "volumetric", "dust by", "cloud", "fog", "sky "))
            return ("08C. WEATHER, ATMOSPHERE & VOLUMETRICS", false);

        // 08B. Flora, Trees, Landscape & Water (avoid bare "ice" which matches "Voiced" / "Officer")
        if (ContainsAny(name, "water for enb", "realistic water", "flora", "grass", "tree", "veydogolt", "juniper", "folkva", "majestic mountains", "landscape", "snow", "icicle", "glacier"))
            return ("08B. FLORA, TREES, LANDSCAPE & WATER", false);

        // 08A. Base Textures, SMIM & Architecture
        if (ContainsAny(name, "smim", "static mesh", "skyland", "skyrim 202x", "parallax", "texture", "2k", "4k", "1k", "gradient", "blended roads", "architecture", "ruins clutter"))
            return ("08A. BASE TEXTURES, SMIM & ARCHITECTURE", false);

        // 09. Audio, Quests & Conflict Patches
        if (ContainsAny(name, "patch", "synthesis", "bashed", "conflict resolution", " - ", "cc)", "sound", "audio", "music", "quest", "beyond skyrim", "bruma", "vigilant", "wyrmstooth"))
            return ("09. AUDIO, QUESTS & CONFLICT PATCHES", false);

        // 01. Core & Engine Fixes
        if (hasDll || ContainsAny(name, "skse", "engine fixes", "papyrus", "jcontainers", "po3", "powerofthree", "consoleutil", "fisses", "bug fix", "crash", "memory", "tweaks", "extender", "framework", "library", "behaviordatainjector", "spid", "kid "))
            return ("01. CORE & ENGINE FIXES", false);

        // 02. User Interface & HUD
        if (hasSwf || ContainsAny(name, "skyui", "nordic ui", "edge ui", "hud", "menu", "compass", "minimap", "truehud", "dialogue", "widget", "font", "mcm ", "morehud", "quickloot", "racemenu"))
            return ("02. USER INTERFACE & HUD", false);

        // 04. Animations & Skeletons (OAR / DAR / Nemesis)
        if (hasHkx || ContainsAny(name, "animation", "dar ", "oar ", "open animation", "nemesis", "pandora", "xp32", "xpmsse", "skeleton", "vanargand", "leviathan", "goetia", "verolevi", "jump", "evg", "smoothcam", "true directional", "tdm", "mco", "bfco", "dodge"))
            return ("04. ANIMATIONS & SKELETONS (OAR / DAR / NEMESIS)", false);

        // 06. Armor, Weapons & Gear
        if (ContainsAny(name, "armor", "armour", "weapon", "sword", "bow", "shield", "outfit", "dress", "robe", "cloak", "scabbard", "bladedancer", "inquisitor", "sonja", "raven", "casca"))
            return ("06. ARMOR, WEAPONS & GEAR", false);

        // 07. Cities, Towns & Worldspace
        if (ContainsAny(name, "jk's", "jks ", "city", "cities", "town", "village", "outskirts", "interior", "college of winterhold", "whiterun", "solitude", "riften", "windhelm", "markarth", "dawnstar", "falkreath", "morthal", "winterhold", "riverwood", "high hrothgar", "fort dawnguard", "castle volkihar", "dungeon", "worldspace", "bluepalaceterrace"))
            return ("07. CITIES, TOWNS & WORLDSPACE", false);

        // 05. Characters, Body, Hair & NPCs
        if (ContainsAny(name, "follower", "npc", "bijin", "pandorable", "kalilies", "pride of skyrim", "ks hair", "hair", "eyes", "brows", "skin", "cbbe", "3ba", "himbo", "bodyslide", "cbpc", "hdt-smp", "smp", "wench", "wenches", "guard", "citizen", "ai overhaul", "immersive citizens", "cotr", "charmers"))
            return ("05. CHARACTERS, BODY, HAIR & NPCS", false);

        if (!hasEsp && hasTexturesOrMeshes)
            return ("08A. BASE TEXTURES, SMIM & ARCHITECTURE", false);

        return ("03. GAMEPLAY, COMBAT & MAGIC", false);
    }

    private static int GetIntraSectionWeight(InstalledModItem mod)
    {
        if (ContainsAny(mod.Name, "framework", "resource", "base", "core", "library", "extender", "helper", "replacer"))
            return 1;
        if (ContainsAny(mod.Name, "patch", "fix", "addon", "add-on", "shadows", "enhancer", "particle", "compatibility", "esl"))
            return 3;
        return 2;
    }

    private static string MapLootGroupToSection(string lootGroup)
    {
        string g = lootGroup.Trim().ToLowerInvariant();
        foreach (var (sectionTitle, _, groups) in CanonicalSections)
        {
            if (groups.Any(k => g.Contains(k, StringComparison.OrdinalIgnoreCase)))
                return sectionTitle;
        }
        if (g.Contains("patch") || g.Contains("late") || g.Contains("audio")) return "09. AUDIO, QUESTS & CONFLICT PATCHES";
        if (g.Contains("fix") || g.Contains("core")) return "01. CORE & ENGINE FIXES";
        if (g.Contains("light")) return "08D. LIGHTING, EMBERS, ENB LIGHTS & PATCHES";
        if (g.Contains("weather")) return "08C. WEATHER, ATMOSPHERE & VOLUMETRICS";
        if (g.Contains("water") || g.Contains("landscape")) return "08B. FLORA, TREES, LANDSCAPE & WATER";
        if (g.Contains("visual") || g.Contains("texture")) return "08A. BASE TEXTURES, SMIM & ARCHITECTURE";
        if (g.Contains("town") || g.Contains("city") || g.Contains("world")) return "07. CITIES, TOWNS & WORLDSPACE";
        return "03. GAMEPLAY, COMBAT & MAGIC";
    }

    private static bool ContainsAny(string text, params string[] tokens)
        => tokens.Any(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));
            private static int GetGeneratedOutputOrder(InstalledModItem mod)
    {
        if (ContainsAny(mod.Name, "bodyslide")) return 1;
        if (ContainsAny(mod.Name, "nemesis", "pandora")) return 2;
        if (ContainsAny(mod.Name, "fnis")) return 3;
        return 4;
    }
    private static bool IsPinnedFoundation(string name)
        => name.StartsWith("[MO2 Character]", StringComparison.OrdinalIgnoreCase) ||
           ContainsAny(name, "unofficial skyrim special edition patch", "ussep", "skse64", "skyrim script extender", "address library");

    private static async Task<(Dictionary<string, string> PluginGroups, bool UsedOnline)> LoadLootMasterlistGroupsAsync(
        string gameInstallPath,
        string steamAppId)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? repoSlug = steamAppId switch
        {
            "489830" => "skyrimse",
            "377160" => "fallout4",
            "1716740" => "starfield",
            _ => null
        };

        if (repoSlug == null) return (map, false);

        string cacheDir = Path.Combine(gameInstallPath, ModContainerService.StagingRootName, "Cache");
        Directory.CreateDirectory(cacheDir);
        string cacheFile = Path.Combine(cacheDir, $"loot_{repoSlug}_masterlist.yaml");

        bool usedOnline = false;
        string? yamlContent = null;

        try
        {
            bool cacheFresh = File.Exists(cacheFile) &&
                              (DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile)).TotalHours < 24;

            if (!cacheFresh)
            {
                string[] branches = { "v0.26", "v0.25", "v0.21", "master" };
                foreach (var branch in branches)
                {
                    try
                    {
                        string url = $"https://githubusercontent.com{repoSlug}/{branch}/masterlist.yaml";
                        string downloaded = await SharedHttp.GetStringAsync(url);
                        if (!string.IsNullOrWhiteSpace(downloaded) && downloaded.Contains("plugins:", StringComparison.OrdinalIgnoreCase))
                        {
                            yamlContent = downloaded;
                            await File.WriteAllTextAsync(cacheFile, yamlContent);
                            usedOnline = true;
                            break;
                        }
                    }
                    catch { }
                }
            }
            else
            {
                yamlContent = await File.ReadAllTextAsync(cacheFile);
            }
        }
        catch
        {
            if (File.Exists(cacheFile))
                yamlContent = await File.ReadAllTextAsync(cacheFile);
        }

        if (string.IsNullOrEmpty(yamlContent)) return (map, false);

        string? currentPlugin = null;
        foreach (var rawLine in yamlContent.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.StartsWith("- name:", StringComparison.OrdinalIgnoreCase))
            {
                string val = line.Substring(7).Trim().Trim('\'', '"');
                currentPlugin = (val.EndsWith(".esp", StringComparison.OrdinalIgnoreCase) ||
                                 val.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) ||
                                 val.EndsWith(".esl", StringComparison.OrdinalIgnoreCase))
                    ? val
                    : null;
            }
            else if (currentPlugin != null && line.StartsWith("group:", StringComparison.OrdinalIgnoreCase))
            {
                string grp = line.Substring(6).Trim().Trim('\'', '"');
                if (!string.IsNullOrEmpty(grp))
                    map[currentPlugin] = grp;
            }
        }

        return (map, usedOnline);
    }
}
