#Requires -Version 7.6
$ErrorActionPreference = 'Stop'
$bin = Join-Path $PSScriptRoot '../src/SDKChecker.Infrastructure/bin/Debug/net10.0'
Add-Type -Path "$bin/SDKChecker.Core.dll"
Add-Type -Path "$bin/SDKChecker.Infrastructure.dll"
$registry = [SDKChecker.Infrastructure.DotNet.DotNetDiscovery]::CreateRegistry()
$rows = [Collections.Generic.List[SDKChecker.Core.InstallationObservation]]::new()
foreach ($id in 'dotnet-sdk','dotnet-runtime') {
    $task = $registry.Find($id).Detector.DetectAsync('windows', [Threading.CancellationToken]::None)
    $rows.AddRange($task.GetAwaiter().GetResult())
}
$inventory = [SDKChecker.Core.Inventory]::FromObservations($rows)
foreach ($installation in $inventory) {
    $row = $installation.Evidence[0]
    "$($row.Architecture) $($row.ComponentName) $($row.Version) [$($installation.Id.CanonicalLocation)]"
}

# Always include the active CLI, even if the detector missed it.
$hosts = @((Get-Command dotnet.exe -CommandType Application).Source)
$hosts += $rows | ForEach-Object { $_.Source -replace ' --list-(sdks|runtimes)$','' }
foreach ($exe in $hosts | Sort-Object -Unique) {
    foreach ($option in '--list-sdks','--list-runtimes') {
        $expected = @(& $exe $option)
        if ($LASTEXITCODE) { throw "$exe $option failed" }
        $actual = @(foreach ($row in $rows) {
            if ($row.Source -ne "$exe $option") { continue }
            $prefix = if ($option -eq '--list-runtimes') { "$($row.ComponentName) " } else { '' }
            "$prefix$($row.Version) [$(Split-Path -Parent $row.ObservedLocation)]"
        })
        if (Compare-Object $expected $actual -CaseSensitive) {
            throw "Mismatch for $exe $option. Expected [$expected], observed [$actual]"
        }
        "Matched $exe $option ($($actual.Count))"
    }
}
