using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using SDKChecker.Core;

namespace SDKChecker.Infrastructure.DotNet;

public sealed class DotNetProjectReader : IDotNetProjectReader, IProjectFolder
{
    public IEnumerable<string> Enumerate(string folder, CancellationToken token)
    {
        foreach (var path in Directory.EnumerateFiles(folder))
        {
            token.ThrowIfCancellationRequested();
            if (Path.GetExtension(path).ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj")
                yield return path;
        }
    }

    Task<DotNetProject> IProjectFolder.ReadAsync(string path, CancellationToken token)
        => ReadAsync(path, token, selectedFolderOnly: true);

    public Task<DotNetProject> ReadAsync(string projectPath, CancellationToken cancellationToken)
        => ReadAsync(projectPath, cancellationToken, selectedFolderOnly: false);

    private static void RejectLink(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException($"Linked manifests are outside the selected scan scope. {path}");
    }

    private static async Task<DotNetProject> ReadAsync(string projectPath, CancellationToken cancellationToken,
        bool selectedFolderOnly)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = Path.GetFullPath(projectPath);
        string? global = null;
        string[] frameworks = [];
        try
        {
            if (selectedFolderOnly) RejectLink(path);
            frameworks = await ReadFrameworksAsync(path, cancellationToken).ConfigureAwait(false);
            for (var directory = Directory.GetParent(path); directory != null; directory = directory.Parent)
            {
                cancellationToken.ThrowIfCancellationRequested();
                global = Path.Combine(directory.FullName, "global.json");
                FileStream stream;
                try
                {
                    if (selectedFolderOnly) RejectLink(global);
                    stream = File.OpenRead(global);
                }
                catch (FileNotFoundException)
                {
                    if (selectedFolderOnly) break;
                    continue;
                }

                using (stream)
                {
                    if (stream.Length > 4_000_000) throw new InvalidDataException("global.json exceeds 4 MB.");
                    using var json = await JsonDocument.ParseAsync(stream, new JsonDocumentOptions
                    {
                        CommentHandling = JsonCommentHandling.Skip,
                        AllowDuplicateProperties = false
                    }, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    return ParseGlobal(json.RootElement, path, frameworks, global);
                }
            }
            return new(path, frameworks, null, null);
        }
        catch (Exception e) when (selectedFolderOnly && e is IOException or UnauthorizedAccessException)
        {
            // An incomplete folder read must not replace the last successful snapshot.
            throw;
        }
        catch (NotSupportedException e)
        {
            return new(path, frameworks, global, null, UnsupportedRule: e.Message);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException or JsonException
            or InvalidDataException or InvalidOperationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new(path, frameworks, global, null, $"Cannot read {global ?? path}: {e.Message}");
        }
    }

    private static DotNetProject ParseGlobal(JsonElement root, string path, string[] frameworks, string global)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("Expected an object.");
        if (root.EnumerateObject().Any(p => p.Name != "sdk" &&
            p.Name.Equals("sdk", StringComparison.OrdinalIgnoreCase)))
            throw new JsonException("Unexpected casing for sdk.");
        if (!root.TryGetProperty("sdk", out var sdk)) return new(path, frameworks, global, null);
        if (sdk.ValueKind != JsonValueKind.Object) throw new JsonException("Expected an sdk object.");

        var pin = new SdkRequirement(ReadString(sdk, "version"), ReadString(sdk, "rollForward"),
            sdk.TryGetProperty("allowPrerelease", out var preview) ? preview.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw new JsonException("Expected boolean allowPrerelease.")
            } : null);
        foreach (var property in sdk.EnumerateObject())
            if (property.Name is not ("version" or "rollForward" or "allowPrerelease"))
                return new(path, frameworks, global, pin, UnsupportedRule: $"Unsupported sdk.{property.Name}");
        return new(path, frameworks, global, pin);
    }

    private static string? ReadString(JsonElement sdk, string name)
    {
        if (!sdk.TryGetProperty(name, out var property)) return null;
        return property.ValueKind == JsonValueKind.String ? property.GetString()
            : throw new JsonException($"Expected string {name}.");
    }

    private static async Task<string[]> ReadFrameworksAsync(string path, CancellationToken token)
    {
        using var stream = File.OpenRead(path);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            Async = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4_000_000
        });
        var root = (await XDocument.LoadAsync(reader, LoadOptions.None, token).ConfigureAwait(false)).Root!;
        if (root.Name.LocalName != "Project") throw new InvalidDataException("Expected a Project root.");
        var ns = root.Name.Namespace;
        var properties = root.Elements(ns + "PropertyGroup").Elements()
            .Where(p => p.Name == ns + "TargetFramework" || p.Name == ns + "TargetFrameworks").ToArray();
        if (properties.Any(p => p.HasElements || p.Attribute("Condition") != null ||
            p.Parent!.Attribute("Condition") != null || p.Value.IndexOfAny(['$', '@', '%']) >= 0))
            throw new NotSupportedException("Conditional or computed target frameworks require MSBuild evaluation.");
        return properties.SelectMany(p => p.Value.Split(';', StringSplitOptions.TrimEntries |
            StringSplitOptions.RemoveEmptyEntries)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
