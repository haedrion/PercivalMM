using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace PercivalMM.Core.Services
{
    public class FomodFileMapping
    {
        public string Source { get; set; } = string.Empty;
        public string Destination { get; set; } = string.Empty;
        public bool IsFolder { get; set; }
        public int Priority { get; set; }
    }

    public class FomodFlagCondition
    {
        public string FlagName { get; set; } = string.Empty;
        public string FlagValue { get; set; } = string.Empty;
    }

    public class FomodPluginOption
    {
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string? ImageRelativePath { get; set; }
        public string TypeName { get; set; } = "Optional"; // Required, Recommended, Optional, NotUsable, CouldBeUsable
        public bool IsSelected { get; set; }
        public bool IsEnabled { get; set; } = true;
        public List<FomodFileMapping> Files { get; } = new();
        public List<FomodFlagCondition> ConditionFlags { get; } = new();
    }

    public class FomodOptionGroup
    {
        public string Name { get; set; } = string.Empty;
        public string Type { get; set; } = "SelectAny"; // SelectExactlyOne, SelectAtMostOne, SelectAtLeastOne, SelectAny, SelectAll
        public List<FomodPluginOption> Options { get; } = new();
    }

public class FomodInstallStep
{
    public string Name { get; set; } = string.Empty;
    public bool VisibleUseOr { get; set; }
    public List<FomodFlagCondition> VisibleConditions { get; } = new();
    public List<FomodOptionGroup> Groups { get; } = new();
}

    public class FomodConditionalPattern
    {
        public List<FomodFlagCondition> Conditions { get; } = new();
        public List<FomodFileMapping> Files { get; } = new();
    }

    public class FomodPackageConfig
    {
        public string ModuleName { get; set; } = string.Empty;
        public string ExtractedRootDir { get; set; } = string.Empty;
        public string FomodRootDir { get; set; } = string.Empty;
        public string? ModVersion { get; set; }
        public string? ModWebsite { get; set; }
        public int? NexusModId { get; set; }
        public List<FomodFileMapping> RequiredFiles { get; } = new();
        public List<FomodInstallStep> Steps { get; } = new();
        public List<FomodConditionalPattern> ConditionalPatterns { get; } = new();
    }

    public static class FomodParserService
    {
        public static FomodPackageConfig? TryParseFomod(string extractedDir, string fallbackModName)
        {
            string? moduleConfigPath = FindFileCaseInsensitive(extractedDir, "ModuleConfig.xml");
            if (string.IsNullOrEmpty(moduleConfigPath) || !File.Exists(moduleConfigPath))
                return null;

            string fomodDir = Path.GetDirectoryName(moduleConfigPath)!;
            // If ModuleConfig.xml is inside a "fomod" subfolder, the content root is its parent
            string contentRoot = Path.GetFileName(fomodDir).Equals("fomod", StringComparison.OrdinalIgnoreCase)
                ? (Directory.GetParent(fomodDir)?.FullName ?? extractedDir)
                : extractedDir;

                        XDocument doc;
            try
            {
                string rawXml = File.ReadAllText(moduleConfigPath).TrimStart('\uFEFF', '\u200B', ' ', '\t', '\r', '\n');
                // Strip encoding="..." attribute from <?xml ...?> header so UTF-16 declarations on UTF-8 files parse cleanly
                if (rawXml.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
                {
                    int endDecl = rawXml.IndexOf("?>", StringComparison.Ordinal);
                    if (endDecl > 0)
                        rawXml = rawXml.Substring(endDecl + 2).TrimStart();
                }
                doc = XDocument.Parse(rawXml);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ [FOMOD XML Error] Failed parsing '{moduleConfigPath}': {ex.Message}");
                return null;
            }

            var root = doc.Root;
            if (root == null) return null;

            var config = new FomodPackageConfig
            {
                ModuleName = root.Element("moduleName")?.Value?.Trim() is { Length: > 0 } mName ? mName : fallbackModName,
                ExtractedRootDir = contentRoot,
                FomodRootDir = fomodDir
            };

            // Also check info.xml for prettier display name if moduleName was generic
            string? infoXmlPath = FindFileCaseInsensitive(fomodDir, "info.xml");
            if (!string.IsNullOrEmpty(infoXmlPath))
            {
                try
                {
                    var infoDoc = XDocument.Load(infoXmlPath);
                    var infoRoot = infoDoc.Root;
                    string? infoName = infoRoot?.Element("Name")?.Value?.Trim();
                    if (!string.IsNullOrEmpty(infoName) && string.IsNullOrWhiteSpace(root.Element("moduleName")?.Value))
                        config.ModuleName = infoName;

                    string? infoVer = infoRoot?.Element("Version")?.Value?.Trim();
                    if (!string.IsNullOrEmpty(infoVer))
                        config.ModVersion = infoVer;

                    string? infoWeb = infoRoot?.Element("Website")?.Value?.Trim();
                    if (!string.IsNullOrEmpty(infoWeb))
                        config.ModWebsite = infoWeb;

                    string? infoId = infoRoot?.Element("Id")?.Value?.Trim();
                    if (!string.IsNullOrEmpty(infoId) && int.TryParse(infoId, out int parsedInfoId) && parsedInfoId > 0)
                        config.NexusModId = parsedInfoId;
                }
                catch { }
            }

            // 1. Required Install Files
            var reqFilesEl = root.Element("requiredInstallFiles");
            if (reqFilesEl != null)
                config.RequiredFiles.AddRange(ParseFileMappings(reqFilesEl));

            // 2. Install Steps
            var stepsEl = root.Element("installSteps");
            if (stepsEl != null)
            {
                foreach (var stepEl in stepsEl.Elements("installStep"))
                {
                    var step = new FomodInstallStep
                    {
                        Name = stepEl.Attribute("name")?.Value?.Trim() ?? "Installation Options"
                    };

                    var visibleEl = stepEl.Element("visible");
                    if (visibleEl != null)
                        step.VisibleConditions.AddRange(ParseFlagConditions(visibleEl));

                    var groupsEl = stepEl.Element("optionalFileGroups");
                    if (groupsEl != null)
                    {
                        foreach (var groupEl in groupsEl.Elements("group"))
                        {
                            var group = new FomodOptionGroup
                            {
                                Name = groupEl.Attribute("name")?.Value?.Trim() ?? "Options",
                                Type = groupEl.Attribute("type")?.Value?.Trim() ?? "SelectAny"
                            };

                            var pluginsEl = groupEl.Element("plugins");
                            if (pluginsEl != null)
                            {
                                foreach (var pluginEl in pluginsEl.Elements("plugin"))
                                {
                                    var opt = ParsePluginOption(pluginEl);
                                    group.Options.Add(opt);
                                }
                            }

                            ApplyDefaultGroupSelections(group);
                            step.Groups.Add(group);
                        }
                    }

                    config.Steps.Add(step);
                }
            }

            // 3. Conditional File Installs
            var condInstallsEl = root.Element("conditionalFileInstalls")?.Element("patterns");
            if (condInstallsEl != null)
            {
                foreach (var patEl in condInstallsEl.Elements("pattern"))
                {
                    var pattern = new FomodConditionalPattern();
                    var depsEl = patEl.Element("dependencies");
                    if (depsEl != null)
                        pattern.Conditions.AddRange(ParseFlagConditions(depsEl));

                    var filesEl = patEl.Element("files");
                    if (filesEl != null)
                        pattern.Files.AddRange(ParseFileMappings(filesEl));

                    config.ConditionalPatterns.Add(pattern);
                }
            }

            return config;
        }
        public static Dictionary<string, string> EvaluateActiveFlags(FomodPackageConfig config)
        {
            var flags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var step in config.Steps)
            {
                if (!IsStepVisible(step, flags)) continue;
                foreach (var group in step.Groups)
                {
                    foreach (var opt in group.Options.Where(o => o.IsSelected))
                    {
                        foreach (var f in opt.ConditionFlags)
                            flags[f.FlagName] = f.FlagValue;
                    }
                }
            }
            return flags;
        }

        public static bool IsStepVisible(FomodInstallStep step, Dictionary<string, string> activeFlags)
        {
            if (step.VisibleConditions.Count == 0) return true;
            bool Check(FomodFlagCondition c) =>
                activeFlags.TryGetValue(c.FlagName, out var val) &&
                val.Equals(c.FlagValue, StringComparison.OrdinalIgnoreCase);

            return step.VisibleUseOr
                ? step.VisibleConditions.Any(Check)
                : step.VisibleConditions.All(Check);
        }

        public static void ApplyRecommendedPreset(FomodPackageConfig config)
        {
            foreach (var step in config.Steps)
            {
                foreach (var group in step.Groups)
                {
                    foreach (var opt in group.Options)
                        opt.IsSelected = false;

                    ApplyDefaultGroupSelections(group);
                }
            }
        }

        public static int StageSelectedFomodFiles(
            FomodPackageConfig config,
            string targetContainerDir,
            string gameSubfolderPrefix = "Data")
        {
            Directory.CreateDirectory(targetContainerDir);
            var activeFlags = EvaluateActiveFlags(config);

            var allMappings = new List<FomodFileMapping>();
            allMappings.AddRange(config.RequiredFiles);

            foreach (var step in config.Steps)
            {
                if (!IsStepVisible(step, activeFlags)) continue;
                foreach (var group in step.Groups)
                {
                    foreach (var opt in group.Options.Where(o => o.IsSelected))
                        allMappings.AddRange(opt.Files);
                }
            }

            foreach (var pattern in config.ConditionalPatterns)
            {
                bool matches = pattern.Conditions.All(c =>
                    activeFlags.TryGetValue(c.FlagName, out var val) &&
                    val.Equals(c.FlagValue, StringComparison.OrdinalIgnoreCase));

                if (matches)
                    allMappings.AddRange(pattern.Files);
            }

            int copiedFiles = 0;
            foreach (var map in allMappings.OrderBy(m => m.Priority))
            {
                string srcRel = NormalizeSlashes(map.Source);
                string dstRel = NormalizeSlashes(map.Destination);

                string? resolvedSource = ResolveCaseInsensitiveDiskEntry(config.ExtractedRootDir, srcRel);
                if (string.IsNullOrEmpty(resolvedSource)) continue;

                // Ensure destination sits inside the game's expected layout (e.g. Data/ for Bethesda/Starfield games)
                string cleanDest = dstRel;
                if (!string.IsNullOrWhiteSpace(gameSubfolderPrefix) &&
                    !cleanDest.Equals(gameSubfolderPrefix, StringComparison.OrdinalIgnoreCase) &&
                    !cleanDest.StartsWith(gameSubfolderPrefix + "/", StringComparison.OrdinalIgnoreCase))
                {
                    cleanDest = string.IsNullOrEmpty(cleanDest)
                        ? gameSubfolderPrefix
                        : $"{gameSubfolderPrefix}/{cleanDest}";
                }

                string destFullPath = string.IsNullOrEmpty(cleanDest)
                    ? targetContainerDir
                    : Path.Combine(targetContainerDir, cleanDest.Replace('/', Path.DirectorySeparatorChar));

                if (map.IsFolder || Directory.Exists(resolvedSource))
                {
                    if (!Directory.Exists(resolvedSource)) continue;
                    Directory.CreateDirectory(destFullPath);

                    foreach (var file in Directory.GetFiles(resolvedSource, "*", SearchOption.AllDirectories))
                    {
                        string rel = Path.GetRelativePath(resolvedSource, file);
                        // Lowercase intermediate directories for Linux case-sensitivity consistency
                        string normalizedRel = NormalizeRelativePathForLinux(rel);
                        string outFile = Path.Combine(destFullPath, normalizedRel);
                        Directory.CreateDirectory(Path.GetDirectoryName(outFile)!);
                        File.Copy(file, outFile, overwrite: true);
                        copiedFiles++;
                    }
                }
                else if (File.Exists(resolvedSource))
                {
                    // If destination points to a directory (or ends with /), append source filename
                    if (dstRel.EndsWith("/") || string.IsNullOrEmpty(dstRel) || Directory.Exists(destFullPath))
                    {
                        destFullPath = Path.Combine(destFullPath, Path.GetFileName(resolvedSource));
                    }
                    else
                    {
                        string? parentDir = Path.GetDirectoryName(destFullPath);
                        if (!string.IsNullOrEmpty(parentDir))
                        {
                            string relParent = Path.GetRelativePath(targetContainerDir, parentDir);
                            destFullPath = Path.Combine(targetContainerDir, NormalizeRelativePathForLinux(relParent), Path.GetFileName(destFullPath));
                        }
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(destFullPath)!);
                    File.Copy(resolvedSource, destFullPath, overwrite: true);
                    copiedFiles++;
                }
            }

            return copiedFiles;
        }

        public static string? ResolvePreviewImageFullPath(FomodPackageConfig config, string? imageRelPath)
        {
            if (string.IsNullOrWhiteSpace(imageRelPath)) return null;
            string norm = NormalizeSlashes(imageRelPath);
            return ResolveCaseInsensitiveDiskEntry(config.ExtractedRootDir, norm)
                ?? ResolveCaseInsensitiveDiskEntry(config.FomodRootDir, norm);
        }

        private static FomodPluginOption ParsePluginOption(XElement pluginEl)
        {
            var opt = new FomodPluginOption
            {
                Name = pluginEl.Attribute("name")?.Value?.Trim() ?? "Option",
                Description = pluginEl.Element("description")?.Value?.Trim() ?? string.Empty,
                ImageRelativePath = pluginEl.Element("image")?.Attribute("path")?.Value?.Trim()
            };

            var typeDescriptor = pluginEl.Element("typeDescriptor");
            string? staticType = typeDescriptor?.Element("type")?.Attribute("name")?.Value?.Trim();
            string? defaultDepType = typeDescriptor?.Element("dependencyType")?.Element("defaultType")?.Attribute("name")?.Value?.Trim();
            opt.TypeName = staticType ?? defaultDepType ?? "Optional";

            if (opt.TypeName.Equals("NotUsable", StringComparison.OrdinalIgnoreCase))
                opt.IsEnabled = false;

            var filesEl = pluginEl.Element("files");
            if (filesEl != null)
                opt.Files.AddRange(ParseFileMappings(filesEl));

            var flagsEl = pluginEl.Element("conditionFlags");
            if (flagsEl != null)
            {
                foreach (var flagEl in flagsEl.Elements("flag"))
                {
                    string fName = flagEl.Attribute("name")?.Value?.Trim() ?? string.Empty;
                    string fVal = flagEl.Value?.Trim() ?? string.Empty;
                    if (!string.IsNullOrEmpty(fName))
                        opt.ConditionFlags.Add(new FomodFlagCondition { FlagName = fName, FlagValue = fVal });
                }
            }

            return opt;
        }

        private static void ApplyDefaultGroupSelections(FomodOptionGroup group)
        {
            if (group.Options.Count == 0) return;

            if (group.Type.Equals("SelectAll", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var o in group.Options.Where(o => o.IsEnabled)) o.IsSelected = true;
                return;
            }

            foreach (var o in group.Options.Where(o => o.IsEnabled &&
                (o.TypeName.Equals("Required", StringComparison.OrdinalIgnoreCase) ||
                 o.TypeName.Equals("Recommended", StringComparison.OrdinalIgnoreCase))))
            {
                o.IsSelected = true;
                if (group.Type.Equals("SelectExactlyOne", StringComparison.OrdinalIgnoreCase) ||
                    group.Type.Equals("SelectAtMostOne", StringComparison.OrdinalIgnoreCase))
                    return;
            }

            if ((group.Type.Equals("SelectExactlyOne", StringComparison.OrdinalIgnoreCase) ||
                 group.Type.Equals("SelectAtLeastOne", StringComparison.OrdinalIgnoreCase)) &&
                !group.Options.Any(o => o.IsSelected))
            {
                var firstEnabled = group.Options.FirstOrDefault(o => o.IsEnabled);
                if (firstEnabled != null) firstEnabled.IsSelected = true;
            }
        }

                private static List<FomodFileMapping> ParseFileMappings(XElement containerEl)
        {
            var list = new List<FomodFileMapping>();
            foreach (var el in containerEl.Elements())
            {
                bool isFolder = el.Name.LocalName.Equals("folder", StringComparison.OrdinalIgnoreCase);
                bool isFile = el.Name.LocalName.Equals("file", StringComparison.OrdinalIgnoreCase);
                if (!isFolder && !isFile) continue;

                string src = el.Attribute("source")?.Value ?? string.Empty;
                string dst = el.Attribute("destination")?.Value ?? src;
                int prio = int.TryParse(el.Attribute("priority")?.Value, out var p) ? p : 0;

                list.Add(new FomodFileMapping
                {
                    Source = src,
                    Destination = dst,
                    IsFolder = isFolder,
                    Priority = prio
                });
            }
            return list;
        }

                private static List<FomodFlagCondition> ParseFlagConditions(XElement containerEl)
        {
                var list = new List<FomodFlagCondition>();
                foreach (var flagEl in containerEl.Descendants("flagDependency"))
                {
                    string fName = flagEl.Attribute("flag")?.Value?.Trim() ?? string.Empty;
                    string fVal = (flagEl.Attribute("value")?.Value ?? flagEl.Value)?.Trim() ?? string.Empty;
                    if (!string.IsNullOrEmpty(fName))
                        list.Add(new FomodFlagCondition { FlagName = fName, FlagValue = fVal });
                }
            return list;
        }

        private static string NormalizeSlashes(string path) =>
            path.Replace('\\', '/').Trim().TrimStart('/');

        private static string NormalizeRelativePathForLinux(string relPath)
        {
            var parts = relPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length <= 1) return relPath;
            for (int i = 0; i < parts.Length - 1; i++)
                parts[i] = parts[i].ToLowerInvariant();
            return string.Join(Path.DirectorySeparatorChar, parts);
        }

        private static string? FindFileCaseInsensitive(string rootDir, string fileName)
        {
            if (!Directory.Exists(rootDir)) return null;
            return Directory.GetFiles(rootDir, "*", SearchOption.AllDirectories)
                .FirstOrDefault(f => Path.GetFileName(f).Equals(fileName, StringComparison.OrdinalIgnoreCase));
        }

        private static string? ResolveCaseInsensitiveDiskEntry(string rootDir, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return Directory.Exists(rootDir) ? rootDir : null;
            string current = rootDir;
            var segments = NormalizeSlashes(relativePath).Split('/', StringSplitOptions.RemoveEmptyEntries);

            foreach (var seg in segments)
            {
                if (!Directory.Exists(current)) return null;
                string exact = Path.Combine(current, seg);
                if (File.Exists(exact) || Directory.Exists(exact))
                {
                    current = exact;
                    continue;
                }

                var dirMatch = Directory.GetDirectories(current)
                    .FirstOrDefault(d => Path.GetFileName(d).Equals(seg, StringComparison.OrdinalIgnoreCase));
                if (dirMatch != null)
                {
                    current = dirMatch;
                    continue;
                }

                var fileMatch = Directory.GetFiles(current)
                    .FirstOrDefault(f => Path.GetFileName(f).Equals(seg, StringComparison.OrdinalIgnoreCase));
                if (fileMatch != null)
                {
                    current = fileMatch;
                    continue;
                }

                return null;
            }

            return current;
        }
    }
}
