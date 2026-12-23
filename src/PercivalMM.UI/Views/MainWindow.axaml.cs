using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using PercivalMM.Core.Models;
using PercivalMM.Core.Services;
using PercivalMM.UI.ViewModels;

namespace PercivalMM.UI.Views;

public partial class MainWindow : Window
{
    private Point _dragStartPoint;
    private InstalledModItem? _dragCandidate;
    private bool _isDraggingMod;
    private Border? _lastDropHighlightBorder;

    public MainWindow()
    {
        InitializeComponent();
        StartGrailBubbleAnimator();
        AddHandler(DragDrop.DragOverEvent, OnModRowDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnModRowDragLeave);
        AddHandler(DragDrop.DropEvent, OnModRowDrop);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainWindowViewModel vm)
            {
                vm.ConfirmBulkToggleAsync = ShowConfirmBulkToggleDialogAsync;
            }
        };
    }

    private async Task<bool> ShowConfirmBulkToggleDialogAsync(bool enableAll, int modCount, string profileName)
    {
        bool approved = false;
        string actionWord = enableAll ? "ENABLE ALL" : "DISABLE ALL";
        string accentHex = enableAll ? "#22c55e" : "#E54E00";

        var confirmBtn = new Button
        {
            Content = enableAll ? $"✅ Yes, Enable All ({modCount})" : $"⚠️ Yes, Disable All ({modCount})",
            Background = Brush.Parse(accentHex),
            Foreground = Brushes.White,
            FontWeight = Avalonia.Media.FontWeight.Bold,
            Padding = new Thickness(12, 6)
        };

        var cancelBtn = new Button
        {
            Content = "Cancel",
            Background = Brush.Parse("#27272a"),
            Foreground = Brush.Parse("#e4e4e7"),
            Padding = new Thickness(12, 6)
        };

        var dialog = new Window
        {
            Title = $"Confirm Global {actionWord}",
            Width = 460,
            Height = 195,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Background = Brush.Parse("#1e1e24"),
            Content = new StackPanel
            {
                Margin = new Thickness(18),
                Spacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"Are you sure you want to {actionWord} ({modCount} mods) in profile '{profileName}'?\n\nTip: Use a section header's toggle button if you only want to toggle one section. You can also click '↩️ Undo' immediately afterward.",
                        Foreground = Brush.Parse("#f4f4f5"),
                        FontSize = 12.5,
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap
                    },
                    new StackPanel
                    {
                        Orientation = Avalonia.Layout.Orientation.Horizontal,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { cancelBtn, confirmBtn }
                    }
                }
            }
        };

        confirmBtn.Click += (_, _) => { approved = true; dialog.Close(); };
        cancelBtn.Click += (_, _) => dialog.Close();

        await dialog.ShowDialog(this);
        return approved;
    }

    private async void OnRestoreProfileHistoryClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || vm.SelectedProfile == null) return;

        var snapshots = vm.GetSelectedProfileHistory();
        if (snapshots.Count == 0)
        {
            vm.TelemetryLogStreamText = $"ℹ️ [Profile History] No prior snapshots saved yet for '{vm.SelectedProfile.Name}'.\n{vm.TelemetryLogStreamText}";
            return;
        }

        var listBox = new ListBox
        {
            ItemsSource = snapshots,
            SelectedIndex = 0,
            Height = 290,
            Background = Brush.Parse("#121216"),
            BorderBrush = Brush.Parse("#3f3f46"),
            Foreground = Brush.Parse("#f5f5f6")
        };

        var modFilterBox = new TextBox
        {
            Watermark = "🔍 Filter enabled mods in snapshot...",
            Background = Brush.Parse("#121216"),
            BorderBrush = Brush.Parse("#3f3f46"),
            Foreground = Brush.Parse("#f5f5f6"),
            FontSize = 11.5
        };

        var enabledModsViewer = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            Height = 258,
            Background = Brush.Parse("#121216"),
            BorderBrush = Brush.Parse("#3f3f46"),
            Foreground = Brush.Parse("#d4d4d8"),
            FontSize = 11.5,
            TextWrapping = Avalonia.Media.TextWrapping.NoWrap
        };

        void RefreshEnabledViewer()
        {
            if (listBox.SelectedItem is not ProfileService.ProfileHistorySnapshot snap)
            {
                enabledModsViewer.Text = string.Empty;
                return;
            }

            string q = modFilterBox.Text?.Trim() ?? string.Empty;
            var filtered = string.IsNullOrEmpty(q)
                ? snap.EnabledModNames
                : snap.EnabledModNames.Where(n => n.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

            var lines = filtered.Select((name, idx) => $"{idx + 1}. {name}").ToList();
            if (snap.EnabledRootNames.Count > 0)
            {
                lines.Add(string.Empty);
                lines.Add("=== [Root] ENB & ReShade ===");
                lines.AddRange(snap.EnabledRootNames.Select(r => $"• {r}"));
            }

            enabledModsViewer.Text = lines.Count > 0
                ? string.Join(Environment.NewLine, lines)
                : "(No matching enabled mods in this snapshot)";
        }

        listBox.SelectionChanged += (_, _) => RefreshEnabledViewer();
        modFilterBox.TextChanged += (_, _) => RefreshEnabledViewer();
        RefreshEnabledViewer();

        var pinBtn = new Button
        {
            Content = "⭐ Pin / Unpin",
            Background = Brush.Parse("#27272a"),
            BorderBrush = Brush.Parse("#fbbf24"),
            BorderThickness = new Thickness(1),
            Foreground = Brush.Parse("#fbbf24"),
            FontWeight = Avalonia.Media.FontWeight.SemiBold,
            Padding = new Thickness(10, 6)
        };

        var copyListBtn = new Button
        {
            Content = "📋 Copy Enabled List",
            Background = Brush.Parse("#27272a"),
            BorderBrush = Brush.Parse("#38bdf8"),
            BorderThickness = new Thickness(1),
            Foreground = Brush.Parse("#38bdf8"),
            Padding = new Thickness(10, 6)
        };

        var restoreBtn = new Button
        {
            Content = "⏪ Restore Selected Snapshot",
            Background = Brush.Parse("#E54E00"),
            Foreground = Brushes.White,
            FontWeight = Avalonia.Media.FontWeight.Bold,
            Padding = new Thickness(12, 6)
        };

        var cancelBtn = new Button
        {
            Content = "Close",
            Background = Brush.Parse("#27272a"),
            Foreground = Brush.Parse("#e4e4e7"),
            Padding = new Thickness(10, 6)
        };

        var columnsGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("310, 12, *")
        };

        var leftCol = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "Saved Snapshots (⭐ = Protected):", Foreground = Brush.Parse("#a1a1aa"), FontSize = 11.5, FontWeight = Avalonia.Media.FontWeight.Bold },
                listBox
            }
        };
        Grid.SetColumn(leftCol, 0);

        var rightCol = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "Enabled Mods in Selected Snapshot:", Foreground = Brush.Parse("#a1a1aa"), FontSize = 11.5, FontWeight = Avalonia.Media.FontWeight.Bold },
                modFilterBox,
                enabledModsViewer
            }
        };
        Grid.SetColumn(rightCol, 2);

        columnsGrid.Children.Add(leftCol);
        columnsGrid.Children.Add(rightCol);

        var dialog = new Window
        {
            Title = $"Profile History & Enabled Mod Viewer — {vm.SelectedProfile.Name}",
            Width = 840,
            Height = 435,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = true,
            Background = Brush.Parse("#1e1e24"),
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 10,
                Children =
                {
                    columnsGrid,
                    new StackPanel
                    {
                        Orientation = Avalonia.Layout.Orientation.Horizontal,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { pinBtn, copyListBtn, cancelBtn, restoreBtn }
                    }
                }
            }
        };

        pinBtn.Click += (_, _) =>
        {
            if (listBox.SelectedItem is ProfileService.ProfileHistorySnapshot snap)
            {
                string updatedPath = vm.TogglePinSelectedProfileHistory(snap.FilePath);
                var updatedList = vm.GetSelectedProfileHistory();
                listBox.ItemsSource = updatedList;
                int newIdx = updatedList.FindIndex(s => s.FilePath.Equals(updatedPath, StringComparison.OrdinalIgnoreCase));
                listBox.SelectedIndex = newIdx >= 0 ? newIdx : 0;
            }
        };

        copyListBtn.Click += async (_, _) =>
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel?.Clipboard != null && !string.IsNullOrWhiteSpace(enabledModsViewer.Text))
            {
                await topLevel.Clipboard.SetTextAsync(enabledModsViewer.Text);
                vm.TelemetryLogStreamText = $"📋 [Profile History] Copied enabled mod list to clipboard.\n{vm.TelemetryLogStreamText}";
            }
        };

        restoreBtn.Click += (_, _) =>
        {
            if (listBox.SelectedItem is ProfileService.ProfileHistorySnapshot snap)
            {
                vm.RestoreSelectedProfileHistory(snap.FilePath);
                dialog.Close();
            }
        };

        cancelBtn.Click += (_, _) => dialog.Close();

        await dialog.ShowDialog(this);
    }

    private void OnSwatchClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn &&
            btn.Tag is string hex &&
            btn.DataContext is InstalledModItem item &&
            DataContext is MainWindowViewModel vm)
        {
            item.AccentColorHex = hex;
            vm.SaveSeparatorStyle(item);
        }
    }

    private void OnModRowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed &&
            sender is Border rightClickBorder &&
            rightClickBorder.DataContext is InstalledModItem rightClickMod &&
            DataContext is MainWindowViewModel rightClickVm)
        {
            var menu = rightClickBorder.ContextMenu ?? new ContextMenu();
            BuildModContextMenu(menu, rightClickMod, rightClickVm, includeLinkActions: true);
            rightClickBorder.ContextMenu = menu;
            menu.Open(rightClickBorder);
            e.Handled = true;
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Source is Visual v &&
            (v.FindAncestorOfType<Button>(true) != null ||
             v.FindAncestorOfType<CheckBox>(true) != null ||
             v.FindAncestorOfType<TextBox>(true) != null))
        {
            _dragCandidate = null;
            return;
        }

        if (sender is Border border && border.DataContext is InstalledModItem item)
        {
            _dragStartPoint = e.GetPosition(this);
            _dragCandidate = item;
            _isDraggingMod = false;
        }
    }

    private async void OnModReinstallButtonClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control ctrl &&
            ctrl.DataContext is InstalledModItem mod &&
            DataContext is MainWindowViewModel vm)
        {
            string? cachedArchive = Directory.Exists(vm.DiscoveredGamePathText)
                ? ModInstaller.TryFindArchiveForMod(vm.DiscoveredGamePathText, mod, vm.SelectedGame.GameName)
                : null;
            await PromptAndReinstallModAsync(mod, vm, cachedArchive);
        }
    }

    private async void OnModRowPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragCandidate == null || _isDraggingMod || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        Point current = e.GetPosition(this);
        if (Math.Abs(current.X - _dragStartPoint.X) < 6 && Math.Abs(current.Y - _dragStartPoint.Y) < 6)
            return;

        _isDraggingMod = true;
        var itemToDrag = _dragCandidate;
        _dragCandidate = null;

        var data = new DataObject();
        data.Set("PercivalModItem", itemToDrag);
        await DragDrop.DoDragDrop(e, data, DragDropEffects.Move);

        ClearDropHighlight();
        _isDraggingMod = false;
    }

    private void OnModRowDragOver(object? sender, DragEventArgs e)
    {
        if (!e.Data.Contains("PercivalModItem"))
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }

        e.DragEffects = DragDropEffects.Move;
        if (e.Source is Visual v)
        {
            var targetBorder = v.FindAncestorOfType<Border>(true);
            while (targetBorder != null && targetBorder.DataContext is not InstalledModItem)
                targetBorder = targetBorder.FindAncestorOfType<Border>(false);

            if (targetBorder != null && targetBorder != _lastDropHighlightBorder)
            {
                ClearDropHighlight();
                _lastDropHighlightBorder = targetBorder;
                _lastDropHighlightBorder.BorderBrush = Brush.Parse("#E54E00");
                _lastDropHighlightBorder.BorderThickness = new Thickness(0, 2, 0, 0);
            }
        }
    }

    private void OnModRowDragLeave(object? sender, DragEventArgs e)
    {
        ClearDropHighlight();
    }

    private void OnModRowDrop(object? sender, DragEventArgs e)
    {
        ClearDropHighlight();
        if (!e.Data.Contains("PercivalModItem") || DataContext is not MainWindowViewModel vm) return;
        if (e.Data.Get("PercivalModItem") is not InstalledModItem sourceItem) return;

        if (e.Source is Visual v)
        {
            var targetBorder = v.FindAncestorOfType<Border>(true);
            while (targetBorder != null && targetBorder.DataContext is not InstalledModItem)
                targetBorder = targetBorder.FindAncestorOfType<Border>(false);

            if (targetBorder?.DataContext is InstalledModItem targetItem && sourceItem != targetItem)
            {
                vm.MoveModToTarget(sourceItem, targetItem);
            }
        }
    }
       private void ClearDropHighlight()
    {
        if (_lastDropHighlightBorder != null)
        {
            if (_lastDropHighlightBorder.DataContext is InstalledModItem item)
            {
                if (item.IsSeparator)
                {
                    _lastDropHighlightBorder.BorderBrush = Brush.Parse(item.SeparatorBorderBrushHex);
                    _lastDropHighlightBorder.BorderThickness = new Thickness(3, 0, 0, 1);
                }
                else
                {
                    _lastDropHighlightBorder.BorderBrush = Brush.Parse(item.ModRowLeftBorderBrushHex);
                    _lastDropHighlightBorder.BorderThickness = new Thickness(3, 0, 0, 0);
                }
            }
            _lastDropHighlightBorder = null;
        }
    }

    private void OnModContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (sender is ContextMenu menu && menu.DataContext is InstalledModItem mod && DataContext is MainWindowViewModel vm)
        {
            BuildModContextMenu(menu, mod, vm, includeLinkActions: true);
        }
    }

    private void OnBatchMoveSelectedClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || DataContext is not MainWindowViewModel vm) return;

        int count = vm.BatchSelectedCount;
        if (count == 0) return;

        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = $"📦 Move {count} Selected Mod(s) to...", IsEnabled = false });
        menu.Items.Add(new Separator());

        var sections = vm.CoreMods.Where(m => m.IsSeparator).ToList();
        foreach (var sec in sections)
        {
            string indent = new string(' ', (sec.SeparatorLevel - 1) * 3);
            var item = new MenuItem
            {
                Header = $"{indent}[L{sec.SeparatorLevel}] {sec.Name}",
                Foreground = Brush.Parse(sec.SeparatorTextColorHex)
            };
            item.Click += (_, _) => vm.SendBatchSelectedToSection(sec);
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());

        var topItem = new MenuItem { Header = "⬆️ Top of Load Order (#1)" };
        topItem.Click += (_, _) => vm.SendBatchSelectedToEdge(toTop: true);
        menu.Items.Add(topItem);

        var bottomItem = new MenuItem { Header = "⬇️ Bottom of Load Order" };
        bottomItem.Click += (_, _) => vm.SendBatchSelectedToEdge(toTop: false);
        menu.Items.Add(bottomItem);

        menu.Open(btn);
    }

    private void OnSendToSectionButtonClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is InstalledModItem mod && DataContext is MainWindowViewModel vm)
        {
            var menu = new ContextMenu();
            BuildModContextMenu(menu, mod, vm, includeLinkActions: false);
            menu.Open(btn);
        }
    }

    private void OnModLinkButtonClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is InstalledModItem mod && DataContext is MainWindowViewModel vm)
        {
            if (mod.HasModPageUrl)
                vm.OpenModPageCommand.Execute(mod);
        }
    }

    private void BuildModContextMenu(ContextMenu menu, InstalledModItem mod, MainWindowViewModel vm, bool includeLinkActions)
    {
        menu.Items.Clear();

        if (includeLinkActions && !mod.IsSeparator)
        {
            string? cachedArchive = Directory.Exists(vm.DiscoveredGamePathText)
                ? ModInstaller.TryFindArchiveForMod(vm.DiscoveredGamePathText, mod, vm.SelectedGame.GameName)
                : null;

            var reinstallItem = new MenuItem
            {
                Header = !string.IsNullOrEmpty(cachedArchive)
                    ? $"🔄 Reinstall / Re-run FOMOD ({Path.GetFileName(cachedArchive)})"
                    : "🔄 Reinstall / Re-run FOMOD (Select Archive...)",
                Foreground = Brush.Parse("#4ade80")
            };
            reinstallItem.Click += async (_, _) => await PromptAndReinstallModAsync(mod, vm, cachedArchive);
            menu.Items.Add(reinstallItem);
            menu.Items.Add(new Separator());

            var openUrlItem = new MenuItem
            {
                Header = mod.HasModPageUrl
                    ? $"🌐 Open Mod Page ({mod.ModPageUrl})"
                    : "🌐 Open Mod Page (No URL set)",
                IsEnabled = mod.HasModPageUrl,
                Foreground = Brush.Parse("#38bdf8")
            };
            openUrlItem.Click += (_, _) => vm.OpenModPageCommand.Execute(mod);
            menu.Items.Add(openUrlItem);

            var editUrlItem = new MenuItem
            {
                Header = "🔗 Set / Edit Mod URL or Nexus ID..."
            };
            editUrlItem.Click += async (_, _) => await PromptEditModUrlAsync(mod, vm);
            menu.Items.Add(editUrlItem);

            menu.Items.Add(new Separator());
        }

        int batchCount = !mod.IsSeparator && mod.IsBatchSelected ? vm.BatchSelectedCount : 0;
        bool moveAsBatch = batchCount > 1;

        var header = new MenuItem
        {
            Header = moveAsBatch
                ? $"📦 Move {batchCount} Batch-Selected Mods to..."
                : $"📂 Send '{mod.Name}' to...",
            IsEnabled = false
        };
        menu.Items.Add(header);
        menu.Items.Add(new Separator());

        var sections = vm.CoreMods.Where(m => m.IsSeparator).ToList();
        if (sections.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "(No sections created yet — click '+ Section' or 'Section Templates')", IsEnabled = false });
        }
        else
        {
            foreach (var sec in sections)
            {
                string indent = new string(' ', (sec.SeparatorLevel - 1) * 3);
                var item = new MenuItem
                {
                    Header = $"{indent}[L{sec.SeparatorLevel}] {sec.Name}",
                    Foreground = Brush.Parse(sec.SeparatorTextColorHex)
                };
                item.Click += (_, _) =>
                {
                    if (moveAsBatch) vm.SendBatchSelectedToSection(sec);
                    else vm.SendModToSection(mod, sec);
                };
                menu.Items.Add(item);
            }
        }

        menu.Items.Add(new Separator());

        var topItem = new MenuItem { Header = moveAsBatch ? $"⬆️ Top of Load Order ({batchCount} mods)" : "⬆️ Top of Load Order (#1)" };
        topItem.Click += (_, _) =>
        {
            if (moveAsBatch) vm.SendBatchSelectedToEdge(toTop: true);
            else vm.SendModToEdge(mod, toTop: true);
        };
        menu.Items.Add(topItem);

        var bottomItem = new MenuItem { Header = moveAsBatch ? $"⬇️ Bottom of Load Order ({batchCount} mods)" : "⬇️ Bottom of Load Order" };
        bottomItem.Click += (_, _) =>
        {
            if (moveAsBatch) vm.SendBatchSelectedToEdge(toTop: false);
            else vm.SendModToEdge(mod, toTop: false);
        };
        menu.Items.Add(bottomItem);
    }

    private async Task PromptAndReinstallModAsync(InstalledModItem mod, MainWindowViewModel vm, string? cachedArchivePath)
    {
        string? archiveToUse = cachedArchivePath;

        if (string.IsNullOrEmpty(archiveToUse) || !File.Exists(archiveToUse))
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel == null) return;

            var downloadsPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads");
            var suggestedFolder = await topLevel.StorageProvider.TryGetFolderFromPathAsync(downloadsPath);

            var archiveFileType = new FilePickerFileType("Mod Archives (.zip, .7z, .rar)")
            {
                Patterns = new[] { "*.zip", "*.7z", "*.rar" }
            };

            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = $"Select Archive to Reinstall / Re-run FOMOD for '{mod.Name}'",
                AllowMultiple = false,
                SuggestedStartLocation = suggestedFolder,
                FileTypeFilter = new[] { archiveFileType }
            });

            var selected = files.FirstOrDefault();
            if (selected == null) return;
            archiveToUse = selected.Path.LocalPath;
        }

        await vm.ReinstallOrRerunFomodAsync(mod, archiveToUse);
    }

    private async Task PromptEditModUrlAsync(InstalledModItem mod, MainWindowViewModel vm)
    {
        var inputBox = new TextBox
        {
            Text = mod.ModPageUrl ?? string.Empty,
            Watermark = "Paste URL (https://...) or Nexus Mod ID (e.g. 1137)...",
            Background = Brush.Parse("#121216"),
            BorderBrush = Brush.Parse("#3f3f46"),
            Foreground = Brush.Parse("#f5f5f6"),
            Padding = new Thickness(8, 6)
        };

        var saveBtn = new Button
        {
            Content = "💾 Save Link",
            Background = Brush.Parse("#E54E00"),
            Foreground = Brushes.White,
            FontWeight = Avalonia.Media.FontWeight.Bold,
            Padding = new Thickness(12, 6)
        };

        var clearBtn = new Button
        {
            Content = "Clear",
            Background = Brush.Parse("#27272a"),
            Foreground = Brush.Parse("#fca5a5"),
            Padding = new Thickness(10, 6)
        };

        var cancelBtn = new Button
        {
            Content = "Cancel",
            Background = Brush.Parse("#27272a"),
            Foreground = Brush.Parse("#e4e4e7"),
            Padding = new Thickness(10, 6)
        };

        var dialog = new Window
        {
            Title = $"Mod Page Link — {mod.Name}",
            Width = 480,
            Height = 165,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Background = Brush.Parse("#1e1e24"),
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 10,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"Enter a Nexus URL, external URL, or Nexus Mod ID for '{mod.Name}':",
                        Foreground = Brush.Parse("#e4e4e7"),
                        FontSize = 12,
                        TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis
                    },
                    inputBox,
                    new StackPanel
                    {
                        Orientation = Avalonia.Layout.Orientation.Horizontal,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { clearBtn, cancelBtn, saveBtn }
                    }
                }
            }
        };

        saveBtn.Click += (_, _) =>
        {
            vm.SetModPageUrl(mod, inputBox.Text);
            dialog.Close();
        };

        clearBtn.Click += (_, _) =>
        {
            vm.SetModPageUrl(mod, string.Empty);
            dialog.Close();
        };

        cancelBtn.Click += (_, _) => dialog.Close();

        await dialog.ShowDialog(this);
    }

    private async void OnOpenIniEditorClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || !Directory.Exists(vm.DiscoveredGamePathText))
            return;

        var dialog = new IniEditorWindow(vm.DiscoveredGamePathText, vm.SelectedGame.SteamAppId);
        await dialog.ShowDialog(this);
    }

    private async void OnAddCustomProtonToolClicked(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null || DataContext is not MainWindowViewModel vm) return;

        var exeType = new FilePickerFileType("Windows Executable (.exe)")
        {
            Patterns = new[] { "*.exe" }
        };

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Windows Modding Tool (.exe)",
            AllowMultiple = false,
            FileTypeFilter = new[] { exeType }
        });

        var selected = files.FirstOrDefault();
        if (selected == null) return;

        vm.RegisterCustomProtonTool(selected.Path.LocalPath);
    }
     private async Task<(string? SelectedPath, bool BrowseManually, string? BrowseStartDir)> PromptDiscoveredImportSourceAsync(
        string dialogTitle,
        string subtitle,
        System.Collections.Generic.List<Mo2ProfileImportService.DiscoveredImportSource> discovered,
        string? activeGameHint = null)
    {
        string? chosenPath = null;
        bool browseManually = false;
        string? browseStartDir = null;

        // Sort active game's matches to the top so Skyrim/Cyberpunk/etc. appear first
        var ordered = !string.IsNullOrWhiteSpace(activeGameHint)
            ? discovered
                .OrderByDescending(d => d.DisplayLabel.Contains(activeGameHint, StringComparison.OrdinalIgnoreCase))
                .ThenBy(d => d.DisplayLabel, StringComparer.OrdinalIgnoreCase)
                .ToList()
            : discovered;

        var searchBox = new TextBox
        {
            Watermark = "🔍 Filter by game, profile name, or drive (e.g. Skyrim, Passport, Base)...",
            Background = Brush.Parse("#121216"),
            BorderBrush = Brush.Parse("#3f3f46"),
            Foreground = Brush.Parse("#f5f5f6"),
            FontSize = 12
        };

        var listBox = new ListBox
        {
            ItemsSource = ordered,
            SelectedIndex = ordered.Count > 0 ? 0 : -1,
            Height = 210,
            Background = Brush.Parse("#121216"),
            BorderBrush = Brush.Parse("#3f3f46"),
            Foreground = Brush.Parse("#f5f5f6")
        };

        searchBox.TextChanged += (_, _) =>
        {
            string q = searchBox.Text?.Trim() ?? string.Empty;
            var filtered = string.IsNullOrEmpty(q)
                ? ordered
                : ordered.Where(d => d.DisplayLabel.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
            listBox.ItemsSource = filtered;
            listBox.SelectedIndex = filtered.Count > 0 ? 0 : -1;
        };

        var useSelectedBtn = new Button
        {
            Content = "✅ Import Selected",
            IsEnabled = ordered.Count > 0,
            Background = Brush.Parse("#E54E00"),
            Foreground = Brushes.White,
            FontWeight = Avalonia.Media.FontWeight.Bold,
            Padding = new Thickness(12, 6)
        };

        var browseBtn = new Button
        {
            Content = "📁 Browse Drive / Folder...",
            Background = Brush.Parse("#27272a"),
            BorderBrush = Brush.Parse("#38bdf8"),
            BorderThickness = new Thickness(1),
            Foreground = Brush.Parse("#38bdf8"),
            FontWeight = Avalonia.Media.FontWeight.SemiBold,
            Padding = new Thickness(12, 6)
        };
        ToolTip.SetTip(browseBtn, "Opens the folder picker directly at the highlighted item's drive/parent folder");

        var cancelBtn = new Button
        {
            Content = "Cancel",
            Background = Brush.Parse("#27272a"),
            Foreground = Brush.Parse("#e4e4e7"),
            Padding = new Thickness(10, 6)
        };

        var dialog = new Window
        {
            Title = dialogTitle,
            Width = 680,
            Height = 395,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Background = Brush.Parse("#1e1e24"),
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 10,
                Children =
                {
                    new TextBlock
                    {
                        Text = subtitle,
                        Foreground = Brush.Parse("#e4e4e7"),
                        FontSize = 12,
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap
                    },
                    searchBox,
                    listBox,
                    new StackPanel
                    {
                        Orientation = Avalonia.Layout.Orientation.Horizontal,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { cancelBtn, browseBtn, useSelectedBtn }
                    }
                }
            }
        };

        useSelectedBtn.Click += (_, _) =>
        {
            if (listBox.SelectedItem is Mo2ProfileImportService.DiscoveredImportSource src)
            {
                chosenPath = src.Path;
                dialog.Close();
            }
        };

        browseBtn.Click += (_, _) =>
        {
            if (listBox.SelectedItem is Mo2ProfileImportService.DiscoveredImportSource src)
            {
                browseStartDir = File.Exists(src.Path)
                    ? Path.GetDirectoryName(src.Path)
                    : Directory.GetParent(src.Path)?.FullName ?? src.Path;
            }
            browseManually = true;
            dialog.Close();
        };

        cancelBtn.Click += (_, _) => dialog.Close();

        await dialog.ShowDialog(this);
        return (chosenPath, browseManually, browseStartDir);
    }

    private async void OnImportMo2ProfileClicked(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null || DataContext is not MainWindowViewModel vm) return;

        if (!Directory.Exists(vm.DiscoveredGamePathText))
        {
            vm.TelemetryLogStreamText = $"⚠️ [Profile Import] Scan and lock target game folder first.\n{vm.TelemetryLogStreamText}";
            return;
        }

        vm.BeginLoading();
        System.Collections.Generic.List<Mo2ProfileImportService.DiscoveredImportSource> discovered;
        try
        {
            string gameRoot = vm.DiscoveredGamePathText;
            discovered = await Task.Run(() => Mo2ProfileImportService.DiscoverImportableSources(gameRoot)
                .Where(s => s.Kind is "MO2 Profile" or "Percival Profile")
                .ToList());
        }
        finally
        {
            vm.EndLoading();
        }

        string? selectedImportPath = null;
        string? browseStartDir = null;
        if (discovered.Count > 0)
        {
            var (chosenPath, browseManually, startDir) = await PromptDiscoveredImportSourceAsync(
                "Import Profile (PercivalMM & MO2 Auto-Discovery)",
                $"Found {discovered.Count} Percival / MO2 profile(s) across your drives & backups. Pick one below or click 'Browse Drive / Folder...' to open that drive:",
                discovered,
                vm.SelectedGame.DefaultInstallFolderName);

            if (!string.IsNullOrEmpty(chosenPath))
                selectedImportPath = chosenPath;
            else if (!browseManually)
                return;
            else
                browseStartDir = startDir;
        }

        if (string.IsNullOrEmpty(selectedImportPath))
        {
            IStorageFolder? startFolder = !string.IsNullOrEmpty(browseStartDir) && Directory.Exists(browseStartDir)
                ? await topLevel.StorageProvider.TryGetFolderFromPathAsync(browseStartDir)
                : null;

            var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Select Percival Profile Backup Folder or MO2 Profile Folder (modlist.txt / Saves)",
                AllowMultiple = false,
                SuggestedStartLocation = startFolder
            });

            var selectedFolder = folders.FirstOrDefault();
            if (selectedFolder == null) return;
            selectedImportPath = selectedFolder.Path.LocalPath;
        }

        vm.BeginLoading();
        try
        {
            var result = await Task.Run(() => Mo2ProfileImportService.ImportProfileAuto(
                selectedImportPath,
                vm.DiscoveredGamePathText,
                vm.SelectedGame.GameName,
                vm.SelectedGame.SteamAppId,
                vm.CoreMods.ToList(),
                vm.AssetMods.ToList()));

            vm.RefreshInstalledModsGrid();
            vm.RefreshProfiles();
            vm.SelectedProfile = vm.Profiles.FirstOrDefault(p => p.Id == result.Profile.Id) ?? vm.SelectedProfile;

            vm.TelemetryLogStreamText =
                $"🎉 [Profile Import] Imported '{result.Profile.Name}': " +
                $"{result.ImportedSavesCount} save file(s), " +
                $"{result.ImportedActorMeshesCount} character mesh(es), " +
                $"{result.ImportedSeparatorsCount} section(s), " +
                $"{result.MatchedModsCount} matched mod(s), " +
                $"{result.MissingEnabledMods.Count} mod(s) awaiting install.\n" +
                vm.TelemetryLogStreamText;

            if (result.MissingEnabledMods.Count > 0)
            {
                string preview = string.Join(", ", result.MissingEnabledMods.Take(15));
                string suffix = result.MissingEnabledMods.Count > 15 ? $" ... (+{result.MissingEnabledMods.Count - 15} more)" : "";
                vm.TelemetryLogStreamText = $"📋 [Profile Checklist] Enabled mods not installed yet: {preview}{suffix}\n{vm.TelemetryLogStreamText}";
            }
        }
        catch (Exception ex)
        {
            vm.TelemetryLogStreamText = $"❌ [Profile Import Error] {ex.Message}\n{vm.TelemetryLogStreamText}";
        }
        finally
        {
            vm.EndLoading();
        }
    }

    private async void OnImportUnpackedModFoldersClicked(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null || DataContext is not MainWindowViewModel vm) return;

        if (!Directory.Exists(vm.DiscoveredGamePathText))
        {
            vm.TelemetryLogStreamText = $"⚠️ [Mod Folder Import] Scan and lock target game folder first.\n{vm.TelemetryLogStreamText}";
            return;
        }

        vm.BeginLoading();
        System.Collections.Generic.List<Mo2ProfileImportService.DiscoveredImportSource> discoveredLibs;
        try
        {
            string gameRoot = vm.DiscoveredGamePathText;
            discoveredLibs = await Task.Run(() => Mo2ProfileImportService.DiscoverImportableSources(gameRoot)
                .Where(s => s.Kind is "MO2 Mods Library" or "Percival Mods Library")
                .ToList());
        }
        finally
        {
            vm.EndLoading();
        }

        IStorageFolder? suggestedModsFolder = null;
        if (discoveredLibs.Count > 0)
        {
            var (chosenLib, browseManually, startDir) = await PromptDiscoveredImportSourceAsync(
                "Import Unpacked Mods (PercivalMM & MO2 Auto-Discovery)",
                $"Found {discoveredLibs.Count} Percival / MO2 mod library folder(s). Select one to open directly at its mods folder, or click 'Browse Drive / Folder...':",
                discoveredLibs,
                vm.SelectedGame.DefaultInstallFolderName);

            string? targetOpenDir = !string.IsNullOrEmpty(chosenLib) ? chosenLib : startDir;
            if (!string.IsNullOrEmpty(targetOpenDir) && Directory.Exists(targetOpenDir))
                suggestedModsFolder = await topLevel.StorageProvider.TryGetFolderFromPathAsync(targetOpenDir);
            else if (!browseManually)
                return;
        }

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Percival or MO2 Mod Folder(s) (Ctrl+Click or Shift+Click for multi-select)",
            AllowMultiple = true,
            SuggestedStartLocation = suggestedModsFolder
        });

        if (folders == null || folders.Count == 0) return;

        var paths = folders.Select(f => f.Path.LocalPath).ToList();
        var activeProfileSnapshot = vm.SelectedProfile;
        string gamePath = vm.DiscoveredGamePathText;
        string gameName = vm.SelectedGame.GameName;

        vm.BeginLoading();
        try
        {
            var result = await Task.Run(() => Mo2ProfileImportService.ImportUnpackedModFolders(
                paths,
                gamePath,
                gameName,
                activeProfileSnapshot));

            ModContainerService.InvalidateContainerCache();
            ConflictDetectorService.InvalidateCache();
            vm.RefreshInstalledModsGrid();

            if (activeProfileSnapshot != null)
            {
                var refreshedProfile = vm.Profiles.FirstOrDefault(p =>
                    p.Name.Equals(activeProfileSnapshot.Name, StringComparison.OrdinalIgnoreCase))
                    ?? activeProfileSnapshot;
                vm.SelectedProfile = null;
                vm.SelectedProfile = refreshedProfile;
            }

            vm.TelemetryLogStreamText =
                $"📦 [Mod Folder Import] Imported {result.ImportedCount} mod(s) " +
                $"(skipped {result.SkippedSeparatorsCount} separator(s), {result.SkippedAlreadyInstalledCount} already installed).\n" +
                $"{vm.TelemetryLogStreamText}";
        }
        catch (Exception ex)
        {
            vm.TelemetryLogStreamText = $"❌ [Mod Folder Import Error] {ex.Message}\n{vm.TelemetryLogStreamText}";
        }
        finally
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => vm.EndLoading());
        }
    }
    private async void OnMatchSavePluginsClicked(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null || DataContext is not MainWindowViewModel vm) return;

        if (!Directory.Exists(vm.DiscoveredGamePathText))
        {
            vm.TelemetryLogStreamText = $"⚠️ [Save Matcher] Scan and lock target game folder first.\n{vm.TelemetryLogStreamText}";
            return;
        }

        IStorageFolder? suggestedFolder = null;
        if (vm.SelectedProfile != null)
        {
            string profileSaves = ProfileService.GetProfileSavesDirectory(vm.DiscoveredGamePathText, vm.SelectedProfile.Name);
            if (Directory.Exists(profileSaves))
                suggestedFolder = await topLevel.StorageProvider.TryGetFolderFromPathAsync(profileSaves);
        }

        var saveFileType = new FilePickerFileType("Skyrim SE Save Files (.ess)")
        {
            Patterns = new[] { "*.ess" }
        };

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Skyrim SE Save File (.ess) to Match Required Mods",
            AllowMultiple = false,
            SuggestedStartLocation = suggestedFolder,
            FileTypeFilter = new[] { saveFileType }
        });

        var selectedFile = files.FirstOrDefault();
        if (selectedFile == null) return;

        vm.CaptureBulkToggleSnapshot();
        string essPath = selectedFile.Path.LocalPath;
        string gamePath = vm.DiscoveredGamePathText;
        var coreSnapshot = vm.CoreMods.ToList();

        vm.BeginLoading();
        try
        {
            var result = await Task.Run(() =>
                SavePluginMatcherService.MatchAndEnableModsForSave(essPath, gamePath, coreSnapshot));

            vm.TriggerSSDScanCommand.Execute(null);

            vm.TelemetryLogStreamText =
                $"🔍 [Save Matcher] '{result.SaveFileName}': {result.RequiredPlugins.Count} mod plugin(s) required -> " +
                $"enabled {result.EnabledModsCount} mod(s) ({result.AlreadyEnabledCount} already active, " +
                $"{result.MissingPlugins.Count} missing).\n{vm.TelemetryLogStreamText}";

            if (result.MissingPlugins.Count > 0)
            {
                string missingList = string.Join(", ", result.MissingPlugins);
                vm.TelemetryLogStreamText =
                    $"⚠️ [Save Matcher Missing] Plugins not installed yet: {missingList}\n{vm.TelemetryLogStreamText}";
            }
        }
        catch (Exception ex)
        {
            vm.TelemetryLogStreamText = $"❌ [Save Matcher Error] {ex.Message}\n{vm.TelemetryLogStreamText}";
        }
        finally
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => vm.EndLoading());
        }
    }

    private async void OnImportRootEnbOrReshadeClicked(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null || DataContext is not MainWindowViewModel vm) return;

        var archiveFileType = new FilePickerFileType("ENB / ReShade Archives (.zip, .7z, .rar)")
        {
            Patterns = new[] { "*.zip", "*.7z", "*.rar" }
        };

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select ENB Binary (enbseries_skyrimse_v*.zip) or ENB / ReShade Preset Archive",
            AllowMultiple = true,
            FileTypeFilter = new[] { archiveFileType }
        });

        if (files == null || files.Count == 0) return;

        foreach (var file in files)
        {
            await vm.ImportRootEnbOrReshadeFromPathAsync(file.Path.LocalPath);
        }
    }

    private async void OnImportModClicked(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        var downloadsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads"
        );
        var suggestedFolder = await topLevel.StorageProvider.TryGetFolderFromPathAsync(downloadsPath);

        var archiveFileType = new FilePickerFileType("Mod Archives (.zip, .rar, .7z)")
        {
            Patterns = new[] { "*.zip", "*.rar", "*.7z" },
            MimeTypes = new[]
            {
                "application/zip",
                "application/x-zip-compressed",
                "application/vnd.rar",
                "application/x-rar-compressed",
                "application/x-7z-compressed"
            }
        };

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Mod Archive",
            AllowMultiple = false,
            SuggestedStartLocation = suggestedFolder,
            FileTypeFilter = new[] { archiveFileType }
        });

        var selectedFile = files.FirstOrDefault();
        if (selectedFile == null) return;

        string zipPath = selectedFile.Path.LocalPath;

        var vm = DataContext as MainWindowViewModel;
        string? scannedPath = vm?.DiscoveredGamePathText;
        string gameRootPath = (!string.IsNullOrWhiteSpace(scannedPath) && Directory.Exists(scannedPath))
            ? scannedPath
            : "/media/Haedrion/GamingSSD/SteamLibrary/steamapps/common/The Witcher 3";

        string activeGameName = vm?.SelectedGame?.GameName ?? "The Witcher 3: Wild Hunt";

        if (sender is Button btn) btn.IsEnabled = false;
