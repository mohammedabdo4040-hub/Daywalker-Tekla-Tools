param()
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
dotnet build .\src\Daywalker.ColorStudio.csproj -c Release
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
$outputDir = Join-Path $PSScriptRoot 'app'
New-Item -ItemType Directory -Force -Path $outputDir | Out-Null
Get-ChildItem .\src\bin\Release\net48\ -File | Where-Object { $_.Extension -in '.exe','.dll','.config','.pdb' -and $_.Name -notlike 'Tekla.*' } | Copy-Item -Destination $outputDir -Force
Write-Host 'Build finished. Open Tekla Structures 2026 and run START.cmd.'
