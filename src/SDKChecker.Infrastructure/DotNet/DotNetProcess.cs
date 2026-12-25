using System.Diagnostics;

namespace SDKChecker.Infrastructure.DotNet;

internal record ListingResult(int ExitCode, string Output, string Error);

internal interface IDotNetProcess
{
    Task<ListingResult> ListAsync(string executable, string option, CancellationToken token);
}

internal sealed class DotNetProcess : IDotNetProcess
{
    public async Task<ListingResult> ListAsync(string executable, string option, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            ArgumentList = { option },
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(start) ?? throw new IOException($"Cannot start {executable}.");
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        try
        {
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            return new(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
            throw;
        }
    }
}
