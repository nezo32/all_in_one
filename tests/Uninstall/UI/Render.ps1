param([string] $OutputDirectory = (Join-Path $PSScriptRoot 'bin'))
$ErrorActionPreference = 'Stop'
$sdk = dotnet --version
$entry = dotnet --list-sdks | Where-Object { $_.StartsWith("$sdk [") } | Select-Object -First 1
if (!$entry) { throw 'Install a .NET SDK with Roslyn.' }
$compiler = ($entry -split '\[', 2)[1].TrimEnd(']') + "/$sdk/Roslyn/bincore/csc.dll"
$framework = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
$refs = 'mscorlib', 'System', 'System.Core', 'System.Drawing', 'System.Windows.Forms' |
    ForEach-Object { '/r:' + (Join-Path $framework "$_.dll") }
$output = New-Item -ItemType Directory -Force -Path $OutputDirectory
$program = Join-Path $output.FullName 'Render.exe'
$source = Join-Path $PSScriptRoot '..\..\..\uninstall\MainForm.cs'
& dotnet $compiler /nologo /noconfig /nostdlib /platform:x64 /codepage:65001 /deterministic /warnaserror @refs "/out:$program" $source "$PSScriptRoot\Render.cs"
if ($LASTEXITCODE) { throw "Render build failed ($LASTEXITCODE)" }
& $program $output.FullName
if ($LASTEXITCODE) { throw "Render test failed ($LASTEXITCODE)" }
Get-FileHash -LiteralPath $program, $source
