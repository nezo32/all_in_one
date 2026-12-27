#Requires -Version 7.3
[CmdletBinding(DefaultParameterSetName = 'Build')]
param(
    [string] $LoaderZip,
    [Parameter(ParameterSetName = 'Build')] [string] $ReleasePath = "$PSScriptRoot/../../src/AllInOne.Mod/bin/Release/net6.0",
    [Parameter(ParameterSetName = 'Package', Mandatory)] [string] $PackagePath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath("$PSScriptRoot/../..")
$id = [guid]::NewGuid().ToString('N')
$root = Join-Path $repo ".plan/installer-$id"
$game = Join-Path $root 'steamapps/common/Supermarket Simulator'
$acf = Join-Path $root 'steamapps/appmanifest_2670630.acf'
$metadata = 'Supermarket Simulator_Data/il2cpp_data/Metadata/global-metadata.dat'
$release = 'src/AllInOne.Mod/bin/Release/net6.0'
$scriptPath = Join-Path $root 'scripts/install.ps1'
$backups = Join-Path $root 'backups'
$archive = Join-Path $root 'loader.zip'
$templateRoot = $repo
if ($PackagePath) {
    $templateRoot = $PackagePath
    $release = 'BepInEx/plugins/AllInOne'
    $ReleasePath = Join-Path $PackagePath $release
}
$template = Get-Content -LiteralPath "$templateRoot/scripts/install.ps1" -Raw
$params = @{ GamePath = $game; BackupRoot = $backups; LoaderZip = $archive }

function Assert-True([bool] $Test, [string] $Description) {
    if (!$Test) { throw "FAIL $Description" }
    Write-Host "PASS $Description"
}

function Assert-Rejected([scriptblock] $Action, [string] $Pattern) {
    try { & $Action }
    catch {
        if ($_.Exception.Message -notmatch $Pattern) { throw }
        Write-Host "PASS rejected $Pattern"
        return
    }
    throw "Expected failure matching $Pattern"
}

function Set-FixtureScript([string] $ProcessName = $id, [string] $ZipPath = $archive, [switch] $Interrupt) {
    # Replace only the fixture's game identity and process. Production has no test bypass.
    $copy = $template.Replace('$processName = ''Supermarket Simulator''', ('$processName = ''' + $ProcessName + ''''))
    foreach ($item in @(
        @('10C762A3A9565D84698629CB00B172D285DF85A3FC1418285F50725525A7CB52', "$game/GameAssembly.dll"),
        @('D021CCC7B5F0DE451C8C833DAA6448AA8B0877D2051ABACD8F2E87503161AEF6', "$game/$metadata")
    )) {
        $copy = $copy.Replace($item[0], (Get-FileHash -LiteralPath $item[1]).Hash)
    }
    if ($ZipPath -ne $archive) {
        $copy = $copy.Replace('0DB23E255F957D8C8E1EB5FA4C3A02487B14B9440EB2864ABF30E9EC76CA1F60', (Get-FileHash $ZipPath).Hash)
    }
    if ($Interrupt) {
        $copy = $copy.Replace('$copied.Add($relative)', '$copied.Add($relative); if ($copied.Count -eq 3) { throw "Simulated I/O failure" }')
    }
    Set-Content -LiteralPath $scriptPath -Value $copy
}

function Get-GameFiles {
    (Get-ChildItem -LiteralPath $game -File -Recurse -Force | Get-FileHash |
        Sort-Object Path | ForEach-Object { "$($_.Path) $($_.Hash)" }) -join "`n"
}

try {
    $null = New-Item -ItemType Directory -Path $root
    $null = New-Item -ItemType Directory -Path "$root/scripts", "$root/$release", (Split-Path "$game/$metadata") -Force
    foreach ($name in 'AllInOne.Mod.dll', 'AllInOne.Core.dll') {
        [IO.File]::Copy("$ReleasePath/$name", "$root/$release/$name")
    }
    if ($LoaderZip) { Copy-Item -LiteralPath $LoaderZip -Destination $archive }
    else {
        $url = [regex]::Match($template, "https://builds\.bepinex\.dev/[^']+\.zip").Value
        Invoke-WebRequest -Uri $url -OutFile $archive
    }
    foreach ($name in 'Supermarket Simulator.exe', 'UnityPlayer.dll', 'GameAssembly.dll', $metadata, 'untouched.sav') {
        Set-Content -LiteralPath "$game/$name" -Value "Fixture $name"
    }
    $initial = Get-GameFiles
    $steam = @('"appid" "2670630"', '"buildid" "27571183"', '"installdir" "Supermarket Simulator"')
    Set-Content -LiteralPath $acf -Value $steam
    Set-FixtureScript -ProcessName (Get-Process -Id $PID).ProcessName
    Assert-Rejected { & $scriptPath @params } 'Game is running'
    Set-FixtureScript
    if ($PackagePath) {
        $sums = "$root/SHA256SUMS.txt"
        Assert-Rejected { & $scriptPath @params } 'SHA256SUMS.txt'
        [IO.File]::Copy("$PackagePath/SHA256SUMS.txt", $sums)
        Add-Content -LiteralPath $sums -Value (Get-Content -LiteralPath $sums)[0]
        Assert-Rejected { & $scriptPath @params } 'duplicate SHA256SUMS'
        [IO.File]::Copy("$PackagePath/SHA256SUMS.txt", $sums, $true)
        $core = "$root/$release/AllInOne.Core.dll"
        [IO.File]::AppendAllText($core, 'corrupt')
        Assert-Rejected { & $scriptPath @params } 'Package SHA-256 mismatch'
        [IO.File]::Copy("$ReleasePath/AllInOne.Core.dll", $core, $true)
        Assert-True (!(Test-Path -LiteralPath $backups)) 'package preflight before backup or download'
    }
    Assert-Rejected { & $scriptPath -GamePath $game -BackupRoot "$game/backup" } 'outside the game'
    $link = Join-Path $root 'backup-link'
    $null = New-Item -ItemType Junction -Path $link -Target $game
    try { Assert-Rejected { & $scriptPath -GamePath $game -BackupRoot "$link/backups" } 'link or junction' }
    finally { [IO.Directory]::Delete($link, $false) }
    Set-Content -LiteralPath $acf -Value ($steam -replace '27571183', '123')
    Assert-Rejected { & $scriptPath @params } 'Expected Steam build'
    Set-Content -LiteralPath $acf -Value $steam
    Add-Content -LiteralPath "$game/$metadata" -Value 'changed'
    Assert-Rejected { & $scriptPath @params } 'Unexpected game binary'
    Set-Content -LiteralPath "$game/$metadata" -Value "Fixture $metadata"
    Set-Content -LiteralPath "$game/winhttp.dll" -Value 'Other proxy'
    Assert-Rejected { & $scriptPath @params } 'Existing file or mod'
    Assert-True ((Get-Content -LiteralPath "$game/winhttp.dll") -eq 'Other proxy') 'foreign DLL preserved'
    Remove-Item -LiteralPath "$game/winhttp.dll"
    $badZip = "$root/unsafe.zip"
    $zip = [IO.Compression.ZipFile]::Open($badZip, [IO.Compression.ZipArchiveMode]::Create)
    try { $null = $zip.CreateEntry('BepInEx/../../outside.txt') } finally { $zip.Dispose() }
    $params.LoaderZip = $badZip
    Assert-Rejected { & $scriptPath @params } 'SHA-256 mismatch'
    Set-FixtureScript -ZipPath $badZip
    Assert-Rejected { & $scriptPath @params } 'Unsafe loader entry'
    $params.LoaderZip = $archive
    Assert-True ((Get-GameFiles) -eq $initial) 'no changes on failed preflight'
    Set-FixtureScript -Interrupt
    Assert-Rejected { & $scriptPath @params } 'Simulated I/O failure'
    Assert-True (((Get-GameFiles) -eq $initial) -and !(Test-Path "$game/BepInEx")) 'automatic rollback'
    Set-FixtureScript
    $result = & $scriptPath @params
    Assert-True ($result.Files -eq 231) '229 loader files and 2 assemblies'
    $backup = $result.Backup
    $manifest = "$backup/manifest.json"
    $read = @{ GamePath = $game; ManifestHash = $result.ManifestHash }
    $plan = Get-Content $manifest -Raw | ConvertFrom-Json -AsHashtable
    Assert-True ($plan.Original.Count -eq 4 -and $plan.AddedDirectories.Count -eq 6) 'backup and directory inventory'
    foreach ($dll in 'AllInOne.Mod.dll', 'AllInOne.Core.dll') {
        Assert-True ((Get-FileHash "$game/BepInEx/plugins/AllInOne/$dll").Hash -eq (Get-FileHash "$root/$release/$dll").Hash) $dll
    }
    $verified = & $scriptPath @read -Verify $backup
    Assert-True ($verified.Action -eq 'Verify') 'verification'
    Assert-Rejected { & $scriptPath @params } 'Existing file or mod'
    $before = Get-GameFiles
    [IO.File]::Copy($manifest, "$root/safe.json")
    $plan.AddedFiles['../outside.txt'] = '0' * 64
    $plan | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $manifest
    Assert-Rejected { & $scriptPath @read -Rollback $backup } 'SHA-256 mismatch'
    Assert-Rejected { & $scriptPath -GamePath $game -Rollback $backup -ManifestHash (Get-FileHash $manifest).Hash } 'Manifest paths differ'
    [IO.File]::Copy("$root/safe.json", $manifest, $true)
    Add-Content -LiteralPath "$game/doorstop_config.ini" -Value '# user edit'
    Assert-Rejected { & $scriptPath @read -Rollback $backup } 'SHA-256 mismatch'
    [IO.File]::Copy("$backup/payload/doorstop_config.ini", "$game/doorstop_config.ini", $true)
    Assert-True ((Get-GameFiles) -eq $before) 'rollback validates everything before deletion'
    Set-Content "$game/BepInEx/LogOutput.log" 'Log'
    Set-Content "$game/BepInEx/plugins/Other.dll" 'Foreign plugin'
    $null = & $scriptPath @read -Rollback $backup
    $null = & $scriptPath @read -Rollback $backup
    Assert-True ((Get-Content "$game/BepInEx/LogOutput.log") -eq 'Log' -and (Get-Content "$game/BepInEx/plugins/Other.dll") -eq 'Foreign plugin') 'foreign files and repeated rollback'
    Remove-Item -LiteralPath "$game/BepInEx/LogOutput.log", "$game/BepInEx/plugins/Other.dll"
    Assert-True ((Get-GameFiles) -eq $initial) 'all original files and fixture save unchanged'
}
finally {
    $resolved = (Resolve-Path -LiteralPath $root).ProviderPath
    if ($resolved -eq "$repo\.plan\installer-$id" -and $resolved -eq $root) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
