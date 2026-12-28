#Requires -Version 7.3
[CmdletBinding()]
param(
    [string] $ReleasePath = "$PSScriptRoot/../../src/AllInOne.Mod/bin/Release/net6.0",
    [string] $PreviousPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath("$PSScriptRoot/../..")
$id = [guid]::NewGuid().ToString('N')
$root = Join-Path $repo ".plan/update-$id"
$game = Join-Path $root 'steamapps/common/Supermarket Simulator'
$acf = Join-Path $root 'steamapps/appmanifest_2670630.acf'
$relative = 'BepInEx/plugins/AllInOne'
$target = Join-Path $game $relative
$package = Join-Path $root 'package'
$release = Join-Path $package $relative
$script = Join-Path $package 'scripts/update.ps1'
$backups = Join-Path $root 'backups'
$sums = Join-Path $package 'SHA256SUMS.txt'
$ini = Join-Path $game 'doorstop_config.ini'
$enabled = "[General]`r`nenabled = true`r`n[UnityMono]`r`ndebug_enabled = false`r`n"
$disabled = "[General]`nenabled = false`n[Other]`nenabled = true`n"
$params = @{ GamePath = $game; BackupRoot = $backups }
$plugins = 'AllInOne.Mod.dll', 'AllInOne.Core.dll'
$mod = $plugins[0]
$core = $plugins[1]
$sidecar = "AllInOne/$('A' * 64).aio"
$originals = @(
    'Supermarket Simulator.exe', 'UnityPlayer.dll', 'GameAssembly.dll',
    'Supermarket Simulator_Data/il2cpp_data/Metadata/global-metadata.dat',
    'winhttp.dll', 'dotnet/coreclr.dll', 'BepInEx/core/BepInEx.Core.dll', 'BepInEx/core/BepInEx.Unity.IL2CPP.dll',
    'BepInEx/config/settings.cfg', 'BepInEx/plugins/Other.dll', 'slot.sav',
    $sidecar, "$sidecar.bak", "$sidecar.rollback", "$relative/legacy.aio"
)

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

function Get-GameFiles([switch] $ExcludePair) {
    $items = foreach ($file in Get-ChildItem -LiteralPath $game -Recurse -File -Force) {
        if ($ExcludePair -and $file.DirectoryName -eq $target -and $file.Name -in $plugins) { continue }
        "$($file.FullName) $((Get-FileHash -LiteralPath $file.FullName).Hash)"
    }
    return ($items | Sort-Object) -join [Environment]::NewLine
}

function Set-FixtureScript([string] $ProcessName = $id, [switch] $Next) {
    # Replace only the fixture process and pins in an isolated copy.
    $copy = [IO.File]::ReadAllText("$repo/scripts/update.ps1")
    $copy = $copy.Replace('$processName = ''Supermarket Simulator''', ('$processName = ''' + $ProcessName + ''''))
    foreach ($name in $originals) {
        $pattern = "'" + [regex]::Escape($name) + "' = '[A-F0-9]{64}'"
        $hash = (Get-FileHash -LiteralPath "$game/$name").Hash
        $copy = $copy -creplace $pattern, "'$name' = '$hash'"
    }
    # Real older releases must pass the production allowlist. The fake prior and the
    # simulated next release each have one extra source pair in their own script.
    if ($Next -or !$PreviousPath) {
        $sourceMod = if ($Next) { (Get-FileHash -LiteralPath "$ReleasePath/$mod").Hash } else { $prior[$mod] }
        $sourceCore = if ($Next) { (Get-FileHash -LiteralPath "$ReleasePath/$core").Hash } else { $prior[$core] }
        $marker = '$supportedPairs = @{'
        $copy = $copy.Replace($marker, $marker + [Environment]::NewLine + "    '$sourceMod' = '$sourceCore'")
    }
    [IO.File]::WriteAllText($script, $copy)
}

function Set-Checksums {
    $lines = foreach ($dll in $plugins) {
        "$((Get-FileHash -LiteralPath "$release/$dll").Hash.ToLowerInvariant())  $relative/$dll"
    }
    $lines += "$((Get-FileHash -LiteralPath $script).Hash)  scripts/update.ps1"
    Set-Content -LiteralPath $sums -Value $lines
}

try {
    $null = New-Item -ItemType Directory -Path $root
    foreach ($path in $target, $release, "$package/scripts") {
        $null = [IO.Directory]::CreateDirectory($path)
    }
    foreach ($name in $originals) {
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName("$game/$name"))
        [IO.File]::WriteAllText("$game/$name", "Fixture $name")
    }
    [IO.File]::WriteAllText($ini, $enabled)
    $prior = @{}
    foreach ($dll in $plugins) {
        [IO.File]::Copy("$ReleasePath/$dll", "$release/$dll")
        if ($PreviousPath) { [IO.File]::Copy("$PreviousPath/$dll", "$target/$dll") }
        else {
            # A PE overlay changes the digest without changing the assembly identity.
            [IO.File]::Copy("$release/$dll", "$target/$dll")
            [IO.File]::AppendAllText("$target/$dll", 'prior')
        }
        $prior[$dll] = (Get-FileHash -LiteralPath "$target/$dll").Hash
        Assert-True ($prior[$dll] -ne (Get-FileHash -LiteralPath "$release/$dll").Hash) "distinct $dll"
    }
    $from = [Diagnostics.FileVersionInfo]::GetVersionInfo("$target/$mod").ProductVersion
    $to = [Diagnostics.FileVersionInfo]::GetVersionInfo("$release/$mod").ProductVersion
    Write-Host "Testing update $from -> $to (synthetic previous pair: $(!$PreviousPath))"
    $initial = Get-GameFiles
    $unchanged = Get-GameFiles -ExcludePair
    $steam = @('"appid" "2670630"', '"buildid" "27571183"', '"installdir" "Supermarket Simulator"')
    Set-Content -LiteralPath $acf -Value $steam
    Set-FixtureScript (Get-Process -Id $PID).ProcessName
    Assert-Rejected { & $script @params } 'Game is running'
    Set-FixtureScript
    Set-Checksums
    Assert-Rejected { & $script -GamePath $game -BackupRoot "$game/backups" } 'outside the game'
    Assert-Rejected { & $script @params -PackagePath $game } 'outside the game'
    Assert-Rejected { & $script @params -PackagePath "$package/../package" } 'absolute local path'
    $link = Join-Path $root 'backup-link'
    $null = New-Item -ItemType Junction -Path $link -Target $game
    try { Assert-Rejected { & $script -GamePath $game -BackupRoot "$link/backups" } 'link or junction' }
    finally { [IO.Directory]::Delete($link, $false) }
    $lock = [IO.File]::OpenRead("$game/Supermarket Simulator.exe")
    try { Assert-Rejected { & $script @params } 'Open' }
    finally { $lock.Dispose() }
    Set-Content -LiteralPath $acf -Value ($steam -replace '27571183', '123')
    Assert-Rejected { & $script @params } 'Expected Steam build'
    Set-Content -LiteralPath $acf -Value $steam
    foreach ($name in 'GameAssembly.dll', 'winhttp.dll', 'dotnet/coreclr.dll') {
        [IO.File]::AppendAllText("$game/$name", 'modified')
        Assert-Rejected { & $script @params } 'SHA-256 mismatch'
        [IO.File]::WriteAllText("$game/$name", "Fixture $name")
    }
    [IO.File]::WriteAllText("$game/dotnet/coreclr.dll", '')
    Assert-Rejected { & $script @params } 'SHA-256 mismatch'
    [IO.File]::WriteAllText("$game/dotnet/coreclr.dll", 'Fixture dotnet/coreclr.dll')
    foreach ($content in '', $disabled, '[General]', "[General]`n; enabled=true", "[Other]`nenabled=true",
             "[General]`nenabled=", "[General]`nenabled=true`nenabled=false", "[General]`n[General]`nenabled=true") {
        [IO.File]::WriteAllText($ini, $content)
        $unchangedIni = Get-GameFiles
        Assert-Rejected { & $script @params } 'doorstop_config.ini'
        Assert-True ((Get-GameFiles) -eq $unchangedIni -and !(Test-Path -LiteralPath $backups)) 'invalid loader leaves INI and DLLs untouched before snapshot'
    }
    [IO.File]::WriteAllText($ini, $enabled)
    foreach ($dll in $plugins) {
        $bytes = [IO.File]::ReadAllBytes("$target/$dll")
        [IO.File]::AppendAllText("$target/$dll", 'external edit')
        $external = Get-GameFiles
        Assert-Rejected { & $script @params } 'Unsupported installed plugin pair'
        Assert-True ((Get-GameFiles) -eq $external) "unknown $dll left intact"
        [IO.File]::WriteAllBytes("$target/$dll", $bytes)
    }
    Add-Content -LiteralPath $sums -Value (Get-Content -LiteralPath $sums)[0]
    Assert-Rejected { & $script @params } 'duplicate SHA256SUMS'
    Set-Content -LiteralPath $sums -Value (Get-Content -LiteralPath $sums)[0]
    Assert-Rejected { & $script @params } 'Package SHA-256 mismatch'
    Set-Checksums
    [IO.File]::AppendAllText("$release/$core", 'corrupt')
    Assert-Rejected { & $script @params } 'Package SHA-256 mismatch'
    [IO.File]::Copy("$release/$mod", "$release/$core", $true)
    Set-Checksums
    Assert-Rejected { & $script @params } 'Unexpected assembly'
    [IO.File]::Copy("$ReleasePath/$core", "$release/$core", $true)
    Set-Checksums
    Assert-True ((Get-GameFiles) -eq $initial -and !(Test-Path -LiteralPath $backups)) 'preflight leaves no changes'

    # The second file is readable but cannot be replaced. First must be restored.
    [IO.File]::SetAttributes("$release/$mod", [IO.FileAttributes]::ReadOnly)
    $lock = [IO.File]::Open("$target/$core", 'Open', 'Read', 'Read')
    try { Assert-Rejected { & $script @params } 'Move' }
    finally {
        $lock.Dispose()
        [IO.File]::SetAttributes("$release/$mod", [IO.FileAttributes]::Normal)
    }
    Assert-True ((Get-GameFiles) -eq $initial) 'automatic rollback on second file failure'

    $update = & $script @params -WarningVariable notices
    Assert-True ("$notices" -match 'AllInOne.*separately.*RC10 writes AIOS v2.*AIOS v3 for an expanded delivery area.*Versions before RC8 cannot read v3.*All players need RC10.*protocol 3') 'warn about separate save backup, expanded delivery area and protocol before playing'
    $read = @{ GamePath = $game; ManifestHash = $update.ManifestHash }
    $backup = $update.Backup
    $entries = @(Get-ChildItem -LiteralPath $backup -Force -Recurse -Name)
    Assert-True (!(Compare-Object ($plugins + 'manifest.json') $entries -CaseSensitive)) 'backup contains only plugin pair and manifest'
    foreach ($dll in $plugins) {
        Assert-True ((Get-FileHash -LiteralPath "$backup/$dll").Hash -eq $prior[$dll]) "preserved previous $dll"
        Assert-True ((Get-FileHash "$target/$dll").Hash -eq (Get-FileHash "$release/$dll").Hash) "updated $dll"
    }
    Assert-True ((Get-GameFiles -ExcludePair) -eq $unchanged) 'originals, settings, foreign plugin, native save and sidecars untouched'
    $first = Get-GameFiles
    $verified = & $script @read -Verify $backup
    Assert-True ($verified.Action -eq 'Verify') 'verify installed pair'
    foreach ($content in '', $disabled, '[General]') {
        [IO.File]::WriteAllText($ini, $content)
        $unchangedIni = Get-GameFiles
        Assert-Rejected { & $script @read -Verify $backup } 'doorstop_config.ini'
        Assert-True ((Get-GameFiles) -eq $unchangedIni) 'invalid loader cannot pass verification or change files'
    }
    [IO.File]::WriteAllText($ini, $enabled)
    $null = & $script @read -Verify $backup
    Assert-Rejected { & $script @params } 'Unsupported installed plugin pair'
    Assert-True ((Get-GameFiles) -eq $first) 'current candidate cannot be updated onto itself'
    foreach ($content in '', 'external edit') {
        [IO.File]::WriteAllText("$game/dotnet/coreclr.dll", $content)
        Assert-Rejected { & $script @read -Verify $backup } 'SHA-256 mismatch'
        Assert-Rejected { & $script @read -Rollback $backup } 'SHA-256 mismatch'
    }
    [IO.File]::WriteAllText("$game/dotnet/coreclr.dll", 'Fixture dotnet/coreclr.dll')
    Assert-True ((Get-GameFiles) -eq $first) 'invalid runtime blocks Verify and Rollback before writes'
    foreach ($dll in $plugins) { [IO.File]::AppendAllText("$release/$dll", 'next') }
    Set-FixtureScript -Next
    Set-Checksums
    $next = & $script @params -PackagePath $package
    Assert-Rejected { & $script @read -Rollback $backup } 'Unexpected installed file'
    $null = & $script -GamePath $game -Rollback $next.Backup -ManifestHash $next.ManifestHash
    Assert-True ((Get-GameFiles) -eq $first) 'subsequent update and reverse order'
    foreach ($name in 'manifest.json', $core) {
        $bytes = [IO.File]::ReadAllBytes("$backup/$name")
        [IO.File]::AppendAllText("$backup/$name", 'corrupt')
        Assert-Rejected { & $script @read -Rollback $backup } 'SHA-256 mismatch'
        [IO.File]::WriteAllBytes("$backup/$name", $bytes)
    }
    [IO.File]::AppendAllText("$game/UnityPlayer.dll", 'changed')
    Assert-Rejected { & $script @read -Rollback $backup } 'Backup does not match target'
    [IO.File]::WriteAllText("$game/UnityPlayer.dll", 'Fixture UnityPlayer.dll')
    [IO.File]::AppendAllText("$target/$core", 'changed')
    Assert-Rejected { & $script @read -Rollback $backup } 'Unexpected installed file'
    [IO.File]::Copy("$ReleasePath/$core", "$target/$core", $true)
    Assert-True ((Get-GameFiles) -eq $first) 'snapshot and both files checked before rollback'
    $edits = 'BepInEx/config/settings.cfg', 'slot.sav', $sidecar, "$sidecar.bak", "$sidecar.rollback"
    foreach ($file in $edits) { [IO.File]::WriteAllText("$game/$file", "user edit $file") }
    $edited = Get-GameFiles -ExcludePair
    [IO.File]::Delete($sums)
    foreach ($dll in $plugins) { [IO.File]::Delete("$release/$dll") }
    $lock = [IO.File]::Open("$target/$core", 'Open', 'Read', 'Read')
    try { Assert-Rejected { & $script @read -Rollback $backup } 'Move' }
    finally { $lock.Dispose() }
    Assert-Rejected { & $script @read -Verify $backup } 'SHA-256 mismatch'
    [IO.File]::WriteAllText($ini, $disabled)
    $null = & $script @read -Rollback $backup -WarningVariable notices
    Assert-True ("$notices" -match 'separate backup.*AllInOne.*pre-RC10') 'warn that rollback needs a separate pre-RC10 save backup'
    Assert-True ([IO.File]::ReadAllText($ini) -ceq $disabled) 'rollback preserves disabled loader'
    [IO.File]::WriteAllText($ini, $enabled)
    $null = & $script @read -Rollback $backup
    Assert-True ((Get-GameFiles -ExcludePair) -eq $edited) 'settings, save and sidecars edited after update survive rollback'
    foreach ($file in $edits) { [IO.File]::WriteAllText("$game/$file", "Fixture $file") }
    Assert-True ((Get-GameFiles) -eq $initial) 'resume interrupted rollback and repeat without package dependency'
}
finally {
    if (Test-Path -LiteralPath $root) {
        $resolved = (Resolve-Path -LiteralPath $root).ProviderPath
        if ($resolved -eq "$repo\.plan\update-$id" -and $resolved -eq $root) {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
