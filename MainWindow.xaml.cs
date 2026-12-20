using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CodeWalker.GameFiles;
using Microsoft.Win32;
using MessageBox = ApexVLauncher.LocalizedMessageBox;

namespace ApexVLauncher;

public class LogItem
{
    public string Text { get; set; } = "";
    public Brush Color { get; set; } = Brushes.LightGray;
}

public partial class MainWindow : Window
{
    private readonly ObservableCollection<LogItem> _logs = new();
    private readonly ObservableCollection<VehicleDlcSourceItem> _vehicleDlcSources = new();
    private readonly ObservableCollection<VehicleDlcPreviewVehicle> _vehicleDlcPreviewVehicles = new();
    private readonly RpfOperationDispatcher _rpfDispatcher = new();
    private readonly Queue<string> _vehicleDlcLogLines = new();
    private LauncherEngine _engine;
    private OpenIvEngine _openIv = null!;
    private VehicleDlcScanResult? _vehicleDlcScan;
    private CancellationTokenSource? _vehicleDlcScanCts;
    private CancellationTokenSource? _vehicleDlcConflictCts;
    private CancellationTokenSource? _vehicleDlcBuildCts;
    private string _currentRpfFile = "";
    private string _currentRpfSubDir = "";
    private OivPreviewInfo? _pendingOiv;
    private GameConfigInspection? _gameConfigInspection;
    private GameConfigDocument? _loadedGameConfig;
    private GameConfigValidationResult? _gameConfigValidation;
    private string _gameConfigOperationStatus = "";
    private bool _loadingGameConfigEditor;
    private bool _gameConfigDirty;
    private bool _gameConfigPageInitialized;
    private bool _isRunning;
    private bool _integrityReportHasRun;
    private bool _normalizingVehicleDlcName;
    private bool _isVehicleDlcBuildRunning;
    private bool _closeAfterVehicleDlcBuild;
    private bool _asiPromptShown;
    private ScanResult? _lastScan;
    private string _lastVehicleDlcArchivePath = "";
    private readonly DispatcherTimer _liveLogTimer;
    private HwndSource? _hwndSource;
    private const int HOTKEY_ID = 9001;

