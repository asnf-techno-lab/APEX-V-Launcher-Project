using System.IO;
using System.Xml;
using System.Xml.Linq;
using SharpCompress.Archives;

namespace ApexVLauncher;

public static class VehicleResourceScanner
{
    private const long MaximumArchiveEntryBytes = 4L * 1024 * 1024 * 1024;
    private const long MaximumArchiveTotalBytes = 12L * 1024 * 1024 * 1024;
    private const int MaximumArchiveEntryCount = 100_000;

    private static readonly HashSet<string> MetadataNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "vehicles.meta",
        "handling.meta",
        "carcols.meta",
        "carvariations.meta",
        "vehiclelayouts.meta",
        "dlctext.meta"
    };

    public static VehicleDlcScanResult Scan(
        IEnumerable<string> selectedSources,
        string temporaryRoot,
        IProgress<VehicleDlcProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selectedSources);

        string[] sourcePaths = selectedSources
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (sourcePaths.Length == 0)
            throw new InvalidDataException("Tambahkan minimal satu folder resource atau arsip ZIP/RAR/7z.");

        var roots = new List<string>();
        var temporaryDirectories = new List<string>();
        var warnings = new List<string>();
        var resources = new List<VehicleDlcResourceFile>();

        try
        {
            Directory.CreateDirectory(temporaryRoot);
            for (int index = 0; index < sourcePaths.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string source = sourcePaths[index];
                progress?.Report(new VehicleDlcProgress(
                    "Scan",
                    $"Membaca sumber {index + 1}/{sourcePaths.Length}: {Path.GetFileName(source)}",
                    index,
                    sourcePaths.Length));

                if (Directory.Exists(source))
                {
                    roots.Add(source);
                    continue;
                }

                if (!File.Exists(source))
                    throw new FileNotFoundException($"Folder atau arsip sumber tidak ditemukan: {source}", source);

                string extension = Path.GetExtension(source);
                if (!extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) &&
                    !extension.Equals(".rar", StringComparison.OrdinalIgnoreCase) &&
                    !extension.Equals(".7z", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Format sumber tidak didukung: {extension}. Pilih folder, ZIP, RAR, atau 7z.");

                string extractionDirectory = Path.Combine(
                    Path.GetFullPath(temporaryRoot),
                    $"vehicle_{Guid.NewGuid():N}");
                Directory.CreateDirectory(extractionDirectory);
                temporaryDirectories.Add(extractionDirectory);
                ExtractArchive(source, extractionDirectory, progress, cancellationToken);
                roots.Add(extractionDirectory);
            }

            var allFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in roots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var enumerationOptions = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                    IgnoreInaccessible = false,
                    ReturnSpecialDirectories = false
                };
                foreach (string file in Directory.EnumerateFiles(root, "*", enumerationOptions))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    allFiles.Add(Path.GetFullPath(file));
                }
            }

            foreach (string file in allFiles.OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                VehicleDlcResourceFile? resource = Classify(file);
                if (resource is not null)
                    resources.Add(resource);
            }

            VehicleDlcResourceFile[] models = resources
                .Where(resource => resource.Kind == VehicleDlcResourceKind.Model)
                .ToArray();
            if (models.Length == 0)
                throw new InvalidDataException("Tidak ditemukan file model .yft pada sumber yang dipilih.");

            ValidateResourceHeaders(models.Concat(resources.Where(resource =>
                resource.Kind == VehicleDlcResourceKind.Texture)));

            string[] spawnNames = ReadSpawnNames(resources, warnings);
            if (spawnNames.Length == 0)
            {
                spawnNames = models
                    .Select(resource => Path.GetFileNameWithoutExtension(resource.FileName))
                    .Where(name => !name.EndsWith("_hi", StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }

            VehicleDlcPreviewVehicle[] vehicles = spawnNames
                .Select(name => new VehicleDlcPreviewVehicle(
                    name,
                    CountFilesForVehicle(models, name),
                    CountFilesForVehicle(resources.Where(resource =>
                        resource.Kind == VehicleDlcResourceKind.Texture), name),
                    CountFilesForVehicle(resources.Where(resource =>
                        resource.Kind is VehicleDlcResourceKind.AudioConfig or VehicleDlcResourceKind.AudioWavepack), name),
                    CountMetadataFilesForVehicle(resources, name, warnings)))
                .ToArray();

            progress?.Report(new VehicleDlcProgress(
                "Scan",
                $"Scan selesai: {vehicles.Length} kendaraan, {resources.Count(resource => resource.Kind == VehicleDlcResourceKind.Model)} model, " +
                $"{resources.Count(resource => resource.Kind == VehicleDlcResourceKind.Texture)} tekstur, " +
                $"{resources.Count(resource => resource.Kind is VehicleDlcResourceKind.Metadata or VehicleDlcResourceKind.OtherMetadata)} metadata."));

            return new VehicleDlcScanResult(
                sourcePaths,
                resources,
                vehicles,
                spawnNames,
                warnings,
                temporaryDirectories);
        }
        catch (Exception scanException)
        {
            List<Exception>? cleanupErrors = null;
            foreach (string directory in temporaryDirectories)
            {
                if (Directory.Exists(directory))
                {
                    try
                    {
                        Directory.Delete(directory, recursive: true);
                    }
                    catch (Exception cleanupException) when (
                        cleanupException is IOException or UnauthorizedAccessException)
                    {
                        (cleanupErrors ??= new List<Exception>()).Add(cleanupException);
                    }
                }
            }
            if (cleanupErrors is not null)
                throw new AggregateException(
                    $"Scan gagal: {scanException.Message}; sebagian folder sementara tidak dapat dibersihkan.",
                    new[] { scanException }.Concat(cleanupErrors));
            throw;
        }
    }

    internal static void ExtractArchive(
        string archivePath,
        string destination,
        IProgress<VehicleDlcProgress>? progress,
        CancellationToken cancellationToken)
    {
        using IArchive archive = ArchiveFactory.OpenArchive(archivePath);
        string destinationRoot = Path.GetFullPath(destination)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
            Path.DirectorySeparatorChar;
        long totalBytes = 0;
        int entryCount = 0;
        int totalEntries = archive.Entries.Count();

        foreach (IArchiveEntry entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.IsDirectory)
                continue;

            entryCount++;
            if (entryCount > MaximumArchiveEntryCount)
                throw new InvalidDataException("Arsip berisi terlalu banyak file untuk diproses dengan aman.");
            string entryKey = entry.Key
                ?? throw new InvalidDataException("Arsip memiliki path file yang kosong.");
            if (entry.Size is long declaredSize && declaredSize > MaximumArchiveEntryBytes)
                throw new InvalidDataException($"File di dalam arsip melebihi batas ukuran 4 GB: {entryKey}");

            string fullPath = GetSafeArchiveEntryPath(destinationRoot, entryKey);
            string? parent = Path.GetDirectoryName(fullPath);
            if (parent is null)
                throw new InvalidDataException($"Lokasi file arsip tidak valid: {entry.Key}");
            Directory.CreateDirectory(parent);

            using Stream input = entry.OpenEntryStream();
            using var output = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            byte[] buffer = new byte[128 * 1024];
            long entryBytes = 0;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                entryBytes += read;
                totalBytes += read;
                if (entryBytes > MaximumArchiveEntryBytes || totalBytes > MaximumArchiveTotalBytes)
                    throw new InvalidDataException("Arsip melewati batas ekstraksi 12 GB.");
                output.Write(buffer, 0, read);
            }

            progress?.Report(new VehicleDlcProgress(
                "Extract",
                $"Ekstrak {Path.GetFileName(entryKey)}",
                entryCount,
                totalEntries));
        }
    }

    private static string GetSafeArchiveEntryPath(string destinationRoot, string entryKey)
    {
        if (string.IsNullOrWhiteSpace(entryKey) ||
            Path.IsPathRooted(entryKey) ||
            entryKey.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            throw new InvalidDataException($"Path file dalam arsip tidak valid: {entryKey}");

        string normalized = entryKey.Replace('\\', '/');
        string[] segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 ||
            segments.Any(segment => segment is "." or ".." || segment.Contains(':')))
            throw new InvalidDataException($"Path file dalam arsip mencoba keluar dari folder ekstraksi: {entryKey}");

        string fullPath = Path.GetFullPath(Path.Combine(
            destinationRoot,
            Path.Combine(segments)));
        if (!fullPath.StartsWith(destinationRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Path file dalam arsip mencoba keluar dari folder ekstraksi: {entryKey}");
        return fullPath;
    }

    private static VehicleDlcResourceFile? Classify(string file)
    {
        string name = Path.GetFileName(file);
        string extension = Path.GetExtension(name);
        if (extension.Equals(".yft", StringComparison.OrdinalIgnoreCase))
            return new VehicleDlcResourceFile(file, name, VehicleDlcResourceKind.Model);
        if (extension.Equals(".ytd", StringComparison.OrdinalIgnoreCase))
            return new VehicleDlcResourceFile(file, name, VehicleDlcResourceKind.Texture);
        if (extension.Equals(".awc", StringComparison.OrdinalIgnoreCase))
            return new VehicleDlcResourceFile(file, name, VehicleDlcResourceKind.AudioWavepack);
        if (extension.Equals(".rel", StringComparison.OrdinalIgnoreCase))
            return new VehicleDlcResourceFile(file, name, VehicleDlcResourceKind.AudioConfig);
        if (extension.Equals(".meta", StringComparison.OrdinalIgnoreCase))
        {
            bool known = MetadataNames.Contains(name);
            return new VehicleDlcResourceFile(
                file,
                name,
                known ? VehicleDlcResourceKind.Metadata : VehicleDlcResourceKind.OtherMetadata,
                known ? name : null);
        }
        return null;
    }

    private static void ValidateResourceHeaders(IEnumerable<VehicleDlcResourceFile> resources)
    {
        Span<byte> header = stackalloc byte[4];
        foreach (VehicleDlcResourceFile resource in resources)
        {
            using var stream = File.OpenRead(resource.FullPath);
            if (stream.Read(header) != header.Length || !header.SequenceEqual("RSC7"u8))
                throw new InvalidDataException($"File resource GTA tidak valid (header RSC7 tidak ditemukan): {resource.FileName}");
        }
    }

    private static string[] ReadSpawnNames(
        IEnumerable<VehicleDlcResourceFile> resources,
        ICollection<string> warnings)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (VehicleDlcResourceFile resource in resources.Where(resource =>
            resource.MetadataName?.Equals("vehicles.meta", StringComparison.OrdinalIgnoreCase) == true))
        {
            try
            {
                XDocument document = LoadXml(resource.FullPath);
                foreach (XElement element in document.Descendants()
                    .Where(element => element.Name.LocalName.Equals("modelName", StringComparison.OrdinalIgnoreCase)))
                {
                    string name = element.Value.Trim();
                    if (name.Length > 0)
                        names.Add(name);
                }
            }
            catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Spawn name tidak dapat dibaca dari {resource.FileName}: {ex.Message}");
            }
        }
        return names.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static XDocument LoadXml(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        });
        return XDocument.Load(reader, LoadOptions.None);
    }

    private static int CountFilesForVehicle(IEnumerable<VehicleDlcResourceFile> files, string spawnName)
    {
        return files.Count(resource =>
        {
            string stem = Path.GetFileNameWithoutExtension(resource.FileName);
            if (stem.EndsWith("_hi", StringComparison.OrdinalIgnoreCase))
                stem = stem[..^3];
            return stem.Equals(spawnName, StringComparison.OrdinalIgnoreCase) ||
                stem.StartsWith(spawnName + "_", StringComparison.OrdinalIgnoreCase);
        });
    }

    private static int CountMetadataFilesForVehicle(
        IEnumerable<VehicleDlcResourceFile> resources,
        string spawnName,
        ICollection<string> warnings)
    {
        int count = 0;
        foreach (VehicleDlcResourceFile resource in resources.Where(resource =>
            resource.Kind == VehicleDlcResourceKind.Metadata))
        {
            try
            {
                XDocument document = LoadXml(resource.FullPath);
                bool referencesVehicle = document.Descendants().Any(element =>
                    element.Value.Trim().Equals(spawnName, StringComparison.OrdinalIgnoreCase));
                if (referencesVehicle)
                    count++;
            }
            catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
            {
                string warning = $"Jumlah metadata tidak dapat dihitung dari {resource.FileName}: {ex.Message}";
                if (!warnings.Contains(warning))
                    warnings.Add(warning);
            }
        }
        return count;
    }
}
