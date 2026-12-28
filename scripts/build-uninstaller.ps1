#Requires -Version 7.3
[CmdletBinding()]
param(
    [string] $OutputDirectory = "$PSScriptRoot/../artifacts",
    [string] $LoaderZip
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Requires Windows x64 PowerShell.' }
$source = Join-Path ([IO.Path]::GetDirectoryName($PSScriptRoot)) 'uninstall'
$out = [IO.Path]::GetFullPath($OutputDirectory, $PWD.ProviderPath)
$name = 'AllInOne-Uninstall.exe'

# Optional audit of the committed catalog. Never extract or bundle the loader.
if ($LoaderZip) {
    $catalog = [IO.File]::ReadAllText("$source/Catalog.cs")
    $pin = [regex]::Match($catalog, 'LoaderZipHash = "([0-9A-F]{64})"').Groups[1].Value
    $records = [regex]::Matches($catalog, '\{ @"([^"]+)", new Entry\((\d+), "([0-9A-F]{64})"\) \}')
    $expected = @{}
    foreach ($record in $records) {
        $expected.Add($record.Groups[1].Value, $record.Groups)
    }
    $stream = [IO.File]::OpenRead([IO.Path]::GetFullPath($LoaderZip, $PWD.ProviderPath))
    try {
        if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) -cne $pin) {
            throw 'Wrong SHA-256 for BepInEx be.794.'
        }
        $stream.Position = 0
        $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read)
        try {
            foreach ($file in $zip.Entries) {
                if (!$file.Name) { continue }
                $path = $file.FullName.Replace('/', '\')
                $entry = $expected[$path]
                if (!$entry -or $path -cne $entry[1].Value -or $file.Length -ne [long]$entry[2].Value) {
                    throw "Unexpected loader file or size: $path"
                }
                $content = $file.Open()
                try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($content)) }
                finally { $content.Dispose() }
                if ($hash -cne $entry[3].Value) { throw "Wrong loader file SHA-256: $path" }
                $expected.Remove($path)
            }
            if ($expected.Count) { throw 'Catalog has extra loader files.' }
        }
        finally { $zip.Dispose() }
    }
    finally { $stream.Dispose() }
}

$framework = "${env:ProgramFiles(x86)}/Reference Assemblies/Microsoft/Framework/.NETFramework/v4.8"
if (![IO.File]::Exists("$framework/mscorlib.dll")) { throw 'Install .NET Framework 4.8 Developer Pack.' }
$sdk = dotnet --version
$entry = dotnet --list-sdks | Where-Object { $_.StartsWith("$sdk [") } | Select-Object -First 1
if (!$entry) { throw 'Install a .NET SDK with Roslyn.' }
$compiler = ($entry -split '\[', 2)[1].TrimEnd(']') + "/$sdk/Roslyn/bincore/csc.dll"
$refs = foreach ($assembly in 'mscorlib', 'System', 'System.Core', 'System.Drawing', 'System.Windows.Forms') {
    "/reference:$framework/$assembly.dll"
}
$inputs = [IO.Directory]::GetFiles($source, '*.cs')
[Array]::Sort($inputs, [StringComparer]::Ordinal)
$stage = Join-Path $out ([guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($stage)
try {
    dotnet $compiler /nologo /noconfig /nostdlib+ /target:winexe /platform:x64 /codepage:65001 /optimize+ `
        /deterministic+ /debug- "/out:$stage/$name" @refs @inputs | Out-Host
    if ($LASTEXITCODE) { throw "Uninstaller build failed ($LASTEXITCODE)." }

    $hash = (Get-FileHash -LiteralPath "$stage/$name" -Algorithm SHA256).Hash
    [IO.File]::WriteAllText("$stage/$name.sha256", "$hash  $name`n")
    [IO.File]::Move("$stage/$name", "$out/$name", $true)
    [IO.File]::Move("$stage/$name.sha256", "$out/$name.sha256", $true)
}
finally {
    [IO.File]::Delete("$stage/$name")
    [IO.File]::Delete("$stage/$name.sha256")
    [IO.Directory]::Delete($stage)
}
[pscustomobject]@{ Uninstaller = Join-Path $out $name; SHA256 = $hash }
