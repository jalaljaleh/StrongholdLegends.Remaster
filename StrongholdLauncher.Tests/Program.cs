using System.IO;
using StrongholdLauncher.Core.Models;
using StrongholdLauncher.Services;
using StrongholdLauncher.ViewModels;

namespace StrongholdLauncher.Tests;

/// <summary>
/// Offline launcher test harness — covers the surviving surface only:
/// game-folder helpers, renderer resolution, graphics presets, hardware tier
/// resolution, game-config roundtrip, settings store, telemetry sanitization and
/// Defender exclusion safety.
/// </summary>
internal static class Program
{
    private static int _run;
    private static int _failed;

    private static void Expect(bool cond, string msg)
    {
        _run++;
        if (!cond)
        {
            _failed++;
            Console.Error.WriteLine($"[FAIL] {msg}");
        }
    }

    private static string TempDir(string prefix)
        => Path.Combine(Path.GetTempPath(), prefix + "_" + Guid.NewGuid().ToString("N"));

    private static void TestVmInstallDirHelpers()
    {
        Expect(MainViewModel.NormalizeInstallDir(null) == string.Empty, "VM-01 null dir normalizes to empty");
        Expect(MainViewModel.NormalizeInstallDir("   ") == string.Empty, "VM-01 blank dir normalizes to empty");
        Expect(MainViewModel.NormalizeInstallDir("C:\\Games\\SH\\") == "C:\\Games\\SH", "VM-01 trailing separators trimmed");
        Expect(MainViewModel.NormalizeInstallDir("C:/Games/SH") == "C:\\Games\\SH", "VM-01 forward slashes converted");

        Expect(MainViewModel.DidInstallDirChange("C:\\A", "C:\\B"), "VM-01 different dirs detected as change");
        Expect(!MainViewModel.DidInstallDirChange("C:\\A", "C:\\A"), "VM-01 same dir not a change");
        Expect(!MainViewModel.DidInstallDirChange("C:\\A\\", "C:\\A"), "VM-01 trailing slash not a change");
        Expect(!MainViewModel.DidInstallDirChange("C:\\A", null), "VM-01 null new dir not a change vs existing");
        Expect(MainViewModel.DidInstallDirChange(null, "C:\\A"), "VM-01 null old dir is a change");

        Console.WriteLine("[VM-01] Install dir normalization & change detection OK");
    }

    private static void TestVmStateLabels()
    {
        Expect(MainViewModel.ResolveInstalledVersionText(false, null) == "ن نصب نشده", "VM-02 not-installed label");
        Expect(MainViewModel.ResolveInstalledVersionText(false, "1.2.3") == "ن نصب نشده", "VM-02 not-installed label ignores version");
        Expect(MainViewModel.ResolveInstalledVersionText(true, null) == "نصب‌شده", "VM-02 installed without version");
        Expect(MainViewModel.ResolveInstalledVersionText(true, "1.2.3") == "v1.2.3", "VM-02 installed with version");

        Expect(MainViewModel.ResolvePrimaryActionLabel(false) == "ابتدا مسیر بازی را انتخاب کنید", "VM-02 primary action label when missing");
        Expect(MainViewModel.ResolvePrimaryActionLabel(true) == "شروع بازی", "VM-02 primary action label when installed");

        Console.WriteLine("[VM-02] State labels OK");
    }

