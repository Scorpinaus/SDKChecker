# WI-024 Windows review

Use PowerShell 7.6+ at `D:\Project\SDKChecker` with the restored .NET 10 solution. No Go installation is needed. The tests use temporary files and SQLite databases, injected environment and binary metadata, a rejecting process double and recorded HTTP responses. Run in a context that permits temporary Windows junction creation.

## Build, test and check the board

```powershell
dotnet build SDKChecker.slnx --no-restore -m:1 -p:BaseOutputPath=bin/WI024/
if ($LASTEXITCODE) { throw 'Check failed' }
dotnet test SDKChecker.slnx --no-build -m:1 -p:BaseOutputPath=bin/WI024/
if ($LASTEXITCODE) { throw 'Check failed' }
dotnet test SDKChecker.slnx --no-build -m:1 -p:BaseOutputPath=bin/WI024/ --filter 'FullyQualifiedName~GoTests|FullyQualifiedName~GoCardsTests|FullyQualifiedName~ShellTests'
if ($LASTEXITCODE) { throw 'Check failed' }
pwsh -File work-items/Board.ps1 -Check
if ($LASTEXITCODE) { throw 'Check failed' }
```

Expect five projects, zero warnings or errors, 225 Core/Infrastructure and 25 Desktop tests passing with no skips. The focused selection runs 16 Go cases plus two Desktop cases including hidden WPF layout. Expect 29 items with WI-024 in review before acceptance.

## Read only the three approved project trees

Run in a fresh PowerShell session after building. This calls recursive discovery directly with normal exclusions, no global inventory probes, no drives, no pins and no online checks.

```powershell
$ErrorActionPreference = 'Stop'
$bin = (Resolve-Path 'tests\SDKChecker.Tests\bin\WI024\Debug\net10.0').Path
foreach ($dll in 'SDKChecker.Core','SemanticVersioning','SDKChecker.Infrastructure') {
    [Reflection.Assembly]::LoadFrom("$bin\$dll.dll") | Out-Null
}
$roots = [string[]]@('D:\Project\SDKChecker', 'D:\Project\FactoryTwin', 'D:\Project\Character Creator\claude\character-creator')
$settings = [SDKChecker.Core.ScanSettings]::new($false, $roots, [string[]]@(), [string[]]@())
$discovery = [SDKChecker.Infrastructure.ProjectDiscovery]::new()
$found = $discovery.DiscoverAsync($settings, [SDKChecker.Core.ProjectResult[]]@(), [Progress[string]]::new(), [Threading.CancellationToken]::None).GetAwaiter().GetResult()
"Projects $($found.Projects.Count) · Skipped $($found.Skipped.Count)"
$found.Projects | Select-Object ProjectPath, @{n='Family';e={
    if ($_.Go) { 'Go' } elseif ($_.Gradle) { 'Gradle' } elseif ($_.Maven) { 'Maven' } elseif ($_.Java) { 'Java' } elseif ($_.Python) { 'Python' } elseif ($_.Node) { 'Node.js' } else { '.NET' }
}} | Format-Table -Wrap
$found.Skipped
```

Expect 11 projects here, with five .NET in SDKChecker, five Python in FactoryTwin, one Node.js in Character Creator, zero skipped locations and no Go owners.

## Inspect ordering and fixture results

In the same session run the following checks.

```powershell
'1.20rc2','1.20','1.21','1.21rc1','1.21.0','1.21.1' |
    Sort-Object { [SDKChecker.Core.GoVersion]::Order($_) }
[SDKChecker.Core.GoVersion]::Named('go1.22')
[SDKChecker.Core.GoVersion]::Named('go1.22.3')
```

Expect the six versions in the listed order. The language version go1.22 yields no toolchain name. The last call returns 1.22.3.

| Focused test | Expected evidence |
| --- | --- |
| [WorkspaceSwitchingAndEvidenceSurviveRestartWithoutProcesses](SDKChecker.Tests/GoTests.cs) | Local 1.21.9 fails workspace minimum 1.22.0. Auto stays unresolved until a matching go1.22.3 launcher and tree appear. Both modules and the workspace then infer that SDK. GOWORK=off returns module A to 1.21.9. Explicit known workspace and fixed toolchain select 1.22.3. Unknown workspace stays unresolved. Zero launches. |
| Go discovery and matching cases | Reject linked, escaping, oversized and unavailable metadata. Keep nested .NET projects and vendor listings. Reject vendor owners even when pinned. Distinguish the nearest workspace from explicit selection. Preserve candidates separately from links. Cancellation keeps the prior snapshot and stale owners lose reverse links. |
| AdvisoryChecksAreArchitectureScopedAndReuseOfflineTimestamps | Disabled and unsupported requests send nothing. Only the fixed Go URL reaches the fake HTTP handler. Latest stable amd64 is 1.22.4, permitted fixed version 1.22.3 and arm64 latest 1.23.0. Offline timestamps survive. Forged WinGet ownership enables neither preview nor execution. |
| [RestoredEvidenceAndIndependentImpactRemainAdvisory](SDKChecker.Desktop.Tests/GoCardsTests.cs) | After SQLite restart, Projects shows module and workspace rules plus inferred selection. Installed shows the fresh reverse link. Dependencies keeps checksum and vendor evidence unverified. Updates shows allowed, incompatible and unknown owners for 1.22.4. No preview button enabled. |
| [Hidden shell](SDKChecker.Desktop.Tests/ShellTests.cs) | Keyboard bindings and focus paths remain present. Lists with Go evidence fit the normal and small layouts. |

No interactive desktop review was performed. Visual dark-mode readability and live keyboard navigation remain manual review items. These commands do not launch an interactive application or acquire toolchains.
