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
        AddHandler(DragDrop.DragOverEvent, OnModRowDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnModRowDragLeave);
        AddHandler(DragDrop.DropEvent, OnModRowDrop);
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
            BuildSendToSectionMenu(menu, mod, vm);
        }
    }

    private void OnSendToSectionButtonClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is InstalledModItem mod && DataContext is MainWindowViewModel vm)
        {
            var menu = new ContextMenu();
            BuildSendToSectionMenu(menu, mod, vm);
            menu.Open(btn);
        }
    }

    private static void BuildSendToSectionMenu(ContextMenu menu, InstalledModItem mod, MainWindowViewModel vm)
    {
        menu.Items.Clear();

        var header = new MenuItem { Header = $"📂 Send '{mod.Name}' to...", IsEnabled = false };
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
                item.Click += (_, _) => vm.SendModToSection(mod, sec);
                menu.Items.Add(item);
            }
        }

        menu.Items.Add(new Separator());

        var topItem = new MenuItem { Header = "⬆️ Top of Load Order (#1)" };
        topItem.Click += (_, _) => vm.SendModToEdge(mod, toTop: true);
        menu.Items.Add(topItem);

        var bottomItem = new MenuItem { Header = "⬇️ Bottom of Load Order" };
        bottomItem.Click += (_, _) => vm.SendModToEdge(mod, toTop: false);
        menu.Items.Add(bottomItem);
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
        }
    }
}
