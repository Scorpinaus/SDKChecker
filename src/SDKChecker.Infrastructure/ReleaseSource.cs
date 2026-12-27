using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using SDKChecker.Core;

namespace SDKChecker.Infrastructure;

public sealed class ReleaseSource : IReleaseSource
{
    private static readonly HttpClient Shared = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All
    }) { MaxResponseContentBufferSize = 16 * 1024 * 1024 };
    private readonly HttpClient client;
    public ReleaseSource(HttpClient? http = null) => client = http ?? Shared;

    public async Task<IReadOnlyList<string>> FetchAsync(ReleaseKey key, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var name = key.Name;
        if (key.Channel != "stable" || !Regex.IsMatch(name, @"\A[a-z0-9][a-z0-9._-]{0,213}\z")) return [];
        async Task<string> Get(string url)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (key.Source == CppProject.Id) request.Headers.UserAgent.ParseAdd("SDKChecker/1.0");
            if (key.Source == "npm") request.Headers.Accept.ParseAdd("application/vnd.npm.install-v1+json");
            using var response = await client.SendAsync(request, timeout.Token);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(timeout.Token);
        }

        try
        {
            if (key.Source == CppProject.Id)
            {
                var suffix = name switch
                {
                    "llvm-windows-x64" => "win64",
                    "llvm-windows-x86" => "win32",
                    "llvm-windows-arm64" => "woa64",
                    _ => null
                };
                if (suffix == null) return [];
                using var llvm = JsonDocument.Parse(await Get("https://api.github.com/repos/llvm/llvm-project/releases/latest"),
                    new JsonDocumentOptions { AllowDuplicateProperties = false });
                var release = llvm.RootElement;
                if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return [];
                var tag = release.GetProperty("tag_name").GetString();
                if (tag?.StartsWith("llvmorg-", StringComparison.Ordinal) != true || !CppProject.Stable(tag[8..])) return [];
                var version = tag[8..];
                return release.GetProperty("assets").EnumerateArray().Any(a =>
                    a.GetProperty("name").GetString() == $"LLVM-{version}-{suffix}.exe") ? [version] : [];
            }
            if (key.Source == ComposerProject.Id)
            {
                if (name is not ("phar" or "lts")) return [];
                using var document = JsonDocument.Parse(await Get("https://getcomposer.org/versions"),
                    new JsonDocumentOptions { AllowDuplicateProperties = false });
                var releases = new HashSet<string>();
                foreach (var record in document.RootElement.GetProperty("stable").EnumerateArray())
                {
                    var version = record.GetProperty("version").GetString();
                    if (PhpVersion.Stable(version) == null || record.GetProperty("lts").GetBoolean() != (name == "lts") ||
                        record.GetProperty("path").GetString() != $"/download/{version}/composer.phar") continue;
                    if (record.TryGetProperty("min-php", out var min) && min.TryGetInt32(out var n) && n is >= 10000 and <= 999999)
                        releases.Add($"{version}|{n / 10000}.{n / 100 % 100}.{n % 100}");
                    else releases.Add(version!);
                }
                return releases.ToArray();
            }
            if (key.Source == PhpVersion.Id)
            {
                if (!Regex.IsMatch(name, @"\A8\.[2-5]-(?:nts|ts)-vs1[67]-x(?:64|86)\z")) return [];
                var index = await Get("https://downloads.php.net/~windows/releases/");
                var versions = new HashSet<string>();
                foreach (Match artifact in Regex.Matches(index,
                    @"href=""php-(8\.[2-5]\.[0-9]{1,5})(-nts)?-Win32-(vs1[67])-(x64|x86)\.zip"""))
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    var version = artifact.Groups[1].Value;
                    var safety = artifact.Groups[2].Success ? "nts" : "ts";
                    if (PhpVersion.Stable(version) is { } v &&
                        $"{v.ToString(2)}-{safety}-{artifact.Groups[3].Value}-{artifact.Groups[4].Value}" == name)
                        versions.Add(version);
                }
                return versions.ToArray();
            }
            if (key.Source == FlutterProject.Id)
            {
                if (name != "windows-x64") return [];
                using var archive = JsonDocument.Parse(await Get("https://storage.googleapis.com/flutter_infra_release/releases/releases_windows.json"));
                var pairs = new List<string>();
                foreach (var row in archive.RootElement.GetProperty("releases").EnumerateArray())
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    string? Field(string key) => row.TryGetProperty(key, out var value) ? value.GetString() : null;
                    var version = Field("version");
                    var dart = Field("dart_sdk_version");
                    var hash = Field("hash");
                    if (Field("channel") == "stable" && Field("dart_sdk_arch") is null or "x64" &&
                        DartProject.Stable(version) != null && DartProject.Stable(dart) != null && FlutterProject.Revision(hash) &&
                        Field("archive") == $"stable/windows/flutter_windows_{version}-stable.zip")
                        pairs.Add($"{version}|{dart}|{hash}");
                }
                return pairs;
            }
            if (key.Source == DartProject.Id)
            {
                if (!DartProject.Architecture(name)) return [];
                const string prefix = "channels/stable/release/";
                using var latest = JsonDocument.Parse(await Get("https://storage.googleapis.com/dart-archive/" + prefix + "latest/VERSION"));
                var version = latest.RootElement.GetProperty("version").GetString();
                if (DartProject.Stable(version) == null) return [];
                var artifact = $"{prefix}{version}/sdk/dartsdk-windows-{name}-release.zip";
                using var metadata = JsonDocument.Parse(await Get("https://storage.googleapis.com/storage/v1/b/dart-archive/o/" +
                    Uri.EscapeDataString(artifact) + "?fields=name"));
                return metadata.RootElement.GetProperty("name").GetString() == artifact ? [version!] : [];
            }
            if (key.Source == RustVersion.Id)
            {
                if (!RustVersion.Hosts.Contains(name)) return [];
                var text = await Get("https://static.rust-lang.org/dist/channel-rust-stable.toml");
                if (text.Length > 4 * 1024 * 1024) return [];
                var version = Rust.RustMetadata.Compiler(text, name, token, feed: true).Version;
                return RustVersion.Parse(version) != null ? [version!] : [];
            }
            if (key.Source == GoVersion.Id)
            {
                if (!GoVersion.Supported(name)) return [];
                var json = await Get("https://go.dev/dl/?mode=json");
                if (json.Length > 1024 * 1024) return [];
                using var document = JsonDocument.Parse(json);
                var stable = new HashSet<string>();
                foreach (var release in document.RootElement.EnumerateArray())
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    var version = GoVersion.Named(release.GetProperty("version").GetString());
                    if (!release.GetProperty("stable").GetBoolean() || !GoVersion.Stable(version)) continue;
                    if (release.GetProperty("files").EnumerateArray().Any(f =>
                        f.GetProperty("os").GetString() == "windows" && f.GetProperty("arch").GetString() == name &&
                        f.GetProperty("kind").GetString() is "archive" or "installer")) stable.Add(version!);
                }
                return stable.ToArray();
            }
            if (key.Source == GradleVersion.Id)
            {
                if (key != GradleVersion.Current) return [];
                var json = await Get("https://services.gradle.org/versions/current");
                if (json.Length > 65536) return [];
                using var document = JsonDocument.Parse(json);
                var release = document.RootElement;
                var version = release.GetProperty("version").GetString();
                if (GradleVersion.Stable(version) == null || !release.GetProperty("current").GetBoolean()) return [];
                foreach (var flag in new[] { "snapshot", "nightly", "releaseNightly", "activeRc", "broken" })
                    if (release.TryGetProperty(flag, out var value) && value.GetBoolean()) return [];
                foreach (var flag in new[] { "rcFor", "milestoneFor" })
                    if (release.TryGetProperty(flag, out var value) && !string.IsNullOrEmpty(value.GetString())) return [];
                return [version!];
            }
            if (key.Source == MavenVersion.ReleaseSource)
            {
                if (key != MavenVersion.Stable3) return [];
                var page = await Get("https://maven.apache.org/download.cgi");
                if (page.Length > 1024 * 1024) return [];
                return Regex.Matches(page,
                        """\bhref\s*=\s*["']https://(?:dlcdn|downloads)\.apache\.org/maven/maven-3/(?<directory>3\.[0-9]{1,6}\.[0-9]{1,6})/binaries/apache-maven-(?<binary>3\.[0-9]{1,6}\.[0-9]{1,6})-bin\.zip["']""",
                        RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)
                    .Where(m => m.Groups["directory"].Value == m.Groups["binary"].Value)
                    .Select(m => m.Groups["binary"].Value).Distinct().ToArray();
            }
            if (key.Source == "python")
            {
                var page = await Get("https://www.python.org/downloads/");
                return Regex.Matches(page, @">Python ([0-9]+\.[0-9]+\.[0-9]+)<")
                    .Select(m => m.Groups[1].Value).Distinct().ToArray();
            }
            var java = JavaReleaseChannel.Parse(key);
            var architecture = java?.Architecture == "arm64" ? "aarch64" : java?.Architecture;
            var registration = $"https://api.nuget.org/v3/registration5-gz-semver2/{name}/";
            var url = key.Source switch
            {
                "dotnet-sdk" or "dotnet-runtime" => "https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json",
                "nodejs" => "https://nodejs.org/dist/index.json",
                "npm" => $"https://registry.npmjs.org/{name}",
                "pypi" => $"https://pypi.org/pypi/{name}/json",
                "nuget" => registration + "index.json",
                JavaReleaseChannel.Source when java != null =>
                    $"https://api.adoptium.net/v3/assets/feature_releases/{java.Feature}/ga?architecture={architecture}&image_type={java.Image}&jvm_impl=hotspot&os=windows&page_size=20&vendor=eclipse",
                _ => null
            };
            if (url == null) return [];
            using var doc = JsonDocument.Parse(await Get(url));
            var root = doc.RootElement;
            var values = new List<string>();
            switch (key.Source)
            {
                case "dotnet-sdk":
                case "dotnet-runtime":
                    var field = key.Source == "dotnet-sdk" ? "latest-sdk" : "latest-runtime";
                    foreach (var channel in root.GetProperty("releases-index").EnumerateArray())
                        if (channel.TryGetProperty(field, out var latest) && latest.GetString() is string v)
                            values.Add(v);
                    break;
                case "nodejs":
                    foreach (var release in root.EnumerateArray())
                        values.Add(release.GetProperty("version").GetString()?.TrimStart('v') ?? "");
                    break;
                case "npm":
                    foreach (var release in root.GetProperty("versions").EnumerateObject())
                        if (!release.Value.TryGetProperty("deprecated", out _)) values.Add(release.Name);
                    break;
                case "pypi":
                    foreach (var release in root.GetProperty("releases").EnumerateObject())
                        if (release.Value.EnumerateArray().Any(f =>
                            f.TryGetProperty("yanked", out var yanked) && !yanked.GetBoolean()))
                            values.Add(release.Name);
                    break;
                case JavaReleaseChannel.Source when java != null:
                    foreach (var release in root.EnumerateArray())
                    {
                        timeout.Token.ThrowIfCancellationRequested();
                        if (release.GetProperty("vendor").GetString() != "eclipse" || release.GetProperty("release_type").GetString() != "ga" ||
                            !release.GetProperty("binaries").EnumerateArray().Any(b => b.GetProperty("os").GetString() == "windows" &&
                                b.GetProperty("architecture").GetString() == architecture && b.GetProperty("image_type").GetString() == java.Image &&
                                b.GetProperty("jvm_impl").GetString() == "hotspot" && b.GetProperty("project").GetString() == "jdk")) continue;
                        var version = release.GetProperty("version_data").GetProperty("openjdk_version").GetString();
                        if (JavaVersion.Parse(version) is { Prerelease: null } parsed && parsed.Feature == java.Feature) values.Add(version!);
                    }
                    break;
                case "nuget":
                    void ReadPage(JsonElement page)
                    {
                        foreach (var leaf in page.GetProperty("items").EnumerateArray())
                        {
                            var entry = leaf.GetProperty("catalogEntry");
                            if (entry.GetProperty("listed").GetBoolean())
                                values.Add(entry.GetProperty("version").GetString() ?? "");
                        }
                    }
                    var pages = root.GetProperty("items");
                    if (pages.GetArrayLength() > 64) return [];
                    foreach (var page in pages.EnumerateArray())
                    {
                        if (page.TryGetProperty("items", out _)) ReadPage(page);
                        else
                        {
                            var address = page.GetProperty("@id").GetString();
                            if (address == null || !address.StartsWith(registration + "page/", StringComparison.Ordinal) ||
                                !Regex.IsMatch(address[registration.Length..], @"\Apage/[\w.+-]+/[\w.+-]+\.json\z")) return [];
                            using var detail = JsonDocument.Parse(await Get(address));
                            ReadPage(detail.RootElement);
                        }
                    }
                    break;
            }
            return values.Where(v => v.Length is > 0 and <= 128).Distinct().ToArray();
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return [];
        }
    }
}
