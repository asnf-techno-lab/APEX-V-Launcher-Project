using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace ApexVLauncher;

public enum AppLanguage
{
    Indonesian,
    English
}

public static class LocalizationService
{
    private sealed record Translation(string Indonesian, string English);

    private sealed class ObservedProperties
    {
        public HashSet<DependencyProperty> Properties { get; } = new();
    }

    private static readonly Dictionary<string, Translation> Translations = new(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<DependencyObject, ObservedProperties> Observed = new();
    private static readonly string[] TranslationKeys;
    private static bool _isApplying;

    public static AppLanguage CurrentLanguage { get; private set; } = AppLanguage.Indonesian;

    static LocalizationService()
    {
        Add("APEX-V PRO - Edisi Developer (GTA V Legacy)", "APEX-V PRO - Developer Edition (GTA V Legacy)");
        Add("APEX-V PRO Edisi Developer | GTA V Legacy (2015 - terbaru)", "APEX-V PRO Developer Edition | GTA V Legacy (2015 - latest)", "APEX-V PRO Developer Edition | GTA V Legacy (2015 - Terbaru)");
        Add("Edisi Developer | GTA V Legacy", "Developer Edition | GTA V Legacy");
        Add("DEVELOPER MENU", "DEVELOPER MENU");
        Add("Dashboard & Launch", "Dashboard & Launch");
        Add("Live Mod Debugger", "Live Mod Debugger");
        Add("Adv. Grafik & Cmdline", "Advanced Graphics & Command Line", "Grafik Lanjutan & Command Line");
        Add("Mod & ASI Manager", "Mod & ASI Manager");
        Add("OpenIV Engine (RPF/.OIV)", "OpenIV Engine (RPF/.OIV)");
        Add("GameConfig Manager", "GameConfig Manager");
        Add("Deteksi, validasi XML, edit, backup dan restore gameconfig.xml di salinan mods", "Detect, validate XML, edit, back up, and restore gameconfig.xml in the mods copy");
        Add("GameConfig XML Manager", "GameConfig XML Manager");
        Add("Deteksi dari common\\data\\gameconfig.xml di update.rpf, validasi struktur XML, edit dan simpan hanya ke salinan mods. Validasi struktur tidak menjamin kompatibilitas game/mod.", "Detect common\\data\\gameconfig.xml in update.rpf, validate its XML structure, and edit/save only the mods copy. Structural validation does not guarantee game/mod compatibility.");
        Add("DETEKSI ARSIP & VALIDASI", "ARCHIVE DETECTION & VALIDATION");
        Add("Belum ada GameConfig yang dimuat.", "No GameConfig is loaded.");
        Add("EDITOR GAMECONFIG.XML", "GAMECONFIG.XML EDITOR");
        Add("Scan & Load Active", "Scan & Load Active");
        Add("Load Stock Original", "Load Stock Original");
        Add("Validate XML", "Validate XML");
        Add("Backup Original", "Back Up Original");
        Add("Restore Stock to mods", "Restore Stock to mods");
        Add("Save to mods", "Save to mods");
        Add("Open Backup Folder", "Open Backup Folder");
        Add("Riwayat Backup", "Backup History");
        Add("Restore Selected Backup", "Restore Selected Backup");
        Add("Perubahan editor yang belum disimpan akan dibuang. Lanjutkan?", "Unsaved editor changes will be discarded. Continue?");
        Add("Tutup GTA V dan launcher terlebih dahulu sebelum mengubah arsip mods.", "Close GTA V and its launcher before changing the mods archive.");
        Add("GameConfig akan disimpan hanya ke mods\\update\\update.rpf. Aplikasi membuat backup original dan salinan sebelum perubahan. Lanjutkan?", "GameConfig will be saved only to mods\\update\\update.rpf. The app creates stock and pre-change backups. Continue?");
        Add("Salin GameConfig dari update.rpf original ke mods. Versi mods saat ini akan di-backup. Lanjutkan?", "Copy GameConfig from the stock update.rpf to mods. The current mods version will be backed up. Continue?");
        Add("Pulihkan backup ini ke mods?", "Restore this backup to mods?");
        Add("Game sedang berjalan", "Game is running");
        Add("Konfirmasi Simpan GameConfig", "Confirm GameConfig Save");
        Add("Pulihkan GameConfig Original", "Restore Stock GameConfig");
        Add("Restore GameConfig Backup", "Restore GameConfig Backup");
        Add("Pemindaian GameConfig gagal:", "GameConfig scan failed:");
        Add("Gagal membaca daftar backup:", "Failed to read the backup list:");
        Add("Gagal memuat GameConfig original:", "Failed to load the stock GameConfig:");
        Add("Validasi GameConfig gagal:", "GameConfig validation failed:");
        Add("Backup original berhasil dibuat:", "Stock backup created:");
        Add("Gagal membuat backup original:", "Failed to create the stock backup:");
        Add("GameConfig berhasil disimpan ke salinan mods.", "GameConfig saved to the mods copy.");
        Add("Gagal menyimpan GameConfig:", "Failed to save GameConfig:");
        Add("GameConfig original dipulihkan ke salinan mods.", "Stock GameConfig restored to the mods copy.");
        Add("Gagal memulihkan GameConfig original:", "Failed to restore the stock GameConfig:");
        Add("Backup GameConfig dipulihkan ke salinan mods.", "GameConfig backup restored to the mods copy.");
        Add("Gagal memulihkan backup GameConfig:", "Failed to restore the GameConfig backup:");
        Add("Gagal membuka folder backup:", "Failed to open the backup folder:");
        Add("Penyimpanan berhasil, tetapi pemindaian ulang gagal:", "Save completed, but the follow-up scan failed:");
        Add("Arsip tujuan:", "Target archive:");
        Add("Backup original:", "Stock backup:");
        Add("Backup sebelum perubahan:", "Pre-change backup:");
        Add(" GameConfig mungkin berada di dalam mods\\update\\update.rpf; verifikasi isinya lewat GameConfig Manager.", " GameConfig may be inside mods\\update\\update.rpf; verify it with GameConfig Manager.");
        Add("gameconfig.xml (cek GameConfig Manager)", "gameconfig.xml (check GameConfig Manager)");
        Add("Cek Config", "Check Config");
        Add("Packager & Integrity", "Build Prep & File Check");
        Add("Log Sesi", "Session Logs");
        Add("Credits", "Credits");
        Add("TARGET BUILD & CONFIG", "TARGET BUILD & CONFIG");
        Add("Mendeteksi...", "Detecting...");
        Add("MEMINDAI...", "SCANNING...");
        Add("Memindai...", "Scanning...");
        Add("PANIC KILL GTA5 (Ctrl+Alt+K)", "FORCE CLOSE GTA5 (Ctrl+Alt+K)");
        Add("Scan Ulang Sistem", "Rescan System");
        Add("Ganti Folder GTA V", "Change GTA V Folder");
        Add("Pilih Folder GTA V", "Select GTA V Folder");
        Add("Pilih folder GTA V Legacy kamu untuk mulai testing & packaging.", "Select your GTA V Legacy folder to begin testing and build prep.");
        Add("GTA5.exe / GTAVLauncher.exe tidak ditemukan di folder ini!", "GTA5.exe / GTAVLauncher.exe was not found in this folder.");
        Add("TERDETEKSI GTA5_Enhanced.exe! Edisi Developer ini dikhususkan untuk GTA V Legacy (GTA5.exe).", "GTA5_Enhanced.exe detected. This Developer Edition is for GTA V Legacy (GTA5.exe).");
        Add("Peringatan Limit Modding Berat!", "Heavy Modding Limit Warning");
        Add("File mod terblokir Windows", "Mod files blocked by Windows");
        Add("Unblock Semua", "Unblock All");
        Add("Salin Laporan", "Copy Report");
        Add("Salin Laporan ke Clipboard", "Copy Report to Clipboard");
        Add("Sesi Testing Terakhir Mengalami Crash!", "The Previous Test Session Crashed");
        Add("PROCESSOR (CPU)", "PROCESSOR (CPU)");
        Add("GRAPHICS (GPU)", "GRAPHICS (GPU)");
        Add("MEMORY (RAM)", "MEMORY (RAM)");
        Add("PENYIMPANAN GAME", "GAME STORAGE");
        Add("RUNTIME", "RUNTIME");
        Add("ASI & SHV", "ASI & SHV");
        Add("SHVDOTNET", "SHVDOTNET");
        Add("LIMIT PATCH", "LIMIT PATCH");
        Add("MODS / SCR", "MODS / SCRIPTS");
        Add("DEFENDER", "DEFENDER");
        Add("SIAP TESTING", "READY TO TEST");
        Add("Pilih target executable, simulasi core CPU, dan opsi launch.", "Choose the game executable, CPU affinity profile, and launch options.");
        Add("TARGET LAUNCH", "LAUNCH TARGET");
        Add("Auto (GTAVLauncher / PlayGTAV)", "Auto (GTAVLauncher / PlayGTAV)");
        Add("GTA5.exe (Direct)", "GTA5.exe (Direct)");
        Add("SIMULASI CPU CORE", "CPU AFFINITY PROFILE");
        Add("Full Threads (Asli PC)", "All Available Threads");
        Add("Simulasi Kentang (2C / 4T)", "Low-End Profile (2C / 4T)");
        Add("Simulasi 4 Threads (4C)", "4-Thread Profile");
        Add("Simulasi 8 Threads", "8-Thread Profile");
        Add("CPU PRIORITY", "CPU PRIORITY");
        Add("Normal (Aman)", "Normal (Default)");
        Add("Boost Power Plan & Affinity", "Boost Power Plan & CPU Affinity");
        Add("Jeda Service Disk Berat", "Pause Selected Disk Services");
        Add("Set Tanggal 18/10/2017 (v1180)", "Set Date to 18/10/2017 (v1180)");
        Add("Pulihkan Tanggal Setelah Selesai", "Restore Date After Testing");
        Add("Auto-Tutup GTA5/Launcher Nyangkut Sebelum Launch", "Close Stuck GTA5/Launcher Before Launch");
        Add("LAUNCH & DEBUG", "LAUNCH & DEBUG");
        Add("WATCHDOG STANDBY - Siap memantau & mengukur Boot Time", "WATCHDOG STANDBY - Ready to monitor boot time");
        Add("BOOT TIME", "BOOT TIME");
        Add("DURASI", "SESSION");
        Add("RAM GTA5", "GTA5 RAM");
        Add("PEAK RAM", "PEAK RAM");
        Add("FREE RAM", "FREE RAM");
        Add("Sumber Log:", "Log Source:");
        Add("Hanya Error/Warn", "Errors/Warnings Only");
        Add("Auto-refresh aktif (1.5 dtk)", "Auto-refresh enabled (1.5 sec)");
        Add("Buka Config Cepat:", "Quick Config Access:");
        Add("Refresh", "Refresh");
        Add("Advanced Graphics Editor (settings.xml Manual)", "Advanced Graphics Editor (settings.xml)");
        Add("Preset Cepat & Backup settings.xml", "Quick Presets & settings.xml Backup");
        Add("Kentang 720p", "Low-End 720p");
        Add("Standar 768p", "Standard 768p");
        Add("High 1080p", "High 1080p");
        Add("Pulihkan Backup", "Restore Backup");
        Add("Muat dari settings.xml", "Load from settings.xml");
        Add("Simpan ke settings.xml", "Save to settings.xml");
        Add("Resolusi (Lebar x Tinggi)", "Resolution (Width x Height)");
        Add("DirectX Version", "DirectX Version");
        Add("Screen Mode", "Screen Mode");
        Add("Texture Quality", "Texture Quality");
        Add("Shader Quality", "Shader Quality");
        Add("Shadow Quality", "Shadow Quality");
        Add("Reflection Quality", "Reflection Quality");
        Add("Grass Quality", "Grass Quality");
        Add("PostFX Quality", "PostFX Quality");
        Add("Anisotropic Filtering", "Anisotropic Filtering");
        Add("MSAA Anti-Aliasing", "MSAA Anti-Aliasing");
        Add("VSync Aktif", "Enable VSync");
        Add("FXAA Aktif", "Enable FXAA");
        Add("Population Density & Variety (0% = Ringan/Sepi, 100% = Ramai):", "Population Density & Variety (0% = Low/Sparse, 100% = High):");
        Add("commandline.txt Builder (Parameter Launch Resmi GTA V)", "commandline.txt Builder (GTA V Launch Parameters)");
        Add("Hapus commandline.txt", "Remove commandline.txt");
        Add("Simpan commandline.txt", "Save commandline.txt");
        Add("commandline.txt belum dimuat.", "commandline.txt has not been loaded.");
        Add("Parameter dimuat:", "Loaded parameters:");
        Add("Gagal membaca commandline.txt:", "Could not read commandline.txt:");
        Add("Peringatan: pilih hanya salah satu, -DX10 atau -DX11.", "Warning: choose only one, -DX10 or -DX11.");
        Add("Setiap parameter commandline harus berada pada satu baris.", "Each command-line parameter must be on a single line.");
        Add("Pilih salah satu saja: -DX10 atau -DX11.", "Choose only one: -DX10 or -DX11.");
        Add("commandline.txt berhasil disimpan di:", "commandline.txt saved to:");
        Add("Versi sebelumnya:", "Previous version:");
        Add("commandline.txt memang belum ada.", "commandline.txt does not exist.");
        Add("commandline.txt dihapus. Backup:", "commandline.txt deleted. Backup:");
        Add("Parameter Tambahan / Custom (contoh: -width 1280 -height 720 -verify):", "Additional / Custom Parameters (e.g. -width 1280 -height 720 -verify):");
        Add("Mode Vanilla Total (Matikan Semua Mod)", "Full Vanilla Mode (Disable All Mods)");
        Add("Mode Vanilla Total", "Full Vanilla Mode");
        Add("Rename dinput8.dll (.disabled) & folder mods (mods_disabled) dalam 1 klik.", "Disable dinput8.dll and the mods folder with one click.");
        Add("Daftar Mod, ASI, Core Hook & Limit Adjuster", "Mods, ASI, Core Hooks & Limit Adjusters");
        Add("Unblock Mod", "Unblock Mods");
        Add("Buka Folder Game", "Open Game Folder");
        Add("Buka Folder APEX-V_Logs", "Open APEX-V_Logs Folder");
        Add("Siap - Engine OpenIV RPF7", "Ready - OpenIV RPF7 Engine");
        Add("Explorer arsip, DLC add-on, dan installer paket .oiv khusus GTA V Legacy", "Archive explorer, add-on DLC, and .oiv installer for GTA V Legacy");
        Add("Buka update.rpf", "Open update.rpf");
        Add("Pilih .rpf...", "Browse .rpf...");
        Add("Cek Konflik dlclist.xml", "Check dlclist.xml Conflicts");
        Add("Pasang ke root game", "Install to game root");
        Add("APEX-V 1.9.20", "APEX-V 1.9.20");
        Add("Belum ada arsip RPF terbuka", "No RPF archive is open");
        Add("Cari nama file di seluruh arsip", "Search names across the archive");
        Add("Extract", "Extract");
        Add("Import/Replace", "Import/Replace");
        Add("Delete", "Delete");
        Add("DROP ZONE | .OIV / ADD-ON DLC", "DROP ZONE | .OIV / ADD-ON DLC");
        Add("Jatuhkan file .oiv, dlc.rpf, atau folder add-on di sini.", "Drop an .oiv, dlc.rpf, or add-on folder here.");
        Add("Pilih .oiv...", "Browse .oiv...");
        Add("Pilih dlc.rpf / Folder...", "Browse dlc.rpf / Folder...");
        Add("Belum ada paket dipilih.", "No package selected.");
        Add("PREVIEW PAKET .OIV", ".OIV PACKAGE PREVIEW");
        Add("Install Paket .OIV ke mods", "Install .OIV Package to mods");
        Add("RIWAYAT INSTALL / ROLLBACK", "INSTALL / ROLLBACK HISTORY");
        Add("Rollback", "Rollback");
        Add("Customer Build Prep & Laporan Serah Terima", "Customer Build Prep & Handover Report");
        Add("Clean & Prep For Customer (1-Klik Bersih-Bersih)", "Clean & Prep for Customer (One Click)");
        Add("Hapus log sisa testing (ScriptHookV.log, SHVDN.log, asiloader.log, APEX-V_Logs, *.mdmp) sebelum copy ke pembeli.", "Remove test logs and crash dumps before copying the game to a customer.");
        Add("Bersihkan Sekarang", "Clean Now");
        Add("Export Laporan Serah Terima (.txt)", "Export Handover Report (.txt)");
        Add("Simpan bukti spek PC pembeli, suhu disk, status Vanilla/Modded & file game ke Desktop.", "Save PC specs, disk temperature, Vanilla/Modded status, and game file checks to the Desktop.");
        Add("Export Laporan (.txt)", "Export Report (.txt)");
        Add("Pemeriksaan File Inti GTA V Legacy", "GTA V Legacy Core File Check");
        Add("Periksa keberadaan dan ukuran file inti. Tidak memverifikasi isi file atau checksum resmi.", "Check for required files and basic file sizes. File contents and official checksums are not verified.");
        Add("Periksa File Inti", "Check Core Files", "Cek File Inti");
        Add("Pilih 'Periksa File Inti' untuk memulai pemeriksaan baca-saja.", "Select 'Check Core Files' to start a read-only inspection.");
        Add("Time Machine, Service Recovery & Keamanan Dev", "Time Machine, Service Recovery & Developer Tools");
        Add("Set Tanggal 18/10/2017", "Set Date to 18/10/2017");
        Add("Pulihkan Tanggal & Resync Now", "Restore Date & Resync Now");
        Add("Install Runtime Wajib", "Install Required Runtime");
        Add("Tambah Defender Exclusion", "Add Defender Exclusion");
        Add("Force Restore Service/Power", "Restore Services/Power Plan");
        Add("PIN Lock Developer (Opsional)", "Developer PIN Lock (Optional)");
        Add("Status: Nonaktif (langsung masuk)", "Status: Disabled (no startup lock)");
        Add("Status: Aktif (terkunci saat startup)", "Status: Enabled (locked at startup)");
        Add("Pasang PIN", "Set PIN");
        Add("Hapus PIN", "Remove PIN");
        Add("IDE & KONSEP", "IDEA & CONCEPT");
        Add("PEMBUAT CODE & PENGARAH", "CODE & DIRECTION");
        Add("APEX-V DEVELOPER LOCKED", "APEX-V DEVELOPER LOCKED");
        Add("Masukkan PIN Developer untuk membuka alat internal:", "Enter the Developer PIN to access internal tools:");
        Add("Keluar", "Exit");
        Add("Buka Kunci", "Unlock");
        Add("Status: Aktif (terkunci saat startup)", "Status: Enabled (locked at startup)");
        Add("Tidak ada file utama ditemukan.", "No primary files were found.");
        Add("Pilih file di dalam arsip RPF untuk diekstrak.", "Select a file inside the RPF archive to extract.");
        Add("Pilih file di dalam arsip RPF untuk menentukan nama file yang akan diganti.", "Select a file inside the RPF archive to choose the replacement name.");
        Add("Pilih file di dalam arsip RPF untuk dihapus.", "Select a file inside the RPF archive to delete.");
        Add("Drop hanya mendukung paket .oiv, dlc.rpf, atau folder add-on DLC.", "Drop supports .oiv packages, dlc.rpf files, or add-on DLC folders.");
        Add("Tutup GTA V dulu.", "Close GTA V first.");
        Add("Tutup game terlebih dahulu.", "Close the game first.");
        Add("Pemeriksaan file inti berhasil.", "Core file check completed.");
        Add("Pemeriksaan file inti gagal:", "Core file check failed:");
        Add("Pilih bahasa aplikasi", "Select application language");
        Add("Bahasa", "Language");
        Add("Top: -", "Top: -");
        Add("Google AI Studio (Gemini)", "Google AI Studio (Gemini)");
        Add("Tidak dapat menyimpan pilihan bahasa.", "Could not save the language preference.");
        Add("Developer Dashboard", "Developer Dashboard", "Dashboard Developer");
        Add("Grafik Lanjutan & commandline.txt", "Advanced Graphics & commandline.txt", "Advanced Grafik & commandline.txt");
        Add("OpenIV Engine | RPF7 & .OIV", "OpenIV Engine | RPF7 & .OIV");
        Add("Persiapan Build & Pemeriksaan File Inti", "Build Prep & Core File Check", "Packager & Core Integrity");
        Add("Freeze:", "Hang Count:");
        Add("Freeze: 0", "Hang Count: 0");
        Add(".. (Kembali)", ".. (Back)");
        Add("PARENT", "PARENT");
        Add("Author:", "Author:");
        Add("Target:", "Target:");
        Add("Minimalkan", "Minimize");
        Add("Tutup", "Close");
        Add("Hapus", "Delete");
        Add("Ekstrak", "Extract");
        Add("Tidak ada arsip RPF yang terbuka", "No RPF archive is open");
        Add("Isi arsip tidak dapat dibaca.", "The archive contents could not be read.");
        Add("PIN Developer salah!", "The Developer PIN is incorrect.");
        Add("Masukkan PIN minimal 4 karakter.", "Enter a PIN with at least 4 characters.");
        Add("PIN Developer berhasil dipasang! Aplikasi akan meminta PIN saat dibuka berikutnya.", "Developer PIN saved. The app will request it at the next startup.");
        Add("PIN Developer telah dihapus.", "Developer PIN removed.");
        Add("Parameter settings.xml berhasil dimuat.", "settings.xml parameters loaded.");
        Add("Grafik Lanjutan", "Advanced Graphics", "Advanced Grafik");
        Add("Simpan Grafik Lanjutan", "Save Advanced Graphics", "Simpan Advanced Grafik");
        Add("Pulihkan settings.xml", "Restore settings.xml");
        Add("Preview RPF", "RPF Preview");
        Add("Extract RPF", "Extract RPF");
        Add("Import/Replace RPF", "Import/Replace RPF");
        Add("Delete RPF", "Delete RPF");
        Add("DLC Conflict Radar", "DLC Conflict Radar");
        Add("Preview OIV", "OIV Preview");
        Add("Install Add-On DLC", "Install Add-On DLC");
        Add("Install OIV", "Install OIV");
        Add("Konfirmasi Install Add-On DLC", "Confirm Add-On DLC Install");
        Add("Rollback OIV", "Rollback OIV");
        Add("Berhasil membuka blokir", "Unblocked");
        Add("Folder ditambahkan ke Defender Exclusion!", "Folder added to Defender exclusions.");
        Add("Gagal menambahkan Exclusion.", "Failed to add the exclusion.");
        Add("Runtime Installer", "Runtime Installer");
        Add("Clean & Prep Selesai", "Clean & Prep Complete");
        Add("Export Laporan", "Export Report");
        Add("Tanggal sistem diatur ke:", "System date set to:");
        Add("Layanan waktu dinyalakan & resync dijalankan.", "Windows Time service started and a resync was requested.");
        Add("Tanggal kini:", "Current date:");
        Add("Power Plan & Service Windows dipulihkan.", "Power plan and Windows services restored.");
        Add("Laporan berhasil disalin ke Clipboard.", "Report copied to the clipboard.");
        Add("Proses GTA5/Launcher masih berjalan. Tutup paksa dulu?", "GTA5/Launcher is still running. Force close it first?");
        Add("Watchdog masih aktif! Yakin menutup Developer Edition?", "The watchdog is still active. Close Developer Edition anyway?");
        Add("Pasang add-on DLC dari:", "Install add-on DLC from:");
        Add("File akan disalin ke folder mods.", "Files will be copied to the mods folder.");
        Add("Pasang paket .oiv", "Install the .oiv package");
        Add("Batal", "Cancel");
        Add("Info", "Info");
        Add("Akses Ditolak", "Access Denied");
        Add("Preferensi Bahasa", "Language Preference");
        Add("Pemeriksaan File Inti", "Core File Check");
        Add("Konfirmasi", "Confirmation");
        Add("Proses Aktif", "Process Running");
        Add("Time Machine", "Time Machine");
        Add("System Recovery", "System Recovery");
        Add("Unblock", "Unblock");
        Add("Tinggi", "High", "High");
        Add("Di Atas Normal", "Above Normal");
        Add("Ultra (3)", "Ultra (3)");
        Add("Normal (0)", "Normal (0)");
        Add("Normal (1)", "Normal (1)");
        Add("High (1)", "High (1)");
        Add("High (2)", "High (2)");
        Add("Very High (2)", "Very High (2)");
        Add("Very High (3)", "Very High (3)");
        Add("Fullscreen (0)", "Fullscreen (0)");
        Add("Windowed (1)", "Windowed (1)");
        Add("Borderless (2)", "Borderless (2)");
        Add("Off (0)", "Off (0)");
        Add("Off / Min (0)", "Off / Min (0)");
        Add("Tinggi 1080p", "High 1080p");
        Add("Sangat Tinggi (2)", "Very High (2)");
        Add("Tinggi (1)", "High (1)");
        Add("Tinggi (2)", "High (2)");
        Add("Sangat Tinggi (3)", "Very High (3)");
        Add("Config: -", "Config: -");
        Add("Tail log SHV/SHVDN secara real-time saat game berjalan & edit config cepat", "Tail SHV/SHVDN logs in real time while the game runs, and edit configs quickly");
        Add("Setel manual seluruh parameter settings.xml & generator commandline.txt", "Manually edit settings.xml parameters and generate commandline.txt");
        Add("Mode Vanilla Total, cek limit adjuster, & kontrol mod individual", "Full Vanilla mode, limit-adjuster checks, and individual mod controls");
        Add("Jelajahi arsip GTA V Legacy, pasang add-on DLC, dan rollback paket", "Browse GTA V Legacy archives, install add-on DLC, and roll back packages");
        Add("Siapkan folder bersih, periksa file inti, dan gunakan alat developer", "Prepare a clean folder, check core files, and use developer tools");
        Add("ASNF Techno Lab (M. Nabil Irza Prawira) & Google AI Studio (Gemini)", "ASNF Techno Lab (M. Nabil Irza Prawira) & Google AI Studio (Gemini)");
        Add("MODE VANILLA TOTAL - SIAP TESTING", "FULL VANILLA MODE - READY TO TEST");
        Add("VANILLA GAME BERSIH - SIAP TESTING", "CLEAN VANILLA GAME - READY TO TEST");
        Add("MODDED BUILD - SEMUA KOMPONEN COCOK", "MODDED BUILD - ALL COMPONENTS MATCH");
        Add("AKTIF", "Enabled");
        Add("NONAKTIF", "Disabled");
        Add("COCOK", "Compatible");
        Add("TERBLOKIR", "Blocked");
        Add("CEK VERSI", "Check Version");
        Add("ASI LOADER", "ASI LOADER");
        Add("CORE HOOK", "CORE HOOK");
        Add("MOD LOADER", "MOD LOADER");
        Add("SHVDN CORE", "SHVDN CORE");
        Add("MOD ASI", "ASI MOD");
        Add("RPF ARCHIVE", "RPF ARCHIVE");
        Add("SCRIPT", "SCRIPT");
        Add("Core ASI Loader DLL", "Core ASI Loader DLL");
        Add("Wajib untuk memuat folder mods/", "Required to load the mods folder");
        Add("Versi", "Version");
        Add("Folder sudah bersih! Tidak ada file log sisa testing.", "The folder is already clean. No test logs were found.");
        Add("Paket berhasil dipasang.", "Package installed successfully.");
        Add("Mencari...", "Searching...");
        Add("Bahasa Indonesia", "Bahasa Indonesia");
        Add("Language", "Language");
        Add("GTA V Legacy CORE FILE CHECK", "GTA V LEGACY CORE FILE CHECK");
        Add("PEMERIKSAAN FILE INTI GTA V LEGACY", "GTA V LEGACY CORE FILE CHECK");
        Add("Hanya memeriksa keberadaan dan ukuran dasar; tidak memverifikasi isi file atau checksum resmi.", "Checks file presence and basic size only; it does not verify file contents or official checksums.");
        Add("Pemeriksaan baca-saja; tidak mengubah file game.", "Read-only check; does not modify game files.");

        TranslationKeys = Translations.Keys.OrderByDescending(key => key.Length).ToArray();
    }

    public static AppLanguage LoadLanguagePreference()
    {
        string path = GetLanguagePreferencePath();
        if (!File.Exists(path)) return AppLanguage.Indonesian;

        string value = File.ReadAllText(path).Trim();
        return value switch
        {
            "id" => AppLanguage.Indonesian,
            "en" => AppLanguage.English,
            _ => throw new InvalidDataException("Pilihan bahasa tersimpan tidak dikenal.")
        };
    }

    public static void SaveLanguagePreference(AppLanguage language)
    {
        string path = GetLanguagePreferencePath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, language == AppLanguage.English ? "en" : "id");
    }

