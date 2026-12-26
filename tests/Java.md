# WI-020 Windows review

Use x64 PowerShell 7.6+ from the SDKChecker workspace with the existing restored .NET 10 solution. The checks use offline fixtures and read-only discovery. Run the blocks in one session through cleanup. The copied PE files are samples for metadata inspection. Do not run them.

## Compulsory checks

### Build and automated verification

```powershell
Set-Location D:\Project\SDKChecker
dotnet build SDKChecker.slnx --no-restore -m:1 -p:BaseOutputPath=bin/WI020/
if ($LASTEXITCODE) { throw 'Build failed' }
dotnet test SDKChecker.slnx --no-build -m:1 -p:BaseOutputPath=bin/WI020/
if ($LASTEXITCODE) { throw 'Tests failed' }
pwsh -File work-items/Board.ps1 -Check
if ($LASTEXITCODE) { throw 'Board validation failed' }
```

Expect zero build warnings and errors, 182 Core/Infrastructure tests and 22 Desktop tests passing with zero skips, and 29 valid work items. Use a Windows session that allows the temporary junction test. WI-020 should show `review`.

### Read the three approved trees

```powershell
$ErrorActionPreference = 'Stop'
$bin = (Resolve-Path tests\SDKChecker.Tests\bin\WI020\Debug\net10.0).Path
foreach ($dll in 'SDKChecker.Core','SemanticVersioning','SDKChecker.Infrastructure') {
    [Reflection.Assembly]::LoadFrom("$bin\$dll.dll") | Out-Null
}
$token = [Threading.CancellationToken]::None
$discover = [SDKChecker.Infrastructure.ProjectDiscovery]::new()
$progress = [Progress[string]]::new()
$empty = [SDKChecker.Core.ProjectResult[]]@()
$roots = [string[]]@('D:\Project\SDKChecker', 'D:\Project\FactoryTwin', 'D:\Project\Character Creator\claude\character-creator')
$scope = [SDKChecker.Core.ScanSettings]::new($false, $roots, [string[]]@(), [string[]]@())
$found = $discover.DiscoverAsync($scope, $empty, $progress, $token).GetAwaiter().GetResult()
"Projects $($found.Projects.Count) · Skipped $($found.Skipped.Count)"
$found.Projects | Select-Object ProjectPath, @{n='Family';e={
    if ($_.Java) { 'Java' } elseif ($_.Python) { 'Python' } elseif ($_.Node) { 'Node.js' } else { '.NET' }
}} | Format-Table -Wrap
$found.Skipped
```

Expect five SDKChecker .NET projects, five FactoryTwin Python projects, one Character Creator Node.js project, and no Java project on the reviewed checkout. Counts can change with local files. The call only searches the supplied folders and reads project metadata. It never runs inventory commands, build tools or online checks.

### Check Windows Java roles and project matching with an isolated fixture

