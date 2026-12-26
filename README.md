# SDKChecker

Personal Windows utility for tracking development tools, project dependencies and available updates.

See the [Windows capability matrix](CAPABILITIES.md) for current support, planned providers and update limits.

## Build and test

Use Windows with the .NET 10 SDK and access to NuGet.org for the first restore.
Run these commands from the repository root.

```powershell
dotnet restore SDKChecker.slnx
dotnet build SDKChecker.slnx --no-restore
dotnet test SDKChecker.slnx --no-build
```

Run `dotnet run --project src/SDKChecker.Desktop` to open the desktop shell.
Use Ctrl+Tab and Ctrl+Shift+Tab to cycle through the six tabs.
Review Settings before pressing F5. On a fresh installation Refresh includes
all ready fixed drives. Startup only restores saved data. Clear roots turns
off fixed drives and removes custom roots while retaining exclusions and pins.
Use Add folder for individual roots, including removable and network drives.
Pin individual pyproject.toml, requirements.txt, package.json or .NET project files in Projects or Settings. Save settings or
press Refresh to remember those choices. Esc cancels a scan.

Discovery walks nested folders, deduplicates full Windows paths ignoring case,
and skips linked and offline entries, build outputs, dependency trees and
VCS metadata. Explicit exclusions apply even to pins. The nearest global.json
up to the outermost selected root supplies SDK requirements. A pin outside
the roots uses its own directory. No project code runs. See Dashboard for
skipped locations. Unscanned projects retain their historical evidence as
stale entries. Only freshly matched projects appear under Installed.
See the [desktop verification guide](tests/Desktop.md) for isolated fixtures.

## Dependencies

Refresh a selected folder and open Dependencies. Filter by project path, package,
framework or status. Each card belongs to one project. A dash means no evidence
for that field. Older snapshots need a refresh. Stale cards retain historical data.
See the [WI-011 manual checks](tests/Dependencies.md) for isolated examples.

- **Declared** comes from literal PackageReference versions, package.json dependency,
  development, peer and optional entries, requirements.txt or simple quoted arrays
  under pyproject.toml [project]. No imports, build evaluation or requirement includes.
- **Locked** comes from packages.lock.json, top-level npm package-lock.json or
  npm-shrinkwrap.json entries and exact requirements-lock.txt pins. Folder discovery
  also recognizes standalone packages.lock.json, package-lock.json and requirements-lock.txt.
  A shared .NET folder uses project-specific lockfiles. Restore selections from
  obj/project.assets.json appear in evidence. No shared NuGet cache is searched.
- **Observed** means matching package metadata in a project-local .nuget/packages
  path for a restore selection, node_modules package.json, or one adjacent Windows
  .venv or venv Lib/site-packages distribution METADATA. This cannot prove a working
  installation or which version actually runs.
- **Missing** applies to local absence only. It needs a sole configured project cache,
  a required non-workspace npm dependency absent from an existing local tree, or
  a required Python distribution absent from a readable local metadata listing.
  **Unverified** includes lock-only data without installation evidence.
  **Conflicting** flags differing selections or observations and supported constraint
  mismatches. Checks cover simple numeric Python comparisons, NuGet minimums and
  bracketed exact pins, and supported npm semantic ranges. Multiple .NET target
  selections are aggregated without a cross-target conflict verdict.

Framework hints include .NET targets, framework references, WPF, Windows Forms,
the Web SDK and selected package names. Analysis is intentionally local. No
hoisting resolution, Yarn or pnpm lock parsing, full TOML or PEP 508 grammar,
or dynamic versions. Metadata reads skip links,
offline entries and exclusions, with an 8 MB file and 4,096 package limit per project.

## Updates

Online checks default to off. In Settings, enable **Check stable releases online on Refresh**
to query official tool feeds for detected .NET SDKs and runtimes, Node.js and Python.
For dependencies, explicitly approve public identifiers, for example
`nuget:xunit, npm:react, pypi:flask`. Use the normalized Python name. This approval applies
across projects. Leave any name also used privately off the list. Scoped npm packages,
local or external npm references, observed private npm packages and undeclared packages
are skipped. No manifest, path, installed version or constraint is sent. Only manual
Refresh performs lookups. Save settings and startup stay local.

