# WI-012 Windows review

Use a fresh x64 PowerShell 7.6+ session on Windows with .NET 10 and the existing restored solution. Run blocks in order. Keep the same session through cleanup. No restore, package installation, drive enumeration, live registry call or inspected project script is required.

## Compulsory checks

### Build and test

```powershell
Set-Location D:\Project\SDKChecker
dotnet build SDKChecker.slnx --no-restore -m:1
if ($LASTEXITCODE) { throw 'Build failed' }
dotnet test SDKChecker.slnx --no-build -m:1
if ($LASTEXITCODE) { throw 'Tests failed' }
```

Expect five projects, zero warnings or errors, 140 Core and Infrastructure tests and 9 Desktop tests passing. Run in a normal Windows session that permits the existing temporary junction test. [ReleaseTests](SDKChecker.Tests/ReleaseTests.cs) intercepts HTTP with a fake handler. Only three distinct approved package URLs should be requested on the first enabled fixture refresh. Duplicate React declarations share one request. The disabled and empty approval cases make zero calls. Offline and malformed responses retain the previous successful timestamp across SQLite reload.

### Verify the restricted real folders

This calls discovery directly. It has no global installation detectors, fixed drives or pins. The synthetic matches below are only containers for dependency data.

```powershell
Set-Location D:\Project\SDKChecker
$ErrorActionPreference='Stop'
$bin=(Resolve-Path tests\SDKChecker.Tests\bin\Debug\net10.0).Path
foreach($dll in 'SDKChecker.Core','SemanticVersioning','SDKChecker.Infrastructure'){[Reflection.Assembly]::LoadFrom("$bin\$dll.dll") | Out-Null}
$roots=[string[]]@('D:\Project\SDKChecker','D:\Project\FactoryTwin','D:\Project\Character Creator\claude\character-creator')
$settings=[SDKChecker.Core.ScanSettings]::new($false,$roots,[string[]]@(),[string[]]@())
$token=[Threading.CancellationToken]::None
$found=[SDKChecker.Infrastructure.ProjectDiscovery]::new().DiscoverAsync($settings,[SDKChecker.Core.ProjectResult[]]@(),[Progress[string]]::new(),$token).GetAwaiter().GetResult()
"Projects $($found.Projects.Count) skipped $($found.Skipped.Count)"
$projects=[SDKChecker.Core.ProjectResult[]]@($found.Projects | ForEach-Object {
    "$($_.ProjectPath) packages $($_.Dependencies.Packages.Count)" | Out-Host
    [SDKChecker.Core.ProjectResult]::new($_,[SDKChecker.Core.SdkMatch]::new('MissingPin','fixture',[SDKChecker.Core.InstallationId[]]@(),$null))
})
$checks=[SDKChecker.Core.ReleaseChecks]::new([SDKChecker.Infrastructure.ReleaseSource]::new($null))
$report=$checks.CheckAsync($settings,[SDKChecker.Core.InstallationObservation[]]@(),$projects,$null,$token).GetAwaiter().GetResult()
$report.Rows | Group-Object Origin | Format-Table Count,Name
$report.Rows | Where-Object {$_.Key.Name -in 'simpy','semanticversioning','pytest'} | Format-Table Key,Installed,CheckedAt
```

Expect five .NET projects, five Python projects, one JavaScript package with no dependencies and zero skips in the reviewed checkout. The 90 package rows have no check time. FactoryTwin root shows observed simpy 4.1.2 and pytest 9.2.0. SDKChecker restore entries leave SemanticVersioning unobserved. Counts can change with local metadata.

### Compare temporary fixtures against simulated cache entries

```powershell
$review=New-Item -ItemType Directory -Path "tests\WI012-$([guid]::NewGuid())"
foreach($dir in 'Web\node_modules\react','Py\.venv\Lib\site-packages\flask-1.0.0.dist-info','Net\.nuget\packages\demo\1.0.0','Net\obj'){
    New-Item -ItemType Directory -Path "$review\$dir" -Force | Out-Null
}
Set-Content "$review\Web\package.json" '{"dependencies":{"react":"^1","@private/widget":"1"}}'
Set-Content "$review\Web\node_modules\react\package.json" '{"name":"react","version":"1.0.0"}'
Set-Content "$review\Py\requirements.txt" 'Flask>=1'
Set-Content "$review\Py\.venv\Lib\site-packages\flask-1.0.0.dist-info\METADATA" 'Name: Flask','Version: 1.0.0'
Set-Content "$review\Net\App.csproj" '<Project><ItemGroup><PackageReference Include="Demo" Version="[1.0.0]"/></ItemGroup></Project>'
Set-Content "$review\Net\obj\project.assets.json" '{"libraries":{"Demo/1.0.0":{"type":"package"}}}'
Set-Content "$review\Net\.nuget\packages\demo\1.0.0\demo.nuspec" '<package><metadata><id>Demo</id><version>1.0.0</version></metadata></package>'
$settings=[SDKChecker.Core.ScanSettings]::ForFolder($review.FullName)
$settings.PublicPackages='npm:react,nuget:demo,pypi:flask'
$stamp=[DateTimeOffset]::Parse('2026-01-01T00:00:00Z')
$cache=[SDKChecker.Core.ReleaseCache[]]@(
    foreach($pair in 'npm:react','nuget:demo','pypi:flask'){
        $source,$name=$pair.Split(':')
        $key=[SDKChecker.Core.ReleaseKey]::new($source,$name,'stable')
        $versions=if($name -eq 'demo'){[string[]]@('1.0.0')}else{[string[]]@('1.2.0','2.0.0','3.0.0-beta')}
        [SDKChecker.Core.ReleaseCache]::new($key,[string[]]@($versions),$stamp)
    }
)
$prior=[SDKChecker.Core.ReleaseReport]::new($cache,[SDKChecker.Core.UpdateRow[]]@())
function Read-ReviewVersions {
    $items=[SDKChecker.Infrastructure.ProjectDiscovery]::new().DiscoverAsync($settings,[SDKChecker.Core.ProjectResult[]]@(),[Progress[string]]::new(),$token).GetAwaiter().GetResult()
    $local=[SDKChecker.Core.ProjectResult[]]@($items.Projects | ForEach-Object {
        [SDKChecker.Core.ProjectResult]::new($_,[SDKChecker.Core.SdkMatch]::new('MissingPin','fixture',[SDKChecker.Core.InstallationId[]]@(),$null))
    })
    $script:reviewProjects=$local
    $script:result=$checks.CheckAsync($settings,[SDKChecker.Core.InstallationObservation[]]@(),$local,$prior,$token).GetAwaiter().GetResult()
    $result.Rows |
        ForEach-Object {"$($_.Key.Name) $($_.Installed) $($_.Verdict.Status) stable=$($_.Verdict.LatestStable) compatible=$($_.Verdict.Compatible) $($_.Origin) $($_.CheckedAt)"}
}
Read-ReviewVersions
Set-Content "$review\Web\node_modules\react\package.json" '{"name":"react","version":"1.1.0-beta.1"}'
Read-ReviewVersions
```

