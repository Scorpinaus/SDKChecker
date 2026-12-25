# Desktop verification on Windows

## Compulsory checks

Use one PowerShell 7.6 session. Run the app from the repository, outside the
fixtures. These commands create fresh temporary files. The Debug build honors
SDKCHECKER_TEST_DB so the review leaves your normal database alone. Keep the
session open until the restart checks finish.

```powershell
Set-Location D:\Project\SDKChecker
dotnet restore SDKChecker.slnx
dotnet build SDKChecker.slnx --no-restore
dotnet test SDKChecker.slnx --no-build
dotnet --list-sdks
dotnet --list-runtimes
pwsh -File tests/Compare-DotNet.ps1
$review = [IO.Directory]::CreateTempSubdirectory('SDKChecker-review-')
$previousDb = $env:SDKCHECKER_TEST_DB
$env:SDKCHECKER_TEST_DB = Join-Path $review.FullName 'review.db'
$exe = (Resolve-Path 'src/SDKChecker.Desktop/bin/Debug/net10.0-windows/SDKChecker.Desktop.exe').Path
$xml = '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFrameworks>net8.0;net10.0</TargetFrameworks></PropertyGroup></Project>'
$pin = '{"sdk":{"version":"10.0.303","rollForward":"disable"}}'
foreach ($name in 'Empty','Pinned','Missing','Unavailable','Unsupported','Invalid','Busy') {
    $dir = $review.CreateSubdirectory($name).FullName
    if ($name -ne 'Empty') { Set-Content "$dir/Demo.csproj" $xml }
}
Set-Content "$review/Pinned/global.json" $pin
Set-Content "$review/Unavailable/global.json" '{"sdk":{"version":"99.0.999","rollForward":"disable"}}'
Set-Content "$review/Unsupported/global.json" '{"sdk":{"version":"10.0.303","rollForward":"unknown"}}'
Set-Content "$review/Invalid/global.json" '{'
Set-Content "$review/global.json" $pin
$review.FullName
Start-Process -FilePath $exe
```

1. Expect five projects, zero warnings or errors and 78 passing tests. The first
   launch should say Ready for first refresh. Dashboard has no successful time,
   Installed and Projects have guidance, and Cancel is disabled.
2. Press F5 with no folder. Compare Installed with both CLI listings and the
   comparison script. The reference PC has one x64 SDK 10.0.303, three x64
   runtimes 10.0.11 and two x86 runtimes 6.0.26. Inspect architecture, observed
   and canonical paths and listing commands. Dashboard should count six distinct
   installations and show a successful time. Use your actual listings if changed.
3. Click Folder and paste the printed review path plus \Empty into the picker.
   Confirm and refresh. Projects should explain that there are no project files.
   Cancel the picker once and check that selection stays unchanged.
4. Select Pinned and refresh. Projects should show Demo.csproj, both frameworks,
   the local global.json, pin, disable policy and an **Inferred** SDK path.
   Installed should list Demo.csproj under that same SDK. Multiple matching roots
   should show Ambiguous and candidates without a link. If 10.0.303 is absent,
   expect Unavailable. For a positive test replace the pin with a unique listed SDK
   using the following command and refresh.

   ```powershell
   $version = (dotnet --list-sdks | Select-Object -First 1).Split(' ')[0]
   Set-Content "$review/Pinned/global.json" ($pin.Replace('10.0.303',$version))
   ```

5. Record the time and path. Close the window, then run the next block. Expect
   Showing saved results with the same time, project, evidence and reverse link,
   even though the folder is temporarily absent. No discovery should begin.
   Refresh now and expect an error with the previous data intact.

   ```powershell
   Rename-Item -LiteralPath "$review/Pinned" -NewName 'Away'
   Start-Process -FilePath $exe
   ```

6. Restore the fixture, then select and refresh each of Missing, Unavailable,
   Unsupported and Invalid. Expect Missing SDK pin despite the parent global.json,
   Unavailable, Unsupported and Invalid manifest respectively. Each has one
   Dashboard warning with evidence and no inferred link. Close and reopen with
   the command below after Invalid. Verify the same unresolved evidence and time.

   ```powershell
   Rename-Item -LiteralPath "$review/Away" -NewName 'Pinned'
   ```

   After inspecting Invalid and closing the window, run

   ```powershell
   Start-Process -FilePath $exe
   ```

7. Prepare a longer scan. Select Busy, refresh and press Esc or Cancel while
   project progress is advancing. Try F5 again during the scan. Refresh and
   folder controls should stay disabled, tabs should respond and no second scan
   should start. Expect Cancelled and the previous time, counts and warning.
   Close and reopen to verify the last successful selection and results.
   If the scan finishes before cancellation, refresh Invalid again and repeat
   with more files. Cancellation after commit begins may finish as success.

   ```powershell
   1..3000 | ForEach-Object { Set-Content "$review/Busy/Test$_.csproj" $xml }
   ```

   After cancelling and closing the window, run

   ```powershell
   Start-Process -FilePath $exe
   ```

8. Check the dark theme, visible focus, tab order, arrow keys, Enter or Space,
   F5 and Esc. With focus in the tabs use Ctrl+Tab and Ctrl+Shift+Tab. Resize
   from normal to minimum and back on every tab. Confirm selection persists,
   long paths wrap in cards, lists scroll and error text remains accessible.
   Choose Clear and refresh to return to inventory only.

## Optional checks

```powershell
dotnet run --file tests/Check-Desktop.cs
dotnet test SDKChecker.slnx --no-build --filter "FullyQualifiedName~DesktopScanTests|FullyQualifiedName~WorkspaceTests"
Set-Content "$review/Pinned/Second.fsproj" $xml
Set-Content "$review/Pinned/Third.vbproj" '<Project>'
$null = $review.CreateSubdirectory('Pinned/Nested')
Set-Content "$review/Pinned/Nested/Ignored.csproj" $xml
```

Expect six installations on the reference PC, inferred 10.0.303 and Restored
matching snapshot. The filtered tests cover simulated ambiguity, cancellation,
migration, rollback and command recovery. Refresh Pinned in the app. Expect
three projects, two inferred links for a unique pin, one invalid XML warning
and no nested project. No fixture needs to build.

After all checks close the desktop app and restore the session variable.
The printed temporary review directory can be discarded after review.

```powershell
$env:SDKCHECKER_TEST_DB = $previousDb
```

