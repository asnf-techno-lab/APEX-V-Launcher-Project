using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using CodeWalker.GameFiles;

namespace ApexVLauncher;

public class RpfNodeItem
{
    public string Name { get; set; } = "";
    public string FullPath { get; set; } = "";
    public bool IsDirectory { get; set; }
    public string TypeBadge => IsDirectory ? "DIR" : Path.GetExtension(Name).TrimStart('.').ToUpperInvariant();
    public string SizeText { get; set; } = "";
}

public class OivPreviewInfo
{
    public string PackagePath { get; set; } = "";
    public string PackageId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    public string TargetGame { get; set; } = "";
    public List<string> Operations { get; } = new();
    public bool IsValidForGtaV => TargetGame.Equals("Five", StringComparison.OrdinalIgnoreCase);
}

public class OivInstallRecord
{
    public string Id { get; set; } = "";
    public string PackageName { get; set; } = "";
    public string InstalledAt { get; set; } = "";
    public string BackupFolder { get; set; } = "";
    public List<string> AddedFiles { get; set; } = new();
    public List<string> ModifiedFiles { get; set; } = new();
}

public sealed record GameConfigValidationResult(bool IsValid, string RootElement, int InitDataItems, string? ErrorMessage);
public sealed record GameConfigDocument(string XmlText, bool IsFromMods, string ArchivePath);
public sealed record GameConfigArchiveInspection(
    string ArchivePath,
    bool ArchiveExists,
    bool EntryFound,
    GameConfigValidationResult? Validation,
    GameConfigDocument? Document);
public sealed record GameConfigInspection(
    string GameVersion,
    GameConfigArchiveInspection Original,
    GameConfigArchiveInspection Mods,
    IReadOnlyList<string> LooseConfigPaths,
    GameConfigDocument? ActiveDocument);
public sealed record GameConfigBackupItem(string DisplayName, string FullPath);
public sealed record GameConfigSaveResult(string ArchivePath, string OriginalBackupPath, string PreviousBackupPath);

public class OpenIvEngine
{
    public string BaseDir { get; }
    public string ModsDir => Path.Combine(BaseDir, "mods");
    public string BackupRoot => Path.Combine(BaseDir, "APEX-V_OIV_Backups");
    public string RpfBackupRoot => Path.Combine(BackupRoot, "RPF");
    public string GameConfigBackupRoot => Path.Combine(BaseDir, "APEX-V_GameConfigBackups");
    public string DlcBackupRoot => Path.Combine(BaseDir, "APEX-V_DLC_Backups");

    private bool _keysLoaded;
    private RpfFile? _currentRpf;
    private const int MaxGameConfigCharacters = 16_777_216;

    public OpenIvEngine(string baseDir)
    {
        BaseDir = Path.GetFullPath(baseDir).TrimEnd('\\');
        if (BaseDir.Length == 2 && BaseDir[1] == ':') BaseDir += "\\";
    }

    public (bool Ok, string Msg) EnsureKeysLoaded()
    {
        if (_keysLoaded && HasRequiredKeys(out string currentKeyState))
            return (true, $"Encryption keys GTA V Legacy aktif ({currentKeyState}).");

        _keysLoaded = false;
        try
        {
            string gameExe = Path.Combine(BaseDir, "GTA5.exe");
            if (!File.Exists(gameExe))
                return (false, "GTA5.exe (Legacy) tidak ditemukan di folder ini untuk memuat keys.");

            GTA5Keys.LoadFromPath(BaseDir);
            string version = FileVersionInfo.GetVersionInfo(gameExe).FileVersion ?? "Unknown";
            if (!HasRequiredKeys(out string keyState))
                return (false, $"CodeWalker gagal memuat encryption keys untuk GTA V v{version}: {keyState}");

            _keysLoaded = true;
            return (true, $"Encryption keys GTA V v{version} berhasil dimuat ({keyState}).");
        }
        catch (Exception ex)
        {
            _keysLoaded = false;
            string version = GetGameVersionText();
            return (false, $"Gagal memuat encryption keys GTA V v{version} melalui CodeWalker: {ex.Message}");
        }
    }

    public string EnsureModsCopy(string relativeArchivePath)
    {
        string cleanRel = NormalizeRelativePath(relativeArchivePath);
        string modPath = GetContainedPath(ModsDir, cleanRel);
        if (File.Exists(modPath)) return modPath;

        string origPath = GetContainedPath(BaseDir, cleanRel);
        if (!File.Exists(origPath))
            throw new FileNotFoundException($"Arsip asli tidak ditemukan: {origPath}");

        Directory.CreateDirectory(Path.GetDirectoryName(modPath)!);
        File.Copy(origPath, modPath, false);
        return modPath;
    }

    public List<RpfNodeItem> OpenRpfArchive(string fullRpfPath, string subDirPath = "")
    {
        var (ok, msg) = EnsureKeysLoaded();
        if (!ok) throw new InvalidOperationException(msg);

        string fullPath = Path.GetFullPath(fullRpfPath);
        string rel = Path.GetRelativePath(BaseDir, fullPath);
        var archive = new RpfFile(fullPath, rel);
        try
        {
            archive.ScanStructure(null, null);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"CodeWalker gagal memindai arsip RPF '{fullPath}'. Periksa format/enkripsi arsip. {GetKeyStateText()}", ex);
        }
        if (archive.Root == null)
            throw new InvalidDataException($"CodeWalker tidak menemukan root struktur pada arsip RPF '{fullPath}'. Periksa format/enkripsi arsip. {GetKeyStateText()}");

