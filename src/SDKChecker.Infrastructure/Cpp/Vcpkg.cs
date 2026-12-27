using System.Text.Json;
using System.Text.RegularExpressions;

namespace SDKChecker.Infrastructure.Cpp;

internal static class Vcpkg
{
    private static string Literal(string? value) => value != null &&
        Regex.IsMatch(value, @"\A[a-zA-Z0-9][a-zA-Z0-9+._#-]{0,127}\z") ? value : throw new InvalidDataException();

    internal static IEnumerable<string> Manifest(JsonElement root)
    {
        if (root.TryGetProperty("builtin-baseline", out var baseline))
        {
            var hash = baseline.GetString() ?? "";
            if (!Regex.IsMatch(hash, @"\A[a-f0-9]{40}\z")) throw new InvalidDataException();
            yield return $"Baseline {hash} · not a lock";
        }
        foreach (var dependency in Dependencies(root)) yield return dependency;
        if (root.TryGetProperty("default-features", out var defaults))
            foreach (var feature in defaults.EnumerateArray()) yield return "Default feature " + Literal(feature.GetString());
        if (root.TryGetProperty("features", out var features))
            foreach (var feature in features.EnumerateObject())
            {
                var name = Literal(feature.Name);
                yield return $"Feature {name} · activation unknown";
                foreach (var dependency in Dependencies(feature.Value)) yield return $"{name} · {dependency}";
            }
        if (root.TryGetProperty("overrides", out var overrides))
            foreach (var item in overrides.EnumerateArray())
            {
                var version = item.EnumerateObject().Where(p => p.Name is "version" or "version-string" or "version-semver" or "version-date").ToArray();
                if (version.Length != 1) throw new InvalidDataException();
                var port = item.TryGetProperty("port-version", out var number) && number.TryGetInt32(out var n) ? $"#{n}" : "";
                yield return $"Override {Literal(item.GetProperty("name").GetString())} {Literal(version[0].Value.GetString())}{port}";
            }
    }

    private static IEnumerable<string> Dependencies(JsonElement owner)
    {
        if (!owner.TryGetProperty("dependencies", out var dependencies)) yield break;
        foreach (var dep in dependencies.EnumerateArray())
        {
            if (dep.ValueKind == JsonValueKind.String) { yield return Literal(dep.GetString()); continue; }
            var name = Literal(dep.GetProperty("name").GetString());
            if (dep.TryGetProperty("features", out var features))
                name += "[" + string.Join(",", features.EnumerateArray().Select(f => Literal(f.GetString()))) + "]";
            if (dep.TryGetProperty("version>=", out var min)) name += " >= " + Literal(min.GetString());
            if (dep.TryGetProperty("default-features", out var defaults) && !defaults.GetBoolean()) name += " · no defaults";
            if (dep.TryGetProperty("host", out var host) && host.GetBoolean()) name += " · host";
            if (dep.TryGetProperty("platform", out _)) name += " · platform conditional";
            yield return name;
        }
    }

    internal static IReadOnlyList<string> Status(string text, CancellationToken token)
    {
        var rows = new List<string>();
        var fields = new Dictionary<string, string>();
        using var reader = new StringReader(text);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var line = reader.ReadLine();
            if (string.IsNullOrWhiteSpace(line))
            {
                if (fields.GetValueOrDefault("Status") == "install ok installed")
                {
                    var feature = fields.TryGetValue("Feature", out var f) ? $"[{Literal(f)}]" : "";
                    var version = fields.TryGetValue("Version", out var v) ? Literal(v) : "unknown";
                    rows.Add($"{Literal(fields.GetValueOrDefault("Package"))}{feature} {version} · {Literal(fields.GetValueOrDefault("Architecture"))}");
                    if (rows.Count > 10000) throw new InvalidDataException();
                }
                fields.Clear();
                if (line == null) break;
            }
            else if (!char.IsWhiteSpace(line[0]))
            {
                var separator = line.IndexOf(':');
                if (separator <= 0 || !fields.TryAdd(line[..separator], line[(separator + 1)..].Trim())) throw new InvalidDataException();
            }
        }
        return rows;
    }
}
