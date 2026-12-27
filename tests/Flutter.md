# WI-027 Windows review

Run from D:\Project\SDKChecker in PowerShell 7 with the previously restored .NET 10 solution. The full suite needs Windows permission to create temporary junctions. No provider installation or external service is needed.

## Build and test

```powershell
dotnet build SDKChecker.slnx --no-restore -m:1 -p:BaseOutputPath=bin/WI027/ -p:UseSharedCompilation=false
if ($LASTEXITCODE) { throw 'Build failed' }
dotnet test SDKChecker.slnx --no-build --no-restore -m:1 -p:BaseOutputPath=bin/WI027/
if ($LASTEXITCODE) { throw 'Regression failed' }
pwsh -File work-items/Board.ps1 -Check
if ($LASTEXITCODE) { throw 'Board mismatch' }
```

Expect five projects, zero warnings or errors, 262 Core/Infrastructure and 28 Desktop tests passing, no skips and WI-027 in review pending owner approval. The new tests account for 16 Core/Infrastructure cases and one Desktop case.

## Inspect the fixtures

- [ScopedFvmAndStandaloneLinksSurviveRestart](SDKChecker.Tests/FlutterTests.cs) uses an exact nearest 3.22.2 pin over an ancestor pin and global 3.24.1 PATH. Expect two Flutter homes, two distinct bundled Dart 3.4.3 homes and standalone 3.3.0. Three links survive restart. The app owns a single declaration and one unverified lock selection. The hint-only sibling retains its standalone link. Expect zero process calls and zero disabled HTTP calls.
- UnverifiedSelectionNeverLinks checks absent, oversized and inconsistent metadata, beta, preview, flavors, mutable selection and bad JSON behind an unverified shim. Equal eligible homes stay ambiguous. A synthetic junction under .fvm stays excluded even for an explicit root or pin.
- RootLanguageControlsUpperBound checks the lower bound, supported range, uncertain upper rejection below language 3.9 and exclusion at 3.9. StableArchiveRequiresKnownRevisionAndChecksPairedDart uses synthetic Windows archive data. The simulated 3.40.0 with Dart 4.0.0 fails ^3.4.0. The newest allowed pair is 3.24.0 with Dart 3.5.0. Custom hashes yield unknown impact. A failed request retains the original timestamp.
- [RestoredFlutterCardsKeepPairAndSinglePubEvidence](SDKChecker.Desktop.Tests/FlutterCardsTests.cs) checks Projects, Dependencies, Installed and Updates after reopening SQLite. Expect visible declarations, selected pin, observed pair, channel and revision, allowed, incompatible and unknown owners, no stale reverse links and no preview. The shell layout test covers narrow and normal sizes. Interactive focus and dark-mode checks remain unverified.

## Read-only project discovery

Run in a fresh PowerShell process. This calls only project discovery with the normal recursive exclusions, no inventory, drives, pins or online checks.

```powershell
$ErrorActionPreference = 'Stop'
$bin = (Resolve-Path 'tests\SDKChecker.Tests\bin\WI027\Debug\net10.0').Path
foreach ($dll in 'SDKChecker.Core','SemanticVersioning','SDKChecker.Infrastructure') {
    [Reflection.Assembly]::LoadFrom("$bin\$dll.dll") | Out-Null
}
$roots = [string[]]@('D:\Project\SDKChecker', 'D:\Project\FactoryTwin', 'D:\Project\Character Creator\claude\character-creator')
$settings = [SDKChecker.Core.ScanSettings]::new($false, $roots, [string[]]@(), [string[]]@())
$discovery = [SDKChecker.Infrastructure.ProjectDiscovery]::new()
$found = $discovery.DiscoverAsync($settings, [SDKChecker.Core.ProjectResult[]]@(), [Progress[string]]::new(), [Threading.CancellationToken]::None).GetAwaiter().GetResult()
"Projects $($found.Projects.Count) · Skipped $($found.Skipped.Count)"
$found.Projects | Group-Object { if ($_.Dart.Flutter) { 'Flutter' } elseif ($_.Dart) { 'Dart' } elseif ($_.Python) { 'Python' } elseif ($_.Node) { 'Node' } else { [IO.Path]::GetExtension($_.ProjectPath) } } | Select-Object Count,Name
```

Expect 11 projects in the reviewed trees, five .NET, five Python, one Node.js, no Dart or Flutter and zero skips.

## Interpretation

Only conventional local Windows launchers, FLUTTER_ROOT, FLUTTER_HOME and up to 256 direct cache children under FVM_CACHE_PATH or the default user fvm/versions are considered. PATH shows launcher precedence. It cannot prove activation. An exact pin requires the matching FVM directory and cached version. It selects the current home. Advisory impact evaluates the proposed replacement against pub constraints and does not change the pin. Unsupported configuration, missing metadata and channel switches remain uncertain.

The [Dart reader](Dart.md) supplies the bounded YAML and workspace subset. An SDK dependency in dependencies or dev_dependencies triggers Flutter matching for the resolution group. Metadata and environment hints alone cannot establish ownership. Only stable Windows x64 archive triples are compared. Fixture versions and hashes simulate proposals. No live archive or installed-tool verification was performed.
