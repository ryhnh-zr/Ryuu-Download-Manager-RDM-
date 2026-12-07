# RDM · Ryuu Download Manager

Your free download manager for direct HTTP and HTTPS links.

| Platform | Release asset | Launch |
| --- | --- | --- |
| Windows x64 | RDM-Setup-1.5.1.exe or portable ZIP | Run the installer or extract the ZIP and open RDM.exe. |
| macOS, Apple Silicon | RDM-1.5.1-osx-arm64.tar.gz | Extract the archive and open RDM.app. |
| macOS, Intel | RDM-1.5.1-osx-x64.tar.gz | Extract the archive and open RDM.app. |
| Desktop Linux, x86-64 | RDM-1.5.1-linux-x64.tar.gz | Extract the archive and run ./RDM/RDM from the extracted directory. |

[Download from GitHub Releases](https://github.com/ryhnh-zr/Ryuu-Download-Manager-RDM-/releases)

The Windows client uses WPF. The macOS and Linux clients are an initial Avalonia desktop port sharing the transfer engine. The port provides the five-slot queue, pause and resume, scheduling while running, history, destination selection, theme and language settings, and global speed and concurrency controls. The Windows tray, advanced per-file interface and history filters are Windows features in this release. The macOS bundles have no Developer ID signature or Apple notarization. Linux needs a graphical desktop with X11 or XWayland and system libraries for .NET and Avalonia.

All packages include the .NET runtime. Download queue data stays local. On Windows RDM uses DPAPI. The portable client encrypts its state using AES-GCM with a local user-readable key. Back up the state directory and key together for recovery.

## Build

Use the .NET 10 SDK. On Windows run work/installer/build-release.ps1. To publish the portable client, run the following command with linux-x64, osx-arm64 or osx-x64 as the runtime identifier.

```sh
dotnet publish work/RdmDesktop -c Release -r linux-x64 --self-contained true -o publish
python3 work/RdmDesktop/package.py publish RDM-1.5.1-linux-x64.tar.gz linux-x64 1.5.1
```

The desktop smoke workflow starts the app in an isolated profile, downloads a local test fixture, checks its bytes and history entry, rebuilds the interface and closes the app.
