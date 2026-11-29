param(
    [string]$BuildRoot = 'artifacts/genealogy-serialization-20261129',
    [string]$Output = 'artifacts/genealogy-serialization-20261129/paired',
    [int]$Repetitions = 2,
    [int]$Rounds = 2,
    [switch]$FixedGcHeaps,
    [string]$Cases = 'branching-msrs,independent-msrs,independent-uf4,evaluation-heavy'
)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Output) { throw 'Use a fresh output directory.' }
$buildFolder = [IO.Path]::GetFullPath($BuildRoot)
foreach ($dll in Get-ChildItem -LiteralPath (Join-Path $buildFolder 'baseline') -Filter '*.dll') {
    $candidate = Join-Path (Join-Path $buildFolder 'optimized') $dll.Name
    if ((Get-FileHash -LiteralPath $dll.FullName).Hash -ne (Get-FileHash -LiteralPath $candidate).Hash -and
        $dll.Name -notin @('Sortopia.Evaluation.dll', 'Sortopia.Evaluation.Serialization.dll')) {
        throw "Unrelated assembly differs: $($dll.Name)"
    }
}
New-Item -ItemType Directory -Path $Output | Out-Null
$references = Join-Path ([IO.Path]::GetFullPath($Output)) 'wire-reference'
$script = Join-Path $PSScriptRoot 'GenealogyTracking.fsx'
$oldTiering = $env:DOTNET_TieredCompilation
$oldProcessors = $env:DOTNET_PROCESSOR_COUNT
$oldAdaptation = $env:DOTNET_GCDynamicAdaptationMode
try {
    $env:DOTNET_TieredCompilation = '0'
    $env:DOTNET_PROCESSOR_COUNT = '4'
    if ($FixedGcHeaps) { $env:DOTNET_GCDynamicAdaptationMode = '0' }
    for ($round = 1; $round -le $Rounds; $round++) {
        $builds = if ($round % 2 -eq 1) { @('baseline', 'optimized') } else { @('optimized', 'baseline') }
        foreach ($build in $builds) {
            # Isolate workloads so long allocation stress in one fixture cannot
            # affect GC counters or heap policy in the following fixture.
            foreach ($caseName in $Cases.Split(',')) {
                $destination = Join-Path ([IO.Path]::GetFullPath($Output)) "round$round-$build-$caseName"
                Write-Host "Round $round / $build / $caseName"
                & dotnet fsi --optimize+ "--lib:$(Join-Path $buildFolder $build)" --exec $script $destination $Repetitions $caseName serialization $references |
                    Tee-Object -FilePath "$destination.log"
                if ($LASTEXITCODE -ne 0) { throw "Benchmark failed: round $round / $build / $caseName" }
            }
        }
    }
    & (Join-Path $PSScriptRoot 'AnalyzeGenealogySerialization.ps1') -Runs $Output
}
finally {
    $env:DOTNET_TieredCompilation = $oldTiering
    $env:DOTNET_PROCESSOR_COUNT = $oldProcessors
    $env:DOTNET_GCDynamicAdaptationMode = $oldAdaptation
}