    private static void TestRendererResolution()
    {
        // No Vulkan report at all -> assume DXVK 3.1 works (no crash-report evidence against it).
        Expect(MainViewModel.ResolveEffectiveDxvkTier(null, "C:\\Games\\SH") == DxvkTier.V3_1,
            "REN-01 null report resolves to V3_1");

        // Compatible Vulkan device -> V3_1 unless it is the known-bad GTX 750 Ti.
        var ok = new VulkanCompatibilityReport { IsCompatible = true, IsDxvk24Compatible = true };
        Expect(MainViewModel.ResolveEffectiveDxvkTier(ok, "C:\\Games\\SH") == DxvkTier.V3_1,
            "REN-01 compatible device resolves to V3_1");

        // GTX 750 Ti (device id 0x1380) must fall back to the DXVK 2.4 compat bundle.
        var gtx750 = new VulkanCompatibilityReport
        {
            IsCompatible = true,
            IsDxvk24Compatible = true,
            PreferredDeviceName = "NVIDIA GeForce GTX 750 Ti"
        };
        gtx750.Devices.Add(new VulkanDeviceReport
        {
            Name = "NVIDIA GeForce GTX 750 Ti",
            VendorId = 0x10DE,
            DeviceId = 0x1380
        });
        Expect(VulkanProbeService.IsGtx750TiPreferred(gtx750), "REN-01 GTX 750 Ti detected");
        Expect(MainViewModel.ResolveEffectiveDxvkTier(gtx750, "C:\\Games\\SH") == DxvkTier.V2_4,
            "REN-01 GTX 750 Ti resolves to V2_4 when bundle present");

        // Incompatible Vulkan without the 2.4 bundle -> native D3D9.
        var bad = new VulkanCompatibilityReport { IsCompatible = false, IsDxvk24Compatible = false };
        Expect(MainViewModel.ResolveEffectiveDxvkTier(bad, "C:\\empty-dir") == DxvkTier.None,
            "REN-01 incompatible Vulkan without bundle resolves to native D3D9");

        Console.WriteLine("[REN-01] Renderer resolution OK");
    }

    private static void TestGraphicsPresets()
    {
        foreach (GraphicsPresetId preset in Enum.GetValues<GraphicsPresetId>())
        {
            var label = GraphicsPresetService.GetPresetLabelFa(preset);
            var shortLabel = GraphicsPresetService.GetPresetShortLabel(preset);
            var desc = GraphicsPresetService.GetPresetDescriptionFa(preset);
            Expect(!string.IsNullOrWhiteSpace(label), $"GFX-01 label for {preset}");
            Expect(!string.IsNullOrWhiteSpace(shortLabel), $"GFX-01 short label for {preset}");
            Expect(!string.IsNullOrWhiteSpace(desc), $"GFX-01 description for {preset}");
        }

        // MultiSamples index semantics: 0=Off, 1=2x, 2=4x, 3=8x
        var ultra = GraphicsPresetService.BuildPreset(GraphicsPresetId.Ultra);
        Expect(ultra.MultiSamples == 3, "GFX-01 Ultra requests 8x MSAA");
        var potato = GraphicsPresetService.BuildPreset(GraphicsPresetId.Potato);
        Expect(potato.MultiSamples == 0, "GFX-01 Potato disables MSAA");
        var high = GraphicsPresetService.BuildPreset(GraphicsPresetId.High);
        Expect(high.MultiSamples == 2, "GFX-01 High requests 4x MSAA");

        Expect(GraphicsPresetService.CurrentGraphicsXmlDefaultsVersion >= 1, "GFX-01 graphics XML defaults version present");
        Expect(!string.IsNullOrWhiteSpace(GraphicsPresetService.BuildDiffSummary(GraphicsPresetId.High, ultra)),
            "GFX-01 diff summary renders");

        Console.WriteLine("[GFX-01] Graphics presets OK");
    }

    private static void TestHardwareTierResolution()
    {
        var svc = new HardwareService();
        var avx512 = new HardwareProfile { SupportsAvx2 = true, SupportsAvx512 = true, DetectedBestCpuTier = CpuTier.Avx512 };
        var avx2 = new HardwareProfile { SupportsAvx2 = true, SupportsAvx512 = false, DetectedBestCpuTier = CpuTier.Avx2 };
        var sse2 = new HardwareProfile { SupportsAvx2 = false, SupportsAvx512 = false, DetectedBestCpuTier = CpuTier.Sse2 };

        Expect(svc.ResolveEffectiveTier(CpuTier.Auto, avx512) == CpuTier.Avx512, "HW-01 Auto on AVX-512 system");
        Expect(svc.ResolveEffectiveTier(CpuTier.Auto, sse2) == CpuTier.Sse2, "HW-01 Auto on SSE2 system");
        Expect(svc.ResolveEffectiveTier(CpuTier.Avx512, avx2) == CpuTier.Avx2, "HW-01 AVX-512 forced on non-AVX-512 falls back to best");
        Expect(svc.ResolveEffectiveTier(CpuTier.Avx2, sse2) == CpuTier.Sse2, "HW-01 AVX2 forced on non-AVX2 falls back to SSE2");
        Expect(svc.ResolveEffectiveTier(CpuTier.Avx2, avx512) == CpuTier.Avx2, "HW-01 AVX2 honored on AVX-512 system");

        Console.WriteLine("[HW-01] CPU tier resolution OK");
    }

