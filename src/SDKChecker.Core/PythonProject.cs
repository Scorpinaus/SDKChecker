namespace SDKChecker.Core;

public sealed record PythonProject(IReadOnlyList<InstallationId> Interpreters, IReadOnlyList<string> Issues)
{
    public SdkMatch Match(string path)
    {
        const string evidence = "One adjacent virtual environment. Project use is inferred from location.";
        return Interpreters.Count switch
        {
            0 => new(SdkMatchStatus.Unavailable, "No verified local interpreter. PATH alone cannot establish project use.", [], null),
            1 when Issues.Count == 0 => new(SdkMatchStatus.Inferred, evidence, Interpreters, new(path, Interpreters[0], evidence)),
            _ => new(SdkMatchStatus.Ambiguous, "Multiple or incomplete environment choices.", Interpreters, null)
        };
    }
}