```powershell
$review = New-Item -ItemType Directory -Path "tests\WI020-$([guid]::NewGuid())"
$programs = Join-Path $review.FullName 'Programs'
$sample = (Resolve-Path src\SDKChecker.Desktop\bin\WI020\Debug\net10.0-windows\SDKChecker.Desktop.exe).Path
function New-JavaFixtureHome($relative, $vendor, $version, $runtime, [bool]$compiler) {
    $homePath = Join-Path $programs $relative
    New-Item -ItemType Directory -Path "$homePath\bin" -Force | Out-Null
    Set-Content -LiteralPath "$homePath\release" @(
        "JAVA_VERSION=`"$version`"", "JAVA_RUNTIME_VERSION=`"$runtime`"",
        "IMPLEMENTOR=`"$vendor`"", 'OS_NAME="Windows"', 'OS_ARCH="amd64"'
    )
    Copy-Item -LiteralPath $sample -Destination "$homePath\bin\java.exe"
    if ($compiler) { Copy-Item -LiteralPath $sample -Destination "$homePath\bin\javac.exe" }
    $homePath
}
$temurin = New-JavaFixtureHome 'Eclipse Adoptium\Temurin21' 'Eclipse Adoptium' '21.0.2' '21.0.2+13' $true
$oracle = New-JavaFixtureHome 'Java\Oracle21' 'Oracle Corporation' '21.0.2' '21.0.2+13' $true
$legacy = New-JavaFixtureHome 'Java\Jre8' 'Oracle Corporation' '1.8.0_202' '1.8.0_202-b08' $false
$aliasDir = (New-Item -ItemType Directory -Path (Join-Path $review.FullName 'Oracle\Java\javapath') -Force).FullName
New-Item -ItemType HardLink -Path "$aliasDir\java.exe" -Target "$legacy\bin\java.exe" | Out-Null
New-Item -ItemType HardLink -Path "$aliasDir\javac.exe" -Target "$oracle\bin\javac.exe" | Out-Null
$javaVars = @{ JAVA_HOME = $temurin; PATH = "$aliasDir;$legacy\bin;$oracle\bin;$temurin\bin" }
$variables = [Func[string,string]] { param($name) $javaVars[$name] }
$detector = [SDKChecker.Infrastructure.Java.JavaDetector]::new($variables, [string[]]@($programs))
$tools = $detector.DetectAsync('windows', $token).GetAwaiter().GetResult()
$tools | Group-Object {$_.Id.CanonicalLocation} | ForEach-Object {
    $_.Group | Select-Object ComponentName, Version, Architecture, @{n='Vendor';e={$_.Java.Vendor}}, Source | Format-Table -Wrap
}
$projectsRoot = Join-Path $review.FullName 'Projects'
foreach ($folder in 'Exact\src\main\java', 'Ambiguous\src\main\java', 'Standalone') {
    New-Item -ItemType Directory -Path (Join-Path $projectsRoot $folder) -Force | Out-Null
}
Set-Content -LiteralPath "$projectsRoot\Exact\pom.xml" '<project><maven.compiler.release>22</maven.compiler.release></project>'
Set-Content -LiteralPath "$projectsRoot\Exact\.sdkmanrc" 'java=21.0.2-tem'
Set-Content -LiteralPath "$projectsRoot\Exact\src\main\java\module-info.java" 'module review.app { requires static transitive java.sql; }'
Set-Content -LiteralPath "$projectsRoot\Ambiguous\src\main\java\Main.java" 'class Main {}'
Set-Content -LiteralPath "$projectsRoot\Standalone\Hello.java" 'class Hello {}'
$settings = [SDKChecker.Core.ScanSettings]::ForFolder($projectsRoot)
$fixture = $discover.DiscoverAsync($settings, $empty, $progress, $token).GetAwaiter().GetResult()
$owners = [SDKChecker.Core.ProjectResult[]]@(
    foreach ($project in $fixture.Projects) {
        $match = [SDKChecker.Core.JavaMatcher]::Match($project, 'windows', $tools, $token)
        "$($match.Status) · $($match.Candidates.Count) candidates · $($project.ProjectPath)" | Out-Host
        [SDKChecker.Core.ProjectResult]::new($project, $match)
    }
)
$owners.Project.Java.Modules.Requires | Format-Table Name,Static,Transitive
```

Expect two separate x64 JDKs at `21.0.2+13` and a JRE at `1.8.0_202-b08`. Temurin shows `JAVA_HOME`. The two `javapath` aliases resolve to the existing Oracle 21 compiler and legacy JRE runtime. `Exact` is inferred with one candidate and one `java.sql` declaration with both flags. `Ambiguous` has two candidates and no link. `Standalone` has weak source evidence and no link. The POM target does not affect WI-020 matching.

### Compare cached releases and restart the saved result

