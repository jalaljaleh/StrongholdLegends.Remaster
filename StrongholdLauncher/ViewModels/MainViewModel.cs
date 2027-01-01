using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using StrongholdLauncher.Core.Models;
using StrongholdLauncher.Services;

namespace StrongholdLauncher.ViewModels;

/// <summary>
/// Minimal offline launcher: game folder selection, graphics settings and game launch.
/// No server communication of any kind — everything works from the locally installed game.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly LocalSettingsStore _settingsStore = new();
    private readonly HardwareService _hwService = new();
    private readonly GameConfigService _gameCfgService = new();

    // Hardware
    public HardwareProfile Hardware { get; }
    public string PrimaryGpuName { get; }
    public string PrimaryGpuVram { get; }
    public string CpuDisplay { get; }
    private string _cpuTierBadge = "SSE2";
    public string CpuTierBadge { get => _cpuTierBadge; private set => SetProperty(ref _cpuTierBadge, value); }
    public string DetectedCpuTierLabel { get; }
    private string _prereqBadgeText = "همه پیش‌نیازها آماده";
    public string PrereqBadgeText { get => _prereqBadgeText; private set => SetProperty(ref _prereqBadgeText, value); }
    private string _prereqDetailText = "";
    public string PrereqDetailText { get => _prereqDetailText; private set => SetProperty(ref _prereqDetailText, value); }
    private bool _prereqsAllOk;
    public bool PrereqsAllOk { get => _prereqsAllOk; private set => SetProperty(ref _prereqsAllOk, value); }
    public string LauncherVersionText
        => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

#if DEBUG
    public bool IsDevMode => true;
#else
    public bool IsDevMode => false;
