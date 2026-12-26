# WI-022 Windows review

Use PowerShell 7.6+ from `D:\Project\SDKChecker` with the restored .NET 10 solution. The checks use fixture metadata, recorded release responses and the three approved project trees.

## Build and test

```powershell
Set-Location D:\Project\SDKChecker
dotnet build SDKChecker.slnx --no-restore -m:1 -p:BaseOutputPath=bin/WI022/
if ($LASTEXITCODE) { throw 'Build failed' }
dotnet test SDKChecker.slnx --no-build -m:1 -p:BaseOutputPath=bin/WI022/
if ($LASTEXITCODE) { throw 'Tests failed' }
pwsh -File work-items/Board.ps1 -Check
if ($LASTEXITCODE) { throw 'Board validation failed' }
```

Expect five projects built with zero warnings and errors, 194 Core/Infrastructure tests and 23 Desktop tests passing with zero skips. Run tests in a session that permits temporary directory junction creation. Board validation should report 29 items and WI-022 should show `review`.

To review the Maven and hidden WPF layout cases separately, run:

```powershell
dotnet test SDKChecker.slnx --no-build -m:1 -p:BaseOutputPath=bin/WI022/ --filter 'FullyQualifiedName~MavenTests|FullyQualifiedName~MavenCardsTests|FullyQualifiedName~ShellTests' --logger 'console;verbosity=detailed'
```

Expect 12 Core/Infrastructure fixture cases and two Desktop cases. The parent fixture has two modules, a 3.9.6 wrapper, a `[3.9,4)` Enforcer declaration, and separate JDK 17 and JAVA_HOME 21 evidence. Removing the cache leaves the request unresolved even with a 3.9.6 installation on PATH. The mixed tree exercises rejected entities, out-of-scope parents, inaccessible files, junctions, generated folders and existing Gradle Java and .NET discovery. The release fixture checks one fixed Apache request, prerelease filtering, independent owner impact, cache timestamps and stale links.

## Inspect the three approved trees

```powershell
$ErrorActionPreference = 'Stop'
$bin = (Resolve-Path 'tests\SDKChecker.Tests\bin\WI022\Debug\net10.0').Path
foreach ($dll in 'SDKChecker.Core','SemanticVersioning','SDKChecker.Infrastructure') {
    [Reflection.Assembly]::LoadFrom("$bin\$dll.dll") | Out-Null
}
$roots = [string[]]@('D:\Project\SDKChecker', 'D:\Project\FactoryTwin', 'D:\Project\Character Creator\claude\character-creator')
$settings = [SDKChecker.Core.ScanSettings]::new($false, $roots, [string[]]@(), [string[]]@())
$discovery = [SDKChecker.Infrastructure.ProjectDiscovery]::new()
$found = $discovery.DiscoverAsync($settings, [SDKChecker.Core.ProjectResult[]]@(), [Progress[string]]::new(), [Threading.CancellationToken]::None).GetAwaiter().GetResult()
"Projects $($found.Projects.Count) · Skipped $($found.Skipped.Count)"
$found.Projects | Select-Object ProjectPath, @{n='Family';e={
    if ($_.Maven) { 'Maven' } elseif ($_.Java) { 'Java' } elseif ($_.Python) { 'Python' } elseif ($_.Node) { 'Node.js' } else { '.NET' }
}} | Format-Table -Wrap
$found.Skipped
```

Expect five SDKChecker .NET projects, five FactoryTwin Python projects, one Character Creator Node.js project and zero skips on the reviewed checkout. Those trees contained no Maven POM. This command uses only project discovery.

## Inspect a saved fixture

Continue in the same PowerShell session. These commands write three temporary POMs and seed an isolated SQLite snapshot with fixture observations and a cached Maven 3 comparison.

