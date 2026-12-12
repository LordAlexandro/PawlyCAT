<#
.SYNOPSIS
    Publish a 3-layer self-contained Release folder into releases/Release-<yyyyMMdd-HHmm>-<feature>/:
      - PawlyCAT.exe      (root WinExe thin launcher -> .\app\PawlyCAT.Desktop.exe + .\runtime)
      - pawlycat-cli.exe  (root Console thin launcher -> .\app\pawlycat.exe + .\runtime)
      - app\              (framework-dependent app, Avalonia, SkiaSharp, OpenXml, SQLite)
      - runtime\          (private bundled .NET 10 host\fxr + shared\Microsoft.NETCore.App)

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts/publish-release.ps1 -Feature create-project-wizard
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$Feature,

    [string]$Runtime = "win-x64",
    [ValidatePattern('^10\.\d+\.\d+$')]
    [string]$PrivateRuntimeVersion,
    [Alias('PrivateRuntimeRoot')]
    [string]$PrivateRuntimeDirectory = $env:PAWLYCAT_PRIVATE_RUNTIME_ROOT,
    [ValidatePattern('^(?:preview\.\d+\.\d+\.\d+|\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?)$')]
    [string]$Version = "2.0.1-preview",
    [string]$UpdateFeedBaseUrl = $env:PAWLYCAT_UPDATE_FEED,
    [string]$UpdateRootPublicKey = $env:PAWLYCAT_UPDATE_ROOT_KEY,
    [string]$CloudApiBaseUrl = $env:PAWLYCAT_CLOUD_API_BASE_URL,
    [ValidatePattern('^[a-f0-9]{32}$')]
    [string]$VerificationInstance,

    [switch]$SkipSmokeTest,

    [ValidateRange(1, 30)]
    [int]$SmokeSeconds = 3
)

$ErrorActionPreference = "Stop"
$pin = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'desktop-runtime.json') -Raw | ConvertFrom-Json
if ($pin.version -notmatch '^10\.0\.\d+$' -or
    ($PSBoundParameters.ContainsKey('PrivateRuntimeVersion') -and $PrivateRuntimeVersion -cne $pin.version)) {
    throw "Desktop releases require the pinned runtime $($pin.version)."
}
$PrivateRuntimeVersion = $pin.version
if ($Runtime -ne "win-x64") {
    throw "The PawlyCAT Windows release script supports win-x64."
}
if (!$VerificationInstance -and !$UpdateFeedBaseUrl -and !$UpdateRootPublicKey -and
    !$PSBoundParameters.ContainsKey('UpdateFeedBaseUrl') -and !$PSBoundParameters.ContainsKey('UpdateRootPublicKey')) {
    $defaultFeed = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'update-feed.win-x64.json') -Raw | ConvertFrom-Json
    $UpdateFeedBaseUrl = $defaultFeed.baseUrl
    $UpdateRootPublicKey = $defaultFeed.rootPublicKey
}
foreach ($setting in @('UpdateFeedBaseUrl', 'CloudApiBaseUrl')) {
    $endpoint = Get-Variable -Name $setting -ValueOnly
    if (!$endpoint) { continue }
    $uri = $null
    if (-not [Uri]::TryCreate($endpoint, [UriKind]::Absolute, [ref]$uri) -or
        $uri.UserInfo -or $uri.Query -or $uri.Fragment) {
        throw "$setting must be a valid base URL."
    }
    if ($uri.Scheme -eq 'http' -and $uri.IsLoopback -and $setting -eq 'CloudApiBaseUrl' -and $VerificationInstance) {
        if ($UpdateFeedBaseUrl -or $UpdateRootPublicKey) { throw "A local cloud verification build cannot include an update feed." }
        continue
    }
    if ($uri.Scheme -ne 'https') {
        throw "$setting must use HTTPS. Loopback HTTP for the account API requires a verification instance."
    }
}
if ($UpdateFeedBaseUrl -and !$UpdateRootPublicKey) {
    throw "A configured update feed requires an embedded signing root."
}
if ($UpdateRootPublicKey) {
    $null = [Convert]::FromBase64String($UpdateRootPublicKey)
    if ($UpdateRootPublicKey -notmatch '^[A-Za-z0-9+/]+={0,2}$') { throw 'Invalid update root public key.' }
}

