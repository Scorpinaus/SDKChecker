using System.Text.Json;

namespace SDKChecker.Infrastructure;

internal sealed partial class DependencyReader
{
    private void NodePackages()
    {
        Json("package.json", root =>
        {
            foreach (var section in new[] { "dependencies", "devDependencies", "peerDependencies", "optionalDependencies" })
            {
                if (!root.TryGetProperty(section, out var entries)) continue;
                foreach (var entry in entries.EnumerateObject())
                {
                    var p = Get(entry.Name, section);
                    var rule = entry.Value.GetString() ?? throw new InvalidDataException();
                    p.Declared.Add(rule.Contains(':') || rule.Contains('/') || rule.Contains('@') || rule.Length > 256
                        ? "external or unsupported" : rule);
                    if (section == "dependencies") p.Required = true;
                    if (section == "optionalDependencies") p.Required = false;
                }
            }
        });
        foreach (var file in new[] { "npm-shrinkwrap.json", "package-lock.json" })
            Json(file, root =>
            {
                if (root.TryGetProperty("packages", out var entries))
                {
                    const string prefix = "node_modules/";
                    foreach (var entry in entries.EnumerateObject())
                    {
                        token.ThrowIfCancellationRequested();
                        if (!entry.Name.StartsWith(prefix, StringComparison.Ordinal) ||
                            entry.Name.Contains("/node_modules/", StringComparison.Ordinal) ||
                            !entry.Value.TryGetProperty("version", out var version)) continue;
                        Get(entry.Name[prefix.Length..], file).Locked.Add(VersionText(version.GetString()));
                    }
                }
                else foreach (var entry in root.GetProperty("dependencies").EnumerateObject())
                    Get(entry.Name, file).Locked.Add(VersionText(entry.Value.GetProperty("version").GetString()));
            });
        if (project.Node!.ManagerEvidence.Any(s => s is "pnpm-lock.yaml" or "yarn.lock"))
            notes.Add("Yarn and pnpm lock selections are unsupported.");
        Inspect("node_modules", () =>
        {
            if (Local("node_modules") is not { } tree || !Directory.Exists(tree))
            {
                if (packages.Count > 0) notes.Add("No local node_modules tree verified.");
                return;
            }
            foreach (var p in packages.Values)
            {
                var relative = $"node_modules/{p.Name}";
                Inspect(relative, () =>
                {
                    if (Local(relative) == null)
                    {
                        if (project.Node.Workspaces.Count == 0 && p.Required && !p.Declared.Contains("external or unsupported"))
                        {
                            p.Missing = true;
                            p.Sources.Add("absent from local node_modules");
                        }
                        return;
                    }
                    var file = relative + "/package.json";
                    Json(file, root =>
                    {
                        if (!string.Equals(root.GetProperty("name").GetString(), p.Name, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException();
                        if (root.TryGetProperty("private", out var flag) && flag.ValueKind != JsonValueKind.False)
                        p.Private = true;
                    p.Observed.Add(VersionText(root.GetProperty("version").GetString()));
                        p.Sources.Add(file);
                    });
                });
            }
        });
    }
}
