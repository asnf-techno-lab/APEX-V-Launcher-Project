\# Changelog



All notable changes to \*\*APEX-V Developer Edition\*\* will be documented in this file.



\## - "Althau An" (2026-12-21)

\### Added

\- \*\*Dashboard \& Tactical Launch:\*\* Hardware/storage scanner, game build detector, CPU affinity/priority manager, temporary High Performance power profile switcher, and live RAM/crash watchdog.

\- \*\*Mod \& ASI Manager:\*\* One-click toggle for `.asi` plugins and scripts, Vanilla Mode isolation, and automatic `Zone.Identifier` unblocking.

\- \*\*OpenIV Engine (RPF / .OIV):\*\* RPF archive explorer, entry extractor/replacer, built-in modal XML/text editor (`RpfTextEditorWindow`), and `.oiv` package installer with rollback history.

\- \*\*Add-On DLC \& FiveM-to-SP Converter:\*\* Multi-archive DLC installer (`ZIP`/`RAR`/`7z`/folders) with strict `setup2.xml`/`content.xml` identity validation and `dlclist.xml` conflict detection, plus a FiveM vehicle resource to SP `dlc.rpf` converter.

\- \*\*GameConfig \& Graphics Manager:\*\* Safe `gameconfig.xml` backup/validation/restore alongside `settings.xml` presets and `commandline.txt` builder.

\- \*\*Per-User Windows Installer (`APEX-V\_Installer`):\*\* Non-admin installation to `%LocalAppData%\\Programs\\APEX-V` with automated Desktop and Start Menu shortcuts.



\### Fixed

\- \*\*RPF Threading Stability:\*\* Moved all RPF archive read, edit, import, and delete operations onto a dedicated STA worker (`RpfOperationDispatcher`) to eliminate cross-thread UI access exceptions.

\- \*\*Archive Encryption Order:\*\* Fixed `update.rpf` read order prior to switching archive encryption flags when updating `dlclist.xml`.

\- \*\*Installer Payload Resolution:\*\* Fixed payload directory lookup to reliably resolve relative to the running installer executable path.