**Updates** compares observations with the latest stable release and the highest stable
version allowed by supported rules. Incompatible means the observation or newest stable
release violates a rule. A compatible update may still exist. Prerelease observations
are labeled separately. Missing observations, unsupported rules and versions ahead of the
feed leave status unknown. Locks alone never supply the observed version. Disabled or failed
checks reuse available metadata with its original successful check time. Results are advisory.

NuGet supports numeric minimums, exact pins and intervals, npm uses semantic ranges,
and PyPI supports numeric comparisons and compatible release clauses. Linked SDK and
Node.js installations use discovered rules. The .NET index exposes channel heads only,
so an older SDK feature band may have no visible candidate. Runtime comparisons use
the .NET runtime channel version. Python interpreter comparisons use the official
downloads list. No interpreter, platform, ABI or dependency graph compatibility is inferred.
See [WI-012 fixtures and Windows review](tests/Versions.md).

### Reverse lookup and update impact

**Installed** lists matching projects by environment, technology and canonical location.
**Projects** shows the same evidence. A confirmed Python match means an explicit
`python.defaultInterpreterPath` in project-local `.vscode/settings.json` points at a
verified adjacent `.venv` or `venv` Scripts/python.exe by absolute path or
`${workspaceFolder}`. This confirms the configured VS Code default only. Active use
is unverified. A unique version match or adjacent interpreter remains inferred.
Unresolved candidates appear separately. Projects without candidates remain in
Projects. Stale results never count toward current impact.

**Updates** groups the latest stable proposal by installation or by package source,
name and release, keeping unchecked metadata separate. Each project's constraint is
checked independently of the observed version. For example, a missing package can
still have a declaration excluding the release. The version status also considers
the current installation. An allowed rule gives no guarantee about runtime behavior.
Interpreter compatibility, unsupported rules and missing metadata remain unknown.
After upgrading from earlier snapshots, refresh to populate impact. See the
[WI-013 Windows review](tests/Impact.md) for offline fixtures and expected results.

### Update confirmation

The normal workspace supplies no verified WinGet ownership records. Installation
cards point to manual checks and project packages remain advisory. The
[Debug simulation](tests/UpdateExecution.md) rechecks a confirmed target, runs
a fake process and rescans the fixture. Inventory resets on restart. The last
20 simulated attempts appear in Updates. SQLite retains history separately in
`%LOCALAPPDATA%\SDKChecker\simulation.db` unless `SDKCHECKER_SIMULATION_DB`
specifies a test database. History grants no approval. Raw process output and
exception text are discarded. No installer can run. The [disposable Windows
validation plan](tests/DisposableWinGetValidation.md) remains pending.

## Projects

- [Core](src/SDKChecker.Core) owns platform-independent models and rules.
- [Infrastructure](src/SDKChecker.Infrastructure) implements discovery and storage using Core.
- [Desktop](src/SDKChecker.Desktop) hosts WPF and connects Core and Infrastructure.
- [Tests](tests/SDKChecker.Tests) covers Core and Infrastructure with xUnit.
- [Desktop tests](tests/SDKChecker.Desktop.Tests) exercise WPF navigation and layout without opening a window.

## Verify Windows .NET discovery

After the Debug build, run these checks from the repository root with PowerShell 7.6 or later.

```powershell
dotnet --list-sdks
dotnet --list-runtimes
pwsh -File tests/Compare-DotNet.ps1
```

The script prints the inventory and checks each listing against the corresponding
host. Expect a match for each command, including an empty SDK list on runtime-only
hosts. Each installation path includes the version beneath the CLI's bracketed
directory. A second architecture may add rows beyond the default CLI listing.

Use `SDKChecker.Infrastructure.DotNet.DotNetDiscovery.CreateRegistry()` to get
the built-in catalog with Windows detectors attached. Call each detector with a
local environment ID and pass the combined results to `Inventory.FromObservations`.
The .NET detectors look for machine registrations and standard Program Files hosts.
They do not execute arbitrary PATH entries. A private PATH-only host can therefore
produce a mismatch in the comparison script. Discovery reads architecture from
the host executable and resolves version directories through Windows file handles.
Missing hosts, failed commands and invalid listings raise exceptions. Discard
incomplete results on failure or cancellation.

