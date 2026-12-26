# WI-021 Windows review

Use PowerShell 7.6+ in D:\Project\SDKChecker with the restored .NET 10 solution. Run the following blocks in order. No installed Gradle or JDK is needed.

## Build and verify

```powershell
dotnet build SDKChecker.slnx --no-restore -m:1 -p:BaseOutputPath=bin/WI021/
if ($LASTEXITCODE) { throw 'Check failed' }
dotnet test SDKChecker.slnx --no-build -m:1 -p:BaseOutputPath=bin/WI021/
if ($LASTEXITCODE) { throw 'Check failed' }
dotnet test SDKChecker.slnx --no-build -m:1 -p:BaseOutputPath=bin/WI021/ --filter 'FullyQualifiedName~GradleTests|FullyQualifiedName~GradleCardsTests|FullyQualifiedName~ShellTests'
if ($LASTEXITCODE) { throw 'Check failed' }
pwsh -File work-items/Board.ps1 -Check
if ($LASTEXITCODE) { throw 'Check failed' }
```

Expect five projects, no warnings or errors, 209 Core/Infrastructure and 24 Desktop tests passing, zero skips. Temporary junction creation must be available. The focused selection covers 15 Gradle fixture cases and two Desktop cases, including hidden WPF layout. Expect 29 board items and WI-021 in review before acceptance.

The tests check PATH shadowing, canonical aliases, equal-version homes, exact cache type, ambiguous and missing matches, conflicting child pins, oversized lock entries, and redaction of credential-bearing URLs. The process spy must see zero launches. Recorded requests use only the fixed Gradle current endpoint. The same 9.9.4 proposal produces allowed, excluded and unknown owner results. An offline retry retains the original timestamp. Even a forged WinGet target cannot enable preview or execution.

## Inspect only the authorized trees

```powershell
$ErrorActionPreference = 'Stop'
$bin = (Resolve-Path 'tests\SDKChecker.Tests\bin\WI021\Debug\net10.0').Path
foreach ($dll in 'SDKChecker.Core','SemanticVersioning','SDKChecker.Infrastructure') {
    [Reflection.Assembly]::LoadFrom("$bin\$dll.dll") | Out-Null
}
$roots = [string[]]@('D:\Project\SDKChecker', 'D:\Project\FactoryTwin', 'D:\Project\Character Creator\claude\character-creator')
$settings = [SDKChecker.Core.ScanSettings]::new($false, $roots, [string[]]@(), [string[]]@())
$discovery = [SDKChecker.Infrastructure.ProjectDiscovery]::new()
$found = $discovery.DiscoverAsync($settings, [SDKChecker.Core.ProjectResult[]]@(), [Progress[string]]::new(), [Threading.CancellationToken]::None).GetAwaiter().GetResult()
"Projects $($found.Projects.Count) · Skipped $($found.Skipped.Count)"
$found.Projects | Select-Object ProjectPath, @{n='Family';e={
    if ($_.Gradle) { 'Gradle' } elseif ($_.Maven) { 'Maven' } elseif ($_.Java) { 'Java' } elseif ($_.Python) { 'Python' } elseif ($_.Node) { 'Node.js' } else { '.NET' }
}} | Format-Table -Wrap
$found.Skipped
```

Expect five SDKChecker .NET, five FactoryTwin Python and one Character Creator Node.js project on this checkout, zero skips and no Gradle files identified as projects. This uses recursive project discovery with the normal exclusions. It does not run global detectors.

## Save and reload a fixture

Use the same session. This creates a temporary build under SDKChecker, supplies synthetic observations, and seeds a cached release with online checks disabled.

