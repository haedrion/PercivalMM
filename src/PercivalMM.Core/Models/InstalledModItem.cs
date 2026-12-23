using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace PercivalMM.Core.Models
{
    public enum ModTier
    {
        Core,
        Assets
    }

    public enum UpdateBadgeTheme
    {
        GeneralCyan,
        Runtime17104Purple,
        Runtime161170Amber
    }

    public class InstalledModItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        private string _name = string.Empty;
        public string Name
        {
            get => _name;
            set
            {
                if (_name != value)
                {
                    _name = value;
                    OnPropertyChanged();
                }
            }
        }

        public string FolderPath { get; set; } = string.Empty;
        public string ModType { get; set; } = "MOD";
        private int _priority;
        public int Priority
        {
            get => _priority;
            set
            {
                if (_priority != value)
                {
                    _priority = value;
                    OnPropertyChanged();
                }
            }
        }

        private bool _isEnabled;
        public bool IsEnabled
        {
            get => _isEnabled;
            set
            {
                if (_isEnabled != value)
                {
                    _isEnabled = value;
                    OnPropertyChanged();
                }
            }
        }

        private bool _isBatchSelected;
        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsBatchSelected
        {
            get => _isBatchSelected;
            set
            {
                if (_isBatchSelected != value)
                {
                    _isBatchSelected = value;
                    OnPropertyChanged();
                }
            }
        }

        public ModTier Tier { get; set; } = ModTier.Core;
        public ModItemKind ItemKind { get; set; } = ModItemKind.StandardMod;
        public string CategoryGroup { get; set; } = "General";
        public string? StagingPath { get; set; }
        public bool DeployToGameRoot { get; set; }
        public bool RequiresD3d11Override { get; set; }
        public bool RequiresDxgiOverride { get; set; }
                private int? _nexusModId;
        public int? NexusModId
        {
            get => _nexusModId;
            set
            {
                if (_nexusModId != value)
                {
                    _nexusModId = value;
                    OnPropertyChanged();
                }
            }
        }

        private string? _modPageUrl;
        public string? ModPageUrl
        {
            get => _modPageUrl;
            set
            {
                if (_modPageUrl != value)
                {
                    _modPageUrl = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(HasModPageUrl));
                    OnPropertyChanged(nameof(ModLinkTooltip));   
                }
            }
        }

        [System.Text.Json.Serialization.JsonIgnore]
        public bool HasModPageUrl => !string.IsNullOrWhiteSpace(ModPageUrl);

        [System.Text.Json.Serialization.JsonIgnore]
        public string ModLinkTooltip => HasModPageUrl
            ? $"Open Mod Page: {ModPageUrl}"
            : "Set or paste Nexus / Online Mod URL";
        private string? _installedVersion;
        public string? InstalledVersion
        {
            get => _installedVersion;
            set
            {
                if (_installedVersion != value)
                {
                    _installedVersion = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(HasUpdateAvailable));
                    OnPropertyChanged(nameof(UpdateBadgeText));
                    OnPropertyChanged(nameof(UpdateTooltip));

                }
            }
        }

        private string? _latestVersion;
        public string? LatestVersion
        {
            get => _latestVersion;
            set
            {
                if (_latestVersion != value)
                {
                    _latestVersion = value;
                    OnPropertyChanged();
                    NotifyUpdateBadgeChanged();
                }
            }
        }

        private bool _forceShowAlignedBadge;
        public bool ForceShowAlignedBadge
        {
            get => _forceShowAlignedBadge;
            set
            {
                if (_forceShowAlignedBadge != value)
                {
                    _forceShowAlignedBadge = value;
                    OnPropertyChanged();
                    NotifyUpdateBadgeChanged();
                }
            }
        }

        private UpdateBadgeTheme _badgeTheme = UpdateBadgeTheme.GeneralCyan;
        public UpdateBadgeTheme BadgeTheme
        {
            get => _badgeTheme;
            set
            {
                if (_badgeTheme != value)
                {
                    _badgeTheme = value;
                    OnPropertyChanged();
                    NotifyUpdateBadgeChanged();
                }
            }
        }

        private void NotifyUpdateBadgeChanged()
        {
            OnPropertyChanged(nameof(HasUpdateAvailable));
            OnPropertyChanged(nameof(UpdateBadgeText));
            OnPropertyChanged(nameof(UpdateTooltip));
            OnPropertyChanged(nameof(UpdateBadgeBorderHex));
            OnPropertyChanged(nameof(UpdateBadgeForegroundHex));
            OnPropertyChanged(nameof(UpdateBadgeBackgroundHex));
        }

        [System.Text.Json.Serialization.JsonIgnore]
        public bool HasUpdateAvailable =>
            !string.IsNullOrWhiteSpace(LatestVersion) &&
            (ForceShowAlignedBadge ||
             (!string.IsNullOrWhiteSpace(InstalledVersion) &&
              PercivalMM.Core.Services.NexusUpdateService.IsNewerVersion(InstalledVersion, LatestVersion)));

        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsDowngradeTarget =>
            ForceShowAlignedBadge &&
            !string.IsNullOrWhiteSpace(InstalledVersion) &&
            !string.IsNullOrWhiteSpace(LatestVersion) &&
            PercivalMM.Core.Services.NexusUpdateService.IsNewerVersion(LatestVersion, InstalledVersion);

        [System.Text.Json.Serialization.JsonIgnore]
        public string UpdateBadgeText => HasUpdateAvailable
            ? $"{(IsDowngradeTarget ? "⬇" : "⬆")} {LatestVersion}"
            : string.Empty;

        [System.Text.Json.Serialization.JsonIgnore]
        public string UpdateBadgeBorderHex => BadgeTheme switch
        {
            UpdateBadgeTheme.Runtime17104Purple => "#A855F7",
            UpdateBadgeTheme.Runtime161170Amber => "#F59E0B",
            _ => "#38BDF8"
        };

        [System.Text.Json.Serialization.JsonIgnore]
        public string UpdateBadgeForegroundHex => BadgeTheme switch
        {
            UpdateBadgeTheme.Runtime17104Purple => "#C084FC",
            UpdateBadgeTheme.Runtime161170Amber => "#FBBF24",
            _ => "#38BDF8"
        };

        [System.Text.Json.Serialization.JsonIgnore]
        public string UpdateBadgeBackgroundHex => BadgeTheme switch
        {
            UpdateBadgeTheme.Runtime17104Purple => "#1E162B",
            UpdateBadgeTheme.Runtime161170Amber => "#261E12",
            _ => "#0F293A"
        };

        [System.Text.Json.Serialization.JsonIgnore]
        public string UpdateTooltip => HasUpdateAvailable
            ? (ForceShowAlignedBadge
                ? $"Runtime-aligned version available on Nexus! Installed: {InstalledVersion ?? "unknown"} → Target Build: {LatestVersion}"
                : $"Update available on Nexus! Installed: {InstalledVersion} → Latest: {LatestVersion}")
            : string.Empty;

        public bool IsSeparator => ItemKind == ModItemKind.Separator;

        private string _accentColorHex = "#E54E00";
        public string AccentColorHex
        {
            get => _accentColorHex;
            set
            {
                string normalized = NormalizeHex(value);
                if (_accentColorHex != normalized)
                {
                    _accentColorHex = normalized;
                    OnPropertyChanged();
                    NotifySeparatorStyleChanged();
                }
            }
        }
