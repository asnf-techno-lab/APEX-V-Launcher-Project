# APEX-V Developer Edition

![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11-blue)
![Framework](https://img.shields.io/badge/framework-.NET%2010%20WPF-512BD4)
![Game](https://img.shields.io/badge/game-GTA%20V%20Legacy-orange)
![License](https://img.shields.io/badge/license-MIT-green)

**APEX-V Developer Edition** is a Windows desktop toolkit for GTA V Legacy modding, RPF/OIV archive work, add-on vehicle DLC management, GTA V configuration, and tactical game launching.

> [!IMPORTANT]
> APEX-V is designed for **GTA V Legacy** (`GTA5.exe`). It is not supported for GTA V Enhanced.

## Features

- **Tactical launcher:** hardware and game-directory detection, CPU affinity and priority controls, process watchdog, RAM monitoring, and crash diagnostics.
- **Mod and ASI manager:** enable or disable supported plugins and scripts, isolate mod loaders in Vanilla Mode, and unblock downloaded files.
- **RPF and OIV tools:** browse and edit supported RPF archives and install OIV packages with rollback support.
- **Vehicle DLC tools:** add vehicle/ped DLCs from folders or archives and convert compatible FiveM vehicle resources into an add-on SP structure.
- **Game configuration:** validate and back up `gameconfig.xml`, manage `settings.xml`, and build `commandline.txt`.
- **Diagnostics:** filter mod logs, check core components, compute file checksums, clean test artifacts, and generate handover reports.

## Requirements

- Windows 10 or Windows 11, 64-bit
- GTA V Legacy
- .NET 10 SDK for building from source
- Visual Studio 2022 with the **.NET desktop development** workload, or VS Code with C# tooling

Release executables and third-party bundled assets may require additional Windows runtimes or their own licenses.

## Install

Download the latest release from [Releases](https://github.com/asnf-techno-lab/APEX-V-Launcher-Project/releases). Review the release description and scan downloaded files before installation.

The source does not currently include a standalone installer project. The executable can be run from a release folder or built locally.

## Build from Source

```powershell
git clone https://github.com/asnf-techno-lab/APEX-V-Launcher-Project.git
cd APEX-V-Launcher-Project

dotnet restore APEX-V_Launcher.csproj
dotnet build APEX-V_Launcher.csproj --configuration Release
dotnet test tests/APEX-V_Launcher.Tests/APEX-V_Launcher.Tests.csproj
```

To publish a self-contained Windows x64 build:

```powershell
dotnet publish APEX-V_Launcher.csproj `
  --configuration Release `
  --runtime win-x64 `
  --self-contained true `
  --output Publish_Dev_Output
```

WPF applications must be built on Windows; the project targets `net10.0-windows`.

## Project Layout

```text
APEX-V-Launcher-Project/
├── APEX-V_Launcher.csproj
├── App.xaml / App.xaml.cs
├── MainWindow.xaml / MainWindow.xaml.cs
├── Theme.xaml
├── LauncherEngine.cs
├── OpenIvEngine.cs
├── RpfOperationDispatcher.cs
├── RpfTextEditorWindow.cs
├── VehicleDlcBuilder.cs
├── VehicleDlcModels.cs
├── VehicleResourceScanner.cs
├── LocalizationService.cs
├── OpenIV.asi
├── openCameraV.asi
└── tests/
    └── APEX-V_Launcher.Tests/
```

## Safety and Backups

Always back up the GTA V directory and `mods` folder before modifying RPF archives or installing DLC. APEX-V includes validation and rollback features for supported operations, but third-party mods can still conflict or corrupt a game installation.

For binary verification and scanner behavior, see [SECURITY.md](SECURITY.md).

## Contributing

Report reproducible bugs or request features through [GitHub Issues](https://github.com/asnf-techno-lab/APEX-V-Launcher-Project/issues). Include:

- Windows and GTA V build versions
- APEX-V version
- Steps to reproduce
- Relevant logs without personal or authentication data

## License

APEX-V is licensed under the [MIT License](LICENSE).

## Credits

- Concept, architecture, and development: M. Nabil Irza Prawira, ASNF Techno Lab
- CodeWalker: GTA V archive and data format handling
- SharpCompress: ZIP, RAR, and 7z archive support
- OpenIV Team: bundled ASI plugin assets

## Disclaimer

APEX-V is an independent community project. It is not affiliated with, endorsed by, or sponsored by Rockstar Games or Take-Two Interactive.