        _currentRpf = archive;
        return ListDirectoryEntries(subDirPath);
    }

    public List<RpfNodeItem> ListDirectoryEntries(string subDirPath, string searchFilter = "")
    {
        var items = new List<RpfNodeItem>();
        if (_currentRpf?.Root == null) return items;

        if (!string.IsNullOrWhiteSpace(searchFilter))
        {
            CollectSearchResults(_currentRpf.Root, "", searchFilter.Trim(), items);
            return items.Take(200).ToList();
        }

        RpfDirectoryEntry? dir = FindDirectory(_currentRpf.Root, subDirPath);
        if (dir == null) return items;

        if (!string.IsNullOrEmpty(subDirPath))
        {
            string parent = subDirPath.Contains('\\') ? subDirPath[..subDirPath.LastIndexOf('\\')] : "";
            items.Add(new RpfNodeItem { Name = ".. (Kembali)", FullPath = parent, IsDirectory = true, SizeText = "PARENT" });
        }

        if (dir.Directories != null)
        {
            foreach (var d in dir.Directories.OrderBy(x => x.Name))
            {
                string fp = string.IsNullOrEmpty(subDirPath) ? d.Name : $"{subDirPath}\\{d.Name}";
                items.Add(new RpfNodeItem { Name = d.Name, FullPath = fp, IsDirectory = true, SizeText = "FOLDER" });
            }
        }
        if (dir.Files != null)
        {
            foreach (var f in dir.Files.OrderBy(x => x.Name))
            {
                string fp = string.IsNullOrEmpty(subDirPath) ? f.Name : $"{subDirPath}\\{f.Name}";
                items.Add(new RpfNodeItem { Name = f.Name, FullPath = fp, IsDirectory = false, SizeText = $"{f.FileSize / 1024.0:0.1} KB" });
            }
        }
        return items;
    }

    private static void CollectSearchResults(RpfDirectoryEntry dir, string prefix, string filter, List<RpfNodeItem> results)
    {
        if (dir.Files != null)
        {
            foreach (var f in dir.Files)
            {
                if (f.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                {
                    string fp = string.IsNullOrEmpty(prefix) ? f.Name : $"{prefix}\\{f.Name}";
                    results.Add(new RpfNodeItem { Name = fp, FullPath = fp, IsDirectory = false, SizeText = $"{f.FileSize / 1024.0:0.1} KB" });
                }
            }
        }
        if (dir.Directories != null)
        {
            foreach (var d in dir.Directories)
                CollectSearchResults(d, string.IsNullOrEmpty(prefix) ? d.Name : $"{prefix}\\{d.Name}", filter, results);
        }
    }

    public byte[] ExtractEntryBytes(RpfFileEntry entry)
    {
        if (_currentRpf == null && entry.File == null)
            throw new InvalidOperationException("Belum ada arsip RPF pemilik entry yang terbuka.");
        return ExtractEntryBytes(_currentRpf, entry);
    }

    public byte[] ExtractEntryBytes(string entryPath)
    {
        RpfFile archive = _currentRpf
            ?? throw new InvalidOperationException("Belum ada arsip RPF yang terbuka.");
        RpfFileEntry entry = FindFileEntry(archive.Root, entryPath);
        return ExtractEntryBytes(archive, entry);
    }

    private static byte[] ExtractEntryBytes(RpfFile? fallbackArchive, RpfFileEntry entry)
    {
        RpfFile? ownerArchive = entry.File;
        RpfFile? archive = ownerArchive ?? fallbackArchive;
        if (archive == null)
            throw new InvalidOperationException($"CodeWalker tidak memiliki arsip untuk entry '{entry.Name}'.");

        byte[]? data;
        try
        {
            data = ownerArchive?.ExtractFile(entry) ?? fallbackArchive?.ExtractFile(entry);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException(
                $"CodeWalker gagal mendekompresi '{entry.Name}' dari '{archive.FilePath}' (enkripsi {archive.Encryption}; {GetKeyStateText()}).",
                ex);
        }

        if (data == null || data.Length == 0)
            throw new InvalidDataException(
                $"CodeWalker tidak menghasilkan data untuk '{entry.Name}' dari '{archive.FilePath}' (enkripsi {archive.Encryption}; {GetKeyStateText()}). " +
                "Periksa PC_AES_KEY/PC_NG_KEYS, struktur RPF, dan kompresi entry.");

        return data;
    }

    private static bool HasRequiredKeys(out string status)
    {
        byte[]? aesKey = GTA5Keys.PC_AES_KEY;
        byte[][]? ngKeys = GTA5Keys.PC_NG_KEYS;
        int availableNgKeys = ngKeys?.Count(key => key is { Length: > 0 }) ?? 0;
        bool hasAesKey = aesKey is { Length: > 0 };
        bool hasNgKeys = availableNgKeys > 0;
        status = $"PC_AES_KEY={(hasAesKey ? $"{aesKey!.Length} bytes" : "missing")}, PC_NG_KEYS={availableNgKeys}";
        return hasAesKey && hasNgKeys;
    }

    private static string GetKeyStateText()
    {
        HasRequiredKeys(out string status);
        return status;
    }

    private string GetGameVersionText()
    {
        try
        {
            return FileVersionInfo.GetVersionInfo(Path.Combine(BaseDir, "GTA5.exe")).FileVersion ?? "Unknown";
        }
        catch
        {
            return "Unknown";
        }
    }

    public string ImportFileToCurrentRpf(string targetDirInRpf, string sourceFilePath, string? targetFileName = null)
    {
        if (_currentRpf?.Root == null) throw new InvalidOperationException("Belum ada RPF terbuka.");

        var dir = FindDirectory(_currentRpf.Root, targetDirInRpf)
            ?? throw new DirectoryNotFoundException($"Direktori tidak ditemukan di RPF: {targetDirInRpf}");
        byte[] data = File.ReadAllBytes(sourceFilePath);
        string name = Path.GetFileName(targetFileName ?? sourceFilePath);
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidDataException("Nama file tujuan di dalam RPF tidak valid.");

        var existing = dir.Files?.FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return BackupAndSaveRpf(_currentRpf, () =>
        {
            if (existing != null) RpfFile.DeleteEntry(existing);
            CreateFileInRpf(dir, name, data);
        });
    }

    public string SaveTextEntry(RpfFileEntry entry, string text)
    {
        if (entry == null) throw new ArgumentNullException(nameof(entry));
        if (_currentRpf?.Root == null) throw new InvalidOperationException("Belum ada arsip RPF yang terbuka.");
        if (entry.File != null && !ReferenceEquals(entry.File, _currentRpf))
            throw new InvalidOperationException("Entry yang dipilih bukan bagian dari arsip RPF yang sedang terbuka.");

        RpfDirectoryEntry directory = FindEntryDirectory(_currentRpf.Root, entry)
            ?? throw new DirectoryNotFoundException($"Direktori entry '{entry.Name}' tidak ditemukan.");
        byte[] data = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
        return BackupAndSaveRpf(_currentRpf, () =>
        {
            RpfFile.DeleteEntry(entry);
            CreateFileInRpf(directory, entry.Name, data);
        });
    }

    public string SaveTextEntry(string entryPath, string text)
    {
        RpfFile archive = _currentRpf
            ?? throw new InvalidOperationException("Belum ada arsip RPF yang terbuka.");
        return SaveTextEntry(FindFileEntry(archive.Root, entryPath), text);
    }

    public string DeleteEntryFromCurrentRpf(RpfEntry entry)
    {
        if (entry == null) throw new ArgumentNullException(nameof(entry));
        if (_currentRpf?.Root == null) throw new InvalidOperationException("Belum ada RPF yang berhasil dipindai.");
        if (entry.File != null && !ReferenceEquals(entry.File, _currentRpf))
            throw new InvalidOperationException("Entry yang dipilih bukan bagian dari arsip RPF yang sedang terbuka.");
        return BackupAndSaveRpf(_currentRpf, () => RpfFile.DeleteEntry(entry));
    }

    public string DeleteEntryFromCurrentRpf(string entryPath)
    {
        RpfFile archive = _currentRpf
            ?? throw new InvalidOperationException("Belum ada arsip RPF yang terbuka.");
        RpfFileEntry entry = FindFileEntry(archive.Root, entryPath);
        return BackupAndSaveRpf(archive, () => RpfFile.DeleteEntry(entry));
    }

    private static RpfFileEntry FindFileEntry(RpfDirectoryEntry? root, string entryPath)
    {
        if (root is null)
            throw new InvalidOperationException("Belum ada arsip RPF yang berhasil dipindai.");

        string normalized = entryPath.Replace('/', '\\').Trim('\\');
        int separator = normalized.LastIndexOf('\\');
        string directoryPath = separator < 0 ? "" : normalized[..separator];
        string fileName = separator < 0 ? normalized : normalized[(separator + 1)..];
        if (string.IsNullOrWhiteSpace(fileName))
            throw new InvalidDataException($"Path entry RPF tidak valid: {entryPath}");

        RpfDirectoryEntry directory = FindDirectory(root, directoryPath)
            ?? throw new DirectoryNotFoundException($"Direktori tidak ditemukan di RPF: {directoryPath}");
        return directory.Files?.FirstOrDefault(file =>
                   file.Name.Equals(fileName, StringComparison.OrdinalIgnoreCase))
               ?? throw new FileNotFoundException($"Entry tidak ditemukan di RPF: {entryPath}");
    }

    private void EnsureWritableGameArchive(RpfFile rpf)
    {
        string full = Path.GetFullPath(rpf.FilePath);
        if (!IsPathWithin(full, BaseDir) ||
            IsPathWithin(full, BackupRoot) ||
            IsPathWithin(full, DlcBackupRoot) ||
            IsPathWithin(full, GameConfigBackupRoot))
            throw new InvalidOperationException("Hanya arsip di dalam folder utama game yang dapat diedit; arsip backup tidak dapat diubah.");
        if (rpf.Encryption == RpfEncryption.NG)
            rpf.Encryption = RpfEncryption.OPEN;
    }

    private string BackupAndSaveRpf(RpfFile rpf, Action edit)
    {
        EnsureWritableGameArchive(rpf);
        string archivePath = Path.GetFullPath(rpf.FilePath);
        Directory.CreateDirectory(RpfBackupRoot);
        string backupPath = Path.Combine(
            RpfBackupRoot,
            $"{Path.GetFileName(archivePath)}.{DateTime.UtcNow:yyyyMMddHHmmssfff}_{Guid.NewGuid():N}.bak");
        File.Copy(archivePath, backupPath, false);

        try
        {
            edit();
            RpfFile.Defragment(rpf, null, false);
            return backupPath;
        }
        catch (Exception editException)
        {
            try
            {
                File.Copy(backupPath, archivePath, true);
            }
            catch (Exception restoreException)
            {
                throw new AggregateException(
                    $"Perubahan arsip gagal dan pemulihan otomatis juga gagal. Backup tersedia di: {backupPath}",
                    editException,
                    restoreException);
            }

            throw new InvalidOperationException(
                $"Perubahan arsip gagal; file original telah dipulihkan. Backup tersedia di: {backupPath}",
                editException);
        }
    }

    private static RpfDirectoryEntry? FindEntryDirectory(RpfDirectoryEntry directory, RpfEntry target)
    {
        if (directory.Files != null)
        {
            foreach (RpfFileEntry file in directory.Files)
            {
                if (ReferenceEquals(file, target))
                    return directory;
            }
        }

        if (directory.Directories != null)
        {
            foreach (RpfDirectoryEntry child in directory.Directories)
            {
                RpfDirectoryEntry? found = FindEntryDirectory(child, target);
                if (found != null) return found;
            }
        }
        return null;
    }

    private static RpfDirectoryEntry? FindDirectory(RpfDirectoryEntry root, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return root;
        RpfDirectoryEntry? cur = root;
        foreach (string part in path.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            cur = cur?.Directories?.FirstOrDefault(d => d.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (cur == null) return null;
        }
        return cur;
    }

    public (bool Ok, string Msg) InstallAddonDlc(string droppedPath)
    {
        string? extractionRoot = null;
        (bool Ok, string Msg) result;
        try
        {
            if (File.Exists(droppedPath) && IsSupportedAddonArchive(Path.GetExtension(droppedPath)))
            {
                var (keysLoaded, keyMessage) = EnsureKeysLoaded();
                if (!keysLoaded)
                {
                    result = (false, keyMessage);
                }
                else
                {
                    extractionRoot = Path.Combine(
                        Path.GetTempPath(),
                        "APEX-V",
                        "AddonDlc",
                        Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(extractionRoot);
                    string dlcArchive = ExtractAddonArchive(droppedPath, extractionRoot);
                    result = InstallAddonDlcFromSource(
                        dlcArchive,
                        GetAddonSourceFolderName(dlcArchive, extractionRoot),
                        isExtractedArchive: true);
                }
            }
            else
            {
                result = InstallAddonDlcFromSource(droppedPath, null);
            }
        }
        catch (Exception ex)
        {
            result = (false, $"Gagal menyiapkan add-on DLC: {ex.Message}");
        }

        if (extractionRoot is not null && Directory.Exists(extractionRoot))
        {
            try
            {
                Directory.Delete(extractionRoot, recursive: true);
            }
            catch (Exception cleanupException) when (
                cleanupException is IOException or UnauthorizedAccessException)
            {
                result.Msg += $"\nPeringatan: folder ekstraksi sementara belum dapat dibersihkan: {cleanupException.Message}";
            }
        }

        return result;
    }

    private (bool Ok, string Msg) InstallAddonDlcFromSource(
        string droppedPath,
        string? dlcNameHint,
        bool isExtractedArchive = false)
    {
        try
        {
            var (ok, keyMsg) = EnsureKeysLoaded();
            if (!ok) return (false, keyMsg);

            string? dlcRpfSource = null;
            string? sourceFolderName = dlcNameHint;

            if (File.Exists(droppedPath) && droppedPath.EndsWith(".rpf", StringComparison.OrdinalIgnoreCase))
            {
                dlcRpfSource = droppedPath;
                if (!isExtractedArchive)
                    sourceFolderName ??= GetAddonSourceFolderName(droppedPath);
            }
            else if (Directory.Exists(droppedPath))
            {
                string[] rpfFiles = Directory.EnumerateFiles(
                        droppedPath,
                        "dlc.rpf",
                        new EnumerationOptions
                        {
                            RecurseSubdirectories = true,
                            AttributesToSkip = FileAttributes.ReparsePoint,
                            IgnoreInaccessible = false
                        })
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if (rpfFiles.Length > 1)
                    return (false, $"Folder berisi {rpfFiles.Length} file dlc.rpf. Pilih folder satu DLC saja.");
                dlcRpfSource = rpfFiles.FirstOrDefault();
                if (dlcRpfSource is not null)
                    sourceFolderName ??= GetAddonSourceFolderName(dlcRpfSource);
            }
            else
            {
                return (false, "File/folder yang dipilih bukan dlc.rpf.");
            }

            if (string.IsNullOrEmpty(dlcRpfSource)) return (false, "Tidak ditemukan dlc.rpf di folder tersebut.");
            (string packageFolderName, string deviceName) = ReadAddonDlcIdentity(dlcRpfSource);
            string dlcName = ResolveAddonPackFolderName(sourceFolderName, packageFolderName);

            string destDir = Path.Combine(ModsDir, "update", "x64", "dlcpacks", dlcName);
            Directory.CreateDirectory(destDir);
            string destinationPath = Path.Combine(destDir, "dlc.rpf");
            string temporaryPath = destinationPath + $".{Guid.NewGuid():N}.tmp";
            bool hadDestination = File.Exists(destinationPath);
            bool hadModsUpdateArchive = File.Exists(Path.Combine(ModsDir, "update", "update.rpf"));
            string? existingDlcBackup = null;
            string? existingUpdateRpfBackup = null;
            if (hadDestination)
            {
                string backupDir = GetContainedPath(
                    DlcBackupRoot,
                    $"{dlcName}_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}");
                Directory.CreateDirectory(backupDir);
                existingDlcBackup = Path.Combine(backupDir, "dlc.rpf");
                File.Copy(destinationPath, existingDlcBackup, false);
            }
            if (hadModsUpdateArchive)
            {
                string backupDir = GetContainedPath(
                    DlcBackupRoot,
                    $"update_rpf_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}");
                Directory.CreateDirectory(backupDir);
                existingUpdateRpfBackup = Path.Combine(backupDir, "update.rpf");
                File.Copy(Path.Combine(ModsDir, "update", "update.rpf"), existingUpdateRpfBackup, false);
            }

            string updateRpfMods = Path.Combine(ModsDir, "update", "update.rpf");
            try
            {
                updateRpfMods = EnsureModsCopy(@"update\update.rpf");
                File.Copy(dlcRpfSource, temporaryPath, false);
                if (new FileInfo(temporaryPath).Length == 0)
                    throw new InvalidDataException("File dlc.rpf sumber kosong.");
                File.Move(temporaryPath, destinationPath, hadDestination);
                bool registered = AddDlcToUpdateRpf(updateRpfMods, dlcName);

                string backupNote = existingDlcBackup == null ? "" : $"\nDLC sebelumnya di-backup ke: {existingDlcBackup}";
                if (existingUpdateRpfBackup != null)
                    backupNote += $"\nupdate.rpf sebelumnya di-backup ke: {existingUpdateRpfBackup}";
                return (true, $"Add-On DLC '{dlcName}' (deviceName: '{deviceName}') terpasang.\nLokasi: mods\\update\\x64\\dlcpacks\\{dlcName}\\dlc.rpf\ndlclist.xml: {(registered ? "Didaftarkan otomatis" : "Sudah ada")}{backupNote}");
            }
            catch (Exception installException)
            {
                var rollbackErrors = new List<string>();
                void TryRollback(string operation, Action rollback)
                {
                    try { rollback(); }
                    catch (Exception rollbackException) { rollbackErrors.Add($"{operation}: {rollbackException.Message}"); }
                }

                TryRollback("hapus file sementara", () =>
                {
                    if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
                });
                TryRollback("pulihkan DLC sebelumnya", () =>
                {
                    if (hadDestination && existingDlcBackup != null)
                        File.Copy(existingDlcBackup, destinationPath, true);
                    else if (File.Exists(destinationPath))
                        File.Delete(destinationPath);
                });
                TryRollback("pulihkan update.rpf", () =>
                {
                    if (existingUpdateRpfBackup != null)
                        File.Copy(existingUpdateRpfBackup, updateRpfMods, true);
                    if (!hadModsUpdateArchive && File.Exists(updateRpfMods))
                        File.Delete(updateRpfMods);
                });
                TryRollback("bersihkan folder DLC kosong", () =>
                {
                    if (Directory.Exists(destDir) && !Directory.EnumerateFileSystemEntries(destDir).Any())
                        Directory.Delete(destDir);
                });

                if (rollbackErrors.Count > 0)
                    throw new InvalidOperationException(
                        $"Install gagal: {installException.Message} Rollback tidak lengkap: {string.Join(" | ", rollbackErrors)}",
                        installException);
                throw new InvalidOperationException($"Install gagal dan perubahan parsial dibatalkan: {installException.Message}", installException);
            }
        }
        catch (Exception ex)
        {
            return (false, $"Gagal pasang Add-on DLC: {ex.Message}");
        }
    }

    private static bool IsSupportedAddonArchive(string extension) =>
        extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".rar", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".7z", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".tar", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".gz", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".bz2", StringComparison.OrdinalIgnoreCase);

    internal static string? GetAddonSourceFolderName(string rpfPath, string? extractionRoot = null)
    {
        string? sourceDirectory = Path.GetDirectoryName(rpfPath);
        if (sourceDirectory is null)
            return null;

        string fullSourceDirectory = Path.GetFullPath(sourceDirectory);
        if (extractionRoot is not null &&
            fullSourceDirectory.Equals(Path.GetFullPath(extractionRoot), StringComparison.OrdinalIgnoreCase))
            return null;

        string folderName = Path.GetFileName(fullSourceDirectory.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar));
        return folderName.ToLowerInvariant() is
            "desktop" or "downloads" or "documents" or "onedrive" or
            "dlc" or "dlcpacks" or "mods" or "update" or "x64" or "vehicles"
            ? null
            : folderName;
    }

    internal static string ExtractAddonArchive(string archivePath, string destinationRoot)
    {
        VehicleResourceScanner.ExtractArchive(
            archivePath,
            destinationRoot,
            progress: null,
            cancellationToken: CancellationToken.None);

        string[] archives = Directory.EnumerateFiles(
                destinationRoot,
                "dlc.rpf",
                new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                    IgnoreInaccessible = false
                })
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return archives.Length switch
        {
            0 => throw new InvalidDataException("Arsip tidak berisi file dlc.rpf."),
            1 => archives[0],
            _ => throw new InvalidDataException(
                $"Arsip berisi {archives.Length} file dlc.rpf. Pisahkan atau pilih folder DLC yang ingin dipasang.")
        };
    }

    internal static (string PackFolderName, string DeviceName) ReadAddonDlcIdentity(string dlcRpfPath)
    {
        var archive = new RpfFile(Path.GetFullPath(dlcRpfPath), Path.GetFileName(dlcRpfPath));
        archive.ScanStructure(null, null);
        RpfDirectoryEntry root = archive.Root
            ?? throw new InvalidDataException("Tidak dapat membaca root dari dlc.rpf.");
        XDocument setup = ReadAddonXmlEntry(archive, root, "setup2.xml");
        XDocument content = ReadAddonXmlEntry(archive, root, "content.xml");
        string deviceName = setup.Root?.Element("deviceName")?.Value.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(deviceName))
            throw new InvalidDataException("setup2.xml tidak mendefinisikan deviceName DLC.");

        string[] contentDevices = content.Descendants()
            .Where(element => element.Name.LocalName.Equals("filename", StringComparison.OrdinalIgnoreCase))
            .Select(element => GetVirtualDeviceName(element.Value))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray()!;
        if (contentDevices.Length > 0 &&
            !contentDevices.Contains(deviceName, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException(
                $"Identitas DLC tidak konsisten: setup2.xml memakai '{deviceName}', tetapi content.xml memakai '{string.Join(", ", contentDevices)}'.");

        string packFolderName = deviceName.StartsWith("dlc_", StringComparison.OrdinalIgnoreCase)
            ? deviceName[4..]
            : deviceName;
        return (ValidateAddonPackFolderName(packFolderName), deviceName);
    }

    internal static string ResolveAddonPackFolderName(string? sourceFolderName, string packageFolderName)
    {
        string expectedName = ValidateAddonPackFolderName(packageFolderName);
        if (string.IsNullOrWhiteSpace(sourceFolderName))
            return expectedName;

        string archiveFolderName = ValidateAddonPackFolderName(sourceFolderName);
        if (!archiveFolderName.Equals(expectedName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                $"Nama folder paket '{archiveFolderName}' tidak cocok dengan identitas internal dlc.rpf '{expectedName}'. " +
                "Pemasangan dibatalkan agar nama dlcpacks dan referensi content.xml tidak berbeda.");
        return archiveFolderName;
    }

    private static XDocument ReadAddonXmlEntry(RpfFile archive, RpfDirectoryEntry root, string fileName)
    {
        RpfFileEntry entry = root.Files?.FirstOrDefault(file =>
            file.Name.Equals(fileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"File {fileName} tidak ditemukan di root dlc.rpf.");
        return XDocument.Parse(Encoding.UTF8.GetString(ExtractEntryBytes(archive, entry)));
    }

    private static string? GetVirtualDeviceName(string fileName)
    {
        string value = fileName.Trim();
        int slash = value.IndexOf(":/", StringComparison.Ordinal);
        int backslash = value.IndexOf(":\\", StringComparison.Ordinal);
        int separator = slash < 0 ? backslash : backslash < 0 ? slash : Math.Min(slash, backslash);
        return separator > 0 ? value[..separator] : null;
    }

    private static string ValidateAddonPackFolderName(string rawName)
    {
        string name = rawName.Trim();
        if (name.Length is 0 or > 48 ||
            name.Any(character => !((character >= 'a' && character <= 'z') ||
                (character >= 'A' && character <= 'Z') ||
                (character >= '0' && character <= '9') ||
                character is '_' or '-')))
            throw new InvalidDataException(
                "Nama DLC hanya boleh berisi huruf ASCII, angka, garis bawah, atau tanda hubung (maksimal 48 karakter).");
        return name;
    }

    public VehicleDlcOperationResult BuildVehicleAddonDlc(
        VehicleDlcScanResult scan,
        string rawDlcName,
        string? spawnNameOverride,
        bool autoInstall,
        bool autoRegister,
        string outputRoot,
        VehicleDlcBuildOptions options,
        IProgress<VehicleDlcProgress>? progress = null,
        CancellationToken cancellationToken = default,
        bool installToGameRoot = false)
    {
        string? temporaryPath = null;
        try
        {
            string dlcName = ValidateDlcPackName(rawDlcName);
            if (autoRegister && !autoInstall)
                throw new InvalidOperationException("Registrasi otomatis memerlukan opsi Auto-Install.");
            if (installToGameRoot && !autoInstall)
                throw new InvalidOperationException("Pemasangan ke root game memerlukan opsi Auto-Install.");

            if (autoRegister)
            {
                var (keysLoaded, keyMessage) = EnsureKeysLoaded();
                if (!keysLoaded)
                    throw new InvalidOperationException(keyMessage);
            }

            int order;
            if (autoRegister)
            {
                order = GetNextDlcOrder(progress);
            }
            else
            {
                var (keysLoaded, _) = EnsureKeysLoaded();
                order = keysLoaded ? GetNextDlcOrder(progress) : Math.Max(1, options.Order);
                if (!keysLoaded)
                    progress?.Report(new VehicleDlcProgress(
                        "Order",
                        "Urutan DLC tidak dapat dihitung tanpa folder GTA V Legacy dan key yang valid; menggunakan urutan default."));
            }
            VehicleDlcBuildOptions effectiveOptions = options with { Order = order };
            string installRoot = installToGameRoot ? BaseDir : ModsDir;
            string destinationDirectory = autoInstall
                ? GetContainedPath(installRoot, Path.Combine("update", "x64", "dlcpacks", dlcName))
                : GetContainedPath(outputRoot, dlcName);
            Directory.CreateDirectory(destinationDirectory);

            string destinationPath = Path.Combine(destinationDirectory, "dlc.rpf");
            temporaryPath = destinationPath + $".{Guid.NewGuid():N}.tmp";
            VehicleDlcBuildResult build = VehicleDlcBuilder.CreateArchive(
                scan,
                temporaryPath,
                dlcName,
                spawnNameOverride,
                effectiveOptions,
                progress,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            if (!autoInstall)
            {
                string? previousArchiveBackup = null;
                if (File.Exists(destinationPath))
                {
                    previousArchiveBackup = destinationPath +
                        $".{DateTime.UtcNow:yyyyMMddHHmmssfff}.bak";
                    File.Copy(destinationPath, previousArchiveBackup, false);
                }
                File.Move(temporaryPath, destinationPath, overwrite: File.Exists(destinationPath));
                temporaryPath = null;
                string spawnSummary = build.SpawnModelNames.Count == 0
                    ? "Tidak ada spawn name yang terbaca."
                    : $"Spawn name: {string.Join(", ", build.SpawnModelNames)}";
                return new VehicleDlcOperationResult(
                    true,
                    $"DLC '{dlcName}' berhasil dibuat.\n{spawnSummary}\n" +
                    $"Model: {build.ModelFileCount} | Tekstur: {build.TextureFileCount} | Audio: {build.AudioFileCount} | Metadata: {build.MetadataFileCount}\n" +
                    $"Lokasi: {destinationPath}" +
                    (previousArchiveBackup is null ? "" : $"\nArsip sebelumnya: {previousArchiveBackup}"),
                    destinationPath,
                    build.SpawnModelNames);
            }

            string updateRpfPath = Path.Combine(installRoot, "update", "update.rpf");
            bool hadDestination = File.Exists(destinationPath);
            bool hadUpdateArchive = File.Exists(updateRpfPath);
            string recordId = $"{DateTime.UtcNow:yyyyMMddHHmmssfff}_{Guid.NewGuid():N}";
            string backupDirectory = GetContainedPath(DlcBackupRoot, recordId);
            string? dlcBackupPath = null;
            string? updateRpfBackupPath = null;
            bool createdUpdateArchive = false;
            bool registered = false;
            bool destinationReplaced = false;
            bool dlcBackupCreated = false;
            bool updateRpfBackupCreated = false;
            try
            {
                Directory.CreateDirectory(backupDirectory);
                if (hadDestination)
                {
                    dlcBackupPath = Path.Combine(backupDirectory, "dlc.rpf");
                    File.Copy(destinationPath, dlcBackupPath, false);
                    dlcBackupCreated = true;
                }
                if (autoRegister && hadUpdateArchive)
                {
                    updateRpfBackupPath = Path.Combine(backupDirectory, "update.rpf");
                    File.Copy(updateRpfPath, updateRpfBackupPath, false);
                    updateRpfBackupCreated = true;
                }

                if (autoRegister)
                {
                    if (!File.Exists(updateRpfPath))
                    {
                        if (installToGameRoot)
                            throw new FileNotFoundException("update\\update.rpf tidak ditemukan di root game.", updateRpfPath);
                        updateRpfPath = EnsureModsCopy(@"update\update.rpf");
                    }
                    createdUpdateArchive = !hadUpdateArchive;
                }

                File.Move(temporaryPath, destinationPath, overwrite: hadDestination);
                temporaryPath = null;
                destinationReplaced = true;
                cancellationToken.ThrowIfCancellationRequested();
                if (autoRegister)
                    registered = AddDlcToUpdateRpf(updateRpfPath, dlcName);
                cancellationToken.ThrowIfCancellationRequested();

                var record = new VehicleDlcInstallRecord
                {
                    Id = recordId,
                    DlcName = dlcName,
                    InstalledAtUtc = DateTime.UtcNow,
                    HadPreviousDlc = hadDestination,
                    HadModsUpdateArchive = installToGameRoot ? false : hadUpdateArchive,
                    RegisteredNewEntry = registered,
                    CreatedModsUpdateArchive = installToGameRoot ? false : createdUpdateArchive,
                    InstalledToGameRoot = installToGameRoot,
                    HadUpdateArchive = hadUpdateArchive,
                    CreatedUpdateArchive = createdUpdateArchive
                };
                WriteVehicleDlcInstallRecord(
                    Path.Combine(backupDirectory, "vehicle_install_record.json"),
                    record);

                string registrationText = autoRegister
                    ? registered ? "ditambahkan ke dlclist.xml" : "sudah terdaftar di dlclist.xml"
                    : "tidak diubah (opsi registrasi nonaktif)";
                progress?.Report(new VehicleDlcProgress("Install", $"DLC '{dlcName}' berhasil dipasang."));
                return new VehicleDlcOperationResult(
                    true,
                    $"DLC '{dlcName}' berhasil dibuat dan dipasang.\n" +
                    $"Spawn name: {(build.SpawnModelNames.Count == 0 ? "(tidak terdeteksi)" : string.Join(", ", build.SpawnModelNames))}\n" +
                    $"Model: {build.ModelFileCount} | Tekstur: {build.TextureFileCount} | Audio: {build.AudioFileCount} | Metadata: {build.MetadataFileCount}\n" +
                    $"Urutan DLC: {order} | dlclist.xml: {registrationText}\n" +
                    $"Lokasi: {destinationPath}\nRollback tersedia pada halaman converter.",
                    destinationPath,
                    build.SpawnModelNames);
            }
            catch (Exception installException)
            {
                var rollbackErrors = new List<string>();
                void TryRollback(string operation, Action rollback)
                {
                    try { rollback(); }
                    catch (Exception rollbackException) { rollbackErrors.Add($"{operation}: {rollbackException.Message}"); }
                }

                TryRollback("hapus arsip sementara", () =>
                {
                    if (temporaryPath is not null && File.Exists(temporaryPath))
                        File.Delete(temporaryPath);
                });
                TryRollback("pulihkan dlc.rpf sebelumnya", () =>
                {
                    if (!destinationReplaced)
                        return;
                    if (hadDestination && dlcBackupCreated && dlcBackupPath is not null)
                        File.Copy(dlcBackupPath, destinationPath, true);
                    else if (File.Exists(destinationPath))
                        File.Delete(destinationPath);
                });
                TryRollback("pulihkan update.rpf", () =>
                {
                    if (updateRpfBackupCreated && updateRpfBackupPath is not null)
                        File.Copy(updateRpfBackupPath, updateRpfPath, true);
                    else if (!hadUpdateArchive && File.Exists(updateRpfPath))
                        File.Delete(updateRpfPath);
                });
                if (rollbackErrors.Count == 0)
                {
                    TryRollback("hapus backup transaksi gagal", () =>
                    {
                        if (Directory.Exists(backupDirectory))
                            Directory.Delete(backupDirectory, recursive: true);
                    });
                }

                if (rollbackErrors.Count > 0)
                    throw new InvalidOperationException(
                        $"Pemasangan gagal: {installException.Message} Rollback tidak lengkap: {string.Join(" | ", rollbackErrors)}",
                        installException);
                if (installException is OperationCanceledException)
                    throw new OperationCanceledException("Konversi dibatalkan; perubahan parsial sudah dipulihkan.", installException);
                throw new InvalidOperationException(
                    $"Pemasangan gagal dan perubahan parsial telah dibatalkan: {installException.Message}",
                    installException);
            }
        }
        catch (OperationCanceledException ex)
        {
            if (temporaryPath is not null && File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception cleanupException) when (
                    cleanupException is IOException or UnauthorizedAccessException)
                {
                    return new VehicleDlcOperationResult(
                        false,
                        $"Konversi dibatalkan: {ex.Message}\nGagal menghapus arsip sementara: {cleanupException.Message}",
                        temporaryPath,
                        Array.Empty<string>());
                }
            }
            return new VehicleDlcOperationResult(false, "Konversi dibatalkan dengan aman.", "", Array.Empty<string>());
        }
        catch (Exception ex)
        {
            if (temporaryPath is not null && File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception cleanupException) when (
                    cleanupException is IOException or UnauthorizedAccessException)
                {
                    return new VehicleDlcOperationResult(
                        false,
                        $"Gagal membuat DLC: {ex.Message}\nGagal menghapus arsip sementara: {cleanupException.Message}",
                        temporaryPath,
                        Array.Empty<string>());
                }
            }
            return new VehicleDlcOperationResult(false, $"Gagal membuat DLC kendaraan: {ex.Message}", "", Array.Empty<string>());
        }
    }

    public IReadOnlyList<VehicleDlcHistoryItem> GetVehicleDlcHistory()
    {
        if (!Directory.Exists(DlcBackupRoot))
            return Array.Empty<VehicleDlcHistoryItem>();

        var records = new List<(VehicleDlcInstallRecord Record, string Folder)>();
        foreach (string folder in Directory.EnumerateDirectories(DlcBackupRoot))
        {
            string recordPath = Path.Combine(folder, "vehicle_install_record.json");
            if (!File.Exists(recordPath))
                continue;
            VehicleDlcInstallRecord record;
            try
            {
                record = JsonSerializer.Deserialize<VehicleDlcInstallRecord>(File.ReadAllText(recordPath))
                    ?? throw new InvalidDataException($"Riwayat DLC kosong: {recordPath}");
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"Riwayat DLC tidak valid: {recordPath}", ex);
            }
            if (!Path.GetFileName(folder).Equals(record.Id, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"ID riwayat DLC tidak cocok dengan folder backup: {recordPath}");
            records.Add((record, folder));
        }

        var latestActive = records
            .Where(item => !item.Record.RolledBack)
            .OrderByDescending(item => item.Record.InstalledAtUtc)
            .FirstOrDefault();
        return records
            .OrderByDescending(item => item.Record.InstalledAtUtc)
            .Select(item =>
            {
                bool canRollback = !item.Record.RolledBack && item.Record.Id == latestActive.Record?.Id;
                string status = item.Record.RolledBack
                    ? "Sudah di-rollback"
                    : canRollback
                        ? "Rollback tersedia"
                        : "Rollback menunggu instalasi terbaru";
                return new VehicleDlcHistoryItem(
                    item.Record.Id,
                    item.Record.DlcName,
                    item.Record.InstalledAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                    canRollback,
                    status);
            })
            .ToArray();
    }

    public (bool Ok, string Message) RollbackVehicleDlc(string recordId)
    {
        string? currentDlcBackup = null;
        string? currentUpdateBackup = null;
        string? temporaryRoot = null;
        try
        {
            if (string.IsNullOrWhiteSpace(recordId) || Path.GetFileName(recordId) != recordId)
                throw new InvalidDataException("ID rollback DLC tidak valid.");
            string recordFolder = GetContainedPath(DlcBackupRoot, recordId);
            string recordPath = Path.Combine(recordFolder, "vehicle_install_record.json");
            if (!File.Exists(recordPath))
                throw new FileNotFoundException("Riwayat rollback DLC tidak ditemukan.", recordPath);
            VehicleDlcInstallRecord record = JsonSerializer.Deserialize<VehicleDlcInstallRecord>(File.ReadAllText(recordPath))
                ?? throw new InvalidDataException("Riwayat rollback DLC kosong.");
            if (!record.Id.Equals(recordId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("ID rollback DLC tidak cocok dengan data backup.");
            record.DlcName = ValidateDlcPackName(record.DlcName);

            VehicleDlcHistoryItem? latest = GetVehicleDlcHistory().FirstOrDefault(item => item.CanRollback);
            if (latest?.Id != recordId)
                throw new InvalidOperationException("Rollback DLC harus dilakukan dari instalasi terbaru ke yang lebih lama agar perubahan dlclist.xml lain tidak tertimpa.");
            if (record.RolledBack)
                throw new InvalidOperationException("DLC ini sudah di-rollback.");

            string installRoot = record.InstalledToGameRoot ? BaseDir : ModsDir;
            bool hadUpdateArchive = record.InstalledToGameRoot
                ? record.HadUpdateArchive
                : record.HadModsUpdateArchive;
            bool createdUpdateArchive = record.InstalledToGameRoot
                ? record.CreatedUpdateArchive
                : record.CreatedModsUpdateArchive;
            string destinationPath = GetContainedPath(
                installRoot,
                Path.Combine("update", "x64", "dlcpacks", record.DlcName, "dlc.rpf"));
            string updateRpfPath = Path.Combine(installRoot, "update", "update.rpf");
            temporaryRoot = Path.Combine(Path.GetTempPath(), "APEX-V", $"rollback_{Guid.NewGuid():N}");
            Directory.CreateDirectory(temporaryRoot);
            if (File.Exists(destinationPath))
            {
                currentDlcBackup = Path.Combine(temporaryRoot, "current_dlc.rpf");
                File.Copy(destinationPath, currentDlcBackup, false);
            }
            if (File.Exists(updateRpfPath))
            {
                currentUpdateBackup = Path.Combine(temporaryRoot, "current_update.rpf");
                File.Copy(updateRpfPath, currentUpdateBackup, false);
            }

            try
            {
                if (record.RegisteredNewEntry)
                {
                    string? previousUpdate = hadUpdateArchive
                        ? Path.Combine(recordFolder, "update.rpf")
                        : null;
                    if (previousUpdate is not null)
                    {
                        if (!File.Exists(previousUpdate))
                            throw new FileNotFoundException("Backup update.rpf untuk rollback tidak ditemukan.", previousUpdate);
                        File.Copy(previousUpdate, updateRpfPath, true);
                    }
                    else if (File.Exists(updateRpfPath))
                    {
                        File.Delete(updateRpfPath);
                    }
                }
                else if (createdUpdateArchive && File.Exists(updateRpfPath))
                {
                    File.Delete(updateRpfPath);
                }

                if (record.HadPreviousDlc)
                {
                    string previousDlc = Path.Combine(recordFolder, "dlc.rpf");
                    if (!File.Exists(previousDlc))
                        throw new FileNotFoundException("Backup dlc.rpf sebelumnya tidak ditemukan.", previousDlc);
                    File.Copy(previousDlc, destinationPath, true);
                }
                else if (File.Exists(destinationPath))
                {
                    File.Delete(destinationPath);
                }

                record.RolledBack = true;
                WriteVehicleDlcInstallRecord(recordPath, record);
                string successMessage =
                    $"Rollback DLC '{record.DlcName}' berhasil. Backup transaksi tetap disimpan di {recordFolder}.";
                if (temporaryRoot is not null && Directory.Exists(temporaryRoot))
                {
                    try
                    {
                        Directory.Delete(temporaryRoot, recursive: true);
                        temporaryRoot = null;
                    }
                    catch (Exception cleanupException)
                    {
                        return (true, $"{successMessage}\nPeringatan: file sementara rollback belum dapat dibersihkan: {cleanupException.Message}");
                    }
                }
                return (true, successMessage);
            }
            catch (Exception rollbackException)
            {
                var recoveryErrors = new List<string>();
                void TryRecover(string operation, Action recovery)
                {
                    try { recovery(); }
                    catch (Exception recoveryException) { recoveryErrors.Add($"{operation}: {recoveryException.Message}"); }
                }

                TryRecover("pulihkan DLC sebelum rollback", () =>
                {
                    if (currentDlcBackup is not null)
                        File.Copy(currentDlcBackup, destinationPath, true);
                    else if (File.Exists(destinationPath))
                        File.Delete(destinationPath);
                });
                TryRecover("pulihkan update.rpf sebelum rollback", () =>
                {
                    if (currentUpdateBackup is not null)
                        File.Copy(currentUpdateBackup, updateRpfPath, true);
                    else if (File.Exists(updateRpfPath))
                        File.Delete(updateRpfPath);
                });
                if (recoveryErrors.Count > 0)
                    throw new InvalidOperationException(
                        $"Rollback gagal: {rollbackException.Message} Pemulihan state sebelum rollback juga gagal: {string.Join(" | ", recoveryErrors)}",
                        rollbackException);
                throw;
            }
        }
        catch (Exception ex)
        {
            string message = $"Gagal rollback DLC: {ex.Message}";
            if (temporaryRoot is not null && Directory.Exists(temporaryRoot))
                message += $"\nSnapshot rollback dipertahankan untuk pemulihan manual: {temporaryRoot}";
            return (false, message);
        }
    }

    public VehicleDlcConflictStatus GetVehicleDlcConflictStatus(string rawDlcName, bool installToGameRoot = false)
    {
        string dlcName;
        try
        {
            dlcName = ValidateDlcPackName(rawDlcName);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentNullException)
        {
            return new VehicleDlcConflictStatus(false, false, ex.Message);
        }

        string installRoot = installToGameRoot ? BaseDir : ModsDir;
        bool folderExists = Directory.Exists(Path.Combine(installRoot, "update", "x64", "dlcpacks", dlcName));
        var (keysLoaded, keyMessage) = EnsureKeysLoaded();
        if (!keysLoaded)
            return new VehicleDlcConflictStatus(folderExists, false,
                $"Folder DLC {(folderExists ? "sudah ada" : "belum ada")}; dlclist.xml belum dapat diperiksa: {keyMessage}");

        try
        {
            string updateRpfPath = Path.Combine(installRoot, "update", "update.rpf");
            if (!File.Exists(updateRpfPath))
                return new VehicleDlcConflictStatus(folderExists, false,
                    $"Folder DLC {(folderExists ? "sudah ada" : "belum ada")}; update.rpf tidak ditemukan.");
            RpfFile archive = new(updateRpfPath, Path.GetRelativePath(BaseDir, updateRpfPath));
            archive.ScanStructure(null, null);
            RpfDirectoryEntry root = archive.Root
                ?? throw new InvalidDataException("Root update.rpf tidak ditemukan.");
            RpfDirectoryEntry dataDirectory = FindDirectory(root, @"common\data")
                ?? throw new InvalidDataException(@"common\data tidak ditemukan di update.rpf.");
            RpfFileEntry dlcListEntry = dataDirectory.Files?.FirstOrDefault(entry =>
                entry.Name.Equals("dlclist.xml", StringComparison.OrdinalIgnoreCase))
                ?? throw new FileNotFoundException("dlclist.xml tidak ditemukan di update.rpf.");
            XDocument document = XDocument.Parse(Encoding.UTF8.GetString(ExtractEntryBytes(archive, dlcListEntry)));
            bool registered = document.Root?.Element("Paths")?.Elements("Item").Any(item =>
                item.Value.Trim().Equals($"dlcpacks:/{dlcName}/", StringComparison.OrdinalIgnoreCase) ||
                item.Value.Trim().Equals($"dlcpacks:\\{dlcName}\\", StringComparison.OrdinalIgnoreCase)) == true;
            return new VehicleDlcConflictStatus(
                folderExists,
                registered,
                $"Folder DLC: {(folderExists ? "sudah ada" : "belum ada")} | dlclist.xml: {(registered ? "sudah terdaftar" : "belum terdaftar")}.");
        }
        catch (Exception ex)
        {
            return new VehicleDlcConflictStatus(folderExists, false,
                $"Folder DLC {(folderExists ? "sudah ada" : "belum ada")}; gagal memeriksa dlclist.xml: {ex.Message}");
        }
    }

    private int GetNextDlcOrder(IProgress<VehicleDlcProgress>? progress)
    {
        var roots = new[]
        {
            Path.Combine(ModsDir, "update", "x64", "dlcpacks"),
            Path.Combine(BaseDir, "update", "x64", "dlcpacks")
        };
        int maxOrder = 0;
        var archives = roots.Where(Directory.Exists)
            .SelectMany(root => Directory.EnumerateFiles(root, "dlc.rpf", SearchOption.AllDirectories))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        for (int index = 0; index < archives.Length; index++)
        {
            string path = archives[index];
            try
            {
                string relative = Path.GetRelativePath(BaseDir, path);
                RpfFile archive = new(path, relative);
                archive.ScanStructure(null, null);
                RpfDirectoryEntry? root = archive.Root;
                RpfFileEntry? setupEntry = root?.Files?.FirstOrDefault(entry =>
                    entry.Name.Equals("setup2.xml", StringComparison.OrdinalIgnoreCase));
                if (setupEntry is not null)
                {
                    XDocument setup = XDocument.Parse(Encoding.UTF8.GetString(ExtractEntryBytes(archive, setupEntry)));
                    string? orderText = setup.Root?.Element("order")?.Attribute("value")?.Value;
                    if (int.TryParse(orderText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int order))
                        maxOrder = Math.Max(maxOrder, order);
                }
            }
            catch (Exception ex)
            {
                progress?.Report(new VehicleDlcProgress(
                    "Order",
                    $"Urutan DLC tidak dapat dibaca dari {path}: {ex.Message}"));
            }

            progress?.Report(new VehicleDlcProgress(
                "Order",
                $"Memeriksa urutan DLC {index + 1}/{archives.Length}",
                index + 1,
                archives.Length));
        }
        return checked(maxOrder + 1);
    }

    private static void WriteVehicleDlcInstallRecord(string recordPath, VehicleDlcInstallRecord record)
    {
        string temporaryPath = recordPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(
                temporaryPath,
                JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true }),
                new UTF8Encoding(false));
            File.Move(temporaryPath, recordPath, overwrite: File.Exists(recordPath));
        }
        catch (Exception writeException)
        {
            if (File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception cleanupException)
                {
                    throw new AggregateException(
                        "Gagal menyimpan riwayat DLC dan gagal membersihkan file sementara.",
                        writeException,
                        cleanupException);
                }
            }
            throw;
        }
    }

    private bool AddDlcToUpdateRpf(string updateRpfPath, string dlcName)
    {
        var rpf = new RpfFile(updateRpfPath, Path.GetRelativePath(BaseDir, updateRpfPath));
        rpf.ScanStructure(null, null);

        var root = rpf.Root ?? throw new InvalidDataException("CodeWalker tidak dapat memindai root struktur update.rpf.");
        var dataDir = FindDirectory(root, @"common\data") ?? throw new Exception(@"common\data tidak ada di update.rpf");
        var dlcEntry = dataDir.Files?.FirstOrDefault(f => f.Name.Equals("dlclist.xml", StringComparison.OrdinalIgnoreCase))
            ?? throw new Exception("dlclist.xml tidak ditemukan.");

        byte[] originalDlclist = ExtractEntryBytes(rpf, dlcEntry);
        var doc = XDocument.Parse(Encoding.UTF8.GetString(originalDlclist));
        var pathsNode = doc.Root?.Element("Paths") ?? throw new Exception("Node <Paths> tidak ditemukan.");

        string newItemVal = $"dlcpacks:/{dlcName}/";
        bool exists = pathsNode.Elements("Item").Any(x => x.Value.Trim().Equals(newItemVal, StringComparison.OrdinalIgnoreCase)
            || x.Value.Trim().Equals($"dlcpacks:\\{dlcName}\\", StringComparison.OrdinalIgnoreCase));
        if (exists) return false;

        pathsNode.Add(new XElement("Item", newItemVal));
        byte[] updated = Encoding.UTF8.GetBytes(doc.Declaration != null ? doc.Declaration + "\n" + doc.ToString() : doc.ToString());
        BackupAndSaveRpf(rpf, () =>
        {
            RpfFile.DeleteEntry(dlcEntry);
            CreateFileInRpf(dataDir, "dlclist.xml", updated);
        });
        return true;
    }

    public string ScanDlcConflicts()
    {
        var sb = new StringBuilder();
        try
        {
            var (ok, keyMsg) = EnsureKeysLoaded();
            if (!ok) return keyMsg;

            string updateRpf = Path.Combine(ModsDir, "update", "update.rpf");
            if (!File.Exists(updateRpf)) updateRpf = Path.Combine(BaseDir, "update", "update.rpf");
            if (!File.Exists(updateRpf)) return "update.rpf tidak ditemukan.";

            var rpf = new RpfFile(updateRpf, "update.rpf");
            rpf.ScanStructure(null, null);
            var root = rpf.Root ?? throw new InvalidDataException("CodeWalker tidak dapat memindai root struktur update.rpf.");
            var dataDir = FindDirectory(root, @"common\data");
            var dlcEntry = dataDir?.Files?.FirstOrDefault(f => f.Name.Equals("dlclist.xml", StringComparison.OrdinalIgnoreCase));
            if (dlcEntry == null) return "dlclist.xml tidak ditemukan.";

            var doc = XDocument.Parse(Encoding.UTF8.GetString(ExtractEntryBytes(rpf, dlcEntry)));
            var items = doc.Root?.Element("Paths")?.Elements("Item").Select(x => x.Value.Trim()).ToList() ?? new();

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int dupes = 0, missing = 0;

            sb.AppendLine($"Entri dlclist.xml: {items.Count} ({(updateRpf.StartsWith(ModsDir) ? "mods\\" : "Original")})");
            foreach (string item in items)
            {
                if (!seen.Add(item)) { sb.AppendLine($"[DUPLIKAT] {item}"); dupes++; }
                string folderName = item.Replace("dlcpacks:/", "", StringComparison.OrdinalIgnoreCase)
                                        .Replace("dlcpacks:\\", "", StringComparison.OrdinalIgnoreCase).Trim('/', '\\');
                bool inMods = Directory.Exists(Path.Combine(ModsDir, "update", "x64", "dlcpacks", folderName));
                bool inOrig = Directory.Exists(Path.Combine(BaseDir, "update", "x64", "dlcpacks", folderName));
                if (!inMods && !inOrig && !item.StartsWith("dlc_", StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine($"[FOLDER HILANG] {item} -> dlcpacks\\{folderName} tidak ada!");
                    missing++;
                }
            }
            if (dupes == 0 && missing == 0) sb.AppendLine("[OK] Semua entri dlclist.xml bersih (tidak ada duplikat/hilang).");
        }
        catch (Exception ex) { sb.AppendLine($"Error Radar: {ex.Message}"); }
        return sb.ToString();
    }

    public GameConfigInspection InspectGameConfig()
    {
        EnsureGameConfigKeysLoaded();

        string originalArchive = GetContainedPath(BaseDir, @"update\update.rpf");
        string modsArchive = GetContainedPath(ModsDir, @"update\update.rpf");
        GameConfigArchiveInspection original = InspectGameConfigArchive(originalArchive, false);
        GameConfigArchiveInspection mods = InspectGameConfigArchive(modsArchive, true);
        IReadOnlyList<string> looseConfigs = Directory.Exists(ModsDir)
            ? Directory.EnumerateFiles(ModsDir, "gameconfig.xml", SearchOption.AllDirectories)
                .Take(25)
                .Select(Path.GetFullPath)
                .ToArray()
            : Array.Empty<string>();

        return new GameConfigInspection(
            GetGameVersionText(),
            original,
            mods,
            looseConfigs,
            mods.Document ?? original.Document);
    }

    public GameConfigDocument LoadOriginalGameConfig()
    {
        EnsureGameConfigKeysLoaded();
        string archivePath = GetContainedPath(BaseDir, @"update\update.rpf");
        byte[] bytes = ReadGameConfigEntryBytes(archivePath)
            ?? throw new FileNotFoundException(@"common\data\gameconfig.xml tidak ditemukan di update\update.rpf.");
        return new GameConfigDocument(DecodeGameConfig(bytes), false, archivePath);
    }

    public GameConfigValidationResult ValidateGameConfig(string xmlText)
        => ValidateGameConfigText(xmlText);

    public string BackupOriginalGameConfig()
    {
        EnsureGameConfigKeysLoaded();
        string originalArchive = GetContainedPath(BaseDir, @"update\update.rpf");
        byte[] originalBytes = ReadGameConfigEntryBytes(originalArchive)
            ?? throw new FileNotFoundException(@"common\data\gameconfig.xml tidak ditemukan di update\update.rpf.");
        return WriteGameConfigBackup("Original", originalBytes);
    }

    public IReadOnlyList<GameConfigBackupItem> GetGameConfigBackups()
    {
        if (!Directory.Exists(GameConfigBackupRoot))
            return Array.Empty<GameConfigBackupItem>();

        return Directory.EnumerateFiles(GameConfigBackupRoot, "*.xml", SearchOption.TopDirectoryOnly)
            .Select(path => new GameConfigBackupItem(Path.GetFileName(path), Path.GetFullPath(path)))
            .OrderByDescending(item => File.GetLastWriteTimeUtc(item.FullPath))
            .ThenByDescending(item => item.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public GameConfigSaveResult SaveGameConfigToMods(string xmlText)
    {
        byte[] data = SerializeGameConfig(xmlText);
        return SaveGameConfigBytesToMods(data);
    }

    public GameConfigSaveResult RestoreOriginalGameConfigToMods()
    {
        EnsureGameConfigKeysLoaded();
        string originalArchive = GetContainedPath(BaseDir, @"update\update.rpf");
        byte[] originalBytes = ReadGameConfigEntryBytes(originalArchive)
            ?? throw new FileNotFoundException(@"common\data\gameconfig.xml tidak ditemukan di update\update.rpf.");
        return SaveGameConfigBytesToMods(originalBytes);
    }

    public GameConfigSaveResult RestoreGameConfigBackupToMods(string backupPath)
    {
        string fullBackupPath = Path.GetFullPath(backupPath);
        if (!IsPathWithin(fullBackupPath, GameConfigBackupRoot) || !File.Exists(fullBackupPath))
            throw new InvalidOperationException("Pilih backup GameConfig yang berada di folder backup APEX-V.");

        byte[] backupBytes = File.ReadAllBytes(fullBackupPath);
        string backupText = DecodeGameConfig(backupBytes);
        return SaveGameConfigToMods(backupText);
    }

    private GameConfigArchiveInspection InspectGameConfigArchive(string archivePath, bool isModsCopy)
    {
        if (!File.Exists(archivePath))
            return new GameConfigArchiveInspection(archivePath, false, false, null, null);

        byte[]? bytes = ReadGameConfigEntryBytes(archivePath);
        if (bytes == null)
            return new GameConfigArchiveInspection(archivePath, true, false, null, null);

        string xmlText = DecodeGameConfig(bytes);
        var document = new GameConfigDocument(xmlText, isModsCopy, archivePath);
        return new GameConfigArchiveInspection(
            archivePath,
            true,
            true,
            ValidateGameConfig(xmlText),
            document);
    }

    private void EnsureGameConfigKeysLoaded()
    {
        var (ok, message) = EnsureKeysLoaded();
        if (!ok) throw new InvalidOperationException(message);
    }

    private byte[]? ReadGameConfigEntryBytes(string archivePath)
    {
        if (!File.Exists(archivePath)) return null;

        string relativePath = Path.GetRelativePath(BaseDir, archivePath);
        var archive = new RpfFile(archivePath, relativePath);
        try
        {
            archive.ScanStructure(null, null);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"CodeWalker gagal memindai arsip RPF '{archivePath}'. {GetKeyStateText()}", ex);
        }

        RpfDirectoryEntry root = archive.Root
            ?? throw new InvalidDataException($"CodeWalker tidak menemukan struktur root di '{archivePath}'.");
        RpfDirectoryEntry? dataDirectory = FindDirectory(root, @"common\data");
        RpfFileEntry? entry = dataDirectory?.Files?.FirstOrDefault(file =>
            file.Name.Equals("gameconfig.xml", StringComparison.OrdinalIgnoreCase));
        return entry == null ? null : ExtractEntryBytes(archive, entry);
    }

    private GameConfigSaveResult SaveGameConfigBytesToMods(byte[] data)
    {
        EnsureGameConfigKeysLoaded();
        string originalArchive = GetContainedPath(BaseDir, @"update\update.rpf");
        byte[] originalBytes = ReadGameConfigEntryBytes(originalArchive)
            ?? throw new FileNotFoundException(@"common\data\gameconfig.xml tidak ditemukan di update\update.rpf.");

        string modsArchive = EnsureModsCopy(@"update\update.rpf");
        byte[]? previousBytes = ReadGameConfigEntryBytes(modsArchive);
        string originalBackup = WriteGameConfigBackup("Original", originalBytes);
        string previousBackup = previousBytes == null
            ? ""
            : WriteGameConfigBackup("BeforeSave", previousBytes);

        var archive = new RpfFile(modsArchive, @"mods\update\update.rpf");
        archive.ScanStructure(null, null);
        if (archive.Root == null)
            throw new InvalidDataException("CodeWalker tidak dapat memindai root struktur mods\\update\\update.rpf.");
        RpfDirectoryEntry dataDirectory = EnsureRpfDirectory(archive.Root, @"common\data");
        RpfFileEntry? existing = dataDirectory.Files?.FirstOrDefault(file =>
            file.Name.Equals("gameconfig.xml", StringComparison.OrdinalIgnoreCase));
        BackupAndSaveRpf(archive, () =>
        {
            if (existing != null) RpfFile.DeleteEntry(existing);
            CreateFileInRpf(dataDirectory, "gameconfig.xml", data);
        });

        return new GameConfigSaveResult(modsArchive, originalBackup, previousBackup);
    }

    private string WriteGameConfigBackup(string prefix, byte[] data)
    {
        Directory.CreateDirectory(GameConfigBackupRoot);
        string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
        string relativePath = $"{prefix}_{timestamp}_{Guid.NewGuid():N}.xml";
        string path = GetContainedPath(GameConfigBackupRoot, relativePath);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(data);
        return path;
    }

    private static string DecodeGameConfig(byte[] bytes)
    {
        if (bytes.Length > MaxGameConfigCharacters)
            throw new InvalidDataException($"GameConfig melebihi batas {MaxGameConfigCharacters:N0} karakter.");
        using var stream = new MemoryStream(bytes, writable: false);
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);
        return reader.ReadToEnd();
    }

    private static byte[] SerializeGameConfig(string xmlText)
    {
        GameConfigValidationResult validation = ValidateGameConfigText(xmlText);
        if (!validation.IsValid)
            throw new InvalidDataException(validation.ErrorMessage ?? "GameConfig tidak lolos validasi.");

        XDocument document = ParseGameConfigXml(xmlText);
        if (document.Declaration != null)
            document.Declaration.Encoding = "utf-8";

        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = false,
            OmitXmlDeclaration = document.Declaration == null,
            CloseOutput = false
        }))
        {
            document.Save(writer);
        }
        return stream.ToArray();
    }

    private static GameConfigValidationResult ValidateGameConfigText(string xmlText)
    {
        if (string.IsNullOrWhiteSpace(xmlText))
            return new GameConfigValidationResult(false, "", 0, "XML kosong.");
        if (xmlText.Length > MaxGameConfigCharacters)
            return new GameConfigValidationResult(false, "", 0, $"Dokumen melebihi batas {MaxGameConfigCharacters:N0} karakter.");

        try
        {
            XDocument document = ParseGameConfigXml(xmlText);
            XElement? root = document.Root;
            if (root == null)
                return new GameConfigValidationResult(false, "", 0, "Elemen root XML tidak ditemukan.");

            string rootName = root.Name.LocalName;
            if (!rootName.Equals("CDataFileMgr__ContentsOfDataFileXml", StringComparison.Ordinal))
                return new GameConfigValidationResult(false, rootName, 0, $"Root tidak dikenali sebagai GameConfig GTA V: <{rootName}>.");

            XElement? initDatas = root.Elements().FirstOrDefault(element => element.Name.LocalName == "InitDatas");
            if (initDatas == null)
                return new GameConfigValidationResult(false, rootName, 0, "Bagian <InitDatas> tidak ditemukan.");

            int itemCount = initDatas.Elements().Count(element => element.Name.LocalName == "Item");
            if (itemCount == 0)
                return new GameConfigValidationResult(false, rootName, 0, "Bagian <InitDatas> tidak berisi elemen <Item>.");

            return new GameConfigValidationResult(true, rootName, itemCount, null);
        }
        catch (XmlException ex)
        {
            return new GameConfigValidationResult(false, "", 0, $"XML tidak valid: {ex.Message}");
        }
    }

    private static XDocument ParseGameConfigXml(string xmlText)
    {
        using var textReader = new StringReader(xmlText);
        using XmlReader reader = XmlReader.Create(textReader, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxGameConfigCharacters,
            MaxCharactersFromEntities = 0
        });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    public OivPreviewInfo ParseOivPreview(string oivPath)
    {
        var info = new OivPreviewInfo { PackagePath = oivPath };
        using var zip = ZipFile.OpenRead(oivPath);
        var asmEntry = zip.Entries.FirstOrDefault(e => e.FullName.Equals("assembly.xml", StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException("assembly.xml tidak ditemukan di dalam .oiv!");

        using var s = asmEntry.Open();
        var doc = XDocument.Load(s);
        var pkg = doc.Root ?? throw new Exception("assembly.xml tidak valid.");
        info.PackageId = pkg.Attribute("id")?.Value ?? Guid.NewGuid().ToString("B");
        info.TargetGame = pkg.Attribute("target")?.Value ?? "";

        var meta = pkg.Element("metadata");
        info.Name = meta?.Element("name")?.Value ?? Path.GetFileNameWithoutExtension(oivPath);
        info.Version = $"{meta?.Element("version")?.Element("major")?.Value ?? "1"}.{meta?.Element("version")?.Element("minor")?.Value ?? "0"}";
        info.Author = meta?.Element("author")?.Element("displayName")?.Value ?? "Unknown";
        info.Description = meta?.Element("description")?.Value?.Trim() ?? "";

        var contentNode = pkg.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("content", StringComparison.OrdinalIgnoreCase));
        if (contentNode != null)
        {
            foreach (var op in contentNode.Elements())
                info.Operations.Add($"[{op.Name.LocalName.ToUpperInvariant()}] {op.Attribute("path")?.Value ?? op.Value.Trim()}");
        }
        return info;
    }

    public (bool Ok, string Msg) InstallOivPackage(OivPreviewInfo info)
    {
        var (ok, keyMsg) = EnsureKeysLoaded();
        if (!ok) return (false, keyMsg);
        if (!info.IsValidForGtaV)
            return (false, $"Paket ini bertarget '{info.TargetGame}', bukan GTA V ('Five'). Dibatalkan.");

        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        string bakDir = GetContainedPath(BackupRoot, $"{CleanDlcName(info.Name)}_{stamp}");
        Directory.CreateDirectory(bakDir);

        var record = new OivInstallRecord
        {
            Id = stamp,
            PackageName = $"{info.Name} v{info.Version}",
            InstalledAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            BackupFolder = bakDir
        };

        try
        {
            using var zip = ZipFile.OpenRead(info.PackagePath);
            var asmEntry = zip.Entries.First(e => e.FullName.Equals("assembly.xml", StringComparison.OrdinalIgnoreCase));
            using var s = asmEntry.Open();
            var doc = XDocument.Load(s);
            var contentNode = doc.Root!.Elements().First(e => e.Name.LocalName.Equals("content", StringComparison.OrdinalIgnoreCase));

            foreach (var el in contentNode.Elements())
                ExecuteContentCommand(zip, el, null, record, bakDir);

            File.WriteAllText(Path.Combine(bakDir, "install_record.json"), JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true }));
            return (true, $"Paket .oiv '{info.Name}' berhasil di-install ke mods\\!\nRollback ID: {stamp}");
        }
        catch (Exception ex)
        {
            var rollback = UninstallOiv(record);
            string rollbackResult = rollback.Ok
                ? "Perubahan parsial berhasil dibatalkan."
                : $"Rollback otomatis gagal; backup dipertahankan di {bakDir}. {rollback.Msg}";
            return (false, $"Gagal install .oiv: {ex.Message}\n{rollbackResult}");
        }
    }

    private void ExecuteContentCommand(ZipArchive zip, XElement el, RpfFile? activeRpf, OivInstallRecord rec, string bakDir)
    {
        string cmd = el.Name.LocalName.ToLowerInvariant();
        if (cmd is "add" or "replace")
        {
            string sourcePath = NormalizeRelativePath(el.Attribute("source")?.Value ?? "");
            string srcRel = "content/" + sourcePath.Replace('\\', '/');
            string dstRel = NormalizeRelativePath(el.Value);
            var zipItem = zip.Entries.FirstOrDefault(e => e.FullName.Equals(srcRel, StringComparison.OrdinalIgnoreCase))
                ?? throw new FileNotFoundException($"Source di .oiv tidak ditemukan: {srcRel}");

            using var ms = new MemoryStream();
            using (var zs = zipItem.Open()) zs.CopyTo(ms);
            byte[] data = ms.ToArray();

            if (activeRpf != null)
            {
                EnsureWritableGameArchive(activeRpf);
                var targetDir = EnsureRpfDirectory(activeRpf.Root, Path.GetDirectoryName(dstRel) ?? "");
                string fileName = Path.GetFileName(dstRel);
                if (string.IsNullOrWhiteSpace(fileName)) throw new InvalidDataException("Nama file tujuan di dalam RPF kosong.");
                var old = targetDir.Files?.FirstOrDefault(f => f.Name.Equals(fileName, StringComparison.OrdinalIgnoreCase));
                if (old != null) RpfFile.DeleteEntry(old);
                CreateFileInRpf(targetDir, fileName, data);
            }
            else
            {
                string modsRelativePath = GetModsRelativePath(dstRel);
                string recordPath = GetBaseRelativeFromMods(modsRelativePath);
                string fullDst = GetContainedPath(ModsDir, modsRelativePath);
                BackupLooseFile(fullDst, recordPath, rec, bakDir);
                Directory.CreateDirectory(Path.GetDirectoryName(fullDst)!);
                File.WriteAllBytes(fullDst, data);
            }
        }
        else if (cmd == "delete")
        {
            string targetRel = NormalizeRelativePath(el.Value);
            if (activeRpf != null)
            {
                EnsureWritableGameArchive(activeRpf);
                var dir = FindDirectory(activeRpf.Root, Path.GetDirectoryName(targetRel) ?? "");
                var f = dir?.Files?.FirstOrDefault(x => x.Name.Equals(Path.GetFileName(targetRel), StringComparison.OrdinalIgnoreCase));
                if (f != null) RpfFile.DeleteEntry(f);
            }
            else
            {
                string modsRelativePath = GetModsRelativePath(targetRel);
                string recordPath = GetBaseRelativeFromMods(modsRelativePath);
                string fullDst = GetContainedPath(ModsDir, modsRelativePath);
                if (File.Exists(fullDst)) { BackupLooseFile(fullDst, recordPath, rec, bakDir); File.Delete(fullDst); }
            }
        }
        else if (cmd == "archive" && activeRpf == null)
        {
            string archRel = NormalizeRelativePath(el.Attribute("path")?.Value ?? "");
            string modArchivePath = GetContainedPath(ModsDir, archRel);
            bool existedInMods = File.Exists(modArchivePath);
            string modArch = EnsureModsCopy(archRel);
            string relInGame = GetBaseRelativeFromMods(archRel);
            if (existedInMods) BackupLooseFile(modArch, relInGame, rec, bakDir);
            else if (!rec.AddedFiles.Contains(relInGame)) rec.AddedFiles.Add(relInGame);

            var rpf = new RpfFile(modArch, archRel);
            rpf.ScanStructure(null, null);
            if (rpf.Root == null)
                throw new InvalidDataException($"CodeWalker tidak dapat memindai root struktur arsip '{archRel}'.");
            if (rpf.Encryption == RpfEncryption.NG) rpf.Encryption = RpfEncryption.OPEN;
            foreach (var child in el.Elements())
                ExecuteContentCommand(zip, child, rpf, rec, bakDir);
            RpfFile.Defragment(rpf, null, false);
        }
        else if (cmd == "xml" && activeRpf != null)
        {
            EnsureWritableGameArchive(activeRpf);
            string xmlRel = NormalizeRelativePath(el.Attribute("path")?.Value ?? "");
            var dir = FindDirectory(activeRpf.Root, Path.GetDirectoryName(xmlRel) ?? "");
            var entry = dir?.Files?.FirstOrDefault(x => x.Name.Equals(Path.GetFileName(xmlRel), StringComparison.OrdinalIgnoreCase));
            if (entry != null && dir != null)
            {
                var doc = XDocument.Parse(Encoding.UTF8.GetString(ExtractEntryBytes(activeRpf, entry)));
                foreach (var xCmd in el.Elements())
                {
                    string xc = xCmd.Name.LocalName.ToLowerInvariant();
                    var targetNode = doc.XPathSelectElement(xCmd.Attribute("xpath")?.Value ?? "");
                    if (targetNode == null) continue;
                    if (xc == "add") foreach (var addEl in xCmd.Elements()) targetNode.Add(new XElement(addEl));
                    else if (xc == "remove") targetNode.Remove();
                }
                RpfFile.DeleteEntry(entry);
                CreateFileInRpf(dir, entry.Name, Encoding.UTF8.GetBytes(doc.ToString()));
            }
        }
    }

    public List<OivInstallRecord> GetInstalledOivHistory()
    {
        var list = new List<OivInstallRecord>();
        if (!Directory.Exists(BackupRoot)) return list;
        foreach (string dir in Directory.GetDirectories(BackupRoot).OrderByDescending(d => d))
        {
            string recFile = Path.Combine(dir, "install_record.json");
            if (!File.Exists(recFile)) continue;
            try
            {
                var r = JsonSerializer.Deserialize<OivInstallRecord>(File.ReadAllText(recFile));
                if (r != null) list.Add(r);
            }
            catch { }
        }
        return list;
    }

    public (bool Ok, string Msg) UninstallOiv(OivInstallRecord rec)
    {
        try
        {
            string backupFolder = Path.GetFullPath(rec.BackupFolder);
            if (!IsPathWithin(backupFolder, BackupRoot))
                throw new InvalidOperationException("Folder backup paket berada di luar area APEX-V_OIV_Backups.");

            foreach (string addedRel in rec.AddedFiles)
            {
                string p = ResolveRecordedModsPath(addedRel);
                if (File.Exists(p)) File.Delete(p);
            }
            foreach (string modRel in rec.ModifiedFiles)
            {
                string normalizedRel = NormalizeRelativePath(modRel);
                string bakFile = GetContainedPath(backupFolder, Path.Combine("files", normalizedRel));
                string dstFile = ResolveRecordedModsPath(normalizedRel);
                if (File.Exists(bakFile))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dstFile)!);
                    File.Copy(bakFile, dstFile, true);
                }
            }
            if (Directory.Exists(backupFolder)) Directory.Delete(backupFolder, true);
            return (true, $"Berhasil Uninstall / Rollback '{rec.PackageName}'!");
        }
        catch (Exception ex) { return (false, $"Gagal rollback: {ex.Message}"); }
    }

    private void BackupLooseFile(string fullPath, string relPath, OivInstallRecord rec, string bakDir)
    {
        string normalizedRel = NormalizeRelativePath(relPath);
        string expectedPath = ResolveRecordedModsPath(normalizedRel);
        if (!Path.GetFullPath(fullPath).Equals(expectedPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Path backup tidak cocok dengan tujuan file di folder mods.");

        if (File.Exists(fullPath))
        {
            string dstBak = GetContainedPath(bakDir, Path.Combine("files", normalizedRel));
            Directory.CreateDirectory(Path.GetDirectoryName(dstBak)!);
            if (!File.Exists(dstBak)) File.Copy(fullPath, dstBak, false);
            if (!rec.ModifiedFiles.Contains(normalizedRel, StringComparer.OrdinalIgnoreCase)) rec.ModifiedFiles.Add(normalizedRel);
        }
        else if (!rec.AddedFiles.Contains(normalizedRel, StringComparer.OrdinalIgnoreCase))
        {
            rec.AddedFiles.Add(normalizedRel);
        }
    }

    private static RpfDirectoryEntry EnsureRpfDirectory(RpfDirectoryEntry root, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return root;
        path = NormalizeRelativePath(path);
        RpfDirectoryEntry cur = root;
        foreach (string part in path.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = cur.Directories?.FirstOrDefault(d => d.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (next == null) next = RpfFile.CreateDirectory(cur, part);
            cur = next;
        }
        return cur;
    }

    private static RpfFileEntry CreateFileInRpf(RpfDirectoryEntry directory, string name, byte[] data)
    {
        return RpfFile.CreateFile(directory, name, data)
            ?? throw new InvalidDataException($"CodeWalker gagal membuat entry '{name}' di dalam RPF.");
    }

    private static string NormalizeRelativePath(string path)
    {
        string normalized = (path ?? "").Replace('/', '\\').Trim();
        if (string.IsNullOrWhiteSpace(normalized) || Path.IsPathRooted(normalized) || normalized.StartsWith('\\'))
            throw new InvalidDataException("Path paket harus berupa path relatif yang tidak kosong.");

        string[] segments = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(segment =>
                segment is "." or ".." ||
                segment.Contains(':') ||
                segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidDataException($"Path paket tidak aman: {path}");

        return Path.Combine(segments);
    }

    private static string GetContainedPath(string root, string relativePath)
    {
        string cleanRelativePath = NormalizeRelativePath(relativePath);
        string fullRoot = Path.GetFullPath(root);
        string fullPath = Path.GetFullPath(Path.Combine(fullRoot, cleanRelativePath));
        string rootPrefix = Path.EndsInDirectorySeparator(fullRoot) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Path keluar dari folder yang diizinkan: {relativePath}");
        return fullPath;
    }

    private static bool IsPathWithin(string path, string root)
    {
        string fullPath = Path.GetFullPath(path);
        string fullRoot = Path.GetFullPath(root);
        string rootPrefix = Path.EndsInDirectorySeparator(fullRoot) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string GetModsRelativePath(string packagePath)
    {
        string normalized = NormalizeRelativePath(packagePath);
        string[] segments = normalized.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        int firstSegment = segments[0].Equals("mods", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        if (firstSegment >= segments.Length)
            throw new InvalidDataException("Path paket tidak menunjuk file di dalam folder mods.");
        return Path.Combine(segments.Skip(firstSegment).ToArray());
    }

    private string GetBaseRelativeFromMods(string modsRelativePath) =>
        Path.Combine("mods", NormalizeRelativePath(modsRelativePath));

    private string ResolveRecordedModsPath(string recordedPath)
    {
        string normalized = NormalizeRelativePath(recordedPath);
        string[] segments = normalized.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2 || !segments[0].Equals("mods", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Riwayat paket hanya boleh menunjuk file di mods: {recordedPath}");
        return GetContainedPath(ModsDir, Path.Combine(segments.Skip(1).ToArray()));
    }

    private static string CleanDlcName(string raw)
    {
        var sb = new StringBuilder();
        foreach (char c in raw.ToLowerInvariant())
            if (char.IsLetterOrDigit(c) || c == '_') sb.Append(c);
        return sb.Length == 0 ? "custom_dlc" : sb.ToString();
    }

    private static string ValidateDlcPackName(string raw)
    {
        string name = (raw ?? "").Trim().ToLowerInvariant();
        if (name.Length is 0 or > 48 ||
            name.Any(character => !((character >= 'a' && character <= 'z') ||
                (character >= '0' && character <= '9') || character == '_')))
            throw new InvalidDataException("Nama folder DLC hanya boleh berisi huruf ASCII, angka, dan garis bawah (maksimal 48 karakter).");
        return name;
    }
}
