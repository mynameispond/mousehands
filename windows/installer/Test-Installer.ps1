[CmdletBinding()]
param(
    [string]$InstallerScript,
    [string]$Iscc = (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 7\ISCC.exe')
)
$ErrorActionPreference = 'Stop'
if (!$InstallerScript) { $InstallerScript = Join-Path $PSScriptRoot 'MouseHands.iss' }
$testId = [guid]::NewGuid().ToString('N')
$appName = "MouseHands-Test-$testId"
$appDir = Join-Path $env:LOCALAPPDATA "Programs\$appName"
$settingsDir = Join-Path $env:LOCALAPPDATA $appName
$settingsFile = Join-Path $settingsDir 'settings-canary.txt'
$startLink = Join-Path ([Environment]::GetFolderPath('Programs')) "$appName.lnk"
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\${appName}_is1"
$exe = Join-Path $appDir 'MouseHands.exe'
$uninstaller = Join-Path $appDir 'unins000.exe'
$testRoot = Join-Path ([System.IO.Path]::GetTempPath()) $appName
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$stopFile = Join-Path $testRoot 'stop'
$readyFile = Join-Path $testRoot 'ready'
$ownedRun = '"' + $exe + '" --background'
$otherRun = '"C:\unrelated\MouseHands.exe" --background'
$manifestName = 'mousehands-payload.txt'
$legacyManifest = Join-Path $testRoot 'legacy.txt'
$retiredFile = Join-Path $appDir 'retired\owned.txt'
$lockedFile = Join-Path $appDir 'retired\locked.txt'
$recoveryDir = Join-Path $settingsDir 'RecoveredFiles'
$modifiedFile = Join-Path $appDir 'retired\modified.txt'
$unknownFile = Join-Path $appDir 'retired\unknown.txt'
$junction = Join-Path $appDir 'junction'
$plainFile = Join-Path $appDir 'protected.txt'

function Assert([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}

function Get-ManifestLine([string]$Path, [string]$RelativePath) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash + [char]9 + $RelativePath
}

function Remove-FixtureJunction {
    $link = Get-Item -LiteralPath $junction -Force -ErrorAction SilentlyContinue
    if ($link) {
        Assert ($link.PSIsContainer -and ($link.Attributes -band [IO.FileAttributes]::ReparsePoint)) 'Expected the test junction.'
        [IO.Directory]::Delete($link.FullName)
    }
}

function Build-Installer([string]$Version, [string]$PayloadKind = 'current') {
    $payload = Join-Path $testRoot $Version
    New-Item -Path $payload -ItemType Directory | Out-Null
    $source = Join-Path $payload 'fixture.cs'
    $fixture = @"
using System;
using System.IO;
using System.Reflection;
using System.Threading;
[assembly: AssemblyVersion("$Version.0")]
[assembly: AssemblyFileVersion("$Version.0")]
class Fixture
{
    static void Main(string[] args)
    {
        const string exitName = @"Local\$appName-Exit";
        if (args.Length == 1 && args[0] == "--exit")
        {
            EventWaitHandle running;
            if (EventWaitHandle.TryOpenExisting(exitName, out running))
            {
                using (running) { running.Set(); }
            }
            return;
        }
        if (args.Length != 2 && args.Length != 3)
        {
            return;
        }

        using (var shutdown = args.Length == 3 ? new EventWaitHandle(false, EventResetMode.AutoReset, exitName) : null)
        using (var mutex = new Mutex(true, @"Local\$appName"))
        {
            File.WriteAllText(args[0], "");
            while (!File.Exists(args[1]))
            {
                if (shutdown == null) { Thread.Sleep(50); }
                else if (shutdown.WaitOne(50)) { return; }
            }
        }
    }
}
"@
    Set-Content -LiteralPath $source -Value $fixture
    & $compiler /nologo /target:winexe /platform:x64 "/out:$payload\MouseHands.exe" $source
    Assert ($LASTEXITCODE -eq 0) "Failed to compile fixture $Version."
    Remove-Item -LiteralPath $source

    $extraDefines = @()
    Set-Content -LiteralPath (Join-Path $payload 'kept.txt') -Value $Version
    if ($PayloadKind -eq 'old') {
        New-Item -Path (Join-Path $payload 'retired') -ItemType Directory | Out-Null
        Set-Content -LiteralPath (Join-Path $payload 'retired\owned.txt') -Value 'old shipped bytes'
        Set-Content -LiteralPath (Join-Path $payload 'retired\locked.txt') -Value 'old shipped bytes'
        Set-Content -LiteralPath (Join-Path $payload 'retired\modified.txt') -Value 'old shipped bytes'
    }
    if ($PayloadKind -eq 'legacy') {
        $legacyFile = Join-Path $payload 'legacy-only.txt'
        Set-Content -LiteralPath $legacyFile -Value 'legacy shipped bytes'
        Set-Content -LiteralPath $legacyManifest -Value (Get-ManifestLine $legacyFile 'legacy-only.txt') -Encoding ascii
        $extraDefines += '/DTestLegacyNoManifest=1'
    } else {
        $lines = Get-ChildItem -LiteralPath $payload -File -Recurse | ForEach-Object {
            Get-ManifestLine $_.FullName ($_.FullName.Substring($payload.Length + 1))
        }
        Set-Content -LiteralPath (Join-Path $payload $manifestName) -Value $lines -Encoding ascii
    }
    if ($PayloadKind -eq 'current') {
        $extraDefines += "/DLegacyManifest=$legacyManifest"
    }
    & $Iscc /Qp "/DTestId=$testId" "/DAppVersion=$Version" "/DSourceDir=$payload" "/DOutputDir=$testRoot" @extraDefines $InstallerScript | Out-Host
    Assert ($LASTEXITCODE -eq 0) "Failed to compile setup $Version."
    $setup = Join-Path $testRoot "MouseHands-Setup-$Version-x64.exe"
    Assert (Test-Path -LiteralPath $setup) "Missing installer $Version."
    return $setup
}

function Invoke-Setup([string]$Path, [string]$Name, [string]$AdditionalArguments = '') {
    $log = Join-Path $testRoot "$Name.log"
    $arguments = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- "/LOG=' + $log + '" ' + $AdditionalArguments
    $process = Start-Process -FilePath $Path -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
    Write-Host "$Name exit code $($process.ExitCode)"
    return $process.ExitCode
}

function Assert-Version([string]$Version) {
    Assert ((Get-Item -LiteralPath $exe).VersionInfo.FileVersion -eq "$Version.0") "Wrong installed file version. Expected $Version."
    Assert ((Get-ItemPropertyValue -LiteralPath $uninstallKey -Name DisplayVersion) -eq $Version) "Wrong ARP version. Expected $Version."
}

$passed = $false
try {
    New-Item -Path $testRoot, $settingsDir -ItemType Directory | Out-Null
    Set-Content -LiteralPath $settingsFile -Value 'keep this'
    $legacyScript = Join-Path $testRoot 'LegacyApproved.iss'
    $legacySource = Get-Content -LiteralPath $InstallerScript -Raw
    $legacySource.Replace('  CurrentVersion := InstalledVersion;', '  CurrentVersion := 0;') |
        Set-Content -LiteralPath $legacyScript -NoNewline
    $activeScript = $InstallerScript
    try {
        $InstallerScript = $legacyScript
        $legacySetup = Build-Installer '1.0.1' 'legacy'
    } finally {
        $InstallerScript = $activeScript
    }
    $oldSetup = Build-Installer '1.2.0' 'old'
    $newSetup = Build-Installer '1.10.0'

    Assert ((Invoke-Setup $oldSetup fresh) -eq 0) 'First install failed.'
    Assert-Version '1.2.0'
    Assert (Test-Path -LiteralPath $startLink) 'Start Menu shortcut was not created.'
    New-ItemProperty -Path $runKey -Name $appName -Value $ownedRun -PropertyType String -Force | Out-Null

    $upgradeEdit = Join-Path $appDir 'kept.txt'
    Set-Content -LiteralPath $upgradeEdit -Value 'user edit before upgrade'
    $blockedEdit = [IO.File]::Open($upgradeEdit, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None)
    try {
        Assert ((Invoke-Setup $newSetup upgradeBlocked) -ne 0) 'Upgrade replaced a locked file without a recovery copy.'
    } finally {
        $blockedEdit.Dispose()
    }
    Assert-Version '1.2.0'
    Assert ((Get-Content -LiteralPath $upgradeEdit) -eq 'user edit before upgrade') 'The blocked upgrade altered the edited file.'
    Set-Content -LiteralPath $modifiedFile -Value 'user changed this'
    Set-Content -LiteralPath $unknownFile -Value 'user created this'
    $nestedPath = Join-Path $settingsDir 'nested-canary.txt'
    Set-Content -LiteralPath $nestedPath -Value 'keep this too'
    Set-Content -LiteralPath $plainFile -Value 'known bytes at an unowned path'
    $manifestPath = Join-Path $appDir $manifestName
    $unsafeEntries = @(
        (Get-ManifestLine $settingsFile "..\..\$appName\settings-canary.txt")
        (Get-ManifestLine $settingsFile $settingsFile)
        (Get-ManifestLine $plainFile 'protected.txt.')
        (Get-ManifestLine $plainFile 'protected.txt ')
        (Get-ManifestLine $nestedPath 'junction\nested-canary.txt')
    )
    Add-Content -LiteralPath $manifestPath -Value $unsafeEntries -Encoding ascii
    New-Item -Path $junction -ItemType Junction -Target $settingsDir | Out-Null
    try {
        $held = [IO.File]::Open($lockedFile, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        try {
            Assert ((Invoke-Setup $newSetup upgrade) -eq 0) 'Numeric upgrade from 1.2.0 to 1.10.0 failed.'
            Assert (Test-Path -LiteralPath $lockedFile) 'The held obsolete file should survive the first cleanup attempt.'
        } finally {
            $held.Dispose()
        }
        Assert (!(Test-Path -LiteralPath $retiredFile)) 'Upgrade left an unchanged file owned by the previous manifest.'
        Assert ((Get-Content -LiteralPath $modifiedFile) -eq 'user changed this') 'Upgrade removed or changed a modified old file.'
        Assert ((Get-Content -LiteralPath $unknownFile) -eq 'user created this') 'Upgrade removed or changed an untracked file.'
        Assert ((Get-Content -LiteralPath $settingsFile) -eq 'keep this') 'Upgrade followed a traversal or absolute manifest entry.'
        Assert ((Get-Content -LiteralPath $nestedPath) -eq 'keep this too') 'Upgrade followed the junction.'
        Assert ((Get-Content -LiteralPath $plainFile) -eq 'known bytes at an unowned path') 'Upgrade followed a trailing-dot or trailing-space alias.'
        Assert ((Get-Content -LiteralPath $upgradeEdit) -eq '1.10.0') 'Upgrade did not install the new program file.'
        $upgradeRecovery = @(Get-ChildItem -LiteralPath $recoveryDir -Directory -ErrorAction SilentlyContinue)
        Assert ($upgradeRecovery.Count -eq 1) 'Upgrade did not create a recovery copy before overwriting a modified program file.'
        Assert ((Get-Content -LiteralPath (Join-Path $upgradeRecovery[0].FullName 'kept.txt')) -eq 'user edit before upgrade') 'Upgrade lost the original edit.'
    }
    finally {
        Remove-FixtureJunction
        Remove-Item -LiteralPath $nestedPath
    }
    Assert-Version '1.10.0'
    Assert ((Get-ItemPropertyValue -LiteralPath $runKey -Name $appName) -eq $ownedRun) 'Upgrade changed startup entry.'
    Assert ((Invoke-Setup $newSetup reinstall) -eq 0) 'Same-version reinstall failed.'
    Assert-Version '1.10.0'

    Assert (!(Test-Path -LiteralPath $retiredFile)) 'Same-version reinstall recreated a retired file.'
    Assert (!(Test-Path -LiteralPath $lockedFile)) 'Reinstall failed to retry removal of the formerly locked file.'
    Assert ((Get-Content -LiteralPath $modifiedFile) -eq 'user changed this') 'Same-version reinstall changed a preserved file.'

    Assert ((Invoke-Setup $oldSetup downgrade) -ne 0) 'Silent downgrade was incorrectly accepted.'
    Assert-Version '1.10.0'
    Assert ((Get-Content -LiteralPath (Join-Path $testRoot 'downgrade.log') -Raw) -match 'downgrade') 'Downgrade was not logged.'

    $override = Join-Path $testRoot 'unexpected-destination'
    Assert ((Invoke-Setup $newSetup relocated ('"/DIR=' + $override + '"')) -ne 0) 'An overridden install directory was incorrectly accepted.'
    Assert (!(Test-Path -LiteralPath $override)) 'The overridden install directory was created.'

    Move-Item -LiteralPath $exe -Destination (Join-Path $testRoot 'displaced.exe')
    Assert ((Invoke-Setup $oldSetup missingFile) -ne 0) 'Missing executable bypassed the installed-version check.'
    Assert ((Get-ItemPropertyValue -LiteralPath $uninstallKey -Name DisplayVersion) -eq '1.10.0') 'Missing-file downgrade changed the installed version.'
    Assert ((Invoke-Setup $newSetup repair) -eq 0) 'Reinstall did not restore the missing executable.'
    Assert-Version '1.10.0'

    $fixture = Start-Process -FilePath $exe -ArgumentList ('"' + $readyFile + '" "' + $stopFile + '"') -WindowStyle Hidden -PassThru
    try {
        for ($attempt = 0; !(Test-Path -LiteralPath $readyFile) -and $attempt -lt 100; $attempt++) {
            Start-Sleep -Milliseconds 50
        }
        Assert (Test-Path -LiteralPath $readyFile) 'Running fixture did not start.'
        Assert ((Invoke-Setup $newSetup running) -ne 0) 'Running app was overwritten.'
        Assert (!$fixture.HasExited) 'Running app was forcibly closed.'
        Assert-Version '1.10.0'
    }
    finally {
        Set-Content -LiteralPath $stopFile -Value ''
        Assert ($fixture.WaitForExit(5000)) 'Running fixture did not exit after being signaled.'
    }

    Remove-Item -LiteralPath $readyFile, $stopFile
    $fixture = Start-Process -FilePath $exe -ArgumentList ('"' + $readyFile + '" "' + $stopFile + '" respond') -WindowStyle Hidden -PassThru
    try {
        for ($attempt = 0; !(Test-Path -LiteralPath $readyFile) -and $attempt -lt 100; $attempt++) {
            Start-Sleep -Milliseconds 50
        }
        Assert (Test-Path -LiteralPath $readyFile) 'Responsive fixture did not start.'
        Assert ((Invoke-Setup $newSetup runningResponsive) -eq 0) 'Installer did not close the responsive app and reinstall.'
        Assert ($fixture.WaitForExit(1000)) 'Responsive app did not exit.'
        Assert-Version '1.10.0'
    }
    finally {
        Set-Content -LiteralPath $stopFile -Value ''
        Assert ($fixture.WaitForExit(5000)) 'Responsive fixture cleanup did not finish.'
    }

    $kept = Join-Path $appDir 'kept.txt'
    Set-Content -LiteralPath $kept -Value 'user edited a current file'
    Set-ItemProperty -LiteralPath $runKey -Name $appName -Value $otherRun
    $held = [IO.File]::Open($kept, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    try {
        Assert ((Invoke-Setup $uninstaller uninstallBlocked) -ne 0) 'Uninstall proceeded without recovering a locked edited file.'
        Assert (Test-Path -LiteralPath $uninstaller) 'A failed recovery partially uninstalled MouseHands.'
    } finally {
        $held.Dispose()
    }
    Assert ((Get-Content -LiteralPath $kept) -eq 'user edited a current file') 'The blocked uninstall changed a current file.'
    Assert ((Invoke-Setup $uninstaller uninstallOther) -eq 0) 'Uninstall failed.'
    Assert (!(Test-Path -LiteralPath $exe)) 'Uninstall left the executable.'
    Assert (!(Test-Path -LiteralPath $uninstallKey)) 'Uninstall left its ARP record.'
    Assert (!(Test-Path -LiteralPath $startLink)) 'Uninstall left the Start Menu shortcut.'
    Assert ((Get-Content -LiteralPath $unknownFile) -eq 'user created this') 'Uninstall changed an untracked file.'
    $recovered = @(Get-ChildItem -LiteralPath $recoveryDir -File -Recurse | ForEach-Object { Get-Content -LiteralPath $_.FullName })
    $session = Get-ChildItem -LiteralPath $recoveryDir -Directory |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'retired\modified.txt') } | Select-Object -First 1
    Assert ((Get-Content -LiteralPath (Join-Path $session.FullName 'retired\modified.txt')) -eq 'user changed this') 'Recovered file lost its original relative path.'
    Assert ($recovered -contains 'user changed this') 'Uninstall did not recover a user-modified retired file.'
    Assert ($recovered -contains 'user edited a current file') 'Uninstall did not recover a user-modified current file.'
    Assert ($recovered -notcontains 'user created this') 'Uninstall copied an untracked file into recovery.'
    Assert ((Get-ItemPropertyValue -LiteralPath $runKey -Name $appName) -eq $otherRun) 'Uninstall removed another executable''s startup value.'

    Assert ((Invoke-Setup $legacySetup installAfterUninstall) -eq 0) 'Legacy reinstall after uninstall failed.'
    Assert-Version '1.0.1'
    Assert (!(Test-Path -LiteralPath (Join-Path $appDir $manifestName))) 'Legacy fixture unexpectedly installed a manifest.'
    $legacyFile = Join-Path $appDir 'legacy-only.txt'
    Assert (Test-Path -LiteralPath $legacyFile) 'Legacy fixture did not install its old-only file.'
    Assert ((Invoke-Setup $newSetup upgradeLegacy) -eq 0) 'Upgrade from a release without a manifest failed.'
    Assert-Version '1.10.0'
    Assert (!(Test-Path -LiteralPath $legacyFile)) 'No-manifest upgrade did not remove a known, unchanged legacy file.'
    Assert ((Invoke-Setup $legacySetup approvedRollback) -eq 0) 'Approved rollback fixture failed.'
    Assert-Version '1.0.1'
    Assert (Test-Path -LiteralPath (Join-Path $appDir $manifestName)) 'Legacy fixture did not leave the previous modern manifest.'
    Assert (Test-Path -LiteralPath $legacyFile) 'Legacy fixture did not restore the old-only file.'
    Set-ItemProperty -LiteralPath $uninstallKey -Name DisplayVersion -Value '1.10.0'
    Assert ((Invoke-Setup $newSetup upgradeAfterRollback) -eq 0) 'Upgrade following approved rollback failed.'
    Assert (!(Test-Path -LiteralPath $legacyFile)) 'Upgrade after rollback ignored the legacy-owned file.'
    $installedManifest = Join-Path $appDir $manifestName
    $manifestBytes = [IO.File]::ReadAllBytes($installedManifest)
    $manifestHash = (Get-FileHash -LiteralPath $installedManifest -Algorithm SHA256).Hash
    $inventoryRestored = $false
    $kept = Join-Path $appDir 'kept.txt'
    Set-Content -LiteralPath $kept -Value 'user edit with unavailable inventory'
    try {
        Remove-Item -LiteralPath $installedManifest
        Assert ((Invoke-Setup $uninstaller uninstallMissingInventory) -ne 0) 'Uninstall continued despite a missing inventory.'
        Assert ((Get-Content -LiteralPath $kept) -eq 'user edit with unavailable inventory') 'Uninstall removed an edited file without a valid inventory.'
        $manifestLines = [Text.Encoding]::ASCII.GetString($manifestBytes) -split '\r?\n'
        $manifestLines | Where-Object { $_ -and $_ -notmatch '\tkept\.txt$' } |
            Set-Content -LiteralPath $installedManifest -Encoding ascii
        Assert ((Invoke-Setup $uninstaller uninstallIncompleteInventory) -ne 0) 'Uninstall accepted an inventory missing a valid entry.'
        Assert ((Get-Content -LiteralPath $kept) -eq 'user edit with unavailable inventory') 'Uninstall changed an edited file under an incomplete inventory.'
        Assert ((Invoke-Setup $newSetup repairInventory) -eq 0) 'Repair did not restore the inventory.'
        Assert ((Get-FileHash -LiteralPath $installedManifest -Algorithm SHA256).Hash -eq $manifestHash) 'Repair left an incomplete inventory.'
        $inventoryRestored = $true
        $repairCopies = @(Get-ChildItem -LiteralPath $recoveryDir -File -Recurse |
            ForEach-Object { Get-Content -LiteralPath $_.FullName })
        Assert ($repairCopies -contains 'user edit with unavailable inventory') 'Repair lost the edited file.'
    } finally {
        if (!$inventoryRestored -and (Test-Path -LiteralPath $uninstaller)) {
            [IO.File]::WriteAllBytes($installedManifest, $manifestBytes)
        }
    }
    Set-ItemProperty -LiteralPath $runKey -Name $appName -Value $ownedRun
    Assert ((Invoke-Setup $uninstaller uninstallOwned) -eq 0) 'Uninstall with owned startup failed.'
    Assert ($null -eq (Get-ItemProperty -LiteralPath $runKey -Name $appName -ErrorAction SilentlyContinue)) 'Uninstall left its own startup value.'
    Assert ((Get-Content -LiteralPath $settingsFile) -eq 'keep this') 'Settings canary changed.'
    $passed = $true
    Write-Host 'Installer smoke checks passed.'
}
finally {
    if (Test-Path -LiteralPath $uninstaller) {
        [void](Invoke-Setup $uninstaller cleanup)
    }
    Remove-ItemProperty -LiteralPath $runKey -Name $appName -ErrorAction SilentlyContinue
    Remove-FixtureJunction
    if (Test-Path -LiteralPath $settingsFile) { Remove-Item -LiteralPath $settingsFile }
    if (Test-Path -LiteralPath $plainFile) { Remove-Item -LiteralPath $plainFile }
    if (Test-Path -LiteralPath $unknownFile) { Remove-Item -LiteralPath $unknownFile }
    $retired = Join-Path $appDir 'retired'
    if ((Test-Path -LiteralPath $retired) -and !(Get-ChildItem -LiteralPath $retired -Force)) { Remove-Item -LiteralPath $retired }
    if ((Test-Path -LiteralPath $appDir) -and !(Get-ChildItem -LiteralPath $appDir -Force)) { Remove-Item -LiteralPath $appDir }
    if (Test-Path -LiteralPath $recoveryDir) {
        $resolvedRecovery = (Resolve-Path -LiteralPath $recoveryDir).Path
        Assert ($resolvedRecovery -eq (Join-Path $settingsDir 'RecoveredFiles')) 'Refusing to remove an unexpected fixture recovery directory.'
        Remove-Item -LiteralPath $resolvedRecovery -Recurse
    }
    if (Test-Path -LiteralPath $settingsDir) { Remove-Item -LiteralPath $settingsDir }
    if ($passed) {
        $resolved = (Resolve-Path -LiteralPath $testRoot).Path
        $expected = [System.IO.Path]::GetFullPath((Join-Path ([System.IO.Path]::GetTempPath()) $appName))
        Assert ($resolved -eq $expected) 'Refusing to remove an unexpected fixture directory.'
        Remove-Item -LiteralPath $resolved -Recurse
    } else {
        Write-Host "Fixture logs retained in $testRoot"
    }
}
