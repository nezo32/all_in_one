#Requires -Version 7.3
[CmdletBinding()]
param([string] $OutputDirectory = "$PSScriptRoot/../artifacts")

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Requires Windows x64 PowerShell.' }
$repo = [IO.Path]::GetDirectoryName($PSScriptRoot)
$out = [IO.Path]::GetFullPath($OutputDirectory, $PWD.ProviderPath)
$build = Join-Path $out 'build'
$release = Join-Path $build 'bin/AllInOne.Mod/release'
$version = ([xml][IO.File]::ReadAllText("$repo/src/Directory.Build.props")).Project.PropertyGroup.Version
if ($version -cnotmatch '^\d+\.\d+\.\d+(-[a-z0-9.-]+)?$') { throw 'Invalid release version.' }
$name = "AllInOne-$version.zip"
$path = Join-Path $out $name
$relative = 'BepInEx/plugins/AllInOne'
$files = [ordered]@{
    "$relative/AllInOne.Core.dll" = "$release/AllInOne.Core.dll"
    "$relative/AllInOne.Mod.dll" = "$release/AllInOne.Mod.dll"
    'docs/RELEASE.md' = "$repo/docs/RELEASE.md"
    'scripts/install.ps1' = "$repo/scripts/install.ps1"
    'scripts/update.ps1' = "$repo/scripts/update.ps1"
}

function Write-Entry([string] $Name, [byte[]] $Bytes) {
    $entry = $zip.CreateEntry($Name)
    # ZIP timestamps have no time zone. Always use the same wall clock value.
    $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
    $stream = $entry.Open()
    try { $stream.Write($Bytes, 0, $Bytes.Length) }
    finally { $stream.Dispose() }
}

dotnet build "$repo/src/AllInOne.Mod/AllInOne.Mod.csproj" -c Release --artifacts-path $build --no-incremental -p:RestoreLockedMode=true | Out-Host
if ($LASTEXITCODE) { throw "Release build failed ($LASTEXITCODE)." }

$temp = Join-Path $out "$([guid]::NewGuid().ToString('N')).tmp"
try {
    $zip = [IO.Compression.ZipFile]::Open($temp, 'Create')
    try {
        $lines = foreach ($file in $files.Keys) {
            $source = $files[$file]
            if ($file.EndsWith('.dll')) {
                $identity = [Reflection.AssemblyName]::GetAssemblyName($source)
                if ($identity.Name -cne [IO.Path]::GetFileNameWithoutExtension($file) -or
                    [Diagnostics.FileVersionInfo]::GetVersionInfo($source).ProductVersion -cne $version) {
                    throw "Unexpected assembly or version: $file"
                }
                $bytes = [IO.File]::ReadAllBytes($source)
            }
            else {
                # Use the same UTF-8/LF payload after either LF or CRLF checkouts.
                $bytes = [Text.Encoding]::UTF8.GetBytes([IO.File]::ReadAllText($source).Replace("`r`n", "`n"))
            }
            if (!$bytes.Length) { throw "Empty file: $file" }
            foreach ($encoding in [Text.Encoding]::UTF8, [Text.Encoding]::Unicode) {
                $text = $encoding.GetString($bytes)
                foreach ($local in $repo, $env:USERPROFILE) {
                    if ($text.Replace('/', '\').Contains($local, [StringComparison]::OrdinalIgnoreCase)) {
                        throw "Private path in $file"
                    }
                }
            }
            Write-Entry $file $bytes
            "$([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)))  $file"
        }
        Write-Entry 'SHA256SUMS.txt' ([Text.Encoding]::UTF8.GetBytes(($lines -join "`n") + "`n"))
    }
    finally { $zip.Dispose() }
    $hash = (Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash
    [IO.File]::WriteAllText("$temp.sha256", "$hash  $name`n")
    [IO.File]::Move($temp, $path, $true)
    [IO.File]::Move("$temp.sha256", "$path.sha256", $true)
}
finally {
    [IO.File]::Delete($temp)
    [IO.File]::Delete("$temp.sha256")
}
[pscustomobject]@{ Package = $path; SHA256 = $hash; Release = $release } | Write-Output