```powershell
$review = New-Item -ItemType Directory -Path "tests\WI021-$([guid]::NewGuid())"
$jdk17 = Join-Path $review.FullName 'jdk17'
$jdk21 = Join-Path $review.FullName 'jdk21'
$progress = [Progress[string]]::new()
$token = [Threading.CancellationToken]::None
$settings = [SDKChecker.Core.ScanSettings]::ForFolder($review.FullName)
foreach ($folder in 'app','gradle\wrapper') {
    New-Item -ItemType Directory -Path (Join-Path $review.FullName $folder) | Out-Null
}
Set-Content (Join-Path $review.FullName 'settings.gradle.kts') 'include(":app")'
Set-Content (Join-Path $review.FullName 'gradle\wrapper\gradle-wrapper.properties') 'distributionUrl=https\://services.gradle.org/distributions/gradle-8.5-bin.zip'
Set-Content (Join-Path $review.FullName 'gradle.properties') ("org.gradle.java.home=" + $jdk21.Replace('\','/'))
Set-Content (Join-Path $review.FullName 'app\build.gradle') @'
java { toolchain { languageVersion = JavaLanguageVersion.of(17) } }
dependencies { implementation 'example:demo:1.0' }
'@
Set-Content (Join-Path $review.FullName 'app\gradle.lockfile') 'example:demo:1.1=runtimeClasspath'
$fixture = $discovery.DiscoverAsync($settings, [SDKChecker.Core.ProjectResult[]]@(), $progress, $token).GetAwaiter().GetResult()
$tools = [SDKChecker.Core.InstallationObservation[]]@(
    foreach ($spec in @(
        @{ Family = 'gradle'; Home = (Join-Path $review.FullName 'cache'); Version = '8.5'; Source = 'Extracted Gradle wrapper cache · bin' }
        @{ Family = 'gradle'; Home = (Join-Path $review.FullName 'cli'); Version = '8.4'; Source = 'First PATH gradle.bat' }
        @{ Family = 'java'; Home = $jdk17; Version = '17.0.9'; Source = 'Observed JDK metadata' }
        @{ Family = 'java'; Home = $jdk21; Version = '21.0.2'; Source = 'JAVA_HOME' }
    )) {
        $id = [SDKChecker.Core.InstallationId]::new('windows', $spec.Family, $spec.Home)
        $row = [SDKChecker.Core.InstallationObservation]::new($id, $spec.Version, $spec.Home, $spec.Source)
        if ($spec.Family -eq 'gradle') {
            $row.ComponentName = 'Gradle'
        } else {
            $row.ComponentName = 'Java JDK'
            $row.Java = [SDKChecker.Core.JavaInstallation]::new($true, 'Oracle', 'hotspot')
        }
        $row
    }
)
$owners = [SDKChecker.Core.ProjectResult[]]@(
    foreach ($p in $fixture.Projects) {
        [SDKChecker.Core.GradleMatcher]::Resolve($p, 'windows', $tools, $token)
    }
)
$key = [SDKChecker.Core.GradleVersion]::Current
$checkedAt = [DateTimeOffset]::Parse('2026-12-26T12:00:00Z')
$entry = [SDKChecker.Core.ReleaseCache]::new($key, [string[]]@('9.9.4'), $checkedAt)
$prior = [SDKChecker.Core.ReleaseReport]::new([SDKChecker.Core.ReleaseCache[]]@($entry), [SDKChecker.Core.UpdateRow[]]@())
$checks = [SDKChecker.Core.ReleaseChecks]::new([SDKChecker.Infrastructure.ReleaseSource]::new($null))
$releases = $checks.CheckAsync($settings, $tools, $owners, $prior, $token).GetAwaiter().GetResult()
[Runtime.InteropServices.NativeLibrary]::Load("$bin\runtimes\win-x64\native\e_sqlite3.dll") | Out-Null
foreach ($dll in 'SQLitePCLRaw.core','SQLitePCLRaw.provider.e_sqlite3','SQLitePCLRaw.batteries_v2','Microsoft.Data.Sqlite') {
    [Reflection.Assembly]::LoadFrom("$bin\$dll.dll") | Out-Null
}
$db = Join-Path $review.FullName 'gradle-review.db'
$store = [SDKChecker.Infrastructure.Storage.SqliteScanStore]::new($db)
$details = [SDKChecker.Core.DesktopResults]::new($null, $owners)
$details.Settings = $settings
$details.Releases = $releases
$links = [SDKChecker.Core.ProjectLink[]]@($owners | ForEach-Object { $_.Match.Link;  $_.GradleRuntime.Link; $_.GradleCompiler.Link } | Where-Object { $_ })
$now = [DateTimeOffset]::UtcNow
$snapshot = [SDKChecker.Core.ScanSnapshot]::new('desktop:workspace', $now, $now, $tools, $links)
$snapshot.Desktop = $details
$store.SaveSettingsAsync($settings, $token).GetAwaiter().GetResult()
$store.SaveAsync($snapshot, 'Successful', $token).GetAwaiter().GetResult()
$saved = [SDKChecker.Infrastructure.Storage.SqliteScanStore]::new($db).LoadLatestDesktopAsync($token).GetAwaiter().GetResult()
$saved.ProjectLinks | Format-List ProjectPath,InstallationId,Evidence
$saved.Desktop.Releases.Rows | Select-Object Installed,Rule,Impact,Origin,CheckedAt,@{n='Stable';e={$_.Verdict.LatestStable}},@{n='Compatible';e={$_.Verdict.Compatible}} | Format-List
$saved.Desktop.Projects.Project.Gradle.Dependencies | Format-Table
```

Expect True and five links. The Kotlin root and included Groovy child each link to the same extracted 8.5-bin distribution and configured JDK 21. The child also links to compiler JDK 17. The PATH 8.4 installation has no project constraint. Both wrapper owners exclude 9.9.4 and retain the noon UTC timestamp with no known compatible alternative. Oracle release checks are unsupported. The dependency table separates implementation 1.0 from locked runtimeClasspath 1.1.

## Optional interactive owner check

```powershell
$desktop = (Resolve-Path 'src\SDKChecker.Desktop\bin\WI021\Debug\net10.0-windows\SDKChecker.Desktop.exe').Path
1..2 | ForEach-Object {
    Start-Process -FilePath $desktop -Environment @{SDKCHECKER_TEST_DB=$db} -Wait
}
```

Stay on saved results. Avoid Refresh and leave online checks off. Use Ctrl+Tab and Ctrl+Shift+Tab to compare Installed, Projects, Dependencies and Updates on both launches. Check focus visibility, scrolling, text wrapping and dark-mode readability at minimum width. Expect PATH and cache roles to remain separate, confirmed runtime configuration and inferred compiler evidence, unverified dependencies with unknown observed versions and advisory wrapper guidance without update controls. Close each window to continue.

## Clean up

```powershell
if ($review -and $review.Parent.FullName -eq 'D:\Project\SDKChecker\tests' -and
    $review.Name -match '^WI021-[a-f0-9-]{36}$' -and (Resolve-Path -LiteralPath $review.FullName).Path -eq $review.FullName) {
    Remove-Item -LiteralPath $review.FullName -Recurse -Force
}
Test-Path -LiteralPath $review.FullName
```

Expect False. Close PowerShell to release loaded assemblies.
