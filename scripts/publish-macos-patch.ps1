[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateRange(1, 99)]
    [int]$Revision,
    [Parameter(Mandatory)]
    [ValidateRange(1, [long]::MaxValue)]
    [long]$ReleaseSequence,
    [Parameter(Mandatory)]
    [string]$Rcodesign,
    [Parameter(Mandatory)]
    [string]$Zapp,
    [Parameter(Mandatory)]
    [string]$OutputDirectory,
    [ValidatePattern('^(?:preview\.\d+\.\d+\.\d+|\d+\.\d+\.\d+-preview\.\d+)$')]
    [string]$Version = '2.0.1-preview.18',
    [ValidatePattern('^10\.\d+\.\d+$')]
    [string]$PrivateRuntimeVersion,
    [string]$MacFeedRoot,
    [string]$UpdateRootPublicKey
)

$ErrorActionPreference = 'Stop'
$pin = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'desktop-runtime.json') -Raw | ConvertFrom-Json
if ($pin.version -notmatch '^10\.0\.\d+$' -or
    ($PSBoundParameters.ContainsKey('PrivateRuntimeVersion') -and $PrivateRuntimeVersion -cne $pin.version)) {
    throw "Desktop releases require the pinned runtime $($pin.version)."
}
$PrivateRuntimeVersion = $pin.version
$repo = Split-Path -Parent $PSScriptRoot
$Rcodesign = (Resolve-Path -LiteralPath $Rcodesign).Path
$Zapp = (Resolve-Path -LiteralPath $Zapp).Path
$destination = [IO.Path]::GetFullPath($OutputDirectory)
$protocolVersion = if ($Version.StartsWith('preview.')) { "$($Version.Substring(8))-preview" } else { $Version }

if (($MacFeedRoot -and !$UpdateRootPublicKey) -or (!$MacFeedRoot -and $UpdateRootPublicKey)) {
    throw 'Configure the Mac feed root and update root public key together.'
}
if ($MacFeedRoot) {
    $feed = [Uri]$MacFeedRoot
    if (!$feed.IsAbsoluteUri -or $feed.Scheme -ne 'https' -or $feed.UserInfo -or $feed.Query -or $feed.Fragment) {
        throw 'The Mac feed root must be an HTTPS directory URL.'
    }
}

$temporary = Join-Path ([IO.Path]::GetTempPath()) ("pawlycat-macos-patch-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temporary | Out-Null
Write-Output "MACOS_PATCH_WORK=$temporary"

function Publish-MacProgram($project, $directory, $runtime, $feedUrl) {
    $embedNative = $project -eq 'PawlyCAT.Updater'
    $publishArgs = @(
        'publish', (Join-Path $repo "src/$project/$project.csproj"),
        '-c', 'Release', '-r', $runtime, '--self-contained', 'true', '-o', $directory, '--nologo', '-v', 'minimal',
        '-p:PublishSingleFile=true', "-p:IncludeNativeLibrariesForSelfExtract=$embedNative",
        '-p:DebugSymbols=false', '-p:DebugType=None', "-p:Version=$protocolVersion", "-p:InformationalVersion=$Version", '-p:IncludeSourceRevisionInInformationalVersion=false',
        '-p:PawlyCATCloudApiBaseUrl=https://pawlycat.top/', "-p:PawlyCATUpdateFeed=$feedUrl",
        "-p:PawlyCATUpdateRootKey=$UpdateRootPublicKey"
    )
    if ($PrivateRuntimeVersion) {
        $publishArgs += "-p:RuntimeFrameworkVersion=$PrivateRuntimeVersion"
    }
    dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) { throw "Could not publish $project for $runtime." }
}

$images = Join-Path $temporary 'images'
foreach ($rid in 'osx-arm64', 'osx-x64') {
    $source = Join-Path $temporary $rid
    $feedUrl = if ($MacFeedRoot) { "$($MacFeedRoot.TrimEnd('/'))/$rid/" } else { '' }
    $desktop = Join-Path $source 'desktop'
    $cli = Join-Path $source 'cli'
    $updater = Join-Path $source 'updater'
    Publish-MacProgram 'PawlyCAT.Desktop' $desktop $rid $feedUrl
    Publish-MacProgram 'PawlyCAT.Cli' $cli $rid $feedUrl
    Publish-MacProgram 'PawlyCAT.Updater' $updater $rid $feedUrl
    $packageArgs = @(
        (Join-Path $repo 'scripts/package-macos.py'), $desktop, $images, $Version, $rid, '--cli-directory', $cli,
        '--rcodesign', $Rcodesign, '--zapp', $Zapp, '--updater-directory', $updater,
        '--revision', $Revision, '--release-sequence', $ReleaseSequence
    )
    python @packageArgs
    if ($LASTEXITCODE -ne 0) { throw "Could not package $rid." }
}

New-Item -ItemType Directory -Path $destination -Force | Out-Null
if (Test-Path -LiteralPath (Join-Path $destination 'baselines')) { throw 'Use a new release directory.' }
$packages = @(Get-ChildItem -LiteralPath $images -Filter '*.dmg' -File)
foreach ($image in $packages) {
    if (Test-Path -LiteralPath (Join-Path $destination $image.Name)) {
        throw "The destination already contains $($image.Name)."
    }
}
foreach ($image in $packages) {
    $target = Join-Path $destination $image.Name
    [IO.File]::Copy($image.FullName, $target, $false)
    Write-Output $target
}
Copy-Item -LiteralPath (Join-Path $images 'baselines') -Destination $destination -Recurse
