using System.Xml;
using System.Xml.Linq;

namespace SDKChecker.Infrastructure;

internal sealed partial class DependencyReader
{
    private static XElement XmlRoot(string text)
    {
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        return XElement.Load(reader);
    }

    private void NuGetPackages(bool shared)
    {
        var file = Path.GetFileName(project.ProjectPath);
        if (!file.Equals("packages.lock.json", StringComparison.OrdinalIgnoreCase))
            FileData(file, text =>
            {
                var root = XmlRoot(text);
                if (root.Attribute("Sdk")?.Value == "Microsoft.NET.Sdk.Web") frameworks.Add("ASP.NET Core");
                foreach (var element in root.Descendants())
                {
                    token.ThrowIfCancellationRequested();
                    var kind = element.Name.LocalName;
                    if (kind == "UseWPF" && element.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase)) frameworks.Add("WPF");
                    if (kind == "UseWindowsForms" && element.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase)) frameworks.Add("Windows Forms");
                    if (element.Attribute("Include")?.Value is not { } name) continue;
                    if (kind == "FrameworkReference") frameworks.Add(name);
                    if (kind != "PackageReference") continue;
                    var p = Get(name, "PackageReference");
                    p.Declared.Add(element.Attribute("Version")?.Value ??
                        element.Elements().FirstOrDefault(e => e.Name.LocalName == "Version")?.Value ?? "unspecified");
                }
            });
        if (shared) notes.Add("Shared folder · common lock and restore files omitted.");
        var lockFile = shared ? $"packages.{Path.GetFileNameWithoutExtension(file)}.lock.json" : "packages.lock.json";
        Json(lockFile, root =>
        {
            foreach (var target in root.GetProperty("dependencies").EnumerateObject())
            foreach (var item in target.Value.EnumerateObject())
                if (item.Value.TryGetProperty("resolved", out var version))
                    Get(item.Name, $"{lockFile} ({target.Name})").Locked.Add(VersionText(version.GetString()));
        });
        if (shared) return;
        Json("obj/project.assets.json", root =>
        {
            if (root.TryGetProperty("project", out var info) && info.TryGetProperty("restore", out var restore)
                && restore.TryGetProperty("projectPath", out var owner)
                && !string.Equals(owner.GetString(), project.ProjectPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            var cache = Path.Combine(folder, ".nuget", "packages");
            var localOnly = root.TryGetProperty("packageFolders", out var folders) &&
                folders.EnumerateObject().Select(f => Path.TrimEndingDirectorySeparator(f.Name)).ToArray() is [var only] &&
                string.Equals(cache, only, StringComparison.OrdinalIgnoreCase);
            foreach (var library in root.GetProperty("libraries").EnumerateObject())
            {
                token.ThrowIfCancellationRequested();
                if (library.Value.GetProperty("type").GetString() != "package") continue;
                var parts = library.Name.Split('/');
                if (parts.Length != 2) throw new InvalidDataException();
                var version = VersionText(parts[1]);
                var p = Get(parts[0], $"restore selection {version} (obj/project.assets.json)");
                p.Restored.Add(version);
                var id = p.Name.ToLowerInvariant();
                var local = $".nuget/packages/{id}/{version.ToLowerInvariant()}/{id}.nuspec";
                if (localOnly && Local(".nuget/packages") != null && Local(local) == null)
                {
                    p.Required = p.Missing = true;
                    p.Sources.Add("absent from configured local cache");
                }
                FileData(local, data =>
                {
                    var metadata = XmlRoot(data).Elements().First(e => e.Name.LocalName == "metadata");
                    string Field(string key) => metadata.Elements().First(e => e.Name.LocalName == key).Value;
                    if (!string.Equals(Field("id"), id, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                    p.Observed.Add(VersionText(Field("version")));
                    p.Sources.Add(local);
                });
            }
        });
    }
}
