using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using PercivalMM.Core.Games;
using PercivalMM.Core.Models;
using PercivalMM.Core.Services;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace PercivalMM.UI.ViewModels
{
    public class TelemetryLogEntry
    {
        public string Text { get; set; } = string.Empty;
        public string ColorHex { get; set; } = "#a1a1aa";
        public Avalonia.Media.FontWeight Weight { get; set; } = Avalonia.Media.FontWeight.Normal;
    }

    public class MainWindowViewModel : ViewModelBase
    {

        public ObservableCollection<TelemetryLogEntry> TelemetryLogLines { get; } = new()
        {
            new TelemetryLogEntry { Text = "[System Init] Core app modules loaded.", ColorHex = "#a1a1aa" },
            new TelemetryLogEntry { Text = "[System Init] Multi-game profile registry active.", ColorHex = "#4ade80" }
        };

        private string _discoveredGamePathText = "Storage arrays unscanned. Awaiting pipeline initialization command...";
        private string _telemetryLogStreamText = "[System Init] Core app modules loaded.\n[System Init] Multi-game profile registry active.";
        private IGameProfile _selectedGame;

      private List<IGameProfile> _allGames = new();
      public ObservableCollection<IGameProfile> AvailableGames { get; } = new();

      private string _gameSearchFilter = string.Empty;
      public string GameSearchFilter
      {
          get => _gameSearchFilter;
          set
          {
              if (_gameSearchFilter == value) return;
              _gameSearchFilter = value;
              RaisePropertyChanged();
              ApplyGameSearchFilter();
          }
      }

      private void ApplyGameSearchFilter()
      {
          string q = _gameSearchFilter.Trim();
          var filtered = string.IsNullOrEmpty(q)
              ? _allGames
              : _allGames.Where(g =>
                  g.GameName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                  g.SteamAppId.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

          var prev = _selectedGame;
          AvailableGames.Clear();
          foreach (var g in filtered)
              AvailableGames.Add(g);

          if (prev != null && AvailableGames.Contains(prev))
              _selectedGame = prev;
          RaisePropertyChanged(nameof(SelectedGame));
      }
        public ObservableCollection<InstalledModItem> CoreMods { get; } = new();
        public ObservableCollection<InstalledModItem> AssetMods { get; } = new();
        public IEnumerable<InstalledModItem> InstalledMods => CoreMods.Concat(AssetMods);
                public string CoreModCountText
        {
            get
            {
                var mods = CoreMods.Where(m => !m.IsSeparator).ToList();
                int active = mods.Count(m => m.IsEnabled);
                return $"{active} / {mods.Count} active";
            }
        }

        public string AssetModCountText
        {
            get
            {
                var mods = AssetMods.Where(m => !m.IsSeparator).ToList();
                int active = mods.Count(m => m.IsEnabled);
                return $"{active} / {mods.Count} active";
            }
        }

        public string ProtonDllOverrideBadgeText
        {
            get
            {
                var activeRoot = AssetMods.Where(m => !m.IsSeparator && m.IsEnabled).ToList();
                bool hasEnb = activeRoot.Any(m => m.Name.Contains("ENB", StringComparison.OrdinalIgnoreCase) ||
                                                  m.Name.Contains("Pi-CHO", StringComparison.OrdinalIgnoreCase) ||
                                                  m.Name.Contains("Rudy", StringComparison.OrdinalIgnoreCase) ||
                                                  m.Name.Contains("eisVogel", StringComparison.OrdinalIgnoreCase) ||
                                                  m.Name.Contains("Magicka", StringComparison.OrdinalIgnoreCase));
                bool hasReshade = activeRoot.Any(m => m.Name.Contains("ReShade", StringComparison.OrdinalIgnoreCase) ||
                                                      m.Name.Contains("Mizuna", StringComparison.OrdinalIgnoreCase) ||
                                                      m.Name.Contains("LUT", StringComparison.OrdinalIgnoreCase));

                if (hasEnb && hasReshade) return "🐧 Proton DLL: d3d11 + dxgi (n,b)";
                if (hasEnb) return "🐧 Proton DLL: d3d11=n,b";
                if (hasReshade) return "🐧 Proton DLL: dxgi=n,b";
                return activeRoot.Count > 0 ? "🐧 Proton DLL: Auto-Synced" : "🐧 Proton DLL: Vanilla";
            }
        }

        public string TotalModCountText
        {
            get
            {
                var mods = InstalledMods.Where(m => !m.IsSeparator).ToList();
                int active = mods.Count(m => m.IsEnabled);
                return $"📦 {active} / {mods.Count} Mods Active";
            }
        }

        private readonly Dictionary<string, List<string>> _containerInnerFilesIndex = new(StringComparer.OrdinalIgnoreCase);

        private string _modSearchFilter = string.Empty;
        public string ModSearchFilter
        {
            get => _modSearchFilter;
            set
            {
                if (_modSearchFilter == value) return;
                _modSearchFilter = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(HasModSearchFilter));
                ApplyModSearchFilter();
            }
        }

        public bool HasModSearchFilter => !string.IsNullOrWhiteSpace(_modSearchFilter);

        public ICommand ClearModSearchCommand => new RelayCommand(() => ModSearchFilter = string.Empty);

        private List<string> GetOrIndexContainerInnerFiles(InstalledModItem mod)
        {
            if (mod.IsSeparator || string.IsNullOrEmpty(mod.StagingPath) || !Directory.Exists(mod.StagingPath))
                return new List<string>();

            if (_containerInnerFilesIndex.TryGetValue(mod.StagingPath, out var cached))
                return cached;

            var files = new List<string>();
            try
            {
                foreach (var fullPath in Directory.EnumerateFiles(mod.StagingPath, "*", SearchOption.AllDirectories))
                {
                    string name = Path.GetFileName(fullPath);
                    if (name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith(".percival", StringComparison.OrdinalIgnoreCase))
                        continue;

                    files.Add(Path.GetRelativePath(mod.StagingPath, fullPath));
                }
            }
            catch { }

            _containerInnerFilesIndex[mod.StagingPath] = files;
            return files;
        }

        private void ApplyModSearchFilter()
        {
            string q = _modSearchFilter.Trim();
            if (string.IsNullOrEmpty(q))
            {
                RecalculateSectionVisibility(CoreMods);
                return;
            }

            foreach (var item in CoreMods)
            {
                if (item.IsSeparator)
                {
                    item.IsVisibleInGrid = false;
                    continue;
                }

                bool matchesNameOrId =
                    item.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    (item.NexusModId.HasValue && item.NexusModId.Value.ToString().Contains(q, StringComparison.OrdinalIgnoreCase));

                bool matchesInnerFile = !matchesNameOrId &&
                    GetOrIndexContainerInnerFiles(item).Any(rel => rel.Contains(q, StringComparison.OrdinalIgnoreCase));

                item.IsVisibleInGrid = matchesNameOrId || matchesInnerFile;
            }
        }

        private int _rigLoadPercent = 12;
        public int RigLoadPercent
        {
            get => _rigLoadPercent;
            set { _rigLoadPercent = value; RaisePropertyChanged(); RaisePropertyChanged(nameof(RigLoadHeaderText)); RaisePropertyChanged(nameof(RigLoadBarWidth)); }
        }

        private string _rigLoadTierLabel = "SMOOTH";
        public string RigLoadTierLabel
        {
            get => _rigLoadTierLabel;
            set { _rigLoadTierLabel = value; RaisePropertyChanged(); RaisePropertyChanged(nameof(RigLoadHeaderText)); }
        }

        private string _rigLoadColorHex = "#4ADE80";
        public string RigLoadColorHex
        {
            get => _rigLoadColorHex;
            set { _rigLoadColorHex = value; RaisePropertyChanged(); }
        }

        private string _rigLoadBadgeBgHex = "#12261C";
        public string RigLoadBadgeBgHex
        {
            get => _rigLoadBadgeBgHex;
            set { _rigLoadBadgeBgHex = value; RaisePropertyChanged(); }
        }

        private string _rigLoadSubtitleText = "Scanning rig headroom...";
        public string RigLoadSubtitleText
        {
            get => _rigLoadSubtitleText;
            set { _rigLoadSubtitleText = value; RaisePropertyChanged(); }
        }

        private string _rigLoadTooltipText = "Calculating hardware headroom...";
        public string RigLoadTooltipText
        {
            get => _rigLoadTooltipText;
            set { _rigLoadTooltipText = value; RaisePropertyChanged(); }
        }

        private double _rigVramBarWidth = 10;
        public double RigVramBarWidth
        {
            get => _rigVramBarWidth;
            set { _rigVramBarWidth = value; RaisePropertyChanged(); }
        }

        private double _rigDrawBarWidth = 10;
        public double RigDrawBarWidth
        {
            get => _rigDrawBarWidth;
            set { _rigDrawBarWidth = value; RaisePropertyChanged(); }
        }

        private double _rigSlotBarWidth = 10;
        public double RigSlotBarWidth
        {
            get => _rigSlotBarWidth;
            set { _rigSlotBarWidth = value; RaisePropertyChanged(); }
        }

        private string _rigVramColorHex = "#4ADE80";
        public string RigVramColorHex
        {
            get => _rigVramColorHex;
            set { _rigVramColorHex = value; RaisePropertyChanged(); }
        }

        private string _rigDrawColorHex = "#4ADE80";
        public string RigDrawColorHex
        {
            get => _rigDrawColorHex;
            set { _rigDrawColorHex = value; RaisePropertyChanged(); }
        }

        private string _rigSlotColorHex = "#4ADE80";
        public string RigSlotColorHex
        {
            get => _rigSlotColorHex;
            set { _rigSlotColorHex = value; RaisePropertyChanged(); }
        }

        public string RigLoadHeaderText => $"⚔️ RIG LOAD: {RigLoadPercent}% • {RigLoadTierLabel}";
        public double RigLoadBarWidth => Math.Clamp((RigLoadPercent / 100.0) * 244.0, 6.0, 244.0);

        private static string GetSubBarColorHex(int pct) =>
            pct <= 65 ? "#4ADE80" : (pct <= 85 ? "#FBBF24" : "#EF4444");

        private void RefreshRigLoadGauge()
        {
            var est = SystemLoadEstimatorService.ComputeRigLoad(
                CoreMods,
                AssetMods,
                SelectedGame?.SteamAppId ?? "489830");

            RigLoadPercent = est.OverallPercent;
            RigLoadTierLabel = est.TierLabel;
            RigLoadColorHex = est.PrimaryColorHex;
            RigLoadBadgeBgHex = est.BadgeBackgroundHex;
            RigLoadSubtitleText = est.SubtitleText;
            RigLoadTooltipText = est.DetailedTooltip;

            RigVramBarWidth = Math.Clamp((est.VramPercent / 100.0) * 36.0, 4.0, 36.0);
            RigDrawBarWidth = Math.Clamp((est.DrawCallPercent / 100.0) * 36.0, 4.0, 36.0);
            RigSlotBarWidth = Math.Clamp((est.PluginSlotPercent / 100.0) * 36.0, 4.0, 36.0);

            RigVramColorHex = GetSubBarColorHex(est.VramPercent);
            RigDrawColorHex = GetSubBarColorHex(est.DrawCallPercent);
            RigSlotColorHex = GetSubBarColorHex(est.PluginSlotPercent);
        }

        private void RaiseModCountsChanged()
        {
            RaisePropertyChanged(nameof(CoreModCountText));
            RaisePropertyChanged(nameof(AssetModCountText));
            RaisePropertyChanged(nameof(TotalModCountText));
            RaisePropertyChanged(nameof(ProtonDllOverrideBadgeText));
            RefreshRigLoadGauge();
        }

        public async Task ImportRootEnbOrReshadeFromPathAsync(string archivePath)
        {
            if (!Directory.Exists(DiscoveredGamePathText)) return;

            BeginLoading();
            try
            {
                var (success, msg) = await ProtonEnbService.ImportRootEnbOrReshadeArchiveAsync(
                    archivePath,
                    DiscoveredGamePathText,
                    SelectedGame.GameName);

                Log(msg);
                if (success)
                {
                    ModContainerService.InvalidateContainerCache();
                    RefreshInstalledModsGrid();
                    AutoSaveSelectedProfile();
                }
            }
            finally
            {
                EndLoading();
            }
        }

        public void DisableAllRootPresets()
        {
            int disabled = 0;
            foreach (var rootMod in AssetMods.Where(m => !m.IsSeparator && m.IsEnabled))
            {
                rootMod.IsEnabled = false;
                disabled++;
                if (!string.IsNullOrEmpty(rootMod.StagingPath))
                {
                    var manifest = ModContainerService.LoadManifest(rootMod.StagingPath);
                    if (manifest != null)
                    {
                        manifest.IsEnabled = false;
                        ModContainerService.SaveManifest(rootMod.StagingPath, manifest);
                    }
                }
            }

            RaiseModCountsChanged();
            ScheduleSyncAndSave();
            Log(disabled > 0
                ? $"⬜ [Root Manager] Disabled {disabled} active ENB/ReShade layer(s) — reverted to Vanilla Root."
                : "⬜ [Root Manager] Root is already clean (0 active ENB/ReShade layers).");
        }
        public ObservableCollection<ProtonToolEntry> DetectedProtonTools { get; } = new();

        private ProtonToolEntry? _selectedProtonTool;
        public ProtonToolEntry? SelectedProtonTool
        {
            get => _selectedProtonTool;
            set { _selectedProtonTool = value; RaisePropertyChanged(); }
        }

        private bool _isRunningProtonTool;
        public bool IsRunningProtonTool
        {
            get => _isRunningProtonTool;
            set { _isRunningProtonTool = value; RaisePropertyChanged(); }
        }

        public ICommand RunSelectedProtonToolCommand { get; }
        public ICommand RemoveSelectedProtonToolCommand { get; }

        private readonly ProfileService _profileService = new();
        private System.Threading.CancellationTokenSource? _conflictCts;
        private System.Threading.CancellationTokenSource? _syncSaveCts;
        private readonly object _syncLock = new();
        public ObservableCollection<PlaythroughProfile> Profiles { get; } = new();
        private bool _isRefreshingProfiles;
        private string? _activeProfileName;
        private PlaythroughProfile? _selectedProfile;
        public PlaythroughProfile? SelectedProfile
        {
            get => _selectedProfile;
            set
            {
                if (_isRefreshingProfiles || value == null) return;
                if (_selectedProfile == value) return;
                string? previousName = _activeProfileName;
                _selectedProfile = value;
                RaisePropertyChanged();
                ApplySelectedProfile(value, previousName);
                _activeProfileName = value.Name;
                SaveLastActiveProfileName(value.Name);
            }
        }

        private void SaveLastActiveProfileName(string profileName)
        {
            if (string.IsNullOrWhiteSpace(DiscoveredGamePathText) || !Directory.Exists(DiscoveredGamePathText))
                return;

            try
            {
                string stagingDir = Path.Combine(DiscoveredGamePathText, ".percival_staging");
                Directory.CreateDirectory(stagingDir);
                File.WriteAllText(Path.Combine(stagingDir, "last_profile.txt"), profileName.Trim());
            }
            catch { }
        }

        private string? LoadLastActiveProfileName()
        {
            if (string.IsNullOrWhiteSpace(DiscoveredGamePathText))
                return null;

            try
            {
                string file = Path.Combine(DiscoveredGamePathText, ".percival_staging", "last_profile.txt");
                if (File.Exists(file))
                {
                    string saved = File.ReadAllText(file).Trim();
                    if (!string.IsNullOrWhiteSpace(saved))
                        return saved;
                }
            }
            catch { }

            return null;
        }

        private string _newProfileName = string.Empty;
        public string NewProfileName
        {
            get => _newProfileName;
            set
            {
                if (_newProfileName == value) return;
                _newProfileName = value;
                RaisePropertyChanged();
            }
        }

        private static string GetLastGameFilePath() => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PercivalMM", "last_game.txt");

        public IGameProfile SelectedGame
        {
            get => _selectedGame;
            set
            {
                if (_selectedGame != value && value != null)
                {
                    _selectedGame = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(LaunchButtonText));
                    RaisePropertyChanged(nameof(ActiveGameBanner));

                    try
                    {
                        string file = GetLastGameFilePath();
                        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                        File.WriteAllText(file, value.SteamAppId);
                    }
                    catch { }

                    ExecuteLiveStorageDriveScan();
                }
            }
        }

        private GameDefinition? ActiveGameDef => SelectedGame as GameDefinition;

        public string LaunchButtonText => ActiveGameDef?.LaunchButtonLabel ?? "⚔️ Launch Game";

        public Bitmap? ActiveGameBanner
        {
            get
            {
                string fileName = ActiveGameDef?.BannerFileName ?? "witcher3.png";

                try
                {
                    var uri = new Uri($"avares://PercivalMM.UI/Assets/Banners/{fileName}");
                    if (AssetLoader.Exists(uri))
                    {
                        return new Bitmap(AssetLoader.Open(uri));
                    }
                }
                catch { }

                return null;
            }
        }
        public string DiscoveredGamePathText
        {
            get => _discoveredGamePathText;
            set { _discoveredGamePathText = value; RaisePropertyChanged(); }
        }

        public string TelemetryLogStreamText
        {
            get => _telemetryLogStreamText;
            set
            {
                if (_telemetryLogStreamText == value) return;
                _telemetryLogStreamText = value;
                RaisePropertyChanged();
                RebuildTelemetryLogLines(value);
            }
        }

        private void RebuildTelemetryLogLines(string fullText)
        {
            TelemetryLogLines.Clear();
            if (string.IsNullOrEmpty(fullText)) return;

            foreach (var rawLine in fullText.Split('\n'))
            {
                string line = rawLine.TrimEnd('\r');
                if (string.IsNullOrWhiteSpace(line)) continue;

                var (color, weight) = ClassifyTelemetryLine(line);
                TelemetryLogLines.Add(new TelemetryLogEntry
                {
                    Text = line,
                    ColorHex = color,
                    Weight = weight
                });
            }
        }

        private static (string ColorHex, Avalonia.Media.FontWeight Weight) ClassifyTelemetryLine(string line)
        {
            if (line.Contains("[CTD Guard]", StringComparison.OrdinalIgnoreCase))
            {
                return ("#fbbf24", Avalonia.Media.FontWeight.SemiBold);
            }

            if (line.Contains("❌") ||
                line.Contains("🚨") ||
                line.Contains("ERROR", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("CTD", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("missing/disabled master", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("requires missing", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("failed", StringComparison.OrdinalIgnoreCase))
            {
                return ("#f87171", Avalonia.Media.FontWeight.SemiBold);
            }

            if (line.Contains("⚠️") ||
                line.Contains("WARN", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Skipped", StringComparison.OrdinalIgnoreCase))
            {
                return ("#fbbf24", Avalonia.Media.FontWeight.Normal);
            }

            if (line.Contains("✅") ||
                line.Contains("🎉") ||
                line.Contains("Multi-game profile registry active.", StringComparison.Ordinal))
            {
                return ("#4ade80", Avalonia.Media.FontWeight.Normal);
            }

            if (line.Contains("🧬") ||
                line.Contains("🛠️") ||
                line.Contains("👗") ||
                line.Contains("🪄"))
            {
                return ("#38bdf8", Avalonia.Media.FontWeight.Normal);
            }

            return ("#a1a1aa", Avalonia.Media.FontWeight.Normal);
        }
        private bool _isTelemetryExpanded;
        public bool IsTelemetryExpanded
        {
            get => _isTelemetryExpanded;
            set
            {
                if (_isTelemetryExpanded == value) return;
                _isTelemetryExpanded = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(TelemetryHeight));
                RaisePropertyChanged(nameof(TelemetryExpandButtonText));
            }
        }

        public double TelemetryHeight => IsTelemetryExpanded ? 360 : 120;
        public string TelemetryExpandButtonText => IsTelemetryExpanded ? "▾ Collapse" : "▴ Expand";

        public ICommand ToggleTelemetryExpandCommand { get; }
        public ICommand ClearTelemetryCommand { get; }
        public ICommand DisableIncompatibleModsCommand { get; }

        private int _incompatibleModCount;
        public int IncompatibleModCount
        {
            get => _incompatibleModCount;
            set
            {
                if (_incompatibleModCount != value)
                {
                    _incompatibleModCount = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(HasIncompatibleMods));
                    RaisePropertyChanged(nameof(DisableIncompatibleButtonText));
                }
            }
        }

        public bool HasIncompatibleMods => IncompatibleModCount > 0;
        public string DisableIncompatibleButtonText => $"🛑 Disable Incompatible ({IncompatibleModCount})";
        public ICommand TriggerSSDScanCommand { get; }
        public ICommand ToggleModCommand { get; }
        public ICommand ToggleBatchSelectCommand { get; }
        public ICommand ClearBatchSelectionCommand { get; }
        public ICommand MoveModUpCommand { get; }
        public ICommand MoveModDownCommand { get; }

        public int BatchSelectedCount => CoreMods.Count(m => !m.IsSeparator && m.IsBatchSelected);
        public bool HasBatchSelection => BatchSelectedCount > 0;
        public string BatchMoveButtonText => $"📦 Move Selected ({BatchSelectedCount}) ▾";

        public void NotifyBatchSelectionChanged()
        {
            RaisePropertyChanged(nameof(BatchSelectedCount));
            RaisePropertyChanged(nameof(HasBatchSelection));
            RaisePropertyChanged(nameof(BatchMoveButtonText));
        }

        public void ClearBatchSelection()
        {
            foreach (var m in CoreMods)
                m.IsBatchSelected = false;
            NotifyBatchSelectionChanged();
        }
        public ICommand DeleteModCommand { get; }
        public ICommand LaunchGameCommand { get; }
        public ICommand SwitchModTierCommand { get; }
        public ICommand SaveProfileCommand { get; }
        public ICommand RenameProfileCommand { get; }
        public ICommand CloneProfileCommand { get; }
        public ICommand DeleteProfileCommand { get; }
        public ICommand AddCoreSeparatorCommand { get; }
        public ICommand AddBethesdaSectionsCommand { get; }
        public ICommand ToggleSeparatorCollapseCommand { get; }
        public ICommand ToggleSectionModsCommand { get; }
        public ICommand EnableAllSectionModsCommand { get; }
        public ICommand DisableAllSectionModsCommand { get; }
        public ICommand CycleSeparatorLevelCommand { get; }
        public ICommand ToggleSeparatorEditCommand { get; }
        public ICommand SaveSeparatorStyleCommand { get; }
        public ICommand OpenModPageCommand { get; }
        public ICommand CheckUpdatesCommand { get; }
        public ICommand AutoOrganizeCoreModsCommand { get; }
        public ICommand SortPluginsWithLootCommand { get; }
        public Func<bool, int, string, Task<bool>>? ConfirmBulkToggleAsync { get; set; }

        private Dictionary<string, bool>? _lastBulkToggleSnapshot;
        public bool CanUndoBulkToggle => _lastBulkToggleSnapshot != null && _lastBulkToggleSnapshot.Count > 0;
        public ICommand UndoBulkToggleCommand { get; }
        public ICommand ActivateAllCoreModsCommand { get; }
        public ICommand DeactivateAllCoreModsCommand { get; }
        public ICommand DisableAllRootPresetsCommand { get; }
        public ICommand AlignModVersionsCommand { get; }
        public ICommand SwitchRuntimeVersionCommand { get; }
        public ICommand ToggleSteamUpdateLockCommand { get; }
        private bool _isCheckingUpdates;
        public bool IsCheckingUpdates
        {
            get => _isCheckingUpdates;
            set { _isCheckingUpdates = value; RaisePropertyChanged(); }
        }
        private int _activeLoadingCount;
        public bool IsGrailLoading => _activeLoadingCount > 0;

        private int _activeDownloadCount;
        public bool IsGrailDownloading => _activeDownloadCount > 0;

        public void BeginLoading()
        {
            _activeLoadingCount++;
            RaisePropertyChanged(nameof(IsGrailLoading));
        }

        public void EndLoading()
        {
            if (_activeLoadingCount > 0) _activeLoadingCount--;
            RaisePropertyChanged(nameof(IsGrailLoading));
        }

        public void BeginDownload()
        {
            _activeDownloadCount++;
            RaisePropertyChanged(nameof(IsGrailDownloading));
        }

        public void EndDownload()
        {
            if (_activeDownloadCount > 0) _activeDownloadCount--;
            RaisePropertyChanged(nameof(IsGrailDownloading));
        }

        private string _nexusApiKey = NxmHandlerService.LoadApiKey();
        public string NexusApiKey
        {
            get => _nexusApiKey;
            set
            {
                if (_nexusApiKey == value) return;
                _nexusApiKey = value;
                RaisePropertyChanged();
                NxmHandlerService.SaveApiKey(value);
            }
        }

        private bool _isNxmRegistered = NxmHandlerService.IsLinuxNxmHandlerRegistered();
        public string NxmHandlerButtonText => _isNxmRegistered ? "🔌 Unregister nxm://" : "🔗 Register nxm://";

        public ICommand ToggleNxmHandlerCommand { get; }
        private string _nexusAccountStatus = string.IsNullOrWhiteSpace(NxmHandlerService.LoadApiKey())
            ? "Not linked"
            : "API Key saved";
        public string NexusAccountStatus
        {
            get => _nexusAccountStatus;
            set { _nexusAccountStatus = value; RaisePropertyChanged(); }
        }

        public ICommand AuthorizeNexusCommand { get; }
        private bool _autoAlignModVersions = true;
        public bool AutoAlignModVersions
        {
            get => _autoAlignModVersions;
            set
            {
                if (_autoAlignModVersions == value) return;
                _autoAlignModVersions = value;
                RaisePropertyChanged();
                Log($"🔄 [Version Aligner] Auto-align mod versions {(value ? "ENABLED" : "DISABLED")}.");
                SyncActiveGameConfig();
            }
        }

        public MainWindowViewModel()
        {
            _allGames = GameRegistryService.LoadGames()
                .OrderBy(g => g.GameName, StringComparer.OrdinalIgnoreCase)
                .Cast<IGameProfile>()
                .ToList();

            foreach (var game in _allGames)
                AvailableGames.Add(game);

            string lastGameFile = GetLastGameFilePath();
            string? savedAppId = File.Exists(lastGameFile) ? File.ReadAllText(lastGameFile).Trim() : null;
            _selectedGame = (!string.IsNullOrEmpty(savedAppId)
                ? AvailableGames.FirstOrDefault(g => g.SteamAppId == savedAppId)
                : null) ?? AvailableGames[0];

            TriggerSSDScanCommand = new RelayCommand(ExecuteLiveStorageDriveScan);
            ToggleModCommand = new RelayCommand<InstalledModItem>(ExecuteToggleMod);
            ToggleBatchSelectCommand = new RelayCommand<InstalledModItem>(_ => NotifyBatchSelectionChanged());
            ClearBatchSelectionCommand = new RelayCommand(ClearBatchSelection);
            MoveModUpCommand = new RelayCommand<InstalledModItem>(mod => MoveModPriority(mod, -1));
            MoveModDownCommand = new RelayCommand<InstalledModItem>(mod => MoveModPriority(mod, 1));
            DeleteModCommand = new RelayCommand<InstalledModItem>(ExecuteDeleteMod);
            LaunchGameCommand = new RelayCommand(ExecuteLaunchGame);
            SwitchModTierCommand = new RelayCommand<InstalledModItem>(ExecuteSwitchModTier);
            SaveProfileCommand = new RelayCommand(SaveCurrentProfile);
            RenameProfileCommand = new RelayCommand(RenameSelectedProfile);
            CloneProfileCommand = new RelayCommand(CloneSelectedProfile);
            DeleteProfileCommand = new RelayCommand(DeleteSelectedProfile);
            AddCoreSeparatorCommand = new RelayCommand(ExecuteAddCoreSeparator);
            AddBethesdaSectionsCommand = new RelayCommand(ExecuteAddBethesdaSections);
            ToggleSeparatorCollapseCommand = new RelayCommand<InstalledModItem>(ExecuteToggleSeparatorCollapse);
            ToggleSectionModsCommand = new RelayCommand<InstalledModItem>(ExecuteToggleSectionMods);
            EnableAllSectionModsCommand = new RelayCommand<InstalledModItem>(sep => ExecuteSetAllSectionMods(sep, true));
            DisableAllSectionModsCommand = new RelayCommand<InstalledModItem>(sep => ExecuteSetAllSectionMods(sep, false));
            CycleSeparatorLevelCommand = new RelayCommand<InstalledModItem>(ExecuteCycleSeparatorLevel);
            ToggleSeparatorEditCommand = new RelayCommand<InstalledModItem>(ExecuteToggleSeparatorEdit);
            SaveSeparatorStyleCommand = new RelayCommand<InstalledModItem>(SaveSeparatorStyle);
            OpenModPageCommand = new RelayCommand<InstalledModItem>(ExecuteOpenModPage);
            CheckUpdatesCommand = new RelayCommand(async () => await ExecuteCheckUpdatesAsync());
            AutoOrganizeCoreModsCommand = new RelayCommand(async () => await ExecuteAutoOrganizeCoreModsAsync());
            SortPluginsWithLootCommand = new RelayCommand(async () => await ExecuteSortPluginsWithLootAsync());
            UndoBulkToggleCommand = new RelayCommand(ExecuteUndoBulkToggle);
            ActivateAllCoreModsCommand = new RelayCommand(async () => await ExecuteSetAllCoreModsAsync(true));
            DeactivateAllCoreModsCommand = new RelayCommand(async () => await ExecuteSetAllCoreModsAsync(false));
            DisableAllRootPresetsCommand = new RelayCommand(DisableAllRootPresets);
            AlignModVersionsCommand = new RelayCommand(async () => await ExecuteAlignModVersionsAsync());
            SwitchRuntimeVersionCommand = new RelayCommand(ExecuteSwitchRuntimeVersion);
            ToggleSteamUpdateLockCommand = new RelayCommand(ExecuteToggleSteamUpdateLock);
            ToggleTelemetryExpandCommand = new RelayCommand(() => IsTelemetryExpanded = !IsTelemetryExpanded);
            ClearTelemetryCommand = new RelayCommand(() =>
            {
            TelemetryLogStreamText = "[Telemetry] Log cleared.";
            });
            DisableIncompatibleModsCommand = new RelayCommand(ExecuteDisableIncompatibleMods);

            ToggleNxmHandlerCommand = new RelayCommand(ExecuteToggleNxmHandler);
            AuthorizeNexusCommand = new RelayCommand(async () => await ExecuteAuthorizeNexusAsync());
                        RunSelectedProtonToolCommand = new RelayCommand(async () => await ExecuteRunSelectedProtonToolAsync());
                        RemoveSelectedProtonToolCommand = new RelayCommand(ExecuteRemoveSelectedProtonTool);
                     ModInstaller.PromptFomodWizardAsync = async (fomodConfig) =>
         {
             async Task<bool> ShowWizardOnUiAsync()
             {
                 try
                 {
                     var appLifetime = Avalonia.Application.Current?.ApplicationLifetime
                         as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime;
                     var owner = appLifetime?.MainWindow;

                     var wizard = new Views.FomodWizardWindow(fomodConfig);
                     if (owner != null)
                         await wizard.ShowDialog(owner);
                     else
                         wizard.Show();

                     return wizard.ConfirmedInstall;
                 }
                 catch (Exception ex)
                 {
                     Log($"⚠️ [FOMOD UI Error] {ex.Message}");
                     return false;
                 }
             }

             if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
                 return await ShowWizardOnUiAsync();

             return await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(ShowWizardOnUiAsync);
         };

            if (!string.IsNullOrWhiteSpace(NexusApiKey))
            {
                _ = VerifySavedNexusKeyOnStartupAsync();
            }
            if (OperatingSystem.IsLinux())
            {
                var hw = LinuxHardwareProfileService.DetectHardwareProfile();
                var (totSwap, freeSwap) = LinuxHardwareProfileService.ReadSystemSwapGb();
                Log($"🐧 [Linux Wing] Session: {hw.DisplayServer.ToUpperInvariant()} | RAM: {hw.AvailableRamGb:F1}/{hw.TotalRamGb:F1} GB | Swap: {freeSwap:F1}/{totSwap:F1} GB");
                foreach (var quirk in hw.DetectedQuirks)
                    Log($"   ↳ {quirk}");
            }

            ExecuteLiveStorageDriveScan();
        }

        private bool IsValheimActive => SelectedGame.SteamAppId == "892970";

        private string GetActiveModsDirectory()
        {
            if (ActiveGameDef == null) return Path.Combine(DiscoveredGamePathText, "mods");
            string root = ActiveGameDef.ResolveDeploymentRoot(DiscoveredGamePathText);
            return Path.Combine(root, ActiveGameDef.ActiveModsRelPath.Replace('/', Path.DirectorySeparatorChar));
        }

        private string GetDisabledModsDirectory()
        {
            if (ActiveGameDef == null) return Path.Combine(DiscoveredGamePathText, "mods_disabled");
            string root = ActiveGameDef.ResolveDeploymentRoot(DiscoveredGamePathText);
            return Path.Combine(root, ActiveGameDef.DisabledModsRelPath.Replace('/', Path.DirectorySeparatorChar));
        }

        private void ExecuteLiveStorageDriveScan()
        {
            TelemetryLogStreamText += $"\n[Radar Action] Scanning storage arrays for {SelectedGame.GameName}...";

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string pathResult = ScannerService.LocateGamePath(home, SelectedGame.DefaultInstallFolderName);

            if (!string.IsNullOrEmpty(pathResult))
            {
                DiscoveredGamePathText = pathResult;
                TelemetryLogStreamText += $"\n[Radar Success] Locked target path: {pathResult}";
                SystemLoadEstimatorService.InvalidateCache();
                RefreshInstalledModsGrid();
                RefreshProfiles();
                RefreshRigLoadGauge();
                Log($"📊 [Rig Load Gauge] Recalculated: {RigLoadPercent}% ({RigLoadTierLabel}) — {RigLoadSubtitleText}");
            }
            else
            {
                CoreMods.Clear();
                AssetMods.Clear();
                Profiles.Clear();
                DiscoveredGamePathText = $"❌ {SelectedGame.GameName} folder not found across storage arrays.";
                TelemetryLogStreamText += $"\n[Radar Warning] Zero matching directories found for '{SelectedGame.DefaultInstallFolderName}'.";
            }
            RefreshGameRuntimeBanner();
        }

        public void CaptureBulkToggleSnapshot()
        {
            var snap = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var mod in CoreMods)
            {
                if (mod.IsSeparator) continue;
                string key = !string.IsNullOrWhiteSpace(mod.StagingPath) ? mod.StagingPath : mod.Name;
                snap[key] = mod.IsEnabled;
            }
            _lastBulkToggleSnapshot = snap;
            RaisePropertyChanged(nameof(CanUndoBulkToggle));
        }

        private void ExecuteUndoBulkToggle()
        {
            if (_lastBulkToggleSnapshot == null || _lastBulkToggleSnapshot.Count == 0)
                return;

            int restored = 0;
            foreach (var mod in CoreMods)
            {
                if (mod.IsSeparator) continue;
                string key = !string.IsNullOrWhiteSpace(mod.StagingPath) ? mod.StagingPath : mod.Name;
                if (_lastBulkToggleSnapshot.TryGetValue(key, out bool prev) && mod.IsEnabled != prev)
                {
                    mod.IsEnabled = prev;
                    restored++;
                    if (!string.IsNullOrEmpty(mod.StagingPath))
                    {
                        var manifest = ModContainerService.LoadManifest(mod.StagingPath);
                        if (manifest != null)
                        {
                            manifest.IsEnabled = prev;
                            ModContainerService.SaveManifest(mod.StagingPath, manifest);
                        }
                    }
                }
            }

            _lastBulkToggleSnapshot = null;
            RaisePropertyChanged(nameof(CanUndoBulkToggle));
            RaiseModCountsChanged();
            ScheduleSyncAndSave();
            RunConflictCheck();
            Log($"↩️ [Undo Toggle] Restored previous enabled state across {restored} mod(s).");
        }

        public List<ProfileService.ProfileHistorySnapshot> GetSelectedProfileHistory()
        {
            if (SelectedProfile == null || !Directory.Exists(DiscoveredGamePathText))
                return new List<ProfileService.ProfileHistorySnapshot>();

            return _profileService.ListProfileHistory(DiscoveredGamePathText, SelectedProfile.Name);
        }

        public string TogglePinSelectedProfileHistory(string snapshotFilePath) =>
            _profileService.TogglePinHistorySnapshot(snapshotFilePath);

        public void RestoreSelectedProfileHistory(string snapshotFilePath)
        {
            if (SelectedProfile == null || !Directory.Exists(DiscoveredGamePathText)) return;

            var restored = _profileService.RestoreHistorySnapshot(DiscoveredGamePathText, snapshotFilePath);
            if (restored == null) return;

            _isApplyingProfile = true;
            try
            {
                RefreshProfiles();
                _selectedProfile = Profiles.FirstOrDefault(p => p.Name.Equals(restored.Name, StringComparison.OrdinalIgnoreCase));
                _activeProfileName = _selectedProfile?.Name;
                RaisePropertyChanged(nameof(SelectedProfile));
                if (_selectedProfile != null)
                    ApplySelectedProfile(_selectedProfile, _selectedProfile.Name);
            }
            finally
            {
                _isApplyingProfile = false;
            }

            Log($"⏪ [Profile History] Rolled back '{restored.Name}' to saved snapshot.");
        }

        private async Task ExecuteSetAllCoreModsAsync(bool targetState)
        {
            int modCount = CoreMods.Count(m => !m.IsSeparator);
            if (modCount == 0) return;

            if (ConfirmBulkToggleAsync != null)
            {
                string profName = SelectedProfile?.Name ?? "Active Profile";
                bool confirmed = await ConfirmBulkToggleAsync(targetState, modCount, profName);
                if (!confirmed) return;
            }

            CaptureBulkToggleSnapshot();

            int changed = 0;
            int keptPinned = 0;

            foreach (var mod in CoreMods)
            {
                if (mod.IsSeparator) continue;

                if (!targetState &&
                    (mod.Name.StartsWith("[MO2 Character]", StringComparison.OrdinalIgnoreCase) ||
                     mod.Name.Contains("Unofficial Skyrim Special Edition Patch", StringComparison.OrdinalIgnoreCase) ||
                     mod.Name.Contains("SKSE64", StringComparison.OrdinalIgnoreCase) ||
                     mod.Name.Contains("Address Library", StringComparison.OrdinalIgnoreCase)))
                {
                    keptPinned++;
                    continue;
                }

                if (mod.IsEnabled == targetState) continue;

                mod.IsEnabled = targetState;
                changed++;

                if (!string.IsNullOrEmpty(mod.StagingPath))
                {
                    var manifest = ModContainerService.LoadManifest(mod.StagingPath);
                    if (manifest != null)
                    {
                        manifest.IsEnabled = targetState;
                        ModContainerService.SaveManifest(mod.StagingPath, manifest);
                    }
                }
            }

            RaiseModCountsChanged();
            ScheduleSyncAndSave();
            RunConflictCheck();

            string pinnedNote = (!targetState && keptPinned > 0)
                ? $" ({keptPinned} pinned foundation mod(s) kept active)"
                : string.Empty;
            Log($"⚡ [Batch Toggle] {(targetState ? "Enabled" : "Disabled")} {changed} mod(s){pinnedNote}. (Click '↩️ Undo' to revert)");
        }

        private enum AutoOrganizeMode
        {
            ModHierarchy = 0,
            Alphabetical = 1,
            OldestToNewest = 2
        }

        private AutoOrganizeMode _autoOrganizeMode = AutoOrganizeMode.ModHierarchy;

        public string AutoOrganizeButtonText => _autoOrganizeMode switch
        {
            AutoOrganizeMode.ModHierarchy => "🪄 Organize: Hierarchy",
            AutoOrganizeMode.Alphabetical => "🪄 Organize: A → Z",
            AutoOrganizeMode.OldestToNewest => "🪄 Organize: Oldest → Newest",
            _ => "🪄 Auto-Organize"
        };

        private static int GetHierarchyWeight(InstalledModItem mod)
        {
            string name = mod.Name;
            if (name.Contains("Unofficial Skyrim", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("SKSE", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Address Library", StringComparison.OrdinalIgnoreCase))
                return 0;

            if (name.Contains("Framework", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Resource", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Base", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Core", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Library", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Extender", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Helper", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Replacer", StringComparison.OrdinalIgnoreCase))
                return 1;

            if (name.Contains("Patch", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Fix", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Addon", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Add-on", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Shadows", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Enhancer", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Particle", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Compatibility", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("ESL", StringComparison.OrdinalIgnoreCase))
                return 3;

            return 2;
        }

        private IEnumerable<InstalledModItem> SortSectionBucket(List<InstalledModItem> bucket, AutoOrganizeMode mode)
        {
            return mode switch
            {
                AutoOrganizeMode.Alphabetical => bucket
                    .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase),

                AutoOrganizeMode.OldestToNewest => bucket
                    .OrderBy(m => m.InstalledAtUtc ?? DateTime.MaxValue)
                    .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase),

                _ => bucket
                    .OrderBy(GetHierarchyWeight)
                    .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            };
        }

        private Task ExecuteAutoOrganizeCoreModsAsync()
        {
            if (CoreMods.Count == 0) return Task.CompletedTask;

            var activeMode = _autoOrganizeMode;
            var rebuilt = new List<InstalledModItem>(CoreMods.Count);
            var currentBucket = new List<InstalledModItem>();

            foreach (var item in CoreMods)
            {
                if (item.IsSeparator)
                {
                    if (currentBucket.Count > 0)
                    {
                        rebuilt.AddRange(SortSectionBucket(currentBucket, activeMode));
                        currentBucket.Clear();
                    }
                    rebuilt.Add(item);
                }
                else
                {
                    currentBucket.Add(item);
                }
            }

            if (currentBucket.Count > 0)
                rebuilt.AddRange(SortSectionBucket(currentBucket, activeMode));

            CoreMods.Clear();
            foreach (var item in rebuilt)
                CoreMods.Add(item);

            EnforceSkyrimCoreFoundation();

            for (int i = 0; i < CoreMods.Count; i++)
            {
                CoreMods[i].Priority = i + 1;
                if (!string.IsNullOrEmpty(CoreMods[i].StagingPath))
                {
                    var manifest = ModContainerService.LoadManifest(CoreMods[i].StagingPath);
                    if (manifest != null)
                    {
                        manifest.Priority = i + 1;
                        ModContainerService.SaveManifest(CoreMods[i].StagingPath, manifest);
                    }
                }
            }

            RecalculateSectionVisibility(CoreMods);
            ScheduleSyncAndSave();
            RunConflictCheck();

            string appliedLabel = activeMode switch
            {
                AutoOrganizeMode.ModHierarchy => "Mod Hierarchy (Masters -> Core -> Patches)",
                AutoOrganizeMode.Alphabetical => "Alphabetical (A -> Z)",
                AutoOrganizeMode.OldestToNewest => "Oldest -> Newest",
                _ => "Mod Hierarchy"
            };

            _autoOrganizeMode = (AutoOrganizeMode)(((int)_autoOrganizeMode + 1) % 3);
            RaisePropertyChanged(nameof(AutoOrganizeButtonText));

            Log($"🪄 [Auto-Organize] Sorted mods within each section by {appliedLabel}. Next click: {AutoOrganizeButtonText.Replace("🪄 ", "")}.");
            return Task.CompletedTask;
        }

        private async Task ExecuteSortPluginsWithLootAsync()
        {
            if (string.IsNullOrWhiteSpace(DiscoveredGamePathText) || !Directory.Exists(DiscoveredGamePathText))
                return;

            BeginLoading();
            try
            {
                Log($"🧬 [LOOT Sort] Building 13-section Bethesda hierarchy (preserving custom sections) and sorting Plugins.txt for {SelectedGame.GameName}...");
                await LootPluginSortService.EnsureMasterlistCachedAsync(DiscoveredGamePathText, SelectedGame.SteamAppId);

                var orgResult = await ModCategoryOrganizerService.AutoOrganizeCoreModsAsync(
                    DiscoveredGamePathText,
                    SelectedGame.GameName,
                    SelectedGame.SteamAppId,
                    CoreMods.ToList());

                ModContainerService.InvalidateContainerCache();
                ConflictDetectorService.InvalidateCache();
                RefreshInstalledModsGrid();
                AutoSaveSelectedProfile();

                if (ActiveGameDef?.SyncEngine == "SkyrimSE")
                {
                    string syncResult = SkyrimConfigSync.SyncLoadOrder(DiscoveredGamePathText, InstalledMods);
                    Log($"✅ [LOOT Sort] Routed {orgResult.CategorizedCount} mod(s) into sub-sections ({orgResult.LootMatchedCount} LOOT match(es), custom sections kept intact) & {syncResult}");
                }
                else
                {
                    SyncActiveGameConfig();
                    Log($"✅ [LOOT Sort] Routed {orgResult.CategorizedCount} mod(s) into sub-sections & synced plugin load order for {SelectedGame.GameName}.");
                }
            }
            catch (Exception ex)
            {
                Log($"❌ [LOOT Sort Error] {ex.Message}");
            }
            finally
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => EndLoading());
            }
        }

        private async Task ExecuteAlignModVersionsAsync()
        {
            AutoAlignModVersions = true;
            Log($"🔄 [Version Align v{_activeGameVersionNumber}] Aligning manifests, SKSE guards, and scanning Nexus for v{_activeGameVersionNumber} builds...");
            TriggerSSDScanCommand.Execute(null);
            ScanAndFlagIncompatibleMods();

            if (string.IsNullOrWhiteSpace(NexusApiKey))
            {
                Log("⚠️ [Version Align] Authorize Nexus Mods to scan for runtime-specific mod file versions.");
                return;
            }

            IsCheckingUpdates = true;
            BeginLoading();
            try
            {
                var allMods = CoreMods.Concat(AssetMods).Where(m => !m.IsSeparator).ToList();
                var (checkedCount, alignedFound, rateLimitRemaining) =
                    await NexusUpdateService.CheckForRuntimeAlignedUpdatesAsync(
                        allMods,
                        SelectedGame.GameName,
                        _activeGameVersionNumber,
                        NexusApiKey,
                        Log);

                string rlNote = rateLimitRemaining >= 0 ? $" (API quota remaining: {rateLimitRemaining})" : string.Empty;
                Log(alignedFound > 0
                    ? $"✅ [Version Align v{_activeGameVersionNumber}] Checked {checkedCount} mod(s) — {alignedFound} runtime-matched file(s) highlighted!{rlNote}"
                    : $"✅ [Version Align v{_activeGameVersionNumber}] Checked {checkedCount} mod(s) — all linked mods match v{_activeGameVersionNumber}.{rlNote}");
            }
            finally
            {
                IsCheckingUpdates = false;
                EndLoading();
            }
        }
        private string _detectedGameRuntimeSummary = "Runtime: Scanning...";
        public string DetectedGameRuntimeSummary
        {
            get => _detectedGameRuntimeSummary;
            set { _detectedGameRuntimeSummary = value; RaisePropertyChanged(); }
        }

        private bool _isRuntime17104 = true;
        public bool IsRuntime17104
        {
            get => _isRuntime17104;
            set
            {
                if (_isRuntime17104 == value) return;
                _isRuntime17104 = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(ActiveRuntimeForegroundHex));
                RaisePropertyChanged(nameof(ActiveRuntimeBorderHex));
                RaisePropertyChanged(nameof(ActiveRuntimeBackgroundHex));
                RaisePropertyChanged(nameof(TargetRuntimeForegroundHex));
                RaisePropertyChanged(nameof(TargetRuntimeBorderHex));
                RaisePropertyChanged(nameof(TargetRuntimeBackgroundHex));
                RaisePropertyChanged(nameof(AlignButtonText));
            }
        }

        // Active Runtime Colors: v1.7.104.0 = Purple (#C084FC / #A855F7), v1.6.1170.0 = Amber/Gold (#FBBF24 / #F59E0B)
        public string ActiveRuntimeForegroundHex => IsRuntime17104 ? "#C084FC" : "#FBBF24";
        public string ActiveRuntimeBorderHex => IsRuntime17104 ? "#A855F7" : "#F59E0B";
        public string ActiveRuntimeBackgroundHex => IsRuntime17104 ? "#1E162B" : "#261E12";

        // Target Runtime Colors (for the "Switch to:" button — previews the runtime you are switching INTO)
        public string TargetRuntimeForegroundHex => IsRuntime17104 ? "#FBBF24" : "#C084FC";
        public string TargetRuntimeBorderHex => IsRuntime17104 ? "#F59E0B" : "#A855F7";
        public string TargetRuntimeBackgroundHex => IsRuntime17104 ? "#261E12" : "#1E162B";

        private string _activeGameVersionNumber = "1.7.104.0";
        public string AlignButtonText => $"🔄 Align Mod Versions (v{_activeGameVersionNumber})";

        private string _steamLockButtonText = "🔓 Lock Updates";

        public string SteamLockButtonText
        {
            get => _steamLockButtonText;
            set { _steamLockButtonText = value; RaisePropertyChanged(); }
        }

        private string _switchRuntimeButtonText = "⏪ Switch to 1.6.1170";
        private bool _canSwitchRuntimeVersion;
        public string SwitchRuntimeButtonText
        {
            get => _switchRuntimeButtonText;
            set { _switchRuntimeButtonText = value; RaisePropertyChanged(); }
        }
        public bool CanSwitchRuntimeVersion
        {
            get => _canSwitchRuntimeVersion;
            set { _canSwitchRuntimeVersion = value; RaisePropertyChanged(); }
        }

        private void RefreshGameRuntimeBanner()
        {
            bool persistedOrFsLocked = SteamManifestLockService.EnsurePersistedLockOnStartup(
                DiscoveredGamePathText,
                SelectedGame.SteamAppId);

            var status = GameRuntimeVersionService.InspectRuntime(
                DiscoveredGamePathText,
                SelectedGame.SteamAppId);

            _activeGameVersionNumber = status.GameVersion;
            IsRuntime17104 = status.GameVersion.StartsWith("1.7", StringComparison.OrdinalIgnoreCase);

            DetectedGameRuntimeSummary = $"Runtime: v{status.GameVersion}  |  SKSE: {status.SkseRuntimeVersion}";
            bool isLocked = persistedOrFsLocked || status.IsSteamManifestLocked;
            SteamLockButtonText = isLocked ? "🛡️ Steam Locked" : "🔓 Lock Updates";
            CanSwitchRuntimeVersion = status.HasAlternateRuntimeAvailable;
            SwitchRuntimeButtonText = status.AlternateRuntimeLabel;
            RaisePropertyChanged(nameof(AlignButtonText));
        }

        private void ExecuteToggleSteamUpdateLock()
        {
            bool currentlyLocked = SteamManifestLockService.GetDesiredLockState(DiscoveredGamePathText) ||
                                   SteamManifestLockService.IsManifestReadOnly(DiscoveredGamePathText, SelectedGame.SteamAppId);

            var (_, msg) = SteamManifestLockService.SetManifestLock(
                DiscoveredGamePathText,
                SelectedGame.SteamAppId,
                lockUpdates: !currentlyLocked,
                persistPreference: true);

            Log(msg);
            RefreshGameRuntimeBanner();
        }

        private async void ExecuteSwitchRuntimeVersion()
        {
            BeginLoading();
            try
            {
                string gamePath = DiscoveredGamePathText;
                var (success, msg) = await GameRuntimeVersionService.SwitchSkyrimRuntimeVersionAsync(gamePath);
                Log(msg);
                RefreshGameRuntimeBanner();
                if (success)
                    TriggerSSDScanCommand.Execute(null);
            }
            catch (Exception ex)
            {
                Log($"❌ [Runtime Switch Error] {ex.Message}");
            }
            finally
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => EndLoading());
            }
        }

        private sealed record SavedUpdateBadgeState(
            string? LatestVersion,
            UpdateBadgeTheme BadgeTheme,
            bool ForceShowAlignedBadge);

        public void ClearModUpdateBadge(string? nexusModId, string? stagingPath = null, string? archiveFileName = null)
        {
            int? parsedModId = int.TryParse(nexusModId, out int idVal) && idVal > 0 ? idVal : null;
            string? baseTitle = !string.IsNullOrWhiteSpace(archiveFileName)
                ? ModContainerService.ExtractBaseModTitle(archiveFileName)
                : null;

            foreach (var m in CoreMods.Concat(AssetMods))
            {
                if (m.IsSeparator) continue;

                bool matchById = parsedModId.HasValue && m.NexusModId == parsedModId;
                bool matchByPath = !string.IsNullOrEmpty(stagingPath) &&
                                   string.Equals(m.StagingPath, stagingPath, StringComparison.OrdinalIgnoreCase);
                bool matchByTitle = !string.IsNullOrWhiteSpace(baseTitle) &&
                                    string.Equals(
                                        ModContainerService.ExtractBaseModTitle(m.Name),
                                        baseTitle,
                                        StringComparison.OrdinalIgnoreCase);

                if (matchById || matchByPath || matchByTitle)
                {
                    m.ForceShowAlignedBadge = false;
                    m.LatestVersion = null;
                }
            }
        }

        public void RefreshInstalledModsGrid()
        {
            if (!Directory.Exists(DiscoveredGamePathText)) return;

            var preservedBadges = CoreMods.Concat(AssetMods)
                .Where(m => !m.IsSeparator && !string.IsNullOrEmpty(m.StagingPath) && m.HasUpdateAvailable)
                .ToDictionary(
                    m => m.StagingPath!,
                    m => new SavedUpdateBadgeState(m.LatestVersion, m.BadgeTheme, m.ForceShowAlignedBadge),
                    StringComparer.OrdinalIgnoreCase);

            _containerInnerFilesIndex.Clear();
            CoreMods.Clear();
            AssetMods.Clear();

            string activeDir = GetActiveModsDirectory();
            string disabledDir = GetDisabledModsDirectory();
            string badge = ActiveGameDef?.ModTypeBadge ?? "MOD";

            int corePriority = 1;
            int assetPriority = 1;

            // 1. Load unified Mod Containers from .percival_staging/Mods/
            string containersRoot = ModContainerService.GetContainersRootDirectory(DiscoveredGamePathText);
            if (Directory.Exists(containersRoot))
            {
                var containerEntries = Directory.GetDirectories(containersRoot)
                    .Select(dir => new { Dir = dir, Manifest = ModContainerService.LoadManifest(dir) })
                    .OrderBy(x => x.Manifest?.Priority ?? 999)
                    .ThenBy(x => x.Manifest?.DisplayName ?? Path.GetFileName(x.Dir), StringComparer.OrdinalIgnoreCase);

                foreach (var entry in containerEntries)
                {
                    var manifest = entry.Manifest ?? new ModContainerManifest
                    {
                        DisplayName = Path.GetFileName(entry.Dir),
                        Tier = DetectFolderTier(entry.Dir),
                        IsEnabled = true
                    };

                    ModTier tier = DetectFolderTier(entry.Dir, manifest.Tier);

                    var (autoId, autoUrl) = ModContainerService.TryExtractNexusLink(
                        !string.IsNullOrWhiteSpace(manifest.DisplayName) ? manifest.DisplayName : Path.GetFileName(entry.Dir),
                        SelectedGame?.GameName);

                    int? resolvedModId = manifest.NexusModId ?? autoId;
                    string? resolvedUrl = !string.IsNullOrWhiteSpace(manifest.ModPageUrl)
                        ? manifest.ModPageUrl
                        : autoUrl;

                    if (entry.Manifest != null &&
                        string.IsNullOrWhiteSpace(entry.Manifest.ModPageUrl) &&
                        !string.IsNullOrWhiteSpace(resolvedUrl))
                    {
                        ModContainerService.UpdateContainerModLink(entry.Dir, resolvedModId, resolvedUrl);
                    }
                    if (string.IsNullOrWhiteSpace(resolvedUrl) && manifest.ItemKind != ModItemKind.Separator)
                    {
                        var (cacheId, cacheUrl, cacheVer) = NxmHandlerService.TryLookupFromDownloadsCache(
                            !string.IsNullOrWhiteSpace(manifest.DisplayName) ? manifest.DisplayName : Path.GetFileName(entry.Dir),
                            SelectedGame.GameName);
                        if (cacheId.HasValue || !string.IsNullOrWhiteSpace(cacheUrl))
                        {
                            resolvedModId ??= cacheId;
                            resolvedUrl = cacheUrl;
                            manifest.NexusModId = resolvedModId;
                            manifest.ModPageUrl = resolvedUrl;
                            if (string.IsNullOrWhiteSpace(manifest.InstalledVersion) && !string.IsNullOrWhiteSpace(cacheVer))
                                manifest.InstalledVersion = cacheVer;
                            ModContainerService.SaveManifest(entry.Dir, manifest);
                        }
                    }

                    var item = new InstalledModItem
                    {
                        Name = manifest.DisplayName,
                        FolderPath = entry.Dir,
                        StagingPath = entry.Dir,
                        ModType = tier == ModTier.Assets ? "ASSET" : badge,
                        Priority = tier == ModTier.Assets ? assetPriority++ : corePriority++,
                        IsEnabled = manifest.IsEnabled,
                        Tier = tier,
                        ItemKind = manifest.ItemKind,
                        CategoryGroup = manifest.CategoryGroup,
                        AccentColorHex = string.IsNullOrWhiteSpace(manifest.AccentColorHex) ? "#E54E00" : manifest.AccentColorHex,
                        SeparatorLevel = 1,
                        NexusModId = resolvedModId,
                        ModPageUrl = resolvedUrl,
                        InstalledVersion = !string.IsNullOrWhiteSpace(manifest.InstalledVersion)
                            ? manifest.InstalledVersion
                            : ModContainerService.TryExtractModVersion(
                                !string.IsNullOrWhiteSpace(manifest.DisplayName) ? manifest.DisplayName : Path.GetFileName(entry.Dir)),
                        InstalledAtUtc = manifest.InstalledAtUtc ?? Directory.GetCreationTimeUtc(entry.Dir)
                    };

                    if (preservedBadges.TryGetValue(entry.Dir, out var savedBadge))
                    {
                        item.BadgeTheme = savedBadge.BadgeTheme;
                        item.ForceShowAlignedBadge = savedBadge.ForceShowAlignedBadge;
                        item.LatestVersion = savedBadge.LatestVersion;
                    }

                    if (tier == ModTier.Assets)
                        AssetMods.Add(item);
                    else
                        CoreMods.Add(item);
                }
                EnforceSkyrimCoreFoundation();
            }

            // 2. Load legacy non-container folders (skips symlinks created by ModContainerService!)
            void AddDiscoveredFolder(string dir, bool isEnabled)
            {
                if (new DirectoryInfo(dir).LinkTarget != null) return;

                ModTier tier = DetectFolderTier(dir);

                var item = new InstalledModItem
                {
                    Name = Path.GetFileName(dir),
                    FolderPath = dir,
                    ModType = tier == ModTier.Assets ? "ASSET" : badge,
                    Priority = tier == ModTier.Assets ? assetPriority++ : corePriority++,
                    IsEnabled = isEnabled,
                    Tier = tier
                };

                if (tier == ModTier.Assets)
                    AssetMods.Add(item);
                else
                    CoreMods.Add(item);
            }

                        if (ActiveGameDef?.SyncEngine != "SkyrimSE")
            {
                if (Directory.Exists(activeDir))
                {
                    foreach (var dir in Directory.GetDirectories(activeDir).OrderBy(d => d))
                        AddDiscoveredFolder(dir, true);
                }

                if (Directory.Exists(disabledDir))
                {
                    foreach (var dir in Directory.GetDirectories(disabledDir).OrderBy(d => d))
                        AddDiscoveredFolder(dir, false);
                }
            }

             // 3. Load Valheim HD Texture / Asset Packs (.percival_staging/AssetPacks/)
            if (IsValheimActive)
            {
                string stagingPacksRoot = ValheimAssetPackService.GetStagingRootDirectory(DiscoveredGamePathText);
                if (Directory.Exists(stagingPacksRoot))
                {
                    foreach (var dir in Directory.GetDirectories(stagingPacksRoot).OrderBy(d => d))
                    {
                        if (Path.GetFileName(dir).Equals(ValheimLayeredTextureMergerService.MergedPackFolderName, StringComparison.OrdinalIgnoreCase))
                            continue;

                        bool isEnabled = !File.Exists(Path.Combine(dir, ".percival_disabled"));
                        AssetMods.Add(new InstalledModItem
                        {
                            Name = Path.GetFileName(dir),
                            FolderPath = dir,
                            ModType = "HD ASSET",
                            Priority = assetPriority++,
                            IsEnabled = isEnabled,
                            Tier = ModTier.Assets,
                            ItemKind = ModItemKind.TextureAssetPack,
                            StagingPath = dir
                        });
                    }
                }
            }
            RecalculateSectionVisibility(CoreMods);
            if (!string.IsNullOrWhiteSpace(_modSearchFilter))
                ApplyModSearchFilter();
            RecalculateSectionVisibility(AssetMods);
            RaiseModCountsChanged();
            RefreshDetectedProtonTools();

            TelemetryLogStreamText += $"\n[Grid Sync] Discovered {CoreMods.Count} core mod(s) & {AssetMods.Count} asset pack(s) for {SelectedGame.GameName}.";
            RunConflictCheck();
            SyncActiveGameConfig();
        }

        private static ModTier DetectFolderTier(string folderPath, ModTier? defaultTier = null)
        {
            if (!Directory.Exists(folderPath)) return defaultTier ?? ModTier.Core;

            string overrideMarker = Path.Combine(folderPath, ".percival_tier");
            if (File.Exists(overrideMarker))
            {
                string saved = File.ReadAllText(overrideMarker).Trim();
                if (Enum.TryParse<ModTier>(saved, out var manualTier))
                    return manualTier;
            }

            if (defaultTier.HasValue) return defaultTier.Value;

            var files = Directory.GetFiles(folderPath, "*.*", SearchOption.AllDirectories);

                        bool hasCodeOrPlugin = files.Any(f =>
                f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".ws", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".esp", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".esl", StringComparison.OrdinalIgnoreCase) ||
                f.Replace('\\', '/').Contains("/skse/", StringComparison.OrdinalIgnoreCase));

            if (hasCodeOrPlugin) return ModTier.Core;

            bool hasLooseAssets = files.Any(f =>
                f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".obj", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".nif", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(f).Equals("texture.cache", StringComparison.OrdinalIgnoreCase));

            if (hasLooseAssets) return ModTier.Assets;

            string folderName = Path.GetFileName(folderPath).ToLowerInvariant();
            string[] assetKeywords = { "texture", "retex", "4k", "2k", "8k", "hd", "mesh", "visual", "reshade", "cavill", "face", "hair", "skin", "outfit", "armor" };
            if (assetKeywords.Any(k => folderName.Contains(k)))
                return ModTier.Assets;

            return ModTier.Core;
        }

                private void SyncActiveGameConfig()
        {
            string containerSyncResult = ModContainerService.SyncDeployedContainers(
                DiscoveredGamePathText,
                SelectedGame.SteamAppId,
                InstalledMods);
            Log($"[Container Sync] {containerSyncResult}");

            if (AutoAlignModVersions)
            {
                string alignResult = VersionAlignerService.AlignStagedModManifests(
                    DiscoveredGamePathText,
                    SelectedGame.SteamAppId,
                    InstalledMods);
                Log($"[Version Aligner] {alignResult}");
            }

            string engine = ActiveGameDef?.SyncEngine ?? "Default";
            switch (engine)
            {
                case "Valheim":
                    string launchResult = SteamLaunchOptionsService.ConfigureValheimBepInExLaunchOption(DiscoveredGamePathText);
                    Log($"[BepInEx Sync] {launchResult}");

                    foreach (var diag in ValheimHealthCheckService.RunDiagnostics(DiscoveredGamePathText))
                    {
                        Log(diag);
                    }
                    string assetSyncResult = ValheimAssetPackService.SyncDeployedAssetPacks(DiscoveredGamePathText, AssetMods);
                    Log($"[Asset Sync] {assetSyncResult}");
                    break;

                case "NMS":
                    var modList = InstalledMods.Select(m => new ModInfo
                    {
                        Name = VersionAlignerService.ResolveNmsDeployedFolderName(m),
                        Priority = m.Priority,
                        IsEnabled = m.IsEnabled
                    }).ToList();

                    string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    new NoMansSkyProfile().SaveConfiguration(modList, DiscoveredGamePathText, home, AutoAlignModVersions);
                    Log($"[NMS Sync] GCMODSETTINGS.MXML synced ({modList.Count} entries, Auto-Align: {(AutoAlignModVersions ? "ON" : "OFF")}).");
                    break;

                case "Witcher3":
                    string syncResult = Witcher3ConfigSync.SyncLoadOrder(DiscoveredGamePathText, InstalledMods);
                    Log($"[Proton Sync] {syncResult}");
                    break;

                case "DOS2":
                    string dos2SyncResult = DivinityOS2ConfigSync.SyncLoadOrder(DiscoveredGamePathText, InstalledMods);
                    Log($"[DOS2 Sync] {dos2SyncResult}");
                    break;
                                 
                case "SkyrimSE":
                    var guardReport = SksePluginGuardService.GuardAndDiagnoseSksePlugins(
                        DiscoveredGamePathText, AutoAlignModVersions);
                    foreach (var guardLog in guardReport.Logs)
                    {
                        Log(guardLog);
                    }
                    if (guardReport.OutdatedNexusModIds.Count > 0)
                    {
                        Log($"ℹ️ [SKSE Guard] {guardReport.OutdatedNexusModIds.Count} DLL mod(s) may need updates — click 'Check Updates' when ready.");
                    }
                    string skyrimSyncResult = SkyrimConfigSync.SyncLoadOrder(DiscoveredGamePathText, InstalledMods);
                    Log($"[Skyrim Sync] {skyrimSyncResult}");
                    break;

            }
        }

        private void ExecuteToggleMod(InstalledModItem? mod)
        {
            if (mod == null || !Directory.Exists(DiscoveredGamePathText)) return;

            // 1. Unified Mod Container (.percival_staging/Mods/<Container>/)
            if (!string.IsNullOrEmpty(mod.StagingPath) &&
                mod.StagingPath.Replace('\\', '/').Contains($"/{ModContainerService.StagingRootName}/{ModContainerService.ModsSubdir}/"))
            {
                var manifest = ModContainerService.LoadManifest(mod.StagingPath) ?? new ModContainerManifest
                {
                    DisplayName = mod.Name,
                    Tier = mod.Tier,
                    Priority = mod.Priority
                };
                manifest.IsEnabled = mod.IsEnabled;
                ModContainerService.SaveManifest(mod.StagingPath, manifest);

                Log($"[Container State] {(mod.IsEnabled ? "Enabled" : "Disabled")}: {mod.Name}");
                RaiseModCountsChanged();
                ScheduleSyncAndSave();
                RunConflictCheck();
                return;
            }

            // 2. Valheim HD Asset Pack (.percival_staging/AssetPacks/<Pack>/)
            if (IsValheimActive && mod.FolderPath.Replace('\\', '/').Contains($"/{ValheimAssetPackService.StagingRootName}/"))
            {
                string disabledMarker = Path.Combine(mod.FolderPath, ".percival_disabled");
                if (mod.IsEnabled)
                {
                    if (File.Exists(disabledMarker)) File.Delete(disabledMarker);
                }
                else
                {
                    File.WriteAllText(disabledMarker, "disabled");
                }

                Log($"[Mod State] {(mod.IsEnabled ? "Enabled" : "Disabled")} HD Pack: {mod.Name}");
                SyncActiveGameConfig();
                AutoSaveSelectedProfile();
                return;
            }

            // 3. Legacy non-container folder fallback
            try
            {
                string targetParent = mod.IsEnabled ? GetActiveModsDirectory() : GetDisabledModsDirectory();
                Directory.CreateDirectory(targetParent);
                string newPath = Path.Combine(targetParent, mod.Name);

                if (Directory.Exists(mod.FolderPath) && mod.FolderPath != newPath)
                {
                    Directory.Move(mod.FolderPath, newPath);
                    mod.FolderPath = newPath;
                    TelemetryLogStreamText += $"\n[Mod State] {(mod.IsEnabled ? "Enabled" : "Disabled")}: {mod.Name}";

                    SyncActiveGameConfig();
                    AutoSaveSelectedProfile();
                    RunConflictCheck();
                }
            }
            catch (Exception ex)
            {
                TelemetryLogStreamText += $"\n[Error] Failed to toggle {mod.Name}: {ex.Message}";
            }
        }

        private ObservableCollection<InstalledModItem> GetCollectionForMod(InstalledModItem mod) =>
            mod.Tier == ModTier.Assets ? AssetMods : CoreMods;

        private static (int Start, int EndExclusive) GetSectionBlockRange(
            IList<InstalledModItem> list,
            int headerIndex)
        {
            int end = headerIndex + 1;
            while (end < list.Count && !list[end].IsSeparator)
                end++;
            return (headerIndex, end);
        }

        private void MoveModPriority(InstalledModItem? mod, int direction)
        {
            if (mod == null) return;
            var targetList = GetCollectionForMod(mod);

            int oldIndex = targetList.IndexOf(mod);
            if (oldIndex < 0) return;

            if (mod.IsSeparator)
            {
                if (mod.SeparatorLevel != 1)
                {
                    mod.SeparatorLevel = 1;
                    SaveSeparatorStyle(mod);
                }

                var (blockStart, blockEnd) = GetSectionBlockRange(targetList, oldIndex);

                if (direction < 0)
                {
                    if (blockStart == 0) return;

                    int prevStart = blockStart - 1;
                    while (prevStart > 0 && !targetList[prevStart].IsSeparator)
                        prevStart--;

                    var block = targetList.Skip(blockStart).Take(blockEnd - blockStart).ToList();
                    for (int i = blockEnd - 1; i >= blockStart; i--)
                        targetList.RemoveAt(i);

                    for (int i = 0; i < block.Count; i++)
                        targetList.Insert(prevStart + i, block[i]);

                    FinalizePriorityReorder(targetList, mod);
                    return;
                }
                else
                {
                    if (blockEnd >= targetList.Count) return;

                    int nextBlockEnd = targetList[blockEnd].IsSeparator
                        ? GetSectionBlockRange(targetList, blockEnd).EndExclusive
                        : blockEnd + 1;

                    var block = targetList.Skip(blockStart).Take(blockEnd - blockStart).ToList();
                    for (int i = blockEnd - 1; i >= blockStart; i--)
                        targetList.RemoveAt(i);

                    int insertAt = Math.Clamp(nextBlockEnd - block.Count, 0, targetList.Count);
                    for (int i = 0; i < block.Count; i++)
                        targetList.Insert(insertAt + i, block[i]);

                    FinalizePriorityReorder(targetList, mod);
                    return;
                }
            }

            int newIndex = oldIndex + direction;
            if (newIndex < 0 || newIndex >= targetList.Count) return;

            targetList.Move(oldIndex, newIndex);
            FinalizePriorityReorder(targetList, mod);
        }

        private void ExecuteDeleteMod(InstalledModItem? mod)
        {
            if (mod == null || !Directory.Exists(DiscoveredGamePathText)) return;

            try
            {
                if (!string.IsNullOrEmpty(mod.StagingPath) &&
                    mod.StagingPath.Replace('\\', '/').Contains($"/{ModContainerService.StagingRootName}/{ModContainerService.ModsSubdir}/"))
                {
                    ModContainerService.DeleteContainer(DiscoveredGamePathText, mod, SelectedGame.SteamAppId);
                }
                else if (Directory.Exists(mod.FolderPath))
                {
                    Directory.Delete(mod.FolderPath, true);
                }

                var targetList = GetCollectionForMod(mod);
                targetList.Remove(mod);

                for (int i = 0; i < targetList.Count; i++)
                {
                    targetList[i].Priority = i + 1;
                }

                RaiseModCountsChanged();
                TelemetryLogStreamText += $"\n🗑️ [Uninstall] Removed mod bundle: {mod.Name}";

                SyncActiveGameConfig();
                RunConflictCheck();
            }
            catch (Exception ex)
            {
                TelemetryLogStreamText += $"\n❌ [Error] Failed to delete {mod.Name}: {ex.Message}";
            }
        }
        private void ExecuteSwitchModTier(InstalledModItem? mod)
        {
            if (mod == null || !Directory.Exists(mod.FolderPath)) return;

            if (IsValheimActive &&
                mod.Tier == ModTier.Core &&
                !mod.FolderPath.Replace('\\', '/').Contains($"/{ValheimAssetPackService.StagingRootName}/"))
            {
                string stagingPackDir = ValheimAssetPackService.GetStagingPackDirectory(DiscoveredGamePathText, mod.Name);
                if (Directory.Exists(stagingPackDir)) Directory.Delete(stagingPackDir, true);

                if (!string.IsNullOrEmpty(mod.StagingPath))
                {
                    ModContainerService.DeleteContainer(DiscoveredGamePathText, mod, SelectedGame.SteamAppId);
                }
                else
                {
                    Directory.Move(mod.FolderPath, stagingPackDir);
                }

                ValheimAssetPackService.NormalizeStagedPackLayout(stagingPackDir);
                File.WriteAllText(Path.Combine(stagingPackDir, ".percival_tier"), "Assets");

                Log($"🎨 [Asset Migration] Migrated '{mod.Name}' from BepInEx/plugins to HD Asset Staging.");
                RefreshInstalledModsGrid();
                return;
            }

            ModTier newTier = mod.Tier == ModTier.Core ? ModTier.Assets : ModTier.Core;
            File.WriteAllText(Path.Combine(mod.FolderPath, ".percival_tier"), newTier.ToString());

            if (!string.IsNullOrEmpty(mod.StagingPath))
            {
                var manifest = ModContainerService.LoadManifest(mod.StagingPath);
                if (manifest != null)
                {
                    manifest.Tier = newTier;
                    ModContainerService.SaveManifest(mod.StagingPath, manifest);
                }
            }

            TelemetryLogStreamText += $"\n⇅ [Tier Override] Moved '{mod.Name}' to {(newTier == ModTier.Assets ? "Texture / Asset Packs" : "Installed Mod Bundle")}.";
            RefreshInstalledModsGrid();
        }

                private async void ExecuteLaunchGame()
        {


            if (!Directory.Exists(DiscoveredGamePathText))
            {
                Log("⚠️ [Launcher] Cannot launch: Target game directory not verified.");
                return;
            }

            try
            {
                SyncActiveGameConfig();

                if (IsValheimActive && AssetMods.Any(m => m.IsEnabled && !m.IsSeparator))
                {
                    var packsToDeploy = await PrepareAssetPacksForLaunchAsync();
                    if (OperatingSystem.IsLinux())
                    {
                        bool proceedWithVram = await CheckGpuVramForAssetPacksAsync(packsToDeploy);
                        if (!proceedWithVram)
                            return;

                        await EnsureLinuxVirtualMemoryForAssetPacksAsync(packsToDeploy);
                    }

                    if (OperatingSystem.IsLinux())
                    {
                        await EnsureLinuxVirtualMemoryForAssetPacksAsync(packsToDeploy);
                    }

                    string syncSummary = await Task.Run(() =>
                        ValheimAssetPackService.SyncDeployedAssetPacks(DiscoveredGamePathText, packsToDeploy));
                    Log($"[Asset Sync] {syncSummary}");

                    await ValheimAssetPackService.PreWarmAssetPacksAsync(DiscoveredGamePathText, packsToDeploy, Log);
                }

                Log($"⚔️ [Launcher] Handing off AppID {SelectedGame.SteamAppId} ({SelectedGame.GameName}) to Steam...");

                Process.Start(new ProcessStartInfo
                {
                    FileName = "xdg-open",
                    Arguments = $"steam://rungameid/{SelectedGame.SteamAppId}",
                    UseShellExecute = false
                });
            }
            catch (Exception ex)
            {
                Log($"❌ [Launcher Error] Failed to trigger Steam: {ex.Message}");
            }
        }
        private async Task<List<InstalledModItem>> PrepareAssetPacksForLaunchAsync()
        {
                        var enabledPacks = AssetMods
                .Where(m => m.IsEnabled && !m.IsSeparator &&
                            !m.Name.Equals(ValheimLayeredTextureMergerService.MergedPackFolderName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(m => m.Priority)
                .ToList();

            double vramGb = OperatingSystem.IsLinux()
                ? LinuxHardwareProfileService.ReadPrimaryGpuVramGb()
                : 0;
            bool shrinkForLowVram = vramGb > 0 && vramGb <= 8.5;

            // Run the layered merger whenever 2+ packs are stacked OR an oversized pack needs 2K downscaling
            if (enabledPacks.Count >= 2 || shrinkForLowVram)
            {
                string mergedDir = await ValheimLayeredTextureMergerService.BuildOrReuseMergedPackAsync(
                    DiscoveredGamePathText,
                    enabledPacks,
                    shrinkForLowVram: shrinkForLowVram,
                    maxTextureDimension: 2048,
                    telemetryLog: Log);

                return new List<InstalledModItem>
                {
                    new InstalledModItem
                    {
                        Name = ValheimLayeredTextureMergerService.MergedPackFolderName,
                        FolderPath = mergedDir,
                        StagingPath = mergedDir,
                        IsEnabled = true,
                        Priority = 1
                    }
                };
            }

            return enabledPacks;
        }

                private async Task EnsureLinuxVirtualMemoryForAssetPacksAsync(IEnumerable<InstalledModItem> activePacks)
        {
            long totalPackBytes = 0;
            foreach (var pack in activePacks)

            {
                string dir = pack.StagingPath ?? pack.FolderPath;
                if (!Directory.Exists(dir)) continue;

                totalPackBytes += Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                    .Where(f => !Path.GetFileName(f).StartsWith(".percival", StringComparison.OrdinalIgnoreCase))
                    .Sum(f => new FileInfo(f).Length);
            }

            if (totalPackBytes == 0) return;

            if (LinuxHardwareProfileService.HasEnoughVirtualMemoryForPacks(
                totalPackBytes, out double currentHeadroomGb, out double recommendedSwapGb))
            {
                return;
            }

            double packGb = totalPackBytes / (1024.0 * 1024.0 * 1024.0);
            int targetSwapGb = (int)Math.Ceiling(recommendedSwapGb);

            bool userApproved = await PromptSwapProvisionDialogAsync(packGb, currentHeadroomGb, targetSwapGb);
            if (!userApproved)
            {
                Log($"⚠️ [Linux Memory Wing] User skipped {targetSwapGb} GB swap expansion (headroom {currentHeadroomGb:F1} GB vs {packGb:F1} GB pack).");
                return;
            }

            var (_, msg) = await LinuxHardwareProfileService.ProvisionPercivalSwapAsync(targetSwapGb, Log);
            Log(msg);
        }
        private static async Task<bool> PromptSwapProvisionDialogAsync(double packGb, double currentHeadroomGb, int targetSwapGb)
        {
            var appLifetime = Avalonia.Application.Current?.ApplicationLifetime
                as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime;
            var owner = appLifetime?.MainWindow;
            if (owner == null) return false;

            bool approved = false;
            var dialog = new Avalonia.Controls.Window
            {
                Title = "Percival Linux Memory Wing — Prevent OOM Crash",
                Width = 480,
                Height = 230,
                WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.CenterOwner,
                CanResize = false
            };

            var yesBtn = new Avalonia.Controls.Button { Content = $"Allocate {targetSwapGb} GB Swap (Recommended)", Padding = new Avalonia.Thickness(12, 6) };
            var noBtn = new Avalonia.Controls.Button { Content = "Launch Anyway", Padding = new Avalonia.Thickness(12, 6) };

            yesBtn.Click += (_, _) => { approved = true; dialog.Close(); };
            noBtn.Click += (_, _) => { approved = false; dialog.Close(); };

            var btnRow = new Avalonia.Controls.StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                Spacing = 10
            };
            btnRow.Children.Add(noBtn);
            btnRow.Children.Add(yesBtn);

            var root = new Avalonia.Controls.StackPanel
            {
                Margin = new Avalonia.Thickness(20),
                Spacing = 14
            };
            root.Children.Add(new Avalonia.Controls.TextBlock
            {
                Text = $"Your active HD texture packs total {packGb:F1} GB, but your Linux system only has {currentHeadroomGb:F1} GB of free RAM + Swap headroom.\n\n" +
                       $"Linux Mint's default 2 GB swapfile will likely crash the game during texture loading. Allocate a persistent {targetSwapGb} GB swapfile (/swapfile_percival) now?",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap
            });
            root.Children.Add(btnRow);

            dialog.Content = root;
            await dialog.ShowDialog(owner);
            return approved;
        }
        private async Task<bool> CheckGpuVramForAssetPacksAsync(IEnumerable<InstalledModItem> activePacks)
        {
            double vramGb = LinuxHardwareProfileService.ReadPrimaryGpuVramGb();
            if (vramGb <= 0 || vramGb > 8.5)
                return true;

            long totalPackBytes = 0;
            foreach (var pack in activePacks)
            {
                string dir = pack.StagingPath ?? pack.FolderPath;
                if (!Directory.Exists(dir)) continue;

                totalPackBytes += Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                    .Where(f => !Path.GetFileName(f).StartsWith(".percival", StringComparison.OrdinalIgnoreCase))
                    .Sum(f => new FileInfo(f).Length);
            }

            double packGb = totalPackBytes / (1024.0 * 1024.0 * 1024.0);
            if (packGb <= 14.0)
                return true;

            Log($"⚠️ [GPU VRAM Wing] Active texture pack ({packGb:F1} GB) exceeds recommended ceiling for {vramGb:F1} GB VRAM GPU.");
            return await PromptVramWarningDialogAsync(packGb, vramGb);
        }

        private static async Task<bool> PromptVramWarningDialogAsync(double packGb, double vramGb)
        {
            var appLifetime = Avalonia.Application.Current?.ApplicationLifetime
                as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime;
            var owner = appLifetime?.MainWindow;
            if (owner == null) return true;

            bool proceed = false;
            var dialog = new Avalonia.Controls.Window
            {
                Title = "Percival GPU VRAM Wing — High-Resolution Pack Warning",
                Width = 500,
                Height = 250,
                WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.CenterOwner,
                CanResize = false
            };

            var cancelBtn = new Avalonia.Controls.Button { Content = "Cancel Launch (Recommended)", Padding = new Avalonia.Thickness(12, 6) };
            var launchBtn = new Avalonia.Controls.Button { Content = "Launch Anyway", Padding = new Avalonia.Thickness(12, 6) };

            cancelBtn.Click += (_, _) => { proceed = false; dialog.Close(); };
            launchBtn.Click += (_, _) => { proceed = true; dialog.Close(); };

            var btnRow = new Avalonia.Controls.StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                Spacing = 10
            };
            btnRow.Children.Add(launchBtn);
            btnRow.Children.Add(cancelBtn);

            var root = new Avalonia.Controls.StackPanel
            {
                Margin = new Avalonia.Thickness(20),
                Spacing = 14
            };
            root.Children.Add(new Avalonia.Controls.TextBlock
            {
                Text = $"Your active HD texture pack is {packGb:F1} GB (4K/8K tier), which recommends 10+ GB of GPU VRAM.\n\n" +
                       $"Your detected GPU has {vramGb:F1} GB VRAM—launching this tier on Linux with multiple mods active will likely crash during texture loading. Switch to a Medium (2K) texture pack (≤ 12 GB) for 8 GB GPUs.",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap
            });
            root.Children.Add(btnRow);

            dialog.Content = root;
            await dialog.ShowDialog(owner);
            return proceed;
        }

        private PlaythroughProfile EnsureDefaultBaseProfileExists()
        {
            var existingBase = Profiles.FirstOrDefault(p =>
                p.Name.Equals("Base", StringComparison.OrdinalIgnoreCase));

            if (existingBase != null)
                return existingBase;

            if (SelectedGame.SteamAppId == "489830" && !CoreMods.Any(m => m.IsSeparator))
            {
                ExecuteAddBethesdaSections();
            }

            var baseProfile = _profileService.CaptureCurrentState(
                "Base",
                SelectedGame.GameName,
                CoreMods,
                AssetMods);

            if (SelectedGame.SteamAppId == "489830")
            {
                foreach (var entry in baseProfile.Mods)
                {
                    bool isFoundation =
                        entry.Name.Contains("Unofficial Skyrim Special Edition Patch", StringComparison.OrdinalIgnoreCase) ||
                        entry.Name.Contains("SKSE64 Scripts", StringComparison.OrdinalIgnoreCase) ||
                        entry.Name.Contains("Address Library", StringComparison.OrdinalIgnoreCase);
                    entry.IsEnabled = isFoundation;
                }

                foreach (var asset in baseProfile.AssetPacks)
                    asset.IsEnabled = false;
            }

            _profileService.SaveProfile(DiscoveredGamePathText, baseProfile);
            Profiles.Insert(0, baseProfile);
            return baseProfile;
        }

        public void RefreshProfiles()
        {
            if (!Directory.Exists(DiscoveredGamePathText)) return;

            _isRefreshingProfiles = true;
            try
            {
                string? previousProfileName = _activeProfileName ?? _selectedProfile?.Name ?? LoadLastActiveProfileName();

                var loaded = _profileService.LoadProfiles(DiscoveredGamePathText, SelectedGame.GameName);
                Profiles.Clear();
                foreach (var p in loaded)
                    Profiles.Add(p);

                var defaultBase = EnsureDefaultBaseProfileExists();

                var preserved = !string.IsNullOrWhiteSpace(previousProfileName)
                    ? Profiles.FirstOrDefault(p => p.Name.Equals(previousProfileName, StringComparison.OrdinalIgnoreCase))
                    : null;

                _selectedProfile = preserved ?? defaultBase;
                _activeProfileName = _selectedProfile?.Name;

                if (_selectedProfile != null)
                    SaveLastActiveProfileName(_selectedProfile.Name);

                if (_selectedProfile != null && !_isApplyingProfile)
                {
                    ApplySelectedProfile(_selectedProfile, previousProfileName);
                }
            }
            finally
            {
                _isRefreshingProfiles = false;
            }

            RaisePropertyChanged(nameof(SelectedProfile));
        }

        public void SaveCurrentProfile()
        {
            if (!Directory.Exists(DiscoveredGamePathText)) return;

            bool isCreatingNew = !string.IsNullOrWhiteSpace(NewProfileName);
            if (!isCreatingNew && SelectedProfile == null)
            {
                Log("⚠️ [Profiles] Select an existing profile or type a new profile name first.");
                return;
            }

            if (SelectedProfile != null &&
                SelectedProfile.Name.Equals("Base", StringComparison.OrdinalIgnoreCase) &&
                (!isCreatingNew || NewProfileName.Trim().Equals("Base", StringComparison.OrdinalIgnoreCase)))
            {
                Log("🛡️ [Profiles] 'Base' is read-only and cannot be overwritten. Creating a clone instead...");
                NewProfileName = string.Empty;
                CloneSelectedProfile();
                return;
            }

            string name = isCreatingNew ? NewProfileName.Trim() : SelectedProfile!.Name;
            string? existingId = isCreatingNew ? null : SelectedProfile!.Id;

            var captured = _profileService.CaptureCurrentState(
                name,
                SelectedGame.GameName,
                CoreMods,
                AssetMods,
                existingId);

            _profileService.SaveProfile(DiscoveredGamePathText, captured, forceHistorySnapshot: true);
            NewProfileName = string.Empty;

            _isApplyingProfile = true;
            try
            {
                RefreshProfiles();
                _selectedProfile = Profiles.FirstOrDefault(p => p.Id == captured.Id);
                _activeProfileName = captured.Name;

                RaisePropertyChanged(nameof(SelectedProfile));
            }
            finally
            {
                _isApplyingProfile = false;
            }

            Log($"💾 [Profiles] Saved state to '{captured.Name}'.");
        }

        public void RenameSelectedProfile()
        {
            if (!Directory.Exists(DiscoveredGamePathText) || SelectedProfile == null)
                return;

            if (SelectedProfile.Name.Equals("Base", StringComparison.OrdinalIgnoreCase))
            {
                Log("🛡️ [Profiles] 'Base' is protected and cannot be renamed.");
                return;
            }

            string targetName = NewProfileName.Trim();
            if (string.IsNullOrWhiteSpace(targetName))
            {
                Log("⚠️ [Profiles] Type the new profile name in the box first, then click ✏️.");
                return;
            }

            if (targetName.Equals("Base", StringComparison.OrdinalIgnoreCase) ||
                Profiles.Any(p => p.Id != SelectedProfile.Id && p.Name.Equals(targetName, StringComparison.OrdinalIgnoreCase)))
            {
                Log($"⚠️ [Profiles] A profile named '{targetName}' already exists.");
                return;
            }

            var oldProfile = SelectedProfile;
            string oldName = oldProfile.Name;
            string existingId = oldProfile.Id;

            // Migrate isolated save vault folder if one exists for oldName
            try
            {
                string vaultsRoot = Path.Combine(DiscoveredGamePathText, ".percival_staging", "SaveVaults");
                string oldVault = Path.Combine(vaultsRoot, string.Concat(oldName.Split(Path.GetInvalidFileNameChars())));
                string newVault = Path.Combine(vaultsRoot, string.Concat(targetName.Split(Path.GetInvalidFileNameChars())));
                if (Directory.Exists(oldVault) && !Directory.Exists(newVault))
                    Directory.Move(oldVault, newVault);
            }
            catch { }

            var updated = _profileService.CaptureCurrentState(
                targetName,
                SelectedGame.GameName,
                CoreMods,
                AssetMods,
                existingId);

            _profileService.SaveProfile(DiscoveredGamePathText, updated);
            _profileService.DeleteProfile(DiscoveredGamePathText, oldProfile);
            NewProfileName = string.Empty;

            _isApplyingProfile = true;
            try
            {
                RefreshProfiles();
                _selectedProfile = Profiles.FirstOrDefault(p => p.Id == existingId);
                _activeProfileName = updated.Name;
                SaveLastActiveProfileName(updated.Name);
                RaisePropertyChanged(nameof(SelectedProfile));
            }
            finally
            {
                _isApplyingProfile = false;
            }

            Log($"✏️ [Profiles] Renamed '{oldName}' -> '{updated.Name}'.");
        }

        public void CloneSelectedProfile()
        {
            if (!Directory.Exists(DiscoveredGamePathText)) return;

            string sourceName = SelectedProfile?.Name ?? "Default (Base)";
            string cloneName = !string.IsNullOrWhiteSpace(NewProfileName)
                ? NewProfileName.Trim()
                : $"{sourceName} (Copy)";

            int suffix = 2;
            string baseCloneName = cloneName;
            while (Profiles.Any(p => p.Name.Equals(cloneName, StringComparison.OrdinalIgnoreCase)))
            {
                cloneName = $"{baseCloneName} #{suffix++}";
            }

            var cloned = _profileService.CaptureCurrentState(
                cloneName,
                SelectedGame.GameName,
                CoreMods,
                AssetMods,
                existingId: null);

            _profileService.SaveProfile(DiscoveredGamePathText, cloned);
            NewProfileName = string.Empty;

            _isApplyingProfile = true;
            try
            {
                RefreshProfiles();
                _selectedProfile = Profiles.FirstOrDefault(p => p.Id == cloned.Id);
                _activeProfileName = cloned.Name;
                RaisePropertyChanged(nameof(SelectedProfile));
            }
            finally
            {
                _isApplyingProfile = false;
            }

            Log($"📋 [Profiles] Cloned '{sourceName}' -> '{cloned.Name}' for safe testing.");
        }

        public void DeleteSelectedProfile()
        {
            if (!Directory.Exists(DiscoveredGamePathText) || SelectedProfile == null)
                return;

            if (SelectedProfile.Name.Equals("Base", StringComparison.OrdinalIgnoreCase))
            {
                Log("🛡️ [Profiles] 'Base' is protected and cannot be deleted.");
                return;
            }

            string deletedName = SelectedProfile.Name;
            _profileService.DeleteProfile(DiscoveredGamePathText, SelectedProfile);
            SaveProfileIsolationService.DeleteProfileSaveVault(DiscoveredGamePathText, deletedName);

            _activeProfileName = "Base";
            RefreshProfiles();
            if (_selectedProfile != null)
                ApplySelectedProfile(_selectedProfile);

            Log($"🗑️ [Profiles] Deleted '{deletedName}' and fell back to '{_selectedProfile?.Name}'.");
        }

        private bool _isApplyingProfile;

        private void AutoSaveSelectedProfile()
        {
            if (_isApplyingProfile || SelectedProfile == null || !Directory.Exists(DiscoveredGamePathText)) return;
            if (SelectedProfile.Name.Equals("Base", StringComparison.OrdinalIgnoreCase)) return;

            var updated = _profileService.CaptureCurrentState(
                SelectedProfile.Name,
                SelectedGame.GameName,
                CoreMods,
                AssetMods,
                SelectedProfile.Id);

            _profileService.SaveProfile(DiscoveredGamePathText, updated);
            SelectedProfile.Mods = updated.Mods;
            SelectedProfile.AssetPacks = updated.AssetPacks;
            SelectedProfile.LastModifiedUtc = updated.LastModifiedUtc;
        }

        private void ApplySelectedProfile(PlaythroughProfile profile, string? previousProfileName = null)
     {
         _isApplyingProfile = true;
         try
         {
            string saveMsg = SaveProfileIsolationService.SwitchProfileSaves(
                DiscoveredGamePathText,
                SelectedGame.SteamAppId,
                previousProfileName,
                profile.Name);

             Log(saveMsg);

             _profileService.ApplyProfileToLists(profile, CoreMods, AssetMods);
             EnforceSkyrimCoreFoundation();

             foreach (var mod in CoreMods.Concat(AssetMods))
             {
                 if (!string.IsNullOrEmpty(mod.StagingPath))
                 {
                     var manifest = ModContainerService.LoadManifest(mod.StagingPath);
                     if (manifest != null)
                     {
                         manifest.IsEnabled = mod.IsEnabled;
                         manifest.Priority = mod.Priority;
                         ModContainerService.SaveManifest(mod.StagingPath, manifest);
                     }
                 }
                 else
                 {
                     ExecuteToggleMod(mod);
                 }
             }

             RecalculateSectionVisibility(CoreMods);
             RecalculateSectionVisibility(AssetMods);
             RaiseModCountsChanged();

             var coreSnap = CoreMods.ToList();
             CoreMods.Clear();
             foreach (var m in coreSnap) CoreMods.Add(m);

             var assetSnap = AssetMods.ToList();
             AssetMods.Clear();
             foreach (var a in assetSnap) AssetMods.Add(a);

             SyncActiveGameConfig();
             RunConflictCheck();
             Log($"🔀 [Profiles] Switched to '{profile.Name}'.");
         }
         finally
         {
             _isApplyingProfile = false;
         }
     }

        private void ExecuteToggleNxmHandler()
        {
            string msg = _isNxmRegistered
                ? NxmHandlerService.UnregisterLinuxNxmHandler()
                : NxmHandlerService.RegisterLinuxNxmHandler();

            _isNxmRegistered = NxmHandlerService.IsLinuxNxmHandlerRegistered();
            RaisePropertyChanged(nameof(NxmHandlerButtonText));
            Log($"[Nexus NXM] {msg}");
        }

        private async System.Threading.Tasks.Task VerifySavedNexusKeyOnStartupAsync()
        {
            try
            {
                string user = await NxmHandlerService.ValidateApiKeyAsync(NexusApiKey);
                NexusAccountStatus = $"✓ {user}";
            }
            catch
            {
                NexusAccountStatus = "⚠️ Key invalid";
            }
        }

        private async System.Threading.Tasks.Task ExecuteAuthorizeNexusAsync()
        {
            try
            {
                NexusAccountStatus = "Waiting for browser...";
                using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromMinutes(3));
                var (apiKey, username) = await NxmHandlerService.AuthorizeViaSsoAsync(Log, cts.Token);
                _nexusApiKey = apiKey;
                RaisePropertyChanged(nameof(NexusApiKey));
                NexusAccountStatus = $"✓ {username}";
                Log($"✅ [Nexus SSO] Authorized and linked Nexus Mods account: {username}");
            }
            catch (Exception ex)
            {
                NexusAccountStatus = "Authorization failed";
                Log($"❌ [Nexus SSO Error] {ex.Message}");
            }
        }

        public async System.Threading.Tasks.Task HandleIncomingNxmUriAsync(string nxmUri)
        {
            var req = NxmHandlerService.ParseNxmUri(nxmUri);
            if (req == null)
            {
                Log($"⚠️ [Nexus NXM] Invalid nxm:// link: {nxmUri}");
                return;
            }

            var matchedGame = GameRegistryService.GetByNexusDomain(req.GameDomain);
            if (matchedGame == null)
            {
                Log($"⚠️ [Nexus NXM] Unsupported Nexus game domain '{req.GameDomain}'. Add its NexusDomain to games.json first.");
                return;
            }

            if (SelectedGame.SteamAppId != matchedGame.SteamAppId)
            {
                SelectedGame = matchedGame;
            }

            if (!Directory.Exists(DiscoveredGamePathText))
            {
                Log($"❌ [Nexus NXM] Cannot install: {matchedGame.GameName} install path was not found.");
                return;
            }

            try
            {
                string archivePath;
                BeginDownload();
                try
                {
                    archivePath = await NxmHandlerService.DownloadFromNxmAsync(req, NexusApiKey, Log);
                }
                finally
                {
                    EndDownload();
                }

                BeginLoading();
                try
                {
                    await ModInstaller.InstallZipModAsync(archivePath, DiscoveredGamePathText, matchedGame.GameName);
                    ClearModUpdateBadge(req.ModId, archiveFileName: Path.GetFileName(archivePath));
                    RefreshInstalledModsGrid();
                    AutoSaveSelectedProfile();
                    Log($"🎉 [Nexus NXM] Installed '{Path.GetFileName(archivePath)}' for {matchedGame.GameName}.");
                }
                finally
                {
                    EndLoading();
                }
            }

            catch (Exception ex)
            {
                Log($"❌ [Nexus NXM Error] {ex.Message}");
            }
        }
        private void CreatePersistedSeparator(string title, ModTier tier)
        {
            if (!Directory.Exists(DiscoveredGamePathText)) return;

            string safeFolder = "_sep_" + string.Concat(title.Split(Path.GetInvalidFileNameChars())).Trim().Replace(' ', '_');
            string containerDir = ModContainerService.GetContainerDirectory(DiscoveredGamePathText, safeFolder);
            Directory.CreateDirectory(containerDir);

            int nextPriority = (tier == ModTier.Assets ? AssetMods.Count : CoreMods.Count) + 1;
            ModContainerService.SaveManifest(containerDir, new ModContainerManifest
            {
                DisplayName = title,
                GameName = SelectedGame.GameName,
                Tier = tier,
                ItemKind = ModItemKind.Separator,
                IsEnabled = true,
                Priority = nextPriority
            });
        }

        private void ExecuteAddCoreSeparator()
        {
            if (!Directory.Exists(DiscoveredGamePathText)) return;

            string title = string.IsNullOrWhiteSpace(NewProfileName)
                ? $"SECTION {CoreMods.Count(m => m.IsSeparator) + 1}"
                : NewProfileName.Trim().ToUpperInvariant();
            NewProfileName = string.Empty;

            CreatePersistedSeparator(title, ModTier.Core);
            RefreshInstalledModsGrid();
            Log($"📑 [Radar Action] Added section divider: '{title}'.");
        }

        private void ExecuteAddBethesdaSections()
        {
            if (!Directory.Exists(DiscoveredGamePathText)) return;

            string[] starterSections =
            {
                "01. CORE & ENGINE FIXES",
                "02. USER INTERFACE & HUD",
                "03. GAMEPLAY, COMBAT & MAGIC",
                "04. ANIMATIONS & SKELETONS (OAR / DAR / NEMESIS)",
                "05. CHARACTERS, BODY, HAIR & NPCS",
                "06. ARMOR, WEAPONS & GEAR",
                "07. CITIES, TOWNS & WORLDSPACE",
                "08A. BASE TEXTURES, SMIM & ARCHITECTURE",
                "08B. FLORA, TREES, LANDSCAPE & WATER",
                "08C. WEATHER, ATMOSPHERE & VOLUMETRICS",
                "08D. LIGHTING, EMBERS, ENB LIGHTS & PATCHES",
                "09. AUDIO, QUESTS & CONFLICT PATCHES",
                "10. GENERATED OUTPUTS"
            };

            int added = 0;
            foreach (var sec in starterSections)
            {
                if (!CoreMods.Any(m => m.IsSeparator && m.Name.Equals(sec, StringComparison.OrdinalIgnoreCase)))
                {
                    CreatePersistedSeparator(sec, ModTier.Core);
                    added++;
                }
            }

            RefreshInstalledModsGrid();
            Log($"📑 [Section Templates] Added {added} Bethesda load-order section divider(s) (existing & custom sections preserved).");
        }
        private void ExecuteCycleSeparatorLevel(InstalledModItem? separator)
        {
            if (separator == null || !separator.IsSeparator) return;
            separator.SeparatorLevel = separator.SeparatorLevel >= 4 ? 1 : separator.SeparatorLevel + 1;
            SaveSeparatorStyle(separator);
            RecalculateSectionVisibility(GetCollectionForMod(separator));
        }

        private void ExecuteToggleSeparatorEdit(InstalledModItem? separator)
        {
            if (separator == null || !separator.IsSeparator) return;
            separator.IsEditingName = !separator.IsEditingName;
            if (!separator.IsEditingName)
            {
                if (string.IsNullOrWhiteSpace(separator.Name))
                    separator.Name = "UNNAMED SECTION";
                SaveSeparatorStyle(separator);
            }
        }

        public void SaveSeparatorStyle(InstalledModItem? separator)
        {
            if (separator == null || !separator.IsSeparator || string.IsNullOrEmpty(separator.StagingPath)) return;

            var manifest = ModContainerService.LoadManifest(separator.StagingPath) ?? new ModContainerManifest
            {
                DisplayName = separator.Name,
                GameName = SelectedGame.GameName,
                Tier = separator.Tier,
                ItemKind = ModItemKind.Separator,
                IsEnabled = true,
                Priority = separator.Priority
            };

            manifest.DisplayName = separator.Name;
            manifest.AccentColorHex = separator.AccentColorHex;
            manifest.SeparatorLevel = separator.SeparatorLevel;
            ModContainerService.SaveManifest(separator.StagingPath, manifest);
        }
                private void ExecuteOpenModPage(InstalledModItem? mod)
        {
            if (mod == null || mod.IsSeparator) return;

            if (string.IsNullOrWhiteSpace(mod.ModPageUrl))
            {
                Log($"⚠️ [Mod Link] No URL saved for '{mod.Name}'. Right-click the row -> 'Set / Edit Mod URL...' to add one.");
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "xdg-open",
                    Arguments = $"\"{mod.ModPageUrl}\"",
                    UseShellExecute = false
                });
                Log($"🌐 [Mod Link] Opened: {mod.ModPageUrl}");
            }
            catch (Exception ex)
            {
                Log($"❌ [Mod Link] Failed to open URL: {ex.Message}");
            }
        }

        public async Task ReinstallOrRerunFomodAsync(InstalledModItem mod, string archivePath)
        {
            if (mod == null || mod.IsSeparator || !Directory.Exists(DiscoveredGamePathText)) return;
            if (!File.Exists(archivePath))
            {
                Log($"⚠️ [Reinstall] Archive not found: {archivePath}");
                return;
            }

            string originalName = mod.Name;
            string? originalStagingPath = mod.StagingPath;
            int originalPriority = mod.Priority;
            bool originalEnabled = mod.IsEnabled;
            string originalCategory = mod.CategoryGroup;
            int? originalNexusId = mod.NexusModId;
            string? originalUrl = mod.ModPageUrl;

            BeginLoading();
            try
            {
                Log($"🔄 [Reinstall / FOMOD] Re-running installer for '{originalName}' using '{Path.GetFileName(archivePath)}'...");

                string cachedPath = ModInstaller.CacheArchiveForFomodRerun(archivePath, DiscoveredGamePathText);
                await ModInstaller.InstallZipModAsync(cachedPath, DiscoveredGamePathText, SelectedGame.GameName);

                // Ensure the reinstalled container preserves original slot priority, category, and Nexus link
                string? targetDir = !string.IsNullOrEmpty(originalStagingPath) && Directory.Exists(originalStagingPath)
                    ? originalStagingPath
                    : ModContainerService.ResolveTargetContainerForInstall(
                        DiscoveredGamePathText, cachedPath, originalName, originalNexusId).ContainerDir;

                if (Directory.Exists(targetDir))
                {
                    var manifest = ModContainerService.LoadManifest(targetDir);
                    if (manifest != null)
                    {
                        manifest.Priority = originalPriority;
                        manifest.IsEnabled = originalEnabled;
                        manifest.CategoryGroup = originalCategory;
                        manifest.NexusModId ??= originalNexusId;
                        if (string.IsNullOrWhiteSpace(manifest.ModPageUrl))
                            manifest.ModPageUrl = originalUrl;
                        manifest.SourceArchivePath = cachedPath;
                        ModContainerService.SaveManifest(targetDir, manifest);
                    }
                }

                ModContainerService.InvalidateContainerCache();
                ConflictDetectorService.InvalidateCache();
                RefreshInstalledModsGrid();
                AutoSaveSelectedProfile();

                Log($"✅ [Reinstall / FOMOD] Completed '{originalName}' in-place (Priority #{originalPriority} preserved).");
            }
            catch (Exception ex)
            {
                Log($"❌ [Reinstall Error] {ex.Message}");
            }
            finally
            {
                EndLoading();
            }
        }

        public void SetModPageUrl(InstalledModItem? mod, string? rawUrlOrModId)
        {
            if (mod == null || mod.IsSeparator) return;

            string input = rawUrlOrModId?.Trim() ?? string.Empty;
            int? parsedId = null;
            string? finalUrl = null;

            if (!string.IsNullOrEmpty(input))
            {
                if (int.TryParse(input, out int numericId) && numericId > 0)
                {
                    parsedId = numericId;
                    string? slug = ModContainerService.GetNexusGameSlug(SelectedGame?.GameName);
                finalUrl = !string.IsNullOrEmpty(slug)
                     ? $"https://nexusmods.com{slug.TrimStart('/')}/mods/{numericId}"
                     : $"https://nexusmods.commods/{numericId}";
                }
                else
                {
                    if (!input.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                        !input.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        input = "https://" + input;
                    }
                    finalUrl = input;

                    var idMatch = System.Text.RegularExpressions.Regex.Match(
                        finalUrl,
                        @"/mods/(\d+)",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (idMatch.Success && int.TryParse(idMatch.Groups[1].Value, out int urlId))
                        parsedId = urlId;
                }
            }

            mod.NexusModId = parsedId;
            mod.ModPageUrl = finalUrl;

            if (!string.IsNullOrEmpty(mod.StagingPath))
            {
                ModContainerService.UpdateContainerModLink(mod.StagingPath, parsedId, finalUrl);
            }

            AutoSaveSelectedProfile();
            Log(string.IsNullOrEmpty(finalUrl)
                ? $"🔗 [Mod Link] Cleared URL for '{mod.Name}'."
                : $"🌐 [Mod Link] Saved URL for '{mod.Name}': {finalUrl}");
        }
                private async Task ExecuteCheckUpdatesAsync()
        {
            if (IsCheckingUpdates) return;

            if (string.IsNullOrWhiteSpace(NexusApiKey))
            {
                Log("⚠️ [Update Check] Authorize Nexus Mods or enter your Personal API Key first.");
                return;
            }

            IsCheckingUpdates = true;
            BeginLoading();
            try
            {
                if (Directory.Exists(DiscoveredGamePathText))
                {
                    string lootUpdateMsg = await LootPluginSortService.UpdateMasterlistOnlineAsync(
                        DiscoveredGamePathText,
                        SelectedGame.SteamAppId,
                        forceRefresh: true);
                    Log(lootUpdateMsg);
                }

                var allMods = CoreMods.Concat(AssetMods).Where(m => !m.IsSeparator).ToList();
                int linkedCount = allMods.Count(m => m.NexusModId.HasValue && m.NexusModId.Value > 0);
                Log($"🔍 [Update Check] Querying Nexus Mods API for {linkedCount} linked mod(s) in {SelectedGame.GameName}...");

                var (checkedCount, updatesFound, rateLimitRemaining) = await NexusUpdateService.CheckForUpdatesAsync(
                    allMods,
                    SelectedGame.GameName,
                    NexusApiKey,
                    Log);


                string rlNote = rateLimitRemaining >= 0 ? $" (API quota remaining: {rateLimitRemaining})" : string.Empty;
                Log(updatesFound > 0
                    ? $"✅ [Update Check] Checked {checkedCount} mod(s) — {updatesFound} update(s) available! Click 🌐 on highlighted rows to open Nexus.{rlNote}"
                    : $"✅ [Update Check] Checked {checkedCount} mod(s) — all linked mods are up to date!{rlNote}");
            }
            finally
            {
                IsCheckingUpdates = false;
                EndLoading();
            }
        }

        private void ExecuteToggleSeparatorCollapse(InstalledModItem? separator)
        {
            if (separator == null || !separator.IsSeparator) return;
            separator.IsCollapsed = !separator.IsCollapsed;
            RecalculateSectionVisibility(GetCollectionForMod(separator));
        }

        private readonly Dictionary<string, HashSet<string>> _sectionToggleMemory = new(StringComparer.OrdinalIgnoreCase);

        private static string GetSectionMemoryKey(InstalledModItem separator) =>
            !string.IsNullOrWhiteSpace(separator.StagingPath) ? separator.StagingPath : separator.Name;

        private static string GetModMemoryKey(InstalledModItem mod) =>
            !string.IsNullOrWhiteSpace(mod.StagingPath) ? mod.StagingPath : mod.Name;

        private List<InstalledModItem> GetSectionChildren(InstalledModItem separator)
        {
            var list = GetCollectionForMod(separator);
            int startIdx = list.IndexOf(separator);
            var children = new List<InstalledModItem>();
            if (startIdx < 0) return children;

            for (int i = startIdx + 1; i < list.Count; i++)
            {
                if (list[i].IsSeparator) break;
                children.Add(list[i]);
            }
            return children;
        }

        private void PersistSectionChildrenChanges()
        {
            RaiseModCountsChanged();
            ScheduleSyncAndSave();
            AutoSaveSelectedProfile();
            RunConflictCheck();
        }

        private void ExecuteSetAllSectionMods(InstalledModItem? separator, bool targetState)
        {
            if (separator == null || !separator.IsSeparator) return;
            var children = GetSectionChildren(separator);
            if (children.Count == 0) return;

            int changed = 0;
            foreach (var child in children)
            {
                if (child.IsEnabled == targetState) continue;
                child.IsEnabled = targetState;
                changed++;
                if (!string.IsNullOrEmpty(child.StagingPath))
                {
                    var manifest = ModContainerService.LoadManifest(child.StagingPath);
                    if (manifest != null)
                    {
                        manifest.IsEnabled = targetState;
                        ModContainerService.SaveManifest(child.StagingPath, manifest);
                    }
                }
            }

            PersistSectionChildrenChanges();
            Log($"📑 [Section {(targetState ? "Enable All" : "Disable All")}] {(targetState ? "Enabled" : "Disabled")} {changed} mod(s) in '{separator.Name}'.");
        }

        private void ExecuteToggleSectionMods(InstalledModItem? separator)
        {
            if (separator == null || !separator.IsSeparator) return;
            var children = GetSectionChildren(separator);
            if (children.Count == 0) return;

            string secKey = GetSectionMemoryKey(separator);
            var currentlyEnabled = children.Where(c => c.IsEnabled).ToList();

            if (currentlyEnabled.Count > 0)
            {
                // Save exact active selection snapshot before turning this section off
                _sectionToggleMemory[secKey] = new HashSet<string>(
                    currentlyEnabled.Select(GetModMemoryKey),
                    StringComparer.OrdinalIgnoreCase);

                foreach (var child in currentlyEnabled)
                {
                    child.IsEnabled = false;
                    if (!string.IsNullOrEmpty(child.StagingPath))
                    {
                        var manifest = ModContainerService.LoadManifest(child.StagingPath);
                        if (manifest != null)
                        {
                            manifest.IsEnabled = false;
                            ModContainerService.SaveManifest(child.StagingPath, manifest);
                        }
                    }
                }

                PersistSectionChildrenChanges();
                Log($"🔀 [Section Toggle] Turned OFF {currentlyEnabled.Count} active mod(s) in '{separator.Name}' (saved selection snapshot).");
            }
            else
            {
                // Restore exact saved selection if available; otherwise enable all in this section
                bool hasSnapshot = _sectionToggleMemory.TryGetValue(secKey, out var savedKeys) && savedKeys.Count > 0;
                int restored = 0;

                foreach (var child in children)
                {
                    bool shouldEnable = !hasSnapshot || savedKeys!.Contains(GetModMemoryKey(child));
                    if (!shouldEnable || child.IsEnabled) continue;

                    child.IsEnabled = true;
                    restored++;
                    if (!string.IsNullOrEmpty(child.StagingPath))
                    {
                        var manifest = ModContainerService.LoadManifest(child.StagingPath);
                        if (manifest != null)
                        {
                            manifest.IsEnabled = true;
                            ModContainerService.SaveManifest(child.StagingPath, manifest);
                        }
                    }
                }

                PersistSectionChildrenChanges();
                Log(hasSnapshot
                    ? $"🔀 [Section Toggle] Restored {restored} previously active mod(s) in '{separator.Name}'."
                    : $"🔀 [Section Toggle] Enabled {restored} mod(s) in '{separator.Name}'.");
            }
        }

                private static void RecalculateSectionVisibility(IEnumerable<InstalledModItem> items)
        {
            int collapsedAnchorLevel = 0;
            string activeSectionColor = string.Empty;
            int activeSectionDepth = 0;
            int rowIndexInSection = 0;

            foreach (var item in items)
            {
                if (item.IsSeparator)
                {
                    activeSectionColor = item.AccentColorHex;
                    activeSectionDepth = item.SeparatorLevel;
                    rowIndexInSection = 0;

                    if (collapsedAnchorLevel > 0 && item.SeparatorLevel > collapsedAnchorLevel)
                    {
                        item.IsVisibleInGrid = false;
                    }
                    else
                    {
                        item.IsVisibleInGrid = true;
                        collapsedAnchorLevel = item.IsCollapsed ? item.SeparatorLevel : 0;
                    }
                }
                else
                {
                    item.SectionColorHex = activeSectionColor;
                    item.SectionDepth = activeSectionDepth;
                    item.IsAlternateRowInSection = (rowIndexInSection % 2) == 1;
                    rowIndexInSection++;
                    item.IsVisibleInGrid = collapsedAnchorLevel == 0;
                }
            }
        }

        private void Log(string message)
        {
            void Append()
            {
                const int maxLogChars = 12000;
                string updated = $"{message}\n{TelemetryLogStreamText}";
                TelemetryLogStreamText = updated.Length > maxLogChars
                    ? updated[..maxLogChars]
                    : updated;
            }

            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
                Append();
            else
                Avalonia.Threading.Dispatcher.UIThread.Post(Append);
        }

        public void MoveModToTarget(InstalledModItem source, InstalledModItem target)
        {
            if (source == target) return;

            var sourceList = GetCollectionForMod(source);
            var targetList = GetCollectionForMod(target);
            if (sourceList != targetList) return;

            int oldIndex = sourceList.IndexOf(source);
            int newIndex = targetList.IndexOf(target);
            if (oldIndex < 0 || newIndex < 0 || oldIndex == newIndex) return;

            if (source.IsSeparator)
            {
                if (source.SeparatorLevel != 1)
                {
                    source.SeparatorLevel = 1;
                    SaveSeparatorStyle(source);
                }

                var (blockStart, blockEnd) = GetSectionBlockRange(sourceList, oldIndex);
                if (newIndex >= blockStart && newIndex < blockEnd) return;

                int targetSectionStart = newIndex;
                for (int i = newIndex; i >= 0; i--)
                {
                    if (sourceList[i].IsSeparator)
                    {
                        targetSectionStart = i;
                        break;
                    }
                }

                int insertBeforeIndex = targetSectionStart > blockStart
                    ? GetSectionBlockRange(sourceList, targetSectionStart).EndExclusive
                    : targetSectionStart;

                var block = sourceList.Skip(blockStart).Take(blockEnd - blockStart).ToList();
                for (int i = blockEnd - 1; i >= blockStart; i--)
                    sourceList.RemoveAt(i);

                int finalInsert = insertBeforeIndex > blockStart
                    ? Math.Clamp(insertBeforeIndex - block.Count, 0, sourceList.Count)
                    : Math.Clamp(insertBeforeIndex, 0, sourceList.Count);

                for (int i = 0; i < block.Count; i++)
                    sourceList.Insert(finalInsert + i, block[i]);

                FinalizePriorityReorder(sourceList, source);
                return;
            }

            if (sourceList == CoreMods && source.IsBatchSelected && BatchSelectedCount > 1)
            {
                var batch = CoreMods.Where(m => !m.IsSeparator && m.IsBatchSelected).ToList();
                var anchor = CoreMods[newIndex];
                foreach (var item in batch)
                    CoreMods.Remove(item);

                int insertIdx = CoreMods.IndexOf(anchor);
                if (insertIdx < 0) insertIdx = CoreMods.Count;
                else if (newIndex > oldIndex) insertIdx++;

                for (int i = 0; i < batch.Count; i++)
                {
                    CoreMods.Insert(Math.Clamp(insertIdx + i, 0, CoreMods.Count), batch[i]);
                    batch[i].IsBatchSelected = false;
                }

                NotifyBatchSelectionChanged();
                FinalizePriorityReorder(CoreMods, source);
                Log($"📦 [Batch Drag] Moved {batch.Count} selected mod(s) together.");
                return;
            }

            sourceList.Move(oldIndex, newIndex);
            FinalizePriorityReorder(sourceList, source);
        }

        public void SendBatchSelectedToSection(InstalledModItem targetSection)
        {
            if (!targetSection.IsSeparator) return;
            var selected = CoreMods.Where(m => !m.IsSeparator && m.IsBatchSelected).ToList();
            if (selected.Count == 0) return;

            foreach (var mod in selected)
            {
                SendModToSection(mod, targetSection);
                mod.IsBatchSelected = false;
            }

            NotifyBatchSelectionChanged();
            Log($"📦 [Batch Move] Moved {selected.Count} mod(s) -> '{targetSection.Name}'.");
        }

        public void SendBatchSelectedToEdge(bool toTop)
        {
            var selected = CoreMods.Where(m => !m.IsSeparator && m.IsBatchSelected).ToList();
            if (selected.Count == 0) return;

            var ordered = toTop ? selected.AsEnumerable().Reverse().ToList() : selected;
            foreach (var mod in ordered)
            {
                SendModToEdge(mod, toTop);
                mod.IsBatchSelected = false;
            }

            NotifyBatchSelectionChanged();
            Log($"📦 [Batch Move] Moved {selected.Count} mod(s) to {(toTop ? "Top" : "Bottom")} of Load Order.");
        }

        public void SendModToSection(InstalledModItem mod, InstalledModItem targetSection)
        {
            if (mod.IsSeparator || !targetSection.IsSeparator) return;

            if (mod.Tier == ModTier.Assets)
            {
                ExecuteSwitchModTier(mod);
                mod = CoreMods.FirstOrDefault(m => m.StagingPath == mod.StagingPath) ?? mod;
            }

            int secIdx = CoreMods.IndexOf(targetSection);
            if (secIdx < 0) return;

            int insertIdx = CoreMods.Count;
            for (int i = secIdx + 1; i < CoreMods.Count; i++)
            {
                if (CoreMods[i].IsSeparator && CoreMods[i].SeparatorLevel <= targetSection.SeparatorLevel)
                {
                    insertIdx = i;
                    break;
                }
            }

            int oldIdx = CoreMods.IndexOf(mod);
            if (oldIdx < 0) return;

            if (oldIdx < insertIdx) insertIdx--;
            insertIdx = Math.Clamp(insertIdx, 0, CoreMods.Count - 1);

            if (oldIdx != insertIdx)
            {
                CoreMods.Move(oldIdx, insertIdx);
            }

            if (targetSection.IsCollapsed)
            {
                targetSection.IsCollapsed = false;
            }

            FinalizePriorityReorder(CoreMods, mod);
            Log($"📂 [Section Move] Sent '{mod.Name}' -> '{targetSection.Name}'.");
        }

        public void SendModToEdge(InstalledModItem mod, bool toTop)
        {
            var list = GetCollectionForMod(mod);
            int oldIdx = list.IndexOf(mod);
            if (oldIdx < 0) return;

            int targetIdx = toTop ? 0 : list.Count - 1;
            if (oldIdx != targetIdx)
            {
                list.Move(oldIdx, targetIdx);
                FinalizePriorityReorder(list, mod);
            }
        }
     private void EnforceSkyrimCoreFoundation()
     {
         if (SelectedGame?.SteamAppId != "489830" || CoreMods.Count == 0)
             return;

         var foundationMatchers = new Func<InstalledModItem, bool>[]
         {
             m => !m.IsSeparator && (m.NexusModId == 266 || m.Name.Contains("Unofficial Skyrim Special Edition Patch", StringComparison.OrdinalIgnoreCase)),
             m => !m.IsSeparator && m.Name.Contains("SKSE64 Scripts", StringComparison.OrdinalIgnoreCase),
             m => !m.IsSeparator && (m.NexusModId == 32444 || m.Name.Contains("Address Library", StringComparison.OrdinalIgnoreCase))
         };

         int targetIndex = 0;
         bool changed = false;

         foreach (var match in foundationMatchers)
         {
             var item = CoreMods.FirstOrDefault(match);
             if (item == null) continue;

             if (!item.IsEnabled)
             {
                 item.IsEnabled = true;
            if (!string.IsNullOrEmpty(item.FolderPath))
            {
                var m = ModContainerService.LoadManifest(item.FolderPath);
                if (m != null) { m.IsEnabled = true; ModContainerService.SaveManifest(item.FolderPath, m); }
            }

                 changed = true;
             }

             int currentIndex = CoreMods.IndexOf(item);
             if (currentIndex != targetIndex && targetIndex < CoreMods.Count)
             {
                 CoreMods.Move(currentIndex, targetIndex);
                 changed = true;
             }

             targetIndex++;
         }

         if (changed)
         {
             for (int i = 0; i < CoreMods.Count; i++)
             {
                 CoreMods[i].Priority = i + 1;
        if (!string.IsNullOrEmpty(CoreMods[i].FolderPath))
            {
                var m = ModContainerService.LoadManifest(CoreMods[i].FolderPath);
                if (m != null) { m.Priority = i + 1; ModContainerService.SaveManifest(CoreMods[i].FolderPath, m); }
            }
             }
         }
     }

        private void FinalizePriorityReorder(ObservableCollection<InstalledModItem> list, InstalledModItem movedItem)
        {
                    EnforceSkyrimCoreFoundation();
        for (int i = 0; i < list.Count; i++)

            {
                list[i].Priority = i + 1;
                if (!string.IsNullOrEmpty(list[i].StagingPath))
                {
                    var manifest = ModContainerService.LoadManifest(list[i].StagingPath);
                    if (manifest != null)
                    {
                        manifest.Priority = i + 1;
                        ModContainerService.SaveManifest(list[i].StagingPath, manifest);
                    }
                }
            }

            RecalculateSectionVisibility(list);
            ScheduleSyncAndSave();
            RunConflictCheck();
        }
        public void RefreshDetectedProtonTools()
        {
            string? prevExe = SelectedProtonTool?.ExePath;
            DetectedProtonTools.Clear();
            if (!Directory.Exists(DiscoveredGamePathText)) return;

            foreach (var t in ProtonToolRunnerService.DiscoverTools(DiscoveredGamePathText, SelectedGame.SteamAppId))
                DetectedProtonTools.Add(t);

            SelectedProtonTool = DetectedProtonTools.FirstOrDefault(t => t.ExePath == prevExe)
                ?? DetectedProtonTools.FirstOrDefault();
        }

        public void RegisterCustomProtonTool(string exePath)
        {
            if (!Directory.Exists(DiscoveredGamePathText)) return;
            ProtonToolRunnerService.RegisterCustomTool(DiscoveredGamePathText, exePath);
            RefreshDetectedProtonTools();
            SelectedProtonTool = DetectedProtonTools.FirstOrDefault(t => t.ExePath.Equals(exePath, StringComparison.OrdinalIgnoreCase))
                ?? SelectedProtonTool;
            Log($"🛠️ [Proton Tools] Registered custom tool: '{Path.GetFileName(exePath)}'.");
        }

        private void ExecuteRemoveSelectedProtonTool()
        {
            if (SelectedProtonTool == null || !Directory.Exists(DiscoveredGamePathText)) return;

            var tool = SelectedProtonTool;
            bool removed = ProtonToolRunnerService.RemoveCustomTool(DiscoveredGamePathText, tool);
            if (!removed)
            {
                Log($"⚠️ [Proton Tools] '{tool.Name}' is an auto-detected tool (only '(Custom)' tools can be deleted from the list).");
                return;
            }

            RefreshDetectedProtonTools();
            Log($"🗑️ [Proton Tools] Removed custom tool: '{tool.Name}'.");
        }

        private async Task ExecuteRunSelectedProtonToolAsync()
        {
            if (SelectedProtonTool == null || !Directory.Exists(DiscoveredGamePathText))
            {
                Log("⚠️ [Proton Tools] Select or register a tool .exe first.");
                return;
            }

            IsRunningProtonTool = true;
            BeginLoading();
            var tool = SelectedProtonTool;

            try
            {
                string summary = await ProtonToolRunnerService.RunToolAndCaptureOutputAsync(
                    tool,
                    DiscoveredGamePathText,
                    SelectedGame.SteamAppId,
                    SelectedGame.GameName,
                    SelectedProfile?.Name ?? "Base",
                    msg => Avalonia.Threading.Dispatcher.UIThread.Post(() => Log(msg)));

                Log(summary);

                RefreshInstalledModsGrid();
                if (SelectedProfile != null)
                {
                    ApplySelectedProfile(SelectedProfile, SelectedProfile.Name);
                    AutoSaveSelectedProfile();
                }
            }
            catch (Exception ex)
            {
                Log($"❌ [Proton Tool Error] {ex.Message}");
            }
            finally
            {
                IsRunningProtonTool = false;
                EndLoading();
            }
        }

        private void ScheduleSyncAndSave()
        {
            _syncSaveCts?.Cancel();
            var cts = new System.Threading.CancellationTokenSource();
            _syncSaveCts = cts;
            var token = cts.Token;

            AutoSaveSelectedProfile();

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(400, token);
                    if (token.IsCancellationRequested) return;

                    lock (_syncLock)
                    {
                        if (token.IsCancellationRequested) return;
                        SyncActiveGameConfig();
                    }
                }
                catch (OperationCanceledException) { }
            }, token);
        }

        private void ScanAndFlagIncompatibleMods()
        {
            foreach (var m in CoreMods) m.IncompatibilityReason = string.Empty;
            foreach (var m in AssetMods) m.IncompatibilityReason = string.Empty;

            if (!Directory.Exists(DiscoveredGamePathText))
            {
                IncompatibleModCount = 0;
                return;
            }

            var issuesMap = VersionAlignerService.ScanForIncompatibleMods(
                DiscoveredGamePathText,
                _activeGameVersionNumber,
                CoreMods.Concat(AssetMods));

            int flagged = 0;
            foreach (var mod in CoreMods.Concat(AssetMods))
            {
                string? key = !string.IsNullOrEmpty(mod.StagingPath) ? mod.StagingPath : mod.FolderPath;
                if (!string.IsNullOrEmpty(key) && issuesMap.TryGetValue(key, out var reasons))
                {
                    mod.IncompatibilityReason = string.Join("\n• ", reasons.Prepend("Incompatible with active runtime / Skyrim SE:"));
                    flagged++;
                    Log($"❌ [Incompatible Mod] '{mod.Name}' — {string.Join("; ", reasons)}");
                }
            }

            IncompatibleModCount = flagged;
            if (flagged > 0)
            {
                Log($"🚨 [CTD Blocker Scan] Found {flagged} incompatible mod(s) flagged in RED. Click '🛑 Disable Incompatible ({flagged})' to turn them off.");
            }
        }

        private void ExecuteDisableIncompatibleMods()
        {
            var targets = CoreMods.Concat(AssetMods)
                .Where(m => !m.IsSeparator && m.IsEnabled && m.IsVersionIncompatible)
                .ToList();

            if (targets.Count == 0)
            {
                IncompatibleModCount = 0;
                return;
            }

            foreach (var mod in targets)
            {
                mod.IsEnabled = false;
                mod.IncompatibilityReason = string.Empty;
                if (!string.IsNullOrEmpty(mod.StagingPath))
                {
                    var manifest = ModContainerService.LoadManifest(mod.StagingPath);
                    if (manifest != null)
                    {
                        manifest.IsEnabled = false;
                        ModContainerService.SaveManifest(mod.StagingPath, manifest);
                    }
                }
                Log($"🛑 [Disabled Blocker] Turned off '{mod.Name}'.");
            }

            IncompatibleModCount = 0;
            RaiseModCountsChanged();
            ScheduleSyncAndSave();
            RunConflictCheck();
        }

        private void RunConflictCheck()
        {
            _conflictCts?.Cancel();
            var cts = new System.Threading.CancellationTokenSource();
            _conflictCts = cts;
            var token = cts.Token;

            var modSnapshot = InstalledMods.ToList();
            string appId = SelectedGame.SteamAppId;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(350, token);
                    var (conflicts, badges) = ConflictDetectorService.ComputeConflicts(modSnapshot, appId);
                    if (token.IsCancellationRequested) return;

                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        if (token.IsCancellationRequested) return;
                        ConflictDetectorService.ApplyBadges(modSnapshot, badges);

                        if (conflicts.Count == 0)
                        {
                            Log("🛡️ [Conflict Radar] Zero overlapping mod files detected.");
                        }
                        else
                        {
                            Log($"⚠️ [Conflict Radar] Detected {conflicts.Count} file overlap(s):");
                            foreach (var c in conflicts)
                                Log($"   {c}");
                        }
                    });
                }
                catch (OperationCanceledException) { }
            }, token);
        }
 
        public class RelayCommand : ICommand
        {
            private readonly Action _action;
            public RelayCommand(Action action) => _action = action;
            public bool CanExecute(object? parameter) => true;
            public void Execute(object? parameter) => _action();
            public event EventHandler? CanExecuteChanged { add { } remove { } }
        }

        public class RelayCommand<T> : ICommand
        {
            private readonly Action<T?> _action;
            public RelayCommand(Action<T?> action) => _action = action;
            public bool CanExecute(object? parameter) => true;
            public void Execute(object? parameter) => _action((T?)parameter);
            public event EventHandler? CanExecuteChanged { add { } remove { } }
        }
    }
}