```powershell
$review = New-Item -ItemType Directory -Path "tests\WI022-$([guid]::NewGuid())"
$appPom = Join-Path $review.FullName 'app\pom.xml'
$libPom = Join-Path $review.FullName 'lib\pom.xml'
$rootPom = Join-Path $review.FullName 'pom.xml'
foreach ($folder in 'app', 'lib', '.mvn\wrapper') {
    New-Item -ItemType Directory -Path (Join-Path $review.FullName $folder) | Out-Null
}
Set-Content -LiteralPath $rootPom @'
<project xmlns="http://maven.apache.org/POM/4.0.0">
  <modules><module>app</module><module>lib</module></modules>
  <properties><maven.compiler.release>11</maven.compiler.release></properties>
  <build><plugins>
    <plugin><artifactId>maven-enforcer-plugin</artifactId>
      <executions><execution><goals><goal>enforce</goal></goals>
        <configuration><rules><requireMavenVersion><version>[3.9,4)</version></requireMavenVersion></rules></configuration>
      </execution></executions>
    </plugin>
    <plugin><artifactId>maven-toolchains-plugin</artifactId>
      <configuration><toolchains><jdk><version>17</version><vendor>temurin</vendor></jdk></toolchains></configuration>
    </plugin>
  </plugins></build>
  <dependencyManagement><dependencies><dependency>
    <groupId>example</groupId><artifactId>managed</artifactId><version>2.0</version>
  </dependency></dependencies></dependencyManagement>
</project>
'@
Set-Content -LiteralPath $appPom @'
<project><parent><relativePath>../pom.xml</relativePath></parent><dependencies><dependency>
  <groupId>example</groupId><artifactId>direct</artifactId><version>${unset.version}</version><scope>test</scope>
</dependency></dependencies></project>
'@
Set-Content -LiteralPath $libPom '<project/>'
Set-Content -LiteralPath (Join-Path $review.FullName '.mvn\wrapper\maven-wrapper.properties') 'distributionUrl=https://repo.maven.apache.org/maven2/org/apache/maven/apache-maven/3.9.6/apache-maven-3.9.6-bin.zip'
$jdk17 = Join-Path $review.FullName 'jdk17'
$jdk21 = Join-Path $review.FullName 'jdk21'
$toolchains = Join-Path $review.FullName 'toolchains.xml'
Set-Content -LiteralPath $toolchains "<toolchains><toolchain><type>jdk</type><provides><version>17</version><vendor>temurin</vendor></provides><configuration><jdkHome>$jdk17</jdkHome></configuration></toolchain></toolchains>"
$settings = [SDKChecker.Core.ScanSettings]::ForFolder($review.FullName)
$settings.MavenToolchainsPath = $toolchains
$token = [Threading.CancellationToken]::None
$progress = [Progress[string]]::new()
$fixture = $discovery.DiscoverAsync($settings, [SDKChecker.Core.ProjectResult[]]@(), $progress, $token).GetAwaiter().GetResult()
$tools = [SDKChecker.Core.InstallationObservation[]]@(
    foreach ($spec in @(
        @{ Family = 'maven'; Home = (Join-Path $review.FullName 'cache'); Version = '3.9.6'; Source = 'Extracted Maven wrapper cache' }
        @{ Family = 'maven'; Home = (Join-Path $review.FullName 'cli'); Version = '3.9.6'; Source = 'First PATH mvn.cmd' }
        @{ Family = 'java'; Home = $jdk17; Version = '17.0.9'; Source = 'Observed JDK metadata' }
        @{ Family = 'java'; Home = $jdk21; Version = '21.0.2'; Source = 'JAVA_HOME' }
    )) {
        $id = [SDKChecker.Core.InstallationId]::new('windows', $spec.Family, $spec.Home)
        $row = [SDKChecker.Core.InstallationObservation]::new($id, $spec.Version, $spec.Home, $spec.Source)
        if ($spec.Family -eq 'maven') {
            $row.ComponentName = 'Apache Maven'
        } else {
            $row.ComponentName = 'Java JDK'
            $row.Java = [SDKChecker.Core.JavaInstallation]::new($true, 'Oracle', 'hotspot')
        }
        $row
    }
)
$owners = [SDKChecker.Core.ProjectResult[]]@(
    foreach ($p in $fixture.Projects) {
        $match = [SDKChecker.Core.MavenMatcher]::Match($p, 'windows', $tools, $token)
        $result = [SDKChecker.Core.ProjectResult]::new($p, $match)
        $result.MavenJdkMatch = [SDKChecker.Core.MavenMatcher]::MatchJdk($p, 'windows', $tools, $fixture.MavenToolchains, $token)
        $result
    }
)
$key = [SDKChecker.Core.MavenVersion]::Stable3
$checkedAt = [DateTimeOffset]::Parse('2026-12-26T12:00:00Z')
$entry = [SDKChecker.Core.ReleaseCache]::new($key, [string[]]@('3.10.3', '3.9.6', '4.0.0-rc-7'), $checkedAt)
$prior = [SDKChecker.Core.ReleaseReport]::new([SDKChecker.Core.ReleaseCache[]]@($entry), [SDKChecker.Core.UpdateRow[]]@())
$checks = [SDKChecker.Core.ReleaseChecks]::new([SDKChecker.Infrastructure.ReleaseSource]::new($null))
$releases = $checks.CheckAsync($settings, $tools, $owners, $prior, $token).GetAwaiter().GetResult()
[Runtime.InteropServices.NativeLibrary]::Load("$bin\runtimes\win-x64\native\e_sqlite3.dll") | Out-Null
foreach ($dll in 'SQLitePCLRaw.core','SQLitePCLRaw.provider.e_sqlite3','SQLitePCLRaw.batteries_v2','Microsoft.Data.Sqlite') {
    [Reflection.Assembly]::LoadFrom("$bin\$dll.dll") | Out-Null
}
$db = Join-Path $review.FullName 'maven-review.db'
$store = [SDKChecker.Infrastructure.Storage.SqliteScanStore]::new($db)
$details = [SDKChecker.Core.DesktopResults]::new($null, $owners)
$details.Settings = $settings
$details.Releases = $releases
$links = [SDKChecker.Core.ProjectLink[]]@($owners | ForEach-Object { $_.Match.Link; $_.MavenJdkMatch.Link } | Where-Object { $_ })
$now = [DateTimeOffset]::UtcNow
$snapshot = [SDKChecker.Core.ScanSnapshot]::new('desktop:workspace', $now, $now, $tools, $links)
$snapshot.Desktop = $details
$store.SaveSettingsAsync($settings, $token).GetAwaiter().GetResult()
$store.SaveAsync($snapshot, 'Successful', $token).GetAwaiter().GetResult()
$saved = [SDKChecker.Infrastructure.Storage.SqliteScanStore]::new($db).LoadLatestDesktopAsync($token).GetAwaiter().GetResult()
$saved.ProjectLinks | Format-List ProjectPath,InstallationId,Evidence
$saved.Desktop.Releases.Rows | Select-Object Installed,Rule,Impact,Origin,CheckedAt,@{n='Stable';e={$_.Verdict.LatestStable}},@{n='Compatible';e={$_.Verdict.Compatible}} | Format-List
```