    public MainWindow()
    {
        InitializeComponent();
        AppLanguage language = AppLanguage.Indonesian;
        try
        {
            language = LocalizationService.LoadLanguagePreference();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show($"Tidak dapat membaca pilihan bahasa. Bahasa Indonesia digunakan.\n{ex.Message}", "Preferensi Bahasa", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        CmbLanguage.SelectedIndex = language == AppLanguage.English ? 1 : 0;
        LocalizationService.SetLanguage(language);
        LocalizationService.AttachAndApply(this);
        CmbLanguage.SelectionChanged += CmbLanguage_SelectionChanged;

        LogListBox.ItemsSource = _logs;
        VehicleDlcSourcesList.ItemsSource = _vehicleDlcSources;
        VehicleDlcPreviewList.ItemsSource = _vehicleDlcPreviewVehicles;

        _engine = CreateEngine(AppContext.BaseDirectory);
        RefreshVehicleDlcHistory();

        _liveLogTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _liveLogTimer.Tick += (_, _) => RefreshLiveLogText();
        _liveLogTimer.Start();

        Loaded += async (_, _) =>
        {
            CheckPinLockOnStartup();
            await RunScanAsync();
        };
        SourceInitialized += MainWindow_SourceInitialized;
        Closed += MainWindow_Closed;
    }

    private async void CmbLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CmbLanguage.SelectedIndex < 0) return;

        AppLanguage language = CmbLanguage.SelectedIndex == 1 ? AppLanguage.English : AppLanguage.Indonesian;
        LocalizationService.SetLanguage(language);
        LocalizationService.AttachAndApply(this);
        RefreshGameConfigDisplay();
        LogListBox.Items.Refresh();
        ModItemsList.Items.Refresh();

        try
        {
            LocalizationService.SaveLanguagePreference(language);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Tidak dapat menyimpan pilihan bahasa.\n{ex.Message}", "Preferensi Bahasa", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        if (_integrityReportHasRun)
            await VerifyCoreFilesAsync();
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        var helper = new WindowInteropHelper(this);
        _hwndSource = HwndSource.FromHwnd(helper.Handle);
        _hwndSource?.AddHook(WndProc);
        RegisterHotKey(helper.Handle, HOTKEY_ID, 0x0002 | 0x0001, 0x4B);
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _vehicleDlcScanCts?.Cancel();
        _vehicleDlcConflictCts?.Cancel();
        try
        {
            _vehicleDlcScan?.DeleteTemporaryFiles();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Folder ekstraksi sementara tidak dapat dibersihkan.\n{ex.Message}",
                "Pembersihan DLC Converter", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        try
        {
            var helper = new WindowInteropHelper(this);
            UnregisterHotKey(helper.Handle, HOTKEY_ID);
            _hwndSource?.RemoveHook(WndProc);
        }
        catch { }
        _liveLogTimer.Stop();
        _rpfDispatcher.Dispose();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0312 && wParam.ToInt32() == HOTKEY_ID)
        {
            handled = true;
            _engine.PanicKillGame();
        }
        return IntPtr.Zero;
    }

    private void CheckPinLockOnStartup()
    {
        string? savedPin = _engine.GetDevPin();
        if (!string.IsNullOrEmpty(savedPin))
        {
            PinOverlay.Visibility = Visibility.Visible;
            TxtPinStatus.Text = "Status: Aktif (terkunci saat startup)";
        }
        else
        {
            PinOverlay.Visibility = Visibility.Collapsed;
            TxtPinStatus.Text = "Status: Nonaktif (langsung masuk)";
        }
    }

    private void BtnPinUnlock_Click(object sender, RoutedEventArgs e)
    {
        string? savedPin = _engine.GetDevPin();
        if (PwdUnlockPin.Password == savedPin)
        {
            PinOverlay.Visibility = Visibility.Collapsed;
            PwdUnlockPin.Clear();
        }
        else
        {
            MessageBox.Show("PIN Developer salah!", "Akses Ditolak", MessageBoxButton.OK, MessageBoxImage.Error);
            PwdUnlockPin.Clear();
        }
    }

    private void BtnPinExit_Click(object sender, RoutedEventArgs e) => Close();

    private void BtnSetPin_Click(object sender, RoutedEventArgs e)
    {
        string pin = TxtNewPin.Text.Trim();
        if (pin.Length < 4)
        {
            MessageBox.Show("Masukkan PIN minimal 4 karakter.", "PIN Dev", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _engine.SetDevPin(pin);
        TxtNewPin.Clear();
        TxtPinStatus.Text = "Status: Aktif (terkunci saat startup)";
        MessageBox.Show("PIN Developer berhasil dipasang! Aplikasi akan meminta PIN saat dibuka berikutnya.", "PIN Dev", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnClearPin_Click(object sender, RoutedEventArgs e)
    {
        _engine.SetDevPin(null);
        TxtPinStatus.Text = "Status: Nonaktif (langsung masuk)";
        MessageBox.Show("PIN Developer telah dihapus.", "PIN Dev", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private LauncherEngine CreateEngine(string folderPath)
    {
        var eng = new LauncherEngine(folderPath);
        _openIv = new OpenIvEngine(eng.BaseDir);
        eng.OnLog += AddLog;
        eng.OnHardwareUpdated += UpdateHardwareCards;
        eng.OnWatchdogUpdated += UpdateWatchdogBar;
        eng.OnProgressUpdated += step => Dispatcher.BeginInvoke(() => LaunchProgress.Value = step);
        return eng;
    }

    private void AddLog(string message, string level, Color color)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _logs.Add(new LogItem
            {
                Text = message,
                Color = new SolidColorBrush(color)
            });
            if (_logs.Count > 0) LogListBox.ScrollIntoView(_logs[^1]);
        });
    }

    private void UpdateHardwareCards(HardwareSnapshot hw)
    {
        Dispatcher.Invoke(() =>
        {
            TxtCpuName.Text = hw.CpuName;
            TxtCpuSub.Text = $"{hw.CpuCores} Cores / {hw.CpuThreads} Threads";

            TxtGpuName.Text = hw.GpuName;
            TxtGpuSub.Text = hw.GpuNote;

            TxtRamValue.Text = $"{hw.FreeRamMB:N0} MB Bebas";
            TxtRamSub.Text = $"Total: {hw.TotalRamMB:N0} MB";
            TxtRamTopApps.Text = string.IsNullOrEmpty(hw.TopRamApps) ? "RAM sistem stabil" : $"Top: {hw.TopRamApps}";

            TxtDiskValue.Text = $"{hw.DriveLetter}: [{hw.StorageDetail}]";
            TxtDiskHealth.Text = hw.DiskTempC > 0 ? $"Suhu: {hw.DiskTempC}C" : hw.FileSystem;
            TxtDiskSub.Text = hw.TotalDiskGB > 0
                ? $"Bebas {hw.FreeDiskGB:0.0} / {hw.TotalDiskGB:0.0} GB ({hw.FreeDiskPct:0.0}%)"
                : hw.DiskName;

            if (hw.TotalDiskGB > 0)
            {
                double usedPct = Math.Clamp(100.0 - hw.FreeDiskPct, 0, 100);
                ProgDiskSpace.Value = usedPct;
                ProgDiskSpace.Foreground = new SolidColorBrush(usedPct > 88
                    ? Color.FromRgb(245, 158, 11)
                    : Color.FromRgb(16, 185, 129));
            }
        });
    }

    private void UpdateWatchdogBar(string status, Color dotColor, string bootTime, string elapsed, string gtaRam, string peakRam, string freeRam, int freezeCount)
    {
        Dispatcher.BeginInvoke(() =>
        {
            TxtWatchStatus.Text = status;
            WatchStatusDot.Fill = new SolidColorBrush(dotColor);
            TxtWatchBoot.Text = bootTime;
            TxtWatchElapsed.Text = elapsed;
            TxtWatchGtaRam.Text = gtaRam;
            TxtWatchPeakRam.Text = peakRam;
            TxtWatchFreeRam.Text = freeRam;
            TxtWatchFreeze.Text = $"Freeze: {freezeCount}";
        });
    }

    private async Task RunScanAsync()
    {
        BtnLaunch.IsEnabled = false;
        BtnRescan.IsEnabled = false;
        LaunchProgress.Value = 1;
        _logs.Clear();

        _lastScan = null;
        try
        {
            _lastScan = await Task.Run(() => _engine.ScanEnvironment());
        }
        catch (Exception ex)
        {
            AddLog($"Pemindaian sistem gagal: {ex.Message}", "ERR", Color.FromRgb(248, 113, 113));
            TxtHeroStatus.Text = GameConfigText("PEMINDAIAN GAGAL", "SYSTEM SCAN FAILED");
            TxtHeroDesc.Text = ex.Message;
            MessageBox.Show(
                $"{GameConfigText("Pemindaian sistem gagal:", "System scan failed:")}{Environment.NewLine}{ex.Message}",
                "APEX-V Scan",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            BtnRescan.IsEnabled = true;
            BtnLaunch.IsEnabled = false;
            return;
        }

        TxtSidebarGameVer.Text = _lastScan.GameVersionText;
        TxtSidebarConfig.Text = _lastScan.GameConfigSummary;
        TxtSidebarFolder.Text = _engine.BaseDir;

        TglSetDate2017.IsChecked = _lastScan.IsBuild1180;

        TxtGraphicsCurrent.Text = $"Config: {_lastScan.GameConfigSummary}";
        BtnRestoreSettings.IsEnabled = _engine.HasSettingsBackup();
        LoadAdvGraphicsToUi();
        LoadCmdlineToUi();

        BannerEnhancedWarn.Visibility = _lastScan.IsEnhancedDetected ? Visibility.Visible : Visibility.Collapsed;
        BannerFolderMissing.Visibility = _lastScan.CanLaunchAnyExe ? Visibility.Collapsed : Visibility.Visible;
        BannerLimitWarn.Visibility = string.IsNullOrEmpty(_lastScan.LimitWarningText) ? Visibility.Collapsed : Visibility.Visible;
        TxtLimitWarnMsg.Text = _lastScan.LimitWarningText;
        BannerBlocked.Visibility = _lastScan.BlockedFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtBlockedMsg.Text = $"Ditemukan {_lastScan.BlockedFiles.Count} file mod terblokir Windows!";

        SetCheckLabel(ChkRuntime, _lastScan.RuntimeStatus, _lastScan.RuntimeColor);
        SetCheckLabel(ChkShv, _lastScan.ShvStatus, _lastScan.ShvColor);
        SetCheckLabel(ChkShvdn, _lastScan.ShvdnStatus, _lastScan.ShvdnColor);
        SetCheckLabel(ChkLimitPatch, _lastScan.LimitPatchStatus, _lastScan.LimitPatchColor);
        SetCheckLabel(ChkModsScripts, _lastScan.ModsScriptsStatus, _lastScan.ModsScriptsColor);
        SetCheckLabel(ChkDefender, _lastScan.DefenderStatus, _lastScan.DefenderColor);

        ModItemsList.ItemsSource = _lastScan.ModEntries;
        TxtModsSummary.Text = _lastScan.ModEntries.Count == 0
            ? "Vanilla Bersih (0 mod/komponen)."
            : $"Total {_lastScan.ModEntries.Count} komponen/mod terdeteksi.";
        BtnModsUnblock.IsEnabled = _lastScan.BlockedFiles.Count > 0;

        if (_lastScan.IsFullVanillaLocked)
        {
            TxtVanillaTotalTitle.Text = "Mode Vanilla Total AKTIF (Mod Dinonaktifkan)";
            TxtVanillaTotalDesc.Text = "dinput8.dll (.disabled) & mods (mods_disabled) disembunyikan sementara.";
            BtnVanillaTotal.Content = "Aktifkan Semua Mod Kembali";
            BtnVanillaTotal.Style = (Style)FindResource("SuccessBtn");
            BtnVanillaTotal.IsEnabled = true;
        }
        else if (_lastScan.HasActiveLoaderOrModsDir)
        {
            TxtVanillaTotalTitle.Text = "Mode Vanilla Total (Matikan Semua Mod)";
            TxtVanillaTotalDesc.Text = "Rename dinput8.dll (.disabled) & folder mods (mods_disabled) dalam 1 klik.";
            BtnVanillaTotal.Content = "Mode Vanilla Total";
            BtnVanillaTotal.Style = (Style)FindResource("WarnBtn");
            BtnVanillaTotal.IsEnabled = true;
        }
        else
        {
            TxtVanillaTotalTitle.Text = "Game Sudah Vanilla Bersih";
            TxtVanillaTotalDesc.Text = "Tidak ada ASI Loader / folder mods aktif.";
            BtnVanillaTotal.Content = "Sudah Vanilla";
            BtnVanillaTotal.Style = (Style)FindResource("SecondaryBtn");
            BtnVanillaTotal.IsEnabled = false;
        }

        if (_lastScan.IsFullVanillaLocked && _lastScan.Issues == 0)
        {
            SetModeBadge("DEV | VANILLA TOTAL", "#064E3B", "#10B981", "#34D399");
            TxtHeroStatus.Text = "MODE VANILLA TOTAL - SIAP TESTING";
            TxtHeroStatus.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
        }
        else if (_lastScan.IsVanillaGame && _lastScan.Issues == 0)
        {
            SetModeBadge("DEV | VANILLA GAME", "#064E3B", "#10B981", "#34D399");
            TxtHeroStatus.Text = "VANILLA GAME BERSIH - SIAP TESTING";
            TxtHeroStatus.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
        }
        else if (_lastScan.Issues == 0)
        {
            SetModeBadge("DEV | MODDED OK", "#083344", "#06B6D4", "#22D3EE");
            TxtHeroStatus.Text = "MODDED BUILD - SEMUA KOMPONEN COCOK";
            TxtHeroStatus.Foreground = new SolidColorBrush(Color.FromRgb(34, 211, 238));
        }
        else
        {
            SetModeBadge($"DEV | PERINGATAN ({_lastScan.Issues})", "#451A03", "#F59E0B", "#FBBF24");
            TxtHeroStatus.Text = $"DITEMUKAN {_lastScan.Issues} PERINGATAN BUILD";
            TxtHeroStatus.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36));
        }

        TxtHeroDesc.Text = _lastScan.IsBuild1180
            ? "Terdeteksi Build 1180 (2017) - Tanggal 18/10/2017 otomatis diaktifkan."
            : "Build Legacy non-1180 - Tanggal sistem dibiarkan normal secara default.";

        BtnRescan.IsEnabled = true;
        BtnLaunch.IsEnabled = _lastScan.CanLaunchAnyExe;
        MaybeOfferAsiComponents();
    }

    private void SetModeBadge(string text, string bgHex, string borderHex, string fgHex)
    {
        BadgeModeText.Text = text;
        BadgeModeBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(bgHex));
        BadgeModeBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(borderHex));
        BadgeModeText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fgHex));
    }

    private static void SetCheckLabel(TextBlock tb, string text, Color color)
    {
        tb.Text = text;
        tb.Foreground = new SolidColorBrush(color);
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PanelDashboard == null || PanelLiveLogs == null || PanelGraphics == null || PanelMods == null || PanelOpenIv == null || PanelVehicleConverter == null || PanelGameConfig == null || PanelDevTools == null || PanelLogs == null || PanelCredits == null) return;

        PanelDashboard.Visibility = NavDashboard.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelLiveLogs.Visibility  = NavLiveLogs.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelGraphics.Visibility  = NavGraphics.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelMods.Visibility      = NavMods.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelOpenIv.Visibility    = NavOpenIv.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelVehicleConverter.Visibility = NavVehicleConverter.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelGameConfig.Visibility = NavGameConfig.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelDevTools.Visibility  = NavDevTools.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelLogs.Visibility      = NavLogs.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelCredits.Visibility   = NavCredits.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        if (NavDashboard.IsChecked == true)
        {
            TxtPageTitle.Text = "Developer Dashboard";
            TxtPageSub.Text = "APEX-V PRO Developer Edition | GTA V Legacy (2015 - Terbaru)";
        }
        else if (NavLiveLogs.IsChecked == true)
        {
            TxtPageTitle.Text = "Live Mod Debugger";
            TxtPageSub.Text = "Tail log SHV/SHVDN secara real-time saat game berjalan & edit config cepat";
            RefreshLiveLogText();
        }
        else if (NavGraphics.IsChecked == true)
        {
            TxtPageTitle.Text = "Advanced Grafik & commandline.txt";
            TxtPageSub.Text = "Setel manual seluruh parameter settings.xml & generator commandline.txt";
        }
        else if (NavMods.IsChecked == true)
        {
            TxtPageTitle.Text = "Mod & ASI Manager";
            TxtPageSub.Text = "Mode Vanilla Total, cek limit adjuster, & kontrol mod individual";
        }
        else if (NavOpenIv.IsChecked == true)
        {
            TxtPageTitle.Text = "OpenIV Engine | RPF7 & .OIV";
            TxtPageSub.Text = "Jelajahi arsip GTA V Legacy, pasang add-on DLC, dan rollback paket";
            RefreshOivHistory();
        }
        else if (NavVehicleConverter.IsChecked == true)
        {
            TxtPageTitle.Text = "FiveM to Single Player Converter";
            TxtPageSub.Text = "Konversi raw vehicle resource menjadi DLC RPF7 dengan preview, audio, XML, dan rollback";
            RefreshVehicleDlcHistory();
        }
        else if (NavGameConfig.IsChecked == true)
        {
            TxtPageTitle.Text = "GameConfig Manager";
            TxtPageSub.Text = "Deteksi, validasi XML, edit, backup dan restore gameconfig.xml di salinan mods";
            if (!_gameConfigPageInitialized)
                _ = ScanGameConfigAsync(confirmDiscard: false);
        }
        else if (NavDevTools.IsChecked == true)
        {
            TxtPageTitle.Text = "Packager & Core Integrity";
            TxtPageSub.Text = "Siapkan folder bersih, periksa file inti, dan gunakan alat developer";
        }
        else if (NavLogs.IsChecked == true)
        {
            TxtPageTitle.Text = "Log Sesi";
            TxtPageSub.Text = "Aktivitas dan diagnostik aplikasi";
        }
        else
        {
            TxtPageTitle.Text = "Credits";
            TxtPageSub.Text = "Pengembang dan sumber inspirasi aplikasi";
        }
    }

    private void BtnToggleMenu_Click(object sender, RoutedEventArgs e)
    {
        bool hideMenu = SidebarPanel.Visibility == Visibility.Visible;
        SidebarPanel.Visibility = hideMenu ? Visibility.Collapsed : Visibility.Visible;
        SidebarColumn.Width = hideMenu ? new GridLength(0) : new GridLength(230);
        BtnToggleMenu.ToolTip = hideMenu ? "Tampilkan menu" : "Sembunyikan menu";
    }

    private void MaybeOfferAsiComponents()
    {
        if (_asiPromptShown || _lastScan?.CanLaunchAnyExe != true) return;

        string[] availableComponents = { "OpenIV.asi", "openCameraV.asi" };
        string[] missingComponents = availableComponents
            .Where(name => File.Exists(Path.Combine(AppContext.BaseDirectory, name)) &&
                !File.Exists(Path.Combine(_engine.BaseDir, name)))
            .ToArray();
        if (missingComponents.Length == 0) return;

        _asiPromptShown = true;
        string componentList = string.Join(Environment.NewLine, missingComponents);
        if (MessageBox.Show(
                $"Komponen ASI berikut belum ada di folder utama game:{Environment.NewLine}{componentList}{Environment.NewLine}{Environment.NewLine}Salin komponen yang tersedia dari folder aplikasi ke game?",
                "Komponen ASI belum terpasang",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        try
        {
            foreach (string component in missingComponents)
                File.Copy(
                    Path.Combine(AppContext.BaseDirectory, component),
                    Path.Combine(_engine.BaseDir, component),
                    overwrite: false);
            MessageBox.Show(
                $"Komponen ASI berhasil disalin ke:{Environment.NewLine}{_engine.BaseDir}",
                "Pemasangan ASI",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(
                $"Tidak dapat menyalin komponen ASI ke folder game.{Environment.NewLine}{ex.Message}",
                "Pemasangan ASI gagal",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private static string GameConfigText(string indonesian, string english) =>
        LocalizationService.CurrentLanguage == AppLanguage.English ? english : indonesian;

    private bool ConfirmDiscardGameConfigChanges()
    {
        return !_gameConfigDirty ||
            MessageBox.Show(
                "Perubahan editor yang belum disimpan akan dibuang. Lanjutkan?",
                "GameConfig Manager",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) == MessageBoxResult.Yes;
    }

    private async Task ScanGameConfigAsync(bool confirmDiscard = true)
    {
        if (confirmDiscard && !ConfirmDiscardGameConfigChanges()) return;

        SetGameConfigBusy(true);
        _gameConfigOperationStatus = "";
        try
        {
            GameConfigInspection inspection = await Task.Run(() => _openIv.InspectGameConfig());
            ApplyGameConfigInspection(inspection, loadEditor: true);
            RefreshGameConfigBackups();
        }
        catch (Exception ex)
        {
            _gameConfigInspection = null;
            _gameConfigOperationStatus = $"{GameConfigText("Pemindaian GameConfig gagal:", "GameConfig scan failed:")}{Environment.NewLine}{ex.Message}";
            RefreshGameConfigDisplay();
        }
        finally
        {
            _gameConfigPageInitialized = true;
            SetGameConfigBusy(false);
        }
    }

    private void ApplyGameConfigInspection(GameConfigInspection inspection, bool loadEditor)
    {
        _gameConfigInspection = inspection;
        if (loadEditor)
        {
            _loadedGameConfig = inspection.ActiveDocument;
            _loadingGameConfigEditor = true;
            TxtGameConfigEditor.Text = inspection.ActiveDocument?.XmlText ?? "";
            _loadingGameConfigEditor = false;
            _gameConfigDirty = false;
            _gameConfigValidation = inspection.ActiveDocument == null
                ? null
                : inspection.ActiveDocument.IsFromMods
                    ? inspection.Mods.Validation
                    : inspection.Original.Validation;
        }
        RefreshGameConfigDisplay();
    }

    private void RefreshGameConfigDisplay()
    {
        var reportLines = new List<string>();
        if (_gameConfigInspection == null)
        {
            reportLines.Add(GameConfigText(
                "Pilih Scan & Load Active untuk memeriksa update.rpf dan memuat GameConfig.",
                "Select Scan & Load Active to inspect update.rpf and load the GameConfig."));
        }
        else
        {
            reportLines.Add($"{GameConfigText("Versi GTA V:", "GTA V version:")} {_gameConfigInspection.GameVersion}");
            AppendGameConfigArchiveReport(reportLines, GameConfigText("Arsip original", "Stock archive"), _gameConfigInspection.Original);
            AppendGameConfigArchiveReport(reportLines, GameConfigText("Arsip mods", "Mods archive"), _gameConfigInspection.Mods);

            if (_gameConfigInspection.LooseConfigPaths.Count > 0)
            {
                reportLines.Add($"{GameConfigText("File GameConfig lepas ditemukan:", "Loose GameConfig files found:")} {_gameConfigInspection.LooseConfigPaths.Count}");
                reportLines.AddRange(_gameConfigInspection.LooseConfigPaths.Select(path => $"  {path}"));
            }

            if (_gameConfigInspection.ActiveDocument == null)
                reportLines.Add(GameConfigText("GameConfig tidak ditemukan di arsip original atau mods.", "GameConfig was not found in the stock or mods archive."));
        }

        if (!string.IsNullOrWhiteSpace(_gameConfigOperationStatus))
        {
            reportLines.Add("");
            reportLines.Add(LocalizationService.TranslateText(_gameConfigOperationStatus));
        }

        TxtGameConfigReport.Text = string.Join(Environment.NewLine, reportLines);
        TxtGameConfigSource.Text = _loadedGameConfig == null
            ? GameConfigText("Belum ada GameConfig yang dimuat.", "No GameConfig is loaded.")
            : $"{GameConfigText("Sumber editor:", "Editor source:")} " +
              $"{(_loadedGameConfig.IsFromMods ? GameConfigText("salinan mods", "mods copy") : GameConfigText("arsip original (baca-saja)", "stock archive (read-only source)"))} " +
              $"({_loadedGameConfig.ArchivePath})";

        if (_gameConfigValidation != null)
        {
            TxtGameConfigValidation.Text = FormatGameConfigValidation(_gameConfigValidation);
        }
        else if (_gameConfigDirty)
        {
            TxtGameConfigValidation.Text = GameConfigText(
                "Editor berubah; jalankan Validate XML sebelum menyimpan.",
                "The editor has changed; run Validate XML before saving.");
        }
        else
        {
            TxtGameConfigValidation.Text = GameConfigText(
                "Validasi struktural hanya memeriksa XML dan struktur dasar; kompatibilitas game/mod tidak dapat dipastikan.",
                "Structural validation checks XML and basic structure only; game/mod compatibility is not verified.");
        }
    }

    private void AppendGameConfigArchiveReport(
        List<string> lines,
        string label,
        GameConfigArchiveInspection archive)
    {
        string relativePath = Path.GetRelativePath(_openIv.BaseDir, archive.ArchivePath);
        lines.Add($"{label}: {relativePath}");
        lines.Add($"  {GameConfigText("Arsip", "Archive")}: {(archive.ArchiveExists ? GameConfigText("ditemukan", "found") : GameConfigText("tidak ditemukan", "not found"))}");
        if (!archive.ArchiveExists) return;

        lines.Add($"  {GameConfigText("gameconfig.xml", "gameconfig.xml")}: {(archive.EntryFound ? GameConfigText("ditemukan", "found") : GameConfigText("tidak ditemukan", "not found"))}");
        if (archive.Validation != null)
            lines.Add($"  {FormatGameConfigValidation(archive.Validation)}");
    }

    private string FormatGameConfigValidation(GameConfigValidationResult validation)
    {
        if (!validation.IsValid)
            return $"{GameConfigText("Validasi struktur: GAGAL.", "Structural validation: FAILED.")} {validation.ErrorMessage}";

        return $"{GameConfigText("Validasi struktur: LULUS.", "Structural validation: PASSED.")} " +
               $"{GameConfigText("Root", "Root")}: <{validation.RootElement}>; " +
               $"{GameConfigText("item InitDatas", "InitDatas items")}: {validation.InitDataItems}.";
    }

    private void SetGameConfigBusy(bool isBusy)
    {
        BtnGameConfigScan.IsEnabled = !isBusy;
        BtnGameConfigLoadOriginal.IsEnabled = !isBusy;
        BtnGameConfigValidate.IsEnabled = !isBusy;
        BtnGameConfigBackup.IsEnabled = !isBusy;
        BtnGameConfigRestoreStock.IsEnabled = !isBusy;
        BtnGameConfigSave.IsEnabled = !isBusy;
        BtnOpenGameConfigBackups.IsEnabled = !isBusy;
        BtnGameConfigRestoreBackup.IsEnabled = !isBusy && CmbGameConfigBackups.SelectedItem != null;
        CmbGameConfigBackups.IsEnabled = !isBusy;
        TxtGameConfigEditor.IsEnabled = !isBusy;
    }

    private void RefreshGameConfigBackups()
    {
        try
        {
            IReadOnlyList<GameConfigBackupItem> backups = _openIv.GetGameConfigBackups();
            CmbGameConfigBackups.ItemsSource = backups;
            CmbGameConfigBackups.SelectedIndex = backups.Count > 0 ? 0 : -1;
            BtnGameConfigRestoreBackup.IsEnabled = backups.Count > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _gameConfigOperationStatus = $"{GameConfigText("Gagal membaca daftar backup:", "Failed to read the backup list:")}{Environment.NewLine}{ex.Message}";
            RefreshGameConfigDisplay();
        }
    }

    private async void BtnGameConfigScan_Click(object sender, RoutedEventArgs e) =>
        await ScanGameConfigAsync();

    private async void BtnGameConfigLoadOriginal_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscardGameConfigChanges()) return;

        SetGameConfigBusy(true);
        _gameConfigOperationStatus = "";
        try
        {
            GameConfigDocument document = await Task.Run(() => _openIv.LoadOriginalGameConfig());
            SetLoadedGameConfig(document);
            _gameConfigValidation = await Task.Run(() => _openIv.ValidateGameConfig(document.XmlText));
            RefreshGameConfigDisplay();
        }
        catch (Exception ex)
        {
            _gameConfigOperationStatus = $"{GameConfigText("Gagal memuat GameConfig original:", "Failed to load the stock GameConfig:")}{Environment.NewLine}{ex.Message}";
            RefreshGameConfigDisplay();
            MessageBox.Show(ex.Message, "GameConfig Manager", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetGameConfigBusy(false);
        }
    }

    private async void BtnGameConfigValidate_Click(object sender, RoutedEventArgs e)
    {
        string xmlText = TxtGameConfigEditor.Text;
        SetGameConfigBusy(true);
        try
        {
            _gameConfigValidation = await Task.Run(() => _openIv.ValidateGameConfig(xmlText));
            RefreshGameConfigDisplay();
        }
        catch (Exception ex)
        {
            _gameConfigValidation = null;
            _gameConfigOperationStatus = $"{GameConfigText("Validasi GameConfig gagal:", "GameConfig validation failed:")}{Environment.NewLine}{ex.Message}";
            RefreshGameConfigDisplay();
        }
        finally
        {
            SetGameConfigBusy(false);
        }
    }

    private async void BtnGameConfigBackup_Click(object sender, RoutedEventArgs e)
    {
        SetGameConfigBusy(true);
        try
        {
            string path = await Task.Run(() => _openIv.BackupOriginalGameConfig());
            _gameConfigOperationStatus = $"{GameConfigText("Backup original berhasil dibuat:", "Stock backup created:")}{Environment.NewLine}{path}";
            RefreshGameConfigBackups();
            RefreshGameConfigDisplay();
        }
        catch (Exception ex)
        {
            _gameConfigOperationStatus = $"{GameConfigText("Gagal membuat backup original:", "Failed to create the stock backup:")}{Environment.NewLine}{ex.Message}";
            RefreshGameConfigDisplay();
            MessageBox.Show(ex.Message, "GameConfig Backup", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetGameConfigBusy(false);
        }
    }

    private async void BtnGameConfigSave_Click(object sender, RoutedEventArgs e)
    {
        if (IsTargetGameRunning())
        {
            MessageBox.Show(
                "Tutup GTA V dan launcher terlebih dahulu sebelum mengubah arsip mods.",
                "Game sedang berjalan",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (MessageBox.Show(
                "GameConfig akan disimpan hanya ke mods\\update\\update.rpf. Aplikasi membuat backup original dan salinan sebelum perubahan. Lanjutkan?",
                "Konfirmasi Simpan GameConfig",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        string xmlText = TxtGameConfigEditor.Text;
        SetGameConfigBusy(true);
        try
        {
            GameConfigSaveResult result = await Task.Run(() => _openIv.SaveGameConfigToMods(xmlText));
            _gameConfigDirty = false;
            _gameConfigOperationStatus = FormatGameConfigSaveResult(
                GameConfigText("GameConfig berhasil disimpan ke salinan mods.", "GameConfig saved to the mods copy."),
                result);
            await RefreshGameConfigAfterWriteAsync();
        }
        catch (Exception ex)
        {
            _gameConfigOperationStatus = $"{GameConfigText("Gagal menyimpan GameConfig:", "Failed to save GameConfig:")}{Environment.NewLine}{ex.Message}";
            _gameConfigValidation = await Task.Run(() => _openIv.ValidateGameConfig(xmlText));
            RefreshGameConfigDisplay();
            MessageBox.Show(ex.Message, "GameConfig Save", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetGameConfigBusy(false);
        }
    }

    private async void BtnGameConfigRestoreStock_Click(object sender, RoutedEventArgs e)
    {
        if (IsTargetGameRunning())
        {
            MessageBox.Show(
                "Tutup GTA V dan launcher terlebih dahulu sebelum mengubah arsip mods.",
                "Game sedang berjalan",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }
        if (!ConfirmDiscardGameConfigChanges()) return;
        if (MessageBox.Show(
                "Salin GameConfig dari update.rpf original ke mods. Versi mods saat ini akan di-backup. Lanjutkan?",
                "Pulihkan GameConfig Original",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        SetGameConfigBusy(true);
        try
        {
            GameConfigSaveResult result = await Task.Run(() => _openIv.RestoreOriginalGameConfigToMods());
            _gameConfigOperationStatus = FormatGameConfigSaveResult(
                GameConfigText("GameConfig original dipulihkan ke salinan mods.", "Stock GameConfig restored to the mods copy."),
                result);
            await RefreshGameConfigAfterWriteAsync();
        }
        catch (Exception ex)
        {
            _gameConfigOperationStatus = $"{GameConfigText("Gagal memulihkan GameConfig original:", "Failed to restore the stock GameConfig:")}{Environment.NewLine}{ex.Message}";
            RefreshGameConfigDisplay();
            MessageBox.Show(ex.Message, "GameConfig Restore", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetGameConfigBusy(false);
        }
    }

    private async void BtnGameConfigRestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (CmbGameConfigBackups.SelectedItem is not GameConfigBackupItem backup) return;
        if (IsTargetGameRunning())
        {
            MessageBox.Show(
                "Tutup GTA V dan launcher terlebih dahulu sebelum mengubah arsip mods.",
                "Game sedang berjalan",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }
        if (!ConfirmDiscardGameConfigChanges()) return;
        if (MessageBox.Show(
                $"{GameConfigText("Pulihkan backup ini ke mods?", "Restore this backup to mods?")}{Environment.NewLine}{backup.DisplayName}",
                "Restore GameConfig Backup",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        SetGameConfigBusy(true);
        try
        {
            GameConfigSaveResult result = await Task.Run(() => _openIv.RestoreGameConfigBackupToMods(backup.FullPath));
            _gameConfigOperationStatus = FormatGameConfigSaveResult(
                GameConfigText("Backup GameConfig dipulihkan ke salinan mods.", "GameConfig backup restored to the mods copy."),
                result);
            await RefreshGameConfigAfterWriteAsync();
        }
        catch (Exception ex)
        {
            _gameConfigOperationStatus = $"{GameConfigText("Gagal memulihkan backup GameConfig:", "Failed to restore the GameConfig backup:")}{Environment.NewLine}{ex.Message}";
            RefreshGameConfigDisplay();
            MessageBox.Show(ex.Message, "GameConfig Restore", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetGameConfigBusy(false);
        }
    }

    private void BtnOpenGameConfigBackups_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_openIv.GameConfigBackupRoot);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_openIv.GameConfigBackupRoot}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            _gameConfigOperationStatus = $"{GameConfigText("Gagal membuka folder backup:", "Failed to open the backup folder:")}{Environment.NewLine}{ex.Message}";
            RefreshGameConfigDisplay();
            MessageBox.Show(ex.Message, "GameConfig Backup", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void TxtGameConfigEditor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingGameConfigEditor) return;
        _gameConfigDirty = true;
        _gameConfigValidation = null;
        RefreshGameConfigDisplay();
    }

    private void SetLoadedGameConfig(GameConfigDocument document)
    {
        _loadedGameConfig = document;
        _loadingGameConfigEditor = true;
        TxtGameConfigEditor.Text = document.XmlText;
        _loadingGameConfigEditor = false;
        _gameConfigDirty = false;
    }

    private async Task RefreshGameConfigAfterWriteAsync()
    {
        RefreshGameConfigBackups();
        try
        {
            GameConfigInspection inspection = await Task.Run(() => _openIv.InspectGameConfig());
            ApplyGameConfigInspection(inspection, loadEditor: true);
        }
        catch (Exception ex)
        {
            _gameConfigOperationStatus += $"{Environment.NewLine}{GameConfigText("Penyimpanan berhasil, tetapi pemindaian ulang gagal:", "Save completed, but the follow-up scan failed:")}{Environment.NewLine}{ex.Message}";
            RefreshGameConfigDisplay();
        }
    }

    private string FormatGameConfigSaveResult(string summary, GameConfigSaveResult result)
    {
        var lines = new List<string>
        {
            summary,
            $"{GameConfigText("Arsip tujuan:", "Target archive:")} {Path.GetRelativePath(_openIv.BaseDir, result.ArchivePath)}",
            $"{GameConfigText("Backup original:", "Stock backup:")} {result.OriginalBackupPath}"
        };
        if (!string.IsNullOrWhiteSpace(result.PreviousBackupPath))
            lines.Add($"{GameConfigText("Backup sebelum perubahan:", "Pre-change backup:")} {result.PreviousBackupPath}");
        return string.Join(Environment.NewLine, lines);
    }

    private bool IsTargetGameRunning()
    {
        string[] processNames = ["GTA5", "GTAVLauncher", "PlayGTAV"];
        bool running = false;
        foreach (string processName in processNames)
        {
            foreach (Process process in Process.GetProcessesByName(processName))
            {
                using (process)
                    running = true;
            }
        }
        return running;
    }

    private void RefreshLiveLogText()
    {
        if (PanelLiveLogs == null || PanelLiveLogs.Visibility != Visibility.Visible) return;
        if (CmbLiveLogSource.SelectedItem is not ComboBoxItem item) return;
        string name = item.Content?.ToString() ?? "ScriptHookV.log";
        bool errorsOnly = ChkLiveErrorsOnly.IsChecked == true;
        var (text, info) = _engine.ReadLiveModLog(name, errorsOnly);
        TxtLiveLogViewer.Text = text;
        TxtLiveLogStatus.Text = info;
        TxtLiveLogViewer.ScrollToEnd();
    }

    private void CmbLiveLogSource_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshLiveLogText();
    private void ChkLiveFilter_Click(object sender, RoutedEventArgs e) => RefreshLiveLogText();
    private void BtnRefreshLiveLog_Click(object sender, RoutedEventArgs e) => RefreshLiveLogText();

    private void BtnQuickEditConfig_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string rel)
            _engine.OpenConfigInNotepad(rel);
    }

    private void LoadAdvGraphicsToUi()
    {
        var g = _engine.ReadAdvancedGraphics();
        TxtGfxWidth.Text = g.Width.ToString();
        TxtGfxHeight.Text = g.Height.ToString();
        CmbGfxDx.SelectedIndex = Math.Clamp(g.DxVersion, 0, 2);
        CmbGfxWindowed.SelectedIndex = Math.Clamp(g.Windowed, 0, 2);
        CmbGfxTex.SelectedIndex = Math.Clamp(g.Texture, 0, 2);
        CmbGfxShader.SelectedIndex = Math.Clamp(g.Shader, 0, 2);
        CmbGfxShadow.SelectedIndex = Math.Clamp(g.Shadow, 0, 3);
        CmbGfxRefl.SelectedIndex = Math.Clamp(g.Reflection, 0, 3);
        CmbGfxGrass.SelectedIndex = Math.Clamp(g.Grass, 0, 2);
        CmbGfxPostFx.SelectedIndex = Math.Clamp(g.PostFx, 0, 2);
        CmbGfxAf.SelectedIndex = g.Anisotropic switch { 2 => 1, 4 => 2, 8 => 3, 16 => 4, _ => 0 };
        CmbGfxMsaa.SelectedIndex = g.Msaa switch { 2 => 1, 4 => 2, 8 => 3, _ => 0 };
        ChkGfxVsync.IsChecked = g.VSync > 0;
        ChkGfxFxaa.IsChecked = g.Fxaa;
        SldGfxDensity.Value = Math.Clamp(g.DensityPct, 0, 100);
        TxtGfxDensityVal.Text = $"{(int)SldGfxDensity.Value}%";
        TxtGraphicsCurrent.Text = $"Config: {_lastScan?.GameConfigSummary ?? "-"}";
        if (!string.IsNullOrWhiteSpace(_engine.SettingsReadWarning))
            TxtGraphicsCurrent.Text = $"{GameConfigText("settings.xml tidak dapat dibaca:", "settings.xml could not be read:")} {_engine.SettingsReadWarning}";
    }

    private void SldGfxDensity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtGfxDensityVal != null) TxtGfxDensityVal.Text = $"{(int)SldGfxDensity.Value}%";
    }

    private void BtnLoadAdvGfx_Click(object sender, RoutedEventArgs e)
    {
        LoadAdvGraphicsToUi();
        if (string.IsNullOrWhiteSpace(_engine.SettingsReadWarning))
            MessageBox.Show("Parameter settings.xml berhasil dimuat.", "Advanced Grafik", MessageBoxButton.OK, MessageBoxImage.Information);
        else
            MessageBox.Show(_engine.SettingsReadWarning, "settings.xml", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async void BtnSaveAdvGfx_Click(object sender, RoutedEventArgs e)
    {
        if (IsTargetGameRunning())
        {
            MessageBox.Show(
                "Tutup GTA V dan launcher terlebih dahulu sebelum mengubah settings.xml.",
                "Game sedang berjalan",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(TxtGfxWidth.Text.Trim(), out int w) || w is < 640 or > 16384 ||
            !int.TryParse(TxtGfxHeight.Text.Trim(), out int h) || h is < 480 or > 8640)
        {
            MessageBox.Show(
                "Resolusi harus angka yang valid: lebar 640-16384 dan tinggi 480-8640.",
                "Resolusi tidak valid",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (CmbGfxDx.SelectedIndex < 0 || CmbGfxWindowed.SelectedIndex < 0 ||
            CmbGfxTex.SelectedIndex < 0 || CmbGfxShader.SelectedIndex < 0 ||
            CmbGfxShadow.SelectedIndex < 0 || CmbGfxRefl.SelectedIndex < 0 ||
            CmbGfxGrass.SelectedIndex < 0 || CmbGfxPostFx.SelectedIndex < 0 ||
            CmbGfxAf.SelectedIndex < 0 || CmbGfxMsaa.SelectedIndex < 0)
        {
            MessageBox.Show("Pilih nilai untuk semua opsi grafik sebelum menyimpan.", "Opsi belum lengkap", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var g = new AdvancedGraphicsSettings
        {
            Width = w,
            Height = h,
            DxVersion = CmbGfxDx.SelectedIndex,
            Windowed = CmbGfxWindowed.SelectedIndex,
            Texture = CmbGfxTex.SelectedIndex,
            Shader = CmbGfxShader.SelectedIndex,
            Shadow = CmbGfxShadow.SelectedIndex,
            Reflection = CmbGfxRefl.SelectedIndex,
            Grass = CmbGfxGrass.SelectedIndex,
            PostFx = CmbGfxPostFx.SelectedIndex,
            Anisotropic = CmbGfxAf.SelectedIndex switch { 1 => 2, 2 => 4, 3 => 8, 4 => 16, _ => 0 },
            Msaa = CmbGfxMsaa.SelectedIndex switch { 1 => 2, 2 => 4, 3 => 8, _ => 0 },
            VSync = ChkGfxVsync.IsChecked == true ? 1 : 0,
            Fxaa = ChkGfxFxaa.IsChecked == true,
            DensityPct = (int)SldGfxDensity.Value
        };

        var (ok, msg) = await Task.Run(() => _engine.SaveAdvancedGraphics(g, _lastScan?.Hardware.GpuName));
        MessageBox.Show(msg, "Simpan Advanced Grafik", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Error);
        await RunScanAsync();
    }

    private void LoadCmdlineToUi()
    {
        var flags = _engine.ReadCommandLineFlags();
        CmdWindowed.IsChecked = flags.Remove("-windowed");
        CmdBorderless.IsChecked = flags.Remove("-noborder");
        CmdIgnoreGpu.IsChecked = flags.Remove("-ignoreDifferentVideoCard");
        CmdNoDof.IsChecked = flags.Remove("-noInGameDOF");
        CmdMinSettings.IsChecked = flags.Remove("-useMinimumSettings");
        CmdSafemode.IsChecked = flags.Remove("-safemode");
        CmdDx10.IsChecked = flags.Remove("-DX10");
        CmdDx11.IsChecked = flags.Remove("-DX11");
        CmdDisableHt.IsChecked = flags.Remove("-disableHyperthreading");
        TxtCmdCustom.Text = string.Join(" ", flags);
        if (CmdDx10.IsChecked == true && CmdDx11.IsChecked == true)
            TxtCmdlineStatus.Text = GameConfigText(
                "Peringatan: pilih hanya salah satu, -DX10 atau -DX11.",
                "Warning: choose only one, -DX10 or -DX11.");
        else
            TxtCmdlineStatus.Text = string.IsNullOrWhiteSpace(_engine.CommandLineReadWarning)
                ? $"{GameConfigText("Parameter dimuat:", "Loaded parameters:")} {flags.Count + CountSelectedCommandLineFlags()} {GameConfigText("opsi", "options")}"
                : $"{GameConfigText("Gagal membaca commandline.txt:", "Could not read commandline.txt:")} {_engine.CommandLineReadWarning}";
    }

    private int CountSelectedCommandLineFlags() =>
        new[]
        {
            CmdWindowed.IsChecked, CmdBorderless.IsChecked, CmdIgnoreGpu.IsChecked,
            CmdNoDof.IsChecked, CmdMinSettings.IsChecked, CmdSafemode.IsChecked,
            CmdDx10.IsChecked, CmdDx11.IsChecked, CmdDisableHt.IsChecked
        }.Count(isChecked => isChecked == true);

    private void CmdDx10_Click(object sender, RoutedEventArgs e)
    {
        if (CmdDx10.IsChecked == true) CmdDx11.IsChecked = false;
    }

    private void CmdDx11_Click(object sender, RoutedEventArgs e)
    {
        if (CmdDx11.IsChecked == true) CmdDx10.IsChecked = false;
    }

    private void BtnSaveCmdline_Click(object sender, RoutedEventArgs e)
    {
        var flags = new List<string>();
        if (CmdWindowed.IsChecked == true) flags.Add("-windowed");
        if (CmdBorderless.IsChecked == true) flags.Add("-noborder");
        if (CmdIgnoreGpu.IsChecked == true) flags.Add("-ignoreDifferentVideoCard");
        if (CmdNoDof.IsChecked == true) flags.Add("-noInGameDOF");
        if (CmdMinSettings.IsChecked == true) flags.Add("-useMinimumSettings");
        if (CmdSafemode.IsChecked == true) flags.Add("-safemode");
        if (CmdDx10.IsChecked == true) flags.Add("-DX10");
        if (CmdDx11.IsChecked == true) flags.Add("-DX11");
        if (CmdDisableHt.IsChecked == true) flags.Add("-disableHyperthreading");
        if (!string.IsNullOrWhiteSpace(TxtCmdCustom.Text))
            flags.AddRange(TxtCmdCustom.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        var (ok, msg) = _engine.SaveCommandLineFlags(flags);
        TxtCmdlineStatus.Text = LocalizationService.TranslateText(msg);
        MessageBox.Show(msg, "commandline.txt", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Error);
    }

    private void BtnDeleteCmdline_Click(object sender, RoutedEventArgs e)
    {
        var (ok, msg) = _engine.DeleteCommandLine();
        LoadCmdlineToUi();
        TxtCmdlineStatus.Text = LocalizationService.TranslateText(msg);
        MessageBox.Show(msg, "commandline.txt", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private async void BtnPresetPotato_Click(object sender, RoutedEventArgs e) => await ApplyPresetAsync(GraphicsPreset.Potato720p, "Kentang 720p DX10.1");
    private async void BtnPresetStandard_Click(object sender, RoutedEventArgs e) => await ApplyPresetAsync(GraphicsPreset.StandardLaptop, "Standar 768p DX11");
    private async void BtnPresetHigh_Click(object sender, RoutedEventArgs e) => await ApplyPresetAsync(GraphicsPreset.High1080p, "High 1080p DX11");

    private async Task ApplyPresetAsync(GraphicsPreset preset, string label)
    {
        if (IsTargetGameRunning()) { MessageBox.Show("Tutup GTA V dulu.", "Info"); return; }
        var (ok, msg) = await Task.Run(() => _engine.ApplyGraphicsPreset(preset, _lastScan?.Hardware.GpuName));
        MessageBox.Show(msg, $"Preset: {label}", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Error);
        await RunScanAsync();
    }

    private async void BtnRestoreSettings_Click(object sender, RoutedEventArgs e)
    {
        if (IsTargetGameRunning())
        {
            MessageBox.Show("Tutup GTA V dan launcher terlebih dahulu sebelum memulihkan settings.xml.", "Game sedang berjalan", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var (ok, msg) = await Task.Run(() => _engine.RestoreSettingsBackup());
        MessageBox.Show(msg, "Pulihkan settings.xml", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        await RunScanAsync();
    }

    private async void BtnRescan_Click(object sender, RoutedEventArgs e) { if (!_isRunning) await RunScanAsync(); }

    private async void BtnPickFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning) return;
        var dlg = new OpenFolderDialog { Title = "Pilih Folder GTA V Legacy (berisi GTA5.exe)" };
        if (dlg.ShowDialog() == true && Directory.Exists(dlg.FolderName))
        {
            _engine.RequestStopAndCleanup();
            _engine = CreateEngine(dlg.FolderName);
            _asiPromptShown = false;
            RefreshVehicleDlcHistory();
            if (!string.IsNullOrWhiteSpace(TxtVehicleConverterDlcName.Text))
                _ = UpdateVehicleDlcConflictStatusAsync();
            _currentRpfFile = "";
            _currentRpfSubDir = "";
            _pendingOiv = null;
            RpfEntriesList.ItemsSource = null;
            TxtRpfCurrentPath.Text = "Belum ada arsip RPF terbuka";
            TxtOivMeta.Text = "Belum ada paket dipilih.";
            TxtOivPreviewOps.Clear();
            BtnInstallOiv.IsEnabled = false;
            RefreshOivHistory();
            await RunScanAsync();
        }
    }

    private async Task OpenRpfArchiveAsync(string path, string subDirPath = "")
    {
        TxtOpenIvStatus.Text = "Memuat arsip RPF...";
        TxtRpfSearch.Text = "";
        var items = await _rpfDispatcher.InvokeAsync(() => _openIv.OpenRpfArchive(path, subDirPath));
        _currentRpfFile = Path.GetFullPath(path);
        _currentRpfSubDir = subDirPath;
        RpfEntriesList.ItemsSource = items;
        UpdateRpfPathLabel();
        TxtOpenIvStatus.Text = $"Arsip terbuka | {items.Count} item";
    }

    private void UpdateRpfPathLabel()
    {
        if (string.IsNullOrEmpty(_currentRpfFile))
        {
            TxtRpfCurrentPath.Text = "Belum ada arsip RPF terbuka";
            return;
        }

        string relative = Path.GetRelativePath(_openIv.BaseDir, _currentRpfFile);
        TxtRpfCurrentPath.Text = string.IsNullOrEmpty(_currentRpfSubDir)
            ? relative
            : $"{relative}\\{_currentRpfSubDir}";
    }

    private async Task RefreshRpfEntriesAsync()
    {
        if (string.IsNullOrEmpty(_currentRpfFile)) return;
        string requestedFile = _currentRpfFile;
        string requestedSubDir = _currentRpfSubDir;
        string searchText = TxtRpfSearch.Text;
        try
        {
            var items = await _rpfDispatcher.InvokeAsync(() =>
                _openIv.ListDirectoryEntries(requestedSubDir, searchText));
            if (_currentRpfFile == requestedFile &&
                _currentRpfSubDir == requestedSubDir &&
                TxtRpfSearch.Text == searchText)
                RpfEntriesList.ItemsSource = items;
        }
        catch (Exception ex)
        {
            TxtOpenIvStatus.Text = $"Gagal memuat isi RPF: {ex.Message}";
        }
    }

    private void RefreshOivHistory()
    {
        if (_openIv != null)
            OivHistoryList.ItemsSource = _openIv.GetInstalledOivHistory();
    }

    private async void BtnOpenModsUpdateRpf_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string originalPath = Path.Combine(_openIv.BaseDir, "update", "update.rpf");
            string path = File.Exists(originalPath)
                ? originalPath
                : await Task.Run(() => _openIv.EnsureModsCopy(@"update\update.rpf"));
            await OpenRpfArchiveAsync(path);
        }
        catch (Exception ex)
        {
            TxtOpenIvStatus.Text = "Gagal membuka update.rpf";
            MessageBox.Show(ex.Message, "OpenIV Engine", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void BtnBrowseRpf_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Pilih arsip RPF GTA V Legacy",
            Filter = "RPF archives (*.rpf)|*.rpf|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            await OpenRpfArchiveAsync(dlg.FileName);
        }
        catch (Exception ex)
        {
            TxtOpenIvStatus.Text = "Gagal membuka arsip RPF";
            MessageBox.Show(ex.Message, "OpenIV Engine", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void TxtRpfSearch_TextChanged(object sender, TextChangedEventArgs e) =>
        await RefreshRpfEntriesAsync();

    private async void RpfEntriesList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (RpfEntriesList.SelectedItem is not RpfNodeItem item) return;

        if (item.IsDirectory)
        {
            _currentRpfSubDir = item.FullPath;
            UpdateRpfPathLabel();
            await RefreshRpfEntriesAsync();
            return;
        }

        string extension = Path.GetExtension(item.Name);
        if (!new[] { ".xml", ".meta", ".txt", ".ini" }.Contains(extension, StringComparer.OrdinalIgnoreCase))
            return;

        string entryPath = item.FullPath;
        try
        {
            byte[] data = await _rpfDispatcher.InvokeAsync(() => _openIv.ExtractEntryBytes(entryPath));
            if (data == null || data.Length == 0)
                throw new InvalidDataException($"CodeWalker mengembalikan data kosong untuk '{item.Name}'.");
            using var stream = new MemoryStream(data, writable: false);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string originalText = await reader.ReadToEndAsync();
            var editor = new RpfTextEditorWindow(Path.GetFileName(item.Name), originalText) { Owner = this };
            if (editor.ShowDialog() != true) return;
            string editedText = editor.EditedText;
            if (editedText == originalText) return;

            var confirm = MessageBox.Show(
                $"Simpan perubahan ke arsip:{Environment.NewLine}{_currentRpfFile}?{Environment.NewLine}{Environment.NewLine}Backup arsip dibuat sebelum penyimpanan.",
                "Simpan file RPF",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            TxtOpenIvStatus.Text = "Menyimpan perubahan ke arsip RPF...";
            string backupPath = await _rpfDispatcher.InvokeAsync(() =>
                _openIv.SaveTextEntry(entryPath, editedText));
            await OpenRpfArchiveAsync(_currentRpfFile, _currentRpfSubDir);
            TxtOpenIvStatus.Text = $"File disimpan. Backup: {backupPath}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Preview RPF", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void BtnRpfExtract_Click(object sender, RoutedEventArgs e)
    {
        if (RpfEntriesList.SelectedItem is not RpfNodeItem { IsDirectory: false } item)
        {
            MessageBox.Show("Pilih file di dalam arsip RPF untuk diekstrak.", "Extract RPF", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "Extract file dari RPF",
            FileName = Path.GetFileName(item.Name),
            Filter = "All files (*.*)|*.*",
            OverwritePrompt = true
        };
        if (dlg.ShowDialog() != true) return;
        string destinationPath = dlg.FileName;
        string entryPath = item.FullPath;
        string destinationName = Path.GetFileName(destinationPath);

        try
        {
            byte[] data = await _rpfDispatcher.InvokeAsync(() =>
                _openIv.ExtractEntryBytes(entryPath));
            if (data == null || data.Length == 0)
                throw new InvalidDataException($"CodeWalker mengembalikan data kosong untuk '{item.Name}'.");
            await File.WriteAllBytesAsync(destinationPath, data);
            TxtOpenIvStatus.Text = $"Extracted: {destinationName}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Extract RPF", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void BtnRpfImport_Click(object sender, RoutedEventArgs e)
    {
        if (RpfEntriesList.SelectedItem is not RpfNodeItem { IsDirectory: false } item)
        {
            MessageBox.Show("Pilih file di dalam arsip RPF untuk menentukan nama file yang akan diganti.", "Import/Replace", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new OpenFileDialog { Title = "Pilih file pengganti", Filter = "All files (*.*)|*.*", CheckFileExists = true };
        if (dlg.ShowDialog() != true) return;
        string sourcePath = dlg.FileName;
        string targetDirectory = _currentRpfSubDir;
        string targetFileName = item.Name;
        string archivePath = _currentRpfFile;
        string archiveSubdirectory = _currentRpfSubDir;

        var confirm = MessageBox.Show(
            $"Ganti '{targetFileName}' di arsip '{archivePath}' dengan file '{Path.GetFileName(sourcePath)}'?\nBackup arsip dibuat sebelum penyimpanan.",
            "Konfirmasi Import/Replace",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            TxtOpenIvStatus.Text = "Mengganti file di arsip RPF...";
            string backupPath = await _rpfDispatcher.InvokeAsync(() =>
                _openIv.ImportFileToCurrentRpf(targetDirectory, sourcePath, targetFileName));
            await OpenRpfArchiveAsync(archivePath, archiveSubdirectory);
            TxtOpenIvStatus.Text = $"File diganti. Backup: {backupPath}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Import/Replace RPF", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void BtnRpfDelete_Click(object sender, RoutedEventArgs e)
    {
        if (RpfEntriesList.SelectedItem is not RpfNodeItem { IsDirectory: false } item)
        {
            MessageBox.Show("Pilih file di dalam arsip RPF untuk dihapus.", "Delete RPF", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string entryPath = item.FullPath;
        var confirm = MessageBox.Show(
            $"Hapus '{item.Name}' dari arsip RPF berikut?\n{_currentRpfFile}\n\nBackup arsip dibuat sebelum penyimpanan.",
            "Konfirmasi Delete",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            TxtOpenIvStatus.Text = "Menghapus entry dari arsip RPF...";
            string backupPath = await _rpfDispatcher.InvokeAsync(() =>
                _openIv.DeleteEntryFromCurrentRpf(entryPath));
            await OpenRpfArchiveAsync(_currentRpfFile, _currentRpfSubDir);
            TxtOpenIvStatus.Text = $"Entry dihapus. Backup: {backupPath}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Delete RPF", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnScanDlcConflicts_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(_openIv.ScanDlcConflicts(), "DLC Conflict Radar", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void BtnVehicleAddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Pilih satu atau beberapa folder resource kendaraan",
            Multiselect = true
        };
        if (dialog.ShowDialog() == true)
            await AddVehicleSourcesAsync(dialog.FolderNames);
    }

    private async void BtnVehicleAddArchives_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Pilih arsip resource kendaraan",
            Filter = "Vehicle resources (*.zip;*.rar;*.7z)|*.zip;*.rar;*.7z|All files (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true
        };
        if (dialog.ShowDialog() == true)
            await AddVehicleSourcesAsync(dialog.FileNames);
    }

    private void VehicleDlcDropZone_DragEnter(object sender, DragEventArgs e) =>
        VehicleDlcDropZone_DragOver(sender, e);

    private void VehicleDlcDropZone_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void VehicleDlcDropZone_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
            await AddVehicleSourcesAsync(paths);
    }

    private async Task AddVehicleSourcesAsync(IEnumerable<string> paths)
    {
        if (_isVehicleDlcBuildRunning)
            return;

        var rejected = new List<string>();
        int added = 0;
        foreach (string path in paths)
        {
            try
            {
                string fullPath = Path.GetFullPath(path);
                bool isDirectory = Directory.Exists(fullPath);
                string extension = Path.GetExtension(fullPath);
                bool isArchive = extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".rar", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".7z", StringComparison.OrdinalIgnoreCase);
                if (!isDirectory && (!File.Exists(fullPath) || !isArchive))
                {
                    rejected.Add(path);
                    continue;
                }

                if (_vehicleDlcSources.Any(source =>
                    source.FullPath.Equals(fullPath, StringComparison.OrdinalIgnoreCase)))
                    continue;

                string displayName = isDirectory
                    ? Path.GetFileName(Path.TrimEndingDirectorySeparator(fullPath))
                    : Path.GetFileName(fullPath);
                _vehicleDlcSources.Add(new VehicleDlcSourceItem(fullPath, displayName));
                added++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                rejected.Add($"{path} ({ex.Message})");
            }
        }

        if (added > 0 && string.IsNullOrWhiteSpace(TxtVehicleConverterDlcName.Text))
        {
            string firstSource = _vehicleDlcSources[0].DisplayName;
            string sourceName = Path.HasExtension(firstSource) ? Path.GetFileNameWithoutExtension(firstSource) : firstSource;
            TxtVehicleConverterDlcName.Text = SanitizeVehicleDlcName(sourceName);
        }

        if (rejected.Count > 0)
            AppendVehicleDlcLog($"[WARN] Sumber dilewati: {string.Join("; ", rejected)}");
        if (added > 0)
            await ScanVehicleSourcesAsync();
        else if (rejected.Count > 0)
            TxtVehicleConverterStatus.Text = "Tidak ada folder atau arsip yang dapat ditambahkan.";
    }

    private async void BtnVehicleRemoveSource_Click(object sender, RoutedEventArgs e)
    {
        if (_isVehicleDlcBuildRunning)
            return;
        if ((sender as FrameworkElement)?.Tag is not string sourcePath)
            return;

        VehicleDlcSourceItem? source = _vehicleDlcSources.FirstOrDefault(item =>
            item.FullPath.Equals(sourcePath, StringComparison.OrdinalIgnoreCase));
        if (source is null)
            return;

        _vehicleDlcSources.Remove(source);
        await ScanVehicleSourcesAsync();
    }

    private async void BtnVehicleClearSources_Click(object sender, RoutedEventArgs e)
    {
        if (_isVehicleDlcBuildRunning)
            return;
        _vehicleDlcSources.Clear();
        TxtVehicleConverterDlcName.Clear();
        await ScanVehicleSourcesAsync();
        TxtVehicleConverterStatus.Text = "Tambahkan folder atau arsip untuk memulai.";
    }

    private async Task ScanVehicleSourcesAsync()
    {
        _vehicleDlcScanCts?.Cancel();
        if (_vehicleDlcScan is not null)
        {
            try
            {
                _vehicleDlcScan.DeleteTemporaryFiles();
            }
            catch (Exception ex)
            {
                AppendVehicleDlcLog($"[WARN] Pembersihan ekstraksi lama gagal: {ex.Message}");
            }
            _vehicleDlcScan = null;
        }

        _vehicleDlcPreviewVehicles.Clear();
        _vehicleDlcScanCts = null;
        BtnVehicleBuild.IsEnabled = false;
        BtnVehicleOpenOutput.IsEnabled = false;
        TxtVehicleBuildResult.Text = "Hasil konversi akan ditampilkan di sini.";
        TxtVehicleScanSummary.Text = "Memindai sumber...";
        TxtVehicleResourceCounts.Text = "YFT 0 | YTD 0 | Audio 0 | META 0";
        VehicleDlcProgressBar.IsIndeterminate = false;
        VehicleDlcProgressBar.Value = 0;

        if (_vehicleDlcSources.Count == 0)
        {
            TxtVehicleScanSummary.Text = "Belum ada hasil scan.";
            TxtVehicleConverterStatus.Text = "Pilih atau drop sumber untuk memulai.";
            TxtVehicleDlcConflictStatus.Text = "Tambahkan sumber untuk memeriksa konflik.";
            return;
        }

        var cancellation = new CancellationTokenSource();
        _vehicleDlcScanCts = cancellation;
        string[] sourcePaths = _vehicleDlcSources.Select(source => source.FullPath).ToArray();
        var progress = new Progress<VehicleDlcProgress>(ReportVehicleDlcProgress);
        TxtVehicleConverterStatus.Text = "Scan otomatis dijalankan...";
        try
        {
            VehicleDlcScanResult scan = await Task.Run(
                () => VehicleResourceScanner.Scan(
                    sourcePaths,
                    Path.Combine(Path.GetTempPath(), "APEX-V", "VehicleDlc"),
                    progress,
                    cancellation.Token),
                cancellation.Token);
            if (cancellation.IsCancellationRequested)
            {
                scan.DeleteTemporaryFiles();
                return;
            }

            _vehicleDlcScan = scan;
            foreach (VehicleDlcPreviewVehicle vehicle in scan.Vehicles)
                _vehicleDlcPreviewVehicles.Add(vehicle);
            TxtVehicleResourceCounts.Text =
                $"YFT {scan.ModelFileCount} | YTD {scan.TextureFileCount} | Audio {scan.AudioFileCount} | META {scan.MetadataFileCount}";
            TxtVehicleScanSummary.Text =
                $"{scan.Vehicles.Count} kendaraan terdeteksi dari {scan.SourcePaths.Count} sumber.";
            TxtVehicleConverterStatus.Text = "Scan selesai. Periksa preview dan opsi sebelum konversi.";
            VehicleDlcProgressBar.IsIndeterminate = false;
            VehicleDlcProgressBar.Value = 100;
            BtnVehicleBuild.IsEnabled = true;

            AppendVehicleDlcLog(
                $"[INFO] Scan selesai: {scan.Vehicles.Count} kendaraan, {scan.ModelFileCount} YFT, " +
                $"{scan.TextureFileCount} YTD, {scan.AudioFileCount} audio, {scan.MetadataFileCount} META.");
            foreach (string warning in scan.Warnings)
                AppendVehicleDlcLog($"[WARN] {warning}");
            _ = UpdateVehicleDlcConflictStatusAsync();
        }
        catch (OperationCanceledException)
        {
            TxtVehicleConverterStatus.Text = "Scan dibatalkan karena daftar sumber berubah.";
        }
        catch (Exception ex)
        {
            TxtVehicleScanSummary.Text = "Scan gagal.";
            TxtVehicleConverterStatus.Text = $"Gagal scan sumber: {ex.Message}";
            AppendVehicleDlcLog($"[ERR] Scan gagal: {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_vehicleDlcScanCts, cancellation))
                _vehicleDlcScanCts = null;
            cancellation.Dispose();
        }
    }

    private void VehicleConverterDlcName_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TxtVehicleConverterDlcName is null || BtnVehicleBuild is null)
            return;
        if (_normalizingVehicleDlcName)
            return;

        string sanitized = SanitizeVehicleDlcName(TxtVehicleConverterDlcName.Text);
        if (!sanitized.Equals(TxtVehicleConverterDlcName.Text, StringComparison.Ordinal))
        {
            int caret = TxtVehicleConverterDlcName.CaretIndex;
            _normalizingVehicleDlcName = true;
            TxtVehicleConverterDlcName.Text = sanitized;
            TxtVehicleConverterDlcName.CaretIndex = Math.Min(caret, sanitized.Length);
            _normalizingVehicleDlcName = false;
        }

        BtnVehicleBuild.IsEnabled = _vehicleDlcScan is not null && sanitized.Length > 0;
        if (_vehicleDlcSources.Count > 0 && sanitized.Length > 0)
            _ = UpdateVehicleDlcConflictStatusAsync();
    }

    private async Task UpdateVehicleDlcConflictStatusAsync()
    {
        _vehicleDlcConflictCts?.Cancel();
        var cancellation = new CancellationTokenSource();
        _vehicleDlcConflictCts = cancellation;
        string dlcName = TxtVehicleConverterDlcName.Text;
        try
        {
            await Task.Delay(300, cancellation.Token);
            bool installToGameRoot =
                TglVehicleAutoInstall.IsChecked == true &&
                TglVehicleInstallToGameRoot.IsChecked == true;
            VehicleDlcConflictStatus status = await Task.Run(
                () => _openIv.GetVehicleDlcConflictStatus(dlcName, installToGameRoot),
                cancellation.Token);
            if (!cancellation.IsCancellationRequested &&
                ReferenceEquals(_vehicleDlcConflictCts, cancellation))
                TxtVehicleDlcConflictStatus.Text = status.Message;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_vehicleDlcConflictCts, cancellation))
                _vehicleDlcConflictCts = null;
            cancellation.Dispose();
        }
    }

    private void VehicleInstallToGameRoot_Changed(object sender, RoutedEventArgs e)
    {
        if (TxtVehicleConverterDlcName is not null &&
            !string.IsNullOrWhiteSpace(TxtVehicleConverterDlcName.Text))
            _ = UpdateVehicleDlcConflictStatusAsync();
    }

    private async void BtnVehicleBuild_Click(object sender, RoutedEventArgs e)
    {
        VehicleDlcScanResult? currentScan = _vehicleDlcScan;
        if (currentScan is null)
        {
            MessageBox.Show("Scan sumber sebelum membuat DLC.", "FiveM to SP Converter",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string dlcName = TxtVehicleConverterDlcName.Text.Trim();
        if (dlcName.Length == 0)
        {
            MessageBox.Show("Masukkan nama DLC yang valid.", "FiveM to SP Converter",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        bool autoInstall = TglVehicleAutoInstall.IsChecked == true;
        bool installToGameRoot = autoInstall && TglVehicleInstallToGameRoot.IsChecked == true;
        bool autoRegister = TglVehicleAutoRegister.IsChecked == true;
        string spawnNameOverride = TxtVehicleConverterSpawnName.Text;
        string outputRoot = Path.Combine(AppContext.BaseDirectory, "GeneratedVehicleDlcs");
        string target = autoInstall
            ? Path.Combine(installToGameRoot ? _openIv.BaseDir : _openIv.ModsDir, "update", "x64", "dlcpacks", dlcName, "dlc.rpf")
            : Path.Combine(outputRoot, dlcName, "dlc.rpf");
        string overwriteWarning = File.Exists(target)
            ? autoInstall
                ? "\n\nDLC dengan nama ini sudah ada dan akan diganti; backup dan rollback akan disiapkan."
                : "\n\nArsip output dengan nama ini sudah ada dan akan dicadangkan di folder yang sama."
            : "";
        string confirmMessage =
            $"Konversi {currentScan.Vehicles.Count} kendaraan ke paket DLC '{dlcName}'?\n\n" +
            $"Tujuan: {target}\n" +
            $"Auto-install: {(autoInstall ? "Ya" : "Tidak")}\n" +
            $"Lokasi instalasi: {(installToGameRoot ? "root game (arsip original)" : autoInstall ? "mods" : "folder output")}\n" +
            $"Registrasi dlclist.xml: {(autoRegister ? "Ya" : "Tidak")}" +
            overwriteWarning;
        if (MessageBox.Show(confirmMessage, "Konfirmasi Konversi DLC",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var buildCancellation = new CancellationTokenSource();
        _vehicleDlcBuildCts = buildCancellation;
        _isVehicleDlcBuildRunning = true;
        var options = new VehicleDlcBuildOptions(
            TglVehicleNormalizeXml.IsChecked == true,
            TglVehicleIncludeAudio.IsChecked == true,
            TglVehicleSpawnNames.IsChecked == true,
            1);
        var progress = new Progress<VehicleDlcProgress>(ReportVehicleDlcProgress);
        SetVehicleDlcControlsBusy(true);
        BtnVehicleOpenOutput.IsEnabled = false;
        VehicleDlcProgressBar.Value = 0;
        VehicleDlcProgressBar.IsIndeterminate = false;
        TxtVehicleConverterStatus.Text = "Membangun RPF7 dan menerapkan opsi instalasi...";
        try
        {
            VehicleDlcOperationResult result = await Task.Run(() =>
                _openIv.BuildVehicleAddonDlc(
                    currentScan,
                    dlcName,
                    spawnNameOverride,
                    autoInstall,
                    autoRegister,
                    outputRoot,
                    options,
                    progress,
                    buildCancellation.Token,
                    installToGameRoot));

            TxtVehicleBuildResult.Text = result.Message;
            bool cancelled = !result.Ok && buildCancellation.IsCancellationRequested;
            TxtVehicleConverterStatus.Text = result.Ok
                ? "Konversi selesai."
                : cancelled ? "Konversi dibatalkan." : "Konversi gagal.";
            _lastVehicleDlcArchivePath = result.ArchivePath;
            BtnVehicleOpenOutput.IsEnabled = result.Ok && File.Exists(result.ArchivePath);
            AppendVehicleDlcLog(result.Ok
                ? $"[INFO] {result.Message}"
                : cancelled ? $"[WARN] {result.Message}" : $"[ERR] {result.Message}");
            if (result.Ok && autoInstall)
                RefreshVehicleDlcHistory();
            if (result.Ok)
                await UpdateVehicleDlcConflictStatusAsync();
        }
        catch (Exception ex)
        {
            TxtVehicleConverterStatus.Text = $"Konversi gagal: {ex.Message}";
            TxtVehicleBuildResult.Text = ex.Message;
            AppendVehicleDlcLog($"[ERR] Konversi gagal: {ex}");
            MessageBox.Show(ex.Message, "FiveM to SP Converter", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isVehicleDlcBuildRunning = false;
            if (ReferenceEquals(_vehicleDlcBuildCts, buildCancellation))
                _vehicleDlcBuildCts = null;
            buildCancellation.Dispose();
            SetVehicleDlcControlsBusy(false);
            VehicleDlcProgressBar.IsIndeterminate = false;
            if (_closeAfterVehicleDlcBuild)
            {
                _closeAfterVehicleDlcBuild = false;
                Close();
            }
        }
    }

    private void BtnVehicleCancel_Click(object sender, RoutedEventArgs e)
    {
        _vehicleDlcBuildCts?.Cancel();
        TxtVehicleConverterStatus.Text = "Membatalkan konversi setelah transaksi aman...";
    }

    private void SetVehicleDlcControlsBusy(bool isBusy)
    {
        BtnVehicleAddFolder.IsEnabled = !isBusy;
        BtnVehicleAddArchives.IsEnabled = !isBusy;
        BtnVehicleClearSources.IsEnabled = !isBusy;
        VehicleDlcDropZone.IsEnabled = !isBusy;
        VehicleDlcSourcesList.IsEnabled = !isBusy;
        VehicleDlcPreviewList.IsEnabled = !isBusy;
        TxtVehicleConverterDlcName.IsEnabled = !isBusy;
        TxtVehicleConverterSpawnName.IsEnabled = !isBusy;
        TglVehicleAutoInstall.IsEnabled = !isBusy;
        TglVehicleAutoRegister.IsEnabled = !isBusy && TglVehicleAutoInstall.IsChecked == true;
        TglVehicleNormalizeXml.IsEnabled = !isBusy;
        TglVehicleIncludeAudio.IsEnabled = !isBusy;
        TglVehicleSpawnNames.IsEnabled = !isBusy;
        VehicleDlcHistoryList.IsEnabled = !isBusy;
        BtnVehicleCancel.IsEnabled = isBusy;
        BtnVehicleBuild.IsEnabled = !isBusy &&
            _vehicleDlcScan is not null &&
            !string.IsNullOrWhiteSpace(TxtVehicleConverterDlcName.Text);
    }

    private void BtnVehicleOpenOutput_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastVehicleDlcArchivePath) ||
            !File.Exists(_lastVehicleDlcArchivePath))
            return;

        try
        {
            string directory = Path.GetDirectoryName(_lastVehicleDlcArchivePath)
                ?? throw new InvalidOperationException("Folder output DLC tidak ditemukan.");
            Process.Start(new ProcessStartInfo { FileName = directory, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Folder output tidak dapat dibuka.\n{ex.Message}",
                "FiveM to SP Converter", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void BtnVehicleRollback_Click(object sender, RoutedEventArgs e)
    {
        if (_isVehicleDlcBuildRunning)
            return;
        if ((sender as FrameworkElement)?.Tag is not string recordId)
            return;
        if (MessageBox.Show("Rollback instalasi DLC terbaru dan pulihkan arsip/registrasi sebelumnya?",
            "Rollback Vehicle DLC", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            var result = await Task.Run(() => _openIv.RollbackVehicleDlc(recordId));
            TxtVehicleConverterStatus.Text = result.Message;
            AppendVehicleDlcLog(result.Ok ? $"[INFO] {result.Message}" : $"[ERR] {result.Message}");
            RefreshVehicleDlcHistory();
            await UpdateVehicleDlcConflictStatusAsync();
            if (!result.Ok)
                MessageBox.Show(result.Message, "Rollback Vehicle DLC", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception ex)
        {
            TxtVehicleConverterStatus.Text = $"Rollback gagal: {ex.Message}";
            AppendVehicleDlcLog($"[ERR] Rollback gagal: {ex}");
            MessageBox.Show(ex.Message, "Rollback Vehicle DLC", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RefreshVehicleDlcHistory()
    {
        try
        {
            VehicleDlcHistoryList.ItemsSource = _openIv.GetVehicleDlcHistory();
        }
        catch (Exception ex)
        {
            TxtVehicleConverterStatus.Text = $"Riwayat rollback tidak dapat dibaca: {ex.Message}";
            AppendVehicleDlcLog($"[ERR] Riwayat rollback tidak dapat dibaca: {ex.Message}");
        }
    }

    private void ReportVehicleDlcProgress(VehicleDlcProgress progress)
    {
        TxtVehicleConverterStatus.Text = progress.Message;
        if (progress.Total > 0)
        {
            VehicleDlcProgressBar.IsIndeterminate = false;
            VehicleDlcProgressBar.Value = Math.Clamp(progress.Completed * 100.0 / progress.Total, 0, 100);
        }
        else
        {
            VehicleDlcProgressBar.IsIndeterminate = true;
        }

        if (!progress.Message.StartsWith("Memeriksa urutan DLC ", StringComparison.Ordinal))
            AppendVehicleDlcLog($"[{progress.Phase.ToUpperInvariant()}] {progress.Message}");
    }

    private void AppendVehicleDlcLog(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        _vehicleDlcLogLines.Enqueue(line);
        while (_vehicleDlcLogLines.Count > 300)
            _vehicleDlcLogLines.Dequeue();
        TxtVehicleConverterLog.Text = string.Join(Environment.NewLine, _vehicleDlcLogLines);
        TxtVehicleConverterLog.CaretIndex = TxtVehicleConverterLog.Text.Length;
        TxtVehicleConverterLog.ScrollToEnd();
    }

    private static string SanitizeVehicleDlcName(string value)
    {
        var builder = new StringBuilder();
        bool previousUnderscore = false;
        foreach (char character in value.Trim().ToLowerInvariant())
        {
            if ((character >= 'a' && character <= 'z') || (character >= '0' && character <= '9'))
            {
                builder.Append(character);
                previousUnderscore = false;
            }
            else if (!previousUnderscore && builder.Length > 0)
            {
                builder.Append('_');
                previousUnderscore = true;
            }
            if (builder.Length >= 48)
                break;
        }
        return builder.ToString().Trim('_');
    }

    private async Task PreviewOivAsync(string path)
    {
        try
        {
            var preview = await Task.Run(() => _openIv.ParseOivPreview(path));
            _pendingOiv = preview;
            TxtOivMeta.Text = $"{preview.Name} v{preview.Version}\nAuthor: {preview.Author}\nTarget: {preview.TargetGame}\n\n{preview.Description}";
            TxtOivPreviewOps.Text = string.Join(Environment.NewLine, preview.Operations);
            BtnInstallOiv.IsEnabled = preview.IsValidForGtaV;
            TxtOpenIvStatus.Text = preview.IsValidForGtaV
                ? $"Preview siap: {preview.Name}"
                : $"Target paket tidak sesuai: {preview.TargetGame}";
        }
        catch (Exception ex)
        {
            _pendingOiv = null;
            BtnInstallOiv.IsEnabled = false;
            TxtOivMeta.Text = "Paket .oiv tidak valid atau tidak dapat dibaca.";
            TxtOivPreviewOps.Clear();
            MessageBox.Show(ex.Message, "Preview OIV", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OpenIvDropZone_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0)
            return;

        e.Handled = true;
        if (paths.Length == 1 &&
            File.Exists(paths[0]) &&
            Path.GetExtension(paths[0]).Equals(".oiv", StringComparison.OrdinalIgnoreCase))
        {
            await PreviewOivAsync(paths[0]);
            return;
        }

        if (paths.Any(path => Path.GetExtension(path).Equals(".oiv", StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show("Pilih satu paket .oiv untuk preview, atau drop beberapa DLC/arsip tanpa .oiv.", "OpenIV Engine",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string[] unsupported = paths.Where(path => !IsAddonInput(path)).ToArray();
        if (unsupported.Length > 0)
        {
            MessageBox.Show(
                $"Format sumber tidak didukung:{Environment.NewLine}{string.Join(Environment.NewLine, unsupported)}",
                "OpenIV Engine", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await InstallAddonSourcesAsync(paths);
    }

    private static bool IsAddonInput(string path) =>
        Directory.Exists(path) ||
        (File.Exists(path) &&
         (Path.GetExtension(path).Equals(".rpf", StringComparison.OrdinalIgnoreCase) ||
          Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
          Path.GetExtension(path).Equals(".rar", StringComparison.OrdinalIgnoreCase) ||
          Path.GetExtension(path).Equals(".7z", StringComparison.OrdinalIgnoreCase) ||
          Path.GetExtension(path).Equals(".tar", StringComparison.OrdinalIgnoreCase) ||
          Path.GetExtension(path).Equals(".gz", StringComparison.OrdinalIgnoreCase) ||
          Path.GetExtension(path).Equals(".bz2", StringComparison.OrdinalIgnoreCase)));

    private async Task InstallAddonSourcesAsync(IEnumerable<string> paths)
    {
        string[] sources = paths
            .Where(IsAddonInput)
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (sources.Length == 0) return;

        var confirm = MessageBox.Show(
            $"Pasang {sources.Length} sumber add-on berikut ke folder mods? Arsip ZIP/RAR/7z yang berisi satu dlc.rpf akan diekstrak otomatis dan didaftarkan ke dlclist.xml.{Environment.NewLine}{Environment.NewLine}{string.Join(Environment.NewLine, sources)}",
            "Konfirmasi Install Add-On DLC", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        TxtOpenIvStatus.Text = $"Memasang {sources.Length} add-on...";
        try
        {
            var results = await Task.Run(() =>
                sources.Select(source => (Source: source, Result: _openIv.InstallAddonDlc(source))).ToArray());
            string summary = string.Join(
                Environment.NewLine + Environment.NewLine,
                results.Select(item =>
                    $"[{(item.Result.Ok ? "OK" : "GAGAL")}] {Path.GetFileName(item.Source)}{Environment.NewLine}{item.Result.Msg}"));
            bool allSucceeded = results.All(item => item.Result.Ok);
            TxtOpenIvStatus.Text = allSucceeded
                ? $"{results.Length} add-on berhasil dipasang."
                : "Sebagian add-on gagal dipasang; periksa laporan.";
            MessageBox.Show(summary, "Install Add-On DLC", MessageBoxButton.OK,
                allSucceeded ? MessageBoxImage.Information : MessageBoxImage.Warning);
            if (results.Any(item => item.Result.Ok))
                await RunScanAsync();
        }
        catch (Exception ex)
        {
            TxtOpenIvStatus.Text = $"Install add-on gagal: {ex.Message}";
            MessageBox.Show(ex.Message, "Install Add-On DLC", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void BtnPickOiv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Pilih paket OpenIV", Filter = "OpenIV packages (*.oiv)|*.oiv", CheckFileExists = true };
        if (dlg.ShowDialog() == true) await PreviewOivAsync(dlg.FileName);
    }

    private async void BtnInstallOiv_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingOiv == null || !_pendingOiv.IsValidForGtaV) return;

        var confirm = MessageBox.Show(
            $"Install paket '{_pendingOiv.Name} v{_pendingOiv.Version}'?\nFile yang ada akan di-backup untuk rollback.",
            "Konfirmasi Install OIV",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        BtnInstallOiv.IsEnabled = false;
        try
        {
            var result = await Task.Run(() => _openIv.InstallOivPackage(_pendingOiv));
            MessageBox.Show(result.Msg, "Install OIV", MessageBoxButton.OK, result.Ok ? MessageBoxImage.Information : MessageBoxImage.Error);
            if (result.Ok)
            {
                _pendingOiv = null;
                TxtOivMeta.Text = "Paket berhasil dipasang.";
                TxtOivPreviewOps.Clear();
                RefreshOivHistory();
                await RunScanAsync();
            }
        }
        finally
        {
            BtnInstallOiv.IsEnabled = _pendingOiv?.IsValidForGtaV == true;
        }
    }

    private async void BtnPickAddonArchive_Click(object sender, RoutedEventArgs e)
    {
        var fileDlg = new OpenFileDialog
        {
            Title = "Pilih dlc.rpf atau arsip add-on",
            Filter = "DLC packages (*.rpf;*.zip;*.rar;*.7z;*.tar;*.gz;*.bz2)|*.rpf;*.zip;*.rar;*.7z;*.tar;*.gz;*.bz2|All files (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true
        };
        if (fileDlg.ShowDialog() == true)
            await InstallAddonSourcesAsync(fileDlg.FileNames);
    }

    private async void BtnPickAddonFolder_Click(object sender, RoutedEventArgs e)
    {
        var folderDlg = new OpenFolderDialog { Title = "Pilih folder add-on yang berisi dlc.rpf" };
        if (folderDlg.ShowDialog() == true)
        {
            await InstallAddonSourcesAsync(new[] { folderDlg.FolderName });
        }
    }

    private async void BtnUninstallOiv_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: OivInstallRecord record }) return;

        var confirm = MessageBox.Show(
            $"Rollback paket '{record.PackageName}' dan pulihkan file backup?",
            "Konfirmasi Rollback OIV",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        var result = await Task.Run(() => _openIv.UninstallOiv(record));
        MessageBox.Show(result.Msg, "Rollback OIV", MessageBoxButton.OK, result.Ok ? MessageBoxImage.Information : MessageBoxImage.Error);
        if (result.Ok)
        {
            RefreshOivHistory();
            await RunScanAsync();
        }
    }

    private async void BtnUnblock_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning || _lastScan == null || _lastScan.BlockedFiles.Count == 0) return;
        int n = await Task.Run(() => _engine.UnblockFiles(_lastScan.BlockedFiles));
        MessageBox.Show($"Berhasil membuka blokir {n} file mod.", "Unblock", MessageBoxButton.OK, MessageBoxImage.Information);
        await RunScanAsync();
    }

    private async void BtnDefender_Click(object sender, RoutedEventArgs e)
    {
        bool ok = await Task.Run(() => _engine.AddDefenderExclusion());
        MessageBox.Show(ok ? "Folder ditambahkan ke Defender Exclusion!" : "Gagal menambahkan Exclusion.", "Defender", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        await RunScanAsync();
    }

    private async void BtnInstallRuntimes_Click(object sender, RoutedEventArgs e)
    {
        string msg = await Task.Run(() => _engine.InstallRequiredRuntimes());
        MessageBox.Show(msg, "Runtime Installer", MessageBoxButton.OK, MessageBoxImage.Information);
        await RunScanAsync();
    }

    private async void BtnVanillaTotal_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning || _lastScan == null) return;
        if (IsTargetGameRunning())
        {
            MessageBox.Show("Tutup GTA V dan launcher sebelum mengubah status mod.", "Game sedang berjalan", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var (ok, msg) = await Task.Run(() => _engine.ToggleFullVanillaMode(!_lastScan.IsFullVanillaLocked));
        MessageBox.Show(msg, "Mode Vanilla Total", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        await RunScanAsync();
    }

    private async void ModToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning) { return; }
        if (IsTargetGameRunning())
        {
            MessageBox.Show("Tutup GTA V dan launcher sebelum mengubah status mod.", "Game sedang berjalan", MessageBoxButton.OK, MessageBoxImage.Warning);
            await RunScanAsync();
            return;
        }
        if (sender is ToggleButton tb && tb.Tag is ModEntry entry)
        {
            bool target = tb.IsChecked == true;
            var result = await Task.Run(() => _engine.ToggleModFile(entry, target));
            if (!result.Ok)
                MessageBox.Show(result.Message, "Mod & ASI Manager", MessageBoxButton.OK, MessageBoxImage.Warning);
            await RunScanAsync();
        }
    }

    private async void BtnCleanForCustomer_Click(object sender, RoutedEventArgs e)
    {
        if (IsTargetGameRunning()) { MessageBox.Show("Tutup game terlebih dahulu.", "Info"); return; }
        var confirm = MessageBox.Show(
            "Bersihkan log dev (ScriptHookV.log, SHVDN.log, asiloader.log, APEX-V_Logs, *.mdmp) agar folder siap dicopy ke pembeli?",
            "Clean & Prep For Customer",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;
        string summary = await Task.Run(() => _engine.CleanForCustomer());
        MessageBox.Show(summary, "Clean & Prep Selesai", MessageBoxButton.OK, MessageBoxImage.Information);
        await RunScanAsync();
    }

    private async void BtnExportReport_Click(object sender, RoutedEventArgs e)
    {
        if (_lastScan == null) return;
        var (ok, msg) = await Task.Run(() => _engine.ExportHandoverReport(_lastScan));
        MessageBox.Show(msg, "Export Laporan", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private async void BtnVerifyCore_Click(object sender, RoutedEventArgs e)
    {
        await VerifyCoreFilesAsync();
    }

    private async Task VerifyCoreFilesAsync()
    {
        BtnVerifyCore.IsEnabled = false;
        try
        {
            TxtIntegrityOutput.Text = LocalizationService.TranslateText("Memeriksa kelengkapan file inti GTA V...");
            TxtIntegrityOutput.Text = await Task.Run(() => _engine.VerifyCoreFiles());
            _integrityReportHasRun = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TxtIntegrityOutput.Text = LocalizationService.TranslateText("Pemeriksaan file inti gagal:") + Environment.NewLine + ex.Message;
            MessageBox.Show($"Pemeriksaan file inti gagal:\n{ex.Message}", "Pemeriksaan File Inti", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            BtnVerifyCore.IsEnabled = true;
        }
    }

    private void BtnForceDate2017_Click(object sender, RoutedEventArgs e)
    {
        _engine.ForceSetDate2017Now();
        MessageBox.Show($"Tanggal sistem diatur ke: {DateTime.Now:dd/MM/yyyy HH:mm:ss}", "Time Machine", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnForceRestoreDate_Click(object sender, RoutedEventArgs e)
    {
        _engine.ForceResyncDateNow();
        MessageBox.Show($"Layanan waktu dinyalakan & resync dijalankan.\nTanggal kini: {DateTime.Now:dd/MM/yyyy HH:mm:ss}", "Time Machine", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnForceRestoreAll_Click(object sender, RoutedEventArgs e)
    {
        _engine.RequestStopAndCleanup();
        MessageBox.Show("Power Plan & Service Windows dipulihkan.", "System Recovery", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnPanicKill_Click(object sender, RoutedEventArgs e) => _engine.PanicKillGame();

    private void BtnOpenGameFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", _engine.BaseDir) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            MessageBox.Show(ex.Message, "Buka Folder Game", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnOpenLogs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_engine.LogDir);
            Process.Start(new ProcessStartInfo("explorer.exe", _engine.LogDir) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            MessageBox.Show(ex.Message, "Buka Folder Log", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnCopyLogs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, _logs.Select(l => l.Text)));
            MessageBox.Show("Laporan berhasil disalin ke Clipboard.", "Disalin", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            MessageBox.Show(ex.Message, "Salin Laporan", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void BtnLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning || _lastScan == null) return;

        var opts = new LaunchOptions
        {
            LaunchTargetIndex = CmbLaunchTarget.SelectedIndex,
            CoreSimIndex = CmbCoreSim.SelectedIndex,
            PriorityIndex = CmbPriority.SelectedIndex,
            BoostPowerAndCpu = TglBoostPower.IsChecked == true,
            PauseDiskServices = TglPauseDisk.IsChecked == true,
            SetDate2017 = TglSetDate2017.IsChecked == true,
            RestoreDateAfterExit = TglRestoreDate.IsChecked == true,
            AutoKillExisting = TglAutoKill.IsChecked == true
        };

        var existing = Process.GetProcessesByName("GTA5")
            .Concat(Process.GetProcessesByName("GTAVLauncher"))
            .Concat(Process.GetProcessesByName("PlayGTAV")).ToArray();

        if (existing.Length > 0)
        {
            if (!opts.AutoKillExisting)
            {
                var res = MessageBox.Show("Proses GTA5/Launcher masih berjalan. Tutup paksa dulu?", "Proses Aktif", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (res != MessageBoxResult.Yes) return;
            }
            foreach (var p in existing) { try { p.Kill(true); } catch { } }
            await Task.Delay(1500);
        }

        BannerCrash.Visibility = Visibility.Collapsed;
        _isRunning = true;
        BtnLaunch.IsEnabled = false;
        BtnRescan.IsEnabled = false;
        BtnQuickFolder.IsEnabled = false;
        BtnLaunch.Content = "TESTING BERJALAN...";

        try
        {
            var outcome = await Task.Run(() => _engine.LaunchAndWatch(_lastScan, opts));
            if (outcome.IsCrash)
            {
                TxtCrashSummary.Text = outcome.Summary;
                BannerCrash.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            AddLog($"Launch gagal: {ex.Message}", "ERR", Color.FromRgb(248, 113, 113));
            MessageBox.Show(ex.Message, "Launch & Debug", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isRunning = false;
            BtnLaunch.Content = "LAUNCH & DEBUG";
            BtnLaunch.IsEnabled = true;
            BtnRescan.IsEnabled = true;
            BtnQuickFolder.IsEnabled = true;
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;

        DependencyObject? source = e.OriginalSource as DependencyObject;
        while (source != null && !ReferenceEquals(source, this))
        {
            if (source is Control) return;
            source = VisualTreeHelper.GetParent(source);
        }

        DragMove();
    }

    private void BtnMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_isVehicleDlcBuildRunning)
        {
            if (!_closeAfterVehicleDlcBuild)
            {
                var result = MessageBox.Show(
                    "Konversi DLC sedang berjalan. Batalkan dengan aman, tunggu proses selesai, lalu tutup aplikasi?",
                    "Konversi DLC Berjalan",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (result != MessageBoxResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }

                _closeAfterVehicleDlcBuild = true;
                _vehicleDlcBuildCts?.Cancel();
                TxtVehicleConverterStatus.Text = "Menunggu konversi membatalkan operasi dan membersihkan arsip sementara...";
            }
            e.Cancel = true;
            return;
        }

        if (_isRunning)
        {
            var res = MessageBox.Show("Watchdog masih aktif! Yakin menutup Developer Edition?", "Konfirmasi", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (res != MessageBoxResult.Yes) { e.Cancel = true; return; }
        }
        _engine.RequestStopAndCleanup();
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
