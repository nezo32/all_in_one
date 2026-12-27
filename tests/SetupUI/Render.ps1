param([string] $OutputDirectory = (Join-Path $PSScriptRoot 'bin'))
$ErrorActionPreference = 'Stop'
$compiler = Join-Path (Split-Path (Get-Command dotnet).Source) "sdk\$(dotnet --version)\Roslyn\bincore\csc.dll"
$framework = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
$refs = 'mscorlib', 'System', 'System.Core', 'System.Drawing', 'System.Windows.Forms' |
    ForEach-Object { '/r:' + (Join-Path $framework "$_.dll") }
$output = New-Item -ItemType Directory -Force -Path $OutputDirectory
$program = Join-Path $output.FullName 'Render.exe'
$source = Join-Path $PSScriptRoot '..\..\setup\MainForm.cs'
& dotnet $compiler /nologo /noconfig /nostdlib /platform:x64 /codepage:65001 /deterministic /warnaserror @refs "/out:$program" $source "$PSScriptRoot\Render.cs"
if ($LASTEXITCODE) { throw "Render build failed ($LASTEXITCODE)" }
& $program $output.FullName
if ($LASTEXITCODE) { throw "Render test failed ($LASTEXITCODE)" }
Get-FileHash -LiteralPath $program, $source
