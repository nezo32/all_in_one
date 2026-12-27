#Requires -Version 7.3
param(
    [string] $LoaderZip = "$PSScriptRoot/../../artifacts/setup-cache/loader.zip",
    [string] $PowerShellZip = "$PSScriptRoot/../../artifacts/setup-cache/PowerShell-7.6.4-win-x64.zip"
)

$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath("$PSScriptRoot/../..")
$rc6 = "$repo/artifacts/AllInOne-1.0.0-rc.6.zip"
$rc7 = "$repo/artifacts/AllInOne-1.0.0-rc.7.zip"
function Assert-InputHash([string] $Path, [string] $Expected) {
    if ((Get-FileHash -LiteralPath $Path).Hash -ne $Expected) { throw "Unexpected input $Path" }
}
Assert-InputHash $rc6 'D7213F11633F447F35C03E36F22537DE1C81FCEB37DAC57EFE30686F799A17A3'
Assert-InputHash $rc7 '3F1DAF366D413407CC0273EB2783C1E62C7A9CF0BE9B2DAEAB7D15D5AD34879C'
Assert-InputHash $LoaderZip '0DB23E255F957D8C8E1EB5FA4C3A02487B14B9440EB2864ABF30E9EC76CA1F60'
Assert-InputHash $PowerShellZip '80832551C52809301E6071C8BAC977BEB5A2F1EC953EB4DB9F94DEB953333793'

$bin = [IO.Path]::GetFullPath("$PSScriptRoot/bin")
$root = Join-Path $bin ([IO.Path]::GetRandomFileName())
$null = New-Item -ItemType Directory -Path $root
try {
    $csc = "$env:windir/Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    # The synthetic game must work even when the real process is running.
    $source = [IO.File]::ReadAllText("$repo/setup/Installer.cs")
    $source = $source.Replace('Process.GetProcessesByName(Name)', 'Process.GetProcessesByName("SetupFixtureGame")')
    [IO.File]::WriteAllText("$root\Installer.cs", $source)
    & $csc /nologo /platform:x64 /codepage:65001 /target:exe "/out:$root\Tests.exe" /r:System.IO.Compression.FileSystem.dll "$root\Installer.cs" "$PSScriptRoot\Tests.cs"
    if ($LASTEXITCODE) { throw "csc failed $LASTEXITCODE" }
    & "$root\Tests.exe" $rc6 $rc7 (Resolve-Path -LiteralPath $LoaderZip).Path (Resolve-Path -LiteralPath $PowerShellZip).Path
    if ($LASTEXITCODE) { throw "Tests failed $LASTEXITCODE" }
}
finally {
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($root)) -eq $bin) {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
