[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ConverterExe,
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+-preview\.\d+(?:\.smoke)?$')]
    [string]$Version,
    [ValidatePattern('^[a-f0-9]{32}$')]
    [string]$VerificationInstance,
    [string]$Makensis = 'makensis.exe'
)

$ErrorActionPreference = 'Stop'
if ($Version.EndsWith('.smoke') -ne [bool]$VerificationInstance) {
    throw 'Specify a verification instance and a smoke version together.'
}
$converter = (Resolve-Path -LiteralPath $ConverterExe).Path
if (!(Test-Path -LiteralPath $converter -PathType Leaf) -or
    [IO.Path]::GetFileName($converter) -ne 'PawlyCAT.LibraryConverter.Desktop.exe') {
    throw 'The Windows x64 self-contained Desktop converter executable is required.'
}
$compiler = (Get-Command $Makensis -CommandType Application).Source
$repo = Split-Path -Parent $PSScriptRoot
$output = Join-Path $repo 'releases\installers'
New-Item -ItemType Directory -Path $output -Force | Out-Null
$name = "PawlyCAT-TM-TB-Converter-$Version-Setup-win-x64.exe"
$installer = Join-Path $output $name
$checksum = "$installer.sha256"
if ((Test-Path -LiteralPath $installer) -or (Test-Path -LiteralPath $checksum)) {
    throw 'This converter installer version already exists.'
}
$brandIcon = Join-Path $repo 'src\PawlyCAT.Desktop\Assets\Brand\pawlycat-app-logo.ico'
$versionParts = $Version -split '\.'
$fileVersion = "$($versionParts[0]).$($versionParts[1]).$($versionParts[2].Split('-')[0]).$($versionParts[3])"
$temporary = Join-Path $output ("converter-stage-" + [guid]::NewGuid().ToString('N') + '.exe')
try {
    $arguments = @(
        '/V3', '/INPUTCHARSET', 'UTF8', "/DAPP_VERSION=$Version", "/DFILE_VERSION=$fileVersion",
        "/DSETUP_OUT=$temporary", "/DBRAND_ICON=$brandIcon", "/DCONVERTER_EXE=$converter"
    )
    if ($VerificationInstance) { $arguments += "/DVERIFY_INSTANCE=$VerificationInstance" }
    $arguments += Join-Path $PSScriptRoot 'installer\PawlyCAT-LibraryConverter.nsi'
    & $compiler @arguments
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $temporary -PathType Leaf)) {
        throw 'NSIS did not produce the converter installer.'
    }
    $hash = (Get-FileHash -LiteralPath $temporary -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::Move($temporary, $installer)
    [IO.File]::WriteAllText($checksum, "$hash  $name" + [Environment]::NewLine)
    Write-Output "INSTALLER=$installer"
    Write-Output "SHA256=$hash"
}
finally {
    if (Test-Path -LiteralPath $temporary -PathType Leaf) {
        Remove-Item -LiteralPath $temporary
    }
}
