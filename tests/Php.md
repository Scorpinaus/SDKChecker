# WI-028 Windows review

Run from D:\Project\SDKChecker in PowerShell 7 with the existing restored .NET 10 solution. Use a Windows account able to create temporary directory junctions. The tests use disposable fixtures, a rejecting process double, local SQLite and recorded HTTP. No PHP installation or online check is required.

## Verification commands

```powershell
dotnet build SDKChecker.slnx --no-restore -m:1 -p:BaseOutputPath=bin/WI028/ -p:UseSharedCompilation=false
if ($LASTEXITCODE) { throw 'Build failed' }
dotnet test SDKChecker.slnx --no-build --no-restore -m:1 -p:BaseOutputPath=bin/WI028/ --filter FullyQualifiedName~Php
if ($LASTEXITCODE) { throw 'PHP checks failed' }
dotnet test SDKChecker.slnx --no-build --no-restore -m:1 -p:BaseOutputPath=bin/WI028/
if ($LASTEXITCODE) { throw 'Regression failed' }
pwsh -File work-items/Board.ps1 -Check
if ($LASTEXITCODE) { throw 'Board mismatch' }
```

Expect five projects, no warnings or errors, 21 focused Core/Infrastructure cases and one Desktop case. Expect 283 Core/Infrastructure and 29 Desktop passes overall, no skips, and WI-028 in review.

## Inspect the evidence

- In [InventoryAndScopedProjectsSurviveRestart](SDKChecker.Tests/PhpTests.cs), four observations collapse to two distinct 8.3.4 homes. PATH first is x64, second x86. The root requires ^8.3 and development PHP below 9. Both candidates remain unresolved. Platform 8.1 conflicts with the rule. The nested Herd request narrows the inferred choice to x86. Excluded and vendor sources are absent. Only safe extension names survive SQLite reload. The rejecting process and disabled HTTP counters stay at zero.
- PeImportsGiveIndependentThreadSafetyEvidence reads data-only PE headers. Expect TS, NTS and unknown for an unrelated major. A matching imported PHP core and a consistent embedded build ID supply separate evidence. A launcher or startup message supplies neither. Unknown compiler, preview builds, unsupported architecture or conflicting metadata cannot earn a recommendation.
- LinkedSiteMustPointToOwnerAndCannotOverrideConflict verifies the junction target without traversing the site link. A conflicting request leaves selection unresolved. BoundedOwnersAndWeakFallback checks scoped ancestors, duplicate keys, nested manifests, pins, malformed and oversized input. CoLocatedPythonVenvStillDetectedAndWrongPeRejected preserves the adjacent Python interpreter.
- SameBranchAbiOnlyAndOfflineCache accepts the recorded 8.3.9 NTS VS16 x64 patch. Other compiler, TS, architecture, preview and branch entries cannot win. An offline retry preserves the original timestamp. A simulated verified package cannot enable preview or execution.
- In [RestoredCardsDistinguishPlatformPathIsolationAndPatchImpact](SDKChecker.Desktop.Tests/PhpCardsTests.cs), inspect Projects for declarations, PATH, Herd isolation, candidate version and emulation. In Installed, expect INI declarations and DLL files with unknown loaded state. In Updates, expect 8.3.9 allowed for one owner and excluded for another with 8.3.6 permitted. Unresolved usage remains unknown. A missing owner can reject the proposal without gaining a link. Historic reverse links and preview actions are absent.

## Restricted read-only discovery

In a fresh PowerShell process, run only project discovery. This bypasses global installation and site probes, drives, pins, database writes and release checks.

```powershell
$ErrorActionPreference = 'Stop'
$bin = (Resolve-Path 'tests\SDKChecker.Tests\bin\WI028\Debug\net10.0').Path
foreach ($dll in 'SDKChecker.Core','SemanticVersioning','SDKChecker.Infrastructure') {
    [Reflection.Assembly]::LoadFrom("$bin\$dll.dll") | Out-Null
}
$roots = [string[]]@('D:\Project\SDKChecker', 'D:\Project\FactoryTwin', 'D:\Project\Character Creator\claude\character-creator')
$settings = [SDKChecker.Core.ScanSettings]::new($false, $roots, [string[]]@(), [string[]]@())
$discovery = [SDKChecker.Infrastructure.ProjectDiscovery]::new()
$found = $discovery.DiscoverAsync($settings, [SDKChecker.Core.ProjectResult[]]@(), [Progress[string]]::new(), [Threading.CancellationToken]::None).GetAwaiter().GetResult()
"Projects $($found.Projects.Count) · Skipped $($found.Skipped.Count) · Local interpreters $($found.LocalInstallations.Count)"
$found.Projects | Group-Object { if ($_.Php) { 'PHP' } elseif ($_.Python) { 'Python' } elseif ($_.Node) { 'Node' } else { [IO.Path]::GetExtension($_.ProjectPath) } } | Select-Object Count,Name
```

Expect 11 projects, five .NET, five Python and one Node.js, one local interpreter, no PHP projects and no skips in the reviewed trees. Interactive keyboard, focus and dark-mode checks remain unverified. No interactive refresh is needed for this review.

## Limits and sources

- Configure semicolon-separated absolute extracted directories in Settings. The Windows detector also considers C:\php, absolute PATH and up to 256 php* version directories under %USERPROFILE%\.config\herd\bin. [Herd for Windows](https://herd.laravel.com/windows/) and [Windows layout reports](https://github.com/beyondcode/herd-community/issues/991) inform the fixtures. The nearest literal top-level php in [herd.yml](https://github.com/beyondcode/herd-community/issues/1479) is a request. Isolation support requires a same-name Sites link to the exact owner plus a matching .test file under [config/valet/Nginx](https://github.com/beyondcode/herd-community/issues/848) with a first-line [isolation marker](https://helgesver.re/articles/herd-isolate-php-in-terminal). That marker is a fixture assumption on Windows. Parked sites, aliases and custom domains remain unverified. No web runtime or actual activation is inferred.
- Read only local php.ini and php-cli.ini by the executable, with a 256 KiB limit. PHPRC and PHP_INI_SCAN_DIR are presence hints. Ignore external paths, substitutions and arbitrary values. Check up to 512 adjacent ext/php_*.dll filenames. [INI search](https://www.php.net/manual/en/configuration.file.php) and [Zend build tags](https://github.com/php/php-src/blob/PHP-8.3/Zend/zend_build.h) describe separate configuration and binary evidence.
- Bounded composer.json reading covers [numeric, caret and intersected PHP constraints](https://getcomposer.org/doc/articles/versions.md), require-dev, ext-* and [platform emulation](https://getcomposer.org/doc/06-config.md#platform). Disjunctions and unsupported syntax stay uncertain. Source-only groups are weak. No package resolution, plugin evaluation or Composer inventory.
- The [Windows release index](https://downloads.php.net/~windows/releases/) supplies only listed stable ZIP names for the same branch, compiler, architecture and thread safety. Missing compatible alternatives stay unknown. The [lifecycle table](https://www.php.net/supported-versions.php) covers 8.2–8.5 as reviewed in December 2026. New branches need review. No live release check or installed-tool validation was performed.