Expect `True` and two links from the root POM. Maven 3.9.6 in the wrapper cache is inferred. An approved configuration maps the JDK toolchain request to the observed JDK 17. The root POM shows two modules and output release 11. JAVA_HOME is separately observed as JDK 21. The wrapper row excludes 3.10.3, lists compatible 3.9.6 and keeps the original noon UTC check time.

### Optional desktop inspection

```powershell
$desktop = (Resolve-Path 'src\SDKChecker.Desktop\bin\WI022\Debug\net10.0-windows\SDKChecker.Desktop.exe').Path
1..2 | ForEach-Object {
    Start-Process -FilePath $desktop -Environment @{SDKCHECKER_TEST_DB=$db} -Wait
}
```

Keep the app on the saved results and close each window after comparing the cards. Use Ctrl+Tab and Ctrl+Shift+Tab to reach Installed, Projects, Dependencies, Updates and Settings. Installed should show unique roles for first PATH Maven and the extracted cache, the inferred Maven reverse link, the confirmed JDK configuration, and the separate JAVA_HOME observation. Projects should show the module relationships, compiler output release and JDK request. Dependencies should display the managed declaration and the unverified direct test dependency with the literal `${unset.version}` and unknown observed version. Updates should retain the cached comparison and show advisory guidance. At minimum width, check text wrapping, scroll access, tab focus, the focusable toolchains field and dark-mode readability. Expect the same evidence on both launches.

### Clean up the fixture

```powershell
if ($review -and $review.Parent.FullName -eq 'D:\Project\SDKChecker\tests' -and
    $review.Name -match '^WI022-[a-f0-9-]{36}$' -and (Resolve-Path -LiteralPath $review.FullName).Path -eq $review.FullName) {
    Remove-Item -LiteralPath $review.FullName -Recurse -Force
}
Test-Path -LiteralPath $review.FullName
```

Expect `False`. Close PowerShell to release loaded build files.
