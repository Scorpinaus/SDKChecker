# SDKChecker

Personal Windows utility for tracking development tools, project dependencies and available updates.

## Build and test

Use Windows with the .NET 10 SDK and access to NuGet.org for the first restore.
Run these commands from the repository root.

```powershell
dotnet restore SDKChecker.slnx
dotnet build SDKChecker.slnx --no-restore
dotnet test SDKChecker.slnx --no-build
```

Run `dotnet run --project src/SDKChecker.Desktop` to open the desktop shell.
Use Ctrl+Tab and Ctrl+Shift+Tab to cycle through Dashboard, Installed and Projects.
Refresh is disabled until scanning is available.

## Projects

- [Core](src/SDKChecker.Core) owns platform-independent models and rules.
- [Infrastructure](src/SDKChecker.Infrastructure) implements discovery and storage using Core.
- [Desktop](src/SDKChecker.Desktop) hosts WPF and connects Core and Infrastructure.
- [Tests](tests/SDKChecker.Tests) covers Core and Infrastructure with xUnit.
- [Desktop tests](tests/SDKChecker.Desktop.Tests) exercise WPF navigation and layout without opening a window.
