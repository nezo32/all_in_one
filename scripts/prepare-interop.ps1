#requires -Version 7.0
<#
.SYNOPSIS
Generates local compilation references for Steam build 27571183, without starting Unity.
.EXAMPLE
./scripts/prepare-interop.ps1 -GameRoot 'D:\SteamLibrary\steamapps\common\Supermarket Simulator'
.NOTES
Requires a .NET SDK and x64 Windows. NuGet and the BepInEx Unity archive are
cached on first use. To work disconnected, prefill NuGet and supply -UnityArchive.
Do not redistribute .plan/interop or copy it into the game.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $GameRoot,
    [string] $UnityArchive
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'Run in x64 PowerShell on Windows.'
}

function Assert-InteropInput([string] $File, [string] $Hash) {
    if ((Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash -ne $Hash) {
        throw "Unsupported file or version. SHA-256 mismatch for $File"
    }
}

$game = (Resolve-Path -LiteralPath $GameRoot).Path
$binary = Join-Path $game 'GameAssembly.dll'
$metadata = Join-Path $game 'Supermarket Simulator_Data/il2cpp_data/Metadata/global-metadata.dat'
Assert-InteropInput $binary '10C762A3A9565D84698629CB00B172D285DF85A3FC1418285F50725525A7CB52'
Assert-InteropInput $metadata 'D021CCC7B5F0DE451C8C833DAA6448AA8B0877D2051ABACD8F2E87503161AEF6'

$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root '.plan/interop'
if (Test-Path -LiteralPath $output) {
    throw "Move the existing $output aside before regenerating. No files were replaced."
}

$cache = Join-Path $root '.plan/interop-build'
[void][IO.Directory]::CreateDirectory($cache)
$work = Join-Path $cache ([IO.Path]::GetRandomFileName())
[void][IO.Directory]::CreateDirectory($work)
$archiveHash = '6674859AC9E2F8A959BC31D77B83707C54556CFB09116F86A950A58E4ED8FB94'
if (!$UnityArchive) {
    $UnityArchive = Join-Path $cache '6000.3.6.zip'
    if (!(Test-Path -LiteralPath $UnityArchive)) {
        $download = Join-Path $work '6000.3.6.zip'
        Invoke-WebRequest 'https://unity.bepinex.dev/libraries/6000.3.6.zip' -OutFile $download
        Assert-InteropInput $download $archiveHash
        [IO.File]::Move($download, $UnityArchive)
    }
}
Assert-InteropInput $UnityArchive $archiveHash
$libraries = Join-Path $work 'unity-libs'
Expand-Archive -LiteralPath $UnityArchive -DestinationPath $libraries

# The generator uses the same locked NuGet dependencies as the plugin, without its project reference.
$lock = Get-Content -Raw -LiteralPath (Join-Path $root 'src/AllInOne.Mod/packages.lock.json') |
    ConvertFrom-Json -AsHashtable
$lock.dependencies['net6.0'].Remove('allinone.core')
$lock | ConvertTo-Json -Depth 32 | Set-Content -LiteralPath (Join-Path $work 'packages.lock.json')
$project = Join-Path $work 'Generate.csproj'
Set-Content -LiteralPath $project -Value @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net6.0</TargetFramework>
    <RollForward>Major</RollForward>
    <CheckEolTargetFramework>false</CheckEolTargetFramework>
    <RestoreSources>https://api.nuget.org/v3/index.json;https://nuget.bepinex.dev/v3/index.json;https://nuget.samboy.dev/v3/index.json</RestoreSources>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="[6.0.0-be.794]" />
  </ItemGroup>
</Project>
'@

# Follows BepInEx 54792c7, Il2CppInteropManager.RunCpp2Il and RunIl2CppInteropGenerator.
# Only the metadata and binary are read. Runtime startup and plugin loading are excluded.
Set-Content -LiteralPath (Join-Path $work 'Program.cs') -Value @'
using System;
using System.Collections.Generic;
using System.IO;
using AssetRipper.Primitives;
using Cpp2IL.Core;
using Cpp2IL.Core.Api;
using Cpp2IL.Core.InstructionSets;
using Cpp2IL.Core.OutputFormats;
using Cpp2IL.Core.ProcessingLayers;
using Il2CppInterop.Common;
using Il2CppInterop.Generator;
using Il2CppInterop.Generator.Runners;
using LibCpp2IL;
using Microsoft.Extensions.Logging.Abstractions;

InstructionSetRegistry.RegisterInstructionSet<X86InstructionSet>(DefaultInstructionSets.X86_64);
LibCpp2IlBinaryRegistry.RegisterBuiltInBinarySupport();
Console.WriteLine("Reading the IL2CPP metadata and game binary...");
Cpp2IlApi.InitializeLibCpp2Il(args[0], args[1], UnityVersion.Parse("6000.3.6f1"), false);
var layer = new AttributeInjectorProcessingLayer();
layer.PreProcess(Cpp2IlApi.CurrentAppContext, new List<Cpp2IlProcessingLayer> { layer });
layer.Process(Cpp2IlApi.CurrentAppContext);
var assemblies = new AsmResolverDllOutputFormatDefault().BuildAssemblies(Cpp2IlApi.CurrentAppContext);
#pragma warning disable CS0618 // Same cleanup API as BepInEx 794.
LibCpp2IlMain.Reset();
#pragma warning restore CS0618
Cpp2IlApi.CurrentAppContext = null;
Console.WriteLine($"Generating interop from {assemblies.Count} assemblies...");
Directory.CreateDirectory(args[3]);
Il2CppInteropGenerator.Create(new GeneratorOptions {
    GameAssemblyPath = args[0],
    Source = assemblies,
    UnityBaseLibsDir = args[2],
    OutputDir = args[3]
}).AddLogger(NullLogger.Instance).AddInteropAssemblyGenerator().Run();
'@

$staging = Join-Path $work 'generated'
dotnet build $project -c Release -p:RestoreLockedMode=true
if ($LASTEXITCODE -ne 0) { throw "Generator build failed ($LASTEXITCODE)." }
dotnet (Join-Path $work 'bin/Release/net6.0/Generate.dll') $binary $metadata $libraries $staging
if ($LASTEXITCODE -ne 0) { throw "Interop generation failed ($LASTEXITCODE)." }

$references = 'Assembly-CSharp', 'PhotonUnityNetworking', 'PhotonRealtime', 'Photon3Unity3D',
              'Il2Cppmscorlib', 'UnityEngine.CoreModule'
foreach ($name in $references) {
    $path = Join-Path $staging "$name.dll"
    if ([Reflection.AssemblyName]::GetAssemblyName($path).Name -ne $name) {
        throw "Unexpected assembly in $path"
    }
}
[IO.Directory]::Move($staging, $output)
Get-FileHash -LiteralPath ($references | ForEach-Object { Join-Path $output "$_.dll" })
