#Requires -Version 7.3
[CmdletBinding()]
param(
    [string] $LoaderZip,
    [string] $CacheDirectory = "$PSScriptRoot/../artifacts/setup-cache",
    [string] $OutputDirectory = "$PSScriptRoot/../artifacts"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Requires Windows x64 PowerShell.' }
$repo = [IO.Path]::GetDirectoryName($PSScriptRoot)
$cache = [IO.Path]::GetFullPath($CacheDirectory, $PWD.ProviderPath)
$out = [IO.Path]::GetFullPath($OutputDirectory, $PWD.ProviderPath)
$name = 'AllInOne-Setup-1.0.0-rc.10.exe'
$package = "$repo/artifacts/AllInOne-1.0.0-rc.10.zip"

# Pin both build inputs and the generated runtime checks to the same release.
# https://github.com/PowerShell/PowerShell/releases/tag/v7.6.4
$hashes = [ordered]@{
    Package    = '11DCD951BBD741DFDE81A38599341E6E4482CCDC408241DFA3D2D8B00EADB894'
    Loader     = '0DB23E255F957D8C8E1EB5FA4C3A02487B14B9440EB2864ABF30E9EC76CA1F60'
    PowerShell = '80832551C52809301E6071C8BAC977BEB5A2F1EC953EB4DB9F94DEB953333793'
    License    = 'F2CECA48AF033D8ADF337A8F9453E633CFAD10A1F8C9FEC2E5AE55A2D8FFE952'
}

function Assert-FileHash([string] $Path, [string] $Expected) {
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -cne $Expected) {
        throw "SHA-256 mismatch: $Path"
    }
}

function Get-SetupDependency([string] $File, [string] $Url, [string] $Expected) {
    $path = Join-Path $cache $File
    if (![IO.File]::Exists($path)) {
        $download = Join-Path $cache ([IO.Path]::GetRandomFileName())
        try {
            Invoke-WebRequest -Uri $Url -OutFile $download
            Assert-FileHash $download $Expected
            [IO.File]::Move($download, $path)
        }
        finally { [IO.File]::Delete($download) }
    }
    Assert-FileHash $path $Expected
    return $path
}

if ($hashes.Package -cnotmatch '^[A-F0-9]{64}$' -or
    [IO.File]::ReadAllText("$repo/setup/Installer.cs") -cmatch 'RC\d+_(MOD|CORE)_SHA256') {
    throw 'Pin the release ZIP and both installed DLL checksums before building the setup.'
}
Assert-FileHash $package $hashes.Package
$framework = "${env:ProgramFiles(x86)}/Reference Assemblies/Microsoft/Framework/.NETFramework/v4.8"
if (![IO.File]::Exists("$framework/mscorlib.dll")) { throw 'Install .NET Framework 4.8 Developer Pack.' }
$sdk = dotnet --version
$entry = dotnet --list-sdks | Where-Object { $_.StartsWith("$sdk [") } | Select-Object -First 1
if (!$entry) { throw 'Install a .NET SDK with Roslyn.' }
$compiler = ($entry -split '\[', 2)[1].TrimEnd(']') + "/$sdk/Roslyn/bincore/csc.dll"

[void][IO.Directory]::CreateDirectory($cache)
if ($LoaderZip) {
    $LoaderZip = [IO.Path]::GetFullPath($LoaderZip, $PWD.ProviderPath)
    Assert-FileHash $LoaderZip $hashes.Loader
}
else {
    $LoaderZip = Get-SetupDependency 'loader.zip' `
        'https://builds.bepinex.dev/projects/bepinex_be/794/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.794%2B54792c7.zip' $hashes.Loader
}
$license = Get-SetupDependency 'BepInEx-LICENSE.txt' `
    'https://raw.githubusercontent.com/BepInEx/BepInEx/54792c7/LICENSE' $hashes.License
$portable = Get-SetupDependency 'PowerShell-7.6.4-win-x64.zip' `
    'https://github.com/PowerShell/PowerShell/releases/download/v7.6.4/PowerShell-7.6.4-win-x64.zip' $hashes.PowerShell

$refs = foreach ($assembly in 'mscorlib', 'System', 'System.Core', 'System.Drawing',
    'System.Windows.Forms', 'System.Web.Extensions', 'System.IO.Compression', 'System.IO.Compression.FileSystem') {
    "/reference:$framework/$assembly.dll"
}
$inputs = (Get-ChildItem -LiteralPath "$repo/setup" -Filter '*.cs' -File | Sort-Object Name).FullName
$resources = "/resource:$package,package.zip", "/resource:$LoaderZip,loader.zip",
             "/resource:$portable,pwsh.zip", "/resource:$license,BepInEx-LICENSE.txt"

$stage = Join-Path $out ([guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($stage)
try {
    $constants = foreach ($item in $hashes.GetEnumerator()) {
        'internal const string ' + $item.Key + ' = "' + $item.Value + '";'
    }
    $source = 'namespace AllInOne.Setup { internal static class PayloadHashes { ' + ($constants -join ' ') + ' } }'
    [IO.File]::WriteAllText("$stage/PayloadHashes.cs", $source)

    dotnet $compiler /nologo /noconfig /nostdlib+ /target:winexe /platform:x64 /codepage:65001 /optimize+ `
        /deterministic+ /debug- "/out:$stage/$name" @refs @resources @inputs "$stage/PayloadHashes.cs" | Out-Host
    if ($LASTEXITCODE) { throw "Setup build failed ($LASTEXITCODE)." }

    $hash = (Get-FileHash -LiteralPath "$stage/$name" -Algorithm SHA256).Hash
    [IO.File]::WriteAllText("$stage/$name.sha256", "$hash  $name`n")
    [IO.File]::Move("$stage/$name", "$out/$name", $true)
    [IO.File]::Move("$stage/$name.sha256", "$out/$name.sha256", $true)
}
finally {
    [IO.File]::Delete("$stage/PayloadHashes.cs")
    [IO.File]::Delete("$stage/$name")
    [IO.File]::Delete("$stage/$name.sha256")
    [IO.Directory]::Delete($stage)
}
[pscustomobject]@{ Setup = Join-Path $out $name; SHA256 = $hash }
