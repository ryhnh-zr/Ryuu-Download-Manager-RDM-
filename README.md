# Ryuu Download Manager (RDM) for Windows

Ryuu Download Manager is a free Windows x64 download manager for direct HTTP and HTTPS links. It can download up to five files at once, resume supported transfers, schedule downloads and remember save folders by file type.

[Download the Windows installer](https://github.com/ryhnh-zr/Ryuu-Download-Manager-RDM-/releases/latest) · [Project website](https://ryhnh-zr.github.io/Ryuu-Download-Manager-RDM-/)

![RDM Windows download queue with progress indicators](docs/rdm-downloads.png)

## Windows 1.5.4

The installer and portable ZIP include the .NET runtime. The interface supports Persian, English, Arabic, Spanish, French, Simplified Chinese, Japanese and Korean. The installer uses the same eight languages. Queue and history are encrypted locally using Windows DPAPI.

مدیر دانلود رایگان ریو برای ویندوز، با رابط فارسی، صف پنج دانلود هم‌زمان، زمان‌بندی و ادامهٔ دانلود فایل‌های پشتیبانی‌شده. برای نصب، فایل RDM-Setup را از آخرین انتشار دریافت کنید.

## Build and test

Use the .NET 10 SDK on Windows. Run work/installer/build-release.ps1 to create the installer and portable archive. The integration suite in work/AriaFetch.TestRunner uses work/AriaFetch/test_server.py on localhost port 8765. The WPF smoke suite is in work/RdmVisualSmoke.
