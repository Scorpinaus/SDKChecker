#:project ../src/SDKChecker.Desktop/SDKChecker.Desktop.csproj
#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property PublishAot=false
#:property OutputType=Exe
#:property DisableWinExeOutputInference=true

using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using SDKChecker.Core;
using SDKChecker.Desktop;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.DotNet;
using SDKChecker.Infrastructure.Storage;

if (args.Length != 1) throw new ArgumentException("Specify a folder or --fixed.");
var scope = args[0] == "--fixed" ? ScanSettings.InventoryOnly with { AllFixed = true }
    : ScanSettings.ForFolder(Path.GetFullPath(args[0]));
var temp = Directory.CreateTempSubdirectory("SDKChecker-measure-");
try
{
    var store = new SqliteScanStore(Path.Combine(temp.FullName, "measure.db"));
    var scan = new DesktopScan(DotNetDiscovery.CreateRegistry(), new ProjectDiscovery(), store);
    var dispatcher = Dispatcher.CurrentDispatcher;
    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
    var clock = Stopwatch.StartNew();
    var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(25) };
    long last = 0, largest = 0, ticks = 0;
    void Sample()
    {
        var now = clock.ElapsedMilliseconds;
        largest = Math.Max(largest, now - last);
        last = now;
    }
    timer.Tick += (_, _) => { ticks++; Sample(); };
    var frame = new DispatcherFrame();
    async Task Measure()
    {
        try
        {
            var snapshot = await scan.RefreshAsync(scope, new Progress<string>(_ => { }), default);
            var view = await Task.Run(() => new ScanView(snapshot));
            Sample();
            Console.WriteLine($"Python projects {snapshot.Desktop!.Projects.Count(p => p.Project.Python != null)}, " +
                $"interpreters {Inventory.FromObservations(snapshot.Observations).Count(i => i.Id.TechnologyId == "python")}");
            Console.WriteLine($"Node projects {snapshot.Desktop!.Projects.Count(p => p.Project.Node != null)}, " +
                $"members {snapshot.Desktop.Projects.Count(p => p.Project.Node?.Workspaces.Count > 0)}");
            Console.WriteLine($"Projects {view.Projects.Count}, skipped {snapshot.Desktop!.Skipped.Count}, " +
                $"elapsed {last} ms, dispatcher ticks {ticks}, max interval {largest} ms");
        }
        finally { frame.Continue = false; }
    }
    timer.Start();
    var measurement = Measure();
    Dispatcher.PushFrame(frame);
    timer.Stop();
    measurement.GetAwaiter().GetResult();
}
finally { temp.Delete(true); }
