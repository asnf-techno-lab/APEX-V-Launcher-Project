using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using CodeWalker.GameFiles;

namespace ApexVLauncher;

public static class VehicleDlcBuilder
{
    private sealed record MetadataDefinition(
        string FileName,
        string FileType,
        string Contents,
        string PackagePath,
        int Order);

    private sealed record DataFileEntry(
        string FileName,
        string FileType,
        string Contents,
        int Order);

    private static readonly MetadataDefinition[] MetadataDefinitions =
    {
        new("handling.meta", "HANDLING_FILE", "HANDLING", @"common\data\handling.meta", 0),
        new("vehicles.meta", "VEHICLE_METADATA_FILE", "VEHICLES", @"common\data\levels\gta5\vehicles.meta", 1),
        new("carcols.meta", "CARCOLS_FILE", "CARCOLS", @"common\data\carcols.meta", 2),
        new("carvariations.meta", "VEHICLE_VARIATION_FILE", "VEHICLE_VARIATION", @"common\data\carvariations.meta", 3),
        new("vehiclelayouts.meta", "VEHICLE_LAYOUTS_FILE", "VEHICLE_LAYOUTS", @"common\data\levels\gta5\vehiclelayouts.meta", 4),
        new("dlctext.meta", "DLC_TEXT_FILE", "DLC_TEXT", @"common\data\dlctext.meta", 5)
    };

    public static VehicleDlcBuildResult CreateArchive(
        VehicleDlcScanResult scan,
        string archivePath,
        string rawDlcName,
        string? spawnNameOverride,
        VehicleDlcBuildOptions options,
        IProgress<VehicleDlcProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scan);
        ArgumentNullException.ThrowIfNull(options);

        string dlcName = ValidateDlcName(rawDlcName);
        string deviceName = dlcName.StartsWith("dlc_", StringComparison.OrdinalIgnoreCase)
            ? dlcName
            : "dlc_" + dlcName;
        if (options.Order < 1)
            throw new InvalidDataException("Urutan DLC harus berupa angka positif.");

