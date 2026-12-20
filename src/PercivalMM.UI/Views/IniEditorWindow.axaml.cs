using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using PercivalMM.Core.Services;

namespace PercivalMM.UI.Views;

public partial class IniEditorWindow : Window
{
    private readonly string _gameInstallPath;
    private readonly string _steamAppId;
    private readonly string _myGamesIniDir;
    private readonly Dictionary<string, string> _filePaths = new(StringComparer.OrdinalIgnoreCase);
    private string _activeFileKey = "SkyrimPrefs.ini";

    public IniEditorWindow() : this(string.Empty, "489830") { }

    public IniEditorWindow(string gameInstallPath, string steamAppId)
    {
        InitializeComponent();
        _gameInstallPath = gameInstallPath;
        _steamAppId = steamAppId;

        string? pfxPath = ProtonEnbService.ResolveProtonPrefixPath(gameInstallPath, steamAppId);
        _myGamesIniDir = !string.IsNullOrEmpty(pfxPath)
            ? Path.Combine(pfxPath, "drive_c", "users", "steamuser", "Documents", "My Games", "Skyrim Special Edition")
            : string.Empty;

        _filePaths["SkyrimPrefs.ini"] = Path.Combine(_myGamesIniDir, "SkyrimPrefs.ini");
        _filePaths["Skyrim.ini"] = Path.Combine(_myGamesIniDir, "Skyrim.ini");
        _filePaths["enblocal.ini"] = ResolveEnbLocalPath(gameInstallPath);

        LoadIniTab("SkyrimPrefs.ini");
        RefreshLetterboxToggleButton();
    }

    private static string ResolveEnbLocalPath(string gameInstallPath)
    {
        if (string.IsNullOrWhiteSpace(gameInstallPath)) return string.Empty;

        // If an active [Root] container owns enblocal.ini, edit the staged source so sync preserves changes!
        string stagingMods = ModContainerService.GetContainersRootDirectory(gameInstallPath);
        if (Directory.Exists(stagingMods))
        {
            foreach (var dir in Directory.GetDirectories(stagingMods))
            {
                var manifest = ModContainerService.LoadManifest(dir);
                string candidate = Path.Combine(dir, "enblocal.ini");
                if (manifest != null && manifest.IsEnabled && File.Exists(candidate))
                    return candidate;
            }
        }

        return Path.Combine(gameInstallPath, "enblocal.ini");
    }
    private void LoadIniTab(string fileKey)
    {
        _activeFileKey = fileKey;
        DisplayQuickBar.IsVisible = fileKey.Equals("SkyrimPrefs.ini", StringComparison.OrdinalIgnoreCase);

        BtnSkyrimPrefs.Background = Brush.Parse(fileKey == "SkyrimPrefs.ini" ? "#E54E00" : "#27272a");
        BtnSkyrimIni.Background = Brush.Parse(fileKey == "Skyrim.ini" ? "#E54E00" : "#27272a");
        BtnEnbLocal.Background = Brush.Parse(fileKey == "enblocal.ini" ? "#E54E00" : "#27272a");

        if (_filePaths.TryGetValue(fileKey, out string? path) && !string.IsNullOrEmpty(path) && File.Exists(path))
        {
            TxtActiveFilePath.Text = path;
            TxtIniContent.Text = File.ReadAllText(path);
            TxtStatus.Text = $"Loaded {fileKey}.";
        }
        else
        {
            TxtActiveFilePath.Text = path ?? "(File not found yet)";
            TxtIniContent.Text = string.Empty;
            TxtStatus.Text = $"⚠️ {fileKey} not found yet (launch the game or activate an ENB preset once).";
        }
    }

