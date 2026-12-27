#Requires -Version 7.3
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $PackagePath,
    [Parameter(Mandatory)] [string] $ReleasePath,
    [string] $LoaderZip,
    [string[]] $PreviousPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath("$PSScriptRoot/../..")
$package = (Resolve-Path -LiteralPath $PackagePath).ProviderPath
$release = (Resolve-Path -LiteralPath $ReleasePath).ProviderPath
$version = ([xml][IO.File]::ReadAllText("$repo/src/Directory.Build.props")).Project.PropertyGroup.Version
$name = "AllInOne-$version.zip"
$hash = (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash
if ([IO.Path]::GetFileName($package) -cne $name -or
    [IO.File]::ReadAllText("$package.sha256").TrimEnd() -cne "$hash  $name") {
    throw 'Unexpected package name or external SHA-256.'
}

$plugins = 'BepInEx/plugins/AllInOne'
$files = @(
    "$plugins/AllInOne.Mod.dll", "$plugins/AllInOne.Core.dll",
    'scripts/install.ps1', 'scripts/update.ps1', 'docs/RELEASE.md'
)
$id = [guid]::NewGuid().ToString('N')
$root = Join-Path $repo ".plan/package-$id"
try {
    $zip = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        if (Compare-Object ($files + 'SHA256SUMS.txt') @($zip.Entries.FullName) -CaseSensitive) {
            throw 'Unexpected, duplicate or missing ZIP entry.'
        }
        [IO.Compression.ZipFileExtensions]::ExtractToDirectory($zip, $root)
    }
    finally { $zip.Dispose() }

    $expected = foreach ($file in $files) {
        $source = "$repo/$file"
        if ($file.EndsWith('.dll')) {
            $source = Join-Path $release ([IO.Path]::GetFileName($file))
            $identity = [Reflection.AssemblyName]::GetAssemblyName("$root/$file")
            if ($identity.Name -cne [IO.Path]::GetFileNameWithoutExtension($file) -or
                [Diagnostics.FileVersionInfo]::GetVersionInfo("$root/$file").ProductVersion -cne $version) {
                throw "Wrong assembly or product version: $file"
            }
        }
        $actual = (Get-FileHash -LiteralPath "$root/$file").Hash
        if ($actual -ne (Get-FileHash -LiteralPath $source).Hash) { throw "Stale package file: $file" }
        "$actual  $file"
    }
    if (Compare-Object $expected ([IO.File]::ReadAllLines("$root/SHA256SUMS.txt")) -CaseSensitive) {
        throw 'Unexpected SHA256SUMS.txt contents.'
    }
    Write-Host "PASS ZIP $hash exactly six files, internal SHA-256 and version $version"

    if (!$LoaderZip) {
        $LoaderZip = Join-Path $root 'loader.zip'
        $template = [IO.File]::ReadAllText("$repo/scripts/install.ps1")
        $url = [regex]::Match($template, "https://builds\.bepinex\.dev/[^']+\.zip").Value
        Invoke-WebRequest -Uri $url -OutFile $LoaderZip
    }
    & "$repo/tests/Installer/Run.ps1" -LoaderZip $LoaderZip -ReleasePath $release
    & "$repo/tests/Installer/Run.ps1" -LoaderZip $LoaderZip -PackagePath $root
    & "$repo/tests/Update/Run.ps1" -ReleasePath "$root/$plugins"
    foreach ($previous in $PreviousPath) {
        & "$repo/tests/Update/Run.ps1" -ReleasePath "$root/$plugins" -PreviousPath $previous
    }
}
finally {
    if (Test-Path -LiteralPath $root) {
        $resolved = (Resolve-Path -LiteralPath $root).ProviderPath
        if ($resolved -ceq "$repo\.plan\package-$id" -and $resolved -ceq $root) {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
