param(
    [string]$BuildScript = (Join-Path (Split-Path -Parent $PSScriptRoot) 'build.ps1')
)
$ErrorActionPreference = 'Stop'
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('MouseHandsPortableTest-' + [guid]::NewGuid().ToString('N'))
$windows = Join-Path $testRoot 'windows'
$dist = Join-Path $testRoot 'dist'
$portable = Join-Path $dist 'windows-x64'
$fakeDotnet = Join-Path $testRoot 'Publish-Fixture.ps1'
$previousCompiler = $env:MOUSEHANDS_DOTNET
function Assert([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}
try {
    New-Item -ItemType Directory -Path $windows | Out-Null
    Copy-Item -LiteralPath $BuildScript -Destination (Join-Path $windows 'build.ps1')
    @'
$destination = $args[([array]::IndexOf($args, '-o') + 1)]
foreach ($argument in $args) {
    if ($argument -like '-p:Version=*') { $version = $argument.Substring(11) }
}
Set-Content -LiteralPath (Join-Path $destination 'MouseHands.exe') -Value "program $version"
Set-Content -LiteralPath (Join-Path $destination 'MouseHands.ico') -Value 'icon'
if ($version -eq '1.0.2') {
    Set-Content -LiteralPath (Join-Path $destination 'retired.bin') -Value 'old payload'
    Set-Content -LiteralPath (Join-Path $destination 'edited.bin') -Value 'old shipped bytes'
}
exit 0
'@ | Set-Content -LiteralPath $fakeDotnet

    $env:MOUSEHANDS_DOTNET = $fakeDotnet
    $build = Join-Path $windows 'build.ps1'
    & $build -Version 1.0.2 | Out-Host
    $exe = Join-Path $portable 'MouseHands.exe'
    $retired = Join-Path $portable 'retired.bin'
    $edited = Join-Path $portable 'edited.bin'
    $unknown = Join-Path $portable 'user.txt'
    Set-Content -LiteralPath $edited -Value 'user edited'
    Set-Content -LiteralPath $unknown -Value 'user created'
    & $build -Version 1.0.3 | Out-Host
    Assert ((Get-Content -LiteralPath $exe) -eq 'program 1.0.3') 'New portable payload did not reach the stable executable path.'
    Assert (!(Test-Path -LiteralPath $retired)) 'The stable portable output retained an obsolete payload file.'
    $backups = @(Get-ChildItem -LiteralPath $dist -Directory -Force -Filter '.previous-*')
    Assert ($backups.Count -eq 1) 'The build did not keep one copy of the portable output containing user changes.'
    Assert ((Get-Content -LiteralPath (Join-Path $backups[0].FullName 'edited.bin')) -eq 'user edited') 'Edited old output was lost.'
    Assert ((Get-Content -LiteralPath (Join-Path $backups[0].FullName 'user.txt')) -eq 'user created') 'Untracked old output was lost.'
    & $build -Version 1.0.3 | Out-Host
    Assert (@(Get-ChildItem -LiteralPath $dist -Directory -Force -Filter '.previous-*').Count -eq 1) 'A clean same-version refresh left an unnecessary backup.'
    Assert (@(Get-ChildItem -LiteralPath $dist -Directory -Force -Filter '.publish-*').Count -eq 0) 'A staging directory was left behind.'
    Write-Host 'Portable replacement fixture passed.'
}
finally {
    $env:MOUSEHANDS_DOTNET = $previousCompiler
    if (Test-Path -LiteralPath $testRoot) {
        $resolved = (Resolve-Path -LiteralPath $testRoot).Path
        Assert ($resolved -eq $testRoot) 'Refusing to remove an unexpected fixture directory.'
        Remove-Item -LiteralPath $resolved -Recurse
    }
}
