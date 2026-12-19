using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace PercivalMM.Core.Services;

public record LinuxSystemProfile(
    bool IsLinux,
    bool HasNvidiaDriver,
    bool IsHybridGpu,
    bool HasAmdGpu,
    bool HasIntelGpu,
    string DisplayServer,
    double TotalRamGb,
    double AvailableRamGb,
    List<string> DetectedQuirks
);

/// <summary>
/// Dedicated Linux Compatibility & Hardware Wing for PercivalMM.
/// Centralizes GPU offload, RAM/OOM safety guardrails, and distro/hardware quirks
/// so all game profiles automatically adapt to diverse Linux Mint & desktop setups.
/// </summary>
public static class LinuxHardwareProfileService
{
    public static LinuxSystemProfile DetectHardwareProfile()
    {
        if (!OperatingSystem.IsLinux())
        {
            return new LinuxSystemProfile(
                IsLinux: false,
                HasNvidiaDriver: false,
                IsHybridGpu: false,
                HasAmdGpu: false,
                HasIntelGpu: false,
                DisplayServer: "Windows",
                TotalRamGb: 0,
                AvailableRamGb: 0,
                DetectedQuirks: new List<string>()
            );
        }

        bool hasNvidia = File.Exists("/proc/driver/nvidia/version");
        bool hasAmd = false;
        bool hasIntel = false;
        var quirks = new List<string>();

        // Inspect DRM devices in /sys/class/drm/card*/device/vendor
        try
        {
            if (Directory.Exists("/sys/class/drm"))
            {
                foreach (var cardDir in Directory.GetDirectories("/sys/class/drm", "card*"))
                {
                    string vendorFile = Path.Combine(cardDir, "device", "vendor");
                    if (!File.Exists(vendorFile)) continue;

                    string vendorId = File.ReadAllText(vendorFile).Trim().ToLowerInvariant();
                    if (vendorId == "0x10de") hasNvidia = true; // NVIDIA
                    if (vendorId == "0x1002") hasAmd = true;    // AMD
                    if (vendorId == "0x8086") hasIntel = true;  // Intel
                }
            }
        }
        catch { /* Fallback to /proc/driver check */ }

        bool isHybrid = hasNvidia && (hasAmd || hasIntel);
        if (isHybrid)
            quirks.Add("Hybrid GPU (PRIME Render Offload required so X11/Wayland doesn't default to iGPU)");

        string sessionType = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE")?.ToLowerInvariant() ?? "x11";
        if (sessionType == "x11" && isHybrid)
            quirks.Add("X11 Hybrid Session (Explicit GLX/Vulkan NVIDIA offload enforced)");

        var (totalRamGb, availRamGb) = ReadSystemMemoryGb();
        if (totalRamGb > 0 && totalRamGb <= 16.5)
            quirks.Add($"Constrained RAM ({totalRamGb:F1} GB total) — OOM page-cache pre-warm guard active");

        return new LinuxSystemProfile(
            IsLinux: true,
            HasNvidiaDriver: hasNvidia,
            IsHybridGpu: isHybrid,
            HasAmdGpu: hasAmd,
            HasIntelGpu: hasIntel,
            DisplayServer: sessionType,
            TotalRamGb: totalRamGb,
            AvailableRamGb: availRamGb,
            DetectedQuirks: quirks
        );
    }

    /// <summary>
    /// Builds the optimal environment variable prefix for launching games on this Linux machine.
    /// Add future hardware/distro workarounds here when requested by users.
    /// </summary>
    public static string BuildOptimalLaunchPrefix(LinuxSystemProfile? profile = null)
    {
        profile ??= DetectHardwareProfile();
        if (!profile.IsLinux)
            return string.Empty;

        var envVars = new List<string>();

        // 1. NVIDIA Hybrid / Optimus Laptops (AMD/Intel iGPU + NVIDIA dGPU)
        if (profile.HasNvidiaDriver)
        {
            envVars.Add("__NV_PRIME_RENDER_OFFLOAD=1");
            envVars.Add("__GLX_VENDOR_LIBRARY_NAME=nvidia");
            envVars.Add("__VK_LAYER_NV_optimus=NVIDIA_only");
        }
        // 2. Dual-AMD Hybrid Systems (e.g., AMD iGPU + discrete Radeon GPU)
        else if (profile.HasAmdGpu && CountDrmRenderNodes() > 1)
        {
            envVars.Add("DRI_PRIME=1");
        }
                double vramGb = ReadPrimaryGpuVramGb();
        if (vramGb > 0 && vramGb <= 8.5)
        {
            envVars.Add("DXVK_CONFIG_FILE=percival_dxvk.conf");
        }

        return string.Join(" ", envVars);
    }