## Python

See the [Windows review with offline fixtures](tests/Python.md). Refresh reads registered Python
installations (PEP 514), drive-qualified process PATH entries and VIRTUAL_ENV. Only the first
existing python.exe on that PATH can be marked active. An unrecognized launcher can shadow
later entries. VIRTUAL_ENV alone is a hint. System versions come from Python PE resources.
Virtual environments use pyvenv.cfg version or numeric version_info and a Windows executable
in Scripts. These are metadata observations. SDKChecker never launches Python or tests imports.

A pyproject.toml or requirements.txt marks a possible project. A pin takes precedence, then
pyproject.toml. Adjacent .venv and venv folders are inspected separately.
Only one usable local environment with no competing issues gives an
inferred link. Exclusions limit project discovery independently of global PATH and registry probes.
No requires-python resolution, launcher expansion, Conda discovery or
verification of the base interpreter is performed. Metadata may be stale or self-reported.

## Node.js and JavaScript

Follow the [manual checks and temporary fixtures](tests/Node.md) to compare
Windows inventory, workspace membership and cached results.

- The Windows detector reads PE product metadata and architecture without launching Node.
  It probes Program Files, LocalAppData, NODE_HOME, absolute drive paths on process PATH,
  NVM_HOME, NVM_DIR, NVM_SYMLINK, common NVM folders and settings.txt root and path.
  It checks vX.Y.Z folders and versions/node/vX.Y.Z for node.exe and NVM architecture variants.
  The final Windows file path groups aliases. Different paths remain distinct even at equal versions.
  PATH order and NVM selection are separate observations. Metadata is self-reported.
  Shell functions, shims, POSIX binaries and other managers' private inventories are outside scope.
- package.json identifies a JavaScript package. Local tsconfig.json or immediate TypeScript
  sources refine that label. A TypeScript dependency alone is marked inferred. Nested
  packages are independent. Discovery now traverses packages directories, while
  node_modules is excluded even for directly selected roots and pins.
