\# APEX-V Developer Edition (`v1.9.20` — Codename: \*"Althau An"\*)



!\[Platform](https://shields.io)

!\[Framework](https://shields.io)

!\[Target Game](https://shields.io)

!\[License](https://shields.io)



\*\*APEX-V Developer Edition\*\* is an all-in-one desktop modding toolkit, RPF/.OIV archive manager, FiveM-to-SinglePlayer vehicle converter, and tactical launcher built specifically for \*\*Grand Theft Auto V Legacy (`GTA5.exe`)\*\*.



Developed by \*\*ASNF Techno Lab\*\*, APEX-V consolidates daily modding workflows, archive inspection, configuration editing, and runtime diagnostics into a single responsive native Windows application—eliminating the need to constantly juggle multiple disconnected utilities.



> \*\*Compatibility Notice:\*\* APEX-V is built strictly for \*\*GTA V Legacy (`GTA5.exe`)\*\*. It is \*\*not\*\* compatible with \*GTA V Enhanced\*.



\---



\## Key Features \& Modules



\### 1. Dashboard \& Tactical Session Launch

\* \*\*Automatic Environment \& Hardware Detection:\*\* Scans your GTA V Legacy directory, build version, CPU cores/threads, GPU configuration, RAM usage, and disk storage type (NVMe/SATA SSD or HDD).

\* \*\*Component Health Check:\*\* Verifies the presence and status of core modding dependencies including ASI Loader (`dinput8.dll`), `ScriptHookV`, `ScriptHookVDotNet`, and limit adjusters.

\* \*\*CPU Affinity, Priority \& Power Optimization:\*\* Launches the game with customizable CPU priority and temporary High Performance power profile management, automatically restoring system defaults upon exit.

\* \*\*Live Crash \& Freeze Watchdog:\*\* Monitors session duration, active/peak RAM usage, hang detection, and translates crash exit codes into readable diagnostic reports saved under `APEX-V\_Logs`.



\### 2. Mod \& ASI Manager

\* \*\*Non-Destructive Toggle Control:\*\* Enable or disable supported `.asi` plugins and scripts with a single click without permanently deleting files from your game directory.

\* \*\*Instant Vanilla Mode:\*\* Safely isolate mod loaders to run a clean, unmodded session whenever needed.

\* \*\*Zone.Identifier Unblocker:\*\* Automatically removes Windows download security blocks from newly downloaded mod archives and libraries.



\### 3. OpenIV Engine (RPF Browser \& `.OIV` Package Installer)

\* \*\*STA-Thread-Safe RPF Operations:\*\* Powered by a dedicated single-threaded apartment dispatcher (`RpfOperationDispatcher`) and `CodeWalker.Core` to browse, search, extract, replace, or delete entries inside `.rpf` archives without UI freezes or cross-thread exceptions.

\* \*\*Built-In XML \& Text Editor:\*\* Edit `dlclist.xml`, `gameconfig.xml`, `vehicles.meta`, `handling.meta`, and other configuration entries directly inside RPF archives.

\* \*\*`.OIV` Package Installer with Rollback:\*\* Previews and installs compatible `.oiv` mod packages while maintaining rollback snapshots so failed or conflicting installations can be reverted safely.



\### 4. Add-On DLC Installer \& FiveM-to-SP Vehicle Converter

\* \*\*Multi-Format Add-On DLC Installation:\*\* Install add-on vehicle/ped DLCs directly from extracted folders, standalone `dlc.rpf` files, or `.zip` / `.rar` / `.7z` archives.

\* \*\*Strict DLC Identity Validation:\*\* Cross-checks internal `setup2.xml` (`<deviceName>`) and `content.xml` paths against the target `dlcpacks` folder name before registering into `dlclist.xml`, preventing broken entries or duplicate conflicts.

\* \*\*FiveM-to-SP Resource Converter:\*\* Scans compatible FiveM vehicle resources (`stream/` models \& textures + `data/` `.meta` files), previews detected vehicles, and packages them into a valid Single Player `dlc.rpf` structure. \*(Note: Designed for compatible vehicle resources; does not convert complex FiveM server scripts or MLO maps).\*



\### 5. GameConfig \& Advanced Graphics Manager

\* \*\*GameConfig Manager:\*\* Load, validate XML structure, backup, and restore `gameconfig.xml` safely before adding heavy vehicle packs.

\* \*\*Graphics \& `commandline.txt` Builder:\*\* Apply quick resolution/performance presets (`720p`, `768p`, `1080p`), edit `settings.xml`, and generate custom `commandline.txt` launch flags.



\### 6. Live Mod Debugger, Integrity \& Handover Tools

\* \*\*Log Filtering:\*\* Parses launcher and mod logs (`ScriptHookV.log`, `ScriptHookVDotNet.log`) with instant filtering for `ERROR` and `WARNING` entries.

\* \*\*Core Integrity \& Cleanup:\*\* Verifies core game files, computes SHA-256 checksums, cleans leftover testing logs/dumps, and generates system/game handover reports.



\### 7. Per-User Windows Installer (`APEX-V\_Installer`)

\* Installs \*\*APEX-V Developer Edition\*\* into `%LocalAppData%\\Programs\\APEX-V` without requiring Administrator privileges.

\* Automatically creates \*\*Desktop\*\* and \*\*Start Menu\*\* shortcuts and validates payload integrity prior to installation.



\---



\## Project Architecture



```text

APEX-V-Launcher-Project/

├── APEX-V\_Launcher.csproj          # Main WPF application project file

├── App.xaml / App.xaml.cs          # Application entry point \& global resource dictionary

├── MainWindow.xaml / .cs           # Primary UI shell, navigation \& event orchestration

├── Theme.xaml                      # Unified modern Slate/Emerald Fluent-inspired theme

├── LauncherEngine.cs               # Process launcher, CPU affinity, power \& watchdog engine

├── OpenIvEngine.cs                 # RPF archive manipulation, .OIV installer \& rollback logic

├── RpfOperationDispatcher.cs       # Dedicated STA worker thread for thread-safe RPF/WPF ops

├── RpfTextEditorWindow.cs          # Built-in modal editor for in-archive XML/text files

├── VehicleResourceScanner.cs       # Recursive scanner for FiveM vehicle streams \& metadata

├── VehicleDlcBuilder.cs            # Dynamic content.xml, setup2.xml \& dlc.rpf packager

├── VehicleDlcModels.cs             # Data models for vehicle conversion \& validation

├── LocalizationService.cs          # UI localization strings \& status formatting

├── APEX-V\_Installer/               # Standalone per-user Windows installer project

└── tests/

&#x20;   └── APEX-V\_Launcher.Tests/      # Unit \& integration test suite (13/13 passing)

```



\---



\## Building from Source



\### Prerequisites

\* \*\*Windows 10 / Windows 11 (x64)\*\*

\* \*\*.NET SDK\*\* (matching the target framework defined in `APEX-V\_Launcher.csproj`)

\* \*\*Visual Studio 2022\*\* (with \*.NET desktop development\* workload) or \*\*VS Code\*\* with C# Dev Kit

\* Required third-party libraries referenced by the project (`CodeWalker.Core.dll`, `SharpCompress.dll`, `SharpDX.dll`, `OpenIV.asi`, `openCameraV.asi`)



\### Build \& Run Unit Tests

```powershell

dotnet restore APEX-V\_Launcher.csproj

dotnet build APEX-V\_Launcher.csproj -c Release

dotnet test tests/APEX-V\_Launcher.Tests/APEX-V\_Launcher.Tests.csproj

```



\### Publish Self-Contained Release

```powershell

dotnet publish APEX-V\_Launcher.csproj -c Release -r win-x64 --self-contained true -o Publish\_Dev\_Output

```



\---



\## Roadmap (`v1.9.20` → `v6.0.0`)

\* \*\*`v1.9.20` (\*"Althau An"\*):\*\* Initial public full release featuring core launcher, STA-safe RPF/.OIV engine, DLC validator, FiveM-to-SP vehicle converter, GameConfig manager, and per-user installer.

\* \*\*`v2.x`:\*\* Community feedback patches, enhanced large-archive `.rpf` safeguards, and lightweight update notifications.

\* \*\*`v3.x`:\*\* Expanded batch conversion workflows and asset inspection utilities.

\* \*\*`v4.x`:\*\* One-click multi-mod profile switching (Vanilla / Lore-Friendly / Custom Packs).

\* \*\*`v5.x`:\*\* Modular extension support and memory footprint optimizations.

\* \*\*`v6.0.0` (\*"Arai End"\*):\*\* Final Long-Term Support (LTS) milestone release.



\---



\## Credits \& Third-Party Acknowledgments

\* \*\*Concept, Architecture \& Development:\*\* M. Nabil Irza Prawira (\*\*ASNF Techno Lab\*\*)

\* \*\*CodeWalker.Core:\*\* \[dexyfex](https://github.com) — GTA V RPF archive \& data format handling

\* \*\*SharpCompress:\*\* \[Adam Hathcock](https://github.com) — Multi-format archive extraction (ZIP, RAR, 7z)

\* \*\*SharpDX:\*\* \[Alexandre Mutel](https://github.com) — DirectX interop wrapper

\* \*\*OpenIV.asi \& openCameraV.asi:\*\* OpenIV Team — ASI plugins for `mods` folder redirection



\---



\## Disclaimer

APEX-V is an independent community modding utility created for single-player offline use in \*\*GTA V Legacy\*\*. It is not affiliated with, endorsed by, or connected to Rockstar Games or Take-Two Interactive. Always back up your game files and `mods` directory before modifying `.rpf` archives.