    /// <summary>
    /// Checks whether pre-warming large asset packs into Linux RAM page cache is safe
    /// without triggering the Linux OOM killer during Unity/game startup.
    /// </summary>
    public static bool IsSafeToPreWarmAssets(long assetPackTotalBytes, out string reason)
    {
        var profile = DetectHardwareProfile();
        if (!profile.IsLinux)
        {
            reason = "Non-Linux host.";
            return true;
        }

        double packGb = assetPackTotalBytes / (1024.0 * 1024.0 * 1024.0);
        // Unity needs roughly 2.5x the compressed pack size in free RAM/VRAM headroom to decode textures safely
        double requiredHeadroomGb = Math.Max(6.0, packGb * 2.5);

        if (profile.AvailableRamGb < requiredHeadroomGb)
        {
            reason = $"Available RAM ({profile.AvailableRamGb:F1} GB) is below safe headroom ({requiredHeadroomGb:F1} GB) for a {packGb:F2} GB pack. Skipping page-cache pre-warm to prevent Linux OOM crash.";
            return false;
        }

        reason = $"Available RAM ({profile.AvailableRamGb:F1} GB) meets headroom requirement ({requiredHeadroomGb:F1} GB).";
        return true;
    }

    public static (double TotalGb, double AvailableGb) ReadSystemMemoryGb()
    {
        try
        {
            if (!File.Exists("/proc/meminfo"))
                return (0, 0);

            long memTotalKb = 0;
            long memAvailKb = 0;

            foreach (string line in File.ReadLines("/proc/meminfo"))
            {
                if (line.StartsWith("MemTotal:"))
                    memTotalKb = ParseMemInfoKb(line);
                else if (line.StartsWith("MemAvailable:"))
                    memAvailKb = ParseMemInfoKb(line);

                if (memTotalKb > 0 && memAvailKb > 0)
                    break;
            }

            return (
                memTotalKb / (1024.0 * 1024.0),
                memAvailKb / (1024.0 * 1024.0)
            );
        }
        catch
        {
            return (0, 0);
        }
    }
    public static (double TotalSwapGb, double FreeSwapGb) ReadSystemSwapGb()
    {
        try
        {
            if (!File.Exists("/proc/meminfo"))
                return (0, 0);

            long swapTotalKb = 0;
            long swapFreeKb = 0;

            foreach (string line in File.ReadLines("/proc/meminfo"))
            {
                if (line.StartsWith("SwapTotal:"))
                    swapTotalKb = ParseMemInfoKb(line);
                else if (line.StartsWith("SwapFree:"))
                    swapFreeKb = ParseMemInfoKb(line);

                if (swapTotalKb > 0 && swapFreeKb > 0)
                    break;
            }

            return (
                swapTotalKb / (1024.0 * 1024.0),
                swapFreeKb / (1024.0 * 1024.0)
            );
        }
        catch
        {
            return (0, 0);
        }
    }

