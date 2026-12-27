# WI-025 Windows review

Run from D:\Project\SDKChecker in PowerShell 7 using the existing restored solution. The tests create temporary junctions, use synthetic PE metadata, fake vswhere results, recorded HTTP responses and temporary SQLite databases. Allow junction creation for the test run. No installed compiler is needed.

## Build and test

```powershell
dotnet build SDKChecker.slnx --no-restore -m:1 -p:BaseOutputPath=bin/WI025/ -p:UseSharedCompilation=false
if ($LASTEXITCODE) { throw 'Build failed' }
dotnet test SDKChecker.slnx --no-build --no-restore -m:1 -p:BaseOutputPath=bin/WI025/ --filter FullyQualifiedName~Cpp
if ($LASTEXITCODE) { throw 'C/C++ checks failed' }
dotnet test SDKChecker.slnx --no-build --no-restore -m:1 -p:BaseOutputPath=bin/WI025/
if ($LASTEXITCODE) { throw 'Regression failed' }
pwsh -File work-items/Board.ps1 -Check
if ($LASTEXITCODE) { throw 'Board mismatch' }
```

Expect five projects built cleanly, 20 focused Core/Infrastructure cases and one focused Desktop case. The full run should pass 324 Core/Infrastructure and 31 Desktop tests with no skips. WI-025 should remain in review.

## Review the fixtures

- [InventorySeparatesHostsFamiliesAndShellHints](SDKChecker.Tests/CppTests.cs) expects two distinct native MSVC 19.38 homes plus a cross compiler, one Clang 18.1.2 through multiple aliases and two GCC 13.2.0 environments. The x86 host with x64 PE metadata is rejected. First PATH and VCToolsInstallDir disagree. Neither selects a project. InvalidListingNeverProducesKits rejects missing, truncated, oversized, nonzero and timed-out results. Cancellation propagates.
- MixedTreeReloadAndPartialScope expects a .csproj beside a solution, a two-configuration .vcxproj, a preset, a vcpkg manifest, loose nested sources and a pinned CMakeLists.txt. Debug x64 has two unresolved v143 candidates. Win32 has no matching v142. The literal Ninja preset infers one Clang. The only fmt observation is 10.0.0 for x64-windows. The baseline and override supply no installed package. CMakeFiles, dependency trees and exclusions add no projects. Cancellation preserves the snapshot and rescanning the pinned folder alone leaves five stale owners without reverse links.
- Check the path, junction, conflict and bounded-reader cases for discarded credentials, unreadable status, blocked imports, conflicting declarations, macros, cross targets and generated metadata. No preset includes are opened. A junction alias for the executable collapses while linked package status stays unverified.
- StableFeedIsPlatformSpecificPrivateAndAdvisory expects zero requests by default and one fixed URL with recorded stable 19.1.0 for x64. Reject mismatched and prerelease data. An offline refresh retains the prior timestamp. Even verified simulated ownership grants no preview or execution.
- [ReloadKeepsConfigurationEvidenceAndAdvisoryImpact](SDKChecker.Desktop.Tests/CppCardsTests.cs) checks Projects, Dependencies, Installed and Updates after restart. Expect separate VS 17.8.1, toolset 14.38.33130, compiler 19.38 and requested Windows SDK 10.0.22621.0. The inferred LLVM owner allows a same-target version change by the limited selection rule. Two ambiguous kits retain unknown impact. A test-only v142 simulation shows allowed, incompatible and unknown rules even without observed versions. Review ABI, runtime, target and SDK risks. No interactive keyboard, focus or dark-mode check was performed.

## Restricted read-only discovery

Run in a fresh PowerShell process. This calls project discovery only. It does not run global inventory, release checks, database writes or drive enumeration.

