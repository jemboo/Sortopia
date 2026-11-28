param([Parameter(Mandatory)][string]$BuildRoot, [Parameter(Mandatory)][string]$Runs, [Parameter(Mandatory)][string]$Fixtures,
      [int[]]$Widths = @(24,32,64), [int[]]$Populations = @(1024,2048),
      [string[]]$Builds = @('baseline','optimized'), [int]$Repetitions = 2,
      [string[]]$IdenticalFileBuilds = @())
$ErrorActionPreference = 'Stop'
$BuildRoot = (Resolve-Path -LiteralPath $BuildRoot).Path
$Runs = (Resolve-Path -LiteralPath $Runs).Path
$Fixtures = (Resolve-Path -LiteralPath $Fixtures).Path
$rows = @(Get-Content -LiteralPath (Join-Path $Runs 'measurements.json') -Raw | ConvertFrom-Json)
$resumes = @(Get-Content -LiteralPath (Join-Path $Runs 'resumes.json') -Raw | ConvertFrom-Json)
$workloads = $Widths.Count * $Populations.Count
$resumePaths = $Builds.Count * ($Builds.Count + 1) / 2
if ($rows.Count -ne $workloads * $Builds.Count * $Repetitions -or $resumes.Count -ne $workloads * $resumePaths) { throw 'The requested benchmark matrix is incomplete.' }
function Json($value) { ConvertTo-Json -InputObject $value -Depth 15 -Compress }
function Identity($row) {
    Json ([ordered]@{ InputId=$row.InputId; InputHash=$row.InputHash; Snapshots=$row.SemanticSnapshots
        Details=$row.Details; Population=$row.PopulationHistory
        Summaries=@($row.Files | Where-Object { $_.Path.Contains('SorterPoolSummarySet') }) })
}
$fileCount = 0
function CheckFiles($row, $directory) {
    foreach ($file in $row.Files) {
        $path = Join-Path $directory $file.Path
        if (($null -ne $file.Bytes -and (Get-Item -LiteralPath $path).Length -ne $file.Bytes) -or (Get-FileHash -LiteralPath $path).Hash -cne $file.Hash) {
            throw "File changed: $path"
        }
        $script:fileCount++
    }
}
foreach ($width in $Widths) {
    $fixture = Get-Content -LiteralPath (Join-Path $Fixtures "cc-$width/measurement.json") -Raw | ConvertFrom-Json
    CheckFiles $fixture (Join-Path $Fixtures "cc-$width")
    foreach ($population in $Populations) {
        $case = @($rows | Where-Object { $_.Width -eq $width -and $_.MembersPerPool -eq $population })
        if ($case.Count -ne $Builds.Count * $Repetitions) { throw "Incomplete case: $width/$population" }
        $anchor = $case | Where-Object { $_.Build -eq $Builds[0] -and $_.Round -eq 1 }
        $expected = Identity $anchor
        foreach ($row in $case) {
            if ((Identity $row) -cne $expected) { throw 'Primary identity differs.' }
            if ($row.InputId -cne $fixture.InputId -or $row.InputHash -cne $fixture.InputHash) { throw 'Fixture identity differs.' }
            foreach ($generation in $row.PopulationHistory) {
                if ($generation.Members.Count -ne 2 -or @($generation.Members | Where-Object { $_ -ne $population }).Count -ne 0) { throw 'Population size differs from the requested workload.' }
            }
            CheckFiles $row $row.Directory
        }
        foreach ($build in $Builds) {
            $repeat = @($case | Where-Object Build -eq $build)
            if ($repeat.Count -ne $Repetitions) { throw 'Missing build repetitions.' }
            foreach ($row in $repeat | Select-Object -Skip 1) {
                if ((Json $repeat[0].Files) -cne (Json $row.Files)) { throw 'Repeated complete files differ.' }
            }
        }
        if ($IdenticalFileBuilds.Count -gt 1) {
            $reference = $case | Where-Object { $_.Build -eq $IdenticalFileBuilds[0] -and $_.Round -eq 1 }
            foreach ($build in $IdenticalFileBuilds | Select-Object -Skip 1) {
                $comparison = $case | Where-Object { $_.Build -eq $build -and $_.Round -eq 1 }
                if ((Json $reference.Files) -cne (Json $comparison.Files)) { throw 'Complete files changed between the specified builds.' }
            }
        }
        $resumeCase = @($resumes | Where-Object { $_.Width -eq $width -and $_.MembersPerPool -eq $population })
        if ($resumeCase.Count -ne $resumePaths) { throw 'Missing native or legacy resume.' }
        $resumeIdentity = Identity $resumeCase[0]
        foreach ($row in $resumeCase) {
            if ((Identity $row) -cne $resumeIdentity) { throw 'Native/legacy resume differs.' }
            $expectedSnapshots = @($anchor.SemanticSnapshots | Where-Object Generation -ge $row.ResumeGeneration)
            if ((Json $row.SemanticSnapshots) -cne (Json $expectedSnapshots)) { throw 'Resumed trajectory differs from uninterrupted evolution.' }
            $sameBuild = $case | Where-Object { $_.Build -eq $row.Build -and $_.Round -eq 1 }
            foreach ($file in $row.Files) {
                if ((Json $file) -cne (Json ($sameBuild.Files | Where-Object Path -eq $file.Path))) { throw 'Resumed complete checkpoint/summary file differs.' }
            }
            CheckFiles $row $row.Directory
        }
    }
}
$buildFiles = [ordered]@{}
foreach ($build in $Builds) {
    $manifest = @(Get-Content -LiteralPath (Join-Path $BuildRoot "$build-harness-files.json") -Raw | ConvertFrom-Json)
    foreach ($file in $manifest) {
        $path = Join-Path $BuildRoot "$build-harness/bin/Release/net10.0/$($file.Path)"
        if ((Get-FileHash -LiteralPath $path).Hash -cne $file.Hash) { throw "Benchmark build changed: $path" }
    }
    $buildFiles[$build] = $manifest.Count
}
$report = [ordered]@{ PrimaryRuns=$rows.Count; FreshProcessResumeRuns=$resumes.Count; Workloads=$workloads
    SavedFilesRehashed=$fileCount; FixtureIdentitiesVerified=$Widths.Count; EveryPoolRetainedRequestedMemberCount=$true
    SemanticCheckpointsMatch=$true; SummaryFilesByteIdentical=$true; ReconstructedDetailMatches=$true
    NativeAndLegacyResumeMatchUninterrupted=$true; ResumedFilesMatchUninterruptedBuild=$true
    IdenticalFileBuilds=$IdenticalFileBuilds; FrozenHarnessFiles=$buildFiles }
$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $BuildRoot 'final-verification.json')
$report | ConvertTo-Json -Depth 8
