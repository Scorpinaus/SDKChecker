# WI-013 Windows review

Use a fresh x64 PowerShell 7.6+ session with .NET 10 and the existing restored solution. Run in order and keep the session open until cleanup. All test data stays under SDKChecker. The automated suite also uses disposable test directories. No restore, live release checks, installation, global probes or inspected project scripts are needed.

## Compulsory checks

### 1. Build and test in an isolated output directory

```powershell
Set-Location D:\Project\SDKChecker
dotnet build SDKChecker.slnx --no-restore -m:1 -p:BaseOutputPath=bin/WI013/
if ($LASTEXITCODE) { throw 'Build failed' }
dotnet test SDKChecker.slnx --no-build -m:1 -p:BaseOutputPath=bin/WI013/
if ($LASTEXITCODE) { throw 'Tests failed' }
```

Expect five projects with zero warnings and errors, 146 Core/Infrastructure and 11 Desktop tests passing. Use a Windows session that allows the existing temporary junction test.

### 2. Inspect the three approved trees

This helper calls discovery directly and uses only project-local observations plus explicitly supplied in-memory tools. The first call supplies no synthetic tools.

```powershell
Set-Location D:\Project\SDKChecker
$ErrorActionPreference='Stop'
$bin=(Resolve-Path tests\SDKChecker.Tests\bin\WI013\Debug\net10.0).Path
foreach($dll in 'SDKChecker.Core','SemanticVersioning','SDKChecker.Infrastructure'){
    [Reflection.Assembly]::LoadFrom("$bin\$dll.dll") | Out-Null
}
$token=[Threading.CancellationToken]::None
$checks=[SDKChecker.Core.ReleaseChecks]::new([SDKChecker.Infrastructure.ReleaseSource]::new($null))
function Read-ImpactScope($settings,[SDKChecker.Core.InstallationObservation[]]$extra,$prior) {
    if ($settings.AllFixed -or $settings.OnlineChecks -or $settings.Pins.Count) { throw 'Invalid scope' }
    $found=[SDKChecker.Infrastructure.ProjectDiscovery]::new().DiscoverAsync($settings,[SDKChecker.Core.ProjectResult[]]@(),[Progress[string]]::new(),$token).GetAwaiter().GetResult()
    "Projects $($found.Projects.Count) skipped $($found.Skipped.Count)"
    $script:tools=[SDKChecker.Core.InstallationObservation[]]@($found.LocalInstallations; $extra)
    $script:owners=[SDKChecker.Core.ProjectResult[]]@(
        foreach($project in $found.Projects){
            $match=if($project.Python){$project.Python.Match($project.ProjectPath)}
            elseif($project.Node){[SDKChecker.Core.NodeMatcher]::Match($project,'windows',$tools,$token)}
            else{[SDKChecker.Core.DotNetSdkMatcher]::Match($project,'windows',$tools,$token)}
            "$($match.Status) $($project.ProjectPath) packages $($project.Dependencies.Packages.Count)" | Out-Host
            [SDKChecker.Core.ProjectResult]::new($project,$match)
        }
    )
    $reverse=[SDKChecker.Core.UpdateImpact]::Reverse($owners)
    foreach($tool in $tools){
        "$($tool.Id.CanonicalLocation)"
        $reverse[$tool.Id] | Format-Table Confidence,Path -Wrap
    }
    $script:result=$checks.CheckAsync($settings,$tools,$owners,$prior,$token).GetAwaiter().GetResult()
}
$roots=[string[]]@('D:\Project\SDKChecker','D:\Project\FactoryTwin','D:\Project\Character Creator\claude\character-creator')
$scope=[SDKChecker.Core.ScanSettings]::new($false,$roots,[string[]]@(),[string[]]@())
Read-ImpactScope $scope @() $null
$result.Rows | Group-Object Origin | Format-Table Count,Name
$result.Rows | Where-Object {$_.Key.Name -in 'semanticversioning','simpy','pytest'} | Format-Table Rule,Installed,Impact -Wrap
```

Expect 11 projects and zero skips on the reviewed checkout. Five .NET projects and the JavaScript manifest have MissingPin. The JavaScript manifest has zero packages. FactoryTwin's requirements.txt is inferred against its adjacent interpreter. Four nested Python copies have no verified local interpreter. Expect 90 private or unapproved package comparisons and one disabled interpreter comparison. No stable metadata is available for the declared packages. Project counts can change with local files.

