# WI-011 Windows review

## Compulsory checks

Use one fresh PowerShell 7.6+ session on Windows with the existing restored Debug solution. Only build and test SDKChecker. Do not install packages or run any inspected project. The read-only check calls discovery directly with fixed drives disabled and no pins. Run it before creating the fixtures.

```powershell
Set-Location D:\Project\SDKChecker
dotnet build SDKChecker.slnx --no-restore -m:1
if ($LASTEXITCODE) { throw 'Build failed' }
dotnet test SDKChecker.slnx --no-build -m:1
if ($LASTEXITCODE) { throw 'Tests failed' }
$ErrorActionPreference='Stop'
$bin=(Resolve-Path tests\SDKChecker.Tests\bin\Debug\net10.0).Path
foreach($dll in 'SDKChecker.Core','SemanticVersioning','SDKChecker.Infrastructure'){[Reflection.Assembly]::LoadFrom("$bin\$dll.dll") | Out-Null}
$roots=[string[]]@('D:\Project\SDKChecker','D:\Project\FactoryTwin','D:\Project\Character Creator\claude\character-creator')
$settings=[SDKChecker.Core.ScanSettings]::new($false,$roots,[string[]]@(),[string[]]@())
$timer=[Diagnostics.Stopwatch]::StartNew()
$r=[SDKChecker.Infrastructure.ProjectDiscovery]::new().DiscoverAsync($settings,[SDKChecker.Core.ProjectResult[]]@(),[Progress[string]]::new(),[Threading.CancellationToken]::None).GetAwaiter().GetResult()
$timer.Stop()
"Projects $($r.Projects.Count) skipped $($r.Skipped.Count) ms $($timer.ElapsedMilliseconds)"
foreach($p in $r.Projects){$d=$p.Dependencies; "$($p.ProjectPath) $($d.Frameworks) packages $($d.Packages.Count) notes $($d.Notes)";$d.Packages | Where-Object {$_.Declared -or $p.Python} | Format-Table Name,Declared,Locked,Observed,Status,Framework}
```

Expect zero warnings/errors and 136 passing tests. At review time the scoped check returned 11 projects and zero skips. Counts can change with local files.

- Five SDKChecker projects. Desktop and Desktop.Tests show WPF and net10.0-windows. Core declares SemanticVersioning 3.0.0. The restore selection alone leaves Observed empty and status Unverified.
- FactoryTwin root has seven matching locked and observed distributions including simpy 4.1.2 and pytest 9.2.0. Four nested requirements copies under outputs remain separate and unverified.
- Character Creator has a package.json and zero package entries.

Create temporary metadata only. No interpreter, npm, NuGet restore or server is needed. The Debug database is isolated for this session.

```powershell
Set-Location D:\Project\SDKChecker
$ErrorActionPreference = 'Stop'
$previousDb = $env:SDKCHECKER_TEST_DB
$review = Join-Path $PWD "tests\WI011-$([guid]::NewGuid())"
$scope = Join-Path $review 'fixtures'
$env:SDKCHECKER_TEST_DB = Join-Path $review 'review.db'
foreach ($dir in 'Net\obj','Net\.nuget\packages\demo\1.0.0','Web\node_modules\react',
    'Py\.venv\Lib\site-packages\flask-3.0.0.dist-info','Lock') {
    New-Item -ItemType Directory -Path "$scope\$dir" -Force | Out-Null
}
Set-Content "$scope\Net\Demo.csproj" '<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include="Demo" Version="[1.0.0]"/></ItemGroup></Project>'
Set-Content "$scope\Net\packages.lock.json" '{"dependencies":{"net10.0":{"Demo":{"resolved":"1.0.0"}}}}'
Set-Content "$scope\Net\obj\project.assets.json" '{"libraries":{"Demo/1.0.0":{"type":"package"}}}'
Set-Content "$scope\Net\.nuget\packages\demo\1.0.0\demo.nuspec" '<package><metadata><id>Demo</id><version>1.0.0</version></metadata></package>'
Set-Content "$scope\Web\tsconfig.json" '{}'
Set-Content "$scope\Web\package.json" '{"dependencies":{"react":"^18.0.0","absent":"1.0.0"}}'
Set-Content "$scope\Web\package-lock.json" '{"packages":{"node_modules/react":{"version":"18.2.0"}}}'
Set-Content "$scope\Web\node_modules\react\package.json" '{"name":"react","version":"18.3.0"}'
Set-Content "$scope\Py\requirements.txt" 'Flask>=3,<4','unknown_pkg==2.0'
Set-Content "$scope\Py\requirements-lock.txt" 'Flask==3.0.0'
Set-Content "$scope\Py\.venv\Lib\site-packages\flask-3.0.0.dist-info\METADATA" 'Name: Flask','Version: 3.0.0'
Set-Content "$scope\Lock\package-lock.json" '{"packages":{"node_modules/vue":{"version":"3.5.0"}}}'
$scope
$app = Join-Path $PWD 'src\SDKChecker.Desktop\bin\Debug\net10.0-windows\SDKChecker.Desktop.exe'
Start-Process -FilePath $app
```

