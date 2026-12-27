# WI-029 Windows review

Run in PowerShell 7 from D:\Project\SDKChecker with the existing restored solution and permission to create temporary directory junctions. Tests use temporary locations, synthetic data, recorded HTTP and SQLite. No live provider check is needed.

## Verification

```powershell
dotnet build SDKChecker.slnx --no-restore -m:1 -p:BaseOutputPath=bin/WI029/ -p:UseSharedCompilation=false
if ($LASTEXITCODE) { throw 'Build failed' }
dotnet test SDKChecker.slnx --no-build --no-restore -m:1 -p:BaseOutputPath=bin/WI029/ --filter FullyQualifiedName~Composer
if ($LASTEXITCODE) { throw 'Composer checks failed' }
dotnet test SDKChecker.slnx --no-build --no-restore -m:1 -p:BaseOutputPath=bin/WI029/
if ($LASTEXITCODE) { throw 'Regression failed' }
pwsh -File work-items/Board.ps1 -Check
if ($LASTEXITCODE) { throw 'Board mismatch' }
```

Expect five built projects with no warnings or errors. Expect 21 Core/Infrastructure and one Desktop Composer case. Full totals are 304 Core/Infrastructure and 30 Desktop, zero failures and skips. The board should show WI-029 in review.

## Inspect the results

- [SetupAliasesAndPathOrder](SDKChecker.Tests/ComposerTests.cs) keeps a first unknown executable and a separate arbitrary script. Both recognized launchers share a shadowed archive. Equal-version archives in different locations stay separate. COMPOSER_HOME supplies no installation. The junction case collapses a directory alias and refuses linked vendor metadata.
- ScopedOwnerAndArchiveSurviveReload expects two PHP owners and one adjacent Node project. One synthetic local PHAR matches 2.7.1. The nested unknown archive stays unversioned. Only the first owner earns a Composer link. The rejecting process and HTTP counters remain zero. Scripts, credentials, private URLs and the lock's plugin API version supply no CLI evidence. Cancellation preserves the last snapshot and a partial scan removes stale reverse links.
- MetadataCompleteness distinguishes absent or malformed metadata, a complete empty list, a matching v1 observation and a v2 discrepancy. The locked 1.2.0 against observed 1.1.0 is a conflict. Removing vendor evidence yields unverified. A missing dev package needs explicit dev mode. Virtual names, branch aliases, custom resolution and unsupported constraints remain uncertain. Check exclusions and the oversized lock and PHAR cases.
- RecordedStableImpactAndOfflineReuse simulates 3.0.0 excluded by ^2.6 and a permitted 2.9.0 with compatible observed PHP. Emulated PHP cannot satisfy a real minimum. Absent PHP, unsupported rules or unresolved API compatibility cannot yield a positive recommendation. The independent LTS sample selects 2.2.34. Offline retry preserves the timestamp. Even a simulated verified target cannot enable preview or execution.
- [ReloadPreservesBothMatchesAndIndividualImpact](SDKChecker.Desktop.Tests/ComposerCardsTests.cs) inspects Projects, Dependencies, Installed and Updates after SQLite reload. Expect separate PHP and Composer confidence, 8.1 emulation discrepancy, package evidence, first PATH launcher and unknown launcher PHP. The 3.0.0 proposal shows allowed, incompatible and unknown cases. A missing candidate can reject the proposal. Stale owners have no reverse links. All cards remain advisory. Keyboard, focus and dark-mode review remain unverified.

## Restricted read-only discovery

Use a fresh PowerShell process. This runs recursive project discovery only, with no global detectors, fixed-drive enumeration, pins, release checks or database writes.

```powershell
$ErrorActionPreference = 'Stop'
$bin = (Resolve-Path 'tests\SDKChecker.Tests\bin\WI029\Debug\net10.0').Path
foreach ($dll in 'SDKChecker.Core','SemanticVersioning','SDKChecker.Infrastructure') {
    [Reflection.Assembly]::LoadFrom("$bin\$dll.dll") | Out-Null
}
$roots = [string[]]@('D:\Project\SDKChecker', 'D:\Project\FactoryTwin', 'D:\Project\Character Creator\claude\character-creator')
$settings = [SDKChecker.Core.ScanSettings]::new($false, $roots, [string[]]@(), [string[]]@())
$discovery = [SDKChecker.Infrastructure.ProjectDiscovery]::new()
$found = $discovery.DiscoverAsync($settings, [SDKChecker.Core.ProjectResult[]]@(), [Progress[string]]::new(), [Threading.CancellationToken]::None).GetAwaiter().GetResult()
"Projects $($found.Projects.Count) · Skipped $($found.Skipped.Count) · Local installations $($found.LocalInstallations.Count)"
$found.Projects | Group-Object { if ($_.Php) { 'PHP' } elseif ($_.Python) { 'Python' } elseif ($_.Node) { 'Node' } else { [IO.Path]::GetExtension($_.ProjectPath) } } | Select-Object Count,Name
$found.LocalInstallations | Group-Object { $_.Id.TechnologyId } | Select-Object Count,Name
```

Expect 11 projects across the reviewed folders, five .NET, five Python and one Node.js. One local Python interpreter, no PHP or Composer evidence and zero skips were observed.

## Scope and sources

- [Windows installation](https://getcomposer.org/doc/00-intro.md#installation-windows) informs the literal batch pattern. Inspect up to 512 PATH entries in order, checking .com, .exe, .bat, .cmd and .ps1. This models ordering only. Shell aliases, customized PATHEXT and PHP activation are unknown. ProgramData and LocalAppData ComposerSetup\bin layouts are fixture assumptions. Only a literal adjacent-PHAR batch form with optional echo-off is recognized within 4 KiB. Local composer.phar files are inventoried separately and scoped to the adjacent owner for matching.
- [Published SHA-256 metadata](https://getcomposer.org/download/) supplies the [offline snapshot](../src/SDKChecker.Infrastructure/Composer/StableDigests.cs) of 118 stable releases. The hash reader is limited to 8 MiB. Unknown, repackaged and newer unlisted archives stay unversioned until the table is reviewed. No archive downloads or execution.
- [Version rules](https://getcomposer.org/doc/articles/versions.md), [platform packages](https://getcomposer.org/doc/articles/composer-platform-dependencies.md) and [platform overrides](https://getcomposer.org/doc/06-config.md#platform) inform the exact, numeric, caret and tilde subset. Only explicit require.composer can support CLI inference. Plugin and runtime API requirements have no assumed release mapping. [Locks](https://getcomposer.org/doc/01-basic-usage.md) and [installed metadata](https://github.com/composer/composer/blob/main/src/Composer/Repository/FilesystemRepository.php) are read beside a known 256 KiB manifest. Limit each metadata file to 4 MiB and 10,000 packages. Skip linked, excluded and offline files. Never follow custom vendor directories, evaluate plugins or load installed.php.
- Manual, disabled-by-default [release metadata](https://getcomposer.org/versions) checks use the stable list and min-php. Treat 2.2.x as LTS and other identified versions as mainline. Compatible alternatives require evidence in the feed. Never send package identifiers or local details. Review [self-update ownership](https://getcomposer.org/doc/03-cli.md#self-update-selfupdate) separately. Package changes can rewrite locks and execute scripts or plugins.
