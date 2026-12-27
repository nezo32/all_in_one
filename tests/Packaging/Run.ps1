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

function Assert-ReleaseSymbols([string] $Dll) {
    $pdb = [IO.Path]::ChangeExtension($Dll, '.pdb')
    $symbols = [Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream([IO.File]::OpenRead($pdb))
    $pe = $null
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($Dll))
        $metadata = $symbols.GetMetadataReader()
        $identity = [Reflection.Metadata.BlobContentId]::new($metadata.DebugMetadataHeader.Id)
        $entries = @($pe.ReadDebugDirectory() | Where-Object Type -eq CodeView)
        if ($entries.Count -ne 1 -or $entries[0].Stamp -ne $identity.Stamp -or
            $pe.ReadCodeViewDebugDirectoryData($entries[0]).Guid -ne $identity.Guid) {
            throw "Release PDB does not match $Dll"
        }
        foreach ($handle in $metadata.CustomDebugInformation) {
            # Source Link records include HEAD. Embedded Source depends on the Git index.
            $kind = $metadata.GetGuid($metadata.GetCustomDebugInformation($handle).Kind)
            if ($kind -in 'CC110556-A091-4D38-9FEC-25AB9A351A6A', '0E8A571B-6926-466E-B4AD-8AB04611F5FE') {
                throw "Source Link or embedded source in $pdb"
            }
        }
        foreach ($handle in $metadata.Documents) {
            $path = $metadata.GetString($metadata.GetDocument($handle).Name)
            if ($path -cnotmatch '^/_/(src|obj)/') { throw "Unmapped document in $pdb" }
        }
        Write-Host "PASS $([IO.Path]::GetFileName($pdb)) matches DLL, mapped documents, no Source Link or embedded source"
    }
    finally {
        if ($pe) { $pe.Dispose() }
        $symbols.Dispose()
    }
}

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
            Assert-ReleaseSymbols $source
            $identity = [Reflection.AssemblyName]::GetAssemblyName("$root/$file")
            if ($identity.Name -cne [IO.Path]::GetFileNameWithoutExtension($file) -or
                [Diagnostics.FileVersionInfo]::GetVersionInfo("$root/$file").ProductVersion -cne $version) {
                throw "Wrong assembly or product version: $file"
            }
            $expectedHash = (Get-FileHash -LiteralPath $source).Hash
        }
        else {
            $lf = [IO.File]::ReadAllText($source) -creplace "\r\n", "`n"
            $expectedHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($lf)))
        }
        $actual = (Get-FileHash -LiteralPath "$root/$file").Hash
        if ($actual -ne $expectedHash) { throw "Stale package file: $file" }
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
