using System.IO;

namespace ApexVLauncher;

public enum VehicleDlcResourceKind
{
    Model,
    Texture,
    AudioWavepack,
    AudioConfig,
    Metadata,
    OtherMetadata
}

public sealed record VehicleDlcResourceFile(
    string FullPath,
    string FileName,
    VehicleDlcResourceKind Kind,
    string? MetadataName = null);

public sealed record VehicleDlcPreviewVehicle(
    string SpawnName,
    int ModelFileCount,
    int TextureFileCount,
    int AudioFileCount,
    int MetadataFileCount);

public sealed record VehicleDlcProgress(
    string Phase,
    string Message,
    int Completed = 0,
    int Total = 0);

public sealed record VehicleDlcBuildOptions(
    bool NormalizeMetadataXml,
    bool IncludeAudio,
    bool GenerateSpawnNames,
    int Order);

public sealed record VehicleDlcBuildResult(
    int ModelFileCount,
    int TextureFileCount,
    int AudioFileCount,
    int MetadataFileCount,
    IReadOnlyList<string> SpawnModelNames,
    string ArchivePath);

public sealed record VehicleDlcOperationResult(
    bool Ok,
    string Message,
    string ArchivePath,
    IReadOnlyList<string> SpawnModelNames);

public sealed record VehicleDlcConflictStatus(
    bool FolderExists,
    bool RegisteredInDlcList,
    string Message);

public sealed class VehicleDlcInstallRecord
{
    public string Id { get; set; } = "";
    public string DlcName { get; set; } = "";
    public DateTime InstalledAtUtc { get; set; }
    public bool HadPreviousDlc { get; set; }
    public bool HadModsUpdateArchive { get; set; }
    public bool RegisteredNewEntry { get; set; }
    public bool CreatedModsUpdateArchive { get; set; }
    public bool InstalledToGameRoot { get; set; }
    public bool HadUpdateArchive { get; set; }
    public bool CreatedUpdateArchive { get; set; }
    public bool RolledBack { get; set; }
}

public sealed record VehicleDlcHistoryItem(
    string Id,
    string DlcName,
    string InstalledAt,
    bool CanRollback,
    string Status);

public sealed record VehicleDlcSourceItem(string FullPath, string DisplayName);

public sealed class VehicleDlcScanResult
{
    public IReadOnlyList<string> SourcePaths { get; }
    public IReadOnlyList<VehicleDlcResourceFile> Resources { get; }
    public IReadOnlyList<VehicleDlcPreviewVehicle> Vehicles { get; }
    public IReadOnlyList<string> SpawnModelNames { get; }
    public IReadOnlyList<string> Warnings { get; }
    public IReadOnlyList<string> TemporaryDirectories { get; }

    public int ModelFileCount => Resources.Count(resource => resource.Kind == VehicleDlcResourceKind.Model);
    public int TextureFileCount => Resources.Count(resource => resource.Kind == VehicleDlcResourceKind.Texture);
    public int AudioFileCount => Resources.Count(resource =>
        resource.Kind is VehicleDlcResourceKind.AudioConfig or VehicleDlcResourceKind.AudioWavepack);
    public int MetadataFileCount => Resources.Count(resource =>
        resource.Kind is VehicleDlcResourceKind.Metadata or VehicleDlcResourceKind.OtherMetadata);

    internal VehicleDlcScanResult(
        IReadOnlyList<string> sourcePaths,
        IReadOnlyList<VehicleDlcResourceFile> resources,
        IReadOnlyList<VehicleDlcPreviewVehicle> vehicles,
        IReadOnlyList<string> spawnModelNames,
        IReadOnlyList<string> warnings,
        IReadOnlyList<string> temporaryDirectories)
    {
        SourcePaths = sourcePaths;
        Resources = resources;
        Vehicles = vehicles;
        SpawnModelNames = spawnModelNames;
        Warnings = warnings;
        TemporaryDirectories = temporaryDirectories;
    }

    public void DeleteTemporaryFiles()
    {
        List<Exception>? errors = null;
        foreach (string directory in TemporaryDirectories)
        {
            try
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                (errors ??= new List<Exception>()).Add(ex);
            }
        }

        if (errors is not null)
            throw new AggregateException("Gagal membersihkan folder ekstraksi sementara.", errors);
    }
}
