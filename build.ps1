$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw '.NET Framework 4.x is required (included with Windows 10 and 11).' }
$output = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Path $output -Force | Out-Null
& $compiler /nologo /target:winexe /optimize+ /out:"$output\ProHanceVisualizer.exe" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Runtime.Serialization.dll (Join-Path $PSScriptRoot 'src\Program.cs') (Join-Path $PSScriptRoot 'src\SoftwareTracking.cs')
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
Write-Output "Built $output\ProHanceVisualizer.exe"
