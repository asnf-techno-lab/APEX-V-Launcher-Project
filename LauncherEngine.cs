using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Management;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace ApexVLauncher;

public enum GraphicsPreset
{
    Potato720p,
    StandardLaptop,
    High1080p
}

public class AdvancedGraphicsSettings
{
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
    public int DxVersion { get; set; } = 2;
    public int Windowed { get; set; } = 0;
    public int Texture { get; set; } = 0;
    public int Shader { get; set; } = 0;
    public int Shadow { get; set; } = 0;
    public int Reflection { get; set; } = 0;
    public int Grass { get; set; } = 0;
    public int PostFx { get; set; } = 0;
    public int Anisotropic { get; set; } = 0;
    public int Msaa { get; set; } = 0;
    public int VSync { get; set; } = 0;
    public bool Fxaa { get; set; } = false;
    public int DensityPct { get; set; } = 50;
}

public class HardwareSnapshot
{
    public string CpuName { get; set; } = "Unknown CPU";
    public int CpuCores { get; set; }
    public int CpuThreads { get; set; }
    public string GpuName { get; set; } = "Unknown GPU";
    public string GpuNote { get; set; } = "-";
    public bool HasDedicatedGpu { get; set; }
    public bool HasIntegratedGpu { get; set; }
    public long TotalRamMB { get; set; }
    public long FreeRamMB { get; set; }
    public string TopRamApps { get; set; } = "";
    public string DriveLetter { get; set; } = "C";
    public string DiskName { get; set; } = "Local Disk";
    public string StorageType { get; set; } = "Unknown";
    public string StorageDetail { get; set; } = "Storage Standar";
    public string FileSystem { get; set; } = "NTFS";
    public double FreeDiskGB { get; set; }
    public double TotalDiskGB { get; set; }
    public double FreeDiskPct { get; set; }
    public int DiskTempC { get; set; }
    public long DiskReadErrors { get; set; }
    public bool IsNtfs => FileSystem.Equals("NTFS", StringComparison.OrdinalIgnoreCase);
}

public class ModEntry
{
    public string Name { get; set; } = "";
    public string Category { get; set; } = "MOD";
    public string Detail { get; set; } = "";
    public string FilePath { get; set; } = "";
    public bool IsEnabled { get; set; } = true;
    public bool CanToggle { get; set; }
    public string StatusText { get; set; } = "AKTIF";
    public Color StatusColor { get; set; } = Color.FromRgb(52, 211, 153);
    public Brush StatusBrush => new SolidColorBrush(StatusColor);
    public Visibility ToggleVisibility => CanToggle ? Visibility.Visible : Visibility.Collapsed;
}

public class LaunchOptions
{
    public int LaunchTargetIndex { get; set; } = 0;
    public int CoreSimIndex { get; set; } = 0;
    public int PriorityIndex { get; set; } = 0;
    public bool BoostPowerAndCpu { get; set; } = true;
    public bool PauseDiskServices { get; set; } = true;
    public bool SetDate2017 { get; set; } = false;
    public bool RestoreDateAfterExit { get; set; } = true;
    public bool AutoKillExisting { get; set; } = true;
}

public class SessionOutcome
{
    public bool IsCrash { get; set; }
    public string Summary { get; set; } = "";
}

public class ScanResult
{
    public bool CanLaunchAnyExe { get; set; }
    public bool IsEnhancedDetected { get; set; }
    public bool IsBuild1180 { get; set; }
    public string? GameExePath { get; set; }
    public string GameVersionText { get; set; } = "GTA5.exe tidak ditemukan";
    public string GameConfigSummary { get; set; } = "Config belum dibuat";
    public bool IsVanillaGame { get; set; }
    public bool IsFullVanillaLocked { get; set; }
    public bool HasActiveLoaderOrModsDir { get; set; }
    public string LimitWarningText { get; set; } = "";
    public int Issues { get; set; }
    public HardwareSnapshot Hardware { get; set; } = new();
    public List<string> BlockedFiles { get; } = new();
    public List<ModEntry> ModEntries { get; } = new();
    public bool IsDefenderExcluded { get; set; }

    public string RuntimeStatus { get; set; } = "OK";
    public Color RuntimeColor { get; set; } = Color.FromRgb(52, 211, 153);
    public string ShvStatus { get; set; } = "Vanilla";
    public Color ShvColor { get; set; } = Color.FromRgb(148, 163, 184);
    public string ShvdnStatus { get; set; } = "Tidak ada";
    public Color ShvdnColor { get; set; } = Color.FromRgb(148, 163, 184);
    public string LimitPatchStatus { get; set; } = "Standar";
    public Color LimitPatchColor { get; set; } = Color.FromRgb(148, 163, 184);
    public string ModsScriptsStatus { get; set; } = "Bersih";
    public Color ModsScriptsColor { get; set; } = Color.FromRgb(148, 163, 184);
    public string DefenderStatus { get; set; } = "Cek...";
    public Color DefenderColor { get; set; } = Color.FromRgb(148, 163, 184);
}

public class LauncherEngine
{
    public string BaseDir { get; }
    public string LogDir { get; }

    public event Action<string, string, Color>? OnLog;
    public event Action<HardwareSnapshot>? OnHardwareUpdated;
    public event Action<string, Color, string, string, string, string, string, int>? OnWatchdogUpdated;
    public event Action<int>? OnProgressUpdated;

    private StreamWriter? _logWriter;
    private string? _origPowerGuid;
    private string? _tempPowerGuid;
    private readonly List<string> _pausedServices = new();
    private volatile bool _stopRequested;

