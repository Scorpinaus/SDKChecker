# WI-015 Windows review

Use a fresh PowerShell 7 window with the existing restored dependencies. Work in the same shell throughout. Close each application window before the next command. Only use the Debug simulation. If its title is missing, close immediately without refreshing. No real scanning, installer, elevation prompt or project change is expected.

## Compulsory

```powershell
Set-Location -LiteralPath 'D:\Project\SDKChecker'
dotnet build SDKChecker.slnx --no-restore -m:1 -p:BaseOutputPath=bin/WI015/
if ($LASTEXITCODE) { throw 'Build failed' }
dotnet test SDKChecker.slnx --no-build -m:1 -p:BaseOutputPath=bin/WI015/
if ($LASTEXITCODE) { throw 'Tests failed' }
```

Expect five projects, zero warnings and errors, 167 Core/Infrastructure and 21 Desktop tests passing (188 total), zero skipped. Use a normal Windows shell that permits the existing temporary junction fixture.

```powershell
$desktop = '.\src\SDKChecker.Desktop\bin\WI015\Debug\net10.0-windows\SDKChecker.Desktop.dll'
$review = [System.IO.Directory]::CreateTempSubdirectory('WI015-review-')
$env:SDKCHECKER_SIMULATION_DB = Join-Path $review.FullName 'history.db'
$env:SDKCHECKER_SIMULATION = 'success'
dotnet $desktop --simulate-winget
```

1. Check **WinGet simulation · Success** in the title. In Updates expect three cards. Only Fixture.Node offers **Preview update…**. Other is ambiguous and npm demo is advisory.
2. Check the dialog for machine scope, winget source, Windows path `C:\Fixture\Node\node.exe`, 20.0.0 → 22.0.0, possible elevation, inferred fixture project and incompatible ^20 requirement. Esc, Cancel and closing the dialog should each report **Preview cancelled** without adding history.
3. Explicitly confirm. During the four-second simulation try F5 and another preview, then press Esc promptly. Expect refresh and preview disabled until **Cancelled** appears. Expand **Recent simulation history** and check for one cancelled attempt. Installed still shows 20.0.0.
4. Confirm again and let it finish. Expect **Verified by rescan**, exit 0 and a new history entry above the cancellation. Installed shows 22.0.0 alongside 18.0.0. F5 preserves these versions. The completed target has no preview. Close the app.

```powershell
Test-Path -LiteralPath $env:SDKCHECKER_SIMULATION_DB
dotnet $desktop --simulate-winget
```

Expect True. Updates shows the two prior attempts, the fixture resets to 20.0.0 and a new confirmation is required. Close the app. For each launch below open Updates, confirm once, inspect the status and newest history entry, then close.

```powershell
$env:SDKCHECKER_SIMULATION = 'changed'
dotnet $desktop --simulate-winget
$env:SDKCHECKER_SIMULATION = 'failure'
dotnet $desktop --simulate-winget
$env:SDKCHECKER_SIMULATION = 'mismatch'
dotnet $desktop --simulate-winget
```

| Title mode | Expected result |
| --- | --- |
| Changed | Target changed after ownership was withdrawn. No process exit code or further preview for that target. |
| Failure | Execution failed, exit 42, output redacted. No fixture secret visible. |
| Mismatch | Verification mismatch despite exit 0. Installed still shows 20.0.0. |

## Optional

```powershell
undefined
if ($LASTEXITCODE) { throw 'Focused checks failed' }
$env:SDKCHECKER_SIMULATION = 'success'
dotnet $desktop --simulate-winget
```

Expect 21 Core/Infrastructure and 11 Desktop tests passing. Navigate with the tab strip arrows, use Alt+P and check Cancel focus, keyboard outlines, dark contrast and readable wrapping at minimum size. Tab to Confirm simulation and press Space. Close the main window during the delay. Expect cancellation, a saved outcome and the window remaining open until closed again.

```powershell
$bytes = [System.IO.File]::ReadAllBytes($env:SDKCHECKER_SIMULATION_DB)
[System.Text.Encoding]::UTF8.GetString($bytes).Contains('fixture-secret')
$review.FullName
```

Expect False and the temporary directory path. Close the PowerShell session to discard the environment overrides. The temporary database remains there for review. [Disposable validation](DisposableWinGetValidation.md) requires separate authorization.
