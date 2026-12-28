#Requires -Version 7.3
[CmdletBinding(DefaultParameterSetName = 'Install')]
param(
    [Parameter(Mandatory)] [string] $GamePath,
    [Parameter(ParameterSetName = 'Install')] [string] $BackupRoot = "$env:LOCALAPPDATA\AllInOne\Backups",
    [Parameter(ParameterSetName = 'Install')] [string] $LoaderZip,
    [Parameter(ParameterSetName = 'Install')] [switch] $WaitForReceipt,
    [Parameter(ParameterSetName = 'Verify', Mandatory)] [string] $Verify,
    [Parameter(ParameterSetName = 'Rollback', Mandatory)] [string] $Rollback,
    [Parameter(ParameterSetName = 'Verify', Mandatory)]
    [Parameter(ParameterSetName = 'Rollback', Mandatory)]
    [ValidatePattern('^[a-fA-F0-9]{64}$')] [string] $ManifestHash
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Requires Windows x64 PowerShell.' }
$mode = $PSCmdlet.ParameterSetName
$gameName = 'Supermarket Simulator'
$processName = 'Supermarket Simulator'
$loaderUrl = 'https://builds.bepinex.dev/projects/bepinex_be/794/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.794%2B54792c7.zip'
$loaderHash = '0DB23E255F957D8C8E1EB5FA4C3A02487B14B9440EB2864ABF30E9EC76CA1F60'
$gameHashes = @{
    'GameAssembly.dll' = '10C762A3A9565D84698629CB00B172D285DF85A3FC1418285F50725525A7CB52'
    'Supermarket Simulator_Data/il2cpp_data/Metadata/global-metadata.dat' = 'D021CCC7B5F0DE451C8C833DAA6448AA8B0877D2051ABACD8F2E87503161AEF6'
}
$plugins = 'AllInOne.Mod.dll', 'AllInOne.Core.dll'
$bootstrap = 'winhttp.dll'

function Assert-GameStopped {
    if ([Diagnostics.Process]::GetProcessesByName($processName).Count) {
        throw 'Game is running. Close it before changing files.'
    }
}

function Get-LocalPath([string] $Path) {
    if ($Path -notmatch '^[a-z]:[\\/]' -or $Path.Substring(2) -match '[:~]|[. ](?:[\\/]|$)') {
        throw "Use an absolute local path without aliases: $Path"
    }
    $full = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Path))
    for ($item = $full; $item; $item = [IO.Path]::GetDirectoryName($item)) {
        if ([IO.Path]::Exists($item) -and
            ([IO.File]::GetAttributes($item) -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Refusing link or junction: $item"
        }
    }
    return $full
}

