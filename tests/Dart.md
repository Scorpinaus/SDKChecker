# WI-026 Windows review

Use PowerShell 7.6 or later at D:\Project\SDKChecker with the already restored .NET 10 solution. These checks require no Dart installation. The full suite uses temporary Windows junctions.

## Build and regression checks

```powershell
dotnet build SDKChecker.slnx --no-restore -m:1 -p:BaseOutputPath=bin/WI026/ -p:UseSharedCompilation=false
if ($LASTEXITCODE) { throw 'Build failed' }
dotnet test SDKChecker.slnx --no-build -m:1 -p:BaseOutputPath=bin/WI026/
if ($LASTEXITCODE) { throw 'Regression failed' }
dotnet test SDKChecker.slnx --no-build -m:1 -p:BaseOutputPath=bin/WI026/ --filter FullyQualifiedName~Dart
if ($LASTEXITCODE) { throw 'Dart checks failed' }
pwsh -File work-items/Board.ps1 -Check
if ($LASTEXITCODE) { throw 'Board mismatch' }
```

Expect five projects, zero warnings or errors, 246 Core/Infrastructure and 27 Desktop passing with no skips. The Dart filter selects 11 plus one. WI-026 should be in review pending approval.

## Inspect temporary fixtures

Compare [Dart tests](SDKChecker.Tests/DartTests.cs) and [restored cards](SDKChecker.Desktop.Tests/DartCardsTests.cs) against these outcomes.

- SharedResolutionAndLocalEvidenceSurviveRestart preserves three owners. Only the FVM bundle at 3.4.2 meets both constraints. Standalone 3.3.4 and 4.0.0 fail. Expect one shared lock, three declarations, one observed local mapping and two unverified mappings. Zero launch and HTTP calls, including cancellation.
- ShimShadowsEqualHomesAndMalformedMetadataIsRejected keeps two distinct eligible homes unresolved, excludes the dev build and rejects malformed architecture and version. Aliases collapse by canonical home. UnsafeOrIncompleteInputsStayUnresolved covers incomplete membership, exclusion, generated folders, oversized input and YAML expansion.
- FlutterOwnerCannotUseNewerStandaloneAndPeFallbackIsReadOnly leaves the bundle-only project unresolved. PubRules checks six cases including [zero-major caret behavior](https://pub.dev/documentation/pub_semver/latest/pub_semver/Version/nextBreaking.html).
- ArchiveIsStableStandaloneOnlyAndReusesOfflineTimestamp uses recorded VERSION and object metadata only. Expect two simulated requests for standalone x64, zero for bundled arm64, preserved offline timestamp and rejected execution.
- RestoredDartShowsOwnersAndSeparateEvidence shows declared, locked and observed values in Projects and Dependencies. Installed excludes stale owners. Updates shows allowed and excluded rules for one 3.5.0 proposal, an unknown rule and an excluded missing owner. No preview is available.

## Read-only discovery

Run in a fresh PowerShell process. This calls project discovery only, with no global inventory, fixed drives, pins, release checks or script execution.

```powershell
$ErrorActionPreference = 'Stop'
$bin = (Resolve-Path 'tests\SDKChecker.Tests\bin\WI026\Debug\net10.0').Path
foreach ($dll in 'SDKChecker.Core','SemanticVersioning','SDKChecker.Infrastructure') {
    [Reflection.Assembly]::LoadFrom("$bin\$dll.dll") | Out-Null
}
$roots = [string[]]@('D:\Project\SDKChecker', 'D:\Project\FactoryTwin', 'D:\Project\Character Creator\claude\character-creator')
$settings = [SDKChecker.Core.ScanSettings]::new($false, $roots, [string[]]@(), [string[]]@())
$discovery = [SDKChecker.Infrastructure.ProjectDiscovery]::new()
$found = $discovery.DiscoverAsync($settings, [SDKChecker.Core.ProjectResult[]]@(), [Progress[string]]::new(), [Threading.CancellationToken]::None).GetAwaiter().GetResult()
"Projects $($found.Projects.Count) · Skipped $($found.Skipped.Count)"
$found.Projects | Group-Object { if ($_.Dart) { 'Dart' } elseif ($_.Python) { 'Python' } elseif ($_.Node) { 'Node' } else { [IO.Path]::GetExtension($_.ProjectPath) } } | Select-Object Count,Name
```

Expect 11 projects with normal recursive exclusions, five .NET, five Python, one Node.js, no Dart and zero skips for the reviewed trees.

## Limits

SDK probes read metadata only. PATH uses a conventional launcher order and cannot prove shell activation. FVM identification uses known layouts or the configured cache, up to 256 direct children. No Flutter provider or manager execution. The bounded YAML reader supports literal block maps and workspace lists. Globs, nested workspace resolution, full YAML, prerelease constraints and pub solving are unsupported. The requested hypothetical 3.4.2 workspace tests range intersection only. Actual [pub workspaces](https://dart.dev/tools/pub/workspaces) require Dart 3.6 or later. Package configuration checks only standard relative roots under the owner against independently discovered pubspecs. All external or escaped mappings remain unverified. The latest stable archive cannot establish older alternatives. Interactive keyboard and dark-mode checks remain unverified.
