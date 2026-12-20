\# Security \& Binary Verification Policy



\## Why Antivirus / Automated Scanners May Flag Releases

Compiled releases of \*\*APEX-V Developer Edition\*\* (`APEX-V\_Installer.exe` and `APEX-V\_DevEdition.exe`) are self-contained .NET Windows executables distributed without a commercial EV Code Signing certificate. Automated scanners (such as Windows SmartScreen or VirusTotal heuristics) may occasionally flag unsigned single-file .NET executables or game-modding ASI plugins (`OpenIV.asi`, `openCameraV.asi`) as false positives.



\## Verification \& Transparency

\- \*\*100% Open Source:\*\* All application logic, RPF/DLC builders, process launchers, and installer scripts are publicly auditable in this repository.

\- \*\*No Network Telemetry or Credential Harvesting:\*\* APEX-V operates locally on the user's GTA V Legacy installation directory and Windows power/process APIs. It does not transmit user data to external servers.

\- \*\*Reproducible Builds:\*\* Users and platform moderators can inspect the source files (`\*.cs`, `\*.xaml`) and compile the binaries directly from source using standard .NET SDK tooling (`dotnet publish`).



\## Reporting a Vulnerability or Bug

If you discover a bug, RPF handling issue, or security concern, please open an issue on this GitHub repository or contact \*\*ASNF Techno Lab\*\* via the official mod pages on GTA5-Mods or Nexus Mods.