1. **Before any refresh**, click Clear roots. Verify Settings has All ready fixed drives unchecked, no pins and no other roots. Add only the printed fixtures folder. Check the scope says one folder and zero pins. Press F5. Desktop refresh includes the normal Windows tool inventory. Do not select a drive.
2. Expect four current projects. The simulated Python metadata has no interpreter, so an unresolved interpreter is expected. No node_modules or virtual environment projects should appear. Open Dependencies and compare the rows below. A dash represents no evidence.
3. Use Ctrl+Tab and Ctrl+Shift+Tab across all five tabs. On Dependencies use Alt+I, type react, then clear the filter. Try Missing and check for two package rows. Tab to the list, use arrow keys and resize to the minimum. Verify readable dark text contrast, focus indicators, wrapped paths and scrolling.
4. Close the window, run `Start-Process -FilePath $app` again in the same session. Before F5 check the same data, selected folder and unchecked fixed drives are restored.

| Owner and package | Declared | Locked | Observed | Expected |
| --- | --- | --- | --- | --- |
| Net / Demo | [1.0.0] | 1.0.0 | 1.0.0 | Observed, with ASP.NET Core and net10.0 on the project |
| Web / react | ^18.0.0 | 18.2.0 | 18.3.0 | Conflicting, Framework, TypeScript owner |
| Web / absent | 1.0.0 | — | — | Missing |
| Py / flask | >=3,<4 | 3.0.0 | 3.0.0 | Observed, Framework |
| Py / unknown-pkg | ==2.0 | — | — | Missing |
| Lock / vue | — | 3.5.0 | — | Unverified, Framework, lock-only owner |

## Optional checks

With the fixture scope unchanged, run once and refresh.

```powershell
Set-Content "$scope\Web\node_modules\react\package.json" '{"name":"react","version":"18.2.0"}'
Set-Content "$scope\Net\packages.lock.json" '{'
New-Item -ItemType Directory "$scope\Py\venv" | Out-Null
```

React becomes Observed. Demo keeps its observed version with an empty Locked field and an invalid metadata note. Both Python rows become Unverified because two environment folders exist.

In Settings exclude the Web project using the path printed by the first command below. Refresh and expect stale Web cards. Remove the exclusion and refresh to restore them. For a cancellation window add the temporary projects below, press F5 then Esc immediately. If cancellation wins, the previous results remain. If the scan completes first, expect 500 more projects. Keep fixed drives unchecked.

```powershell
Join-Path $scope 'Web'
1..500 | ForEach-Object {
    $folder = New-Item -ItemType Directory -Path "$scope\batch\$_" -Force
    Set-Content "$folder\package.json" '{"dependencies":{"vue":"^3.0.0"}}'
}
```

## Cleanup

Close SDKChecker and use the original session. This removes only the generated review directory. Expect False.

```powershell
$env:SDKCHECKER_TEST_DB = $previousDb
$resolved = (Resolve-Path -LiteralPath $review).Path
if ($resolved -notmatch '^D:\\Project\\SDKChecker\\tests\\WI011-[0-9a-f-]{36}$') { throw 'Unexpected fixture path' }
Remove-Item -LiteralPath $resolved -Recurse -Force
Test-Path -LiteralPath $resolved
```
