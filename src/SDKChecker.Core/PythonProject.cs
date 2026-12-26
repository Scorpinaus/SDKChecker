namespace SDKChecker.Core;

public sealed record PythonProject(IReadOnlyList<InstallationId> Interpreters, IReadOnlyList<string> Issues)
{
    public InstallationId? ConfiguredDefault { get; init; }

    public SdkMatch Match(string path)
    {
        if (ConfiguredDefault is { } id && Interpreters.Contains(id))
        {
            const string configured = "Confirmed VS Code default · .vscode/settings.json · python.defaultInterpreterPath. Active selection is unverified.";
            return new(SdkMatchStatus.Confirmed, configured, [id], new(path, id, configured));
        }
        const string evidence = "One adjacent virtual environment. Project use is inferred from location.";
        return Interpreters.Count switch
        {
            0 => new(SdkMatchStatus.Unavailable, "No verified local interpreter. PATH alone cannot establish project use.", [], null),
            1 when Issues.Count == 0 => new(SdkMatchStatus.Inferred, evidence, Interpreters, new(path, Interpreters[0], evidence)),
            _ => new(SdkMatchStatus.Ambiguous, "Multiple or incomplete environment choices.", Interpreters, null)
        };
    }
}