| Package | First verdict | Latest stable | Compatible |
| --- | --- | --- | --- |
| demo | Current | 1.0.0 | 1.0.0 |
| react | Incompatible | 2.0.0 | 1.2.0 |
| flask | Outdated | 2.0.0 | 2.0.0 |
| @private/widget | Unknown | blank | blank |

On the second print only React changes to Prerelease. The three approved rows show Disabled · cached and midnight UTC on January 1, 2026 on both passes. The private row has no timestamp.

## Optional checks

### Inspect the automated HTTP and tool cases individually

```powershell
dotnet test tests\SDKChecker.Tests\SDKChecker.Tests.csproj --no-build --filter 'FullyQualifiedName~ReleaseTests' --logger 'console;verbosity=detailed'
```

Expect 12 passing cases including a linked SDK candidate of 1.0.101, linked Node.js candidate of 1.2.0, current runtime, prerelease interpreter, cancelled request and offline recovery. All provider responses are simulated.

### Inspect a saved result in the Debug desktop

Seed an isolated database using the last compulsory fixture state. Expect True and 4.

```powershell
[Runtime.InteropServices.NativeLibrary]::Load("$bin\runtimes\win-x64\native\e_sqlite3.dll") | Out-Null
foreach($dll in 'SQLitePCLRaw.core','SQLitePCLRaw.provider.e_sqlite3','SQLitePCLRaw.batteries_v2','Microsoft.Data.Sqlite'){
    [Reflection.Assembly]::LoadFrom("$bin\$dll.dll") | Out-Null
}
$db=Join-Path $review.FullName 'review.db'
$store=[SDKChecker.Infrastructure.Storage.SqliteScanStore]::new($db)
$desktop=[SDKChecker.Core.DesktopResults]::new($null,$reviewProjects)
$desktop.Settings=$settings
$desktop.Releases=$result
$now=[DateTimeOffset]::UtcNow
$snapshot=[SDKChecker.Core.ScanSnapshot]::new('desktop:workspace',$now,$now,[SDKChecker.Core.InstallationObservation[]]@(),[SDKChecker.Core.ProjectLink[]]@())
$snapshot.Desktop=$desktop
$store.SaveAsync($snapshot,'Successful',$token).GetAwaiter().GetResult()
$store.LoadLatestDesktopAsync($token).GetAwaiter().GetResult().Desktop.Releases.Rows.Count
[Microsoft.Data.Sqlite.SqliteConnection]::ClearAllPools()
```

Open the Debug executable twice, closing the window after each inspection. Do **not** press F5 or click Refresh. This checks saved results without running machine inventory.

```powershell
$app=Join-Path $PWD 'src\SDKChecker.Desktop\bin\Debug\net10.0-windows\SDKChecker.Desktop.exe'
1..2 | ForEach-Object {
    Start-Process -FilePath $app -Environment @{SDKCHECKER_TEST_DB=$db} -Wait
}
```

Use Ctrl+Tab and Ctrl+Shift+Tab through all six tabs. In Settings verify both drive and online checks are off and only the temporary folder is selected. In Updates compare the four rows against the second print. Timestamps use local time and must agree across launches. In Dependencies check the separate declaration and observation for React. Resize to minimum width and verify keyboard focus, wrapping, scrolling and dark contrast.

## Compulsory cleanup

Close both fixture windows first. The guard limits removal to this session's generated directory.

```powershell
if ($review.Parent.FullName -eq 'D:\Project\SDKChecker\tests' -and $review.Name -match '^WI012-[a-f0-9-]{36}$') {
    Remove-Item -LiteralPath $review.FullName -Recurse -Force
}
Test-Path -LiteralPath $review.FullName
```

Expect False. Close the PowerShell session to unload the Debug assemblies.