function Get-BackupPath([string] $Path) {
    $full = Get-LocalPath $Path
    if ($full -eq $game -or $full.StartsWith("$game\", [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Backup must be outside the game.'
    }
    return $full
}

function Get-Digest([string] $Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Assert-Hash([string] $Path, [string] $Expected) {
    if ((Get-Digest $Path) -ne $Expected) { throw "SHA-256 mismatch: $Path" }
}

function Get-Originals {
    $acf = Join-Path $game '../../appmanifest_2670630.acf'
    $steam = Get-Content -Raw -LiteralPath $acf
    foreach ($field in '"appid"\s+"2670630"', '"buildid"\s+"27571183"', '"installdir"\s+"Supermarket Simulator"') {
        if ($steam -notmatch "(?im)^\s*$field\s*$") { throw 'Expected Steam build 27571183.' }
    }
    $originals = [ordered]@{}
    foreach ($relative in @("$gameName.exe", 'UnityPlayer.dll') + $gameHashes.Keys) {
        $path = Get-LocalPath (Join-Path $game $relative)
        $hash = Get-Digest $path
        if ($gameHashes.ContainsKey($relative) -and $hash -ne $gameHashes[$relative]) {
            throw "Unexpected game binary: $relative"
        }
        $originals[$relative] = $hash
    }
    return $originals
}

function Assert-CleanGame {
    foreach ($name in 'BepInEx', 'dotnet', 'MelonLoader', 'Mods', 'Plugins', 'version.dll', 'dobby.dll',
             'winhttp.dll', '.doorstop_version', 'doorstop_config.ini', 'changelog.txt') {
        if (Test-Path -LiteralPath (Join-Path $game $name)) { throw "Existing file or mod: $name" }
    }
}

function Read-Loader([string] $Archive, [string] $Destination) {
    $stream = [IO.File]::OpenRead($Archive)
    $zip = $null
    try {
        if ((Get-FileHash -InputStream $stream -Algorithm SHA256).Hash -ne $loaderHash) {
            throw "SHA-256 mismatch: $Archive"
        }
        $stream.Position = 0
        $zip = [IO.Compression.ZipArchive]::new($stream)
        $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($entry in $zip.Entries) {
            $name = $entry.FullName
            if ($name -notmatch '^(?:(?:BepInEx|dotnet)/[a-z0-9._/-]*|winhttp\.dll|doorstop_config\.ini|changelog\.txt|\.doorstop_version)$' -or
                $name -match '//|\.(?:/|$)|(?:^|/)(?:con|aux|nul|prn|com\d|lpt\d)(?:\.|/|$)' -or
                ($entry.ExternalAttributes -band 0xf0000000L) -eq 0xa0000000L -or
                !$seen.Add($name.TrimEnd('/'))) {
                throw "Unsafe loader entry: $name"
            }
        }
        if ($Destination) {
            [IO.Compression.ZipFileExtensions]::ExtractToDirectory($zip, $Destination)
        }
        else {
            # Never accept rollback targets solely from an external JSON document.
            $directories = @($zip.Entries | Where-Object { !$_.Name } | ForEach-Object { $_.FullName.TrimEnd('/') })
            $directories += 'BepInEx/plugins/AllInOne'
            $files = @($zip.Entries | Where-Object Name | ForEach-Object FullName)
            $files += @($plugins | ForEach-Object { "BepInEx/plugins/AllInOne/$_" })
            if ((Compare-Object $directories $plan.AddedDirectories -CaseSensitive) -or
                (Compare-Object $files @($plan.AddedFiles.Keys) -CaseSensitive)) {
                throw 'Manifest paths differ from loader and plugin paths.'
            }
        }
    }
    finally {
        if ($zip) { $zip.Dispose() }
        $stream.Dispose()
    }
}

function Get-PluginSources {
    $root = Get-BackupPath ([IO.Path]::GetDirectoryName($PSScriptRoot))
    $folder = 'BepInEx/plugins/AllInOne'
    $packaged = (Test-Path -LiteralPath "$root/BepInEx") -or (Test-Path -LiteralPath "$root/SHA256SUMS.txt")
    $entries = @{}
    if ($packaged) {
        foreach ($line in [IO.File]::ReadAllLines((Get-LocalPath "$root/SHA256SUMS.txt"))) {
            if ($line -notmatch '^([0-9a-f]{64})  ([^\\]+)$' -or $entries.ContainsKey($Matches[2])) {
                throw 'Invalid or duplicate SHA256SUMS entry.'
            }
            $entries[$Matches[2]] = $Matches[1]
        }
    }
    else { $folder = 'src/AllInOne.Mod/bin/Release/net6.0' }

    $sources = @{}
    $version = $null
    foreach ($dll in $plugins) {
        $path = Get-LocalPath "$root/$folder/$dll"
        $hash = Get-Digest $path
        if ($packaged -and $entries["$folder/$dll"] -ne $hash) { throw "Package SHA-256 mismatch: $dll" }
        if ([Reflection.AssemblyName]::GetAssemblyName($path).Name -cne [IO.Path]::GetFileNameWithoutExtension($dll)) {
            throw "Unexpected assembly: $dll"
        }
        $actual = [Diagnostics.FileVersionInfo]::GetVersionInfo($path).ProductVersion
        if (!$actual -or ($version -and $version -cne $actual)) { throw 'Inconsistent plugin versions.' }
        $version = $actual
        $sources[$dll] = @{ Path = $path; Hash = $hash }
    }
    return $sources
}

function New-Snapshot {
    Assert-CleanGame
    $originals = Get-Originals
    $sources = Get-PluginSources
    $null = [IO.Directory]::CreateDirectory($backup)
    $archive = Join-Path $backup 'loader.zip'
    if ($LoaderZip) { [IO.File]::Copy((Get-LocalPath $LoaderZip), $archive) }
    else { Invoke-WebRequest -Uri $loaderUrl -OutFile $archive }
    Read-Loader $archive $payload
    $target = Join-Path $payload 'BepInEx/plugins/AllInOne'
    $null = [IO.Directory]::CreateDirectory($target)
    foreach ($dll in $plugins) {
        $staged = Join-Path $target $dll
        [IO.File]::Copy($sources[$dll].Path, $staged)
        [IO.File]::SetAttributes($staged, [IO.FileAttributes]::Normal)
        Assert-Hash $staged $sources[$dll].Hash
    }
    foreach ($relative in $originals.Keys) {
        $copy = Join-Path $backup "original/$relative"
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($copy))
        [IO.File]::Copy((Join-Path $game $relative), $copy)
        Assert-Hash $copy $originals[$relative]
    }
    $files = [ordered]@{}
    $dirs = foreach ($item in Get-ChildItem -LiteralPath $payload -Recurse -Force) {
        $relative = [IO.Path]::GetRelativePath($payload, $item.FullName).Replace('\', '/')
        if ($item.PSIsContainer) { $relative }
        elseif ($relative -ne $bootstrap) { $files[$relative] = Get-Digest $item.FullName }
    }
    # Finish with the proxy DLL so that an interrupted install stays inactive.
    $files[$bootstrap] = Get-Digest (Join-Path $payload $bootstrap)
    $snapshot = [ordered]@{
        Game = $game
        Build = '27571183'
        Loader = $loaderHash
        Original = $originals
        AddedDirectories = @($dirs | Sort-Object)
        AddedFiles = $files
    }
    $snapshot | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $manifest -Encoding utf8NoBOM
    return Get-Digest $manifest
}

function Assert-Snapshot {
    Read-Loader (Join-Path $backup 'loader.zip')
    $now = Get-Originals
    foreach ($relative in $now.Keys) {
        if ($now[$relative] -ne $plan.Original[$relative]) { throw "Game changed: $relative" }
        Assert-Hash (Join-Path $backup "original/$relative") $now[$relative]
    }
    foreach ($relative in $plan.AddedFiles.Keys) {
        Assert-Hash (Join-Path $payload $relative) $plan.AddedFiles[$relative]
    }
}

function Assert-Installed([switch] $AllowMissing) {
    foreach ($relative in $plan.AddedDirectories + @($plan.AddedFiles.Keys)) {
        $path = Get-LocalPath (Join-Path $game $relative)
        if ($AllowMissing -and !(Test-Path -LiteralPath $path)) { continue }
        if ($plan.AddedFiles.Contains($relative)) { Assert-Hash $path $plan.AddedFiles[$relative] }
        elseif (![IO.Directory]::Exists($path)) { throw "Expected directory: $relative" }
    }
}

function Undo-Changes([string[]] $Files, [string[]] $Directories) {
    Assert-GameStopped
    # Validate the complete set before removing even the first file.
    Assert-Installed -AllowMissing
    foreach ($relative in $Files | Sort-Object { $_ -ne $bootstrap }) {
        $path = Get-LocalPath (Join-Path $game $relative)
        if ([IO.File]::Exists($path)) {
            Assert-GameStopped
            Assert-Hash $path $plan.AddedFiles[$relative]
            [IO.File]::Delete($path)
        }
    }
    foreach ($relative in $Directories | Sort-Object Length -Descending) {
        $path = Get-LocalPath (Join-Path $game $relative)
        if ([IO.Directory]::Exists($path) -and ![IO.Directory]::GetFileSystemEntries($path).Length) {
            Assert-GameStopped
            [IO.Directory]::Delete($path, $false)
        }
    }
}

Assert-GameStopped
$game = Get-LocalPath $GamePath
if ([IO.Path]::GetFileName($game) -ne $gameName) { throw "Expected folder: $gameName" }
$backup = switch ($mode) {
    Install { Join-Path (Get-BackupPath $BackupRoot) ([guid]::NewGuid().ToString('N')) }
    Verify { Get-BackupPath $Verify }
    Rollback { Get-BackupPath $Rollback }
}
$manifest = Join-Path $backup 'manifest.json'
$payload = Join-Path $backup 'payload'
if ($mode -eq 'Install') {
    $ManifestHash = New-Snapshot
    if ($WaitForReceipt) {
        # The EXE persists the original digest before allowing any change to the game.
        [Console]::WriteLine("install|$([IO.Path]::GetFileName($backup))|$ManifestHash")
        if ([Console]::OpenStandardInput().ReadByte() -ne 1) { throw 'Setup receipt not confirmed.' }
    }
    else {
        Write-Warning 'Back up the shop save and its AllInOne folder separately before playing. RC10 writes AIOS v2, or AIOS v3 for an expanded delivery area. Versions before RC8 cannot read v3. All players need RC10 (protocol 3).'
        Write-Host "Backup: $backup"
        Write-Host "Manifest SHA-256: $ManifestHash"
    }
}
Assert-Hash $manifest $ManifestHash
$plan = Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json -AsHashtable
if ($plan.Game -ne $game -or $plan.Loader -ne $loaderHash -or $plan.Build -ne '27571183') {
    throw 'Backup does not match target.'
}
Assert-Snapshot
switch ($mode) {
    Verify { Assert-Installed }
    Rollback {
        Write-Warning 'Rollback removes the mod and loader. Keep a separate backup of the shop save and its AllInOne folder. Older versions need a matching pre-RC10 copy.'
        Undo-Changes @($plan.AddedFiles.Keys) $plan.AddedDirectories
    }
    Install {
        Assert-GameStopped
        Assert-CleanGame
        $copied = [Collections.Generic.List[string]]::new()
        $created = [Collections.Generic.List[string]]::new()
        try {
            foreach ($dir in $plan.AddedDirectories) {
                Assert-GameStopped
                $path = Get-LocalPath (Join-Path $game $dir)
                if (Test-Path -LiteralPath $path) { throw "Path already exists: $dir" }
                $null = [IO.Directory]::CreateDirectory($path)
                $created.Add($dir)
            }
            foreach ($relative in $plan.AddedFiles.Keys) {
                Assert-GameStopped
                $path = Get-LocalPath (Join-Path $game $relative)
                [IO.File]::Copy((Join-Path $payload $relative), $path, $false)
                $copied.Add($relative)
            }
            Assert-Installed
            Assert-GameStopped
        }
        catch {
            Write-Warning "Install interrupted. Attempting rollback. Keep backup: $backup"
            Undo-Changes $copied.ToArray() $created.ToArray()
            throw
        }
    }
}
[pscustomobject]@{ Action = $mode; Backup = $backup; ManifestHash = $ManifestHash; Files = $plan.AddedFiles.Count }
