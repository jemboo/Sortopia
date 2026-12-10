param(
    [Parameter(Mandatory)][string]$Baseline,
    [Parameter(Mandatory)][string]$Candidate,
    [Parameter(Mandatory)][string]$Fixture,
    [Parameter(Mandatory)][string]$WorkItem,
    [Parameter(Mandatory)][string]$Output,
    [int]$Workers = 8,
    [int]$Generations = 20,
    [int]$Repetitions = 3
)
$ErrorActionPreference = 'Stop'
if ($Workers -lt 1 -or $Generations -lt 4 -or $Repetitions -lt 1) { throw 'Use positive workers/repetitions and at least four generations.' }
$Baseline = (Resolve-Path -LiteralPath $Baseline).Path
$Candidate = (Resolve-Path -LiteralPath $Candidate).Path
$Fixture = (Resolve-Path -LiteralPath $Fixture).Path
$Output = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw 'Use a fresh output directory.' }
New-Item -ItemType Directory -Path $Output | Out-Null
$builds = @{ baseline = $Baseline; candidate = $Candidate }
$dotnet = (Get-Command dotnet).Source
$measurements = [Collections.Generic.List[object]]::new()
$verified = [Collections.Generic.List[object]]::new()

function Run-Case([string]$build, [string]$family, [string]$mode, [int]$workerCount, [string]$label, [string]$checkpoint = '') {
    $destination = Join-Path $Output "$family-$label-$build.json"
    Write-Output "Starting $family $label $build ($workerCount workers)" | Out-Host
    $start = [Diagnostics.ProcessStartInfo]::new($dotnet)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($arg in @((Join-Path $builds[$build] 'ToroidalStagesBenchmark.dll'), $mode, $family, $Fixture, $WorkItem, $Generations, $workerCount, $destination)) {
        $start.ArgumentList.Add([string]$arg)
    }
    if ($checkpoint) { $start.ArgumentList.Add($checkpoint) }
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

function Assert-Result($expected, $actual) {
    if ($actual.Snapshot -cne $expected.Snapshot -or $actual.Summary -cne $expected.Summary) { throw 'Final snapshot or summary differs.' }
    if ($actual.Frames.Count) {
        $tail = @($expected.Frames | Where-Object { $_.Generation -ge $actual.StartGeneration })
        if ((ConvertTo-Json -InputObject $tail -Depth 5 -Compress) -cne (ConvertTo-Json -InputObject @($actual.Frames) -Depth 5 -Compress)) {
            throw 'Per-generation state, genealogy, saved snapshot or summary differs.'
        }
    }
}

foreach ($family in @('scan', 'diffuse', 'standard')) {
    $expected = Run-Case baseline $family verify $Workers 'verify'
    $actual = Run-Case candidate $family verify $Workers 'verify'
    Assert-Result $expected $actual
    $verified.Add([pscustomobject]@{ Family = $family; Check = 'Every generation'; Workers = $Workers; Frames = $actual.Frames.Count })
    # Fresh processes resume both pre-change and newly saved payloads. One-worker
    # restarts also check independence from the original parallel worker count.
    foreach ($origin in @('baseline', 'candidate')) {
        foreach ($kind in @('permanent', 'temporary')) {
            $checkpoint = Join-Path $Output "$family-verify-$origin.json.$kind.msgpack"
            $workerCount = if ($origin -eq 'candidate') { 1 } else { $Workers }
            $resumed = Run-Case candidate $family resume $workerCount "resume-$origin-$kind" $checkpoint
            Assert-Result $expected $resumed
            $verified.Add([pscustomobject]@{ Family = $family; Check = "Resume $origin $kind"; Workers = $workerCount; Frames = $resumed.Frames.Count })
        }
    }
    ConvertTo-Json -InputObject $verified.ToArray() -Depth 6 | Set-Content -LiteralPath (Join-Path $Output 'verified.json')
    for ($round = 1; $round -le $Repetitions; $round++) {
        $order = if ($round % 2) { @('baseline', 'candidate') } else { @('candidate', 'baseline') }
        foreach ($build in $order) {
            $row = Run-Case $build $family measure $Workers "round-$round"
            Assert-Result $expected $row
            $row | Add-Member Build $build
            $row | Add-Member Round $round
            $measurements.Add($row)
            ConvertTo-Json -InputObject $measurements.ToArray() -Depth 6 | Set-Content -LiteralPath (Join-Path $Output 'measurements.json')
        }
    }
}
