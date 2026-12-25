using System.Text.Json;
using SDKChecker.Core;

namespace SDKChecker.Infrastructure.Node;

internal sealed class NodeReader(CancellationToken token)
{
    private readonly Dictionary<string, string?> pins = new(StringComparer.OrdinalIgnoreCase);
    private static readonly (string File, string Manager)[] Locks =
    [
        ("package-lock.json", "npm"), ("npm-shrinkwrap.json", "npm"),
        ("yarn.lock", "yarn"), ("pnpm-lock.yaml", "pnpm"), ("pnpm-workspace.yaml", "pnpm")
    ];

    internal static async Task<string?> Text(string path, CancellationToken token, bool optional = true)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                throw new IOException($"Linked or offline metadata · {path}");
            using var stream = File.OpenRead(path);
            if (stream.Length > (optional ? 65536 : 4_000_000)) throw new InvalidDataException($"Oversized file · {path}");
            using var reader = new StreamReader(stream);
            return await reader.ReadToEndAsync(token).ConfigureAwait(false);
        }
        catch (FileNotFoundException) when (optional) { return null; }
    }

    public async Task<ProjectManifest> Read(string file, string boundary)
    {
        var folder = Path.GetDirectoryName(file)!;
        var requirements = new List<NodeRequirement>();
        var evidence = new List<string>();
        var managers = new HashSet<string>();
        var patterns = new List<string>();
        string? error = null, warning = null, declared = null;
        var language = File.Exists(Path.Combine(folder, "tsconfig.json")) ? "TypeScript (tsconfig.json)" : "JavaScript (package.json)";
        foreach (var (name, manager) in Locks)
        {
            if (!File.Exists(Path.Combine(folder, name))) continue;
            managers.Add(manager);
            evidence.Add(name);
        }
        try
        {
            foreach (var name in new[] { ".nvmrc", ".node-version" })
            for (var current = folder; current != null; current = Path.GetDirectoryName(current))
            {
                token.ThrowIfCancellationRequested();
                var path = Path.Combine(current, name);
                if (!pins.TryGetValue(path, out var value))
                    pins[path] = value = await Text(path, token).ConfigureAwait(false);
                if (value != null)
                {
                    requirements.Add(new(path, string.Join(" ", value.Split('\n').Select(line => line.Split('#')[0].Trim())
                        .Where(line => line.Length != 0))));
                    break;
                }
                if (current.Equals(boundary, StringComparison.OrdinalIgnoreCase)) break;
            }

            using var json = JsonDocument.Parse((await Text(file, token, false).ConfigureAwait(false))!,
                new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new JsonException("Expected a package object.");
            foreach (var field in new[] { "engines", "volta" })
            {
                if (!root.TryGetProperty(field, out var config)) continue;
                if (config.ValueKind != JsonValueKind.Object) throw new JsonException($"Expected {field} object.");
                if (config.TryGetProperty("node", out var rule))
                    requirements.Add(new(field + ".node", StringValue(rule)));
            }
            if (root.TryGetProperty("packageManager", out var pm))
            {
                var value = StringValue(pm);
                evidence.Insert(0, "packageManager = " + value);
                var parts = value.Split('@', 2);
                if (parts.Length == 2 && parts[0] is "npm" or "yarn" or "pnpm" &&
                    !string.IsNullOrWhiteSpace(parts[1]) && !parts[1].Contains('@'))
                {
                    declared = value;
                    managers.Add(parts[0]);
                }
                else warning = "Unsupported packageManager declaration.";
            }
            if (root.TryGetProperty("workspaces", out var work))
            {
                if (work.ValueKind == JsonValueKind.Object && work.TryGetProperty("packages", out var packages))
                    work = packages;
                if (work.ValueKind != JsonValueKind.Array) throw new JsonException("Expected workspace array.");
                foreach (var item in work.EnumerateArray()) patterns.Add(StringValue(item));
            }
            foreach (var field in new[] { "dependencies", "devDependencies" })
                if (root.TryGetProperty(field, out var deps) && deps.ValueKind == JsonValueKind.Object &&
                    deps.TryGetProperty("typescript", out _) && language.StartsWith("JavaScript"))
                    language = $"TypeScript inferred ({field}.typescript)";
        }
        catch (Exception e) when (e is JsonException or InvalidDataException or InvalidOperationException)
        {
            error = e.Message;
            patterns.Clear();
        }
        if (managers.Count > 1) warning = "Conflicting package manager evidence.";
        var managerName = declared ?? (warning != null ? "Unresolved" : managers.FirstOrDefault() ?? "Unknown");
        return new(file, [], null, null, error)
        {
            Node = new(language, requirements, managerName, evidence, patterns, [], warning)
        };
    }

    private static string StringValue(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString()! : throw new JsonException("Expected a string.");
}