#endif

    // State
    private string _statusMessage = "در حال بررسی وضعیت بازی...";
    private bool _isGameInstalled;
    private string _installedVersionText = "ن نصب نشده";
    private string _primaryActionLabel = "شروع بازی";

    // Settings bound to UI
    public LauncherSettings Settings { get; }
    private string _settingInstallDir;
    private int _settingCpuTierIndex;
    private bool _settingUseNativeD3d9;
    private string _settingsSavedToast = "";

    // Commands
    public AsyncRelayCommand PrimaryActionCommand { get; }
    public RelayCommand BrowseInstallDirCommand { get; }
    public RelayCommand SaveSettingsCommand { get; }

    public MainViewModel()
    {
        Settings = _settingsStore.Load();
        Hardware = _hwService.Detect();

        var primaryGpu = GraphicsPresetService.SelectBestGpu(Hardware);
        PrimaryGpuName = primaryGpu?.Name ?? "نامشخص";
        PrimaryGpuVram = primaryGpu != null ? $"{primaryGpu.VramDisplay} VRAM" : "نامشخص";
        CpuDisplay = Hardware.CpuName;
        DetectedCpuTierLabel = Hardware.DetectedBestCpuTier switch
        {
            CpuTier.Avx512 => "AVX-512",
            CpuTier.Avx2 => "AVX2",
            _ => "SSE2"
        };
        var effTier = _hwService.ResolveEffectiveTier(Settings.SelectedCpuTier, Hardware);
        _cpuTierBadge = effTier switch
        {
            CpuTier.Avx512 => "AVX-512",
            CpuTier.Avx2 => "AVX2",
            _ => "SSE2"
        };
        UpdatePrereqDisplay();

        _settingInstallDir = Settings.GameInstallDir ?? string.Empty;
        _settingCpuTierIndex = (int)Settings.SelectedCpuTier;
        _settingUseNativeD3d9 = Settings.UseNativeD3d9Fallback;

        InitializeGraphicsSubsystem();
        RefreshLocalGameState();

        // Proactively exclude the launcher folder and the installed game folder from
        // Windows Defender so real-time scanning doesn't stall gameplay.
        var startupExclusions = new List<string>(2);
        var launcherDir = AppContext.BaseDirectory;
        if (DefenderExclusionService.IsSafeDedicatedExclusionDir(launcherDir))
            startupExclusions.Add(launcherDir);
        if (Directory.Exists(Settings.GameInstallDir))
            startupExclusions.Add(Settings.GameInstallDir);
        if (startupExclusions.Count > 0)
            _ = DefenderExclusionService.TryAddExclusionsAsync(startupExclusions.ToArray());

        // Wire commands
        PrimaryActionCommand = new AsyncRelayCommand(OnPrimaryActionAsync);
        BrowseInstallDirCommand = new RelayCommand(BrowseInstallDir);
        SaveSettingsCommand = new RelayCommand(SaveSettings);
    }

    // --- State ------------------------------------------------------------------
    public string StatusMessage { get => _statusMessage; set => SetProperty(ref _statusMessage, value); }
    public string PrimaryActionLabel { get => _primaryActionLabel; set => SetProperty(ref _primaryActionLabel, value); }
    public bool IsGameInstalled => _isGameInstalled;
    public string InstalledVersionText { get => _installedVersionText; set => SetProperty(ref _installedVersionText, value); }
    public string SettingsSavedToast { get => _settingsSavedToast; set => SetProperty(ref _settingsSavedToast, value); }

    public string SettingInstallDir { get => _settingInstallDir; set => SetProperty(ref _settingInstallDir, value); }
    public int SettingCpuTierIndex { get => _settingCpuTierIndex; set => SetProperty(ref _settingCpuTierIndex, value); }
    public bool SettingUseNativeD3d9
    {
        get => _settingUseNativeD3d9;
        set => SetProperty(ref _settingUseNativeD3d9, value);
    }

    private bool _settingDxvkHud;
    public bool SettingDxvkHud { get => _settingDxvkHud; set => SetProperty(ref _settingDxvkHud, value); }
    private bool _isGameSettingsModalOpen;
    /// <summary>Controls the advanced graphics settings panel.</summary>
    public bool IsGameSettingsModalOpen { get => _isGameSettingsModalOpen; set => SetProperty(ref _isGameSettingsModalOpen, value); }

    private void RefreshLocalGameState()
    {
        var gameDir = Settings.GameInstallDir ?? string.Empty;
        var exePath = Path.Combine(gameDir, "StrongholdLegends.exe");
        _isGameInstalled = File.Exists(exePath);
        OnPropertyChanged(nameof(IsGameInstalled));
        InstalledVersionText = ResolveInstalledVersionText(_isGameInstalled, Settings.InstalledGameVersion);

        UpdatePrimaryButtonLabel();
        UpdatePrereqDisplay();
    }

    private void LoadGameConfigIntoUi()
    {
        if (!Directory.Exists(Settings.GameInstallDir)) return;
        try
        {
            var cfg = _gameCfgService.Read(Settings.GameInstallDir);
            _settingDxvkHud = cfg.ShowDxvkHud;
            OnPropertyChanged(nameof(SettingDxvkHud));
        }
        catch (Exception ex)
        {
            TelemetryService.Instance.LogLocalOnly("error", "config", "game_config_read_error",
                $"Failed reading game config from '{Settings.GameInstallDir}'", ex);
        }
    }

    internal static string NormalizeInstallDir(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var trimmed = path.Trim();
        try { trimmed = Path.GetFullPath(trimmed); } catch { }
        return trimmed.TrimEnd('\\', '/');
    }

    internal static bool DidInstallDirChange(string? oldDir, string? newDir)
        => !string.Equals(NormalizeInstallDir(oldDir), NormalizeInstallDir(newDir), StringComparison.OrdinalIgnoreCase);

    internal static string ResolveInstalledVersionText(bool isGameInstalled, string? installedGameVersion)
        => isGameInstalled
            ? (string.IsNullOrWhiteSpace(installedGameVersion) ? "نصب‌شده" : $"v{installedGameVersion}")
            : "نصب نشده";

    internal static string ResolvePrimaryActionLabel(bool isGameInstalled)
        => isGameInstalled ? "شروع بازی" : "ابتدا مسیر بازی را انتخاب کنید";

    private void UpdatePrimaryButtonLabel()
    {
        PrimaryActionLabel = ResolvePrimaryActionLabel(_isGameInstalled);
    }

    // --- Primary action & launch ----------------------------------------------------
    private async Task OnPrimaryActionAsync()
    {
        if (!_isGameInstalled)
        {
            StatusMessage = "برای اجرای بازی، ابتدا پوشه نصب بازی را در تنظیمات انتخاب کنید.";
            return;
        }
        await LaunchGameAsync();
    }

    private async Task<bool> LaunchGameAsync()
    {
        var gameDir = Settings.GameInstallDir ?? string.Empty;
        var exePath = Path.Combine(gameDir, "StrongholdLegends.exe");
        var asiPath = Path.Combine(gameDir, "sh2perf.asi");
        if (!File.Exists(exePath) || !File.Exists(asiPath))
        {
            var missing = !File.Exists(exePath) ? "StrongholdLegends.exe" : "sh2perf.asi";
            TelemetryService.Instance.LogLocalOnly("error", "launcher", "launch_missing_file",
                $"Cannot launch game: missing '{missing}' in '{gameDir}'.");
            StatusMessage = $"فایل موردنیاز «{missing}» در پوشه بازی یافت نشد.";
            return false;
        }
        var missingDirectX = HardwareService.GetMissingLegacyDirectX(gameDir);
        if (missingDirectX.Length > 0)
        {
            StatusMessage = $"پیش‌نیاز DirectX نصب نیست: {string.Join("، ", missingDirectX)}. برای اجرا، پیش‌نیاز DirectX 9 را نصب کنید.";
            UpdatePrereqDisplay();
            TelemetryService.Instance.LogLocalOnly("warning", "launcher", "prerequisite", "DIRECTX9_RUNTIME_MISSING",
                $"Game launch blocked: missing x86 DirectX runtime files: {string.Join(", ", missingDirectX)}");
            return false;
        }
        var effectiveDxvkTier = ResolveRendererForInstall(gameDir);
        // Best-effort Windows Graphics Settings safeguard: force High performance GPU on hybrid/multi-GPU laptops.
        GpuPreferenceService.EnsureHighPerformancePreference(exePath, Hardware.Gpus);
        // Ensure Defender exclusions are in place before the game exe runs (no-op if already done).
        await DefenderExclusionService.TryAddExclusionsAsync(gameDir);
        try
        {
            GameConfigService.EnsureCompleteSh2PerfIni(gameDir);
            if (Settings.ForceSafeShadowsOff)
                GameConfigService.SetSafeShadowsOff(gameDir);

            var effTier = _hwService.ResolveEffectiveTier(Settings.SelectedCpuTier, Hardware);
            effectiveDxvkTier = ApplyEffectiveRendererRuntime(gameDir, effTier, effectiveDxvkTier);
            SyncDisplayConfigIfInstalled(syncResolution: false);
            PowerModeService.ActivatePerformanceMode();
            Process? proc = null;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    WorkingDirectory = gameDir,
                    UseShellExecute = false
                };
                psi.Environment["SHL_LAUNCHED_BY_LAUNCHER"] = "1";
                proc = Process.Start(psi);
            }
            catch (System.ComponentModel.Win32Exception wex) when (wex.NativeErrorCode == 740)
            {
                TelemetryService.Instance.LogLocalOnly("info", "game", "launch_elevate_fallback",
                    "Falling back to UseShellExecute=true due to ERROR_ELEVATION_REQUIRED");
                proc = Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    WorkingDirectory = gameDir,
                    UseShellExecute = true
                });
            }
            if (proc == null)
            {
                TelemetryService.Instance.LogLocalOnly("warning", "game", "launch_proc_null",
                    $"Process.Start returned null for '{exePath}'");
            }
            StatusMessage = effectiveDxvkTier switch
            {
                DxvkTier.None => "بازی با Direct3D 9 اجرا شد.",
                DxvkTier.V2_4 => "بازی با DXVK 2.4.1 در حالت سازگاری اجرا شد.",
                _ => "بازی اجرا شد. از بازی لذت ببرید!"
            };
            return true;
        }
        catch (IOException ex) when (ex.Message.Contains("sh2perf.asi", StringComparison.OrdinalIgnoreCase) ||
                                     ex.Message.Contains("d3d9.dll", StringComparison.OrdinalIgnoreCase))
        {
            PowerModeService.RestorePreviousMode(onlyIfGameNotRunning: true);
            TelemetryService.Instance.LogLocalOnly("warning", "launcher", "launch_file_busy",
                "sh2perf.asi or d3d9.dll was locked during launch (likely previous game process still open/closing)", ex);
            StatusMessage = "بازی قبلی هنوز باز است یا کامل بسته نشده؛ چند لحظه صبر کنید و دوباره اجرا را بزنید.";
            return false;
        }
        catch (Exception ex) when (IsAvBlockException(ex))
        {
            PowerModeService.RestorePreviousMode(onlyIfGameNotRunning: true);
            TelemetryService.Instance.LogLocalOnly("warning", "launcher", "av_blocked",
                "Windows/AV blocked StrongholdLegends.exe launch", ex);
            StatusMessage = "سیستم امنیتی اجرای بازی را مسدود کرد. تاريخچه محافظت آنتی‌ویروس را بررسی کنید.";
            return false;
        }
        catch (Exception ex)
        {
            PowerModeService.RestorePreviousMode(onlyIfGameNotRunning: true);
            TelemetryService.Instance.LogLocalOnly("error", "launcher", "launch_error",
                $"Failed to launch StrongholdLegends.exe (GameDir: {gameDir})", ex);
            StatusMessage = $"خطا در اجرای بازی: {ex.Message}";
            return false;
        }
    }

    private static bool IsAvBlockException(Exception ex)
    {
        if (ex is UnauthorizedAccessException) return true;
        if (ex is IOException io && (io.HResult == 0x800700E2 || io.HResult == 0x800700E3))
            return true;
        var msg = ex.Message;
        return msg.Contains("virus", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("unwanted software", StringComparison.OrdinalIgnoreCase);
    }

    // --- Renderer / prerequisites ---------------------------------------------------
    private DxvkTier ResolveRendererForInstall(string gameDir)
        => Settings.UseNativeD3d9Fallback
            ? DxvkTier.None
            : ResolveEffectiveDxvkTier(Hardware.VulkanReport, gameDir);

    internal static DxvkTier ResolveEffectiveDxvkTier(VulkanCompatibilityReport? report, string gameDir)
    {
        if (report == null) return DxvkTier.V3_1;

        // Crash reports #215–#222 show VK_ERROR_DEVICE_LOST on the GTX 750 Ti with DXVK 3.1.1.
        if (report.IsCompatible && !VulkanProbeService.IsGtx750TiPreferred(report)) return DxvkTier.V3_1;
        if (report.IsDxvk24Compatible && GameConfigService.HasDxvkFallbackBundle(gameDir))
            return DxvkTier.V2_4;
        return DxvkTier.None;
    }

    private DxvkTier ApplyEffectiveRendererRuntime(string gameDir, CpuTier effTier, DxvkTier targetDxvk)
    {
        GameConfigService.ApplyCpuVariantIfPresent(gameDir, effTier);
        if (targetDxvk != DxvkTier.None && !GameConfigService.ApplyDxvkVariantIfPresent(gameDir, targetDxvk))
        {
            // Older installs can still have the primary DXVK DLL without a separate v3 bundle.
            if (targetDxvk == DxvkTier.V3_1)
                GameConfigService.SetNativeD3d9Mode(gameDir, enableNative: false);
            else
                targetDxvk = DxvkTier.None;
        }

        if (targetDxvk == DxvkTier.None)
            GameConfigService.SetNativeD3d9Mode(gameDir, enableNative: true);

        if (!File.Exists(Path.Combine(gameDir, "d3d9.dll")))
        {
            GraphicsPresetService.ApplySafeFallbackOverrides(gameDir, isNativeD3d9: true,
                isLegacyAmd: IsAmdOnlySystem(), isLowVram: IsLowVramOrCompatibilityNative());
            return DxvkTier.None;
        }

        if (targetDxvk == DxvkTier.V2_4 && IsAmdOnlySystem())
            GraphicsPresetService.ApplySafeFallbackOverrides(gameDir, isNativeD3d9: false, isLegacyAmd: true);
        return targetDxvk;
    }

    private bool IsAmdOnlySystem()
    {
        if (Hardware.Gpus.Count == 0) return false;
        return Hardware.Gpus.Any(g => g.VendorId == 0x1002) && !Hardware.Gpus.Any(g => g.VendorId == 0x10DE);
    }

    private bool IsLowVramOrCompatibilityNative()
    {
        var best = GraphicsPresetService.SelectBestGpu(Hardware);
        if (best != null && best.DedicatedVramBytes > 0 && best.DedicatedVramBytes <= 1050L * 1024L * 1024L)
            return true;
        return _hwRecommendation.Preset == GraphicsPresetId.Potato;
    }

    private void UpdatePrereqDisplay()
    {
        var gameDir = Settings.GameInstallDir ?? string.Empty;
        var effDxvk = ResolveRendererForInstall(gameDir);
        var directXReady = HardwareService.GetMissingLegacyDirectX(gameDir).Length == 0;
        PrereqsAllOk = Hardware.HasVc2010X86 && directXReady;
        PrereqBadgeText = !PrereqsAllOk ? "نیازمند بررسی"
            : effDxvk == DxvkTier.None ? "آماده (Direct3D 9)" : "همه پیش‌نیازها آماده";
        var vkLabel = effDxvk switch
        {
            DxvkTier.V2_4 => "Vulkan 1.3 (Compat) ✓",
            DxvkTier.V3_1 => Hardware.VulkanReport?.StatusBadgeText ?? "Vulkan ✓",
            _ => "Direct3D 9 Native ✓"
        };
        PrereqDetailText = string.Join("  •  ", new[]
        {
            Hardware.HasVc2010X86 ? "VC++ ✓" : "VC++ ✕",
            directXReady ? "DX9 ✓" : "DX9 ✕",
            vkLabel
        });
    }

    // --- Settings ---------------------------------------------------------------------
    private void BrowseInstallDir()
    {
        var dlg = new OpenFolderDialog { Title = "انتخاب پوشه نصب بازی Stronghold Legends" };
        if (dlg.ShowDialog() == true)
            SettingInstallDir = dlg.FolderName;
    }

    private void OpenGameFolder()
    {
        try
        {
            var dir = Settings.GameInstallDir?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            {
                StatusMessage = "پوشه بازی یافت نشد.";
                return;
            }
            Process.Start(new ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StatusMessage = $"خطا در باز کردن پوشه بازی: {ex.Message}";
        }
    }

    private void SaveSettings()
    {
        var newInstallDir = (SettingInstallDir ?? string.Empty).Trim();
        var installDirChanged = DidInstallDirChange(Settings.GameInstallDir, newInstallDir);
        Settings.GameInstallDir = newInstallDir;
        if (installDirChanged)
            Settings.InstalledGameVersion = string.Empty;

        Settings.SelectedCpuTier = (CpuTier)Math.Clamp(SettingCpuTierIndex, 0, 3);
        Settings.UseNativeD3d9Fallback = SettingUseNativeD3d9;

        try
        {
            _settingsStore.Save(Settings);
        }
        catch (Exception ex)
        {
            TelemetryService.Instance.LogLocalOnly("error", "config", "settings_save_error",
                $"Failed to save launcher settings.json: {ex.Message}", ex);
            SettingsSavedToast = "خطا در ذخیره تنظیمات.";
            return;
        }

        var effTier = _hwService.ResolveEffectiveTier(Settings.SelectedCpuTier, Hardware);
        _cpuTierBadge = effTier switch
        {
            CpuTier.Avx512 => "AVX-512",
            CpuTier.Avx2 => "AVX2",
            _ => "SSE2"
        };
        OnPropertyChanged(nameof(CpuTierBadge));

        if (!string.IsNullOrWhiteSpace(Settings.GameInstallDir) && Directory.Exists(Settings.GameInstallDir))
        {
            try
            {
                var cfg = _gameCfgService.Read(Settings.GameInstallDir);
                cfg.ConfiguredCpuTier = Settings.SelectedCpuTier;
                _gameCfgService.Write(Settings.GameInstallDir, cfg, effTier);
            }
            catch (Exception ex)
            {
                TelemetryService.Instance.LogLocalOnly("error", "config", "game_config_write_error",
                    $"Failed writing game config to '{Settings.GameInstallDir}'", ex);
            }
        }

        SaveDisplaySettingsFromModal();
        SaveGraphicsSettingsFromModal();
        RefreshHardwareRecommendation();

        RefreshLocalGameState();
        SettingsSavedToast = installDirChanged
            ? "مسیر بازی تغییر کرد. ذخیره شد."
            : "تنظیمات لانچر با موفقیت ذخیره شد.";
    }
}
