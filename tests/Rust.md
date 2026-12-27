# WI-023 Windows review

Use PowerShell 7.6+ in `D:\Project\SDKChecker` with the restored .NET 10 solution. These checks require no Rust installation. The full suite needs permission to create temporary Windows junctions. Use a fresh process for the discovery commands so assembly locks end with that session.

## Rebuild and verify

```powershell
dotnet build SDKChecker.slnx --no-restore -m:1 -p:BaseOutputPath=bin/WI023Review/ -p:UseSharedCompilation=false
if ($LASTEXITCODE) { throw 'Build failed' }
dotnet test SDKChecker.slnx --no-build -m:1 -p:BaseOutputPath=bin/WI023Review/
if ($LASTEXITCODE) { throw 'Suite failed' }
dotnet test SDKChecker.slnx --no-build -m:1 -p:BaseOutputPath=bin/WI023Review/ --filter FullyQualifiedName~Rust
if ($LASTEXITCODE) { throw 'Rust tests failed' }
pwsh -File work-items/Board.ps1 -Check
if ($LASTEXITCODE) { throw 'Board mismatch' }
```

Expect five projects, zero warnings or errors, 235 Core/Infrastructure plus 26 Desktop tests passing with zero skips. The Rust filter runs ten plus one. Expect WI-023 in review before approval.

## Review the fixture outcomes

```powershell
dotnet test SDKChecker.slnx --no-build -m:1 -p:BaseOutputPath=bin/WI023Review/ --filter FullyQualifiedName~Rust --logger "console;verbosity=detailed"
```

Check each named test against [the temporary fixtures](SDKChecker.Tests/RustTests.cs) and [restored cards](SDKChecker.Desktop.Tests/RustCardsTests.cs).

- **WorkspaceOverridesLocksAndMinimumSurviveRestart** reads a two-member workspace. The nearer 1.77.0 file beats the parent override. Two crates.io lock rows survive reload, one inside the rule and one outside. RUSTUP_TOOLCHAIN 1.74.0 falls below 1.75. A same-directory override wins a tie. Stable without an observed stable home stays unresolved. Expect zero process and HTTP calls.
- **ProxiesAliasesHostsMalformedMetadataAndCancellation** keeps equal releases on distinct hosts, collapses aliases and rejects mismatches. Missing reliable metadata leaves the compiler version unknown. **BoundariesExclusionsAndAmbiguity** keeps a parent file out of scope and excludes generated, registry and oversized inputs. Stale candidates disappear from reverse lookup.
- **DatedFileNeedsBothBinariesAndNeverAdvances** selects only the dated home, rejects mismatched Cargo architecture and refuses a fabricated update. **CargoRules** checks five simple constraints. **RecordedStableOnlyAndOfflineReuse** checks the fixed stable URL with an injected HTTP handler, dated-channel exclusion and the original cache timestamp on failure.
- **RestoredOwnersShareOneAdvisoryProposal** checks Projects, Installed, Dependencies and Updates after SQLite restart. Expect separate allowed, incompatible and unknown owners for 1.78.0, an incompatible missing owner, unverified locks and no preview. No interactive window or real update is needed.

## Read only the three approved trees

```powershell
$ErrorActionPreference = 'Stop'
$bin = (Resolve-Path 'tests\SDKChecker.Tests\bin\WI023Review\Debug\net10.0').Path
foreach ($dll in 'SDKChecker.Core','SemanticVersioning','SDKChecker.Infrastructure') {
    [Reflection.Assembly]::LoadFrom("$bin\$dll.dll") | Out-Null
}
$roots = [string[]]@('D:\Project\SDKChecker', 'D:\Project\FactoryTwin', 'D:\Project\Character Creator\claude\character-creator')
$settings = [SDKChecker.Core.ScanSettings]::new($false, $roots, [string[]]@(), [string[]]@())
$discovery = [SDKChecker.Infrastructure.ProjectDiscovery]::new()
$found = $discovery.DiscoverAsync($settings, [SDKChecker.Core.ProjectResult[]]@(), [Progress[string]]::new(), [Threading.CancellationToken]::None).GetAwaiter().GetResult()
"Projects $($found.Projects.Count) · Skipped $($found.Skipped.Count)"
$found.Projects | Select-Object ProjectPath, @{n='Family';e={
    if ($_.Rust) { 'Rust' } elseif ($_.Go) { 'Go' } elseif ($_.Gradle) { 'Gradle' } elseif ($_.Maven) { 'Maven' } elseif ($_.Java) { 'Java' } elseif ($_.Python) { 'Python' } elseif ($_.Node) { 'Node.js' } else { '.NET' }
}} | Format-Table -Wrap
$found.Skipped
```

Expect 11 projects in the reviewed trees, five .NET, five Python and one Node.js. Zero skipped locations and no Cargo manifests were observed. Discovery runs recursively with normal exclusions and no fixed drive enumeration, global inventory, pins, update requests or project execution.

## Limits

Literal TOML subset only. Review unsupported syntax manually. Workspace membership uses scanned manifests, literal paths and whole-segment wildcards. No external path expansion, automatic path-dependency membership, complete Cargo graph or registry cache inspection. Source categories redact private URLs. Lock rows indicate possible selections, never installation. Unknown hosts, incomplete homes and ambiguous evidence do not establish links. The feed only establishes the latest stable compiler for a supported host. It cannot establish an older alternative, component availability or build compatibility. Actual CLI selection, interactive keyboard navigation and dark-mode readability remain unverified.
