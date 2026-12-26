# Windows Python review

## Compulsory

Use a new PowerShell 7 session from the repository. Keep it open through restart. These commands use the local CPython 3.14 installation, create offline environments without pip and isolate the Debug database. If the executable has moved, set $python to a trusted installed CPython path.

```powershell
Set-Location D:\Project\SDKChecker
dotnet build SDKChecker.slnx --no-restore -m:1
dotnet test SDKChecker.slnx --no-build -m:1
dotnet run --file tests/Check-Desktop.cs
$review = [IO.Directory]::CreateTempSubdirectory('SDKChecker-python-')
$scope = Join-Path $review.FullName 'projects'
$python = "$env:LOCALAPPDATA\Programs\Python\Python314\python.exe"
if (!(Test-Path -LiteralPath $python)) { throw 'Set $python to a trusted CPython executable.' }
foreach ($name in 'Alpha','Beta','Broken','Plain','Both') {
    $dir = New-Item -ItemType Directory -Path "$scope\$name" -Force
    Set-Content "$dir\pyproject.toml" "[project]\nname = '$name'\nversion = '1.0'".Replace('\n',[Environment]::NewLine)
}
Set-Content "$scope\Alpha\requirements.txt" '# second marker'
Set-Content "$scope\Beta\package.json" '{}'
Set-Content "$scope\Plain\Demo.csproj" '<Project/>'
foreach ($folder in 'Alpha\.venv','Beta\venv','Both\.venv','Both\venv') {
    & $python -I -m venv --without-pip "$scope\$folder"
    if ($LASTEXITCODE) { throw "Failed to create $folder" }
}
New-Item -ItemType Directory "$scope\Broken\.venv\Scripts" | Out-Null
Copy-Item "$scope\Alpha\.venv\pyvenv.cfg" "$scope\Broken\.venv\pyvenv.cfg"
Set-Content "$scope\Alpha\.venv\package.json" '{}'
$oldPath = $env:Path
$oldVenv = $env:VIRTUAL_ENV
$oldDb = $env:SDKCHECKER_TEST_DB
$env:SDKCHECKER_TEST_DB = "$review\review.db"
$env:VIRTUAL_ENV = "$scope\Beta\venv"
$env:Path = "$scope\Alpha\.venv\Scripts;$scope\Beta\venv\Scripts;$oldPath"
where.exe python.exe
Get-Content "$scope\Alpha\.venv\pyvenv.cfg"
$scope
$exe = (Resolve-Path 'src/SDKChecker.Desktop/bin/Debug/net10.0-windows/SDKChecker.Desktop.exe').Path
Start-Process -FilePath $exe
```

1. In Settings clear All ready fixed drives. Add only the printed projects folder. Refresh. Expect seven current projects, five Python, one Node.js and one .NET. The second Alpha marker and package inside .venv must add no projects.
2. In Installed compare the first where.exe entry against Alpha. Alpha is active and Beta has a VIRTUAL_ENV hint. Four fixture interpreters have the same version at distinct paths. Alpha and Beta each show one inferred project and combine their PATH and local evidence. System installations remain separate. Other installed tools and warnings depend on the host.
3. In Projects check Alpha and Beta link to their own interpreter. Both shows two candidates without a link. Broken reports missing Scripts\python.exe. Plain has no local interpreter. Check Dashboard warnings, tab focus, arrow keys, scrolling, resizing and dark-mode contrast.
4. Close the application and reopen with the following command. Check the previous results and settings before refresh.

```powershell
Start-Process -FilePath $exe
```

5. Pin Alpha's requirements.txt, clear roots and refresh. Alpha remains current once. Other projects become stale and lose live links. Exclude Alpha's folder and refresh. Its pin should be reported excluded. Clear the exclusion and refresh to recover. Close the app.

## Optional

Run before cleanup in the same shell. Measure the tree and compare with an all-fixed-drive run if desired. The latter can take minutes. These use disposable databases.

```powershell
dotnet test tests/SDKChecker.Tests --no-build --filter FullyQualifiedName~PythonTests
dotnet run --file tests/Measure-Discovery.cs -- $scope
dotnet run --file tests/Measure-Discovery.cs -- --fixed
```

Repair Broken and reverse PATH precedence. Reopen, add the projects folder again and refresh. Broken should link and Beta should be active. For a cancellation check select all fixed drives, refresh and cancel during discovery. The last successful results should survive restart.

```powershell
& $python -I -m venv --without-pip "$scope\Broken\.venv"
$env:Path = "$scope\Beta\venv\Scripts;$scope\Alpha\.venv\Scripts;$oldPath"
where.exe python.exe
Start-Process -FilePath $exe
```

## Cleanup

Close the review app. Restore the session and remove only the unique disposable tree created above.

```powershell
$env:Path = $oldPath
$env:VIRTUAL_ENV = $oldVenv
$env:SDKCHECKER_TEST_DB = $oldDb
if ($review.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
    $review.Name.StartsWith('SDKChecker-python-')) {
    Remove-Item -LiteralPath $review.FullName -Recurse -Force
}
```
