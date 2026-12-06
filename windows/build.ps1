param(
    [switch]$Test,
    [switch]$Installer,
    [string]$Version = '1.0.7',
    [string]$Iscc
)

$ErrorActionPreference = 'Stop'

function Get-PortableTree([string]$Root) {
    $directories = [Collections.Generic.Stack[string]]::new()
    $directories.Push($Root)
    while ($directories.Count) {
        foreach ($entry in Get-ChildItem -LiteralPath ($directories.Pop()) -Force) {
            $entry
            if ($entry.PSIsContainer -and !($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                $directories.Push($entry.FullName)
            }
        }
    }
}

function Test-PortableOwnership([string]$Root, [string]$LegacyManifest, [object[]]$Entries) {
    $owned = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $ownedDirectories = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $manifest = Join-Path $Root 'mousehands-payload.txt'
    $manifestFile = Get-Item -LiteralPath $manifest -Force -ErrorAction SilentlyContinue
    if ($manifestFile -and ($manifestFile.PSIsContainer -or
            ($manifestFile.Attributes -band [IO.FileAttributes]::ReparsePoint))) {
        return $false
    }

    foreach ($inventory in $manifest, $LegacyManifest) {
        if (!(Test-Path -LiteralPath $inventory -PathType Leaf)) { continue }
        foreach ($line in [IO.File]::ReadLines($inventory)) {
            if ($line -notmatch '^([0-9a-fA-F]{64})\t([A-Za-z0-9 _.\\-]+)$') { return $false }
            $relative = $Matches[2]
            [void]$owned.Add($line)
            $parts = $relative.Split('\')
            for ($i = 1; $i -lt $parts.Length; $i++) {
                [void]$ownedDirectories.Add(($parts[0..($i - 1)] -join '\'))
            }
        }
    }
    foreach ($entry in $Entries) {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { return $false }
        $relative = $entry.FullName.Substring($Root.Length + 1)
        if ($entry.PSIsContainer) {
            if (!$ownedDirectories.Contains($relative)) { return $false }
        } elseif ($entry.FullName -ne $manifest) {
            $digest = (Get-FileHash -LiteralPath $entry.FullName -Algorithm SHA256).Hash
            if (!$owned.Contains(('{0}{1}{2}' -f $digest, [char]9, $relative))) { return $false }
        }
    }
    return $true
}

function Remove-BuildDirectory([string]$Path, [string]$Parent, [object[]]$Entries) {
    $directory = Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
    if (!$directory) { return }
    if (!$directory.PSIsContainer -or $directory.Parent.FullName -ne $Parent -or
        $directory.Name -notmatch '^\.(publish|previous)-[0-9a-f]{32}$' -or
        ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Refusing to remove an unexpected build directory: $Path"
    }
    if ($null -eq $Entries) { $Entries = @(Get-PortableTree $Path) }
    $stagedItems = $Entries | Sort-Object { $_.FullName.Length } -Descending
    foreach ($item in $stagedItems) {
        if ($item.PSIsContainer) { [IO.Directory]::Delete($item.FullName) }
        else { [IO.File]::Delete($item.FullName) }
    }
    [IO.Directory]::Delete($Path)
}

function Publish-PortableDirectory([string]$Staging, [string]$Payload, [string]$Dist, [string]$LegacyManifest) {
    $previous = Get-Item -LiteralPath $Payload -Force -ErrorAction SilentlyContinue
    if (!$previous) {
        [IO.Directory]::Move($Staging, $Payload)
        return
    }
    if (!$previous.PSIsContainer -or ($previous.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "The portable output is not a regular directory: $Payload"
    }
    $backup = Join-Path $Dist ('.previous-' + [Guid]::NewGuid().ToString('N'))
    [IO.Directory]::Move($Payload, $backup)
    try {
        [IO.Directory]::Move($Staging, $Payload)
    } catch {
        if (!(Test-Path -LiteralPath $Payload)) {
            [IO.Directory]::Move($backup, $Payload)
        }
        throw
    }

    try {
        $entries = @(Get-PortableTree $backup)
        if (Test-PortableOwnership $backup $LegacyManifest $entries) {
            Remove-BuildDirectory $backup $Dist $entries
            return
        }
    } catch {
        Write-Warning "Could not fully check or remove the previous portable output. $($_.Exception.Message)"
    }
    Write-Warning "Kept previous portable output at $backup"
}

$dotnet = $env:MOUSEHANDS_DOTNET
if (!$dotnet) {
    $preferred = Join-Path $env:LOCALAPPDATA 'MouseHandsBuild\dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $preferred) {
        $dotnet = $preferred
    } else {
        $dotnet = (Get-Command dotnet.exe -ErrorAction Stop).Source
    }
}

if ($Test) {
    & $dotnet run --project (Join-Path $PSScriptRoot 'tests\MouseHands.Tests.csproj') -c Release
    if ($LASTEXITCODE -ne 0) { throw "MouseHands tests failed ($LASTEXITCODE)." }
    if (!$Installer) { return }
}

if ($Version -notmatch '^(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})$' -or
    ($Version.Split('.') | Where-Object { [int]$_ -gt 65534 })) {
    throw 'Version must contain three numeric parts from 0 through 65534, such as 1.0.0.'
}

$dist = [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $PSScriptRoot) 'dist'))
$payload = Join-Path $dist 'windows-x64'
$staging = Join-Path $dist ('.publish-' + [Guid]::NewGuid().ToString('N'))
$app = Join-Path $PSScriptRoot 'app\MouseHands.csproj'
$legacy = Join-Path $PSScriptRoot 'installer\LegacyPayload-1.0.0-1.0.1.txt'

$null = New-Item -Path $dist -ItemType Directory -Force
$null = New-Item -Path $staging -ItemType Directory
try {
    & $dotnet publish $app -c Release -r win-x64 --self-contained true -o $staging "-p:Version=$Version" "-p:FileVersion=$Version.0" '-p:DebugType=None'
    if ($LASTEXITCODE -ne 0) { throw "MouseHands publish failed ($LASTEXITCODE)." }

    if (!(Test-Path -LiteralPath (Join-Path $staging 'MouseHands.ico') -PathType Leaf)) {
        throw 'The published application icon is missing.'
    }

    $lines = foreach ($file in Get-ChildItem -LiteralPath $staging -File -Recurse | Sort-Object FullName) {
        $relative = $file.FullName.Substring($staging.Length + 1)
        if ($relative -notmatch '^[A-Za-z0-9 _.\\-]+$') { throw "Unsupported payload file name: $relative" }
        $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        '{0}{1}{2}' -f $hash, [char]9, $relative
    }
    $manifest = Join-Path $staging 'mousehands-payload.txt'
    [IO.File]::WriteAllLines($manifest, [string[]]$lines, [Text.Encoding]::ASCII)

    if ($Installer) {
        if (!$Iscc) { $Iscc = Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 7\ISCC.exe' }
        if (!(Test-Path -LiteralPath $Iscc -PathType Leaf)) { throw 'Pass the path to Inno Setup 7 ISCC.exe through -Iscc.' }
        $output = Join-Path $dist 'installer'
        $script = Join-Path $PSScriptRoot 'installer\MouseHands.iss'
        & $Iscc /Qp "/DSourceDir=$staging" "/DOutputDir=$output" "/DAppVersion=$Version" "/DLegacyManifest=$legacy" $script
        if ($LASTEXITCODE -ne 0) { throw "Installer compile failed ($LASTEXITCODE)." }
    }

    Publish-PortableDirectory $staging $payload $dist $legacy
    if ($Installer) {
        Write-Output (Join-Path $output "MouseHands-Setup-$Version-x64.exe")
    } else {
        Write-Output (Join-Path $payload 'MouseHands.exe')
    }
} finally {
    Remove-BuildDirectory $staging $dist
}
