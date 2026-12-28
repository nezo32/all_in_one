#Requires -Version 7.3
[CmdletBinding(DefaultParameterSetName = 'Update')]
param(
    [Parameter(Mandatory)] [string] $GamePath,
    [Parameter(ParameterSetName = 'Update')] [string] $PackagePath = [IO.Path]::GetDirectoryName($PSScriptRoot),
    [Parameter(ParameterSetName = 'Update')] [string] $BackupRoot = "$env:LOCALAPPDATA\AllInOne\Updates",
    [Parameter(ParameterSetName = 'Update')] [switch] $WaitForReceipt,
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
$processName = 'Supermarket Simulator'
$relative = 'BepInEx/plugins/AllInOne'
$plugins = 'AllInOne.Mod.dll', 'AllInOne.Core.dll'
# Steam 27571183 and the loader from the pinned be.794 archive in install.ps1.
$pinned = @{
    'GameAssembly.dll' = '10C762A3A9565D84698629CB00B172D285DF85A3FC1418285F50725525A7CB52'
    'Supermarket Simulator_Data/il2cpp_data/Metadata/global-metadata.dat' = 'D021CCC7B5F0DE451C8C833DAA6448AA8B0877D2051ABACD8F2E87503161AEF6'
    'winhttp.dll' = '0F39399EBA05DEA9419781187AE2A6B0555AFCDF1859F1319B6213BE7729013B'
    'dotnet/coreclr.dll' = '04377968C540F704AAE92ECB0EC9BBFD5FDDFE226DFCA30AA3EEB52006A44FD8'
    'BepInEx/core/BepInEx.Core.dll' = '8C3FF9591881426EB4A271CDD1969EEC5B7E3F29F164EE070FBDDAED18A465AF'
    'BepInEx/core/BepInEx.Unity.IL2CPP.dll' = 'E46B8D51D34F09317897AD0797302055E193C5FDAD7DD2CAC8710C41C28A76B7'
}
# Exact Mod -> Core pairs accepted by the EXE, in order RC9 through RC1 and 0.1.0.
$supportedPairs = @{
    '63091D342780B51597CD34CFB9B143D7C220CDD74CD361D4FEE61B81B74AB357' = '7383AFA0277A4CE3ACA0F6D83F96638A9BDE28C2F7A1303CECBADF5E18AB29F8'
    '0F97AFE07D6C63DC10CABB7D10DC23C4580D21BC9B3F3E1C67669C4D9C001FA7' = 'D6E7C9966A90ACFA5B4DCA5AB1684EEFFA9452427A22B8F1D3890FB6382994A2'
    '026B36BEB4D50FC709B99F3FADD5CC0E5D0C220C4FE953E5829E422600AC7A73' = '1074415BE82FD417C73C44DD7AAAD8FA299F57A9C9E6729A819C58C7C059AD87'
    'EA0D86BCDCB80F9256B723F990246C3B09A36542F739E29FE95B0702E665170C' = '1685F4795D6DAFD2B7DAE40DC4826C0FF9BCD67DD56FD74712322B9F4E84EF71'
    '2DB19DF80C055FEBB1DC60829B3ECF84EC411C47A8A6DBCACCF29C092E75D734' = '67714EFC74F87E8070DBAF1CA2C618EFCD217FCC5C6D4B0890644D84C5675C22'
    'CA3C669AF2DAE4EFC771D484C932A887B1724275D384C3ADB04394C5D4872E99' = 'A47BFF87B3879E8461E08F56D1FBCD42FD42074A66B592B11DC577A17045E0CC'
    '7DDA880A8F4246F1683A679DEB25EE089873D836C7DBCA099558AC442F3F0A92' = '84B10C0B6185441249ECBE61F9CA02DDCF7880240D2618388D550E0369E9FB2B'
    '90B3311AB93BC3498C822200A613B57DD2A165942ACE2C0F5F65F3BAEA6B1E9D' = 'FBC5CA14BAD7365416C12CBA9B4D5EDD07D31A2FD27247748B0DB2CDC75A0ACF'
    '177BB73D8BFCF7DF22010AF805072C6949E9A8236EF587376D0C6386756DFB10' = '01748BD36B98C4877B8AE3FE916B5158FE34E67E51A9AF89649C6BC7916209F6'
    '3C205E454D815DA556FCA4977CD9B70996751AA82A16E1012B1AC6BDEB110945' = '3E92328BC25242511716E6B718F1D0D33B677F816B845E9F598BEB0B6B76067B'
}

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

function Get-ExternalPath([string] $Path) {
    $full = Get-LocalPath $Path
    if ($full -eq $game -or $full.StartsWith("$game\", [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Use a directory outside the game.'
    }
    return $full
}

function Get-Digest([string] $Path) {
    return (Get-FileHash -LiteralPath (Get-LocalPath $Path) -Algorithm SHA256).Hash
}

function Assert-Hash([string] $Path, [string] $Expected) {
    if ((Get-Digest $Path) -ne $Expected) { throw "SHA-256 mismatch: $Path" }
}

function Get-GameIdentity {
    $acf = [IO.Path]::GetFullPath("$game/../../appmanifest_2670630.acf")
    $steam = [IO.File]::ReadAllText((Get-LocalPath $acf))
    foreach ($field in '"appid"\s+"2670630"', '"buildid"\s+"27571183"', '"installdir"\s+"Supermarket Simulator"') {
        if ($steam -notmatch "(?im)^\s*$field\s*$") { throw 'Expected Steam build 27571183.' }
    }
    foreach ($file in $pinned.Keys) { Assert-Hash "$game/$file" $pinned[$file] }
    return @{
        Exe = (Get-FileHash -InputStream $gameLock -Algorithm SHA256).Hash
        Unity = Get-Digest "$game/UnityPlayer.dll"
    }
}

# Match Installer.CheckDoorstop. Do not infer an enabled loader from defaults,
# commented examples, unrelated sections or ambiguous duplicate settings.
function Assert-LoaderEnabled([IO.StreamReader] $Reader) {
    $invalid = 'Check enabled=true under [General] in doorstop_config.ini (BepInEx be.794).'
    if ($Reader.BaseStream.Length -gt 4MB) { throw $invalid }
    $general = $seen = $false
    $enabled = $null
    while ($null -ne ($raw = $Reader.ReadLine())) {
        $line = $raw.Trim()
        if ($line.StartsWith('[')) {
            $general = [string]::Equals($line, '[General]', 'OrdinalIgnoreCase')
            if ($general -and $seen) { throw $invalid }
            if ($general) { $seen = $true }
            continue
        }
        $split = $line.IndexOf('=')
        if (!$general -or $split -lt 0 -or
            ![string]::Equals($line.Substring(0, $split).Trim(), 'enabled', 'OrdinalIgnoreCase')) { continue }
        if ($null -ne $enabled) { throw $invalid }
        $enabled = $line.Substring($split + 1).Trim()
    }
    if (![string]::Equals($enabled, 'true', 'OrdinalIgnoreCase')) { throw $invalid }
}

function Get-Pair([string] $Folder, [switch] $Installed) {
    $hashes = @{}
    $versions = @{}
    foreach ($dll in $plugins) {
        $path = Get-LocalPath "$Folder/$dll"
        $name = [Reflection.AssemblyName]::GetAssemblyName($path).Name
        if ("$name.dll" -cne $dll) { throw "Unexpected assembly: $dll" }
        $versions[$dll] = [Diagnostics.FileVersionInfo]::GetVersionInfo($path).ProductVersion
        $hashes[$dll] = Get-Digest $path
    }
    $mod = $versions['AllInOne.Mod.dll']
    $core = $versions['AllInOne.Core.dll']
    # The original Core project used the SDK's default version.
    $legacy = $Installed -and $mod -match '^0\.1\.0(\+.*)?$' -and $core -match '^1\.0\.0(\+.*)?$'
    if (!$mod -or ($mod -cne $core -and !$legacy)) { throw 'Inconsistent plugin versions.' }
    return $hashes
}

function Get-PackagePair {
    $sums = Get-LocalPath "$package/SHA256SUMS.txt"
    $entries = @{}
    foreach ($line in [IO.File]::ReadAllLines($sums)) {
        if (!$line) { continue }
        if ($line -notmatch '^([0-9a-f]{64})  ([^\\]+)$' -or $entries.ContainsKey($Matches[2])) {
            throw 'Invalid or duplicate SHA256SUMS entry.'
        }
        # Never build source or destination paths from manifest entries.
        $entries[$Matches[2]] = $Matches[1]
    }
    $pair = Get-Pair "$package/$relative"
    foreach ($dll in $plugins) {
        if ($entries["$relative/$dll"] -ne $pair[$dll]) { throw "Package SHA-256 mismatch: $dll" }
    }
    return $pair
}

function New-Snapshot {
    $after = Get-PackagePair
    $before = Get-Pair $target -Installed
    if ($supportedPairs[$before['AllInOne.Mod.dll']] -ne $before['AllInOne.Core.dll']) {
        throw 'Unsupported installed plugin pair.'
    }
    $null = [IO.Directory]::CreateDirectory($backup)
    foreach ($dll in $plugins) {
        [IO.File]::Copy("$target/$dll", "$backup/$dll")
        Assert-Hash "$backup/$dll" $before[$dll]
    }
    $snapshot = @{
        Game = $game
        Build = '27571183'
        Exe = $identity.Exe
        Unity = $identity.Unity
        Before = $before
        After = $after
    }
    [IO.File]::WriteAllText($manifest, ($snapshot | ConvertTo-Json))
    return Get-Digest $manifest
}

function Read-Snapshot {
    $bytes = [IO.File]::ReadAllBytes((Get-LocalPath $manifest))
    if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -ne $ManifestHash) {
        throw 'Manifest SHA-256 mismatch.'
    }
    $plan = [Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json -AsHashtable
    if ($plan.Game -ne $game -or $plan.Build -ne '27571183' -or
        $plan.Exe -ne $identity.Exe -or $plan.Unity -ne $identity.Unity) {
        throw 'Backup does not match target.'
    }
    foreach ($dll in $plugins) {
        if ($plan.Before[$dll] -notmatch '^[0-9a-f]{64}$' -or $plan.After[$dll] -notmatch '^[0-9a-f]{64}$') {
            throw "Invalid snapshot hash: $dll"
        }
        Assert-Hash "$backup/$dll" $plan.Before[$dll]
    }
    return $plan
}

function Set-Plugin([string] $Name, [string] $Source, [string] $Expected, [string] $Current) {
    $destination = Get-LocalPath "$target/$Name"
    $stage = Join-Path $target "$([guid]::NewGuid().ToString('N')).tmp"
    try {
        [IO.File]::Copy((Get-LocalPath $Source), $stage)
        # File.Copy preserves ReadOnly from extracted packages, which would block rollback.
        [IO.File]::SetAttributes($stage, [IO.FileAttributes]::Normal)
        Assert-Hash $stage $Expected
        Assert-Hash $destination $Current
        Assert-GameStopped
        # Same-directory rename, never truncate an installed assembly in place.
        [IO.File]::Move($stage, $destination, $true)
        Assert-Hash $destination $Expected
    }
    finally {
        if ([IO.File]::Exists($stage)) { [IO.File]::Delete($stage) }
    }
}

function Restore-Snapshot {
    # Accept both sides of an interrupted change. Refuse any third state before writing.
    $restore = foreach ($dll in $plugins) {
        Assert-Hash "$backup/$dll" $plan.Before[$dll]
        $actual = Get-Digest "$target/$dll"
        if ($actual -eq $plan.Before[$dll]) { continue }
        if ($actual -ne $plan.After[$dll]) { throw "Unexpected installed file: $dll" }
        $dll
    }
    foreach ($dll in $restore) {
        Set-Plugin $dll "$backup/$dll" $plan.Before[$dll] $plan.After[$dll]
    }
    foreach ($dll in $plugins) { Assert-Hash "$target/$dll" $plan.Before[$dll] }
}

Assert-GameStopped
$game = Get-LocalPath $GamePath
if ([IO.Path]::GetFileName($game) -ne 'Supermarket Simulator') { throw 'Expected Supermarket Simulator folder.' }
$target = Get-LocalPath "$game/$relative"
$backup = switch ($mode) {
    Update {
        $package = Get-ExternalPath $PackagePath
        Join-Path (Get-ExternalPath $BackupRoot) ([guid]::NewGuid().ToString('N'))
    }
    Verify { Get-ExternalPath $Verify }
    Rollback { Get-ExternalPath $Rollback }
}
$manifest = Join-Path $backup 'manifest.json'
# Serialize operations on this install and block a normal launch during replacement.
$exe = Get-LocalPath "$game/Supermarket Simulator.exe"
$loaderConfig = $null
$gameLock = [IO.File]::Open($exe, 'Open', 'Read', 'None')
try {
    Assert-GameStopped
    $identity = Get-GameIdentity
    if ($mode -ne 'Rollback') {
        # Hold read-only access through both writes. A later user edit must not
        # prevent recovery of a known pair from its snapshot.
        $loaderConfig = [IO.File]::OpenText((Get-LocalPath "$game/doorstop_config.ini"))
        Assert-LoaderEnabled $loaderConfig
    }
    if ($mode -eq 'Update') {
        $ManifestHash = New-Snapshot
        if ($WaitForReceipt) {
            # Keep the game lock while the EXE persists the original digest.
            [Console]::WriteLine("update|$([IO.Path]::GetFileName($backup))|$ManifestHash")
            if ([Console]::OpenStandardInput().ReadByte() -ne 1) { throw 'Setup receipt not confirmed.' }
        }
        else {
            Write-Warning 'Back up the shop save and its AllInOne folder separately before playing. RC10 writes AIOS v2, or AIOS v3 for an expanded delivery area. Versions before RC8 cannot read v3. All players need RC10 (protocol 3).'
            Write-Host "Backup: $backup"
            Write-Host "Manifest SHA-256: $ManifestHash"
        }
    }
    $plan = Read-Snapshot
    if ($mode -eq 'Rollback') {
        Write-Warning 'Rollback restores only the plugin DLLs. Keep a separate backup of the shop save and its AllInOne folder. Older versions need a matching pre-RC10 copy.'
        Restore-Snapshot
    }
    else {
        if ($mode -eq 'Update') {
            foreach ($dll in $plugins) { Assert-Hash "$target/$dll" $plan.Before[$dll] }
        }
        try {
            foreach ($dll in $plugins) {
                if ($mode -eq 'Update' -and $plan.After[$dll] -ne $plan.Before[$dll]) {
                    Set-Plugin $dll "$package/$relative/$dll" $plan.After[$dll] $plan.Before[$dll]
                }
                Assert-Hash "$target/$dll" $plan.After[$dll]
            }
        }
        catch {
            if ($mode -eq 'Update') {
                Write-Warning "Update interrupted. Attempting rollback. Keep backup: $backup"
                Restore-Snapshot
            }
            throw
        }
    }
}
finally {
    if ($loaderConfig) { $loaderConfig.Dispose() }
    $gameLock.Dispose()
}
[pscustomobject]@{ Action = $mode; Backup = $backup; ManifestHash = $ManifestHash; Files = $plugins.Count }
