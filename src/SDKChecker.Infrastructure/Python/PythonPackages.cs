using System.Text.RegularExpressions;

namespace SDKChecker.Infrastructure;

internal sealed partial class DependencyReader
{
    private void PythonPackages()
    {
        void Requirement(string line, string source, bool locked)
        {
            line = line.Split('#')[0].Trim();
            if (line.Length == 0 || (locked && line == "-r requirements.txt")) return;
            var match = Regex.Match(line, @"\A([A-Za-z0-9][A-Za-z0-9_.-]*)(?:\[[^\]]+\])?\s*([<>=!~][0-9a-zA-Z.,!~<>=*+ \-]*)?\z");
            if (!match.Success)
            {
                notes.Add($"{source} · Skipped unsupported requirement or directive.");
                return;
            }
            var rule = match.Groups[2].Value.Trim();
            var p = Get(match.Groups[1].Value, source);
            if (locked)
            {
                if (!rule.StartsWith("==", StringComparison.Ordinal)) throw new InvalidDataException();
                p.Locked.Add(VersionText(rule[2..].Trim()));
            }
            else
            {
                p.Declared.Add(rule.Length > 0 ? rule : "any");
                p.Required = true;
            }
        }

        foreach (var file in new[] { "requirements.txt", "requirements-lock.txt" })
            FileData(file, data =>
            {
                foreach (var line in data.Split('\n'))
                {
                    token.ThrowIfCancellationRequested();
                    Requirement(line, file, file == "requirements-lock.txt");
                }
            });
        FileData("pyproject.toml", data =>
        {
            // Only literal [project] dependency arrays. Do not evaluate build backends.
            var inProject = false;
            var reading = false;
            foreach (var raw in data.Split('\n'))
            {
                token.ThrowIfCancellationRequested();
                var line = raw.Split('#')[0].Trim();
                if (!reading && line.StartsWith('[')) inProject = line == "[project]";
                if (!inProject) continue;
                if (!reading)
                {
                    if (!Regex.IsMatch(line, @"^dependencies\s*=\s*\[")) continue;
                    line = line[(line.IndexOf('[') + 1)..];
                    reading = true;
                }
                while (line.TrimStart(' ', '\t', ',') is { Length: > 0 } part)
                {
                    if (part == "]") { reading = false; break; }
                    if (part[0] is not ('"' or '\'') || part.IndexOf(part[0], 1) < 0) throw new InvalidDataException();
                    var end = part.IndexOf(part[0], 1);
                    Requirement(part[1..end], "pyproject.toml", false);
                    line = part[(end + 1)..];
                }
            }
            if (reading) throw new InvalidDataException();
        });
        if (packages.Count == 0) return;
        var sites = new List<string>();
        foreach (var name in new[] { ".venv", "venv" })
        {
            if (!Inspect(name, () =>
            {
                if (Local(name) != null) sites.Add(name);
            })) return;
        }
        if (sites.Count != 1)
        {
            notes.Add("No unique local Python environment.");
            return;
        }
        var site = sites[0] + "/Lib/site-packages";
        Inspect(site, () =>
        {
            if (Local(site) is not { } directory)
            {
                notes.Add("Local site-packages unavailable.");
                return;
            }
            var complete = true;
            foreach (var entry in Directory.EnumerateDirectories(directory, "*.dist-info"))
            {
                token.ThrowIfCancellationRequested();
                var relative = site + "/" + Path.GetFileName(entry) + "/METADATA";
                var valid = false;
                FileData(relative, data =>
                {
                    string? name = null, version = null;
                    foreach (var line in data.Split('\n'))
                    {
                        if (string.IsNullOrWhiteSpace(line)) break;
                        if (line.StartsWith("Name:", StringComparison.OrdinalIgnoreCase)) name = line[5..].Trim();
                        if (line.StartsWith("Version:", StringComparison.OrdinalIgnoreCase)) version = line[8..].Trim();
                    }
                    if (string.IsNullOrEmpty(name)) throw new InvalidDataException();
                    var observed = VersionText(version);
                    if (packages.TryGetValue(Regex.Replace(name, "[-_.]+", "-"), out var p))
                    {
                        p.Observed.Add(observed);
                        p.Sources.Add(relative);
                    }
                    valid = true;
                });
                complete &= valid;
            }
            if (!complete) notes.Add("Incomplete distribution metadata · absence unverified.");
            else foreach (var p in packages.Values.Where(p => p.Required && p.Observed.Count == 0))
            {
                p.Missing = true;
                p.Sources.Add($"absent from {site} distribution metadata");
            }
        });
    }
}