$cleanFeature = $Feature.Trim()
if ([string]::IsNullOrWhiteSpace($cleanFeature) -or $cleanFeature -match '[\\/:*?"<>|\s]') {
    throw "Feature name '$Feature' must be a non-empty slug without spaces or path characters."
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$desktopCsproj = Join-Path $repoRoot "src\PawlyCAT.Desktop\PawlyCAT.Desktop.csproj"
$updaterCsproj = Join-Path $repoRoot "src\PawlyCAT.Updater\PawlyCAT.Updater.csproj"
$appIcon = Join-Path $repoRoot "src\PawlyCAT.Desktop\Assets\Brand\pawlycat-app-logo.ico"
if (-not (Test-Path $desktopCsproj)) {
    throw "Desktop project not found: $desktopCsproj"
}
if (-not (Test-Path -LiteralPath $appIcon -PathType Leaf)) {
    throw "PawlyCAT application icon not found: $appIcon"
}

$cscExe = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $cscExe)) {
    throw "Windows .NET Framework C# compiler not found at: $cscExe"
}

$dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($null -eq $dotnetCmd) {
    throw "dotnet CLI not found on PATH."
}
$dotnetHome = if ($PrivateRuntimeDirectory) {
    (Resolve-Path -LiteralPath $PrivateRuntimeDirectory).Path
} else {
    Split-Path -Parent $dotnetCmd.Source
}

$fxrRoot = Join-Path $dotnetHome "host\fxr"
$sharedRoot = Join-Path $dotnetHome "shared\Microsoft.NETCore.App"
if (-not (Test-Path $fxrRoot) -or -not (Test-Path $sharedRoot)) {
    throw "Expected .NET host\fxr or shared\Microsoft.NETCore.App missing under $dotnetHome"
}

$sharedDir = Get-ChildItem -Path $sharedRoot -Directory |
    Where-Object { $_.Name -match '^10\.\d+\.\d+$' -and
        ($_.Name -ceq $PrivateRuntimeVersion) -and
        (Test-Path -LiteralPath (Join-Path $fxrRoot $_.Name) -PathType Container) } |
    Sort-Object { [version]$_.Name } -Descending |
    Select-Object -First 1

if ($null -eq $sharedDir) {
    throw "Missing pinned .NET $PrivateRuntimeVersion under $dotnetHome. Set PAWLYCAT_PRIVATE_RUNTIME_ROOT to the matching runtime directory."
}
$fxrDir = Get-Item -LiteralPath (Join-Path $fxrRoot $sharedDir.Name)

$releasesRoot = Join-Path $repoRoot "releases"
New-Item -ItemType Directory -Force -Path $releasesRoot | Out-Null

$timestamp = Get-Date -Format "yyyyMMdd-HHmm"
$releaseFolderName = "Release-$timestamp-$cleanFeature"
$outDir = Join-Path $releasesRoot $releaseFolderName
$appDir = Join-Path $outDir "app"
$runtimeDir = Join-Path $outDir "runtime"

if (Test-Path $outDir) {
    throw "Release directory already exists: $outDir"
}
New-Item -ItemType Directory -Force -Path $appDir | Out-Null

