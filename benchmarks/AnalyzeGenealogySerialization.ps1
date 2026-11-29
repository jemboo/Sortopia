param([Parameter(Mandatory)][string]$Runs, [string]$ReplacementRuns = '')
$ErrorActionPreference = 'Stop'
function Median($Values) {
    $sorted = @($Values | Sort-Object)
    ($sorted[[int][Math]::Floor(($sorted.Count - 1) / 2)] + $sorted[[int][Math]::Floor($sorted.Count / 2)]) / 2
}
$evolution = @()
$serialization = @()
foreach ($source in @($Runs, $ReplacementRuns) | Where-Object { $_ }) {
foreach ($directory in Get-ChildItem -LiteralPath $source -Directory -Filter 'round*') {
    $build = $directory.Name.Split('-')[1]
    $run = Get-Content -LiteralPath (Join-Path $directory.FullName 'measurements.json') -Raw | ConvertFrom-Json
    foreach ($row in $run.Results) {
        $row | Add-Member -NotePropertyName Build -NotePropertyValue $build
        $row | Add-Member -NotePropertyName RunSource -NotePropertyValue ([IO.Path]::GetFullPath($source))
        $evolution += $row
    }
    $encodes = Get-Content -LiteralPath (Join-Path $directory.FullName 'serialization.json') -Raw | ConvertFrom-Json
    foreach ($row in $encodes) {
        foreach ($sample in $row.Samples) {
            $serialization += [pscustomobject]@{
                Build = $build; Case = $row.Case; Interval = $row.Interval; Births = $row.Births
                RunSource = [IO.Path]::GetFullPath($source)
                Milliseconds = $sample.MillisecondsPerEncode; CpuMilliseconds = $sample.CpuMillisecondsPerEncode
                AllocatedBytes = $sample.AllocatedBytesPerEncode
            }
        }
    }
}
}
# Reject the entire case/cohort in both builds if any allocation counter was
# nonmonotonic. Keep the raw measurements, and optionally supply a fresh rerun.
$rejected = @($evolution | Where-Object { $_.AllocatedBytes -lt 0 } | Select-Object RunSource, Case -Unique)
$rejectedKeys = @($rejected | ForEach-Object { "$($_.RunSource)|$($_.Case)" })
$evolution = @($evolution | Where-Object { "$($_.RunSource)|$($_.Case)" -notin $rejectedKeys })
$serialization = @($serialization | Where-Object { "$($_.RunSource)|$($_.Case)" -notin $rejectedKeys })
if ($rejected.Count) { Write-Warning 'Excluded case cohorts with nonmonotonic allocation counters; see ExcludedCohorts in summary.json.' }
$evolutionSummary = @($evolution | Group-Object Build, Case, DiskCheckpoints, Interval | ForEach-Object {
    $rows = @($_.Group); $first = $rows[0]
    [pscustomobject]@{
        Build = $first.Build; Case = $first.Case; Disk = $first.DiskCheckpoints; Interval = $first.Interval; Trials = $rows.Count
        Milliseconds = Median $rows.Milliseconds; CpuMilliseconds = Median $rows.CpuMilliseconds
        CheckpointMilliseconds = Median $rows.CheckpointMilliseconds; AllocatedMB = (Median $rows.AllocatedBytes) / 1e6
        RetainedMB = (Median $rows.RetainedResultBytes) / 1e6; WrittenMB = $first.WrittenBytes / 1e6
        MinMilliseconds = ($rows.Milliseconds | Measure-Object -Minimum).Minimum
        MaxMilliseconds = ($rows.Milliseconds | Measure-Object -Maximum).Maximum
    }
})
$codecSummary = @($serialization | Group-Object Build, Case, Interval | ForEach-Object {
    $rows = @($_.Group); $first = $rows[0]
    [pscustomobject]@{
        Build = $first.Build; Case = $first.Case; Interval = $first.Interval; Births = $first.Births; Trials = $rows.Count
        Milliseconds = Median $rows.Milliseconds; CpuMilliseconds = Median $rows.CpuMilliseconds
        AllocatedMB = (Median $rows.AllocatedBytes) / 1e6
    }
})
foreach ($group in $evolution | Group-Object Case) {
    if (@($group.Group.FinalPopulationHash | Sort-Object -Unique).Count -ne 1) { throw "Population mismatch: $($group.Name)" }
}
[pscustomobject]@{ Evolution = $evolutionSummary; Serialization = $codecSummary; ExcludedCohorts = $rejected } | ConvertTo-Json -Depth 8 |
    Set-Content -LiteralPath (Join-Path $Runs 'summary.json')
$evolutionSummary | Format-Table Build, Case, Disk, Interval, Milliseconds, CheckpointMilliseconds, CpuMilliseconds, AllocatedMB -AutoSize
$codecSummary | Format-Table Build, Case, Interval, Births, Milliseconds, CpuMilliseconds, AllocatedMB -AutoSize