vm?.BeginLoading();
        try
        {
            if (vm != null)
                vm.TelemetryLogStreamText += $"\n📦 [IMPORT] Staging '{Path.GetFileName(zipPath)}' -> {gameRootPath}...";

            await ModInstaller.InstallZipModAsync(zipPath, gameRootPath, activeGameName);

            if (vm != null)
            {
                vm.TelemetryLogStreamText += $"\n✅ [SUCCESS] '{Path.GetFileName(zipPath)}' deployed to GamingSSD!";
                vm.RefreshInstalledModsGrid();
            }
        }
        catch (Exception ex)
        {
            if (vm != null)
                vm.TelemetryLogStreamText += $"\n❌ [ERROR] Import failed: {ex.Message}";
        }
        finally
        {
            if (sender is Button btnRestore) btnRestore.IsEnabled = true;
vm?.EndLoading();
        }
    }
              private Avalonia.Threading.DispatcherTimer? _grailBubbleTimer;
        private double _bubblePhase;

        private void StartGrailBubbleAnimator()
        {
            if (_grailBubbleTimer != null) return;
            _grailBubbleTimer = new Avalonia.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(33)
            };
            _grailBubbleTimer.Tick += (_, _) => UpdateGrailBubbles();
            _grailBubbleTimer.Start();
        }

        private void UpdateGrailBubbles()
        {
            if (DataContext is not MainWindowViewModel vm) return;

            bool isDownloading = vm.IsGrailDownloading;
            bool isLoading = vm.IsGrailLoading;

            if (!isDownloading && !isLoading)
            {
                // Idle: 1 calm bubble resting inside the cup
                _bubblePhase = (_bubblePhase + 0.04) % (Math.PI * 2);
                double breathe = Math.Sin(_bubblePhase);

                GrailBubble1.Fill = Avalonia.Media.Brushes.WhiteSmoke;
                Avalonia.Controls.Canvas.SetLeft(GrailBubble1, 234);
                Avalonia.Controls.Canvas.SetTop(GrailBubble1, 118 + breathe * 2.5);
                GrailBubble1.Opacity = 0.85 + breathe * 0.1;

                GrailBubble2.Opacity = 0;
                GrailBubble3.Opacity = 0;
                return;
            }

            // Active: 3 rising bubbles (cyan/emerald when downloading, amber/gold when loading)
            double speed = isDownloading ? 0.026 : 0.016;
            _bubblePhase = (_bubblePhase + speed) % 1.0;

            var primaryBrush = isDownloading
                ? Avalonia.Media.SolidColorBrush.Parse("#38bdf8")
                : Avalonia.Media.SolidColorBrush.Parse("#fbbf24");
            var secondaryBrush = isDownloading
                ? Avalonia.Media.SolidColorBrush.Parse("#34d399")
                : Avalonia.Media.SolidColorBrush.Parse("#f59e0b");

            AnimateSingleBubble(GrailBubble1, _bubblePhase, 234, 130, 14, primaryBrush);
            AnimateSingleBubble(GrailBubble2, (_bubblePhase + 0.34) % 1.0, 178, 134, 18, secondaryBrush);
            AnimateSingleBubble(GrailBubble3, (_bubblePhase + 0.68) % 1.0, 304, 132, 16, primaryBrush);
        }

        private static void AnimateSingleBubble(
            Avalonia.Controls.Shapes.Ellipse bubble,
            double t,
            double baseX,
            double startY,
            double endY,
            Avalonia.Media.IBrush brush)
        {
            bubble.Fill = brush;
            double y = startY + (endY - startY) * t;
            double swayX = baseX + Math.Sin(t * Math.PI * 2) * 10;
            // Fade in at cup surface, fade out near top of Viewbox
            double alpha = t < 0.15 ? (t / 0.15) : (t > 0.80 ? (1.0 - t) / 0.20 : 1.0);

            Avalonia.Controls.Canvas.SetLeft(bubble, swayX);
            Avalonia.Controls.Canvas.SetTop(bubble, y);
            bubble.Opacity = Math.Clamp(alpha * 0.95, 0, 1);
        }
  
    }

