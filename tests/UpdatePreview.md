# WI-014 Windows review

Historical instructions for the preview-only build. For the current Debug simulation use [WI-015 Windows review](UpdateExecution.md).

Use PowerShell 7 with the existing restored dependencies. The Debug simulation uses invented paths and in-memory results. It creates no fixture folders or user database. The automated SQLite test creates and removes its own temporary directory.

## Compulsory

From a normal PowerShell window, build and run the complete suite.

```powershell
Set-Location -LiteralPath 'D:\Project\SDKChecker'
dotnet build SDKChecker.slnx --no-restore -m:1 -p:BaseOutputPath=bin/WI014/
if ($LASTEXITCODE) { throw 'Build failed' }
dotnet test SDKChecker.slnx --no-build -m:1 -p:BaseOutputPath=bin/WI014/
if ($LASTEXITCODE) { throw 'Tests failed' }
```

Expect five projects, zero warnings and errors, 157 Core/Infrastructure and 16 Desktop tests passing (173 total), zero skipped. The existing junction test needs permission to create a temporary junction.

Launch the isolated Debug workspace.

```powershell
$desktop = '.\src\SDKChecker.Desktop\bin\WI014\Debug\net10.0-windows\SDKChecker.Desktop.dll'
dotnet $desktop --simulate-winget
```

1. Verify the title includes **WinGet simulation · in memory**. If it does not, close without refreshing. Choose **Updates**. Expect three cards and exactly one **Preview update…** button.
2. Open the preview. Expect **Simulation only. No update will run.** Check WinGet, package ID Fixture.Node, source winget, machine scope, Windows Node.js at `C:\Fixture\Node\node.exe`, 20.0.0 → 22.0.0, administrator rights required and possible elevation. Expect one inferred project `C:\Fixture\App\package.json` and an incompatible warning because ^20 excludes 22.0.0.
3. Press Esc. Expect **Preview cancelled. No update ran.** Repeat with Cancel and the window close button. Each dismissal leaves all three cards unchanged.
4. Reopen and explicitly choose **Confirm simulation**. Expect **Simulation confirmed for Fixture.Node. No update ran.** Check Installed still shows 20.0.0 and 18.0.0. There should be no installer, elevation prompt or project edit.
5. The Other installation must show **Ambiguous WinGet target** with manual path and version checks. The npm demo card must say **Advisory only** and mention the manifest and lockfile. Neither offers confirmation. Close the window.

## Optional

Repeat just the policy, simulation, temporary database and hidden layout checks.

```powershell
Set-Location -LiteralPath 'D:\Project\SDKChecker'
dotnet test SDKChecker.slnx --no-build -m:1 -p:BaseOutputPath=bin/WI014/ --filter 'FullyQualifiedName~UpdatePreviewTests|FullyQualifiedName~ShellTests'
```

Expect 11 Core and 6 Desktop tests passing. Then relaunch to check keyboard use and session isolation.

```powershell
dotnet '.\src\SDKChecker.Desktop\bin\WI014\Debug\net10.0-windows\SDKChecker.Desktop.dll' --simulate-winget
```

Verify the simulation title again. Expect no prior confirmation. Navigate to Updates with the tab strip arrow keys. Use Alt+P to open preview. Check initial Cancel focus, visible keyboard focus, dark-mode contrast, wrapping and vertical scrolling at minimum window size. Tab to Confirm simulation and press Space. Press F5 in this simulation only. Expect **Refresh complete**, unchanged versions and a fresh prompt on the next preview. Close the window to discard the session.