### 3. Compare four fixture projects with simulated releases

The copied executable is an inert Windows PE sample. Never launch it. The SDK and Node.js paths are synthetic. Approvals here only permit reading the simulated cache while online checks remain off.

```powershell
$review=New-Item -ItemType Directory -Path "tests\WI013-$([guid]::NewGuid())"
foreach($dir in 'Net','Web','Other','Py\.vscode','Py\.venv\Scripts','Py\.venv\Lib\site-packages\demo-1.0.0.dist-info','Web\node_modules\demo'){
    New-Item -ItemType Directory -Path "$review\$dir" -Force | Out-Null
}
Set-Content "$review\Net\App.csproj" '<Project><ItemGroup><PackageReference Include="Demo" Version="[1,2)"/></ItemGroup></Project>'
Set-Content "$review\Net\global.json" '{"sdk":{"version":"1.0.100","rollForward":"disable"}}'
Set-Content "$review\Web\package.json" '{"engines":{"node":"^1"},"dependencies":{"demo":"^1"}}'
Set-Content "$review\Web\node_modules\demo\package.json" '{"name":"demo","version":"1.0.0"}'
Set-Content "$review\Other\package.json" '{"engines":{"node":">=1"},"dependencies":{"demo":">=1"}}'
Set-Content "$review\Py\requirements.txt" 'demo>=1,<2','uncertain==1.*'
Set-Content "$review\Py\.venv\Lib\site-packages\demo-1.0.0.dist-info\METADATA" 'Name: demo','Version: 1.0.0'
Set-Content "$review\Py\.venv\pyvenv.cfg" 'version = 3.12.0'
Copy-Item "$PWD\src\SDKChecker.Desktop\bin\WI013\Debug\net10.0-windows\SDKChecker.Desktop.exe" "$review\Py\.venv\Scripts\python.exe"
Set-Content "$review\Py\.vscode\settings.json" '{"python.defaultInterpreterPath":"${workspaceFolder}/.venv/Scripts/python.exe"}'
$settings=[SDKChecker.Core.ScanSettings]::ForFolder($review.FullName)
$settings.PublicPackages='nuget:demo,npm:demo,pypi:demo,pypi:uncertain'
function New-ImpactTool($id,$location){
    $key=[SDKChecker.Core.InstallationId]::new('windows',$id,"$review\$location")
    [SDKChecker.Core.InstallationObservation]::new($key,'1.0.100',$key.CanonicalLocation,'fixture')
}
$extra=[SDKChecker.Core.InstallationObservation[]]@(
    New-ImpactTool dotnet-sdk sdk
    New-ImpactTool nodejs node
)
$cache=[SDKChecker.Core.ReleaseCache[]]@(
    foreach($pair in 'nuget:demo','npm:demo','pypi:demo','pypi:uncertain','nodejs:nodejs','dotnet-sdk:dotnet-sdk','python:python'){
        $source,$name=$pair.Split(':')
        $key=[SDKChecker.Core.ReleaseKey]::new($source,$name,'stable')
        $latest=switch($source){'dotnet-sdk'{'2.0.100'} 'python'{'3.14.0'} default{'2.0.0'}}
        [SDKChecker.Core.ReleaseCache]::new($key,[string[]]@('1.0.100',$latest),[DateTimeOffset]::Parse('2026-01-01T00:00:00Z'))
    }
)
$prior=[SDKChecker.Core.ReleaseReport]::new($cache,[SDKChecker.Core.UpdateRow[]]@())
Read-ImpactScope $settings $extra $prior
$result.Rows | ForEach-Object { "$($_.Key.Source) $($_.Key.Name) $($_.ProjectPath) $($_.Impact)" }
```

Expect four projects and zero skips. Compare each project line against the reverse lists. There are nine comparisons.

| Target | Expected result |
| --- | --- |
| SDK | Inferred for Net. The exact pin excludes 2.0.100. |
| Node.js | Inferred for Web and Other. Web excludes 2.0.0 and Other accepts it. |
| Python | Confirmed configured default for Py. Interpreter compatibility remains unknown. |
| NuGet demo | Net excludes 2.0.0 even though there is no observed version. |
| npm demo | Web excludes 2.0.0 and Other accepts it. |
| PyPI demo | Py excludes 2.0.0. |
| PyPI uncertain | The wildcard is unsupported. Expect Unknown. |