Write-Output ("Publishing 3-layer self-contained release to {0} (.NET {1}) ..." -f $outDir, $sharedDir.Name)
$branding = @(
    "-p:PawlyCATUpdateFeed=$UpdateFeedBaseUrl"
    "-p:PawlyCATUpdateRootKey=$UpdateRootPublicKey"
    "-p:PawlyCATCloudApiBaseUrl=$CloudApiBaseUrl"
    "-p:PawlyCATUpdateVerificationInstance=$VerificationInstance"
)
& dotnet publish $desktopCsproj `
    -c Release `
    -r $Runtime `
    --self-contained false `
    -p:PublishSingleFile=false `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    --nologo -v minimal `
    -o $appDir @branding

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}
& dotnet publish $updaterCsproj -c Release -r $Runtime --self-contained false -p:DebugType=none -p:DebugSymbols=false --nologo -v minimal -o $appDir @branding
if ($LASTEXITCODE -ne 0) { throw "Updater publish failed with exit code $LASTEXITCODE." }
foreach ($entry in @('PawlyCAT.Desktop', 'pawlycat', 'PawlyCAT.Updater')) {
    $configPath = Join-Path $appDir "$entry.runtimeconfig.json"
    $config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
    $framework = $config.runtimeOptions.framework
    if ($framework.name -ne 'Microsoft.NETCore.App') {
        throw "Unexpected private runtime requirements in $entry.runtimeconfig.json."
    }
    $framework.version = $sharedDir.Name
    $config.runtimeOptions | Add-Member -NotePropertyName 'rollForward' -NotePropertyValue 'Disable' -Force
    [IO.File]::WriteAllText($configPath, ($config | ConvertTo-Json -Depth 10 -Compress), [Text.UTF8Encoding]::new($false))
}
$protocolVersion = if ($Version.StartsWith('preview.')) { "$($Version.Substring(8))-preview" } else { $Version }
$versionInfo = [ordered]@{ version = $protocolVersion; runtimeId = $Runtime; runtimeVersion = $sharedDir.Name }
if ($VerificationInstance) { $versionInfo['verificationInstance'] = $VerificationInstance }
[IO.File]::WriteAllText((Join-Path $appDir 'version.json'), ($versionInfo | ConvertTo-Json -Compress), [Text.UTF8Encoding]::new($false))

$rawAppGuiExe = Join-Path $appDir "PawlyCAT.Desktop.exe"
$rawAppCliExe = Join-Path $appDir "pawlycat.exe"
if (-not (Test-Path $rawAppGuiExe)) {
    throw "Expected app GUI executable not found at $rawAppGuiExe"
}
if (-not (Test-Path $rawAppCliExe)) {
    throw "Expected app CLI executable not found at $rawAppCliExe"
}

