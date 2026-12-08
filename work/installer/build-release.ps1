$ErrorActionPreference = 'Stop'
$workRoot = Split-Path -Parent $PSScriptRoot
$workspaceRoot = Split-Path -Parent $workRoot
$project = Join-Path $workRoot 'AriaFetch\AriaFetch.csproj'
$dotnet = Join-Path $workRoot 'dotnet10\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) {
    $dotnetCommand = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if ($dotnetCommand) { $dotnet = $dotnetCommand.Source }
}
if (-not (Test-Path -LiteralPath $dotnet)) { throw '.NET 10 SDK was not found.' }
$sdkVersion = (& $dotnet --version).Trim()
if ($sdkVersion -notmatch '^10\.') { throw "The build requires .NET 10 SDK; found $sdkVersion" }
$env:DOTNET_ROOT = Split-Path -Parent $dotnet
$env:DOTNET_CLI_HOME = Join-Path $workRoot 'installer\.dotnet-cli'
$nugetPackages = if ($env:RDM_NUGET_PACKAGES) { $env:RDM_NUGET_PACKAGES } else { Join-Path $workRoot 'installer\nuget-packages' }
$env:NUGET_PACKAGES = $nugetPackages
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$setupSource = Join-Path $PSScriptRoot 'Setup.cs'
$setupIcon = Join-Path $workRoot 'AriaFetch\ryuu.ico'
$setupFont = Join-Path $workRoot 'AriaFetch\Assets\Fonts\Vazirmatn-Regular.ttf'
$setupMascot = Join-Path $workRoot 'AriaFetch\Assets\ryuu-mascot.png'
$outputDirectory = Join-Path $workspaceRoot 'outputs'
$appDirectory = Join-Path $outputDirectory 'RDM'
$publishDirectory = $appDirectory
$payloadZip = Join-Path $PSScriptRoot 'RDM.Payload.zip'
$installer = Join-Path $outputDirectory 'RDM-Setup-1.5.6.exe'
$portableZip = Join-Path $outputDirectory 'RDM-win-x64.zip'
$sourceZip = Join-Path $outputDirectory 'RDM-source.zip'
$checksumFile = Join-Path $outputDirectory 'RDM-SHA256.txt'

