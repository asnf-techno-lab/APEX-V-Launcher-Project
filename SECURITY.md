# Security Policy

## Supported Version

| Version | Supported |
| --- | --- |
| 1.9.20 | Yes |
| Older versions | No |

## Reporting a Vulnerability

Please report suspected vulnerabilities through GitHub's private vulnerability reporting:

1. Open the repository's **Security** tab.
2. Select **Report a vulnerability**.
3. Include affected version, reproduction steps, impact, and any relevant logs or proof of concept.

Do not publish an exploitable proof of concept or sensitive details in a public issue before a fix is available.

For a bug that is not security-sensitive, open a regular [GitHub issue](https://github.com/asnf-techno-lab/APEX-V-Launcher-Project/issues).

## Data and Network Behavior

APEX-V primarily operates on local game files and Windows processes. The application may download the Microsoft Visual C++ Redistributable from `https://aka.ms/vs/17/release/vc_redist.x64.exe` when the user invokes the optional VC++ runtime installer.

No license key or account credential is required to use APEX-V. Do not place secrets or personal credentials in source files, logs, release descriptions, or issue reports.

## Binary Verification

Release executables and bundled ASI plugins may trigger antivirus or Windows SmartScreen warnings. Unsigned or newly built binaries and game-modding plugins are frequently analyzed heuristically.

Before running a release:

- Download it only from this repository's official **Releases** page.
- Verify the file size and SHA-256 digest published with the release, when provided.
- Submit the specific file to VirusTotal or another reputable scanner when verification is required.
- Review source code and build locally if you need an independently reproducible binary.

For a local build:

```powershell
dotnet restore APEX-V_Launcher.csproj
dotnet publish APEX-V_Launcher.csproj `
  --configuration Release `
  --runtime win-x64 `
  --self-contained true `
  --output Publish_Dev_Output

Get-FileHash Publish_Dev_Output\APEX-V_DevEdition.exe -Algorithm SHA256
```

An antivirus warning should not be treated as proof of a vulnerability. It should also not be ignored: report the exact filename, SHA-256 hash, antivirus engine, and alert text so it can be investigated.

## Safe Usage

- Back up the GTA V directory before installing mods or editing RPF files.
- Avoid running modified executables from untrusted mirrors or re-uploaded archives.
- Keep Windows and antivirus protection enabled.
- Review installed add-on DLCs and restore backups if conflicts occur.

## Dependency Security

APEX-V uses NuGet and native third-party components, including CodeWalker.Core and SharpCompress. Dependencies and bundled plugin binaries should be pinned, reviewed, and updated when security fixes are available.
