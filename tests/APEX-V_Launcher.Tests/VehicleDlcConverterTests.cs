using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Xml.Linq;
using ApexVLauncher;
using CodeWalker.GameFiles;

namespace APEX_V_Launcher.Tests;

public sealed class VehicleDlcConverterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"apexv-dlc-test-{Guid.NewGuid():N}");

    [Fact]
    public async Task RpfDispatcherUsesTheSameStaThreadForEachOperation()
    {
        using var dispatcher = new RpfOperationDispatcher();

        var first = await dispatcher.InvokeAsync(() =>
            (Thread.CurrentThread.ManagedThreadId, Thread.CurrentThread.GetApartmentState()));
        var second = await dispatcher.InvokeAsync(() =>
            (Thread.CurrentThread.ManagedThreadId, Thread.CurrentThread.GetApartmentState()));

        Assert.Equal(first.Item1, second.Item1);
        Assert.Equal(ApartmentState.STA, first.Item2);
        Assert.Equal(ApartmentState.STA, second.Item2);
    }

    [Fact]
    public void ScanFindsNestedResourcesAndMergesSpawnPreviewAcrossSources()
    {
        string first = Path.Combine(_root, "resource-one");
        string second = Path.Combine(_root, "resource-two");
        WriteResource(first, "models/adder.yft", "data/a/vehicles.meta",
            CreateVehiclesMeta(("adder", "adder")));
        WriteResource(second, "elsewhere/zentorno.yft", "config/vehicles.meta",
            CreateVehiclesMeta(("zentorno", "zentorno")));
        WriteResource(first, "textures/adder.ytd", "placeholder.txt", "unused");
        WriteResource(second, "other/zentorno_hi.yft", "placeholder-2.txt", "unused");

        VehicleDlcScanResult scan = VehicleResourceScanner.Scan(
            new[] { first, second },
            Path.Combine(_root, "temp"));

        Assert.Equal(3, scan.ModelFileCount);
        Assert.Equal(1, scan.TextureFileCount);
        Assert.Equal(new[] { "adder", "zentorno" }, scan.SpawnModelNames);
        Assert.Equal(1, scan.Vehicles.Single(vehicle => vehicle.SpawnName == "adder").ModelFileCount);
        Assert.Equal(2, scan.Vehicles.Single(vehicle => vehicle.SpawnName == "zentorno").ModelFileCount);
    }

    [Fact]
    public void ScanExtractsZipIntoTemporaryDirectoryAndCanCleanIt()
    {
        string archivePath = Path.Combine(_root, "vehicle.zip");
        Directory.CreateDirectory(_root);
        using (ZipArchive archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            WriteZipEntry(archive, "odd/layout/car.yft", new byte[] { 82, 83, 67, 55 });
            WriteZipEntry(archive, "odd/config/vehicles.meta",
                Encoding.UTF8.GetBytes(CreateVehiclesMeta(("car", "car"))));
        }

        VehicleDlcScanResult scan = VehicleResourceScanner.Scan(
            new[] { archivePath },
            Path.Combine(_root, "temp"));
        string extractionDirectory = Assert.Single(scan.TemporaryDirectories);
        Assert.True(Directory.Exists(extractionDirectory));
        Assert.Equal(new[] { "car" }, scan.SpawnModelNames);

        scan.DeleteTemporaryFiles();

        Assert.False(Directory.Exists(extractionDirectory));
    }

    [Fact]
    public void AddonArchiveExtractsItsSingleDlcRpf()
    {
        string archivePath = Path.Combine(_root, "addon_pack.zip");
        string extractionDirectory = Path.Combine(_root, "extracted");
        Directory.CreateDirectory(_root);
        using (ZipArchive archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            WriteZipEntry(archive, "addon/dlc.rpf", new byte[] { 1, 2, 3 });

        string extractedRpf = OpenIvEngine.ExtractAddonArchive(archivePath, extractionDirectory);

        Assert.Equal(Path.Combine(extractionDirectory, "addon", "dlc.rpf"), extractedRpf);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(extractedRpf));
    }

    [Fact]
    public void AddonArchiveRejectsMissingOrAmbiguousDlcRpf()
    {
        string missingArchive = Path.Combine(_root, "missing.zip");
        string multipleArchive = Path.Combine(_root, "multiple.zip");
        Directory.CreateDirectory(_root);
        using (ZipArchive archive = ZipFile.Open(missingArchive, ZipArchiveMode.Create))
            WriteZipEntry(archive, "readme.txt", new byte[] { 1 });
        using (ZipArchive archive = ZipFile.Open(multipleArchive, ZipArchiveMode.Create))
        {
            WriteZipEntry(archive, "first/dlc.rpf", new byte[] { 1 });
            WriteZipEntry(archive, "second/dlc.rpf", new byte[] { 2 });
        }

        Assert.Throws<InvalidDataException>(() =>
            OpenIvEngine.ExtractAddonArchive(missingArchive, Path.Combine(_root, "missing-out")));
        InvalidDataException ambiguous = Assert.Throws<InvalidDataException>(() =>
            OpenIvEngine.ExtractAddonArchive(multipleArchive, Path.Combine(_root, "multiple-out")));
        Assert.Contains("2 file dlc.rpf", ambiguous.Message);
    }

    [Fact]
    public void AddonFolderNameComesFromTheDlcRpfParentAndIgnoresArchiveRoot()
    {
        string extractionRoot = Path.Combine(_root, "extracted");

        Assert.Equal(
            "actual_pack",
            OpenIvEngine.GetAddonSourceFolderName(
                Path.Combine(extractionRoot, "actual_pack", "dlc.rpf"),
                extractionRoot));
        Assert.Null(OpenIvEngine.GetAddonSourceFolderName(
            Path.Combine(extractionRoot, "dlc.rpf"),
            extractionRoot));
    }

    [Fact]
    public void ScanRejectsArchivePathTraversal()
    {
        string archivePath = Path.Combine(_root, "unsafe.zip");
        Directory.CreateDirectory(_root);
        using (ZipArchive archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            WriteZipEntry(archive, "../outside.yft", new byte[] { 82, 83, 67, 55 });

        Assert.Throws<InvalidDataException>(() => VehicleResourceScanner.Scan(
            new[] { archivePath },
            Path.Combine(_root, "temp")));
        Assert.False(File.Exists(Path.Combine(_root, "outside.yft")));
    }

    [Fact]
    public void BuilderMergesMetadataAndRegistersOnlyFilesThatExistInRpf()
    {
        string first = Path.Combine(_root, "pack-one");
        string second = Path.Combine(_root, "pack-two");
        WriteResource(first, "stream/adder.yft", "data/vehicles.meta",
            CreateVehiclesMeta(("adder", "adder")));
        WriteResource(second, "stream/zentorno.yft", "data/vehicles.meta",
            CreateVehiclesMeta(("zentorno", "zentorno")));
        WriteText(first, "data/a/carcols.meta", CreateCarColsMeta("kit_adder"));
        WriteText(second, "data/b/carcols.meta", CreateCarColsMeta("kit_zentorno"));
        WriteBytes(first, "audio/a/adder_sounds.dat54.rel", new byte[] { 1, 2, 3 });
        WriteBytes(second, "audio/b/adder.awc", new byte[] { 4, 5, 6 });

        VehicleDlcScanResult scan = VehicleResourceScanner.Scan(
            new[] { first, second },
            Path.Combine(_root, "temp"));
        string outputPath = Path.Combine(_root, "output", "dlc.rpf");

        VehicleDlcBuildResult result = VehicleDlcBuilder.CreateArchive(
            scan,
            outputPath,
            "test_pack",
            null,
            new VehicleDlcBuildOptions(true, true, true, 4));

        Assert.Equal(new[] { "adder", "zentorno" }, result.SpawnModelNames);
        Assert.Equal(2, result.ModelFileCount);
        Assert.Equal(2, result.AudioFileCount);
        Assert.Equal(2, result.MetadataFileCount);
        (string packFolder, string deviceName) = OpenIvEngine.ReadAddonDlcIdentity(outputPath);
        Assert.Equal("test_pack", packFolder);
        Assert.Equal("dlc_test_pack", deviceName);
        Assert.Equal("test_pack", OpenIvEngine.ResolveAddonPackFolderName("test_pack", packFolder));
        Assert.Throws<InvalidDataException>(() =>
            OpenIvEngine.ResolveAddonPackFolderName("archive_name", packFolder));

        var archive = new RpfFile(outputPath, "dlc.rpf");
        archive.ScanStructure(null, null);
        RpfDirectoryEntry root = Assert.IsType<RpfDirectoryEntry>(archive.Root);
        XDocument content = ReadRootXml(archive, root, "content.xml");
        XElement[] dataFiles = content.Root!.Element("dataFiles")!.Elements("Item").ToArray();
        string[] types = dataFiles.Select(item => item.Element("fileType")!.Value).ToArray();
        Assert.Equal(
            new[] { "VEHICLE_METADATA_FILE", "CARCOLS_FILE", "RPF_FILE", "AUDIO_SOUNDDATA", "AUDIO_WAVEPACK" },
            types);
        Assert.DoesNotContain(dataFiles, item => item.Element("filename")!.Value.Contains("handling.meta"));
        Assert.Contains(dataFiles, item => item.Element("filename")!.Value.Contains("levels/gta5/vehicles.meta"));

        XElement enabled = content.Root.Element("contentChangeSets")!
            .Element("Item")!.Element("filesToEnable")!;
        Assert.Equal(types.Length, enabled.Elements("Item").Count());

        XDocument setup = ReadRootXml(archive, root, "setup2.xml");
        Assert.Equal("4", setup.Root!.Element("order")!.Attribute("value")!.Value);
        Assert.False(string.IsNullOrWhiteSpace(setup.Root.Element("timeStamp")!.Value));
        Assert.Contains(root.Files!, entry => entry.Name.Equals("spawn_names.txt", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(root.Directories!, directory => directory.Name.Equals("x64", StringComparison.OrdinalIgnoreCase));

        XDocument mergedCarCols = ReadDirectoryXml(archive, root, "common\\data", "carcols.meta");
        Assert.Equal(2, mergedCarCols.Descendants("Item").Count());
    }

    [Fact]
    public void ConverterCanInstallAndRollbackDlcInGameRoot()
    {
        string source = Path.Combine(_root, "root-install-source");
        WriteResource(source, "stream/car.yft", "data/vehicles.meta",
            CreateVehiclesMeta(("car", "car")));
        VehicleDlcScanResult scan = VehicleResourceScanner.Scan(
            new[] { source },
            Path.Combine(_root, "temp"));
        var engine = new OpenIvEngine(_root);

        VehicleDlcOperationResult result = engine.BuildVehicleAddonDlc(
            scan,
            "root_pack",
            null,
            autoInstall: true,
            autoRegister: false,
            Path.Combine(_root, "generated"),
            new VehicleDlcBuildOptions(false, false, false, 1),
            installToGameRoot: true);

        string expectedArchive = Path.Combine(_root, "update", "x64", "dlcpacks", "root_pack", "dlc.rpf");
        Assert.True(result.Ok, result.Message);
        Assert.Equal(expectedArchive, result.ArchivePath);
        Assert.True(File.Exists(expectedArchive));
        Assert.False(File.Exists(Path.Combine(_root, "mods", "update", "x64", "dlcpacks", "root_pack", "dlc.rpf")));

        VehicleDlcHistoryItem history = Assert.Single(engine.GetVehicleDlcHistory());
        var rollback = engine.RollbackVehicleDlc(history.Id);

        Assert.True(rollback.Ok, rollback.Message);
        Assert.False(File.Exists(expectedArchive));
    }

    [Fact]
    public void TextEditorSavesRpfEntryAndCreatesArchiveBackup()
    {
        string archivePath = Path.Combine(_root, "update", "update.rpf");
        Directory.CreateDirectory(Path.GetDirectoryName(archivePath)!);
        RpfFile archive = RpfFile.CreateNew(_root, @"update\update.rpf");
        RpfFile.CreateFile(archive.Root!, "settings.xml", Encoding.UTF8.GetBytes("<Settings>old</Settings>"));
        archive.ScanStructure(null, null);
        RpfFileEntry entry = Assert.Single(archive.Root!.Files!);
        var engine = new OpenIvEngine(_root);
        typeof(OpenIvEngine)
            .GetField("_currentRpf", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(engine, archive);

        string backupPath = engine.SaveTextEntry("settings.xml", "<Settings>new</Settings>");

        Assert.True(File.Exists(backupPath));
        var savedArchive = new RpfFile(archivePath, @"update\update.rpf");
        savedArchive.ScanStructure(null, null);
        RpfFileEntry savedEntry = Assert.Single(savedArchive.Root!.Files!);
        Assert.Equal("<Settings>new</Settings>", Encoding.UTF8.GetString(savedArchive.ExtractFile(savedEntry)!));
    }

    [Fact]
    public void AddonRegistrationReadsAndUpdatesDlclistInUpdateRpf()
    {
        string updateRpfPath = Path.Combine(_root, "mods", "update", "update.rpf");
        Directory.CreateDirectory(Path.GetDirectoryName(updateRpfPath)!);
        RpfFile archive = RpfFile.CreateNew(_root, @"mods\update\update.rpf");
        RpfDirectoryEntry common = RpfFile.CreateDirectory(archive.Root!, "common");
        RpfDirectoryEntry data = RpfFile.CreateDirectory(common, "data");
        RpfFile.CreateFile(
            data,
            "dlclist.xml",
            Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><DLCList><Paths /></DLCList>"));
        archive.ScanStructure(null, null);
        var engine = new OpenIvEngine(_root);
        MethodInfo addDlc = typeof(OpenIvEngine).GetMethod(
            "AddDlcToUpdateRpf",
            BindingFlags.Instance | BindingFlags.NonPublic)!;

        bool added = (bool)addDlc.Invoke(engine, new object[] { updateRpfPath, "addon_test" })!;

        Assert.True(added);
        var savedArchive = new RpfFile(updateRpfPath, @"mods\update\update.rpf");
        savedArchive.ScanStructure(null, null);
        RpfDirectoryEntry savedRoot = Assert.IsType<RpfDirectoryEntry>(savedArchive.Root);
        XDocument savedList = ReadDirectoryXml(savedArchive, savedRoot, @"common\data", "dlclist.xml");
        Assert.Contains(
            savedList.Descendants("Item").Select(item => item.Value),
            value => value == "dlcpacks:/addon_test/");
        Assert.Single(Directory.GetFiles(engine.RpfBackupRoot, "*.bak"));
    }

    [Fact]
    public void BuilderRejectsConflictingDuplicateMetadataInsteadOfOverwriting()
    {
        string first = Path.Combine(_root, "first");
        string second = Path.Combine(_root, "second");
        WriteResource(first, "stream/car.yft", "data/vehicles.meta",
            CreateVehiclesMeta(("car", "car")));
        WriteResource(second, "stream/other.yft", "data/vehicles.meta",
            CreateVehiclesMeta(("car", "different_txd")));
        VehicleDlcScanResult scan = VehicleResourceScanner.Scan(
            new[] { first, second },
            Path.Combine(_root, "temp"));

        Assert.Throws<InvalidDataException>(() => VehicleDlcBuilder.CreateArchive(
            scan,
            Path.Combine(_root, "output", "dlc.rpf"),
            "conflict_pack",
            null,
            new VehicleDlcBuildOptions(true, false, false, 1)));
    }

    [Fact]
    public void BuilderCanCloseOnlyUnambiguousEndOfFileMetadataTags()
    {
        string source = Path.Combine(_root, "broken-tail");
        WriteBytes(source, "stream/car.yft", new byte[] { 82, 83, 67, 55 });
        WriteText(source, "config/vehicles.meta",
            "<CVehicleModelInfo__InitDataList><InitDatas><Item><modelName>car</modelName><txdName>car</txdName>");
        VehicleDlcScanResult scan = VehicleResourceScanner.Scan(
            new[] { source },
            Path.Combine(_root, "temp"));

        Assert.Throws<System.Xml.XmlException>(() => VehicleDlcBuilder.CreateArchive(
            scan,
            Path.Combine(_root, "strict", "dlc.rpf"),
            "strict_pack",
            null,
            new VehicleDlcBuildOptions(false, false, false, 1)));

        VehicleDlcBuildResult result = VehicleDlcBuilder.CreateArchive(
            scan,
            Path.Combine(_root, "repaired", "dlc.rpf"),
            "repaired_pack",
            null,
            new VehicleDlcBuildOptions(true, false, false, 1));

        Assert.Equal(new[] { "car" }, result.SpawnModelNames);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private static void WriteResource(string root, string resourcePath, string metaPath, string metaText)
    {
        WriteBytes(root, resourcePath, new byte[] { 82, 83, 67, 55 });
        WriteText(root, metaPath, metaText);
    }

    private static void WriteBytes(string root, string relativePath, byte[] bytes)
    {
        string path = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private static void WriteText(string root, string relativePath, string text) =>
        WriteBytes(root, relativePath, Encoding.UTF8.GetBytes(text));

    private static string CreateVehiclesMeta(params (string Model, string Txd)[] vehicles)
    {
        var root = new XElement("CVehicleModelInfo__InitDataList",
            new XElement("residentTxd", "vehshare"),
            new XElement("InitDatas",
                vehicles.Select(vehicle =>
                    new XElement("Item",
                        new XElement("modelName", vehicle.Model),
                        new XElement("txdName", vehicle.Txd)))));
        return new XDocument(root).ToString();
    }

    private static string CreateCarColsMeta(string kitName) =>
        new XDocument(new XElement("CVehicleModelInfoVarGlobal",
            new XElement("Kits",
                new XElement("Item",
                    new XElement("kitName", kitName)))))
            .ToString();

    private static void WriteZipEntry(ZipArchive archive, string entryName, byte[] bytes)
    {
        ZipArchiveEntry entry = archive.CreateEntry(entryName);
        using Stream stream = entry.Open();
        stream.Write(bytes);
    }

    private static XDocument ReadRootXml(RpfFile archive, RpfDirectoryEntry root, string name)
    {
        RpfFileEntry entry = Assert.Single(root.Files!, file =>
            file.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        byte[] bytes = archive.ExtractFile(entry)
            ?? throw new InvalidDataException($"Unable to read {name} from generated RPF.");
        return XDocument.Parse(Encoding.UTF8.GetString(bytes));
    }

    private static XDocument ReadDirectoryXml(
        RpfFile archive,
        RpfDirectoryEntry root,
        string directoryPath,
        string name)
    {
        RpfDirectoryEntry current = root;
        foreach (string segment in directoryPath.Split('\\', StringSplitOptions.RemoveEmptyEntries))
            current = Assert.Single(current.Directories!, directory =>
                directory.Name.Equals(segment, StringComparison.OrdinalIgnoreCase));
        RpfFileEntry entry = Assert.Single(current.Files!, file =>
            file.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        byte[] bytes = archive.ExtractFile(entry)
            ?? throw new InvalidDataException($"Unable to read {name} from generated RPF.");
        return XDocument.Parse(Encoding.UTF8.GetString(bytes));
    }
}