```powershell
$key = [SDKChecker.Core.ReleaseKey]::new('adoptium','temurin-21-x64-hotspot-jdk','stable')
$checkedAt = [DateTimeOffset]::Parse('2026-12-26T12:00:00Z')
$entry = [SDKChecker.Core.ReleaseCache]::new($key,[string[]]@('21.0.13.1+2-LTS','21.0.2+13','21.0.99-ea+1'),$checkedAt)
$prior = [SDKChecker.Core.ReleaseReport]::new([SDKChecker.Core.ReleaseCache[]]@($entry),[SDKChecker.Core.UpdateRow[]]@())
$checks = [SDKChecker.Core.ReleaseChecks]::new([SDKChecker.Infrastructure.ReleaseSource]::new($null))
$releases = $checks.CheckAsync($settings,$tools,$owners,$prior,$token).GetAwaiter().GetResult()
[Runtime.InteropServices.NativeLibrary]::Load("$bin\runtimes\win-x64\native\e_sqlite3.dll") | Out-Null
foreach ($dll in 'SQLitePCLRaw.core','SQLitePCLRaw.provider.e_sqlite3','SQLitePCLRaw.batteries_v2','Microsoft.Data.Sqlite') {
    [Reflection.Assembly]::LoadFrom("$bin\$dll.dll") | Out-Null
}
$db = Join-Path $review.FullName 'java-review.db'
$store = [SDKChecker.Infrastructure.Storage.SqliteScanStore]::new($db)
$details = [SDKChecker.Core.DesktopResults]::new($null,$owners)
$details.Settings = $settings
$details.Releases = $releases
$links = [SDKChecker.Core.ProjectLink[]]@($owners | ForEach-Object {$_.Match.Link} | Where-Object {$_})
$now = [DateTimeOffset]::UtcNow
$snapshot = [SDKChecker.Core.ScanSnapshot]::new('desktop:workspace',$now,$now,$tools,$links)
$snapshot.Desktop = $details
$store.SaveAsync($snapshot,'Successful',$token).GetAwaiter().GetResult()
$saved = [SDKChecker.Infrastructure.Storage.SqliteScanStore]::new($db).LoadLatestDesktopAsync($token).GetAwaiter().GetResult()
$saved.ProjectLinks | Format-List ProjectPath,InstallationId
$saved.Desktop.Releases.Rows | Select-Object Rule,Impact,CheckedAt,@{n='Stable';e={$_.Verdict.LatestStable}},@{n='Compatible';e={$_.Verdict.Compatible}} | Format-Table -Wrap
```

Expect `True`, one saved link for `Exact`, and three comparison rows. The Temurin row lists `21.0.13.1+2-LTS` as latest stable and excludes it for `Exact`. The compatible release is `21.0.2+13`. Its original noon UTC timestamp is retained. The two Oracle comparisons have unknown impact and no available release. No preview or update route is available for Java.

## Optional checks

### Open the saved fixture twice in the desktop app

```powershell
1..2 | ForEach-Object {
    Start-Process -FilePath $sample -Environment @{SDKCHECKER_TEST_DB=$db} -Wait
}
```

Close each window after inspection. Use the saved results throughout and leave Refresh untouched. Use Ctrl+Tab and Ctrl+Shift+Tab to reach Installed, Projects, Dependencies and Updates. Installed should show the two PATH roles, Temurin `JAVA_HOME`, one inferred reverse link and two unresolved candidates across the JDKs. Projects should show the matching outcomes above. Filter Dependencies by `java.sql` and confirm the edge is unverified, with no artifact version. Updates should show the cached comparison, two unknown comparisons and the MSI advisory. Check tab focus, wrapping, scrolling and dark-mode contrast at minimum width. Compare both launches for identical evidence.

### Run the focused fixture suites

```powershell
dotnet test SDKChecker.slnx --no-build -m:1 -p:BaseOutputPath=bin/WI020/ --filter 'FullyQualifiedName~JavaTests|FullyQualifiedName~JavaCardsTests' --logger 'console;verbosity=detailed'
```

Expect 15 Core/Infrastructure tests and one Desktop test to pass. These cover aliases, divergent PATH roles, ambiguous and inferred links, unsupported pins, stable and compatible releases, cancellation and persistence.

## Compulsory cleanup

Close any fixture windows. Remove only the generated folder. Close PowerShell to release the loaded build files.

```powershell
if ($review -and $review.Parent.FullName -eq 'D:\Project\SDKChecker\tests' -and
    $review.Name -match '^WI020-[a-f0-9-]{36}$' -and (Resolve-Path -LiteralPath $review.FullName).Path -eq $review.FullName) {
    Remove-Item -LiteralPath $review.FullName -Recurse -Force
}
Test-Path -LiteralPath $review.FullName
```

Expect `False`.