# Copy private .NET 10 runtime into .\runtime\
$destFxrDir = Join-Path $runtimeDir ("host\fxr\" + $fxrDir.Name)
$destSharedDir = Join-Path $runtimeDir ("shared\Microsoft.NETCore.App\" + $sharedDir.Name)
New-Item -ItemType Directory -Force -Path $destFxrDir | Out-Null
New-Item -ItemType Directory -Force -Path $destSharedDir | Out-Null
Copy-Item -Path (Join-Path $fxrDir.FullName "*") -Destination $destFxrDir -Recurse -Force
Copy-Item -Path (Join-Path $sharedDir.FullName "*") -Destination $destSharedDir -Recurse -Force

# Strip leftover symbols and createdump across app/ and runtime/
Get-ChildItem -Path $outDir -Filter "*.pdb" -Recurse -File -ErrorAction SilentlyContinue | Remove-Item -Force
Get-ChildItem -Path $outDir -Filter "createdump.exe" -Recurse -File -ErrorAction SilentlyContinue | Remove-Item -Force

# Match every runtime file from the signed Windows baseline, including its relative path.
[string[]]$runtimeEntries = Get-ChildItem -LiteralPath $runtimeDir -File -Recurse | ForEach-Object {
    $relative = $_.FullName.Substring($runtimeDir.Length + 1).Replace('\', '/')
    "runtime/$relative " + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
}
[Array]::Sort($runtimeEntries, [StringComparer]::Ordinal)
$sha = [Security.Cryptography.SHA256]::Create()
try {
    $digest = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($runtimeEntries -join "`n")))
    if ([BitConverter]::ToString($digest).Replace('-', '') -ne $pin.windowsFileSetSha256) {
        throw 'Runtime files differ from the pinned Windows baseline. Delta release blocked.'
    }
} finally { $sha.Dispose() }

# Compile thin root launchers (C# 5 compatible for net4 csc.exe)
$launcherTemplate = @'
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Microsoft.Win32;

internal static class PawlyLauncher
{
    public static int Main(string[] args)
    {
        string rootDir = AppDomain.CurrentDomain.BaseDirectory;
        string targetExe = Path.Combine(Path.Combine(rootDir, "app"), "__TARGET_EXE__");
        string runtimeDir = Path.Combine(rootDir, "runtime").TrimEnd('\\', '/');
        string stateDir = Path.Combine(rootDir, ".pawlycat-update");
        string canonicalRoot = Path.GetFullPath(rootDir).TrimEnd('\\', '/');
        string launchMutex = GetInstallationLock(canonicalRoot);
        Process proc;
        bool recover = false;
        using (Mutex mutex = new Mutex(false, launchMutex))
        {
            bool locked;
            try { locked = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { locked = true; }
            if (!locked)
                return 2;
            try
            {
                if (launchMutex != GetInstallationLock(canonicalRoot))
                    return 2;
                string pending = Path.Combine(stateDir, "pending.json");
                string request = Path.Combine(stateDir, "request.json");
                recover = File.Exists(pending) || File.Exists(request);
                if (recover)
                {
                    // Recovery launches its own child after this launcher has stopped holding files.
                    if (!File.Exists(pending) && File.Exists(request) &&
                        DateTime.UtcNow - File.GetLastWriteTimeUtc(request) < TimeSpan.FromSeconds(20))
                        return 2;
                    targetExe = Path.Combine(Path.Combine(stateDir, "runner"), "PawlyCAT.Updater.exe");
                    args = new[] { "--recover", canonicalRoot, Process.GetCurrentProcess().Id.ToString(System.Globalization.CultureInfo.InvariantCulture) };
                }

                if (!File.Exists(targetExe))
                {
#if CLI_LAUNCHER
                    Console.Error.WriteLine("Missing executable: " + targetExe);
#endif
                    return 1;
                }

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = targetExe;
                psi.Arguments = BuildArgumentString(args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = recover;
                psi.EnvironmentVariables["DOTNET_ROOT"] = runtimeDir;
                psi.EnvironmentVariables["DOTNET_ROOT_X64"] = runtimeDir;
                psi.EnvironmentVariables["DOTNET_MULTILEVEL_LOOKUP"] = "0";

                proc = Process.Start(psi);
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }
        if (proc == null)
            return 1;
        if (recover)
            return 0;

#if CLI_LAUNCHER
        proc.WaitForExit();
        return proc.ExitCode;
#else
        if (args.Length > 0 && string.Equals(args[0], "--cli", StringComparison.OrdinalIgnoreCase))
        {
            proc.WaitForExit();
            return proc.ExitCode;
        }

        return 0;
#endif
    }

    private static string GetInstallationLock(string canonicalRoot)
    {
        const string legacy = "Local\\PawlyCAT.Installation.v1";
        const string registryPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PawlyCAT__REGISTRATION_SUFFIX__";
        using (RegistryKey entry = Registry.CurrentUser.OpenSubKey(registryPath))
        {
            if (entry == null)
                return legacy;
            string folder = entry.GetValue("InstallLocation") as string;
            string id = entry.GetValue("InstallId") as string;
            Guid value;
            return id != null && id.Length == 38 && Guid.TryParseExact(id, "B", out value) && value != Guid.Empty &&
                !string.IsNullOrEmpty(folder) && Path.IsPathRooted(folder) &&
                string.Equals(Path.GetFullPath(folder).TrimEnd('\\', '/'), canonicalRoot, StringComparison.OrdinalIgnoreCase)
                ? legacy + "." + id : legacy;
        }
    }

    private static string BuildArgumentString(string[] args)
    {
        if (args == null || args.Length == 0)
            return string.Empty;

        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < args.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(QuoteArg(args[i]));
        }
        return sb.ToString();
    }

    private static string QuoteArg(string arg)
    {
        if (arg.Length == 0)
            return "\"\"";

        bool needsQuotes = false;
        for (int i = 0; i < arg.Length; i++)
        {
            char c = arg[i];
            if (c == ' ' || c == '\t' || c == '"' || c == '\n' || c == '\v')
            {
                needsQuotes = true;
                break;
            }
        }
        if (!needsQuotes)
            return arg;

        StringBuilder sb = new StringBuilder();
        sb.Append('"');
        int backslashes = 0;
        for (int i = 0; i < arg.Length; i++)
        {
            char c = arg[i];
            if (c == '\\')
            {
                backslashes++;
            }
            else if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
                backslashes = 0;
            }
            else
            {
                if (backslashes > 0)
                {
                    sb.Append('\\', backslashes);
                    backslashes = 0;
                }
                sb.Append(c);
            }
        }
        if (backslashes > 0)
            sb.Append('\\', backslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }
}
'@

$tmpDir = Join-Path $env:TEMP ("pawlycat-launcher-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null
try {
    $guiCs = Join-Path $tmpDir "PawlyGuiLauncher.cs"
    $cliCs = Join-Path $tmpDir "PawlyCliLauncher.cs"
    $guiOut = Join-Path $outDir "PawlyCAT.exe"
    $cliOut = Join-Path $outDir "pawlycat-cli.exe"

    $suffix = if ($VerificationInstance) { ".$VerificationInstance" } else { "" }
    $source = $launcherTemplate.Replace("__REGISTRATION_SUFFIX__", $suffix)
    $guiSource = $source.Replace("__TARGET_EXE__", "PawlyCAT.Desktop.exe")
    $cliSource = $source.Replace("__TARGET_EXE__", "pawlycat.exe")

    [System.IO.File]::WriteAllText($guiCs, $guiSource, [System.Text.Encoding]::UTF8)
    [System.IO.File]::WriteAllText($cliCs, $cliSource, [System.Text.Encoding]::UTF8)

    & $cscExe /nologo /optimize+ /platform:x64 /target:winexe "/win32icon:$appIcon" "/out:$guiOut" $guiCs
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to compile PawlyCAT.exe launcher (exit=$LASTEXITCODE)."
    }

    & $cscExe /nologo /optimize+ /platform:x64 /define:CLI_LAUNCHER /target:exe "/win32icon:$appIcon" "/out:$cliOut" $cliCs
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to compile pawlycat-cli.exe launcher (exit=$LASTEXITCODE)."
    }
}
finally {
    if (Test-Path $tmpDir) {
        Remove-Item $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

$rootItems = (Get-ChildItem -Path $outDir | Sort-Object Name | Select-Object -ExpandProperty Name)
$appFiles = Get-ChildItem -Path $appDir -Recurse -File
$rtFiles = Get-ChildItem -Path $runtimeDir -Recurse -File
$allFiles = Get-ChildItem -Path $outDir -Recurse -File

$appBytes = ($appFiles | Measure-Object -Property Length -Sum).Sum
$rtBytes = ($rtFiles | Measure-Object -Property Length -Sum).Sum
$totalBytes = ($allFiles | Measure-Object -Property Length -Sum).Sum
$pdbCount = (Get-ChildItem -Path $outDir -Filter "*.pdb" -Recurse -File).Count
$cdCount = (Get-ChildItem -Path $outDir -Filter "createdump.exe" -Recurse -File).Count

Write-Output ("PUBLISHED_DIR: {0}" -f $outDir)
Write-Output ("ROOT_ITEMS: {0}" -f ($rootItems -join ", "))
Write-Output ("LAYER_STATS: app={0} files ({1} MB) | runtime={2} files ({3} MB) | total={4} files ({5} MB) | pdbs={6} | createdump={7}" -f `
    $appFiles.Count, [Math]::Round($appBytes / 1MB, 2), `
    $rtFiles.Count, [Math]::Round($rtBytes / 1MB, 2), `
    $allFiles.Count, [Math]::Round($totalBytes / 1MB, 2), `
    $pdbCount, $cdCount)

if ($SkipSmokeTest) {
    Write-Output "SMOKE_SKIPPED"
    exit 0
}

# Smoke-test under a poisoned parent DOTNET_ROOT to prove private .\runtime\ self-containment
$prevDotnetRoot = $env:DOTNET_ROOT
$prevDotnetRootX64 = $env:DOTNET_ROOT_X64
$prevMultilevel = $env:DOTNET_MULTILEVEL_LOOKUP
$prevDataDirectory = $env:PAWLYCAT_DATA_DIRECTORY
$smokeTempRoot = (Resolve-Path -LiteralPath $env:TEMP).Path
$smokeDataDir = Join-Path $smokeTempRoot ("pawlycat-smoke-" + [Guid]::NewGuid().ToString("N"))
$childProc = $null

try {
    New-Item -ItemType Directory -Path $smokeDataDir | Out-Null
    $env:PAWLYCAT_DATA_DIRECTORY = $smokeDataDir
    $env:DOTNET_ROOT = "C:\__nonexistent_dotnet_root__"
    $env:DOTNET_ROOT_X64 = "C:\__nonexistent_dotnet_root__"
    $env:DOTNET_MULTILEVEL_LOOKUP = "0"

    # 1. Verify standalone CLI launcher
    $null = & $cliOut --help
    if ($LASTEXITCODE -ne 0) {
        throw "CLI smoke check failed ($cliOut --help exited with $LASTEXITCODE)."
    }
    Write-Output "CLI_SMOKE_OK: exit=0"

    # 2. Verify GUI launcher --cli passthrough
    $null = & $guiOut --cli --help
    if ($LASTEXITCODE -ne 0) {
        throw "GUI --cli smoke check failed ($guiOut --cli --help exited with $LASTEXITCODE)."
    }
    Write-Output "GUI_CLI_SMOKE_OK: exit=0"

    # 3. Verify Desktop GUI launch via root launcher -> .\app\PawlyCAT.Desktop.exe
    $beforeIds = @(Get-Process -Name "PawlyCAT.Desktop" -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $null = Start-Process -FilePath $guiOut -WorkingDirectory $outDir

    $maxWaitMs = [Math]::Max(12000, $SmokeSeconds * 3000)
    $holdMs = $SmokeSeconds * 1000
    $hwnd = [IntPtr]::Zero

    while ($sw.ElapsedMilliseconds -lt $maxWaitMs) {
        Start-Sleep -Milliseconds 500
        $candidate = Get-Process -Name "PawlyCAT.Desktop" -ErrorAction SilentlyContinue |
            Where-Object { ($beforeIds -notcontains $_.Id) -and ($_.Path -eq $rawAppGuiExe) } |
            Select-Object -First 1
        if ($null -ne $candidate) {
            $childProc = $candidate
            if ($childProc.HasExited) {
                throw "GUI smoke check failed: child exited early with code $($childProc.ExitCode)."
            }
            if ($childProc.MainWindowHandle -ne [IntPtr]::Zero) {
                $hwnd = $childProc.MainWindowHandle
                break
            }
        }
    }

    if ($null -eq $childProc -or $hwnd -eq [IntPtr]::Zero) {
        throw "GUI smoke check failed: child PawlyCAT.Desktop process window did not appear within $($sw.ElapsedMilliseconds)ms."
    }

    while ($sw.ElapsedMilliseconds -lt $holdMs) {
        Start-Sleep -Milliseconds 300
        $childProc.Refresh()
        if ($childProc.HasExited) {
            throw "GUI smoke check failed: child exited after window creation with code $($childProc.ExitCode)."
        }
    }

    Write-Output ("LAUNCH_HAS_EXITED={0} LAUNCH_HWND={1} READY_MS={2}" -f $childProc.HasExited, $hwnd, $sw.ElapsedMilliseconds)
    Write-Output "SMOKE_OK"
}
finally {
    if ($null -ne $childProc -and -not $childProc.HasExited) {
        Stop-Process -Id $childProc.Id -Force
        $childProc.WaitForExit(5000) | Out-Null
    }
    $env:DOTNET_ROOT = $prevDotnetRoot
    $env:DOTNET_ROOT_X64 = $prevDotnetRootX64
    $env:DOTNET_MULTILEVEL_LOOKUP = $prevMultilevel
    $env:PAWLYCAT_DATA_DIRECTORY = $prevDataDirectory
    $smokeFolder = Get-Item -LiteralPath $smokeDataDir -ErrorAction SilentlyContinue
    if ($null -ne $smokeFolder -and $smokeFolder.Parent.FullName -eq $smokeTempRoot `
        -and -not ($smokeFolder.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $smokeFolder.FullName -Recurse -Force
    }
}
