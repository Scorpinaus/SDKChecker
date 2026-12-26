using System.Text;
using System.Xml;
using System.Xml.Linq;
using SDKChecker.Infrastructure.Java;

namespace SDKChecker.Infrastructure.Maven;

internal static class MavenFiles
{
    internal const FileAttributes Blocked = FileAttributes.ReparsePoint | FileAttributes.Offline;
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    internal static bool Unreadable(Exception error) => error is IOException or UnauthorizedAccessException or
        System.Security.SecurityException or InvalidDataException or XmlException or DecoderFallbackException;

    internal static bool Local(string path) => JavaMetadata.LocalPath(path) != null &&
        new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Network;

    internal static void CheckUnlinked(string path, string boundary, Func<string, bool>? excluded = null)
    {
        if (!Local(path)) throw new IOException("Maven metadata requires a local path.");
        var relative = Path.GetRelativePath(boundary, path);
        if (Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar).Any(p => p is "." or ".."))
            throw new IOException("Maven metadata is outside its scope.");
        var current = boundary;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if (excluded?.Invoke(current) == true || (File.GetAttributes(current) & Blocked) != 0)
                throw new IOException("Maven metadata is excluded, linked or offline.");
        }
    }

    private static FileStream Open(string path, string boundary, Func<string, bool> excluded)
    {
        CheckUnlinked(path, boundary, excluded);
        return File.OpenRead(path);
    }

    internal static XElement Xml(string path, string boundary, Func<string, bool> excluded, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file = Open(path, boundary, excluded);
        if (file.Length > limit) throw new InvalidDataException();
        using var reader = XmlReader.Create(file, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = limit
        });
        var element = XDocument.Load(reader).Root ?? throw new InvalidDataException();
        token.ThrowIfCancellationRequested();
        return element;
    }

    internal static ILookup<string, string> Properties(string path, string boundary, Func<string, bool> excluded, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file = Open(path, boundary, excluded);
        return Properties(ReadText(file, 64 * 1024), token);
    }

    internal static string ReadText(Stream stream, int limit)
    {
        var bytes = new byte[limit + 1];
        var count = stream.ReadAtLeast(bytes, bytes.Length, false);
        if (count > limit) throw new InvalidDataException();
        return new UTF8Encoding(false, true).GetString(bytes, 0, count).TrimStart('\uFEFF');
    }

    // Only literal assignments are supported. Capture unsupported assignments as unresolved.
    internal static ILookup<string, string> Properties(string text, CancellationToken token)
    {
        var entries = new List<(string Key, string Value)>();
        using var lines = new StringReader(text);
        while (lines.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            line = line.Trim();
            if (line.Length == 0 || line[0] is '#' or '!') continue;
            var separator = line.IndexOfAny(['=', ':', ' ', '\t']);
            if (separator < 0) { entries.Add((line, "")); continue; }
            var key = line[..separator];
            var value = line[separator..].TrimStart();
            if (value.StartsWith('=') || value.StartsWith(':')) value = value[1..].TrimStart();
            entries.Add((key, value.EndsWith('\\') ? "" : value));
            while (value.EndsWith('\\') && lines.ReadLine() is { } continuation)
            {
                token.ThrowIfCancellationRequested();
                value = continuation;
            }
        }
        return entries.ToLookup(e => e.Key, e => e.Value, StringComparer.Ordinal);
    }

    internal static bool IsOnly(ILookup<string, string> properties, string key, string value) =>
        properties[key].ToArray() is [var literal] && literal == value;
}
