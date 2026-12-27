using System.Text.Json;
using System.Text.RegularExpressions;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Maven;

namespace SDKChecker.Infrastructure.Composer;

internal static class ComposerMetadata
{
    private static bool Package(string name) => name.Length <= 200 &&
        Regex.IsMatch(name, @"\A[a-z0-9]+(?:[_.-]+[a-z0-9]+)*/[a-z0-9]+(?:[_.-]+[a-z0-9]+)*\z", RegexOptions.NonBacktracking);

    private static void VirtualPackages(JsonElement item, HashSet<string> names)
    {
        foreach (var key in new[] { "provide", "replace" })
        {
            if (!item.TryGetProperty(key, out var values) || values.ValueKind != JsonValueKind.Object) continue;
            foreach (var pair in values.EnumerateObject())
            {
                var name = pair.Name.ToLowerInvariant();
                if (Package(name)) names.Add(name);
            }
        }
    }

    internal static ComposerProject Manifest(JsonElement root, Func<JsonElement, string> literal)
    {
        var rules = new List<ComposerRule>();
        var invalid = false;
        void Section(string key, JsonElement section)
        {
            if (section.ValueKind != JsonValueKind.Object) { invalid = true; return; }
            var names = new HashSet<string>();
            foreach (var pair in section.EnumerateObject())
            {
                var name = pair.Name.ToLowerInvariant();
                if (!names.Add(name)) invalid = true;
                var platform = name is "php" or "composer" or "composer-plugin-api" or "composer-runtime-api" ||
                    Regex.IsMatch(name, @"\A(?:ext-|lib-|php-)[a-z0-9_][-a-z0-9_.]{0,63}\z");
                if (!platform && (key == "config.platform" || !Package(name))) { invalid = true; continue; }
                rules.Add(new(key, name, key == "config.platform" && pair.Value.ValueKind == JsonValueKind.False
                    ? "disabled" : literal(pair.Value)));
            }
        }
        foreach (var key in new[] { "require", "require-dev", "conflict" })
            if (root.TryGetProperty(key, out var section)) Section(key, section);
        var indirect = root.TryGetProperty("repositories", out _);
        var customVendor = false;
        var virtualPackages = new HashSet<string>();
        VirtualPackages(root, virtualPackages);
        if (root.TryGetProperty("config", out var config) && config.ValueKind == JsonValueKind.Object)
        {
            if (config.TryGetProperty("platform", out var platform)) Section("config.platform", platform);
            customVendor = config.TryGetProperty("vendor-dir", out _);
        }
        return new([.. rules], [], [], "unverified", "unverified", null, indirect, invalid)
            { CustomVendor = customVendor, VirtualPackages = [.. virtualPackages] };
    }

    internal static ComposerProject Read(ComposerProject project, string directory, Func<string, bool> excluded,
        CancellationToken token, Action<string, string> skip)
    {
        var virtualPackages = project.VirtualPackages.ToHashSet();
        bool? dev = null;
        (ComposerPackage[] Items, string State) Load(string relative, bool installed)
        {
            var file = Path.Combine(directory, relative);
            token.ThrowIfCancellationRequested();
            if (excluded(file)) return ([], "excluded");
            try
            {
                MavenFiles.CheckUnlinked(file, directory, excluded);
                using var stream = File.OpenRead(file);
                if (stream.Length > 4 * 1024 * 1024) throw new InvalidDataException();
                using var json = JsonDocument.Parse(MavenFiles.ReadText(stream, (int)stream.Length),
                    new JsonDocumentOptions { MaxDepth = 48, AllowDuplicateProperties = false });
                var root = json.RootElement;
                var items = new List<ComposerPackage>();
                var provided = new HashSet<string>();
                void Packages(JsonElement array, bool development)
                {
                    foreach (var item in array.EnumerateArray())
                    {
                        token.ThrowIfCancellationRequested();
                        var name = item.GetProperty("name").GetString()?.ToLowerInvariant();
                        if (name == null || !Package(name) || items.Count >= 10000) throw new InvalidDataException();
                        var raw = item.GetProperty("version").GetString();
                        var version = raw?.StartsWith('v') == true ? raw[1..] : raw;
                        items.Add(new(name, PhpVersion.Numeric(version)?.ToString() ?? "unknown", development));
                        VirtualPackages(item, provided);
                    }
                }
                if (installed && root.ValueKind == JsonValueKind.Array)
                {
                    Packages(root, false);
                    virtualPackages.UnionWith(provided);
                    return ([.. items], "v1");
                }
                Packages(root.GetProperty("packages"), false);
                if (!installed && root.TryGetProperty("packages-dev", out var extra)) Packages(extra, true);
                if (installed && root.TryGetProperty("dev", out var mode)) dev = mode.GetBoolean();
                virtualPackages.UnionWith(provided);
                return ([.. items], installed ? "v2" : "read");
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return ([], "unverified"); }
            catch (Exception e) when (MavenFiles.Unreadable(e) || e is InvalidOperationException or KeyNotFoundException or JsonException)
            {
                skip(file, "Composer metadata unavailable or malformed");
                return ([], "unverified");
            }
        }
        var selection = Load("composer.lock", false);
        var observation = project.CustomVendor ? (Items: Array.Empty<ComposerPackage>(), State: "custom location unverified") :
            Load(Path.Combine("vendor", "composer", "installed.json"), true);
        return project with { Locked = selection.Items, LockState = selection.State, Observed = observation.Items,
            InstalledState = observation.State, DevMode = dev, VirtualPackages = [.. virtualPackages] };
    }
}