### 4. Save and reload the first comparison

```powershell
[Runtime.InteropServices.NativeLibrary]::Load("$bin\runtimes\win-x64\native\e_sqlite3.dll") | Out-Null
foreach($dll in 'SQLitePCLRaw.core','SQLitePCLRaw.provider.e_sqlite3','SQLitePCLRaw.batteries_v2','Microsoft.Data.Sqlite'){
    [Reflection.Assembly]::LoadFrom("$bin\$dll.dll") | Out-Null
}
$db=Join-Path $review.FullName 'review.db'
$store=[SDKChecker.Infrastructure.Storage.SqliteScanStore]::new($db)
$desktop=[SDKChecker.Core.DesktopResults]::new($null,$owners)
$desktop.Settings=$settings
$desktop.Releases=$result
$now=[DateTimeOffset]::UtcNow
$links=[SDKChecker.Core.ProjectLink[]]@($owners | ForEach-Object {$_.Match.Link})
$snapshot=[SDKChecker.Core.ScanSnapshot]::new('desktop:workspace',$now,$now,$tools,$links)
$snapshot.Desktop=$desktop
$store.SaveAsync($snapshot,'Successful',$token).GetAwaiter().GetResult()
$saved=$store.LoadLatestDesktopAsync($token).GetAwaiter().GetResult()
$saved.ProjectLinks.Count
$saved.Desktop.Releases.Rows | Group-Object {($_.Impact -split ' · ')[0]} | Format-Table Count,Name
[Microsoft.Data.Sqlite.SqliteConnection]::ClearAllPools()
```

Expect True, four links and nine impact rows grouped as five Incompatible, two Allowed by rule and two Unknown.

### 5. Add a second identical Node.js installation in memory

```powershell
$second=New-ImpactTool nodejs node2
Read-ImpactScope $settings ($extra + $second) $prior
$result.Rows | Where-Object {$_.Key.Source -eq 'nodejs'} | Format-Table Location,ProjectPath,Impact -Wrap
```

Both JavaScript projects now report Ambiguous. Both Node.js locations list both projects as Unresolved. Their two tool comparisons have blank ProjectPath and unknown impact. The Python and SDK links stay unchanged. This leaves the saved database from step 4 intact.

## Optional checks

### Run focused automated cases

```powershell
dotnet test SDKChecker.slnx --no-build -m:1 -p:BaseOutputPath=bin/WI013/ --filter 'FullyQualifiedName~ImpactTests|FullyQualifiedName~ExplicitWorkspaceDefault|FullyQualifiedName~ConfirmedAndCandidate|FullyQualifiedName~PackageImpact' --logger 'console;verbosity=detailed'
```

Expect six Core/Infrastructure and two Desktop passes. These cover stale data, conflicting or unsupported rules, exclusions, candidate identity, offline comparisons and owner grouping.

### Inspect saved cards and restart

Use the database from step 4. Close each window after inspection. Do not click Refresh or press F5 because that would run machine inventory.

```powershell
$app=Join-Path $PWD 'src\SDKChecker.Desktop\bin\WI013\Debug\net10.0-windows\SDKChecker.Desktop.exe'
1..2 | ForEach-Object {
    Start-Process -FilePath $app -Environment @{SDKCHECKER_TEST_DB=$db} -Wait
}
```

Use Ctrl+Tab and Ctrl+Shift+Tab to traverse all six tabs. Check that Installed shows one confirmed Python project and three inferred links across the SDK and Node.js. Compare Projects with step 3. Updates should have seven cards. Verify the two affected projects on both Node.js and npm demo, distinct NuGet and PyPI demo cards, and both unknown explanations. Check that January 1, 2026 at midnight UTC appears in local time across both launches. Resize to minimum width and check keyboard focus, scrolling, wrapping and dark contrast.

## Compulsory cleanup

Close any fixture windows. Remove only the generated folder, then close PowerShell to release assembly locks.

```powershell
if ($review.Parent.FullName -eq 'D:\Project\SDKChecker\tests' -and $review.Name -match '^WI013-[a-f0-9-]{36}$' -and
    (Resolve-Path -LiteralPath $review.FullName).Path -eq $review.FullName) {
    Remove-Item -LiteralPath $review.FullName -Recurse -Force
}
Test-Path -LiteralPath $review.FullName
```

Expect False.