```powershell
$ErrorActionPreference = 'Stop'
$bin = (Resolve-Path 'tests\SDKChecker.Tests\bin\WI025\Debug\net10.0').Path
foreach ($dll in 'SDKChecker.Core','SemanticVersioning','SDKChecker.Infrastructure') {
    [Reflection.Assembly]::LoadFrom("$bin\$dll.dll") | Out-Null
}
$roots = [string[]]@('D:\Project\SDKChecker', 'D:\Project\FactoryTwin', 'D:\Project\Character Creator\claude\character-creator')
$settings = [SDKChecker.Core.ScanSettings]::new($false, $roots, [string[]]@(), [string[]]@())
$discovery = [SDKChecker.Infrastructure.ProjectDiscovery]::new()
$found = $discovery.DiscoverAsync($settings, [SDKChecker.Core.ProjectResult[]]@(), [Progress[string]]::new(), [Threading.CancellationToken]::None).GetAwaiter().GetResult()
"Projects $($found.Projects.Count) · Skipped $($found.Skipped.Count) · Local installations $($found.LocalInstallations.Count)"
$found.Projects | Group-Object { if ($_.Cpp) { 'C/C++' } elseif ($_.Python) { 'Python' } elseif ($_.Node) { 'Node' } else { [IO.Path]::GetExtension($_.ProjectPath) } } | Select-Object Count,Name
$found.LocalInstallations | Group-Object { $_.Id.TechnologyId } | Select-Object Count,Name
```

Expect 11 projects across the three roots, five .NET, five Python and one Node.js, with one local Python interpreter and zero skips. No C/C++ projects were observed. Use the fixtures above for positive evidence.

## Scope and references

- The application uses only the [Installer copy of vswhere](https://github.com/microsoft/vswhere/wiki/Find-VC) at the Windows Program Files (x86) location, with fixed JSON arguments for all products including Build Tools. It limits the listing to 1 MiB and 10 seconds, inspecting up to 128 instances and 128 numeric kit directories per instance for VC binaries. The tests substitute the listing and PE reader. No compiler, wrapper, project, installer or manager command is evaluated. PE version resources can be missing. A missing version remains unknown.
- [MSVC 14.3x and 14.4x](https://devblogs.microsoft.com/cppblog/msvc-toolset-minor-version-number-14-40-in-vs-2022-v17-10/) map to v143. 14.2x maps to v142 and 14.1x to v141. Only simple Configuration|Platform equality and literal declarations are supported. Imported props, cross targets, SDK availability and activation stay unverified. [MSYS2](https://www.msys2.org/docs/environments/) ucrt64 and mingw64 bins are considered under the system drive's msys64 folder or from PATH. First and shadowed hints compare executable names within the first 512 entries. Shell aliases and script precedence are unknown.
- [CMake presets](https://cmake.org/cmake/help/latest/manual/cmake-presets.7.html) support simple Visual Studio 2019/2022 generator and architecture choices or literal cl.exe, clang.exe and gcc.exe paths compared against inventory. Never open a path from a preset. Unsupported inheritance, includes, toolchains and custom target flags leave selection unknown. Standalone LLVM under Program Files assumes the PE host as the native target. CMakeLists and loose source markers alone imply no selection. The scan groups loose sources by directory and keeps vcpkg.json as a separate manifest owner.
- Read project metadata up to 512 KiB per file and 256 configurations. [Manifest features](https://learn.microsoft.com/en-us/vcpkg/concepts/manifest-mode) and [versioning](https://learn.microsoft.com/en-us/vcpkg/users/versioning) are declarations. Only adjacent vcpkg_installed/vcpkg/status supplies local installed records by triplet, up to 4 MiB and 10,000 entries. No inferred missing packages or graph resolution.
- The manual, disabled-by-default [LLVM release lookup](https://api.github.com/repos/llvm/llvm-project/releases/latest) accepts stable llvmorg-X.Y.Z metadata with a matching LLVM-X.Y.Z Windows installer asset name (win64, win32 or woa64). No assets are fetched. Unknown builds and other owners have no feed. The latest-only lookup cannot find earlier compatible alternatives. A toolset simulation is fixture data only. It supplies no VS or pacman servicing recommendation.
