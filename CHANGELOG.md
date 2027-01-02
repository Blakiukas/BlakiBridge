# Changelog

## 1.0.9

Drag the cyan dots to adjust each corner crossing independently. Double-click a dot to restore its automatic 45° limit. BlakiBridge pauses pointer correction while a game or another app confines the cursor. Daily update checks are on by default. You can turn them off in About. BlakiBridge never installs updates automatically.

## 1.0.6

Enable Cross corners to move diagonally across gaps between monitors. The cyan outline shows the available crossings. Undo restores your last monitor move. This release also fixes physical gap handling and adds a manual update check in About.

## 1.0.5 — 2026-11-26

BlakiBridge now detects horizontal and vertical crossings across gaps in your monitor layout. Multiple monitors can share one edge. The pointer chooses the calibrated interval at the crossing position. Open Adjust to review the detected pairs.

## 1.0.4 — 2026-11-12

- Fixed an incorrect cursor jump after mouse input was interrupted and resumed on another monitor, including a case that could move a window unexpectedly.
- The pointer engine now detects an outdated monitor position and resets its movement baseline before applying scaling or screen-boundary mapping.
- BlakiBridge is now open source under the MIT License. Use, modification, redistribution and sale are permitted under that license.
- Setup, Portable and Microsoft Store packages include the license, privacy information and third-party notices.

The fix does not remove Windows input restrictions when an application with higher privileges is active.

### Downloads

- **Setup.exe** installs for your Windows account. It is unsigned, so Windows may display an unknown-publisher or SmartScreen warning.
- **Portable ZIP** runs after extracting the entire archive into a writable folder. Keep the existing `Data` folder when updating. Windows startup is unavailable in portable mode.
- **Source ZIP** contains the source code and build instructions.
- **SHA256SUMS.txt** provides checksums for the downloadable files.

Close the running copy through its tray menu before updating. Existing settings and diagnostics should be preserved.

Microsoft Store updates are published after Microsoft's certification process.

