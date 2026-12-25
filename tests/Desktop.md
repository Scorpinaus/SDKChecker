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

1. Expect five projects, zero warnings or errors and all tests passing. The first
   launch prompts you to review Settings. Dashboard has no successful time,
   Installed and Projects have guidance, and Cancel is disabled.
2. Confirm All ready fixed drives is checked. **Click Clear roots before F5**
   to restrict this check to inventory. Compare Installed with both CLI listings and the
   comparison script. The reference PC has one x64 SDK 10.0.303, three x64
   runtimes 10.0.11 and two x86 runtimes 6.0.26. Inspect architecture, observed
   and canonical paths and listing commands. Dashboard should count six distinct .NET
   installations plus detected Node.js installations and show a successful time. Use your actual listings if changed.
3. Click Add folder and paste the printed review path plus \Empty into the picker.
   Confirm and refresh. Projects should explain that there are no project files.
   Cancel the picker once and check that selection stays unchanged.
4. Use Clear roots then Add folder for each change of folder below.
   Select Pinned and refresh. Projects should show Demo.csproj, both frameworks,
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
   Refresh now and expect a skipped location and a stale project retaining
   the previous evidence. The old reverse link should disappear from Installed.

   ```powershell
   Rename-Item -LiteralPath "$review/Pinned" -NewName 'Away'
   Start-Process -FilePath $exe
   ```

6. Restore the fixture, then select and refresh each of Missing, Unavailable,
   Unsupported and Invalid. Expect Missing SDK pin despite the parent global.json,
   Unavailable, Unsupported and Invalid manifest respectively. Each has one
   current Dashboard warning with evidence and no inferred link. Earlier
   projects outside the selection should be marked stale. Close and reopen with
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
   Close and reopen to verify Busy remains selected and the previous successful
   results remain visible.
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
   Choose Clear roots and refresh. Previous project details should now be stale.

9. Create nested and generated projects, then add both Tree and Tree/Child
   as roots. Pin Tree/Child/Child.fsproj under Projects. Save settings and
   reopen. Check both roots and the pin survived. Refresh and expect exactly
   two current projects, one pinned, both using Tree/global.json.

   ```powershell
   $null = $review.CreateSubdirectory('Tree/Child/obj')
   Set-Content "$review/Tree/global.json" $pin
   Set-Content "$review/Tree/Root.csproj" $xml
   Set-Content "$review/Tree/Child/Child.fsproj" $xml
   Set-Content "$review/Tree/Child/obj/Ignore.csproj" $xml
   # After saving and closing the window
   Start-Process -FilePath $exe
   ```

10. Exclude Tree/Child and refresh. Expect the pin to remain saved with a
    warning and stale evidence. Remove the exclusion, Clear roots and refresh.
    Only the pinned file should be current and it should have no SDK pin outside
    its own directory. Remove the pin before continuing.

## Optional checks

```powershell
dotnet run --file tests/Check-Desktop.cs
dotnet test SDKChecker.slnx --no-build --filter "FullyQualifiedName~DesktopScanTests|FullyQualifiedName~WorkspaceTests"
Set-Content "$review/Pinned/Second.fsproj" $xml
Set-Content "$review/Pinned/Third.vbproj" '<Project>'
$null = $review.CreateSubdirectory('Pinned/Nested')
Set-Content "$review/Pinned/Nested/Nested.csproj" $xml
dotnet run --file tests/Measure-Discovery.cs -- "$review/Tree"
```

Expect six installations on the reference PC, inferred 10.0.303 and Restored
matching snapshot. The filtered tests cover simulated ambiguity, cancellation,
migration, rollback and command recovery. Add Pinned and refresh. Expect
four current projects including Nested, three inferred links for a unique pin
and one invalid XML warning. No fixture needs to build.

To benchmark all ready fixed drives, run
`dotnet run --file tests/Measure-Discovery.cs -- --fixed`. This uses a
temporary database. It prints aggregate counts, elapsed time and the largest
interval between 25 ms WPF dispatcher timer ticks, including startup and
completion. It does not measure rendering or user input. If available, check
that a removable or mapped drive is only included after adding it explicitly.

After all checks close the desktop app and restore the session variable.
The printed temporary review directory can be discarded after review.

```powershell
$env:SDKCHECKER_TEST_DB = $previousDb
```