    private bool _shouldRestoreDate;
    private DateTime _realClockAnchor;
    private Stopwatch? _clockStopwatch;
    private const int LiveLogTailMaxBytes = 1_048_576;
    private static readonly Regex LiveLogErrorPattern = new(
        @"ERROR|FATAL|WARN|CRITICAL|Exception|Unable",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private const string PinRegPath = @"SOFTWARE\ASNFTechnoLab\ApexVDev";
    public string? SettingsReadWarning { get; private set; }
    public string? CommandLineReadWarning { get; private set; }

    public LauncherEngine(string baseDir)
    {
        BaseDir = Path.GetFullPath(baseDir).TrimEnd('\\');
        if (BaseDir.Length == 2 && BaseDir[1] == ':') BaseDir += "\\";
        LogDir = Path.Combine(BaseDir, "APEX-V_Logs");
        InitLogger();
    }

    private void InitLogger()
    {
        try
        {
            Directory.CreateDirectory(LogDir);
            var oldLogs = new DirectoryInfo(LogDir).GetFiles("APEX-V_Session_*.log")
                .OrderByDescending(f => f.LastWriteTime).Skip(29);
            foreach (var f in oldLogs) { try { f.Delete(); } catch { } }

            string logPath = Path.Combine(LogDir, $"APEX-V_Session_{DateTime.Now:yyyyMMdd_HHmmss}.log");
            _logWriter = new StreamWriter(logPath, true, new UTF8Encoding(false)) { AutoFlush = true };
            _logWriter.WriteLine($"[{DateTime.Now:HH:mm:ss}] [DEV] === APEX-V DEVELOPER EDITION STARTED ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ===");
            _logWriter.WriteLine($"[{DateTime.Now:HH:mm:ss}] [DEV] Folder Game: {BaseDir}");
        }
        catch { }
    }

    private void Log(string msg, string level, Color color)
    {
        try { _logWriter?.WriteLine($"[{DateTime.Now:HH:mm:ss}] [{level}] {msg}"); } catch { }
        OnLog?.Invoke(msg, level, color);
    }

    private static readonly Color ColGray   = Color.FromRgb(148, 163, 184);
    private static readonly Color ColGreen  = Color.FromRgb(52, 211, 153);
    private static readonly Color ColCyan   = Color.FromRgb(34, 211, 238);
    private static readonly Color ColYellow = Color.FromRgb(251, 191, 36);
    private static readonly Color ColRed    = Color.FromRgb(248, 113, 113);

    public string? GetDevPin()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(PinRegPath);
            return k?.GetValue("DevPin")?.ToString();
        }
        catch { return null; }
    }

    public void SetDevPin(string? pin)
    {
        try
        {
            if (string.IsNullOrEmpty(pin))
            {
                Registry.CurrentUser.DeleteSubKeyTree(PinRegPath, false);
            }
            else
            {
                using var k = Registry.CurrentUser.CreateSubKey(PinRegPath);
                k.SetValue("DevPin", pin);
            }
        }
        catch { }
    }

    public ScanResult ScanEnvironment()
    {
        var result = new ScanResult();
        var hw = DetectHardware();
        result.Hardware = hw;
        result.GameConfigSummary = ReadGtaSettingsSummary();
        OnHardwareUpdated?.Invoke(hw);
        OnProgressUpdated?.Invoke(1);

        Log("[1/4] Dev Scanner: Memindai versi GTA V Legacy, limit modding & komponen...", "DEV", ColYellow);
        Log($"      CPU       : {hw.CpuName} ({hw.CpuCores} Cores / {hw.CpuThreads} Threads)", "SYS", ColGray);
        Log($"      GPU       : {hw.GpuName} ({hw.GpuNote})", "SYS", ColGray);
        Log($"      RAM       : {hw.FreeRamMB:N0} MB bebas / {hw.TotalRamMB:N0} MB total", "SYS", ColGray);
        if (!string.IsNullOrEmpty(hw.TopRamApps))
            Log($"      Top RAM   : {hw.TopRamApps}", "SYS", ColGray);
        Log($"      Storage   : {hw.DriveLetter}: [{hw.DiskName} | {hw.StorageDetail} | {hw.FileSystem}] - Bebas {hw.FreeDiskGB:0.0}/{hw.TotalDiskGB:0.0} GB ({hw.FreeDiskPct:0.0}%)", "DISK", hw.StorageType == "SSD" ? ColGreen : ColCyan);
        if (hw.DiskTempC > 0)
            Log($"      Kesehatan : Suhu Disk {hw.DiskTempC}C | ReadErrors={hw.DiskReadErrors}", "DISK", hw.DiskReadErrors > 0 ? ColYellow : ColGray);

        CheckDefenderExclusion(result);

        int issues = 0;

        result.IsEnhancedDetected = File.Exists(Path.Combine(BaseDir, "GTA5_Enhanced.exe"));
        if (result.IsEnhancedDetected)
        {
            Log("      [!] Terdeteksi GTA5_Enhanced.exe! Edisi ini hanya untuk GTA V Legacy (2015 - terbaru).", "ERR", ColRed);
            issues++;
        }

        string? gameExe = Directory.GetFiles(BaseDir, "GTA5.exe", SearchOption.TopDirectoryOnly).FirstOrDefault();
        bool hasLauncher = File.Exists(Path.Combine(BaseDir, "GTAVLauncher.exe"));
        bool hasPlay = File.Exists(Path.Combine(BaseDir, "PlayGTAV.exe"));
        result.GameExePath = gameExe;
        result.CanLaunchAnyExe = gameExe != null || hasLauncher || hasPlay;

        string gameVer = "Tidak diketahui";
        string gameBuild = "";
        if (gameExe == null)
        {
            Log("      [!] GTA5.exe tidak ditemukan di folder ini!", "ERR", ColRed);
            issues++;
        }
        else
        {
            var fvi = FileVersionInfo.GetVersionInfo(gameExe);
            gameVer = fvi.FileVersion ?? "Unknown";
            var m = Regex.Match(gameVer, @"^\d+\.\d+\.(\d+)\.");
            if (m.Success) gameBuild = m.Groups[1].Value;
            result.IsBuild1180 = gameBuild == "1180";
            result.GameVersionText = $"GTA5.exe v{gameVer}" + (result.IsBuild1180 ? " (v1180)" : "");
            Log($"      Game      : {result.GameVersionText} | {result.GameConfigSummary}", "MOD", ColGray);
        }

        string sys32 = Environment.SystemDirectory;
        bool hasVc = File.Exists(Path.Combine(sys32, "vcruntime140.dll"));
        bool hasDx = File.Exists(Path.Combine(sys32, "d3dx9_43.dll"));
        if (!hasVc || !hasDx)
        {
            result.RuntimeStatus = !hasVc ? "VC++ Hilang!" : "DX9c Hilang";
            result.RuntimeColor = !hasVc ? ColRed : ColYellow;
            if (!hasVc) issues++;
        }
        else
        {
            result.RuntimeStatus = "VC++ & DX OK";
            result.RuntimeColor = ColGreen;
        }

        bool hasDisabledLoader = File.Exists(Path.Combine(BaseDir, "dinput8.dll.disabled")) ||
                                 File.Exists(Path.Combine(BaseDir, "dsound.dll.disabled")) ||
                                 File.Exists(Path.Combine(BaseDir, "xinput1_4.dll.disabled"));
        string modsDir = Path.Combine(BaseDir, "mods");
        string modsDisabledDir = Path.Combine(BaseDir, "mods_disabled");
        bool hasDisabledModsDir = Directory.Exists(modsDisabledDir);

        var asiFiles = Directory.GetFiles(BaseDir, "*.asi", SearchOption.TopDirectoryOnly);
        var asiDisabled = Directory.GetFiles(BaseDir, "*.asi.disabled", SearchOption.TopDirectoryOnly);

        string[] loaderCandidates = { "dinput8.dll", "xinput1_4.dll", "dsound.dll" };
        var loaders = loaderCandidates.Where(l => File.Exists(Path.Combine(BaseDir, l))).ToList();

        result.IsFullVanillaLocked = loaders.Count == 0 && (hasDisabledLoader || hasDisabledModsDir);
        result.HasActiveLoaderOrModsDir = loaders.Count > 0 || Directory.Exists(modsDir);

        if (asiFiles.Length > 0 && loaders.Count == 0 && !result.IsFullVanillaLocked)
        {
            Log("      [!] ASI Loader: dinput8.dll tidak ditemukan!", "ERR", ColRed);
            issues++;
        }
        foreach (string l in loaders)
        {
            result.ModEntries.Add(new ModEntry
            {
                Name = l, Category = "ASI LOADER", Detail = "Core ASI Loader DLL",
                FilePath = Path.Combine(BaseDir, l), IsEnabled = true, CanToggle = false,
                StatusText = "OK", StatusColor = ColGreen
            });
        }

        string shvPath = Path.Combine(BaseDir, "ScriptHookV.dll");
        bool hasSHV = File.Exists(shvPath);
        if (hasSHV)
        {
            var shvInfo = FileVersionInfo.GetVersionInfo(shvPath);
            string shvVer = !string.IsNullOrWhiteSpace(shvInfo.FileVersion) ? shvInfo.FileVersion : (shvInfo.ProductVersion ?? "");
            string shvAll = $"{shvInfo.FileVersion} {shvInfo.ProductVersion}";
            bool mismatch = !string.IsNullOrEmpty(gameBuild) && Regex.IsMatch(shvAll, @"\d") && !Regex.IsMatch(shvAll, $@"\b{Regex.Escape(gameBuild)}\b");
            result.ShvStatus = result.IsFullVanillaLocked ? "Off (Vanilla)" : (mismatch ? $"v{shvVer} (Cek!)" : $"v{shvVer} (OK)");
            result.ShvColor = result.IsFullVanillaLocked ? ColGray : (mismatch ? ColYellow : ColGreen);
            if (mismatch && !result.IsFullVanillaLocked) { Log($"      [!] ScriptHookV v{shvVer} mungkin tidak cocok dengan build {gameBuild}.", "WARN", ColYellow); issues++; }

            result.ModEntries.Add(new ModEntry
            {
                Name = "ScriptHookV.dll", Category = "CORE HOOK", Detail = $"Versi {shvVer}",
                FilePath = shvPath, IsEnabled = !result.IsFullVanillaLocked, CanToggle = false,
                StatusText = result.IsFullVanillaLocked ? "NONAKTIF" : (mismatch ? "CEK VERSI" : "COCOK"),
                StatusColor = result.ShvColor
            });
        }
        else if (asiFiles.Length > 0 && !result.IsFullVanillaLocked)
        {
            result.ShvStatus = "SHV Hilang!";
            result.ShvColor = ColRed;
            issues++;
        }

        bool hasOpenIvAsi = File.Exists(Path.Combine(BaseDir, "OpenIV.asi"));
        if (hasOpenIvAsi)
        {
            result.ModEntries.Add(new ModEntry
            {
                Name = "OpenIV.asi", Category = "MOD LOADER", Detail = "Wajib untuk memuat folder mods/",
                FilePath = Path.Combine(BaseDir, "OpenIV.asi"), IsEnabled = !result.IsFullVanillaLocked, CanToggle = true,
                StatusText = result.IsFullVanillaLocked ? "NONAKTIF" : "AKTIF",
                StatusColor = result.IsFullVanillaLocked ? ColGray : ColGreen
            });
        }

        string shvdnLoaderPath = Path.Combine(BaseDir, "ScriptHookVDotNet-Loader.asi");
        string shvdnLegacyPath = Path.Combine(BaseDir, "ScriptHookVDotNet.asi");
        bool hasLoaderAsi = File.Exists(shvdnLoaderPath);
        bool hasLegacyAsi = File.Exists(shvdnLegacyPath);
        bool shvdnAsi = hasLoaderAsi || hasLegacyAsi;

        if (shvdnAsi || File.Exists(Path.Combine(BaseDir, "ScriptHookVDotNet2.dll")) || File.Exists(Path.Combine(BaseDir, "ScriptHookVDotNet3.dll")))
        {
            result.ShvdnStatus = result.IsFullVanillaLocked ? "Off (Vanilla)" : (shvdnAsi ? "ASI OK" : "ASI Hilang!");
            result.ShvdnColor = result.IsFullVanillaLocked ? ColGray : (shvdnAsi ? ColGreen : ColRed);
            if (!shvdnAsi && !result.IsFullVanillaLocked) issues++;
        }

        foreach (string af in asiFiles.Concat(asiDisabled))
        {
            string fname = Path.GetFileName(af);
            if (fname.Equals("OpenIV.asi", StringComparison.OrdinalIgnoreCase)) continue;
            bool enabled = af.EndsWith(".asi", StringComparison.OrdinalIgnoreCase);
            bool blocked = enabled && IsZoneBlocked(af, hw.IsNtfs);
            if (blocked) { result.BlockedFiles.Add(af); issues++; }
            bool isCore = fname.StartsWith("ScriptHookVDotNet", StringComparison.OrdinalIgnoreCase);
            result.ModEntries.Add(new ModEntry
            {
                Name = fname, Category = isCore ? "SHVDN CORE" : "MOD ASI", Detail = FormatFileSize(af),
                FilePath = af, IsEnabled = enabled, CanToggle = !isCore,
                StatusText = blocked ? "TERBLOKIR" : (enabled ? "AKTIF" : "NONAKTIF"),
                StatusColor = blocked ? ColYellow : (enabled ? ColGreen : ColGray)
            });
        }

        bool hasHeap = asiFiles.Any(f => Regex.IsMatch(Path.GetFileName(f), "HeapAdjuster|HeapLimitAdjuster", RegexOptions.IgnoreCase));
        bool hasPackfile = asiFiles.Any(f => Regex.IsMatch(Path.GetFileName(f), "PackfileLimitAdjuster", RegexOptions.IgnoreCase));
        bool hasLooseGameconfig = Directory.Exists(modsDir) &&
            Directory.GetFiles(modsDir, "gameconfig.xml", SearchOption.AllDirectories).Length > 0;
        bool hasModsUpdateArchive = File.Exists(Path.Combine(modsDir, "update", "update.rpf"));
        bool hasGameconfig = hasLooseGameconfig || hasModsUpdateArchive;
        bool gameconfigNeedsValidation = hasModsUpdateArchive && !hasLooseGameconfig;

        int modsFileCount = 0;
        int rpfCount = 0;
        if (Directory.Exists(modsDir))
        {
            var allModFiles = Directory.GetFiles(modsDir, "*", SearchOption.AllDirectories);
            modsFileCount = allModFiles.Length;
            rpfCount = allModFiles.Count(f => f.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase));
            foreach (string rpf in allModFiles.Where(f => f.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase)).Take(25))
            {
                result.ModEntries.Add(new ModEntry
                {
                    Name = Path.GetRelativePath(BaseDir, rpf), Category = "RPF ARCHIVE", Detail = FormatFileSize(rpf),
                    FilePath = rpf, IsEnabled = true, CanToggle = false, StatusText = "AKTIF", StatusColor = ColCyan
                });
            }
        }

        if (rpfCount >= 3 || (Directory.Exists(Path.Combine(modsDir, "update", "x64", "dlcpacks")) && Directory.GetDirectories(Path.Combine(modsDir, "update", "x64", "dlcpacks")).Length >= 2))
        {
            var missingPatches = new List<string>();
            if (!hasHeap) missingPatches.Add("HeapAdjuster.asi");
            if (!hasPackfile) missingPatches.Add("PackfileLimitAdjuster.asi");
            if (!hasGameconfig) missingPatches.Add("gameconfig.xml (cek GameConfig Manager)");

            if (!result.IsFullVanillaLocked && (missingPatches.Count > 0 || gameconfigNeedsValidation))
            {
                result.LimitPatchStatus = missingPatches.Count > 0 ? $"Kurang {missingPatches.Count}" : "Cek Config";
                result.LimitPatchColor = ColYellow;
                string missingText = missingPatches.Count > 0
                    ? $"Disarankan pasang: {string.Join(", ", missingPatches)}."
                    : "";
                string gameConfigText = gameconfigNeedsValidation
                    ? " GameConfig mungkin berada di dalam mods\\update\\update.rpf; verifikasi isinya lewat GameConfig Manager."
                    : "";
                result.LimitWarningText = $"Folder mods/ berisi {rpfCount} file .rpf/add-on. {missingText}{gameConfigText}".Trim();
                Log($"      [!] Limit Mod : {result.LimitWarningText}", "WARN", ColYellow);
            }
            else
            {
                result.LimitPatchStatus = "Heap/Pack OK";
                result.LimitPatchColor = ColGreen;
            }
        }
        else
        {
            result.LimitPatchStatus = hasHeap || hasPackfile ? "Terpasang" : "Standar";
            result.LimitPatchColor = ColGreen;
        }

        string scriptsDir = Path.Combine(BaseDir, "scripts");
        int totalScr = 0;
        if (Directory.Exists(scriptsDir))
        {
            var scrDlls = Directory.GetFiles(scriptsDir, "*.dll", SearchOption.AllDirectories);
            var scrCs = Directory.GetFiles(scriptsDir, "*.cs", SearchOption.AllDirectories);
            var scrVb = Directory.GetFiles(scriptsDir, "*.vb", SearchOption.AllDirectories);
            var scrDis = Directory.GetFiles(scriptsDir, "*.disabled", SearchOption.AllDirectories);
            totalScr = scrDlls.Length + scrCs.Length + scrVb.Length;

            foreach (string s in scrDlls.Concat(scrCs).Concat(scrVb))
            {
                bool blocked = s.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && IsZoneBlocked(s, hw.IsNtfs);
                if (blocked) { result.BlockedFiles.Add(s); issues++; }
                result.ModEntries.Add(new ModEntry
                {
                    Name = "scripts\\" + Path.GetRelativePath(scriptsDir, s), Category = "SCRIPT", Detail = FormatFileSize(s),
                    FilePath = s, IsEnabled = true, CanToggle = true,
                    StatusText = blocked ? "TERBLOKIR" : "AKTIF",
                    StatusColor = blocked ? ColYellow : ColGreen
                });
            }
            foreach (string dis in scrDis)
            {
                result.ModEntries.Add(new ModEntry
                {
                    Name = "scripts\\" + Path.GetRelativePath(scriptsDir, dis), Category = "SCRIPT", Detail = FormatFileSize(dis),
                    FilePath = dis, IsEnabled = false, CanToggle = true, StatusText = "NONAKTIF", StatusColor = ColGray
                });
            }
        }

        result.ModsScriptsStatus = result.IsFullVanillaLocked ? "Off (Vanilla)" : $"{rpfCount} RPF | {totalScr} Scr";
        result.ModsScriptsColor = result.IsFullVanillaLocked ? ColGray : (modsFileCount > 0 || totalScr > 0 ? ColCyan : ColGray);

        bool hasGraphicsMod = File.Exists(Path.Combine(BaseDir, "d3d11.dll")) || File.Exists(Path.Combine(BaseDir, "enbseries.ini")) || File.Exists(Path.Combine(BaseDir, "ReShade.ini"));
        result.IsVanillaGame = result.IsFullVanillaLocked ||
                               (asiFiles.Length == 0 && loaders.Count == 0 && !hasSHV && !shvdnAsi && modsFileCount == 0 && totalScr == 0 && !hasGraphicsMod);
        result.Issues = issues;
        return result;
    }

    public (string Text, string Info) ReadLiveModLog(string fileName, bool errorsOnly)
    {
        try
        {
            string fullPath = fileName.Equals("launcher.log", StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(GetGtaConfigDir(), "launcher.log")
                : Path.Combine(BaseDir, fileName);

            if (!File.Exists(fullPath))
                return ($"[File '{fileName}' belum ada di folder target]", "Belum tersedia");

            var fi = new FileInfo(fullPath);
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long fileLength = fs.Length;
            long startOffset = Math.Max(0, fileLength - LiveLogTailMaxBytes);
            if (startOffset > 0) fs.Seek(startOffset, SeekOrigin.Begin);

            var tail = new Queue<string>(150);
            using (var reader = new StreamReader(fs, Encoding.UTF8, true, 4096, leaveOpen: true))
            {
                if (startOffset > 0) reader.ReadLine();
                while (reader.ReadLine() is { } line)
                {
                    if (errorsOnly && !LiveLogErrorPattern.IsMatch(line)) continue;
                    if (tail.Count == 150) tail.Dequeue();
                    tail.Enqueue(line);
                }
            }

            string text = tail.Count == 0 ? "[Tidak ada baris log yang cocok di bagian yang dibaca]" : string.Join(Environment.NewLine, tail);
            string partial = startOffset > 0 ? " | Membaca 1 MB terakhir" : "";
            return (text, $"Update: {fi.LastWriteTime:HH:mm:ss} | {fileLength / 1024.0:0.1} KB{partial}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return ($"[Gagal membaca log: {ex.Message}]", "Error akses");
        }
    }

    public void OpenConfigInNotepad(string relPath)
    {
        try
        {
            string target = relPath == "__SETTINGS_XML__"
                ? Path.Combine(GetGtaConfigDir(), "settings.xml")
                : Path.Combine(BaseDir, relPath);
            if (!File.Exists(target))
            {
                MessageBox.Show($"File belum ada:\n{target}", "Info", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{target}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            MessageBox.Show($"Gagal membuka file config:\n{ex.Message}", "Buka Config", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string GetGtaConfigDir() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), @"Rockstar Games\GTA V");

    public bool HasSettingsBackup()
    {
        string dir = GetGtaConfigDir();
        return File.Exists(Path.Combine(dir, "settings.xml.original.bak")) ||
               (Directory.Exists(dir) && Directory.GetFiles(dir, "settings.xml.bak_*").Length > 0);
    }

    public AdvancedGraphicsSettings ReadAdvancedGraphics()
    {
        SettingsReadWarning = null;
        var g = new AdvancedGraphicsSettings();
        try
        {
            string xmlPath = Path.Combine(GetGtaConfigDir(), "settings.xml");
            if (!File.Exists(xmlPath)) return g;
            XDocument document = LoadSettingsDocument(xmlPath);
            XElement root = document.Root ?? throw new InvalidDataException("Root settings.xml tidak ditemukan.");
            if (!root.Name.LocalName.Equals("Settings", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Root settings.xml bukan <Settings>.");

            XElement? graphics = FindSettingsChild(root, "graphics");
            XElement? video = FindSettingsChild(root, "video");
            g.Width = ReadSettingsInt(video, "ScreenWidth", 1280);
            g.Height = ReadSettingsInt(video, "ScreenHeight", 720);
            g.DxVersion = ReadSettingsInt(graphics, "DX_Version", 2);
            g.Windowed = ReadSettingsInt(video, "Windowed", 0);
            g.Texture = ReadSettingsInt(graphics, "TextureQuality", 0);
            g.Shader = ReadSettingsInt(graphics, "ShaderQuality", 0);
            g.Shadow = ReadSettingsInt(graphics, "ShadowQuality", 0);
            g.Reflection = ReadSettingsInt(graphics, "ReflectionQuality", 0);
            g.Grass = ReadSettingsInt(graphics, "GrassQuality", 0);
            g.PostFx = ReadSettingsInt(graphics, "PostFX", 0);
            g.Anisotropic = ReadSettingsInt(graphics, "AnisotropicFiltering", 0);
            g.Msaa = ReadSettingsInt(graphics, "MSAA", 0);
            g.VSync = ReadSettingsInt(video, "VSync", 0);
            g.Fxaa = ReadSettingsBool(graphics, "FXAA_Enabled", false);
            double dens = ReadSettingsDouble(graphics, "CityDensity", 0.5);
            g.DensityPct = (int)Math.Round(dens * 100.0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or InvalidDataException)
        {
            SettingsReadWarning = ex.Message;
        }
        return g;
    }

    public (bool Ok, string Message) SaveAdvancedGraphics(AdvancedGraphicsSettings g, string? gpuName)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(g);
            string? validationError = ValidateAdvancedGraphics(g);
            if (validationError != null) return (false, validationError);

            string cfgDir = GetGtaConfigDir();
            Directory.CreateDirectory(cfgDir);
            string xmlPath = Path.Combine(cfgDir, "settings.xml");
            string gpuDesc = !string.IsNullOrWhiteSpace(gpuName) ? gpuName.Split('+')[0].Trim() : "Graphics Adapter";

            if (File.Exists(xmlPath))
            {
                XDocument document = LoadSettingsDocument(xmlPath);
                XElement root = document.Root ?? throw new InvalidDataException("Root settings.xml tidak ditemukan.");
                if (!root.Name.LocalName.Equals("Settings", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Root settings.xml bukan <Settings>.");

                string? currentGpuDescription = FindSettingsChild(root, "VideoCardDescription")?.Value;
                if (!string.IsNullOrWhiteSpace(currentGpuDescription))
                    gpuDesc = currentGpuDescription.Trim();

                ApplyGraphicsSettings(document, g, gpuDesc);
                CreateSettingsBackups(xmlPath, cfgDir);
                WriteSettingsDocumentAtomically(document, xmlPath);
                Log($"      [DEV-GFX] settings.xml diperbarui tanpa menghapus pengaturan lain ({g.Width}x{g.Height}, DX={g.DxVersion})", "OPT", ColGreen);
                return (true, $"settings.xml berhasil diperbarui ({g.Width}x{g.Height}); pengaturan lain dipertahankan.");
            }

            string pop = (g.DensityPct / 100.0).ToString("0.000000", CultureInfo.InvariantCulture);
            string fxaaStr = g.Fxaa ? "true" : "false";
            string safeGpu = System.Security.SecurityElement.Escape(gpuDesc) ?? "Graphics Adapter";

            string xml = $@"<?xml version=""1.0"" encoding=""UTF-8""?>
<Settings>
  <version value=""27"" />
  <configSource>SMC_AUTO</configSource>
  <graphics>
    <Tessellation value=""{(g.Shader >= 2 ? 2 : 0)}"" />
    <LodScale value=""{pop}"" />
    <PedLodBias value=""0.000000"" />
    <VehicleLodBias value=""0.000000"" />
    <ShadowQuality value=""{g.Shadow}"" />
    <ReflectionQuality value=""{g.Reflection}"" />
    <ReflectionMSAA value=""0"" />
    <SSAO value=""{(g.Shader >= 2 ? 2 : 0)}"" />
    <AnisotropicFiltering value=""{g.Anisotropic}"" />
    <MSAA value=""{g.Msaa}"" />
    <MSAAFragments value=""0"" />
    <MSAAQuality value=""0"" />
    <SamplingMode value=""0"" />
    <TextureQuality value=""{g.Texture}"" />
    <ParticleQuality value=""{g.Shader}"" />
    <WaterQuality value=""{g.Shader}"" />
    <GrassQuality value=""{g.Grass}"" />
    <ShaderQuality value=""{g.Shader}"" />
    <Shadow_SoftShadows value=""{Math.Min(g.Shadow, 2)}"" />
    <UltraShadows_Enabled value=""false"" />
    <Shadow_ParticleShadows value=""true"" />
    <Shadow_Distance value=""{(g.Shadow == 0 ? "0.500000" : "1.000000")}"" />
    <Shadow_LongShadows value=""false"" />
    <Shadow_SplitZStart value=""0.930000"" />
    <Shadow_SplitZEnd value=""0.890000"" />
    <Shadow_aircraftExpWeight value=""0.990000"" />
    <Shadow_DisableScreenSizeCheck value=""false"" />
    <Reflection_MipBlur value=""true"" />
    <FXAA_Enabled value=""{fxaaStr}"" />
    <TXAA_Enabled value=""false"" />
    <Lighting_FogVolumes value=""{(g.PostFx >= 1 ? "true" : "false")}"" />
    <Shader_SSA value=""false"" />
    <DX_Version value=""{g.DxVersion}"" />
    <CityDensity value=""{pop}"" />
    <PedVarietyMultiplier value=""{pop}"" />
    <VehicleVarietyMultiplier value=""{pop}"" />
    <PostFX value=""{g.PostFx}"" />
    <DoF value=""false"" />
    <HdStreamingInFlight value=""false"" />
    <MaxLodScale value=""0.000000"" />
    <MotionBlurStrength value=""0.000000"" />
  </graphics>
  <system>
    <numBytesPerReplayBlock value=""9000000"" />
    <numReplayBlocks value=""36"" />
    <maxSizeOfStreamingReplay value=""1024"" />
    <maxFileStoreSize value=""65536"" />
  </system>
  <audio><Audio3d value=""false"" /></audio>
  <video>
    <AdapterIndex value=""0"" />
    <OutputIndex value=""0"" />
    <ScreenWidth value=""{g.Width}"" />
    <ScreenHeight value=""{g.Height}"" />
    <RefreshRate value=""60"" />
    <Windowed value=""{g.Windowed}"" />
    <VSync value=""{g.VSync}"" />
    <Stereo value=""0"" />
    <Convergence value=""0.100000"" />
    <Separation value=""1.000000"" />
    <PauseOnFocusLoss value=""1"" />
    <AspectRatio value=""0"" />
  </video>
  <VideoCardDescription>{safeGpu}</VideoCardDescription>
</Settings>";
            File.WriteAllText(xmlPath, xml, new UTF8Encoding(false));
            Log($"      [DEV-GFX] settings.xml disimpan ({g.Width}x{g.Height}, DX={g.DxVersion}, Tex={g.Texture}, Shad={g.Shadow})", "OPT", ColGreen);
            return (true, $"settings.xml berhasil disimpan ({g.Width}x{g.Height})!");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    private static string? ValidateAdvancedGraphics(AdvancedGraphicsSettings settings)
    {
        if (settings.Width is < 640 or > 16384 || settings.Height is < 480 or > 8640)
            return "Resolusi harus berada dalam rentang 640x480 hingga 16384x8640.";
        if (settings.DxVersion is < 0 or > 2 || settings.Windowed is < 0 or > 2)
            return "Mode DirectX atau tampilan tidak valid.";
        if (settings.Texture is < 0 or > 2 || settings.Shader is < 0 or > 2 ||
            settings.Grass is < 0 or > 2 || settings.PostFx is < 0 or > 2)
            return "Nilai kualitas tekstur, shader, rumput, atau PostFX tidak valid.";
        if (settings.Shadow is < 0 or > 3 || settings.Reflection is < 0 or > 3)
            return "Nilai kualitas bayangan atau refleksi tidak valid.";
        if (settings.Anisotropic is not (0 or 2 or 4 or 8 or 16) ||
            settings.Msaa is not (0 or 2 or 4 or 8) ||
            settings.VSync is < 0 or > 1 ||
            settings.DensityPct is < 0 or > 100)
            return "Nilai anti-aliasing, VSync, atau kepadatan populasi tidak valid.";
        return null;
    }

    private static void ApplyGraphicsSettings(XDocument document, AdvancedGraphicsSettings settings, string gpuDescription)
    {
        XElement root = document.Root ?? throw new InvalidDataException("Root settings.xml tidak ditemukan.");
        XElement graphics = GetOrCreateSettingsChild(root, "graphics");
        XElement video = GetOrCreateSettingsChild(root, "video");
        string density = (settings.DensityPct / 100.0).ToString("0.000000", CultureInfo.InvariantCulture);

        SetSettingsValue(graphics, "Tessellation", settings.Shader >= 2 ? "2" : "0");
        SetSettingsValue(graphics, "LodScale", density);
        SetSettingsValue(graphics, "ShadowQuality", settings.Shadow);
        SetSettingsValue(graphics, "ReflectionQuality", settings.Reflection);
        SetSettingsValue(graphics, "SSAO", settings.Shader >= 2 ? "2" : "0");
        SetSettingsValue(graphics, "AnisotropicFiltering", settings.Anisotropic);
        SetSettingsValue(graphics, "MSAA", settings.Msaa);
        SetSettingsValue(graphics, "TextureQuality", settings.Texture);
        SetSettingsValue(graphics, "ParticleQuality", settings.Shader);
        SetSettingsValue(graphics, "WaterQuality", settings.Shader);
        SetSettingsValue(graphics, "GrassQuality", settings.Grass);
        SetSettingsValue(graphics, "ShaderQuality", settings.Shader);
        SetSettingsValue(graphics, "Shadow_SoftShadows", Math.Min(settings.Shadow, 2));
        SetSettingsValue(graphics, "Shadow_Distance", settings.Shadow == 0 ? "0.500000" : "1.000000");
        SetSettingsValue(graphics, "FXAA_Enabled", settings.Fxaa ? "true" : "false");
        SetSettingsValue(graphics, "DX_Version", settings.DxVersion);
        SetSettingsValue(graphics, "CityDensity", density);
        SetSettingsValue(graphics, "PedVarietyMultiplier", density);
        SetSettingsValue(graphics, "VehicleVarietyMultiplier", density);
        SetSettingsValue(graphics, "PostFX", settings.PostFx);
        SetSettingsValue(video, "ScreenWidth", settings.Width);
        SetSettingsValue(video, "ScreenHeight", settings.Height);
        SetSettingsValue(video, "Windowed", settings.Windowed);
        SetSettingsValue(video, "VSync", settings.VSync);

        XElement gpuNode = GetOrCreateSettingsChild(root, "VideoCardDescription");
        if (string.IsNullOrWhiteSpace(gpuNode.Value))
            gpuNode.Value = gpuDescription;

        if (document.Declaration != null)
            document.Declaration.Encoding = "utf-8";
    }

    private static void CreateSettingsBackups(string settingsPath, string configDirectory)
    {
        string originalBackup = Path.Combine(configDirectory, "settings.xml.original.bak");
        if (!File.Exists(originalBackup))
            File.Copy(settingsPath, originalBackup, false);

        string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
        string versionedBackup = Path.Combine(configDirectory, $"settings.xml.bak_{timestamp}_{Guid.NewGuid():N}");
        File.Copy(settingsPath, versionedBackup, false);
    }

    private static XDocument LoadSettingsDocument(string path)
    {
        using var stream = File.OpenRead(path);
        using XmlReader reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    private static void WriteSettingsDocumentAtomically(XDocument document, string path)
    {
        string directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("Folder settings.xml tidak ditemukan.");
        string temporaryPath = Path.Combine(directory, $"settings.xml.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (XmlWriter writer = XmlWriter.Create(stream, new XmlWriterSettings
                {
                    Encoding = new UTF8Encoding(false),
                    Indent = false,
                    OmitXmlDeclaration = document.Declaration == null,
                    CloseOutput = false
                }))
                {
                    document.Save(writer);
                }
                stream.Flush(true);
            }
            File.Move(temporaryPath, path, true);
        }
        catch
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            throw;
        }
    }

    private static XElement? FindSettingsChild(XElement? parent, string name) =>
        parent?.Elements().FirstOrDefault(element => element.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static XElement GetOrCreateSettingsChild(XElement parent, string name)
    {
        XElement? existing = FindSettingsChild(parent, name);
        if (existing != null) return existing;
        var created = new XElement(name);
        parent.Add(created);
        return created;
    }

    private static int ReadSettingsInt(XElement? parent, string name, int fallback) =>
        int.TryParse(FindSettingsChild(parent, name)?.Attribute("value")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : fallback;

    private static double ReadSettingsDouble(XElement? parent, string name, double fallback) =>
        double.TryParse(FindSettingsChild(parent, name)?.Attribute("value")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : fallback;

    private static bool ReadSettingsBool(XElement? parent, string name, bool fallback) =>
        bool.TryParse(FindSettingsChild(parent, name)?.Attribute("value")?.Value, out bool value)
            ? value
            : fallback;

    private static void SetSettingsValue(XElement parent, string name, int value) =>
        SetSettingsValue(parent, name, value.ToString(CultureInfo.InvariantCulture));

    private static void SetSettingsValue(XElement parent, string name, string value)
    {
        XElement node = GetOrCreateSettingsChild(parent, name);
        node.SetAttributeValue("value", value);
    }

    public (bool Ok, string Message) ApplyGraphicsPreset(GraphicsPreset preset, string? gpuName)
    {
        var g = preset switch
        {
            GraphicsPreset.Potato720p => new AdvancedGraphicsSettings { Width = 1280, Height = 720, DxVersion = 1, DensityPct = 0 },
            GraphicsPreset.StandardLaptop => new AdvancedGraphicsSettings { Width = 1366, Height = 768, DxVersion = 2, Texture = 1, Shader = 1, Shadow = 1, Reflection = 1, Anisotropic = 4, VSync = 1, Fxaa = true, DensityPct = 50 },
            _ => new AdvancedGraphicsSettings { Width = 1920, Height = 1080, DxVersion = 2, Texture = 2, Shader = 2, Shadow = 2, Reflection = 2, Grass = 1, PostFx = 2, Anisotropic = 16, VSync = 1, Fxaa = true, DensityPct = 100 }
        };
        return SaveAdvancedGraphics(g, gpuName);
    }

    public (bool Ok, string Message) RestoreSettingsBackup()
    {
        try
        {
            string cfgDir = GetGtaConfigDir();
            string xmlPath = Path.Combine(cfgDir, "settings.xml");
            string orig = Path.Combine(cfgDir, "settings.xml.original.bak");
            string? src = File.Exists(orig) ? orig : (Directory.Exists(cfgDir) ? new DirectoryInfo(cfgDir).GetFiles("settings.xml.bak_*").OrderByDescending(f => f.LastWriteTime).FirstOrDefault()?.FullName : null);
            if (string.IsNullOrEmpty(src)) return (false, "Backup tidak ditemukan.");
            File.Copy(src, xmlPath, true);
            return (true, $"settings.xml dipulihkan dari {Path.GetFileName(src)}.");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public List<string> ReadCommandLineFlags()
    {
        CommandLineReadWarning = null;
        try
        {
            string path = Path.Combine(BaseDir, "commandline.txt");
            if (!File.Exists(path)) return new List<string>();
            return File.ReadAllText(path).Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CommandLineReadWarning = ex.Message;
            return new List<string>();
        }
    }

    public (bool Ok, string Message) SaveCommandLineFlags(IEnumerable<string> flags)
    {
        try
        {
            string[] normalizedFlags = flags
                .Select(flag => flag.Trim())
                .Where(flag => flag.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (normalizedFlags.Any(flag => flag.Any(char.IsControl)))
                return (false, "Setiap parameter commandline harus berada pada satu baris.");
            if (normalizedFlags.Contains("-DX10", StringComparer.OrdinalIgnoreCase) &&
                normalizedFlags.Contains("-DX11", StringComparer.OrdinalIgnoreCase))
                return (false, "Pilih salah satu saja: -DX10 atau -DX11.");

            string path = Path.Combine(BaseDir, "commandline.txt");
            string? originalBackup = null;
            string? versionedBackup = null;
            if (File.Exists(path))
            {
                originalBackup = path + ".original.bak";
                if (!File.Exists(originalBackup)) File.Copy(path, originalBackup, false);
                versionedBackup = $"{path}.bak_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}";
                File.Copy(path, versionedBackup, false);
            }

            string temporaryPath = path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                {
                    foreach (string flag in normalizedFlags) writer.WriteLine(flag);
                    writer.Flush();
                    stream.Flush(true);
                }
                File.Move(temporaryPath, path, true);
            }
            catch
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
                throw;
            }

            Log($"      [CMDLINE] Disimpan ke commandline.txt: {string.Join(" ", normalizedFlags)}", "DEV", ColCyan);
            string backups = originalBackup == null
                ? ""
                : $"\nBackup: {originalBackup}\nVersi sebelumnya: {versionedBackup}";
            return (true, $"commandline.txt berhasil disimpan di:\n{path}{backups}");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public (bool Ok, string Message) DeleteCommandLine()
    {
        try
        {
            string path = Path.Combine(BaseDir, "commandline.txt");
            if (!File.Exists(path)) return (true, "commandline.txt memang belum ada.");
            string backup = $"{path}.deleted_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}.bak";
            File.Copy(path, backup, false);
            File.Delete(path);
            return (true, $"commandline.txt dihapus. Backup: {backup}");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public string CleanForCustomer()
    {
        var deleted = new List<string>();
        var failures = new List<string>();
        string[] junkFiles = { "ScriptHookV.log", "ScriptHookVDotNet.log", "asiloader.log", "OpenIV.log", "MenyooLog.txt" };
        foreach (string jf in junkFiles)
        {
            string p = Path.Combine(BaseDir, jf);
            if (File.Exists(p))
            {
                try { File.Delete(p); deleted.Add(jf); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failures.Add($"{jf}: {ex.Message}"); }
            }
        }
        try
        {
            foreach (string mdmp in Directory.GetFiles(BaseDir, "*.mdmp", SearchOption.TopDirectoryOnly))
            {
                try { File.Delete(mdmp); deleted.Add(Path.GetFileName(mdmp)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failures.Add($"{Path.GetFileName(mdmp)}: {ex.Message}"); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failures.Add($"*.mdmp: {ex.Message}");
        }

        try
        {
            _logWriter?.Dispose();
            _logWriter = null;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            failures.Add($"APEX-V_Logs: {ex.Message}");
        }

        if (Directory.Exists(LogDir))
        {
            try
            {
                foreach (string file in Directory.GetFiles(LogDir))
                {
                    try { File.Delete(file); deleted.Add(Path.GetFileName(file)); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failures.Add($"{Path.GetFileName(file)}: {ex.Message}"); }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failures.Add($"APEX-V_Logs: {ex.Message}"); }
        }
        InitLogger();
        var summary = new StringBuilder();
        summary.AppendLine(deleted.Count == 0
            ? "Tidak ada file log yang dihapus."
            : "Berhasil menghapus file berikut:\n• " + string.Join("\n• ", deleted));
        summary.AppendLine("commandline.txt dipertahankan karena berisi parameter launch.");
        if (failures.Count > 0)
            summary.AppendLine("Sebagian file gagal dihapus:\n• " + string.Join("\n• ", failures));
        return summary.ToString().TrimEnd();
    }

    public (bool Ok, string Message) ExportHandoverReport(ScanResult scan)
    {
        try
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string outPath = Path.Combine(desktop, $"APEX-V_Laporan_SerahTerima_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
            var sb = new StringBuilder();
            sb.AppendLine("==========================================================");
            sb.AppendLine("   APEX-V PRO - LAPORAN SERAH TERIMA & PENGECEKAN GTA V   ");
            sb.AppendLine("==========================================================");
            sb.AppendLine($"Tanggal Cek  : {DateTime.Now:dd/MM/yyyy HH:mm:ss}");
            sb.AppendLine($"Folder Game  : {BaseDir}");
            sb.AppendLine($"Versi Game   : {scan.GameVersionText}");
            sb.AppendLine($"Config Game  : {scan.GameConfigSummary}");
            sb.AppendLine($"Mode Game    : {(scan.IsVanillaGame ? "VANILLA GAME" : "MODDED GAME")}");
            sb.AppendLine();
            sb.AppendLine("--- SPESIFIKASI PERANGKAT ---");
            sb.AppendLine($"CPU          : {scan.Hardware.CpuName} ({scan.Hardware.CpuCores}C/{scan.Hardware.CpuThreads}T)");
            sb.AppendLine($"GPU          : {scan.Hardware.GpuName} ({scan.Hardware.GpuNote})");
            sb.AppendLine($"RAM          : {scan.Hardware.FreeRamMB:N0} MB bebas / {scan.Hardware.TotalRamMB:N0} MB total");
            sb.AppendLine($"Storage      : {scan.Hardware.DriveLetter}: [{scan.Hardware.DiskName} | {scan.Hardware.StorageDetail}] ({scan.Hardware.FreeDiskGB:0.0}/{scan.Hardware.TotalDiskGB:0.0} GB bebas)");
            if (scan.Hardware.DiskTempC > 0)
                sb.AppendLine($"Suhu Disk    : {scan.Hardware.DiskTempC}C | ReadErrors={scan.Hardware.DiskReadErrors}");
            sb.AppendLine();
            sb.AppendLine("--- STATUS KOMPONEN ---");
            sb.AppendLine($"Runtime      : {scan.RuntimeStatus}");
            sb.AppendLine($"ScriptHookV  : {scan.ShvStatus}");
            sb.AppendLine($"SHVDotNet    : {scan.ShvdnStatus}");
            sb.AppendLine($"Limit Patch  : {scan.LimitPatchStatus}");
            sb.AppendLine($"Defender     : {scan.DefenderStatus}");
            sb.AppendLine();
            sb.AppendLine("ASNF Techno Lab (M. Nabil Irza Prawira) | APEX-V PRO");
            File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
            return (true, $"Laporan serah terima disimpan ke Desktop:\n{outPath}");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public string VerifyCoreFiles()
    {
        var sb = new StringBuilder();
        string[] coreFiles = { "GTA5.exe", "common.rpf", "x64a.rpf", "x64b.rpf", "x64c.rpf", "x64d.rpf", "x64e.rpf", "x64f.rpf", "x64g.rpf", "x64h.rpf", "x64i.rpf", "x64j.rpf", "x64k.rpf", "x64l.rpf", "x64m.rpf", "x64n.rpf", "x64o.rpf", "x64p.rpf", "x64q.rpf", "x64r.rpf", "x64s.rpf", "x64t.rpf", "x64u.rpf", "x64v.rpf", "x64w.rpf" };
        int missing = 0;
        int suspicious = 0;
        long totalBytes = 0;
        bool english = LocalizationService.CurrentLanguage == AppLanguage.English;
        string presentLabel = english ? "PRESENT" : "ADA";
        string missingLabel = english ? "MISSING" : "HILANG";
        string suspiciousLabel = english ? "SUSPICIOUS SIZE" : "UKURAN MENCURIGAKAN";

        sb.AppendLine(english ? "GTA V LEGACY CORE FILE CHECK" : "PEMERIKSAAN FILE INTI GTA V LEGACY");
        sb.AppendLine(english ? "Checks file presence and basic size only; it does not verify file contents or official checksums." : "Hanya memeriksa keberadaan dan ukuran dasar; tidak memverifikasi isi file atau checksum resmi.");
        sb.AppendLine();

        foreach (string file in coreFiles)
        {
            string path = Path.Combine(BaseDir, file);
            if (!File.Exists(path))
            {
                sb.AppendLine($"[{missingLabel}] {file}");
                missing++;
                continue;
            }

            long length = new FileInfo(path).Length;
            totalBytes += length;
            if (length < 1024)
            {
                sb.AppendLine($"[{suspiciousLabel}] {file} - {FormatFileSize(length)}");
                suspicious++;
            }
            else
            {
                sb.AppendLine($"[{presentLabel}] {file} - {FormatFileSize(length)}");
            }
        }

        string updateRpf = Path.Combine(BaseDir, "update", "update.rpf");
        if (!File.Exists(updateRpf))
        {
            sb.AppendLine($"[{missingLabel}] update\\update.rpf");
            missing++;
        }
        else
        {
            long length = new FileInfo(updateRpf).Length;
            totalBytes += length;
            if (length == 0 || length < 1024)
            {
                sb.AppendLine($"[{suspiciousLabel}] update\\update.rpf - {FormatFileSize(length)}");
                suspicious++;
            }
            else
            {
                sb.AppendLine($"[{presentLabel}] update\\update.rpf - {FormatFileSize(length)}");
            }
        }

        string dlcDir = Path.Combine(BaseDir, "update", "x64", "dlcpacks");
        int dlcCount = Directory.Exists(dlcDir) ? Directory.GetDirectories(dlcDir).Length : 0;
        sb.AppendLine();
        sb.AppendLine(english
            ? $"Summary: {missing} missing, {suspicious} suspicious size, {FormatFileSize(totalBytes)} total core data."
            : $"Ringkasan: {missing} hilang, {suspicious} ukuran mencurigakan, total data inti {FormatFileSize(totalBytes)}.");
        sb.AppendLine(english
            ? $"DLC folders detected: {dlcCount} (folder count only; not validated)."
            : $"Folder DLC terdeteksi: {dlcCount} (hanya menghitung folder; tidak divalidasi).");
        sb.AppendLine(english
            ? "A suspicious size is a basic warning, not proof of corruption."
            : "Ukuran mencurigakan adalah peringatan dasar, bukan bukti file rusak.");

        return sb.ToString();
    }

    private static string FormatFileSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double size = bytes;
        int unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return $"{size:0.##} {units[unit]}";
    }

    public void PanicKillGame()
    {
        int killed = 0;
        foreach (string name in new[] { "GTA5", "GTAVLauncher", "PlayGTAV", "subprocess" })
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                try { p.Kill(true); killed++; } catch { }
            }
        }
        Log($"      [PANIC KILL] Mematikan paksa {killed} proses GTA V!", "DEV", ColRed);
    }

    public void ForceSetDate2017Now() => SetSystemDate2017();

    public void ForceResyncDateNow()
    {
        _shouldRestoreDate = false;
        try
        {
            using var w32 = new ServiceController("w32time");
            if (w32.Status != ServiceControllerStatus.Running)
            {
                w32.Start();
                w32.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(4));
            }
        }
        catch { }
        RunCmdQuiet("w32tm", "/resync /force");
    }

    public (bool Ok, string Message) ToggleFullVanillaMode(bool enableVanillaTotal)
    {
        string[] dllTargets = { "dinput8.dll", "dsound.dll", "xinput1_4.dll", "d3d11.dll", "dxgi.dll" };
        string modsDir = Path.Combine(BaseDir, "mods");
        string modsDisabledDir = Path.Combine(BaseDir, "mods_disabled");
        bool modsExists = Directory.Exists(modsDir);
        bool modsDisabledExists = Directory.Exists(modsDisabledDir);
        if (modsExists && modsDisabledExists)
            return (false, "Konflik: folder mods dan mods_disabled sama-sama ada. Tidak ada perubahan yang diterapkan.");

        var plannedMoves = new List<(string Source, string Destination, bool IsDirectory)>();
        foreach (string name in dllTargets)
        {
            string activePath = Path.Combine(BaseDir, name);
            string disabledPath = activePath + ".disabled";
            string source = enableVanillaTotal ? activePath : disabledPath;
            string destination = enableVanillaTotal ? disabledPath : activePath;
            bool sourceExists = File.Exists(source);
            bool destinationExists = File.Exists(destination);
            if (sourceExists && destinationExists)
                return (false, $"Konflik pada '{name}': file aktif dan .disabled sama-sama ada. Tidak ada perubahan yang diterapkan.");
            if (sourceExists) plannedMoves.Add((source, destination, false));
        }

        if (enableVanillaTotal && modsExists)
            plannedMoves.Add((modsDir, modsDisabledDir, true));
        else if (!enableVanillaTotal && modsDisabledExists)
            plannedMoves.Add((modsDisabledDir, modsDir, true));

        if (plannedMoves.Count == 0)
            return (false, enableVanillaTotal ? "Tidak ada mod aktif." : "Tidak ditemukan mod nonaktif.");

        var completedMoves = new List<(string Source, string Destination, bool IsDirectory)>();
        try
        {
            foreach (var move in plannedMoves)
            {
                if (move.IsDirectory)
                    Directory.Move(move.Source, move.Destination);
                else
                    File.Move(move.Source, move.Destination);
                completedMoves.Add(move);
            }

            var changed = plannedMoves.Select(move => $"{Path.GetFileName(move.Source)} -> {Path.GetFileName(move.Destination)}");
            string summary = enableVanillaTotal ? "Mode Vanilla Total AKTIF" : "Semua mod diaktifkan kembali";
            return (true, $"{summary}:\n• " + string.Join("\n• ", changed));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            var rollbackErrors = new List<string>();
            foreach (var move in completedMoves.AsEnumerable().Reverse())
            {
                try
                {
                    if (move.IsDirectory)
                        Directory.Move(move.Destination, move.Source);
                    else
                        File.Move(move.Destination, move.Source);
                }
                catch (Exception rollbackException) when (rollbackException is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    rollbackErrors.Add($"{Path.GetFileName(move.Destination)}: {rollbackException.Message}");
                }
            }

            string rollbackMessage = rollbackErrors.Count == 0
                ? "Perubahan parsial dibatalkan."
                : "Rollback parsial gagal: " + string.Join(" | ", rollbackErrors);
            return (false, $"{ex.Message} {rollbackMessage}");
        }
    }

    public (bool Ok, string Message) ToggleModFile(ModEntry entry, bool enable)
    {
        try
        {
            string current = Path.GetFullPath(entry.FilePath);
            string basePath = Path.GetFullPath(BaseDir);
            string basePrefix = Path.EndsInDirectorySeparator(basePath) ? basePath : basePath + Path.DirectorySeparatorChar;
            if (!current.StartsWith(basePrefix, StringComparison.OrdinalIgnoreCase))
                return (false, "Path mod berada di luar folder game.");
            if (!File.Exists(current)) return (false, $"File mod tidak ditemukan: {current}");

            string target = enable && current.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                ? current[..^".disabled".Length]
                : (!enable && !current.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? current + ".disabled" : current);
            if (target.Equals(current, StringComparison.OrdinalIgnoreCase))
                return (true, "Status mod tidak berubah.");
            if (File.Exists(target))
                return (false, $"Tidak dapat mengganti nama: file tujuan sudah ada ({target}). Tidak ada file yang dihapus.");

            File.Move(current, target);
            return (true, enable ? "Mod diaktifkan." : "Mod dinonaktifkan.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (false, ex.Message);
        }
    }

    public int UnblockFiles(IEnumerable<string> files)
    {
        int count = 0;
        foreach (string f in files)
        {
            try { if (DeleteFileW(f + ":Zone.Identifier")) count++; } catch { }
        }
        return count;
    }

    public bool AddDefenderExclusion()
    {
        try
        {
            string escaped = BaseDir.Replace("'", "''");
            var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -Command \"Add-MpPreference -ExclusionPath '{escaped}'\"") { UseShellExecute = false, CreateNoWindow = true });
            p?.WaitForExit(8000);
            return p != null && p.ExitCode == 0;
        }
        catch { return false; }
    }

    public string InstallRequiredRuntimes()
    {
        var logs = new List<string>();
        string sys32 = Environment.SystemDirectory;
        bool needVc = !File.Exists(Path.Combine(sys32, "vcruntime140.dll"));
        if (!needVc) return "VC++ Redistributable x64 sudah terpasang!";
        string tempVc = Path.Combine(Path.GetTempPath(), "vc_redist.x64.exe");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
            File.WriteAllBytes(tempVc, http.GetByteArrayAsync("https://aka.ms/vs/17/release/vc_redist.x64.exe").GetAwaiter().GetResult());
            using var p = Process.Start(new ProcessStartInfo(tempVc, "/install /quiet /norestart") { UseShellExecute = true });
            p?.WaitForExit(180000);
            logs.Add($"VC++ x64 selesai (Code {p?.ExitCode ?? -1}).");
        }
        catch (Exception ex) { logs.Add($"Gagal install VC++: {ex.Message}"); }
        return string.Join("\n", logs);
    }

    public SessionOutcome LaunchAndWatch(ScanResult scan, LaunchOptions opts)
    {
        _stopRequested = false;
        var outcome = new SessionOutcome();
        try
        {
            OnProgressUpdated?.Invoke(2);
            ApplyPowerAndServiceBoost(scan.GameExePath, scan.Hardware.StorageType, opts);

            OnProgressUpdated?.Invoke(3);
            if (opts.SetDate2017)
            {
                _realClockAnchor = DateTime.Now;
                _clockStopwatch = Stopwatch.StartNew();
                _shouldRestoreDate = opts.RestoreDateAfterExit;
                SetSystemDate2017();
            }
            else { _shouldRestoreDate = false; }

            string targetExeName = opts.LaunchTargetIndex switch
            {
                1 => "GTAVLauncher.exe",
                2 => "PlayGTAV.exe",
                3 => "GTA5.exe",
                _ => File.Exists(Path.Combine(BaseDir, "GTAVLauncher.exe")) ? "GTAVLauncher.exe"
                   : (File.Exists(Path.Combine(BaseDir, "PlayGTAV.exe")) ? "PlayGTAV.exe" : "GTA5.exe")
            };

            string targetPath = Path.Combine(BaseDir, targetExeName);
            if (!File.Exists(targetPath))
            {
                outcome.IsCrash = true;
                outcome.Summary = $"{targetExeName} tidak ditemukan!";
                return outcome;
            }

            var bootSw = Stopwatch.StartNew();
            DateTime gameSessionStart = DateTime.Now;
            Process.Start(new ProcessStartInfo(targetPath) { WorkingDirectory = BaseDir });
            Log($"      [LAUNCH] Target: {targetExeName}", "DEV", ColYellow);
            OnWatchdogUpdated?.Invoke($"Menunggu GTA5.exe ({targetExeName})...", ColYellow, "-", "00:00:00", "- MB", "- MB", "- MB", 0);

            Process? gtaProc = null;
            for (int i = 1; i <= 90 && !_stopRequested; i++)
            {
                Thread.Sleep(1000);
                gtaProc = Process.GetProcessesByName("GTA5").FirstOrDefault();
                if (gtaProc != null) break;
            }

            if (gtaProc == null)
            {
                outcome.IsCrash = true;
                outcome.Summary = "GTA5.exe tidak muncul dalam 90 detik.";
                return outcome;
            }

            string bootSecStr = $"{bootSw.Elapsed.TotalSeconds:0.0}s";
            Log($"      [OK] GTA5.exe terdeteksi dalam {bootSecStr} (PID: {gtaProc.Id})", "RUN", ColGreen);

            Thread.Sleep(2000);
            if (opts.BoostPowerAndCpu) ApplyDevAffinity(gtaProc, opts);

            OnProgressUpdated?.Invoke(4);
            int unresponsiveStreak = 0;
            bool wasFrozen = false;
            int freezeCount = 0;
            long peakRamMB = 0;
            long sysFreeMB = scan.Hardware.FreeRamMB;
            int tick = 0;

            while (!gtaProc.HasExited && !_stopRequested)
            {
                Thread.Sleep(3000);
                tick++;
                gtaProc.Refresh();
                if (gtaProc.HasExited) break;

                long gtaRamMB = gtaProc.WorkingSet64 / (1024 * 1024);
                if (gtaRamMB > peakRamMB) peakRamMB = gtaRamMB;
                if (tick % 3 == 1) sysFreeMB = GetFreeRamMB();

                if (gtaProc.MainWindowHandle != IntPtr.Zero && !gtaProc.Responding)
                {
                    unresponsiveStreak++;
                    if (unresponsiveStreak == 5)
                    {
                        wasFrozen = true;
                        freezeCount++;
                        Log($"      [FREEZE] Hang >= 15s | RAM: {gtaRamMB} MB", "FREEZE", ColRed);
                    }
                }
                else
                {
                    if (wasFrozen) { Log($"      [RECOVERED] Normal kembali (~{unresponsiveStreak * 3}s).", "INFO", ColGreen); wasFrozen = false; }
                    unresponsiveStreak = 0;
                }

                string elapsed = (DateTime.Now - gameSessionStart).ToString(@"hh\:mm\:ss");
                OnWatchdogUpdated?.Invoke(
                    wasFrozen ? "FREEZE / HANG!" : "RUNNING OK (Dev Watchdog)",
                    wasFrozen ? ColRed : ColGreen,
                    bootSecStr, elapsed, $"{gtaRamMB} MB", $"{peakRamMB} MB",
                    sysFreeMB > 0 ? $"{sysFreeMB} MB" : "- MB", freezeCount);
            }

            if (_stopRequested) return outcome;

            DateTime sessionEnd = DateTime.Now;
            int exitCode = gtaProc.ExitCode;
            string hexCode = $"0x{(uint)exitCode:X8}";
            bool isCrash = exitCode != 0 || wasFrozen;
            string duration = (sessionEnd - gameSessionStart).ToString(@"hh\:mm\:ss");
            string meaning = ExplainExitCode(hexCode);

            Log($"Sesi Selesai | Boot: {bootSecStr} | Durasi: {duration} | Peak RAM: {peakRamMB} MB | Exit: {hexCode} ({meaning})", isCrash ? "CRASH" : "END", isCrash ? ColRed : ColGreen);
            InspectCrashLogs(gameSessionStart, sessionEnd, isCrash);

            OnWatchdogUpdated?.Invoke(isCrash ? $"CRASH ({hexCode})" : "SELESAI (Normal)", isCrash ? ColRed : ColCyan, bootSecStr, duration, "- MB", $"{peakRamMB} MB", $"{GetFreeRamMB()} MB", freezeCount);
            outcome.IsCrash = isCrash;
            outcome.Summary = $"{hexCode}: {meaning}";
            return outcome;
        }
        catch (Exception ex)
        {
            outcome.IsCrash = true;
            outcome.Summary = ex.Message;
            return outcome;
        }
        finally
        {
            CleanupSystem();
        }
    }

    public void RequestStopAndCleanup()
    {
        _stopRequested = true;
        CleanupSystem();
        try { _logWriter?.Close(); _logWriter?.Dispose(); } catch { }
    }

    private void ApplyDevAffinity(Process gtaProc, LaunchOptions opts)
    {
        int total = Environment.ProcessorCount;
        int simThreads = opts.CoreSimIndex switch
        {
            1 => Math.Min(total, 4),
            2 => Math.Min(total, 4),
            3 => Math.Min(total, 8),
            _ => total
        };
        int cap = IntPtr.Size == 8 ? 63 : 30;
        int safe = Math.Min(simThreads, cap);
        long mask = safe >= 63 ? long.MaxValue : (1L << safe) - 1L;

        var prio = opts.PriorityIndex switch
        {
            1 => ProcessPriorityClass.AboveNormal,
            2 => ProcessPriorityClass.High,
            _ => ProcessPriorityClass.Normal
        };

        try
        {
            gtaProc.PriorityClass = prio;
            gtaProc.ProcessorAffinity = (IntPtr)mask;
            Log($"      [DEV-CPU] Priority={prio} | Threads={safe}/{total}", "OPT", ColGreen);
        }
        catch { }
    }

    private void CheckDefenderExclusion(ScanResult result)
    {
        try
        {
            using var sc = new ServiceController("WinDefend");
            if (sc.Status != ServiceControllerStatus.Running) { result.IsDefenderExcluded = true; result.DefenderStatus = "Nonaktif"; result.DefenderColor = ColGray; return; }
            string outStr = RunCmdCapture("powershell.exe", "-NoProfile -Command \"(Get-MpPreference).ExclusionPath -join '|'\"");
            bool excluded = outStr.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Any(p => p.TrimEnd('\\').Equals(BaseDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
            result.IsDefenderExcluded = excluded;
            result.DefenderStatus = excluded ? "Excluded OK" : "Belum Excl.";
            result.DefenderColor = excluded ? ColGreen : ColYellow;
        }
        catch { result.IsDefenderExcluded = true; result.DefenderStatus = "Tidak dicek"; result.DefenderColor = ColGray; }
    }

    private string ReadGtaSettingsSummary()
    {
        try
        {
            string xmlPath = Path.Combine(GetGtaConfigDir(), "settings.xml");
            if (!File.Exists(xmlPath)) return "Config belum dibuat";
            string raw = File.ReadAllText(xmlPath);
            int dx = ReadXmlInt(raw, "DX_Version", 2);
            int w = ReadXmlInt(raw, "ScreenWidth", 0);
            int h = ReadXmlInt(raw, "ScreenHeight", 0);
            string dxStr = dx == 1 ? "DX10.1" : (dx == 0 ? "DX10" : "DX11");
            return $"{dxStr} | {(w > 0 ? $"{w}x{h}" : "Auto")}";
        }
        catch { return "Config terdeteksi"; }
    }

    private static int ReadXmlInt(string xml, string tag, int defVal)
    {
        var m = Regex.Match(xml, $@"<{tag}\s+value=""(\d+)""");
        return m.Success && int.TryParse(m.Groups[1].Value, out int v) ? v : defVal;
    }

    private static bool ReadXmlBool(string xml, string tag, bool defVal)
    {
        var m = Regex.Match(xml, $@"<{tag}\s+value=""(true|false)""", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Equals("true", StringComparison.OrdinalIgnoreCase) : defVal;
    }

    private static double ReadXmlDouble(string xml, string tag, double defVal)
    {
        var m = Regex.Match(xml, $@"<{tag}\s+value=""([0-9\.]+)""");
        return m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double v) ? v : defVal;
    }

    private void ApplyPowerAndServiceBoost(string? gameExePath, string storageType, LaunchOptions opts)
    {
        if (opts.BoostPowerAndCpu)
        {
            try
            {
                string listOut = RunCmdCapture("powercfg", "/list");
                foreach (string line in listOut.Split('\n'))
                {
                    var m = Regex.Match(line, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})");
                    if (!m.Success) continue;
                    string guid = m.Groups[1].Value;
                    if (line.Contains('*')) _origPowerGuid = guid;
                    else if (line.Contains("APEX-V Game Boost")) RunCmdQuiet("powercfg", $"/delete {guid}");
                }

                string dupOut = RunCmdCapture("powercfg", "/duplicatescheme 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
                var dm = Regex.Match(dupOut, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})");
                if (!dm.Success && !string.IsNullOrEmpty(_origPowerGuid))
                    dm = Regex.Match(RunCmdCapture("powercfg", $"/duplicatescheme {_origPowerGuid}"), @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})");

                if (dm.Success)
                {
                    _tempPowerGuid = dm.Groups[1].Value;
                    RunCmdQuiet("powercfg", $"/changename {_tempPowerGuid} \"APEX-V Game Boost\"");
                    RunCmdQuiet("powercfg", $"/setactive {_tempPowerGuid}");
                }
                else RunCmdQuiet("powercfg", "/setactive SCHEME_MIN");

                foreach (string c in new[] {
                    "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCCOOLING 1",
                    "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMAX 100",
                    "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMIN 100",
                    "/setacvalueindex SCHEME_CURRENT SUB_DISK DISKIDLE 0",
                    "/setactive SCHEME_CURRENT" }) RunCmdQuiet("powercfg", c);

                if (!string.IsNullOrEmpty(gameExePath)) RunCmdQuiet("powercfg", $"/powerthrottling disable /path \"{gameExePath}\"");
            }
            catch { }
        }

        if (opts.PauseDiskServices)
        {
            foreach (string sName in new[] { "WSearch", "DoSvc", "DiagTrack" })
            {
                try
                {
                    using var sc = new ServiceController(sName);
                    if (sc.Status == ServiceControllerStatus.Running)
                    {
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(4));
                        _pausedServices.Add(sName);
                    }
                }
                catch { }
            }
        }
    }

    private void CleanupSystem()
    {
        foreach (string sName in _pausedServices.ToList())
        {
            try { using var sc = new ServiceController(sName); if (sc.Status == ServiceControllerStatus.Stopped) sc.Start(); } catch { }
        }
        _pausedServices.Clear();

        if (!string.IsNullOrEmpty(_origPowerGuid)) RunCmdQuiet("powercfg", $"/setactive {_origPowerGuid}");
        if (!string.IsNullOrEmpty(_tempPowerGuid) && _tempPowerGuid != _origPowerGuid)
        {
            RunCmdQuiet("powercfg", $"/delete {_tempPowerGuid}");
            _tempPowerGuid = null;
        }

        if (_shouldRestoreDate && _clockStopwatch != null)
        {
            _shouldRestoreDate = false;
            try
            {
                SetSystemDateTime(_realClockAnchor + _clockStopwatch.Elapsed);
                ForceResyncDateNow();
                Log($"      [AUTO-RESTORE] Tanggal dipulihkan: {DateTime.Now:dd/MM/yyyy HH:mm:ss}", "SYS", ColGreen);
            }
            catch { }
        }
    }

    private void SetSystemDate2017()
    {
        try { using var w32 = new ServiceController("w32time"); if (w32.Status == ServiceControllerStatus.Running) { w32.Stop(); w32.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(4)); } } catch { }
        var now = DateTime.Now;
        SetSystemDateTime(new DateTime(2017, 10, 18, now.Hour, now.Minute, now.Second, now.Millisecond));
    }

    private static void SetSystemDateTime(DateTime dt)
    {
        var st = new SYSTEMTIME { wYear = (ushort)dt.Year, wMonth = (ushort)dt.Month, wDay = (ushort)dt.Day, wHour = (ushort)dt.Hour, wMinute = (ushort)dt.Minute, wSecond = (ushort)dt.Second, wMilliseconds = (ushort)dt.Millisecond };
        SetLocalTime(ref st);
    }

    private void InspectCrashLogs(DateTime start, DateTime end, bool isCrash)
    {
        try
        {
            string queryStr = $"*[System[TimeCreated[@SystemTime>='{start.ToUniversalTime():o}' and @SystemTime<='{end.AddMinutes(1).ToUniversalTime():o}']]]";
            using var reader = new EventLogReader(new EventLogQuery("Application", PathType.LogName, queryStr));
            int shown = 0;
            EventRecord? rec;
            while ((rec = reader.ReadEvent()) != null && shown < 5)
            {
                using (rec)
                {
                    string prov = rec.ProviderName ?? "";
                    if (prov is "Application Error" or "Application Hang" or ".NET Runtime" or "Windows Error Reporting")
                    {
                        string msg = rec.FormatDescription() ?? "";
                        if (Regex.IsMatch(msg, "GTA5|GTAVLauncher|ScriptHook|d3d11|vcruntime", RegexOptions.IgnoreCase))
                        {
                            Log($"      [EventViewer] [{prov}] {msg.Replace("\r", " ").Replace("\n", " | ")}", "CRASH", ColYellow);
                            shown++;
                        }
                    }
                }
            }
        }
        catch { }
    }

    private HardwareSnapshot DetectHardware()
    {
        var hw = new HardwareSnapshot
        {
            CpuThreads = Environment.ProcessorCount,
            TopRamApps = GetTopRamApps()
        };

        try
        {
            foreach (ManagementObject obj in new ManagementObjectSearcher("SELECT Name, NumberOfCores FROM Win32_Processor").Get())
            {
                hw.CpuName = Regex.Replace(obj["Name"]?.ToString() ?? "Unknown CPU", @"\s+", " ").Trim();
                hw.CpuCores = Convert.ToInt32(obj["NumberOfCores"] ?? Environment.ProcessorCount);
                break;
            }
        }
        catch { hw.CpuCores = Environment.ProcessorCount; }

        try
        {
            foreach (ManagementObject obj in new ManagementObjectSearcher("SELECT TotalVisibleMemorySize, FreePhysicalMemory FROM Win32_OperatingSystem").Get())
            {
                hw.TotalRamMB = Convert.ToInt64(obj["TotalVisibleMemorySize"] ?? 0) / 1024;
                hw.FreeRamMB = Convert.ToInt64(obj["FreePhysicalMemory"] ?? 0) / 1024;
                break;
            }
        }
        catch { }

        try
        {
            var gpus = new List<string>();
            foreach (ManagementObject obj in new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController").Get())
            {
                string name = obj["Name"]?.ToString()?.Trim() ?? "";
                if (string.IsNullOrEmpty(name) || Regex.IsMatch(name, "Microsoft Basic|Parsec|Virtual|Remote|Citrix|Meta", RegexOptions.IgnoreCase)) continue;
                gpus.Add(name);
                if (Regex.IsMatch(name, @"NVIDIA|GeForce|RTX|GTX|Quadro|TITAN|Radeon RX|Radeon Pro|Arc A|Arc B", RegexOptions.IgnoreCase)) hw.HasDedicatedGpu = true;
                else hw.HasIntegratedGpu = true;
            }
            if (gpus.Count > 0) hw.GpuName = string.Join(" + ", gpus);
            hw.GpuNote = hw.HasDedicatedGpu && hw.HasIntegratedGpu ? "Dual GPU" : (hw.HasDedicatedGpu ? "Dedicated GPU" : "Integrated GPU");
        }
        catch { }

        try
        {
            hw.DriveLetter = BaseDir[..1].ToUpperInvariant();
            var di = new DriveInfo(hw.DriveLetter);
            if (di.IsReady)
            {
                hw.FileSystem = di.DriveFormat;
                hw.TotalDiskGB = Math.Round(di.TotalSize / 1073741824.0, 1);
                hw.FreeDiskGB = Math.Round(di.AvailableFreeSpace / 1073741824.0, 1);
                hw.FreeDiskPct = di.TotalSize > 0 ? Math.Round((double)di.AvailableFreeSpace / di.TotalSize * 100.0, 1) : 0;
            }

            int? diskNum = null;
            foreach (ManagementObject p in new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", $"SELECT DiskNumber FROM MSFT_Partition WHERE DriveLetter='{hw.DriveLetter}'").Get())
            { diskNum = Convert.ToInt32(p["DiskNumber"]); break; }

            if (diskNum.HasValue)
            {
                foreach (ManagementObject pd in new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", $"SELECT FriendlyName, MediaType, BusType, SpindleSpeed FROM MSFT_PhysicalDisk WHERE DeviceId='{diskNum.Value}'").Get())
                {
                    hw.DiskName = pd["FriendlyName"]?.ToString()?.Trim() ?? hw.DiskName;
                    int media = Convert.ToInt32(pd["MediaType"] ?? 0);
                    int bus = Convert.ToInt32(pd["BusType"] ?? 0);
                    uint rpm = Convert.ToUInt32(pd["SpindleSpeed"] ?? 0);
                    string busName = bus switch { 17 => "NVMe", 11 => "SATA", 7 => "USB", _ => "" };

                    if (media == 4 || bus == 17) { hw.StorageType = "SSD"; hw.StorageDetail = string.IsNullOrEmpty(busName) ? "SSD" : $"SSD ({busName})"; }
                    else if (media == 3 || (rpm > 0 && rpm < 50000)) { hw.StorageType = "HDD"; hw.StorageDetail = rpm > 0 && rpm < 50000 ? $"HDD ({rpm} RPM)" : "HDD"; }
                    break;
                }

                try
                {
                    foreach (ManagementObject rel in new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", $"SELECT Temperature, ReadErrorsTotal FROM MSFT_StorageReliabilityCounter WHERE DeviceId='{diskNum.Value}'").Get())
                    {
                        if (rel["Temperature"] != null) hw.DiskTempC = Convert.ToInt32(rel["Temperature"]);
                        if (rel["ReadErrorsTotal"] != null) hw.DiskReadErrors = Convert.ToInt64(rel["ReadErrorsTotal"]);
                        break;
                    }
                }
                catch { }
            }
        }
        catch { }

        return hw;
    }

    private static string GetTopRamApps()
    {
        try
        {
            string[] ignore = { "Idle", "System", "Memory Compression" };
            var items = new List<(string Name, long MB)>();
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (!ignore.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase))
                    {
                        long mb = p.WorkingSet64 / (1024 * 1024);
                        if (mb > 50) items.Add((p.ProcessName, mb));
                    }
                }
                catch { }
            }
            return string.Join(", ", items.OrderByDescending(x => x.MB).Take(3).Select(x => $"{x.Name} ({x.MB}MB)"));
        }
        catch { return ""; }
    }

    private static string FormatFileSize(string path)
    {
        try
        {
            long bytes = new FileInfo(path).Length;
            return bytes >= 1048576 ? $"{bytes / 1048576.0:0.1} MB" : (bytes >= 1024 ? $"{bytes / 1024.0:0} KB" : $"{bytes} B");
        }
        catch { return "-"; }
    }

    private static long GetFreeRamMB()
    {
        try { foreach (ManagementObject obj in new ManagementObjectSearcher("SELECT FreePhysicalMemory FROM Win32_OperatingSystem").Get()) return Convert.ToInt64(obj["FreePhysicalMemory"] ?? 0) / 1024; } catch { }
        return 0;
    }

    private static bool IsZoneBlocked(string filePath, bool isNtfs) => isNtfs && GetFileAttributesW(filePath + ":Zone.Identifier") != 0xFFFFFFFF;

    private static string ExplainExitCode(string hex) => hex switch
    {
        "0x00000000" => "Normal Exit",
        "0xC0000005" => "CRASH: ACCESS_VIOLATION (Memori/mod/heap limit/GPU)",
        "0xC0000409" => "CRASH: STACK_BUFFER_OVERRUN",
        "0xC0000135" => "CRASH: DLL hilang (VC++ x64)",
        "0xE0434352" => "CRASH: .NET Runtime Exception (Script error)",
        _ => $"ABNORMAL EXIT ({hex})"
    };

    private static string RunCmdCapture(string file, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
            string s = p?.StandardOutput.ReadToEnd() ?? "";
            p?.WaitForExit(3000);
            return s;
        }
        catch { return ""; }
    }

    private static void RunCmdQuiet(string file, string args)
    {
        try { using var p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true }); p?.WaitForExit(3000); } catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEMTIME { public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetLocalTime(ref SYSTEMTIME st);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFileAttributesW(string lpFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool DeleteFileW(string lpFileName);
}
