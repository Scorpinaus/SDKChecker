using System.Text.Json;
using System.Text.RegularExpressions;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Java;
using SDKChecker.Infrastructure.Maven;

namespace SDKChecker.Infrastructure.Cpp;

internal sealed class CppProjects(Func<string, bool> excluded, CancellationToken token)
{
    private readonly Dictionary<string, string> files = new(StringComparer.OrdinalIgnoreCase);
    private const int Limit = 512 * 1024;

    private static bool Source(string file) => Path.GetExtension(file).ToLowerInvariant() is ".cpp" or ".cc" or ".c" or ".cxx";
    internal static bool Marker(string file) => Source(file) || Path.GetExtension(file).Equals(".vcxproj", StringComparison.OrdinalIgnoreCase)
        || Path.GetFileName(file).ToLowerInvariant() is "cmakepresets.json" or "cmakelists.txt" or "vcpkg.json";
    internal void Observe(string file, string boundary) => files.TryAdd(file, boundary);

    internal void Collect(Dictionary<string, ProjectManifest> found, Action<string, string> skip)
    {
        foreach (var group in files.Keys.GroupBy(f => Path.GetDirectoryName(f)!, StringComparer.OrdinalIgnoreCase))
        {
            var markers = group.Where(f => !Source(f)).ToArray();
            var presets = markers.Any(f => Path.GetFileName(f).Equals("CMakePresets.json", StringComparison.OrdinalIgnoreCase));
            foreach (var file in markers.Length == 0 ? group.Order(StringComparer.OrdinalIgnoreCase).Take(1) : markers)
            {
                token.ThrowIfCancellationRequested();
                var boundary = files[file];
                var declarations = new List<string>();
                var observations = new List<string>();
                CppConfiguration[] configurations = [];
                try
                {
                    MavenFiles.CheckUnlinked(file, boundary, excluded);
                    switch (Path.GetFileName(file).ToLowerInvariant())
                    {
                        case "cmakelists.txt":
                            if (presets) continue;
                            declarations.Add("CMake project · build scripts unevaluated");
                            break;
                        case "cmakepresets.json":
                            using (var doc = Json(file)) configurations = Presets(doc.RootElement).ToArray();
                            break;
                        case "vcpkg.json":
                            using (var doc = Json(file)) declarations.AddRange(Vcpkg.Manifest(doc.RootElement));
                            var status = Path.Combine(group.Key, @"vcpkg_installed\vcpkg\status");
                            try
                            {
                                MavenFiles.CheckUnlinked(status, group.Key, excluded);
                                using var stream = File.OpenRead(status);
                                observations.AddRange(Vcpkg.Status(MavenFiles.ReadText(stream, 4 * 1024 * 1024), token));
                            }
                            catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException) { }
                            catch (Exception e) when (MavenFiles.Unreadable(e)) { skip(status, "vcpkg status unavailable"); }
                            break;
                        default:
                            if (Source(file)) declarations.Add("Loose C/C++ sources");
                            else configurations = VisualStudio(file, boundary).ToArray();
                            break;
                    }
                }
                catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or InvalidDataException or System.Xml.XmlException)
                {
                    declarations.Clear();
                    declarations.Add("Invalid or oversized C/C++ metadata");
                    skip(file, declarations[0]);
                }
                catch (Exception e) when (MavenFiles.Unreadable(e)) { skip(file, "C/C++ file unavailable"); continue; }
                found[file] = new(file, [], null, null) { Cpp = new(configurations, declarations, observations) };
            }
        }
    }

    private static JsonDocument Json(string file)
    {
        using var stream = File.OpenRead(file);
        return JsonDocument.Parse(MavenFiles.ReadText(stream, Limit), new JsonDocumentOptions { AllowDuplicateProperties = false });
    }

    private static string? Target(string? value) => value?.ToLowerInvariant() switch
    {
        "win32" or "x86" => "x86", "x64" => "x64", "arm64" => "arm64", _ => null
    };

    private static string? Kit(string? value) => value is "v141" or "v142" or "v143" ? value : null;

    private IEnumerable<CppConfiguration> VisualStudio(string file, string boundary)
    {
        var root = MavenFiles.Xml(file, boundary, excluded, Limit, token);
        if (root.Name.LocalName != "Project") throw new InvalidDataException();
        var uncertain = root.Descendants().Any(e => e.Name.LocalName is "Import" or "Choose" or "VCToolsVersion" or "VCToolsInstallDir");
        var requests = new List<(string? Name, string? Property, string Value)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in root.Descendants().Where(x => x.Name.LocalName == "ProjectConfiguration"))
            if (item.Attribute("Include")?.Value is { } name && Regex.IsMatch(name, @"\A[\w .-]{1,64}\|\w{1,12}\z")) names.Add(name);
        foreach (var property in root.Descendants().Where(x => x.Name.LocalName is "PlatformToolset" or "WindowsTargetPlatformVersion"))
        {
            token.ThrowIfCancellationRequested();
            var group = property.Parent!;
            if (group.Name.LocalName != "PropertyGroup" || group.Parent != root || property.HasElements ||
                property.Attribute("Condition") != null) uncertain = true;
            string? config = null;
            if (group.Attribute("Condition")?.Value is { } condition)
            {
                var match = Regex.Match(condition, """^\s*['"]\$\(Configuration\)\|\$\(Platform\)['"]\s*==\s*['"]([\w .-]{1,64}\|\w{1,12})['"]\s*$""",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (!match.Success) { uncertain = true; continue; }
                names.Add(config = match.Groups[1].Value);
            }
            requests.Add((config, property.Name.LocalName, property.Value.Trim()));
        }
        if (names.Count > 256 || requests.Count > 1024) throw new InvalidDataException();
        foreach (var name in names.DefaultIfEmpty("Default"))
        {
            string[] Values(string key) => requests.Where(r => r.Property == key &&
                (r.Name == null || StringComparer.OrdinalIgnoreCase.Equals(r.Name, name))).Select(r => r.Value).Distinct().ToArray();
            var kits = Values("PlatformToolset");
            var sdk = Values("WindowsTargetPlatformVersion");
            var toolset = kits is [var single] ? Kit(single) : null;
            var version = sdk is [var value] && Version.TryParse(value, out var parsed) ? parsed.ToString() : null;
            var target = Target(name.Split('|').Last());
            yield return new(name, target, toolset, version, null, null, uncertain || target == null ||
                toolset == null || sdk.Length > 0 && version == null);
        }
    }

    private IEnumerable<CppConfiguration> Presets(JsonElement root)
    {
        var includes = root.TryGetProperty("include", out _);
        var list = root.GetProperty("configurePresets");
        if (list.GetArrayLength() > 256) throw new InvalidDataException();
        var names = new HashSet<string>();
        foreach (var preset in list.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            string? Field(string key) => !preset.TryGetProperty(key, out var field) ? null :
                field.ValueKind == JsonValueKind.String ? field.GetString() : "";
            var name = Field("name") ?? throw new InvalidDataException();
            if (!names.Add(name)) throw new InvalidDataException();
            if (!Regex.IsMatch(name, @"\A[\w .-]{1,80}\z")) name = "Unnamed preset";
            var generator = Field("generator");
            var target = Target(Field("architecture"));
            var kit = Kit(Field("toolset"));
            var unknown = includes || preset.TryGetProperty("inherits", out _) || preset.TryGetProperty("condition", out _) ||
                preset.TryGetProperty("toolchainFile", out _) || preset.TryGetProperty("hidden", out var hidden) && hidden.GetBoolean() ||
                Field("architecture") != null && target == null || Field("toolset") != null && kit == null;
            string? compiler = null;
            if (preset.TryGetProperty("cacheVariables", out var cache))
            foreach (var variable in cache.EnumerateObject())
            {
                if (variable.Name is "CMAKE_C_COMPILER" or "CMAKE_CXX_COMPILER")
                {
                    var raw = variable.Value.ValueKind == JsonValueKind.Object ? variable.Value.GetProperty("value") : variable.Value;
                    var path = raw.ValueKind == JsonValueKind.String ? JavaMetadata.LocalPath(raw.GetString()) : null;
                    if (path == null || path.IndexOfAny(['$', '%', '@', ';']) >= 0 ||
                        Path.GetFileName(path).ToLowerInvariant() is not ("clang.exe" or "gcc.exe" or "cl.exe") ||
                        compiler != null && !StringComparer.OrdinalIgnoreCase.Equals(compiler, path)) unknown = true;
                    else compiler = path;
                }
                else if (variable.Name is "CMAKE_TOOLCHAIN_FILE" or "CMAKE_SYSTEM_NAME" or "CMAKE_SYSTEM_PROCESSOR" or
                    "CMAKE_GENERATOR_PLATFORM" or "CMAKE_GENERATOR_TOOLSET" or "CMAKE_GENERATOR_INSTANCE" or "CMAKE_SYSROOT" or
                    "CMAKE_C_COMPILER_ARG1" or "CMAKE_CXX_COMPILER_ARG1" ||
                    variable.Name.StartsWith("CMAKE_C_FLAGS", StringComparison.Ordinal) ||
                    variable.Name.StartsWith("CMAKE_CXX_FLAGS", StringComparison.Ordinal) ||
                    variable.Name.EndsWith("_COMPILER_TARGET", StringComparison.Ordinal)) unknown = true;
            }
            if (generator is "Visual Studio 17 2022" or "Visual Studio 16 2019")
            {
                kit ??= generator == "Visual Studio 17 2022" ? "v143" : "v142";
                unknown |= compiler != null || target == null;
            }
            else
            {
                if (generator is not (null or "Ninja" or "Ninja Multi-Config" or "MinGW Makefiles" or "NMake Makefiles"))
                { unknown = true; generator = null; }
                unknown |= kit != null || compiler == null;
            }
            yield return new(name, target, kit, null, compiler, generator, unknown);
        }
    }
}