// Add near InstalledVersion / LatestVersion in InstalledModItem.cs:
        private DateTime? _installedAtUtc;
        public DateTime? InstalledAtUtc
        {
            get => _installedAtUtc;
            set
            {
                if (_installedAtUtc != value)
                {
                    _installedAtUtc = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(InstalledDateText));
                    OnPropertyChanged(nameof(InstalledDateTooltip));
                }
            }
        }

        [System.Text.Json.Serialization.JsonIgnore]
        public string InstalledDateText => InstalledAtUtc.HasValue
            ? InstalledAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd")
            : "—";

        [System.Text.Json.Serialization.JsonIgnore]
        public string InstalledDateTooltip => InstalledAtUtc.HasValue
            ? $"Installed: {InstalledAtUtc.Value.ToLocalTime():yyyy-MM-dd HH:mm:ss}"
            : "Install date unknown";

        private int _rigImpactBlocks = 1;
        [System.Text.Json.Serialization.JsonIgnore]
        public int RigImpactBlocks
        {
            get => _rigImpactBlocks;
            set
            {
                int clamped = Math.Clamp(value, 1, 3);
                if (_rigImpactBlocks != clamped)
                {
                    _rigImpactBlocks = clamped;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(RigPip2BackgroundHex));
                    OnPropertyChanged(nameof(RigPip3BackgroundHex));
                }
            }
        }

        private string _rigImpactColorHex = "#4ADE80";
        [System.Text.Json.Serialization.JsonIgnore]
        public string RigImpactColorHex
        {
            get => _rigImpactColorHex;
            set
            {
                if (_rigImpactColorHex != value)
                {
                    _rigImpactColorHex = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(RigPip2BackgroundHex));
                    OnPropertyChanged(nameof(RigPip3BackgroundHex));
                }
            }
        }

        [System.Text.Json.Serialization.JsonIgnore]
        public string RigPip2BackgroundHex => RigImpactBlocks >= 2 ? RigImpactColorHex : "#1f1f27";

        [System.Text.Json.Serialization.JsonIgnore]
        public string RigPip3BackgroundHex => RigImpactBlocks >= 3 ? RigImpactColorHex : "#1f1f27";

        private string _rigImpactTooltip = "⚖️ Mod Rig Impact: LIGHT (1/3)";
        [System.Text.Json.Serialization.JsonIgnore]
        public string RigImpactTooltip
        {
            get => _rigImpactTooltip;
            set
            {
                if (_rigImpactTooltip != value)
                {
                    _rigImpactTooltip = value;
                    OnPropertyChanged();
                }
            }
        }

        private int _separatorLevel = 1;
        public int SeparatorLevel
        {
            get => _separatorLevel;
            set
            {
                int clamped = Math.Clamp(value, 1, 4);
                if (_separatorLevel != clamped)
                {
                    _separatorLevel = clamped;
                    OnPropertyChanged();
                    NotifySeparatorStyleChanged();
                }
            }
        }

        private bool _isEditingName;
        public bool IsEditingName
        {
            get => _isEditingName;
            set
            {
                if (_isEditingName != value)
                {
                    _isEditingName = value;
                    OnPropertyChanged();
                }
            }
        }

        private void NotifySeparatorStyleChanged()
        {
            OnPropertyChanged(nameof(SeparatorBackgroundHex));
            OnPropertyChanged(nameof(SeparatorBorderBrushHex));
            OnPropertyChanged(nameof(SeparatorTextColorHex));
            OnPropertyChanged(nameof(SeparatorMargin));
            OnPropertyChanged(nameof(TierBadgeText));
        }

        // Translucent category-colored background tint (#AARRGGBB) so each category stands out visually
        public string SeparatorBackgroundHex
        {
            get
            {
                string rgb = AccentColorHex.Length == 7 ? AccentColorHex[1..] : "E54E00";
                string alpha = SeparatorLevel switch
                {
                    1 => "28", // Strongest tint for Major category header
                    2 => "1C", // Medium tint for Sub-section
                    3 => "14", // Light tint for Category group
                    _ => "0D"  // Subtle tint for Micro/Patch divider
                };
                return $"#{alpha}{rgb}";
            }
        }

        public string SeparatorBorderBrushHex => AccentColorHex;
        public string SeparatorTextColorHex => AccentColorHex;

        public string SeparatorMargin => SeparatorLevel switch
        {
            1 => "0,6,0,4",
            2 => "14,3,0,3",
            3 => "28,2,0,2",
            _ => "42,2,0,2"
        };

        public string TierBadgeText => $"L{SeparatorLevel}";

        private static string NormalizeHex(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "#E54E00";
            string s = raw.Trim();
            if (!s.StartsWith('#')) s = "#" + s;
            if (s.Length == 9) s = "#" + s[3..]; // strip alpha if pasted
            if (s.Length != 7) return "#E54E00";
            for (int i = 1; i < 7; i++)
            {
                char c = s[i];
                bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!isHex) return "#E54E00";
            }
            return s.ToUpperInvariant();
        }

        private bool _isCollapsed;
        public bool IsCollapsed
        {
            get => _isCollapsed;
            set
            {
                if (_isCollapsed != value)
                {
                    _isCollapsed = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(CollapseGlyph));
                }
            }
        }

        private bool _isVisibleInGrid = true;
        public bool IsVisibleInGrid
        {
            get => _isVisibleInGrid;
            set
            {
                if (_isVisibleInGrid != value)
                {
                    _isVisibleInGrid = value;
                    OnPropertyChanged();
                }
            }
        }

        public string CollapseGlyph => IsCollapsed ? "▶" : "▼";
                private string _conflictBadgeText = string.Empty;
        public string ConflictBadgeText
        {
            get => _conflictBadgeText;
            set
            {
                if (_conflictBadgeText != value)
                {
                    _conflictBadgeText = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(HasConflicts));
                }
            }
        }

        private string _conflictBadgeColorHex = "#A1A1AA";
        public string ConflictBadgeColorHex
        {
            get => _conflictBadgeColorHex;
            set
            {
                // Reserve Purple/Amber strictly for runtime/version badges and Red strictly for CTD blockers:
                // Keep pure overwrite winners Green (#4ADE80 / #22C55E) and all other overwrite states Muted Grey (#A1A1AA).
                bool isWinnerGreen = string.Equals(value, "#4ADE80", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(value, "#22C55E", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(value, "#16A34A", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(value, "#86EFAC", StringComparison.OrdinalIgnoreCase);
                string mapped = isWinnerGreen ? value : "#A1A1AA";
                if (_conflictBadgeColorHex != mapped)
                {
                    _conflictBadgeColorHex = mapped;
                    OnPropertyChanged();
                }
            }
        }

        private string _incompatibilityReason = string.Empty;
        [System.Text.Json.Serialization.JsonIgnore]
        public string IncompatibilityReason
        {
            get => _incompatibilityReason;
            set
            {
                if (_incompatibilityReason != value)
                {
                    _incompatibilityReason = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsVersionIncompatible));
                    OnPropertyChanged(nameof(IncompatibleBadgeText));
                }
            }
        }

        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsVersionIncompatible => !string.IsNullOrWhiteSpace(IncompatibilityReason);

        [System.Text.Json.Serialization.JsonIgnore]
        public string IncompatibleBadgeText => IsVersionIncompatible ? "⛔ Incompatible" : string.Empty;

        private string _conflictTooltip = string.Empty;
        public string ConflictTooltip
        {
            get => _conflictTooltip;
            set
            {
                if (_conflictTooltip != value)
                {
                    _conflictTooltip = value;
                    OnPropertyChanged();
                }
            }
        }
        private string _sectionColorHex = string.Empty;
        public string SectionColorHex
        {
            get => _sectionColorHex;
            set
            {
                string normalized = string.IsNullOrWhiteSpace(value) ? string.Empty : NormalizeHex(value);
                if (_sectionColorHex != normalized)
                {
                    _sectionColorHex = normalized;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(ModRowBackgroundHex));
                    OnPropertyChanged(nameof(ModRowLeftBorderBrushHex));
                }
            }
        }

        private int _sectionDepth;
        public int SectionDepth
        {
            get => _sectionDepth;
            set
            {
                int clamped = Math.Clamp(value, 0, 4);
                if (_sectionDepth != clamped)
                {
                    _sectionDepth = clamped;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(ModRowMargin));
                }
            }
        }

        private bool _isAlternateRowInSection;
        public bool IsAlternateRowInSection
        {
            get => _isAlternateRowInSection;
            set
            {
                if (_isAlternateRowInSection != value)
                {
                    _isAlternateRowInSection = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(ModRowBackgroundHex));
                }
            }
        }

        public string ModRowBackgroundHex
        {
            get
            {
                if (string.IsNullOrEmpty(SectionColorHex))
                    return IsAlternateRowInSection ? "#14141a" : "#18181f";

                string rgb = SectionColorHex.Length == 7 ? SectionColorHex[1..] : "18181f";
                string alpha = IsAlternateRowInSection ? "0A" : "14";
                return $"#{alpha}{rgb}";
            }
        }

        public string ModRowLeftBorderBrushHex =>
            string.IsNullOrEmpty(SectionColorHex) ? "#27272a" : SectionColorHex;

        public string ModRowMargin =>
            SectionDepth > 0 ? $"{SectionDepth * 10},0,0,4" : "0,0,0,4";

        public bool HasConflicts => !string.IsNullOrEmpty(ConflictBadgeText);

    }

    public enum ModItemKind
    {
        StandardMod = 0,
        TextureAssetPack = 1,
        Separator = 2
    }
}
