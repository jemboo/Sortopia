param(
    [Parameter(Mandatory)][string]$Baseline,
    [Parameter(Mandatory)][string]$Shared,
    [Parameter(Mandatory)][string]$Output,
    [int]$Rounds = 2,
    [int]$Repetitions = 3,
    [string]$Cases = ''
)
$ErrorActionPreference = 'Stop'
$Baseline = (Resolve-Path -LiteralPath $Baseline).Path
$Shared = (Resolve-Path -LiteralPath $Shared).Path
$Output = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw 'Use a fresh output directory.' }
if ($Rounds -lt 1 -or $Repetitions -lt 1) { throw 'Rounds and repetitions must be positive.' }
# Reject unrelated dependency differences in the comparison.
$manifest = foreach ($file in Get-ChildItem -LiteralPath $Baseline -Filter 'Sortopia.*.dll') {
    $candidate = Join-Path $Shared $file.Name
    $oldHash = (Get-FileHash -LiteralPath $file.FullName).Hash
    $newHash = (Get-FileHash -LiteralPath $candidate).Hash
    if ($file.Name -notin @('Sortopia.Evaluation.dll','Sortopia.Evaluation.Serialization.dll') -and $oldHash -ne $newHash) {
        throw "Unrelated dependency differs: $($file.Name). Rebuild both variants with the same dependencies."
    }
    [pscustomobject]@{ File=$file.Name; Baseline=$oldHash; Shared=$newHash }
}
New-Item -ItemType Directory -Path $Output | Out-Null
$manifest | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Output 'assemblies.json')
$env:DOTNET_TieredCompilation = '0'
$env:DOTNET_PROCESSOR_COUNT = '4'
$script = Join-Path $PSScriptRoot 'SharedGenealogy.fsx'
$measurements = [Collections.Generic.List[object]]::new()
for ($round = 1; $round -le $Rounds; $round++) {
    $order = if ($round % 2) { @('baseline','shared') } else { @('shared','baseline') }
    foreach ($variant in $order) {
        $folder = if ($variant -eq 'baseline') { $Baseline } else { $Shared }
        $path = Join-Path $Output "$variant-$round.json"
        Write-Output "Measuring $variant, round $round"
        & dotnet fsi --optimize+ "--lib:$folder" --exec $script $path (Join-Path $Output 'snapshots') $Repetitions $Cases
        if ($LASTEXITCODE -ne 0) { throw "Benchmark failed for $variant." }
        $result = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
        foreach ($row in $result.Results) {
            $row | Add-Member -NotePropertyName Variant -NotePropertyValue $variant
            $row | Add-Member -NotePropertyName Round -NotePropertyValue $round
            $measurements.Add($row)
        }
    }
}
function Median([double[]]$values) {
    $ordered = @($values | Sort-Object)
    ($ordered[[int][Math]::Floor(($ordered.Length-1)/2)] + $ordered[[int][Math]::Floor($ordered.Length/2)]) / 2
}
$summary = foreach ($case in $measurements | Select-Object -ExpandProperty Case -Unique) {
    foreach ($serialize in @($false,$true)) {
        $old = @($measurements | Where-Object { $_.Case -eq $case -and $_.SerializeSnapshots -eq $serialize -and $_.Variant -eq 'baseline' } | ForEach-Object Samples)
        $new = @($measurements | Where-Object { $_.Case -eq $case -and $_.SerializeSnapshots -eq $serialize -and $_.Variant -eq 'shared' } | ForEach-Object Samples)
        $oldTime = Median $old.Milliseconds; $newTime = Median $new.Milliseconds
        $oldAlloc = Median $old.AllocatedBytes; $newAlloc = Median $new.AllocatedBytes
        $oldCpu = Median $old.CpuMilliseconds; $newCpu = Median $new.CpuMilliseconds
        [pscustomobject]@{
            Case=$case; SerializeSnapshots=$serialize; SamplesPerVariant=$old.Count
            BaselineMilliseconds=$oldTime; SharedMilliseconds=$newTime; FasterPercent=100*(1-$newTime/$oldTime)
            BaselineCpuMilliseconds=$oldCpu; SharedCpuMilliseconds=$newCpu; CpuReductionPercent=100*(1-$newCpu/$oldCpu)
            BaselineAllocatedBytes=$oldAlloc; SharedAllocatedBytes=$newAlloc; AllocationReductionPercent=100*(1-$newAlloc/$oldAlloc)
            BaselineRetainedResultBytes=(Median $old.RetainedResultBytes); SharedRetainedResultBytes=(Median $new.RetainedResultBytes)
        }
    }
}
$summary | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $Output 'summary.json')
$summary | Format-Table Case,SerializeSnapshots,FasterPercent,AllocationReductionPercent -AutoSize
