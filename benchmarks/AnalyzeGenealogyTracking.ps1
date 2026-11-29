param([Parameter(Mandatory)][string]$Measurements)
$ErrorActionPreference = 'Stop'
function Median($Values) {
    $ordered = @($Values | Sort-Object)
    ($ordered[[int][Math]::Floor(($ordered.Count - 1) / 2)] + $ordered[[int][Math]::Floor($ordered.Count / 2)]) / 2
}
$data = Get-Content -LiteralPath $Measurements -Raw | ConvertFrom-Json
if (@($data.Results | Where-Object { $_.AllocatedBytes -lt 0 }).Count) { throw 'Invalid allocation counters; do not aggregate this cohort.' }
foreach ($group in $data.Results | Group-Object Case, Generations) {
    if (@($group.Group.FinalPopulationHash | Sort-Object -Unique).Count -ne 1) { throw "Population changed across tracking modes or intervals: $($group.Name)" }
}
foreach ($group in $data.Results | Group-Object Case, Generations, Interval, Tracking) {
    $hashes = @($group.Group.FinalSnapshotHash | Where-Object { $_ } | Sort-Object -Unique)
    if ($hashes.Count -gt 1) { throw "Final snapshot bytes changed across repetitions: $($group.Name)" }
}
$summary = @($data.Results | Group-Object Case, Generations, DiskCheckpoints, TempInterval, Interval, Tracking | ForEach-Object {
    $rows = @($_.Group)
    $first = $rows[0]
    [pscustomobject]@{
        Case = $first.Case
        Generations = $first.Generations
        TemporaryInterval = $first.TempInterval
        Disk = $first.DiskCheckpoints
        Interval = $first.Interval
        Tracking = $first.Tracking
        Trials = $rows.Count
        Milliseconds = Median $rows.Milliseconds
        MinMilliseconds = ($rows.Milliseconds | Measure-Object -Minimum).Minimum
        MaxMilliseconds = ($rows.Milliseconds | Measure-Object -Maximum).Maximum
        CpuMilliseconds = Median $rows.CpuMilliseconds
        CheckpointMilliseconds = Median $rows.CheckpointMilliseconds
        MinCheckpointMilliseconds = ($rows.CheckpointMilliseconds | Measure-Object -Minimum).Minimum
        MaxCheckpointMilliseconds = ($rows.CheckpointMilliseconds | Measure-Object -Maximum).Maximum
        AllocatedMB = (Median $rows.AllocatedBytes) / 1e6
        RetainedMB = (Median $rows.RetainedResultBytes) / 1e6
        GcMilliseconds = Median $rows.GcMilliseconds
        WrittenMB = $first.WrittenBytes / 1e6
        Births = $first.FinalBirths
        Snapshots = $first.PermanentSnapshots
        TemporaryWrites = $first.TemporaryWrites
    }
})
$destination = Join-Path (Split-Path -Parent $Measurements) 'summary.json'
$summary | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $destination
$summary | Format-Table Case, Disk, Interval, Tracking, Trials, Milliseconds, CpuMilliseconds, AllocatedMB, RetainedMB, WrittenMB -AutoSize
