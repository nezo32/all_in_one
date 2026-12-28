#Requires -Version 7.3
param([string] $LegacyDirectory)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Requires Windows x64.' }
$repo = [IO.Path]::GetFullPath("$PSScriptRoot/../..")
$exe = 'AllInOne-Setup-1.0.0-rc.10.exe'
$candidate = "$repo/artifacts/$exe"
$actual = (Get-FileHash -LiteralPath $candidate).Hash
if ((Get-Content -LiteralPath "$candidate.sha256" -Raw).Trim() -cne "$actual  $exe") {
    throw 'Incorrect setup checksum'
}
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo($candidate)
if ($version.ProductVersion -cne '1.0.0-rc.10' -or $version.FileVersion -cne '1.0.0.10') {
    throw 'Incorrect setup version'
}
Write-Host "Testing $exe $actual"
$rc1 = "$repo/artifacts/AllInOne-1.0.0-rc.1.zip"
if ((Get-FileHash -LiteralPath $rc1).Hash -ne '56D95579702E13576C846AEF4EE2309F28B93929D93B256E637A6EFD1896543A') {
    throw 'Unexpected RC1 archive'
}
$rc2 = "$repo/artifacts/AllInOne-1.0.0-rc.2.zip"
if ((Get-FileHash -LiteralPath $rc2).Hash -ne 'FBE0261EA0492768B7A981B11E5F22CA402FD613946BAA4574789F36EB5ABB11') {
    throw 'Unexpected RC2 archive'
}
$rc3 = "$repo/artifacts/AllInOne-1.0.0-rc.3.zip"
if ((Get-FileHash -LiteralPath $rc3).Hash -ne 'B1A3147B6831D9AB2CAD5E76F05F4E780102F37E62745BAEA31C4791827F47F0') {
    throw 'Unexpected RC3 archive'
}
$rc4 = "$repo/artifacts/AllInOne-1.0.0-rc.4.zip"
if ((Get-FileHash -LiteralPath $rc4).Hash -ne 'F0C37847D13930C38C073016F7E5E6CA0B414F454B9F047A5599CF242B62B8F9') {
    throw 'Unexpected RC4 archive'
}
$rc5 = "$repo/artifacts/AllInOne-1.0.0-rc.5.zip"
if ((Get-FileHash -LiteralPath $rc5).Hash -ne 'D4AF7057EC7C5F1B95241663F88F01A38531E477B7046676939C9FC06A9E4514') {
    throw 'Unexpected RC5 archive'
}
$rc6 = "$repo/artifacts/AllInOne-1.0.0-rc.6.zip"
if ((Get-FileHash -LiteralPath $rc6).Hash -ne 'D7213F11633F447F35C03E36F22537DE1C81FCEB37DAC57EFE30686F799A17A3') {
    throw 'Unexpected RC6 archive'
}
$rc7 = "$repo/artifacts/AllInOne-1.0.0-rc.7.zip"
if ((Get-FileHash -LiteralPath $rc7).Hash -ne '3F1DAF366D413407CC0273EB2783C1E62C7A9CF0BE9B2DAEAB7D15D5AD34879C') {
    throw 'Unexpected RC7 archive'
}
$rc8 = "$repo/artifacts/AllInOne-1.0.0-rc.8.zip"
if ((Get-FileHash -LiteralPath $rc8).Hash -ne '2D9B0FBA7815F562589B7413741D8993CE0AAAFC1DD363C4C7AF7B6E6ECE120F') {
    throw 'Unexpected RC8 archive'
}
$rc9 = "$repo/artifacts/AllInOne-1.0.0-rc.9.zip"
if ((Get-FileHash -LiteralPath $rc9).Hash -ne 'E50687559E03782B5EFCD36EB2FF19E2B0DDED07889971F5B070F656B02EC88B') {
    throw 'Unexpected RC9 archive'
}
$bin = [IO.Path]::GetFullPath("$PSScriptRoot/bin")
$root = Join-Path $bin ([IO.Path]::GetRandomFileName())
$null = New-Item -Type Directory -Path $root
try {
    foreach ($dir in 'scripts', 'setup', 'artifacts', 'cache') {
        $null = [IO.Directory]::CreateDirectory("$root/$dir")
    }
    # The synthetic setup is built offline from the actual EXE's resources, never in artifacts/.
    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($candidate))
    $resources = @{
        'package.zip' = 'package.zip'
        'loader.zip' = 'loader.zip'
        'pwsh.zip' = 'PowerShell-7.6.4-win-x64.zip'
        'BepInEx-LICENSE.txt' = 'BepInEx-LICENSE.txt'
    }
    foreach ($key in $resources.Keys) {
        $inputStream = $assembly.GetManifestResourceStream($key)
        $outputStream = [IO.File]::Create("$root/cache/" + $resources[$key])
        try { $inputStream.CopyTo($outputStream) }
        finally { $inputStream.Dispose(); $outputStream.Dispose() }
    }
    $pin = '11DCD951BBD741DFDE81A38599341E6E4482CCDC408241DFA3D2D8B00EADB894'
    if ((Get-FileHash -LiteralPath "$root/cache/package.zip").Hash -ne $pin) { throw 'Unexpected RC10' }
    [IO.Compression.ZipFile]::ExtractToDirectory("$root/cache/package.zip", "$root/fixture")
    $dummyHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes('fixture')))
    foreach ($name in 'install', 'update') {
        $script = "$root/fixture/scripts/$name.ps1"
        $source = [IO.File]::ReadAllText($script).
            Replace('$processName = ''Supermarket Simulator''', '$processName = ''SetupQAFixture''').
            Replace('10C762A3A9565D84698629CB00B172D285DF85A3FC1418285F50725525A7CB52', $dummyHash).
            Replace('D021CCC7B5F0DE451C8C833DAA6448AA8B0877D2051ABACD8F2E87503161AEF6', $dummyHash)
        [IO.File]::WriteAllText($script, $source)
    }
    $testZip = "$root/artifacts/AllInOne-1.0.0-rc.10.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory("$root/fixture", $testZip)
    $builder = [IO.File]::ReadAllText("$repo/scripts/build-setup.ps1").Replace($pin, (Get-FileHash -LiteralPath $testZip).Hash)
    [IO.File]::WriteAllText("$root/scripts/build-setup.ps1", $builder)
    Copy-Item -Path "$repo/setup/*.cs" -Destination "$root/setup"
    $engine = "$root/setup/Installer.cs"
    $source = [IO.File]::ReadAllText($engine).Replace('Process.GetProcessesByName(Name)', 'Process.GetProcessesByName("SetupQAFixture")')
    [IO.File]::WriteAllText($engine, $source)
    $null = & "$root/scripts/build-setup.ps1" -CacheDirectory "$root/cache"
    $compiler = "$env:windir/Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    & $compiler /nologo /platform:x64 /target:exe /codepage:65001 /r:System.IO.Compression.FileSystem.dll "/out:$root\Checks.exe" "$PSScriptRoot\Checks.cs"
    if ($LASTEXITCODE) { throw "C# compilation failed ($LASTEXITCODE)" }
    $arguments = @($candidate, "$root/artifacts/$exe", $rc1, $rc2, $rc3, $rc4, $rc5, $rc6, $rc7, $rc8, $rc9)
    if ($LegacyDirectory) { $arguments += (Resolve-Path -LiteralPath $LegacyDirectory).Path }
    & "$root/Checks.exe" @arguments
    if ($LASTEXITCODE) { throw "Setup checks failed ($LASTEXITCODE)" }
}
finally {
    if ([IO.Path]::GetDirectoryName((Resolve-Path -LiteralPath $root).Path) -eq $bin) {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