    public static bool HasEnoughVirtualMemoryForPacks(
        long assetPackTotalBytes,
        out double currentHeadroomGb,
        out double recommendedTotalSwapGb)
    {
        var (_, availRamGb) = ReadSystemMemoryGb();
        var (totalSwapGb, freeSwapGb) = ReadSystemSwapGb();

        currentHeadroomGb = availRamGb + freeSwapGb;
        double packGb = assetPackTotalBytes / (1024.0 * 1024.0 * 1024.0);

        // Require at least 1.15x the pack size in combined free RAM + free swap
        double targetHeadroomGb = Math.Max(8.0, packGb * 1.15);

        if (currentHeadroomGb >= targetHeadroomGb)
        {
            recommendedTotalSwapGb = totalSwapGb;
            return true;
        }

        double deficitGb = Math.Ceiling(targetHeadroomGb - currentHeadroomGb);
        recommendedTotalSwapGb = Math.Clamp(deficitGb, 4, 32);
        return false;
    }
    public static async System.Threading.Tasks.Task<(bool Success, string Message)> ProvisionPercivalSwapAsync(
        int swapSizeGb,
        Action<string>? telemetryLog = null)
    {
        if (!OperatingSystem.IsLinux())
            return (false, "Swap provisioning is only applicable on Linux.");

        swapSizeGb = Math.Clamp(swapSizeGb, 4, 32);
        string swapPath = "/swapfile_percival";

        telemetryLog?.Invoke($"🛡️ [Linux Memory Wing] Requesting authorization to create {swapSizeGb} GB virtual memory swapfile ({swapPath})...");

        // Single atomic root command via pkexec so the user only enters their password once
        string shellCmd =
            $"swapoff {swapPath} 2>/dev/null || true; " +
            $"rm -f {swapPath}; " +
            $"fallocate -l {swapSizeGb}G {swapPath} || dd if=/dev/zero of={swapPath} bs=1M count={swapSizeGb * 1024} status=none; " +
            $"chmod 600 {swapPath} && " +
            $"mkswap {swapPath} && " +
            $"swapon {swapPath} && " +
            $"(grep -q '{swapPath}' /etc/fstab || echo '{swapPath} none swap sw 0 0' >> /etc/fstab)";

        var psi = new ProcessStartInfo
        {
            FileName = "pkexec",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("bash");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(shellCmd);

        try
        {
            using var proc = Process.Start(psi);
            if (proc == null)
                return (false, "⚠️ Failed to launch pkexec authorization dialog.");

            string stderr = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();

            if (proc.ExitCode == 0)
            {
                string okMsg = $"✅ [Linux Memory Wing] {swapSizeGb} GB swapfile active ({swapPath}) and persisted across reboots.";
                telemetryLog?.Invoke(okMsg);
                return (true, okMsg);
            }

            if (proc.ExitCode == 126 || proc.ExitCode == 127)
                return (false, "⚠️ Swap expansion canceled by user (password prompt dismissed).");

            return (false, $"⚠️ Swap creation failed (exit {proc.ExitCode}): {stderr.Trim()}");
        }
        catch (Exception ex)
        {
            return (false, $"⚠️ Could not invoke pkexec: {ex.Message}");
        }
    }

    private static long ParseMemInfoKb(string line)
    {
        var match = Regex.Match(line, @"(\d+)");
        return match.Success && long.TryParse(match.Groups[1].Value, out long val) ? val : 0;
    }
    public static double ReadPrimaryGpuVramGb()
    {
        try
        {
            // 1. Check NVIDIA discrete GPU VRAM via nvidia-smi
            var psi = new ProcessStartInfo
            {
                FileName = "nvidia-smi",
                Arguments = "--query-gpu=memory.total --format=csv,noheader,nounits",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc != null)
            {
                string output = proc.StandardOutput.ReadToEnd().Trim();
                proc.WaitForExit(1500);
                var firstLine = output.Split('\n').FirstOrDefault()?.Trim();
                if (double.TryParse(firstLine, out double vramMb) && vramMb > 0)
                    return vramMb / 1024.0;
            }
        }
        catch { /* Fallback to sysfs */ }

        try
        {
            // 2. Check AMD / Intel DRM VRAM sysfs node
            if (Directory.Exists("/sys/class/drm"))
            {
                foreach (var cardDir in Directory.GetDirectories("/sys/class/drm", "card*"))
                {
                    string vramFile = Path.Combine(cardDir, "device", "mem_info_vram_total");
                    if (File.Exists(vramFile) && long.TryParse(File.ReadAllText(vramFile).Trim(), out long bytes) && bytes > 0)
                        return bytes / (1024.0 * 1024.0 * 1024.0);
                }
            }
        }
        catch { }

        return 0;
    }

    private static int CountDrmRenderNodes()
    {
        try
        {
            return Directory.Exists("/sys/class/drm")
                ? Directory.GetDirectories("/sys/class/drm", "renderD*").Length
                : 0;
        }
        catch
        {
            return 0;
        }
    }
}
