using System.IO;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Desktop.Tests;

public sealed class RustCardsTests
{
    [Fact]
    public async Task RestoredOwnersShareOneAdvisoryProposal()
    {
        var root = Directory.CreateTempSubdirectory("SDKChecker-rust-view-");
        try
        {
            const string host = "x86_64-pc-windows-msvc";
            var home = root.FullName;
            var item = new InstallationObservation(new("windows", "rust", home), "1.77.0", home, "rustup")
                { ComponentName = "Rust", Architecture = host, Rust = new("stable", "123abcd", true, true) };
            ProjectResult Owner(string name, string minimum, bool components = false, bool missing = false)
            {
                var path = Path.Combine(home, name, "Cargo.toml");
                var rust = new RustProject(home, name, null, minimum, "rust-toolchain", "stable", components,
                    [new("lib", "dependencies", "^1", "crates.io", "1.1.0", true)], [])
                    { Host = host, Choice = "stable" };
                return new(new(path, [], null, null) { Rust = rust }, missing
                    ? new(SdkMatchStatus.Unavailable, "missing", [], null)
                    : new(SdkMatchStatus.Inferred, "observed rustc 1.77.0", [item.Id], new(path, item.Id, rust.Rule)));
            }
            ProjectResult[] results = [Owner("accepted", "1.75"), Owner("excluded", "1.80"),
                Owner("unknown", "1.75", true), Owner("missing", "1.80", missing: true),
                Owner("historical", "1.75") with { Stale = true }];
            var now = DateTimeOffset.UtcNow;
            var report = await new ReleaseChecks(new Disabled()).CheckAsync(ScanSettings.InventoryOnly,
                [item], results, new([new(new("rust", host), ["1.78.0"], now)], []), default);
            var snapshot = new ScanSnapshot("desktop:workspace", now, now, [item],
                results.Take(3).Select(r => r.Match.Link!).ToArray()) { Desktop = new(null, results) { Releases = report } };
            var db = Path.Combine(home, "scan.db");
            Assert.True(await new SqliteScanStore(db).SaveAsync(snapshot, ScanStatus.Successful, default));
            var view = new ScanView((await new SqliteScanStore(db).LoadLatestDesktopAsync(default))!);
            Assert.Contains("1 Rust", view.Summary);
            Assert.Contains(view.Projects, c => c.Details.Contains("observed rustc") && c.Details.Contains("rust-version 1.75"));
            Assert.Contains(view.Dependencies, c => c.Title.Contains("Unverified") && c.Details.Contains("locked 1.1.0"));
            var installed = Assert.Single(view.Installed);
            Assert.Contains("123abcd", installed.Details);
            Assert.Contains("accepted", installed.Details);
            Assert.DoesNotContain("historical", installed.Details);
            var proposal = Assert.Single(view.Updates, c => c.Details.Contains("accepted"));
            Assert.Contains("Allowed by rule", proposal.Details);
            Assert.Contains("Incompatible", proposal.Details);
            Assert.Contains("Unknown · unsupported", proposal.Details);
            Assert.Contains(view.Updates, c => c.Details.Contains("missing") && c.Details.Contains("Incompatible"));
            Assert.All(view.Updates, c =>
            {
                Assert.False(c.CanPreview);
                Assert.Contains("Advisory only", c.Details);
            });
        }
        finally { root.Delete(true); }
    }

    private sealed class Disabled : IReleaseSource
    {
        public Task<IReadOnlyList<string>> FetchAsync(ReleaseKey key, CancellationToken token) =>
            throw new InvalidOperationException();
    }
}
