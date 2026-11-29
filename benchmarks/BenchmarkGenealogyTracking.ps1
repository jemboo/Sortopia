param(
    [string]$Output = 'artifacts/genealogy-tracking-20261129',
    [int]$Repetitions = 3,
    [string]$Cases = 'branching-msrs,independent-msrs,independent-uf4,evaluation-heavy'
)
$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$assemblyFolder = Join-Path $repository 'src/Sortopia.Cli/bin/Release/net10.0'
if (!(Test-Path -LiteralPath (Join-Path $assemblyFolder 'Sortopia.Evaluation.dll'))) { throw 'Build the solution in Release first.' }
$oldTiering = $env:DOTNET_TieredCompilation
$oldProcessors = $env:DOTNET_PROCESSOR_COUNT
try {
    $env:DOTNET_TieredCompilation = '0'
    $env:DOTNET_PROCESSOR_COUNT = '4'
    & dotnet fsi --optimize+ "--lib:$assemblyFolder" --exec (Join-Path $PSScriptRoot 'GenealogyTracking.fsx') $Output $Repetitions $Cases
    if ($LASTEXITCODE -ne 0) { throw 'Genealogy benchmark failed.' }
    Get-ChildItem -LiteralPath $assemblyFolder -Filter '*.dll' | Get-FileHash -Algorithm SHA256 |
        Select-Object Path, Hash | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Output 'assemblies.json')
    & (Join-Path $PSScriptRoot 'AnalyzeGenealogyTracking.ps1') -Measurements (Join-Path $Output 'measurements.json')
}
finally {
    $env:DOTNET_TieredCompilation = $oldTiering
    $env:DOTNET_PROCESSOR_COUNT = $oldProcessors
}
