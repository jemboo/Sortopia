param(
    [string]$AssemblyFolder = 'artifacts/genealogy-temp100-20261129/optimized',
    [string]$Output = 'artifacts/genealogy-temp100-20261129/runs',
    [int]$Generations = 1000,
    [int]$TemporaryInterval = 100,
    [int[]]$SavedIntervals = @(50, 100, 200, 500, 1000),
    [int]$Repetitions = 3,
    [string]$SweepCases = 'branching-msrs,independent-msrs',
    [string]$ComparisonCases = 'independent-uf4,evaluation-heavy'
)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Output) { throw 'Use a fresh output directory.' }
if ($Repetitions -lt 1 -or $Generations -lt 1 -or $TemporaryInterval -lt 1 -or !$SavedIntervals.Count) { throw 'Positive generations, intervals and repetitions are required.' }
foreach ($interval in $SavedIntervals) { if ($interval -lt 1 -or $Generations % $interval -ne 0) { throw 'Saved intervals must divide the fixed target.' } }
$assemblies = [IO.Path]::GetFullPath($AssemblyFolder)
if (!(Test-Path -LiteralPath (Join-Path $assemblies 'Sortopia.Evaluation.dll'))) { throw 'Supply the optimized Release assembly folder.' }
New-Item -ItemType Directory -Path $Output | Out-Null
$destination = [IO.Path]::GetFullPath($Output)
$beforeHashes = @(Get-ChildItem -LiteralPath $assemblies -Filter '*.dll' | Get-FileHash | Select-Object Path, Hash)
$beforeHashes | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $destination 'assemblies.json')
$oldTiering = $env:DOTNET_TieredCompilation
$oldProcessors = $env:DOTNET_PROCESSOR_COUNT
$oldAdaptation = $env:DOTNET_GCDynamicAdaptationMode
try {
    $env:DOTNET_TieredCompilation = '0'
    $env:DOTNET_PROCESSOR_COUNT = '4'
    $env:DOTNET_GCDynamicAdaptationMode = '0'
    $cases = @($SweepCases.Split(',') + $ComparisonCases.Split(',') | Where-Object { $_ } | Select-Object -Unique)
    $combined = @()
    $reports = @()
    foreach ($caseName in $cases) {
        $intervals = if ($caseName -in $SweepCases.Split(',')) { $SavedIntervals } else { @(100) }
        $options = [pscustomobject]@{
            TemporaryInterval = $TemporaryInterval; Generations = $Generations
            SavedIntervals = @($intervals); DiskOnly = $true
        }
        $optionsPath = Join-Path $destination "$caseName-options.json"
        $options | ConvertTo-Json | Set-Content -LiteralPath $optionsPath
        $caseFolder = Join-Path $destination $caseName
        Write-Host "Benchmarking $caseName; temporary=$TemporaryInterval; saved=$($intervals -join ',')"
        & dotnet fsi --optimize+ "--lib:$assemblies" --exec (Join-Path $PSScriptRoot 'GenealogyTracking.fsx') $caseFolder $Repetitions $caseName sweep $optionsPath |
            Tee-Object -FilePath "$caseFolder.log"
        if ($LASTEXITCODE -ne 0) { throw "Benchmark failed: $caseName" }
        $report = Get-Content -LiteralPath (Join-Path $caseFolder 'measurements.json') -Raw | ConvertFrom-Json
        $reports += [pscustomobject]@{ Case = $caseName; Runtime = $report.Runtime; ServerGc = $report.ServerGc; ProcessorCount = $report.ProcessorCount; GcConfiguration = $report.GcConfiguration }
        $combined += $report.Results
        [pscustomobject]@{ Runs = $reports; Results = $combined } | ConvertTo-Json -Depth 10 |
            Set-Content -LiteralPath (Join-Path $destination 'measurements.json')
    }
    foreach ($entry in $beforeHashes) {
        if ((Get-FileHash -LiteralPath $entry.Path).Hash -ne $entry.Hash) { throw 'A measured assembly changed during the run.' }
    }
    & (Join-Path $PSScriptRoot 'AnalyzeGenealogyTracking.ps1') -Measurements (Join-Path $destination 'measurements.json')
}
finally {
    $env:DOTNET_TieredCompilation = $oldTiering
    $env:DOTNET_PROCESSOR_COUNT = $oldProcessors
    $env:DOTNET_GCDynamicAdaptationMode = $oldAdaptation
}
