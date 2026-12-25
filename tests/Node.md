# Windows Node.js review

## Compulsory checks

Use one PowerShell 7.6 session. The Debug application uses a new temporary database. Keep the session open through restart. No Node, NVM or package manager commands are necessary.

```powershell
Set-Location D:\Project\SDKChecker
dotnet restore SDKChecker.slnx
dotnet build SDKChecker.slnx --no-restore
dotnet test SDKChecker.slnx --no-build
pwsh -File tests/Compare-DotNet.ps1
dotnet run --file tests/Check-Desktop.cs
$nodes = @(where.exe node.exe 2>$null | ForEach-Object { (Get-Item -LiteralPath $_).VersionInfo })
$nodes | Format-List FileName,ProductName,ProductVersion
Get-ChildItem Env:NVM* -ErrorAction SilentlyContinue
$homes = @($env:NVM_HOME,$env:NVM_DIR,"$env:APPDATA\nvm","$env:LOCALAPPDATA\nvm","$HOME\.nvm")
foreach ($homeDir in $homes | Where-Object { $_ -and (Test-Path -LiteralPath $_) }) {
    Get-Content -LiteralPath "$homeDir\settings.txt" -ErrorAction SilentlyContinue |
        Select-String '^(root|path):'
    Get-ChildItem -Path "$homeDir\v*\node*.exe","$homeDir\versions\node\v*\node*.exe" -ErrorAction SilentlyContinue |
        Select-Object FullName,@{n='Version';e={$_.VersionInfo.ProductVersion}}
}
if ($env:NVM_SYMLINK) { Get-Item -LiteralPath $env:NVM_SYMLINK | Format-List FullName,LinkTarget }
$review = [IO.Directory]::CreateTempSubdirectory('SDKChecker-node-review-')
$oldDb = $env:SDKCHECKER_TEST_DB
$env:SDKCHECKER_TEST_DB = Join-Path $review.FullName 'review.db'
$exe = (Resolve-Path 'src/SDKChecker.Desktop/bin/Debug/net10.0-windows/SDKChecker.Desktop.exe').Path
$tree = $review.CreateSubdirectory('tree').FullName
$pin = $review.CreateSubdirectory('pin').FullName
$version = ($nodes | Where-Object ProductName -eq 'Node.js' | Select-Object -First 1).ProductVersion
if (!$version) { $version = '22.14.0' }
foreach ($d in 'web/packages/ui','web/packages/ui/nested','web/node_modules/ignored','yarn','mono/apps/api','missing','broken','conflict','dotnet') {
    $null = [IO.Directory]::CreateDirectory("$tree/$d")
}
Set-Content "$tree/web/package.json" '{"packageManager":"npm@10.0.0","workspaces":["packages/*"]}'
Set-Content "$tree/web/.nvmrc" $version
Set-Content "$tree/web/package-lock.json" '{}'
Set-Content "$tree/web/packages/ui/package.json" '{"engines":{"node":">=6"}}'
Set-Content "$tree/web/packages/ui/tsconfig.json" '{}'
Set-Content "$tree/web/packages/ui/nested/package.json" '{}'
Set-Content "$tree/web/node_modules/ignored/package.json" '{}'
Set-Content "$tree/yarn/package.json" '{"engines":{"node":"^22.0.0 || >=24"}}'
Set-Content "$tree/yarn/yarn.lock" ''
Set-Content "$tree/mono/package.json" '{"packageManager":"pnpm@9.0.0"}'
Set-Content "$tree/mono/pnpm-workspace.yaml" "packages:`n  - 'apps/*'"
Set-Content "$tree/mono/apps/api/package.json" '{"engines":{"node":">=0.0.0"}}'
Set-Content "$tree/missing/package.json" '{"engines":{"node":"999.0.0"}}'
Set-Content "$tree/broken/package.json" '{'
Set-Content "$tree/conflict/package.json" '{}'
Set-Content "$tree/conflict/.nvmrc" '18.0.0'
Set-Content "$tree/conflict/.node-version" '20.0.0'
Set-Content "$tree/dotnet/Demo.csproj" '<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>'
Set-Content "$tree/dotnet/global.json" '{"sdk":{"version":"10.0.303","rollForward":"disable"}}'
Set-Content "$pin/package.json" '{}'
Set-Content "$pin/.node-version" $version
$tree
"$pin\package.json"
Start-Process -FilePath $exe
```

1. Expect a clean build, passing tests and matching .NET listings. On first launch click **Clear roots** before F5. Refresh inventory only. Check Dashboard counts and Installed paths, versions, architectures and evidence. The reference PC had six .NET installations and five Node installations. Compare with your listings. The first node.exe on process PATH should be labeled active when recognized. Distinct paths with equal versions remain distinct.
2. If NVM is present, compare version folders and the current link target with Installed. Expect one entry per canonical executable, with separate NVM and PATH evidence if applicable. A configured folder alone cannot prove activation. With no NVM, record that live selection is unverified and use the automated NVM check below. Do not install or switch versions.
3. Add the printed tree folder and its web subfolder, then F5. Expect **10 projects** including one .NET project and nine package manifests. No duplicates or ignored dependency. Check net10.0, the 10.0.303 requirement and the inferred SDK link if installed once. Under Installed verify the reverse link. Missing SDKs should remain unresolved.
4. Verify web shows npm and its exact .nvmrc. The TypeScript ui member inherits npm and lists the web workspace, pin and range. Its nested JavaScript package remains separate. Check Yarn evidence from yarn.lock and pnpm inheritance on api. With the reference inventory expect ambiguous Yarn and api ranges, all compatible paths and no reverse links for these ambiguous projects. With one candidate expect Inferred and a reverse link. With none expect Unavailable. Check missing, broken and conflict show unavailable, invalid and conflicting evidence respectively.
5. Pin the printed external package.json in Projects and refresh. Expect 11 current projects. Exclude the pin folder in Settings and refresh. Expect 10 current projects and one stale pin without a current reverse link. Remove that exclusion, refresh and check the pin returns. Select **Save settings**.
6. Check Fluent dark surfaces, readable wrapped paths, scrolling, keyboard focus via Tab and Shift+Tab, Ctrl+Tab and Ctrl+Shift+Tab, and resizing down to the minimum. Check the status and warnings remain reachable.
7. Note the timestamp. Enable all fixed drives and press F5. Wait for folder progress and press Esc before saving. Expect cancellation, the same timestamp and unchanged results. Uncheck fixed drives and save settings. Close the window. Run the following to change the fixture while closed.

```powershell
Set-Content "$pin/.node-version" '999.0.0'
Start-Process -FilePath $exe
```

8. Expect saved settings, the same timestamp, pin, original requirement, unresolved results and links without a scan. Press F5 to see the pin change to Unavailable. Close the application.

## Optional checks

Run the first command when live NVM is unavailable. It exercises temporary fixtures including NVM settings, aliases, failures and cancellation. The other two commands measure elapsed time and WPF dispatcher intervals using temporary databases. The full scan can take minutes and covers every ready fixed drive.

```powershell
dotnet test tests/SDKChecker.Tests --no-build --filter FullyQualifiedName~NodeTests
dotnet run --file tests/Measure-Discovery.cs -- $tree
dotnet run --file tests/Measure-Discovery.cs -- --fixed
```

Expect passing tests, 10 projects with two workspace members for the tree, and machine-dependent counts for fixed drives. Dispatcher samples measure scheduling through view projection. Check actual rendering and input yourself.

## Finish

Restore the original process environment after closing all review windows. The final command prints the isolated temporary folder for inspection or later removal.

```powershell
$env:SDKCHECKER_TEST_DB = $oldDb
$review.FullName
```