        VehicleDlcResourceFile[] models = scan.Resources
            .Where(resource => resource.Kind == VehicleDlcResourceKind.Model)
            .OrderBy(resource => resource.FullPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        VehicleDlcResourceFile[] textures = scan.Resources
            .Where(resource => resource.Kind == VehicleDlcResourceKind.Texture)
            .OrderBy(resource => resource.FullPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (!models.Any(resource =>
            !Path.GetFileNameWithoutExtension(resource.FileName).EndsWith("_hi", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Tidak ditemukan model kendaraan .yft utama. File _hi.yft saja tidak cukup.");

        Dictionary<string, XDocument> metadata = LoadAndMergeMetadata(scan, options.NormalizeMetadataXml, progress, cancellationToken);
        string[] spawnNames = GetSpawnNames(metadata, scan);
        string? oldSpawnName = null;
        string? newSpawnName = null;
        if (!string.IsNullOrWhiteSpace(spawnNameOverride))
        {
            if (spawnNames.Length != 1)
                throw new InvalidDataException("Nama spawn override hanya dapat digunakan pada paket dengan tepat satu kendaraan.");
            oldSpawnName = spawnNames[0];
            newSpawnName = ValidateSpawnName(spawnNameOverride.Trim());
            if (!models.Any(resource =>
                Path.GetFileNameWithoutExtension(resource.FileName)
                    .Equals(oldSpawnName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException(
                    $"File model utama '{oldSpawnName}.yft' tidak ditemukan; nama spawn tidak dapat diubah dengan aman.");
            RenameMetadataValues(metadata.Values, oldSpawnName, newSpawnName);
            spawnNames = new[] { newSpawnName };
        }

        var archiveModelNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (VehicleDlcResourceFile resource in models.Concat(textures))
        {
            string originalName = resource.FileName;
            string archiveName = originalName;
            if (oldSpawnName is not null && newSpawnName is not null)
                archiveName = RenameVehicleResource(originalName, oldSpawnName, newSpawnName);
            archiveModelNames[resource.FullPath] = archiveName;
        }

        VehicleDlcResourceFile[] audioFiles = options.IncludeAudio
            ? scan.Resources.Where(resource =>
                    resource.Kind is VehicleDlcResourceKind.AudioConfig or VehicleDlcResourceKind.AudioWavepack)
                .OrderBy(resource => resource.FullPath, StringComparer.OrdinalIgnoreCase)
                .ToArray()
            : Array.Empty<VehicleDlcResourceFile>();

        string fullArchivePath = Path.GetFullPath(archivePath);
        string? outputDirectory = Path.GetDirectoryName(fullArchivePath);
        if (string.IsNullOrEmpty(outputDirectory))
            throw new InvalidDataException("Folder tujuan arsip DLC tidak valid.");
        Directory.CreateDirectory(outputDirectory);

        var dataFiles = new List<DataFileEntry>();
        RpfFile dlcArchive = RpfFile.CreateNew(
            outputDirectory,
            Path.GetFileName(fullArchivePath),
            RpfEncryption.OPEN);
        RpfDirectoryEntry root = dlcArchive.Root
            ?? throw new InvalidDataException("CodeWalker tidak membuat root untuk dlc.rpf.");
        RpfDirectoryEntry x64 = EnsureDirectory(root, "x64");
        RpfFile vehiclesArchive = RpfFile.CreateNew(x64, "vehicles.rpf", RpfEncryption.OPEN);
        RpfDirectoryEntry vehiclesRoot = vehiclesArchive.Root
            ?? throw new InvalidDataException("CodeWalker tidak membuat root untuk vehicles.rpf.");

        int modelCount = 0;
        int textureCount = 0;
        var modelNamesWritten = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        VehicleDlcResourceFile[] modelAndTextureFiles = models.Concat(textures).ToArray();
        for (int index = 0; index < modelAndTextureFiles.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            VehicleDlcResourceFile resource = modelAndTextureFiles[index];
            string archiveName = archiveModelNames[resource.FullPath];
            byte[] bytes = File.ReadAllBytes(resource.FullPath);
            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            if (modelNamesWritten.TryGetValue(archiveName, out string? previousHash))
            {
                if (!previousHash.Equals(hash, StringComparison.Ordinal))
                    throw new InvalidDataException($"Nama resource duplikat berisi data berbeda: {archiveName}");
            }
            else
            {
                RpfFile.CreateFile(vehiclesRoot, archiveName, bytes);
                modelNamesWritten.Add(archiveName, hash);
                if (resource.Kind == VehicleDlcResourceKind.Model)
                    modelCount++;
                else
                    textureCount++;
            }

            progress?.Report(new VehicleDlcProgress(
                "Package",
                $"Mengemas {resource.FileName} ke x64\\vehicles.rpf",
                index + 1,
                modelAndTextureFiles.Length));
        }

        foreach (MetadataDefinition definition in MetadataDefinitions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!metadata.TryGetValue(definition.FileName, out XDocument? document))
                continue;

            RpfDirectoryEntry directory = EnsureDirectory(root, Path.GetDirectoryName(definition.PackagePath)!);
            RpfFile.CreateFile(directory, definition.FileName, SerializeXml(document));
            dataFiles.Add(new DataFileEntry(
                $"{deviceName}:/{definition.PackagePath.Replace('\\', '/')}",
                definition.FileType,
                definition.Contents,
                definition.Order));
        }

        int audioCount = 0;
        if (audioFiles.Length > 0)
        {
            RpfDirectoryEntry configDirectory = EnsureDirectory(root, @"x64\audio\config");
            RpfDirectoryEntry wavepackDirectory = EnsureDirectory(
                root,
                Path.Combine("x64", "audio", "sfx", deviceName));
            var audioHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (VehicleDlcResourceFile resource in audioFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                bool isWavepack = resource.Kind == VehicleDlcResourceKind.AudioWavepack;
                RpfDirectoryEntry targetDirectory = isWavepack ? wavepackDirectory : configDirectory;
                byte[] bytes = File.ReadAllBytes(resource.FullPath);
                string hash = Convert.ToHexString(SHA256.HashData(bytes));
                string resourceKey = $"{(isWavepack ? "awc" : "rel")}:{resource.FileName}";
                if (audioHashes.TryGetValue(resourceKey, out string? previousHash))
                {
                    if (!previousHash.Equals(hash, StringComparison.Ordinal))
                        throw new InvalidDataException($"Nama file audio duplikat berisi data berbeda: {resource.FileName}");
                    continue;
                }

                RpfFile.CreateFile(targetDirectory, resource.FileName, bytes);
                audioHashes.Add(resourceKey, hash);
                audioCount++;
                progress?.Report(new VehicleDlcProgress(
                    "Audio",
                    $"Mengemas audio {resource.FileName}",
                    audioCount,
                    audioFiles.Length));
            }

            VehicleDlcResourceFile[] relFiles = audioFiles
                .Where(resource => resource.Kind == VehicleDlcResourceKind.AudioConfig)
                .ToArray();
            foreach (VehicleDlcResourceFile relFile in relFiles)
            {
                string fileType = GetAudioRelFileType(relFile.FileName);
                dataFiles.Add(new DataFileEntry(
                    $"{deviceName}:/%PLATFORM%/audio/config/{relFile.FileName}",
                    fileType,
                    deviceName,
                    7));
            }

            if (audioFiles.Any(resource => resource.Kind == VehicleDlcResourceKind.AudioWavepack))
            {
                dataFiles.Add(new DataFileEntry(
                    $"{deviceName}:/%PLATFORM%/audio/sfx/{deviceName}",
                    "AUDIO_WAVEPACK",
                    deviceName,
                    8));
            }
        }

        if (options.GenerateSpawnNames && spawnNames.Length > 0)
        {
            string spawnNamesText = string.Join(Environment.NewLine, spawnNames) + Environment.NewLine;
            RpfFile.CreateFile(root, "spawn_names.txt", new UTF8Encoding(false).GetBytes(spawnNamesText));
        }

        string changeSetName = $"CS_{deviceName.ToUpperInvariant()}_DEFAULT";
        dataFiles.Add(new DataFileEntry(
            $"{deviceName}:/%PLATFORM%/vehicles.rpf",
            "RPF_FILE",
            "VEHICLES",
            6));
        dataFiles = dataFiles.OrderBy(entry => entry.Order).ThenBy(entry => entry.FileName, StringComparer.OrdinalIgnoreCase).ToList();

        RpfFile.CreateFile(root, "content.xml", CreateContentXml(dataFiles, changeSetName));
        RpfFile.CreateFile(root, "setup2.xml", CreateSetupXml(deviceName, changeSetName, dataFiles, options.Order));
        if (!File.Exists(fullArchivePath) || new FileInfo(fullArchivePath).Length == 0)
            throw new InvalidDataException("CodeWalker tidak berhasil menulis arsip dlc.rpf.");

        progress?.Report(new VehicleDlcProgress(
            "Complete",
            $"Paket selesai: {spawnNames.Length} kendaraan, {modelCount} model, {textureCount} tekstur, {audioCount} file audio."));
        return new VehicleDlcBuildResult(
            modelCount,
            textureCount,
            audioCount,
            metadata.Count,
            spawnNames,
            fullArchivePath);
    }

    private static Dictionary<string, XDocument> LoadAndMergeMetadata(
        VehicleDlcScanResult scan,
        bool normalizeEncoding,
        IProgress<VehicleDlcProgress>? progress,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, XDocument>(StringComparer.OrdinalIgnoreCase);
        VehicleDlcResourceFile[] metadataFiles = scan.Resources
            .Where(resource => resource.Kind == VehicleDlcResourceKind.Metadata)
            .OrderBy(resource => Array.FindIndex(MetadataDefinitions, definition =>
                definition.FileName.Equals(resource.MetadataName, StringComparison.OrdinalIgnoreCase)))
            .ThenBy(resource => resource.FullPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        for (int index = 0; index < metadataFiles.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            VehicleDlcResourceFile resource = metadataFiles[index];
            string fileName = resource.MetadataName!;
            XDocument source = LoadXml(resource.FullPath, normalizeEncoding, out bool repaired);
            if (repaired)
                progress?.Report(new VehicleDlcProgress(
                    "Metadata",
                    $"Auto-fix menutup tag XML yang hilang di akhir file: {resource.FileName}"));
            if (!result.TryGetValue(fileName, out XDocument? target))
                result.Add(fileName, source);
            else
                MergeMetadataDocument(target, source, fileName);

            progress?.Report(new VehicleDlcProgress(
                "Metadata",
                $"Memvalidasi dan menggabungkan {resource.FileName}",
                index + 1,
                metadataFiles.Length));
        }

        foreach (VehicleDlcResourceFile resource in scan.Resources.Where(resource =>
            resource.Kind == VehicleDlcResourceKind.OtherMetadata))
        {
            progress?.Report(new VehicleDlcProgress(
                "Metadata",
                $"Metadata belum memiliki pemetaan content.xml dan tidak dimasukkan: {resource.FileName}"));
        }

        return result;
    }

    private static XDocument LoadXml(string path, bool normalizeEncoding, out bool repaired)
    {
        repaired = false;
        if (!normalizeEncoding)
        {
            using var stream = File.OpenRead(path);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            });
            return XDocument.Load(reader, LoadOptions.None);
        }

        byte[] bytes = File.ReadAllBytes(path);
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            text = Encoding.Latin1.GetString(bytes);
        }

        text = text.TrimStart('\uFEFF');
        text = new string(text.Where(character =>
            !char.IsControl(character) || character is '\t' or '\r' or '\n').ToArray());
        try
        {
            return ParseXml(text);
        }
        catch (XmlException ex)
        {
            string? repairedText = TryCloseUnambiguousTagsAtEnd(text);
            if (repairedText is not null)
            {
                try
                {
                    XDocument repairedDocument = ParseXml(repairedText);
                    repaired = true;
                    return repairedDocument;
                }
                catch (XmlException)
                {
                }
            }
            throw new InvalidDataException(
                $"XML metadata tidak well-formed: {path}. Encoding/kontrol karakter sudah dinormalisasi; hanya tag penutup yang hilang di akhir file dapat diperbaiki otomatis. Periksa file sumber. {ex.Message}",
                ex);
        }
    }

    private static XDocument ParseXml(string text)
    {
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        });
        return XDocument.Load(reader, LoadOptions.None);
    }

    private static string? TryCloseUnambiguousTagsAtEnd(string text)
    {
        var openTags = new Stack<string>();
        int index = 0;
        while (index < text.Length)
        {
            int open = text.IndexOf('<', index);
            if (open < 0)
                break;

            if (open + 1 >= text.Length)
                return null;
            if (text.AsSpan(open).StartsWith("<!--", StringComparison.Ordinal))
            {
                int commentEnd = text.IndexOf("-->", open + 4, StringComparison.Ordinal);
                if (commentEnd < 0)
                    return null;
                index = commentEnd + 3;
                continue;
            }
            if (text.AsSpan(open).StartsWith("<![CDATA[", StringComparison.Ordinal))
            {
                int cdataEnd = text.IndexOf("]]>", open + 9, StringComparison.Ordinal);
                if (cdataEnd < 0)
                    return null;
                index = cdataEnd + 3;
                continue;
            }
            if (text.AsSpan(open).StartsWith("<!", StringComparison.Ordinal))
                return null;
            if (text.AsSpan(open).StartsWith("<?", StringComparison.Ordinal))
            {
                int instructionEnd = text.IndexOf("?>", open + 2, StringComparison.Ordinal);
                if (instructionEnd < 0)
                    return null;
                index = instructionEnd + 2;
                continue;
            }

            bool isClosing = text[open + 1] == '/';
            int nameStart = open + (isClosing ? 2 : 1);
            int cursor = nameStart;
            while (cursor < text.Length &&
                !char.IsWhiteSpace(text[cursor]) &&
                text[cursor] is not '/' and not '>')
                cursor++;
            if (cursor == nameStart)
                return null;
            string tagName = text[nameStart..cursor];

            char quote = '\0';
            int tagEnd = -1;
            for (int scan = cursor; scan < text.Length; scan++)
            {
                char character = text[scan];
                if (quote != '\0')
                {
                    if (character == quote)
                        quote = '\0';
                }
                else if (character is '\'' or '"')
                {
                    quote = character;
                }
                else if (character == '>')
                {
                    tagEnd = scan;
                    break;
                }
            }
            if (tagEnd < 0 || quote != '\0')
                return null;

            if (isClosing)
            {
                if (openTags.Count == 0 || !openTags.Pop().Equals(tagName, StringComparison.Ordinal))
                    return null;
            }
            else
            {
                int lastContent = tagEnd - 1;
                while (lastContent >= cursor && char.IsWhiteSpace(text[lastContent]))
                    lastContent--;
                bool isSelfClosing = lastContent >= cursor && text[lastContent] == '/';
                if (!isSelfClosing)
                {
                    if (openTags.Contains(tagName, StringComparer.Ordinal))
                        return null;
                    openTags.Push(tagName);
                }
            }
            index = tagEnd + 1;
        }

        if (openTags.Count == 0)
            return null;

        var repaired = new StringBuilder(text);
        foreach (string tagName in openTags)
            repaired.Append("</").Append(tagName).Append('>');
        return repaired.ToString();
    }

    private static void MergeMetadataDocument(XDocument destination, XDocument source, string fileName)
    {
        if (destination.Root is null || source.Root is null ||
            destination.Root.Name != source.Root.Name)
            throw new InvalidDataException($"Root XML antar file {fileName} tidak cocok.");
        MergeElements(destination.Root, source.Root, fileName);
    }

    private static void MergeElements(XElement destination, XElement source, string fileName)
    {
        foreach (XElement sourceChild in source.Elements())
        {
            XElement[] candidates = destination.Elements(sourceChild.Name).ToArray();
            if (sourceChild.Name.LocalName.Equals("Item", StringComparison.OrdinalIgnoreCase))
            {
                string? key = GetMetadataItemKey(sourceChild);
                XElement? match = key is null
                    ? candidates.FirstOrDefault(candidate => XNode.DeepEquals(candidate, sourceChild))
                    : candidates.FirstOrDefault(candidate =>
                        GetMetadataItemKey(candidate)?.Equals(key, StringComparison.OrdinalIgnoreCase) == true);
                if (match is null)
                {
                    destination.Add(new XElement(sourceChild));
                    continue;
                }
                if (!XNode.DeepEquals(match, sourceChild))
                    throw new InvalidDataException(
                        $"Metadata {fileName} memiliki Item duplikat '{key ?? "tanpa kunci"}' dengan isi berbeda; proses dihentikan agar data kendaraan tidak tertimpa.");
                continue;
            }

            XElement? existing = candidates.FirstOrDefault(candidate =>
                SameDiscriminatorAttributes(candidate, sourceChild));
            if (existing is null)
            {
                destination.Add(new XElement(sourceChild));
                continue;
            }

            if (sourceChild.HasElements && existing.HasElements)
            {
                MergeElements(existing, sourceChild, fileName);
                continue;
            }

            if (!XNode.DeepEquals(existing, sourceChild))
                throw new InvalidDataException(
                    $"Metadata {fileName} memiliki nilai '{sourceChild.Name.LocalName}' yang berbeda; gabungan otomatis dibatalkan agar tidak menimpa data.");
        }
    }

    private static bool SameDiscriminatorAttributes(XElement left, XElement right)
    {
        string[] discriminatorNames = { "type", "name" };
        foreach (string name in discriminatorNames)
        {
            string? leftValue = left.Attribute(name)?.Value;
            string? rightValue = right.Attribute(name)?.Value;
            if (!string.Equals(leftValue, rightValue, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private static string? GetMetadataItemKey(XElement item)
    {
        string[] keyNames = { "modelName", "handlingName", "kitName", "name", "model" };
        foreach (string keyName in keyNames)
        {
            string? value = item.Elements()
                .FirstOrDefault(element => element.Name.LocalName.Equals(keyName, StringComparison.OrdinalIgnoreCase))
                ?.Value.Trim();
            if (!string.IsNullOrEmpty(value))
                return $"{keyName}:{value}";
        }
        return null;
    }

    private static string[] GetSpawnNames(
        IReadOnlyDictionary<string, XDocument> metadata,
        VehicleDlcScanResult scan)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (metadata.TryGetValue("vehicles.meta", out XDocument? vehicles))
        {
            foreach (XElement element in vehicles.Descendants()
                .Where(element => element.Name.LocalName.Equals("modelName", StringComparison.OrdinalIgnoreCase)))
            {
                string name = element.Value.Trim();
                if (name.Length > 0)
                    names.Add(name);
            }
        }

        if (names.Count == 0)
            names.UnionWith(scan.SpawnModelNames);
        return names.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static void RenameMetadataValues(
        IEnumerable<XDocument> documents,
        string oldName,
        string newName)
    {
        foreach (XDocument document in documents)
        {
            foreach (XElement element in document.Descendants().Where(element =>
                element.Name.LocalName is "modelName" or "txdName"))
            {
                if (element.Value.Trim().Equals(oldName, StringComparison.OrdinalIgnoreCase))
                    element.Value = newName;
            }
        }
    }

    private static string RenameVehicleResource(string fileName, string oldName, string newName)
    {
        string extension = Path.GetExtension(fileName);
        string stem = Path.GetFileNameWithoutExtension(fileName);
        if (stem.Equals(oldName, StringComparison.OrdinalIgnoreCase))
            return newName + extension;
        if (stem.StartsWith(oldName + "_", StringComparison.OrdinalIgnoreCase))
            return newName + stem[oldName.Length..] + extension;
        return fileName;
    }

    private static string GetAudioRelFileType(string fileName)
    {
        if (fileName.EndsWith(".dat54.rel", StringComparison.OrdinalIgnoreCase))
            return "AUDIO_SOUNDDATA";
        if (fileName.EndsWith(".dat10.rel", StringComparison.OrdinalIgnoreCase))
            return "AUDIO_SYNTHDATA";
        return "AUDIO_GAMEDATA";
    }

    private static byte[] SerializeXml(XDocument document)
    {
        if (document.Declaration is not null)
            document.Declaration.Encoding = "utf-8";
        using var stream = new MemoryStream();
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = true,
            OmitXmlDeclaration = document.Declaration is null
        };
        using (XmlWriter writer = XmlWriter.Create(stream, settings))
            document.Save(writer);
        return stream.ToArray();
    }

    private static byte[] CreateContentXml(
        IReadOnlyList<DataFileEntry> dataFiles,
        string changeSetName)
    {
        XElement[] filenames = dataFiles
            .Select(entry => new XElement("Item", entry.FileName))
            .ToArray();
        var dataFileItems = dataFiles.Select(entry =>
            new XElement("Item",
                new XElement("filename", entry.FileName),
                new XElement("fileType", entry.FileType),
                new XElement("overlay", new XAttribute("value", "true")),
                new XElement("disabled", new XAttribute("value", "false")),
                new XElement("persistent", new XAttribute("value", "true")),
                new XElement("contents", entry.Contents)));
        var changeSet = new XElement("Item",
            new XElement("changeSetName", changeSetName),
            new XElement("filesToEnable", filenames.Select(filename => new XElement(filename))),
            new XElement("filesToDisable"),
            new XElement("txdToLoad"),
            new XElement("txdToUnload"));

        var document = new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XElement("CDataFileMgr__ContentsOfDataFileXml",
                new XElement("disabledFiles"),
                new XElement("includedXmlFiles"),
                new XElement("includedDataFiles", filenames.Select(filename => new XElement(filename))),
                new XElement("dataFiles", dataFileItems),
                new XElement("contentChangeSets", changeSet),
                new XElement("patchFiles")));
        return SerializeXml(document);
    }

    private static byte[] CreateSetupXml(
        string deviceName,
        string changeSetName,
        IReadOnlyList<DataFileEntry> dataFiles,
        int order)
    {
        uint nameHash = JenkHash.GenHash(deviceName);
        string timestamp = $"0x{DateTimeOffset.UtcNow.ToUnixTimeSeconds():X8}";
        XElement changeSet = new("Item",
            new XElement("changeSetName", changeSetName),
            new XElement("filesToEnable", dataFiles.Select(entry => new XElement("Item", entry.FileName))));
        var document = new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XElement("SSetupData",
                new XElement("deviceName", deviceName),
                new XElement("datFile", "content.xml"),
                new XElement("timeStamp", timestamp),
                new XElement("nameHash", nameHash.ToString(CultureInfo.InvariantCulture)),
                new XElement("contentChangeSets", changeSet),
                new XElement("order", new XAttribute("value", order))));
        return SerializeXml(document);
    }

    private static RpfDirectoryEntry EnsureDirectory(RpfDirectoryEntry root, string relativePath)
    {
        RpfDirectoryEntry current = root;
        foreach (string segment in relativePath.Split(
            new[] { '\\', '/' },
            StringSplitOptions.RemoveEmptyEntries))
        {
            current = current.Directories.FirstOrDefault(directory =>
                directory.Name.Equals(segment, StringComparison.OrdinalIgnoreCase))
                ?? RpfFile.CreateDirectory(current, segment);
        }
        return current;
    }

    private static string ValidateDlcName(string raw)
    {
        string name = (raw ?? "").Trim().ToLowerInvariant();
        if (name.Length is 0 or > 48 ||
            name.Any(character => !((character >= 'a' && character <= 'z') ||
                (character >= '0' && character <= '9') || character == '_')))
            throw new InvalidDataException("Nama folder DLC hanya boleh berisi huruf ASCII, angka, dan garis bawah (maksimal 48 karakter).");
        return name;
    }

    private static string ValidateSpawnName(string name)
    {
        if (name.Length is 0 or > 63 ||
            name.Any(character => !((character >= 'a' && character <= 'z') ||
                (character >= 'A' && character <= 'Z') ||
                (character >= '0' && character <= '9') || character == '_')))
            throw new InvalidDataException("Nama spawn hanya boleh berisi huruf ASCII, angka, dan garis bawah (maksimal 63 karakter).");
        return name.ToLowerInvariant();
    }
}