    private void OnSelectFileTabClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string key)
            LoadIniTab(key);
    }

    private void OnSetFullscreenClicked(object? sender, RoutedEventArgs e)
    {
        UpsertIniKey("Display", "bFull Screen", "1");
        UpsertIniKey("Display", "bBorderless", "0");
        TxtStatus.Text = "🖥️ Applied Fullscreen (bFull Screen=1, bBorderless=0) — click Save Changes.";
    }

    private void OnSetBorderlessClicked(object? sender, RoutedEventArgs e)
    {
        UpsertIniKey("Display", "bFull Screen", "0");
        UpsertIniKey("Display", "bBorderless", "1");
        TxtStatus.Text = "🖥️ Applied Borderless Windowed (bFull Screen=0, bBorderless=1) — click Save Changes.";
    }

    private void OnSetResolutionClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string res) return;
        var parts = res.Split('x');
        if (parts.Length != 2) return;

        UpsertIniKey("Display", "iSize W", parts[0]);
        UpsertIniKey("Display", "iSize H", parts[1]);
        TxtStatus.Text = $"🖥️ Set resolution to {parts[0]}x{parts[1]} — click Save Changes.";
    }

    private void UpsertIniKey(string section, string key, string value)
    {
        string text = (TxtIniContent.Text ?? string.Empty).Replace("\r\n", "\n");
        var keyPattern = new Regex($@"^(?<prefix>[ \t]*{Regex.Escape(key)}[ \t]*=).*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        if (keyPattern.IsMatch(text))
        {
            TxtIniContent.Text = keyPattern.Replace(text, $"${{prefix}}{value}");
            return;
        }

        var secPattern = new Regex($@"^(\[{Regex.Escape(section)}\]\s*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        if (secPattern.IsMatch(text))
            TxtIniContent.Text = secPattern.Replace(text, $"$1\n{key}={value}", 1);
        else
            TxtIniContent.Text = text.TrimEnd() + $"\n\n[{section}]\n{key}={value}\n";
    }

    private List<string> GetActiveEnbCandidateRoots()
    {
        var roots = new List<string>();
        if (string.IsNullOrWhiteSpace(_gameInstallPath)) return roots;

        roots.Add(_gameInstallPath);
        string stagingMods = ModContainerService.GetContainersRootDirectory(_gameInstallPath);
        if (Directory.Exists(stagingMods))
        {
            foreach (var dir in Directory.GetDirectories(stagingMods))
            {
                var manifest = ModContainerService.LoadManifest(dir);
                if (manifest != null && manifest.IsEnabled)
                    roots.Add(dir);
            }
        }
        return roots;
    }

    private bool IsEnbLetterboxCurrentlyEnabled()
    {
        foreach (var root in GetActiveEnbCandidateRoots())
        {
            string postpass = Path.Combine(root, "enbseries", "enbeffectpostpass.fx.ini");
            if (File.Exists(postpass))
            {
                string content = File.ReadAllText(postpass).Replace("\r\n", "\n");
                if (Regex.IsMatch(content, @"^Enable\s*Letterbox(?:\s*Bars)?\s*=\s*true", RegexOptions.Multiline | RegexOptions.IgnoreCase))
                    return true;
            }
        }
        return false;
    }

    private void RefreshLetterboxToggleButton()
    {
        bool isOn = IsEnbLetterboxCurrentlyEnabled();
        BtnToggleLetterbox.Content = isOn ? "🎬 Letterbox: ON" : "🎬 Letterbox: OFF";
        BtnToggleLetterbox.BorderBrush = Brush.Parse(isOn ? "#22c55e" : "#E54E00");
        BtnToggleLetterbox.Foreground = Brush.Parse(isOn ? "#86efac" : "#fb923c");
    }

    private void OnToggleEnbLetterboxClicked(object? sender, RoutedEventArgs e)
    {
        bool turnOn = !IsEnbLetterboxCurrentlyEnabled();
        string targetVal = turnOn ? "true" : "false";
        int updated = 0;

        foreach (var root in GetActiveEnbCandidateRoots())
        {
            string postpass = Path.Combine(root, "enbseries", "enbeffectpostpass.fx.ini");
            if (File.Exists(postpass))
            {
                string content = File.ReadAllText(postpass).Replace("\r\n", "\n");
                content = Regex.Replace(
                    content,
                    @"^(Enable\s*Letterbox(?:\s*Bars)?\s*=)\s*(?:true|false)",
                    $"${{1}}{targetVal}",
                    RegexOptions.Multiline | RegexOptions.IgnoreCase);
                File.WriteAllText(postpass, content);
                updated++;
            }
        }

        RefreshLetterboxToggleButton();
        TxtStatus.Text = updated > 0
            ? $"🎬 ENB Letterbox switched {(turnOn ? "ON" : "OFF")} across {updated} file(s)!"
            : "⚠️ enbeffectpostpass.fx.ini not found in active [Root] ENB preset.";
    }

    private void OnSaveClicked(object? sender, RoutedEventArgs e)
    {
        if (!_filePaths.TryGetValue(_activeFileKey, out string? path) || string.IsNullOrEmpty(path)) return;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path) && !File.Exists(path + ".percival.bak"))
                File.Copy(path, path + ".percival.bak", overwrite: false);

            File.WriteAllText(path, TxtIniContent.Text ?? string.Empty);
            TxtStatus.Text = $"✅ Saved {_activeFileKey} cleanly!";
        }
        catch (Exception ex)
        {
            TxtStatus.Text = $"❌ Save failed: {ex.Message}";
        }
    }

    private void OnOpenFolderClicked(object? sender, RoutedEventArgs e)
    {
        if (!_filePaths.TryGetValue(_activeFileKey, out string? path) || string.IsNullOrEmpty(path)) return;
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            Process.Start(new ProcessStartInfo { FileName = "xdg-open", Arguments = $"\"{dir}\"", UseShellExecute = false });
    }

    private void OnCloseClicked(object? sender, RoutedEventArgs e) => Close();
}