    private static void TestGameConfigRoundtrip()
    {
        var dir = TempDir("shl_cfg");
        try
        {
            var svc = new GameConfigService();
            var values = new GameConfigValues
            {
                Language = "fa",
                ShowDxvkHud = true,
                Difficulty = "Hard",
                MultiplayerMode = "relay",
                PeerIp = "10.0.0.5",
                Port = 28000,
                RelayServer = "relay.example",
                RelayProto = "tcp",
                RelayTcpPort = 28001,
                RelayRoom = "room1",
                RelayKey = "secret-key",
                ConfiguredCpuTier = CpuTier.Avx2
            };

            svc.Write(dir, values, CpuTier.Avx2);
            Expect(File.Exists(Path.Combine(dir, "sh2perf.ini")), "CFG-01 sh2perf.ini written");

            var read = svc.Read(dir);
            Expect(read.Language == "fa", "CFG-01 language roundtrip");
            Expect(read.ShowDxvkHud, "CFG-01 dxvk hud roundtrip");
            Expect(read.Difficulty == "Hard", "CFG-01 difficulty roundtrip");
            Expect(read.MultiplayerMode == "relay", "CFG-01 multiplayer mode roundtrip");
            Expect(read.PeerIp == "10.0.0.5", "CFG-01 peer ip roundtrip");
            Expect(read.Port == 28000, "CFG-01 port roundtrip");
            Expect(read.RelayServer == "relay.example", "CFG-01 relay server roundtrip");
            Expect(read.RelayProto == "tcp", "CFG-01 relay proto roundtrip");
            Expect(read.RelayTcpPort == 28001, "CFG-01 relay tcp port roundtrip");
            Expect(read.RelayRoom == "room1", "CFG-01 relay room roundtrip");
            Expect(read.RelayKey == "secret-key", "CFG-01 relay key roundtrip");
            Expect(read.ConfiguredCpuTier == CpuTier.Avx2, "CFG-01 cpu tier roundtrip");

            // Missing game dir must yield defaults instead of throwing.
            var missing = svc.Read(Path.Combine(dir, "does-not-exist"));
            Expect(missing.Language == "fa" && !missing.ShowDxvkHud, "CFG-01 read on missing dir returns defaults");

            // Native D3D9 toggle moves d3d9.dll into the _remaster/dxvk backup and back.
            var d3d9Path = Path.Combine(dir, "d3d9.dll");
            File.WriteAllText(d3d9Path, "fake-dx");
            Expect(GameConfigService.SetNativeD3d9Mode(dir, enableNative: true), "CFG-02 enable native d3d9 succeeds");
            Expect(!File.Exists(d3d9Path), "CFG-02 d3d9.dll removed for native mode");
            Expect(File.Exists(Path.Combine(dir, "_remaster", "dxvk", "d3d9_active_backup.bin")), "CFG-02 d3d9.dll backed up");
            Expect(GameConfigService.SetNativeD3d9Mode(dir, enableNative: false), "CFG-02 disable native d3d9 succeeds");
            Expect(File.Exists(d3d9Path), "CFG-02 d3d9.dll restored after disabling native mode");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
        Console.WriteLine("[CFG-01/02] Game config roundtrip OK");
    }

    private static void TestSettingsStoreDefaults()
    {
        var store = new LocalSettingsStore();
        var settings = store.Load();
        Expect(settings != null, "STORE-01 load returns settings");
        Expect(settings.OfflineMode, "STORE-01 offline mode defaults to true");
        Expect(settings.SelectedCpuTier == CpuTier.Auto, "STORE-01 cpu tier defaults to Auto");
        Console.WriteLine("[STORE-01] Settings store defaults OK");
    }

    private static void TestTelemetrySanitize()
    {
        var cleaned = TelemetryService.Sanitize("Bearer abc.def-ghi_jkl");
        Expect(cleaned.Contains("[REDACTED]"), "TEL-01 bearer token redacted");
        Expect(!cleaned.Contains("abc.def"), "TEL-01 bearer token value removed");

        cleaned = TelemetryService.Sanitize("api_key=SuperSecret123");
        Expect(cleaned.Contains("[REDACTED]") && !cleaned.Contains("SuperSecret123"), "TEL-01 api key redacted");

        cleaned = TelemetryService.Sanitize("password: hunter2");
        Expect(cleaned.Contains("[REDACTED]") && !cleaned.Contains("hunter2"), "TEL-01 password redacted");

        Expect(TelemetryService.Sanitize(null) == string.Empty, "TEL-01 null sanitizes to empty");
        Console.WriteLine("[TEL-01] Telemetry sanitization OK");
    }

    private static void TestDefenderExclusionSafety()
    {
        Expect(!DefenderExclusionService.IsSafeDedicatedExclusionDir(null), "DEF-01 null path rejected");
        Expect(!DefenderExclusionService.IsSafeDedicatedExclusionDir(""), "DEF-01 empty path rejected");
        Expect(!DefenderExclusionService.IsSafeDedicatedExclusionDir("C:\\"), "DEF-01 drive root rejected");
        Expect(!DefenderExclusionService.IsSafeDedicatedExclusionDir("C:\\Windows"), "DEF-01 system dir rejected");
        Expect(DefenderExclusionService.IsSafeDedicatedExclusionDir("C:\\Games\\Stronghold Legends"), "DEF-01 game folder accepted");
        Console.WriteLine("[DEF-01] Defender exclusion safety OK");
    }

    private static void TestMainViewModelSmoke()
    {
        try
        {
            var vm = new MainViewModel();
            Expect(vm.Hardware != null, "VM-03 hardware detected");
            Expect(!string.IsNullOrWhiteSpace(vm.PrimaryGpuName), "VM-03 primary GPU name present");
            Expect(!string.IsNullOrWhiteSpace(vm.LauncherVersionText), "VM-03 launcher version present");
            Expect(!vm.IsGameInstalled, "VM-03 game not installed by default in test env");
            Expect(vm.PrimaryActionLabel == "ابتدا مسیر بازی را انتخاب کنید", "VM-03 primary action label");
            Expect(vm.SettingCpuTierIndex >= 0 && vm.SettingCpuTierIndex <= 3, "VM-03 cpu tier index in range");
            Expect(vm.GraphicsPresetOptions.Length == 8, "VM-03 eight graphics presets exposed");
            Expect(vm.MonitorOptions.Count >= 1, "VM-03 monitor options initialized");
            Expect(vm.RefreshRateOptions.Count >= 1, "VM-03 refresh rate options initialized");
        }
        catch (Exception ex)
        {
            Expect(false, $"VM-03 smoke test threw: {ex.Message}");
        }
        Console.WriteLine("[VM-03] MainViewModel smoke OK");
    }

    private static int Main()
    {
        Console.WriteLine("== Stronghold Legends Launcher — offline test suite ==");
        TestVmInstallDirHelpers();
        TestVmStateLabels();
        TestRendererResolution();
        TestGraphicsPresets();
        TestHardwareTierResolution();
        TestGameConfigRoundtrip();
        TestSettingsStoreDefaults();
        TestTelemetrySanitize();
        TestDefenderExclusionSafety();
        TestMainViewModelSmoke();

        Console.WriteLine();
        Console.WriteLine($"== {_run - _failed}/{_run} checks passed, {_failed} failed ==");
        return _failed == 0 ? 0 : 1;
    }
}