New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
if (Test-Path -LiteralPath $appDirectory) {
    $resolvedAppOutput = (Resolve-Path -LiteralPath $appDirectory).Path
    if (-not $resolvedAppOutput.StartsWith($outputDirectory, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe old app output path.' }
    Remove-Item -LiteralPath $resolvedAppOutput -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $appDirectory | Out-Null
if (Test-Path -LiteralPath $payloadZip) { Remove-Item -LiteralPath $payloadZip -Force }

& $dotnet restore $project -r win-x64 -p:SelfContained=true -p:NuGetAudit=false --ignore-failed-sources --source 'https://api.nuget.org/v3/index.json'
if ($LASTEXITCODE -ne 0) { throw "App restore failed with exit code $LASTEXITCODE" }
& $dotnet publish $project -c Release --no-restore -o $publishDirectory -r win-x64 --self-contained true -p:DebugType=None
if ($LASTEXITCODE -ne 0) { throw "App publish failed with exit code $LASTEXITCODE" }

Set-Content -Path (Join-Path $publishDirectory 'راهنما.txt') -Encoding utf8 -Value @'
RDM — Ryuu Download Manager — نسخهٔ ۱.۵

نصب
فایل RDM-Setup.exe را اجرا کنید. نصب فقط برای حساب کاربری فعلی انجام می‌شود و دسترسی مدیر نمی‌خواهد. میان‌بر منوی Start ساخته می‌شود و ساخت میان‌بر دسکتاپ اختیاری است. حذف برنامه از فهرست Apps/Programs ویندوز یا Uninstall.exe انجام می‌شود؛ صف و فایل‌های دانلودشده پاک نمی‌شوند.

اجرا و استفاده
یک یا چند نشانی مستقیم HTTP/HTTPS وارد کنید؛ هر لینک در یک خط باشد. برای افزودن فهرست لینک‌های کپی‌شده، در پنجرهٔ اصلی Ctrl+V بزنید. حداکثر پنج فایل هم‌زمان اجرا می‌شوند و بقیه در صف می‌مانند. فایل‌های خروجی فقط پس از تکمیل دریافت به نام نهایی تبدیل می‌شوند. ظاهر، لوگو و تصویرهای انیمه‌ای از طرح اصلی RDM استفاده می‌کنند؛ زبان فارسی/انگلیسی و تم روشن/تیره از تنظیمات قابل تغییر است. فونت Vazirmatn همراه برنامه بسته‌بندی شده است.

زمان‌بندی
گزینهٔ «شروع زمان‌بندی‌شده» را فعال کنید و تاریخ و ساعت محلی را انتخاب کنید؛ قالب ساعت ۲۴ ساعته مثل ۱۸:۴۵ است. زمان‌بندی در صف ذخیره می‌شود و بعد از بستن و بازکردن RDM هم باقی می‌ماند. برای شروع دقیق در زمان تعیین‌شده، RDM باید باز باشد؛ اگر برنامه بسته باشد، مورد زمان‌بندی‌شده پس از اجرای دوبارهٔ RDM شروع می‌شود.

کنترل سرعت
- سطح اتصال هر فایل بین ۱ تا ۱۶ قابل تنظیم است. سطح بالاتر تعداد درخواست‌های موازی بیشتر و گاهی سرعت بالاتر می‌دهد؛ سرور ممکن است آن را نپذیرد.
- حداقل سطح، کمترین سطح مجاز پس از افت خودکار در خطاهای سازگاری است.
- سقف سرعت کل بین ۰ تا ۱۰۰ MB/s قابل تنظیم است؛ صفر یعنی بدون سقف.
- سطح‌های اتصال برای دانلودهای جدید تنظیم می‌شوند؛ سقف سرعت کل هنگام اجرا فوراً تغییر می‌کند.
- سرعت هر فایل و مجموع سرعت در برنامه اندازه‌گیری می‌شود. سرعت واقعی تابع سرور، شبکه و نوع لینک است و عددی برای همهٔ سایت‌ها تضمین نمی‌شود.
- برای تقسیم موازی امن، سرور باید Range و یک شناسهٔ پایدار فایل (ETag قوی یا Last-Modified) ارائه کند؛ در غیر این صورت دانلود تک‌اتصالی انجام می‌شود. فایل‌های تغییرکرده هنگام ادامه با بخش‌های قدیمی ترکیب نمی‌شوند.
- اگر سرور hash معتبر ندهد، برنامه نمی‌تواند اصالت رمزنگاری‌شدهٔ فایل را مستقل اثبات کند؛ اندازه و شناسهٔ نسخه را بررسی می‌کند.

امنیت و پیش‌نیاز
- Windows x64 لازم است؛ .NET 10 Runtime داخل فایل نصب گنجانده شده و جداگانه نصب نمی‌خواهد.
- نصب per-user است، دسترسی مدیر نمی‌خواهد، HTTPS از اعتبارسنجی پیش‌فرض گواهی ویندوز استفاده می‌کند و تغییرمسیر HTTPS به HTTP رد می‌شود.
- صف دانلود و نشانی‌های آن با DPAPI ویندوز و entropy وابسته به شناسهٔ حساب فعلی رمزگذاری می‌شوند؛ برنامه هیچ آمار یا تاریخچه‌ای برای سازنده نمی‌فرستد.
- نام فایل‌های دریافتی پاک‌سازی می‌شود، فایل موجود بازنویسی نمی‌شود، ورودی صف هنگام بارگذاری بازاعتبارسنجی می‌شود، و دانلود تکمیل‌نشده فایل نهایی منتشر نمی‌کند.
- اگر صف خراب باشد یا با حساب ویندوز دیگری رمزگشایی نشود، فایل قبلی حفظ می‌شود و خودکار بازنویسی نمی‌شود.
- برای فایل‌های دانلودشده نشانگر Windows Internet Zone ثبت می‌شود تا ویندوز منشأ اینترنتی آن‌ها را بداند.
- این نسخه لینک مستقیم HTTP/HTTPS دارد. افزونه مرورگر، دانلود سرویس‌های ویدیویی، HLS/DASH، تورنت، و ورود اختصاصی سایت‌ها ندارد.
- فایل نصب در این نسخه گواهی تجاری امضای کد ندارد؛ ممکن است SmartScreen هشدار ناشر ناشناس نمایش دهد.
'@

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($publishDirectory, $payloadZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
$csc = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw '.NET Framework C# compiler was not found.' }
$framework = Split-Path -Parent $csc
& $csc /nologo /target:winexe /platform:x64 "/out:$installer" "/win32icon:$setupIcon" "/resource:$payloadZip,RDM.Payload.zip" "/resource:$setupFont,RDM.Vazirmatn.ttf" "/resource:$setupMascot,RDM.RyuuMascot.png" `
    "/reference:$framework\System.Windows.Forms.dll" "/reference:$framework\System.Drawing.dll" `
    "/reference:$framework\System.IO.Compression.dll" "/reference:$framework\System.IO.Compression.FileSystem.dll" $setupSource
if ($LASTEXITCODE -ne 0) { throw "Setup compilation failed with exit code $LASTEXITCODE" }

$verify = Start-Process -FilePath $installer -ArgumentList '--verify-payload' -PassThru -Wait -NoNewWindow
if ($verify.ExitCode -ne 0) { throw "Installer payload verification failed with exit code $($verify.ExitCode)" }
Remove-Item -LiteralPath $payloadZip -Force

foreach ($archive in @($portableZip, $sourceZip)) {
    if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force }
}
[System.IO.Compression.ZipFile]::CreateFromDirectory($appDirectory, $portableZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

$sourceStaging = Join-Path $PSScriptRoot 'source-staging'
if (Test-Path -LiteralPath $sourceStaging) {
    $resolvedStaging = (Resolve-Path -LiteralPath $sourceStaging).Path
    if (-not $resolvedStaging.StartsWith($PSScriptRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe source staging cleanup path.' }
    Remove-Item -LiteralPath $resolvedStaging -Recurse -Force
}
$sourceWork = Join-Path $sourceStaging 'work'
$sourceApp = Join-Path $sourceWork 'AriaFetch'
$sourceTests = Join-Path $sourceWork 'AriaFetch.TestRunner'
$sourceInstaller = Join-Path $sourceWork 'installer'
New-Item -ItemType Directory -Force -Path $sourceApp, $sourceTests, $sourceInstaller | Out-Null
$appSourceFiles = @('AriaFetch.csproj', 'app.manifest', 'App.xaml', 'App.xaml.cs', 'DownloadJob.cs', 'DownloadInfrastructure.cs', 'AccelerationPolicy.cs', 'DownloadManager.cs', 'MainWindow.xaml', 'MainWindow.xaml.cs', 'RdmDialogs.cs', 'UiText.cs', 'ThemeManager.cs', 'NuGet.Config', 'ryuu.ico', 'make_ryuu_icon.ps1', 'test_server.py', 'make_icon.py')
foreach ($file in $appSourceFiles) { Copy-Item -LiteralPath (Join-Path $workRoot "AriaFetch\$file") -Destination $sourceApp -Force }
New-Item -ItemType Directory -Force -Path (Join-Path $sourceApp 'Assets') | Out-Null
Copy-Item -LiteralPath (Join-Path $workRoot 'AriaFetch\Assets\ryuu-mascot.png') -Destination (Join-Path $sourceApp 'Assets') -Force
Copy-Item -LiteralPath (Join-Path $workRoot 'AriaFetch\Assets\sakura-night.png') -Destination (Join-Path $sourceApp 'Assets') -Force
Copy-Item -LiteralPath (Join-Path $workRoot 'AriaFetch\Assets\Fonts') -Destination (Join-Path $sourceApp 'Assets') -Recurse -Force
Copy-Item -LiteralPath (Join-Path $workRoot 'AriaFetch\Assets\FileIcons') -Destination (Join-Path $sourceApp 'Assets') -Recurse -Force
Copy-Item -LiteralPath (Join-Path $workRoot 'AriaFetch\Assets\Icons') -Destination (Join-Path $sourceApp 'Assets') -Recurse -Force
Copy-Item -LiteralPath (Join-Path $workRoot 'AriaFetch.TestRunner\AriaFetch.TestRunner.csproj') -Destination $sourceTests -Force
Copy-Item -LiteralPath (Join-Path $workRoot 'AriaFetch.TestRunner\NuGet.Config') -Destination $sourceTests -Force
Copy-Item -LiteralPath (Join-Path $workRoot 'AriaFetch.TestRunner\Program.cs') -Destination $sourceTests -Force
foreach ($file in @('Setup.cs', 'build-release.ps1', 'SOURCE-README-fa.txt')) { Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $sourceInstaller -Force }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'SOURCE-README-fa.txt') -Destination (Join-Path $sourceStaging 'راهنمای-منبع.txt') -Force
[System.IO.Compression.ZipFile]::CreateFromDirectory($sourceStaging, $sourceZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

$outputResolved = (Resolve-Path -LiteralPath $outputDirectory).Path
$expectedOutput = (Join-Path $workspaceRoot 'outputs').TrimEnd('\')
if (-not [string]::Equals($outputResolved.TrimEnd('\'), $expectedOutput, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected outputs directory; refusing stale-output cleanup.' }
$staleNames = @('AriaFetch', 'AriaFetch-Setup.exe', 'AriaFetch-SHA256.txt', 'AriaFetch-source.zip', 'AriaFetch-win-x64.zip')
foreach ($name in $staleNames) {
    $stalePath = Join-Path $outputResolved $name
    if (Test-Path -LiteralPath $stalePath) {
        $resolvedStale = (Resolve-Path -LiteralPath $stalePath).Path
        $expectedStale = Join-Path $outputResolved $name
        if (-not [string]::Equals($resolvedStale.TrimEnd('\'), $expectedStale.TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe stale-output cleanup path.' }
        Remove-Item -LiteralPath $resolvedStale -Recurse -Force
    }
}
$checksums = @($installer, $portableZip, $sourceZip) | ForEach-Object { "$(Get-FileHash -LiteralPath $_ -Algorithm SHA256 | Select-Object -ExpandProperty Hash)  $([IO.Path]::GetFileName($_))" }
Set-Content -LiteralPath $checksumFile -Encoding ascii -Value $checksums

# Keep only the distributable archives; the extracted payload and staging tree are reproducible build intermediates.
foreach ($temporaryDirectory in @($appDirectory, $sourceStaging)) {
    if (Test-Path -LiteralPath $temporaryDirectory) {
        $resolvedTemporary = (Resolve-Path -LiteralPath $temporaryDirectory).Path
        if ($temporaryDirectory -eq $appDirectory) {
            if (-not [string]::Equals($resolvedTemporary.TrimEnd('\'), $appDirectory.TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe app-output cleanup path.' }
        } else {
            if (-not [string]::Equals($resolvedTemporary.TrimEnd('\'), $sourceStaging.TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe source-staging cleanup path.' }
        }
        Remove-Item -LiteralPath $resolvedTemporary -Recurse -Force
    }
}

Write-Host "Created $installer"
Write-Host 'App payload: embedded in the installer and portable archive'
Write-Host "Installer: $((Get-Item $installer).Length) bytes"
Write-Host "Portable build: $portableZip"
Write-Host "Source: $sourceZip"
Write-Host "SHA-256: $checksumFile"