- Each nearest .nvmrc and .node-version within scope applies alongside the package's
  engines.node and volta.node. The [SemanticVersioning library](https://www.nuget.org/packages/SemanticVersioning/3.0.0)
  checks all rules together, including common partial, wildcard, comparator, caret, tilde,
  hyphen and OR ranges. A single compatible installation yields an inferred link.
  Multiple candidates, conflicts, missing rules, unsupported aliases such as lts/* and
  malformed files remain unresolved. No script or shell execution confirms runtime use.
- packageManager declarations take priority over npm, Yarn or pnpm lockfile hints.
  Disagreement raises a warning. A member without local evidence can inherit its nearest
  matched workspace manager. Lockfiles do not verify installed software.
- npm and Yarn workspaces arrays and workspaces.packages lists are supported.
  An explicit pnpm-workspace.yaml packages block or simple inline list takes precedence.
  Only scanned package directories can match. Use relative forward-slash paths,
  * and ? within a segment, ** across segments and leading ! exclusions.
  Negatives win. Parent traversal, braces, character classes, extended globs,
  implicit pnpm defaults and general YAML syntax are unsupported.
  Limits are 256 patterns of 256 characters each, 256 characters per version rule,
  4 MB per package manifest and 64 KiB per auxiliary text file.

## Verify SQLite storage

`SqliteScanStore` defaults to `%LOCALAPPDATA%\SDKChecker\inventory.db`.
The store keeps the last committed success
for each exact scope string. Pass `ScanStatus.Successful` only after all work
in the scope succeeds, including when the result is empty. Other statuses
return false. Use `LoadAsync` with the same scope and pass the restored
observations to `Inventory.FromObservations`. A missing scope returns null.

The desktop maintains a merged `desktop:workspace` snapshot. Earlier
`desktop:windows:` snapshots remain readable and their last selection
seeds Settings on upgrade. A separate `scan_settings` row persists the
chosen scope independently of cancellation or scan failure. The `desktop_results` table
references the scan with cascading deletion. Its `details_v1` JSON column
preserves scope, skipped locations, stale flags, declarations, match status, evidence, candidates
and inferred link for each project. The existing link table supports reverse
lookup. One transaction replaces both representations. The highest surviving
desktop ordinal identifies the last committed desktop scan independently of
wall-clock changes. Startup reads that scan without invoking detectors or
opening project files. Older scopes remain readable through LoadAsync.
Cancellation is cooperative up to the final pre-commit check. A commit already
underway may finish and will be shown as successful.

### Required manual check

From the repository root on Windows with a machine-wide .NET SDK, run each
line in the same PowerShell session. Each invocation starts a new process.

```powershell
$id = [guid]::NewGuid().ToString()
dotnet run --file tests/Check-Storage.cs -- save $id
dotnet run --file tests/Check-Storage.cs -- read $id
dotnet run --file tests/Check-Storage.cs -- cancel $id
dotnet run --file tests/Check-Storage.cs -- read $id
```

1. Save prints a new database path in the temporary folder, both timestamps,
   the Windows inventory and a synthetic `C:\Example\Demo.csproj` link to the
   first SDK. The project need not exist.
2. Read must reproduce those values without running discovery. Compare the
   versions, canonical and observed paths, architectures, names and sources.
3. Cancel attempts an empty replacement and requests cancellation inside
   the transaction. Expect `Replacement cancelled before commit.` followed
   by the original snapshot. The final read must still match the first output.

### Optional checks

Open the printed database read-only in a SQLite browser. Run these before
and after another cancel. Expect unchanged rows and an integrity result of `ok`.

```sql
SELECT * FROM scans;
SELECT * FROM observations ORDER BY ordinal;
SELECT * FROM project_links ORDER BY ordinal;
PRAGMA integrity_check;
```

To exercise a database error and retry, run
`dotnet test tests/SDKChecker.Tests --filter FullyQualifiedName~SqliteFailureRollsBackAndAllowsRetry`.
That test injects a failing SQLite trigger in its own temporary database.
After inspection, close the browser and remove only the manual fixture with
`Remove-Item -LiteralPath (Join-Path ([IO.Path]::GetTempPath()) "SDKChecker-$id.db")`.

## Register a technology

Suppose Sample SDK projects contain `sample.toml`. Add a data-only entry to
the [Core registry](src/SDKChecker.Core/TechnologyRegistry.cs). This example
creates a separate registry so the sample stays out of the built-in catalog.

```csharp
using SDKChecker.Core;

var sample = new Technology(
    Id: "sample-sdk",
    DisplayName: "Sample SDK",
    Aliases: ["sample"],
    DiscoveryHints: ["samplec"],
    ProjectMarkers: ["sample.toml"],
    Capabilities: TechnologyCapabilities.ProjectRecognition);

var registry = new TechnologyRegistry([.. TechnologyRegistry.BuiltIn.Entries, sample]);
var id = registry.Find("SAMPLE")!.Id; // "sample-sdk"
```

For a permanent entry, include the same `new Technology(...)` in `BuiltIn`.
IDs and aliases share one case-insensitive namespace. Keep the ID stable
when changing the display name. Hints such as the compiler name `samplec`
can be shared. Capabilities describe intended uses. Registration alone
doesn't run a scan or enable UI actions.

For specialized discovery, implement `IInstallationDetector` in Infrastructure
and supply it through the entry's `Detector` parameter when composing the
registry. The [registration tests](tests/SDKChecker.Tests/TechnologyRegistryTests.cs)
show a complete example with a fake detector.

Pass observations to `Inventory.FromObservations`. Resolve technology aliases
to the registry ID and path aliases to the installation's canonical location
in the target environment first. For example, a shim at `/bin/sample` and
its target at `/tools/sample` both use `/tools/sample` as the canonical
location. Keep the path actually seen in `ObservedLocation`. Core compares
the environment ID, technology ID and canonical location exactly, preserving
case-sensitive paths. [Inventory tests](tests/SDKChecker.Tests/InventoryTests.cs)
show how different sources and observed versions remain available as evidence.

## Verify .NET project matching

From the SDKChecker root on Windows, use PowerShell and a stable installed SDK. The helper runs discovery and reads project files as data. It never builds the inspected project or writes the application database.

### Compulsory checks

```powershell
dotnet --list-sdks
dotnet run --file tests/Check-Matching.cs
```

1. Compare the first live SDK version and directory with the CLI listing for that host. The helper pins the first stable SDK in a temporary parent folder. Check that the project lists both `net6.0` and `net8.0` independently of that pin. Expect `Inferred` and one ProjectLink with the exact canonical SDK directory, project path, global.json path, policy and selected version. If multiple installations provide the pin, expect `Ambiguous` instead.
2. Check that the simulated copy yields `Ambiguous` with two identities and the empty inventory yields `Unavailable`. The remaining cases should print `MissingPin`, `Unsupported`, then `InvalidManifest` twice for JSON and XML. None should print a ProjectLink. The helper deletes its own temporary folder.
3. Exercise patch fallback against the baseline installation. Run from the same repository root. Adjust the requested patch to an earlier patch in your installed feature band if necessary.

```powershell
$fixture = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid().ToString()))
$project = Join-Path $fixture.FullName 'Single.csproj'
$globalFile = Join-Path $fixture.FullName 'global.json'
Set-Content $project '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>'
Set-Content $globalFile '{"sdk":{"version":"10.0.300","allowPrerelease":false}}'
dotnet run --file tests/Check-Matching.cs -- $project
Set-Content $globalFile '{"sdk":{"version":"10.0.300","rollForward":"disable"}}'
dotnet run --file tests/Check-Matching.cs -- $project
```

With only 10.0.303 installed, expect `net8.0` and an inferred 10.0.303 via patch, then `Unavailable` without a link. If 10.0.300 is installed, both runs select it.

### Optional checks

- Reuse the fixture with `{"sdk":{"version":"10.0.100","rollForward":"latestFeature","allowPrerelease":false}}`. Rerun the last command and expect the highest stable 10.0 SDK at or above the pin. Add `"paths":["$host$"]` inside sdk and expect `Unsupported`.
- Pass a local .csproj, .fsproj or .vbproj as the argument instead. Verify the closest ancestor global.json wins. With no pin expect `MissingPin`, even when a framework resembles an installed SDK version.
- Run `dotnet test SDKChecker.slnx --no-build --filter FullyQualifiedName~DotNetProjectTests` after building to repeat the isolated policy, cancellation and SQLite checks.

When finished, remove only the files and empty folder created above.

```powershell
Remove-Item -LiteralPath $project, $globalFile
Remove-Item -LiteralPath $fixture.FullName
```

### Resolver scope

The [Microsoft global.json reference](https://learn.microsoft.com/en-us/dotnet/core/tools/global-json) describes host selection and prerelease defaults. This matcher assumes standalone project lookup starting in the project's directory. A solution, CLI working directory or Visual Studio settings may change actual behavior. A link is an inference within the supplied environment and inventory. It cannot establish the active executable, build compatibility or completeness of discovery.

- Read direct literal TargetFramework and TargetFrameworks declarations only. No imports, targets, DTDs or property evaluation. Conditional or computed direct framework values stop matching. XML is limited to four million characters and JSON to four million bytes. JSON comments are accepted. A broken nearest file stops lookup.
- Require a full numeric SDK pin for stable selection. Never roll backward. `disable` requires equality. Default `patch` prefers equality then the highest compatible patch within the same feature band (third component divided by 100 using integer division).
- `feature`, `minor` and `major` take the highest patch in the nearest eligible band within the same major/minor, same major or any major respectively. `latestPatch`, `latestFeature`, `latestMinor` and `latestMajor` maximize the version within the corresponding scope.
- CLI previews default to enabled. Explicit false excludes previews for stable pins. Preview pins require exact `disable` with previews enabled. Potential preview ordering, metadata, unknown policies and extra sdk fields including paths remain unresolved. Even unpinned latestMajor produces no project link.
- Compare each discovery listing source independently. Collapse winners by environment, technology and canonical location. Multiple distinct winners remain candidates. Only a unique winner creates a persistable link. Unresolved diagnostics stay in memory.
