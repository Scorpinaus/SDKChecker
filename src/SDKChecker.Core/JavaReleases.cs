using System.Globalization;

namespace SDKChecker.Core;

public sealed record JavaReleaseChannel(int Feature, string Architecture, string Image)
{
    public const string Source = "adoptium";
    public ReleaseKey Key => new(Source, $"temurin-{Feature}-{Architecture}-hotspot-{Image}");

    public static JavaReleaseChannel? From(Installation installation)
    {
        var platform = installation.Evidence.Select(e => (e.Architecture, e.Java, JavaVersion.Parse(e.Version)?.Feature))
            .Distinct().ToArray();
        return platform is [("x64" or "x86" or "arm64", { Vendor: "Eclipse Temurin", Jvm: "hotspot" } java, int feature)]
            ? new(feature, platform[0].Architecture!, java.IsJdk ? "jdk" : "jre") : null;
    }

    public static JavaReleaseChannel? Parse(ReleaseKey key)
    {
        if (key.Source != Source || key.Channel != "stable" || key.Name.Split('-') is not
            ["temurin", var feature, "x64" or "x86" or "arm64", "hotspot", "jdk" or "jre"] ||
            !int.TryParse(feature, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number is < 8 or > 999)
            return null;
        var parts = key.Name.Split('-');
        return new(number, parts[2], parts[4]);
    }

    internal static VersionVerdict Compare(string? installed, IEnumerable<string> releases, Func<string, bool?>? allows)
    {
        var stable = releases.Select(text => (Text: text, Version: JavaVersion.Parse(text)))
            .Where(v => v.Version is { Prerelease: null }).OrderByDescending(v => v.Version!.Number)
            .ThenByDescending(v => v.Version!.Build).ToArray();
        var latest = stable.FirstOrDefault();
        var compatible = stable.FirstOrDefault(v => allows?.Invoke(v.Text) == true).Text;
        var current = JavaVersion.Parse(installed);
        var status = VersionStatus.Unknown;
        if (current?.Prerelease != null) status = VersionStatus.Prerelease;
        else if (current != null && latest.Version != null)
        {
            var allowed = allows?.Invoke(latest.Text);
            if (allowed == false || allows?.Invoke(installed!) == false) status = VersionStatus.Incompatible;
            else if (allows == null || allowed == true)
            {
                var compare = current.Number.CompareTo(latest.Version.Number);
                if (compare == 0 && current.Build != null && latest.Version.Build != null)
                    compare = current.Build.Value.CompareTo(latest.Version.Build.Value);
                if (compare < 0) status = VersionStatus.Outdated;
                else if (compare == 0 && current.Build == latest.Version.Build) status = VersionStatus.Current;
            }
        }
        return new(status, latest.Text, compatible);
    }
}
