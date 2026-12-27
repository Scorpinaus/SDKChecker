using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Text;
using SDKChecker.Core;

namespace SDKChecker.Infrastructure.Java;

internal sealed record JavaBinary(string? Architecture, string? Vendor = null, bool Identified = false);

internal static class JavaMetadata
{
    internal const int FileLimit = 64 * 1024;

    internal static string Read(string file)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length > FileLimit) throw new InvalidDataException();
        var bytes = new byte[FileLimit + 1];
        var count = stream.ReadAtLeast(bytes, bytes.Length, false);
        if (count > FileLimit) throw new InvalidDataException();
        return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, 0, count).TrimStart('\uFEFF');
    }

    internal static bool TryExecutableArchitecture(string file, out string? architecture)
    {
        using var stream = File.OpenRead(file);
        using var pe = new PEReader(stream);
        architecture = null;
        var flags = pe.PEHeaders.CoffHeader.Characteristics;
        if (pe.PEHeaders.PEHeader == null || !flags.HasFlag(Characteristics.ExecutableImage) || flags.HasFlag(Characteristics.Dll)) return false;
        architecture = pe.PEHeaders.CoffHeader.Machine switch
        {
            Machine.Amd64 => "x64", Machine.I386 => "x86", Machine.Arm64 => "arm64", _ => null
        };
        return true;
    }

    internal static JavaBinary? Inspect(string file)
    {
        if (!TryExecutableArchitecture(file, out var architecture)) return null;
        var info = FileVersionInfo.GetVersionInfo(file);
        var java = info.ProductName?.StartsWith("Java(TM)", StringComparison.OrdinalIgnoreCase) == true ||
            info.ProductName?.StartsWith("OpenJDK", StringComparison.OrdinalIgnoreCase) == true;
        return new(architecture, java ? Vendor(info.CompanyName) : null, java);
    }

    internal static Dictionary<string, string> Release(string text)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        using var lines = new StringReader(text);
        while (lines.ReadLine() is { } line)
        {
            var fields = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (fields[0] is not ("JAVA_VERSION" or "JAVA_RUNTIME_VERSION" or "IMPLEMENTOR" or "OS_ARCH" or "OS_NAME" or "JVM_VARIANT")) continue;
            if (fields is not [_, { Length: >= 2 and <= 128 } value] || value[0] != '"' || value[^1] != '"' ||
                !entries.TryAdd(fields[0], value[1..^1])) throw new InvalidDataException();
        }
        return entries;
    }

    internal static string? Vendor(string? value) => value?.ToLowerInvariant() switch
    {
        "eclipse adoptium" or "eclipse temurin" => "Eclipse Temurin",
        "oracle corporation" or "oracle" => "Oracle",
        "azul systems, inc." or "azul systems, inc" => "Azul Zulu",
        "amazon.com inc." or "amazon.com inc" => "Amazon Corretto",
        "microsoft" or "microsoft corporation" => "Microsoft",
        "ibm corporation" or "international business machines corporation" => "IBM",
        "red hat, inc." or "red hat, inc" => "Red Hat",
        "bellsoft" => "BellSoft",
        "sap se" => "SAP",
        _ => null
    };

    internal static string? Architecture(string? value) => value?.ToLowerInvariant() switch
    {
        "amd64" or "x86_64" or "x64" => "x64",
        "x86" or "i386" or "i586" or "i686" => "x86",
        "aarch64" or "arm64" => "arm64",
        _ => null
    };

    internal static string? LocalPath(string? input)
    {
        var path = input?.Trim().Trim('"');
        if (path is not { Length: >= 3 } || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            !Path.IsPathFullyQualified(path) || path[2..].IndexOfAny(['\0', ':', '*', '?', '"', '<', '>', '|']) >= 0 ||
            path.Split('\\', '/').Any(p => p is "." or ".." || p.EndsWith('.') || p.EndsWith(' '))) return null;
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    // Resolve ordinary local links one component at a time before opening metadata.
    internal static string ResolveLocal(string path)
    {
        for (var hops = 0; hops <= 16; hops++)
        {
            var root = Path.GetPathRoot(path)!;
            if (LocalPath(path) == null || new DriveInfo(root).DriveType == DriveType.Network) throw new IOException();
            var parts = path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            var current = root;
            var followed = false;
            for (var i = 0; i < parts.Length; i++)
            {
                current = Path.Combine(current, parts[i]);
                var attributes = File.GetAttributes(current);
                if (attributes.HasFlag(FileAttributes.Offline)) throw new IOException();
                if (!attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                FileSystemInfo entry = attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(current) : new FileInfo(current);
                if (entry.LinkTarget is not { } target) throw new IOException();
                if (target.StartsWith(@"\??\", StringComparison.Ordinal) || target.StartsWith(@"\\?\", StringComparison.Ordinal))
                    target = LocalPath(target[4..]) ?? throw new IOException();
                if (Path.IsPathRooted(target) && LocalPath(target) == null) throw new IOException();
                path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(current)!, target, Path.Combine(parts[(i + 1)..])));
                followed = true;
                break;
            }
            if (!followed) return current;
        }
        throw new IOException("Too many Java path aliases.");
    }
}
