[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ReleaseDirectory,

    [Parameter(Mandatory = $true)]
    [ValidatePattern('^(?:preview\.\d+\.\d+\.\d+|\d+\.\d+\.\d+(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?)$')]
    [string]$Version,

    [string]$Makensis = "makensis.exe",
    [string]$SignedBaseline,

    [string]$ConverterInstaller
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
$source = (Resolve-Path -LiteralPath $ReleaseDirectory).Path.TrimEnd('\')
$compiler = (Get-Command $Makensis -CommandType Application).Source
$brand = Join-Path $repo "src\PawlyCAT.Desktop\Assets\Brand"
$icon = Join-Path $brand "pawlycat-app-logo.ico"
$components = @("PawlyCAT.exe", "pawlycat-cli.exe", "app", "runtime")
$actual = @(Get-ChildItem -LiteralPath $source -Force | Select-Object -ExpandProperty Name)
if (Compare-Object $components $actual) {
    throw "Expected the standard Windows release directory with two launchers, app, and runtime."
}
$versionMetadata = Join-Path $source "app\version.json"
$verificationInstance = if (Test-Path -LiteralPath $versionMetadata) {
    (Get-Content -LiteralPath $versionMetadata -Raw | ConvertFrom-Json).verificationInstance
}
if ($verificationInstance -and ($verificationInstance -notmatch '^[a-f0-9]{32}$' -or $Version -notmatch 'smoke')) {
    throw "A verification build may only be packaged as an isolated smoke-test installer."
}
if (-not (Test-Path -LiteralPath (Join-Path $source "app\PawlyCAT.Desktop.exe") -PathType Leaf) -or
    -not (Test-Path -LiteralPath (Join-Path $source "runtime\host\fxr") -PathType Container)) {
    throw "The Windows application or private .NET host is missing."
}
$payload = @(Get-ChildItem -LiteralPath $source -Recurse -Force)
if ($payload | Where-Object { ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $_.Extension -eq ".pdb" -or $_.Name -eq "createdump.exe" }) {
    throw "The release contains symbols, a debugger helper, or a reparse point."
}

function New-BrandBitmap(
    [string]$Destination, [int]$Width, [int]$Height,
    [System.Drawing.Color]$Background, [System.Drawing.Image]$Wordmark,
    [System.Drawing.Image]$Logo
) {
    $bitmap = [System.Drawing.Bitmap]::new($Width, $Height, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.Clear($Background)
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        if ($Logo) {
            $graphics.DrawImage($Logo, 31, 91, 102, 102)
            $graphics.DrawImage($Wordmark, 15, 211, 134, 31)
        }
        else {
            $graphics.DrawImage($Wordmark, 11, 15, 128, 29)
        }
        $bitmap.Save($Destination, [System.Drawing.Imaging.ImageFormat]::Bmp)
    }
    finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

$outputDir = Join-Path $repo "releases\installers"
New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
$name = "PawlyCAT-$Version-Setup-win-x64.exe"
$installer = Join-Path $outputDir $name
$checksumFile = "$installer.sha256"
if ((Test-Path -LiteralPath $installer) -or (Test-Path -LiteralPath $checksumFile)) {
    throw "This installer version already exists. Choose a new version."
}

Add-Type -AssemblyName System.Drawing
$temp = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path.TrimEnd('\')
$stage = Join-Path $temp ("pawlycat-setup-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $stage | Out-Null
$wordmark = $null
$logo = $null
try {
    $wordmark = [System.Drawing.Image]::FromFile((Join-Path $brand "pawlycat-wordmark-hd.png"))
    $logo = [System.Drawing.Image]::FromFile((Join-Path $brand "pawlycat-app-logo.png"))
    $wizard = Join-Path $stage "wizard.bmp"
    $header = Join-Path $stage "header.bmp"
    New-BrandBitmap $wizard 164 314 ([System.Drawing.Color]::FromArgb(239, 243, 249)) $wordmark $logo
    New-BrandBitmap $header 150 57 ([System.Drawing.Color]::White) $wordmark $null

    # Emit exact file paths so uninstall preserves user files in the selected directory.
    $uninstall = Join-Path $stage "payload.nsh"
    $files = $payload | Where-Object { -not $_.PSIsContainer }
    $totalBytes = ($files | Measure-Object -Property Length -Sum).Sum
    $uninstallLines = @(
        foreach ($kind in @('Runtime', 'Payload')) {
            "!macro DeletePawlyCAT$kind"
            foreach ($file in $files) {
                $relative = $file.FullName.Substring($source.Length + 1)
                if ($kind -eq 'Payload' -or $relative.StartsWith('runtime\', [StringComparison]::OrdinalIgnoreCase)) {
                    '    Delete "$INSTDIR\{0}"' -f $relative.Replace('$', '$$')
                }
            }
            foreach ($directory in ($payload | Where-Object PSIsContainer | Sort-Object { $_.FullName.Length } -Descending)) {
                $relative = $directory.FullName.Substring($source.Length + 1)
                if ($kind -eq 'Payload' -or $relative -eq 'runtime' -or $relative.StartsWith('runtime\', [StringComparison]::OrdinalIgnoreCase)) {
                    '    RMDir "$INSTDIR\{0}"' -f $relative.Replace('$', '$$')
                }
            }
            "!macroend"
        }
    )
    [IO.File]::WriteAllLines($uninstall, $uninstallLines, [Text.UTF8Encoding]::new($true))

    $numericVersion = if ($Version.StartsWith('preview.')) { $Version.Substring(8) } else { ($Version -split "-", 2)[0] }
    $fileVersion = "$numericVersion.0"
    $builtInstaller = Join-Path $stage $name
    $compilerArguments = @(
        "/V3", "/INPUTCHARSET", "UTF8", "/DAPP_VERSION=$Version", "/DFILE_VERSION=$fileVersion", "/DSETUP_OUT=$builtInstaller",
        "/DBRAND_ICON=$icon", "/DBRAND_WIZARD=$wizard", "/DBRAND_HEADER=$header",
        "/DPAYLOAD_ROOT=$source", "/DPAYLOAD_UNINSTALL=$uninstall",
        "/DPAYLOAD_SIZE_KIB=$([int][Math]::Ceiling($totalBytes / 1KB))"
    )
    if ($SignedBaseline) {
        $baseline = (Resolve-Path -LiteralPath $SignedBaseline).Path
        $compilerArguments += "/DSIGNED_BASELINE=$baseline"
    }
    if ($ConverterInstaller) {
        $converterSetup = (Resolve-Path -LiteralPath $ConverterInstaller).Path
        if ([IO.Path]::GetFileName($converterSetup) -ne "PawlyCAT-TM-TB-Converter-$Version-Setup-win-x64.exe") {
            throw 'The optional converter installer must match the main installer version.'
        }
        $compilerArguments += "/DCONVERTER_INSTALLER=$converterSetup"
    }
    if ($verificationInstance) { $compilerArguments += "/DVERIFY_INSTANCE=$verificationInstance" }
    $compilerArguments += (Join-Path $PSScriptRoot "installer\PawlyCAT.nsi")
    & $compiler @compilerArguments
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $builtInstaller -PathType Leaf)) {
        throw "NSIS did not produce the installer."
    }

    $hash = (Get-FileHash -LiteralPath $builtInstaller -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::Move($builtInstaller, $installer)
    [IO.File]::WriteAllText($checksumFile, "$hash  $name" + [Environment]::NewLine)
    Write-Output "INSTALLER=$installer"
    Write-Output "SHA256=$hash"
}
finally {
    if ($wordmark) { $wordmark.Dispose() }
    if ($logo) { $logo.Dispose() }
    $resolvedStage = (Resolve-Path -LiteralPath $stage).Path
    if ([IO.Path]::GetDirectoryName($resolvedStage) -eq $temp -and
        [IO.Path]::GetFileName($resolvedStage) -match '^pawlycat-setup-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolvedStage -Recurse -Force
    }
}
