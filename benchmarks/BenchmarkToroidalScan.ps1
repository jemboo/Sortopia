param(
    [Parameter(Mandatory)][string]$Baseline,
    [Parameter(Mandatory)][string]$Candidate,
    [Parameter(Mandatory)][string]$Fixture,
    [Parameter(Mandatory)][string]$Output,
    [int]$Workers = 8,
    [int]$Generations = 20,
    [int]$Repetitions = 3
)
$ErrorActionPreference = 'Stop'
if ($Workers -lt 1 -or $Generations -lt 1 -or $Repetitions -lt 1) { throw 'Use positive workers, generations and repetitions.' }
$Baseline = (Resolve-Path -LiteralPath $Baseline).Path
$Candidate = (Resolve-Path -LiteralPath $Candidate).Path
$Fixture = (Resolve-Path -LiteralPath $Fixture).Path
$Output = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw 'Use a fresh output directory.' }
New-Item -ItemType Directory -Path $Output | Out-Null
$dotnet = (Get-Command dotnet).Source
$builds = @{ baseline = $Baseline; candidate = $Candidate }
$variants = Get-Content -LiteralPath (Join-Path $Fixture 'parameters.json') -Raw | ConvertFrom-Json
$rows = [Collections.Generic.List[object]]::new()
$verified = [Collections.Generic.List[object]]::new()
$buildIdentity = foreach ($name in @('baseline', 'candidate')) {
    [pscustomobject]@{ Build = $name; EvaluationAssembly = (Get-FileHash -LiteralPath (Join-Path $builds[$name] 'Sortopia.Evaluation.dll') -Algorithm SHA256).Hash }
}
$buildIdentity | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Output 'builds.json')

function Run-Case([string]$build, [string]$id, [string]$mode, [int]$workerCount, [string]$label) {
    $destination = Join-Path $Output "$id-$label-$build.json"
    Write-Output "Starting $id $label $build ($workerCount workers)" | Out-Host
    $start = [Diagnostics.ProcessStartInfo]::new($dotnet)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($arg in @((Join-Path $builds[$build] 'ToroidalScanBenchmark.dll'), $mode, $Fixture, $id, $Generations, $workerCount, $destination)) {
        $start.ArgumentList.Add([string]$arg)
    }
    $child = [Diagnostics.Process]::new()
    $child.StartInfo = $start
    try {
        $child.Start() | Out-Null
        $stderr = $child.StandardError.ReadToEndAsync()
        $stdout = [Text.StringBuilder]::new()
        while ($null -ne ($line = $child.StandardOutput.ReadLine())) {
            $stdout.AppendLine($line) | Out-Null
            Write-Output $line | Out-Host
        }
        $child.WaitForExit()
        [IO.File]::WriteAllText("$destination.log", $stdout.ToString() + $stderr.GetAwaiter().GetResult())
        if ($child.ExitCode -ne 0) { throw "Benchmark failed: $destination.log" }
    }
    finally {
        if (-not $child.HasExited) { $child.Kill($true); $child.WaitForExit() }
        $child.Dispose()
    }
    Get-Content -LiteralPath $destination -Raw | ConvertFrom-Json
}

foreach ($variant in $variants) {
    $expected = Run-Case baseline $variant.Id verify $Workers 'verify'
    foreach ($workerCount in @(@(1, $Workers) | Select-Object -Unique)) {
        $actual = Run-Case candidate $variant.Id verify $workerCount "verify-$workerCount"
        if (($expected.Frames | ConvertTo-Json -Depth 5 -Compress) -cne ($actual.Frames | ConvertTo-Json -Depth 5 -Compress)) {
            throw "Generation snapshots or summaries differ for $($variant.Id), workers=$workerCount."
        }
        $verified.Add([pscustomobject]@{ WorkItem = $variant.Id; Workers = $workerCount; Generations = $expected.Frames.Count })
    }
    for ($round = 1; $round -le $Repetitions; $round++) {
        $order = if ($round % 2) { @('baseline', 'candidate') } else { @('candidate', 'baseline') }
        foreach ($build in $order) {
            $measurement = Run-Case $build $variant.Id measure $Workers "round-$round"
            if ($measurement.Snapshot -cne $expected.Snapshot -or $measurement.Summary -cne $expected.Summary) {
                throw "Final result differs for $($variant.Id), $build, round=$round."
            }
            $measurement | Add-Member -NotePropertyName Build -NotePropertyValue $build
            $measurement | Add-Member -NotePropertyName Round -NotePropertyValue $round
            $measurement | Add-Member -NotePropertyName MutationMod -NotePropertyValue $variant.Parameters.MutationMod
            $rows.Add($measurement)
            ConvertTo-Json -InputObject $rows.ToArray() -Depth 6 | Set-Content -LiteralPath (Join-Path $Output 'measurements.json')
        }
    }
    ConvertTo-Json -InputObject $verified.ToArray() | Set-Content -LiteralPath (Join-Path $Output 'verified.json')
}
