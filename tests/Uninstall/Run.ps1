#Requires -Version 7.3
param(
    [string] $LoaderZip = "$PSScriptRoot/../../artifacts/setup-cache/loader.zip",
    [string] $LegacyDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Requires Windows x64.' }
$repo = [IO.Path]::GetFullPath("$PSScriptRoot/../..")

function Assert-InputHash([string] $Path, [string] $Expected) {
    if ((Get-FileHash -LiteralPath $Path).Hash -cne $Expected) { throw "Unexpected input $Path" }
}

$loader = (Resolve-Path -LiteralPath $LoaderZip).Path
Assert-InputHash $loader '0DB23E255F957D8C8E1EB5FA4C3A02487B14B9440EB2864ABF30E9EC76CA1F60'
$hashes = @{
    1  = '56D95579702E13576C846AEF4EE2309F28B93929D93B256E637A6EFD1896543A'
    2  = 'FBE0261EA0492768B7A981B11E5F22CA402FD613946BAA4574789F36EB5ABB11'
    3  = 'B1A3147B6831D9AB2CAD5E76F05F4E780102F37E62745BAEA31C4791827F47F0'
    4  = 'F0C37847D13930C38C073016F7E5E6CA0B414F454B9F047A5599CF242B62B8F9'
    5  = 'D4AF7057EC7C5F1B95241663F88F01A38531E477B7046676939C9FC06A9E4514'
    6  = 'D7213F11633F447F35C03E36F22537DE1C81FCEB37DAC57EFE30686F799A17A3'
    7  = '3F1DAF366D413407CC0273EB2783C1E62C7A9CF0BE9B2DAEAB7D15D5AD34879C'
    8  = '2D9B0FBA7815F562589B7413741D8993CE0AAAFC1DD363C4C7AF7B6E6ECE120F'
    9  = 'E50687559E03782B5EFCD36EB2FF19E2B0DDED07889971F5B070F656B02EC88B'
    10 = '11DCD951BBD741DFDE81A38599341E6E4482CCDC408241DFA3D2D8B00EADB894'
}

# Isolate each run, including its compiler output and the two junction targets.
$output = Join-Path $repo 'artifacts/untests'
for ($dir = [IO.DirectoryInfo]$output; $dir; $dir = $dir.Parent) {
    if ($dir.Exists -and ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Refusing redirected output $dir"
    }
}
$root = Join-Path $output ([IO.Path]::GetRandomFileName())
$null = New-Item -ItemType Directory -Path $root
Write-Host "Test artifacts $root"

$versions = foreach ($rc in 1..10) {
    $package = "$repo/artifacts/AllInOne-1.0.0-rc.$rc.zip"
    if ($rc -notin 1,10 -and !(Test-Path -LiteralPath $package)) {
        Write-Host "SKIP RC$rc package unavailable"
        continue
    }
    Assert-InputHash $package $hashes[$rc]
    $null = [IO.Directory]::CreateDirectory("$root/RC$rc")
    $archive = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        foreach ($dll in 'AllInOne.Mod.dll', 'AllInOne.Core.dll') {
            $entry = $archive.GetEntry("BepInEx/plugins/AllInOne/$dll")
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, "$root/RC$rc/$dll")
        }
    }
    finally { $archive.Dispose() }
    "RC$rc"
}
if ($LegacyDirectory) {
    Assert-InputHash "$LegacyDirectory/AllInOne.Mod.dll" '3C205E454D815DA556FCA4977CD9B70996751AA82A16E1012B1AC6BDEB110945'
    Assert-InputHash "$LegacyDirectory/AllInOne.Core.dll" '3E92328BC25242511716E6B718F1D0D33B677F816B845E9F598BEB0B6B76067B'
    $null = [IO.Directory]::CreateDirectory("$root/0.1.0")
    foreach ($dll in 'AllInOne.Mod.dll', 'AllInOne.Core.dll') {
        Copy-Item -LiteralPath "$LegacyDirectory/$dll" -Destination "$root/0.1.0"
    }
    $versions += '0.1.0'
}
else { Write-Host 'SKIP 0.1.0 (supply -LegacyDirectory to test it)' }

# Compile the real removal and discovery code. Only this test assembly uses a fake process probe.
$sources = Get-ChildItem -LiteralPath "$repo/uninstall" -Filter 'Removal*.cs' -File |
    Where-Object Name -ne 'Removal.GameProcess.cs' | Select-Object -ExpandProperty FullName
$csc = "$env:windir/Microsoft.NET/Framework64/v4.0.30319/csc.exe"
& $csc /nologo /platform:x64 /codepage:65001 /target:exe "/out:$root\Checks.exe" /r:System.IO.Compression.FileSystem.dll @sources "$repo\uninstall\Catalog.cs" "$repo\uninstall\SteamLocator.cs" "$PSScriptRoot\Checks.cs"
if ($LASTEXITCODE) { throw "C# compilation failed ($LASTEXITCODE)" }

$game = 'steamapps/common/Supermarket Simulator'
$target = "$root/Игры & (1)"
$linkedGame = "$root/linked/$game"
$null = [IO.Directory]::CreateDirectory("$target/$game/BepInEx")
$null = [IO.Directory]::CreateDirectory($linkedGame)
$links = @("$root/alias", "$linkedGame/BepInEx")
try {
    $null = New-Item -ItemType Junction -Path $links[0] -Target $target
    $null = New-Item -ItemType Junction -Path $links[1] -Target "$target/$game/BepInEx"
    & "$root/Checks.exe" $loader @versions
    if ($LASTEXITCODE) { throw "Uninstall checks failed ($LASTEXITCODE)" }
}
finally {
    # Remove only our junctions, never recurse into their targets.
    foreach ($link in $links) {
        if ((Test-Path -LiteralPath $link) -and (Get-Item -LiteralPath $link -Force).LinkType -eq 'Junction') {
            [IO.Directory]::Delete($link)
        }
    }
}