    public static void SetLanguage(AppLanguage language) => CurrentLanguage = language;

    public static void AttachAndApply(DependencyObject root)
    {
        AttachAndApplyNode(root);
    }

    public static string TranslateText(string? value)
    {
        if (string.IsNullOrEmpty(value)) return value ?? "";
        if (Translations.TryGetValue(value, out Translation? exact))
            return CurrentLanguage == AppLanguage.English ? exact.English : exact.Indonesian;

        string translated = value;
        foreach (string key in TranslationKeys)
        {
            if (!translated.Contains(key, StringComparison.Ordinal)) continue;
            Translation entry = Translations[key];
            string replacement = CurrentLanguage == AppLanguage.English ? entry.English : entry.Indonesian;
            translated = translated.Replace(key, replacement, StringComparison.Ordinal);
        }
        return translated;
    }

    private static string GetLanguagePreferencePath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "APEX-V_Launcher", "ui-language.txt");

    private static void Add(string indonesian, string english, params string[] aliases)
    {
        var translation = new Translation(indonesian, english);
        Translations[indonesian] = translation;
        Translations[english] = translation;
        foreach (string alias in aliases)
            Translations[alias] = translation;
    }

    private static void AttachAndApplyNode(DependencyObject element)
    {
        foreach (DependencyProperty property in GetLocalizableProperties(element))
        {
            Observe(element, property);
            Apply(element, property);
        }

        if (element is Visual or Visual3D)
        {
            int childCount = VisualTreeHelper.GetChildrenCount(element);
            for (int i = 0; i < childCount; i++)
                AttachAndApplyNode(VisualTreeHelper.GetChild(element, i));
        }
    }

    private static IEnumerable<DependencyProperty> GetLocalizableProperties(DependencyObject element)
    {
        if (element is TextBlock)
            yield return TextBlock.TextProperty;
        if (element is TextBox { IsReadOnly: true })
            yield return TextBox.TextProperty;
        if (element is ContentControl)
            yield return ContentControl.ContentProperty;
        if (element is HeaderedContentControl)
            yield return HeaderedContentControl.HeaderProperty;
        if (element is HeaderedItemsControl)
            yield return HeaderedItemsControl.HeaderProperty;
        if (element is FrameworkElement)
            yield return FrameworkElement.ToolTipProperty;
        if (element is Window)
            yield return Window.TitleProperty;
    }

    private static void Observe(DependencyObject element, DependencyProperty property)
    {
        if (Observed.GetValue(element, static _ => new ObservedProperties()).Properties.Contains(property)) return;
        if (BindingOperations.IsDataBound(element, property)) return;

        DependencyPropertyDescriptor? descriptor = DependencyPropertyDescriptor.FromProperty(property, element.GetType());
        if (descriptor == null) return;

        Observed.GetValue(element, static _ => new ObservedProperties()).Properties.Add(property);
        descriptor.AddValueChanged(element, (_, _) =>
        {
            if (!_isApplying) Apply(element, property);
        });
    }

    private static void Apply(DependencyObject element, DependencyProperty property)
    {
        if (BindingOperations.IsDataBound(element, property)) return;
        if (element.GetValue(property) is not string value) return;

        string translated = TranslateText(value);
        if (translated.Equals(value, StringComparison.Ordinal)) return;

        try
        {
            _isApplying = true;
            element.SetValue(property, translated);
        }
        finally
        {
            _isApplying = false;
        }
    }
}

public sealed class LocalizedTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        value is string text ? LocalizationService.TranslateText(text) : value;

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        Binding.DoNothing;
}

public static class LocalizedMessageBox
{
    public static MessageBoxResult Show(
        string message,
        string? caption = null,
        MessageBoxButton button = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.None) =>
        System.Windows.MessageBox.Show(
            LocalizationService.TranslateText(message),
            LocalizationService.TranslateText(caption ?? "APEX-V"),
            button,
            icon);
}
