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
            if (key.Source == "npm") request.Headers.Accept.ParseAdd("application/vnd.npm.install-v1+json");
            using var response = await client.SendAsync(request, timeout.Token);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(timeout.Token);
        }

        try
        {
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
