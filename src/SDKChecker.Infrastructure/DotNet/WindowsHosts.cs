using System.ComponentModel;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace SDKChecker.Infrastructure.DotNet;

[SupportedOSPlatform("windows")]
internal static class WindowsHosts
{
    public static IEnumerable<DotNetHost> Find()
    {
        foreach (var root in Roots().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var executable = Path.GetFullPath(Path.Combine(root, "dotnet.exe"));
            FileStream stream;
            try
            {
                stream = File.OpenRead(executable);
            }
            catch (IOException e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                continue; // Optional architecture or stale registration.
            }

            using (stream)
            using (var pe = new PEReader(stream))
            {
                var architecture = pe.PEHeaders.CoffHeader.Machine switch
                {
                    Machine.Amd64 => "x64",
                    Machine.I386 => "x86",
                    Machine.Arm64 => "arm64",
                    Machine.ArmThumb2 => "arm",
                    _ => null
                };
                yield return new(executable, architecture);
            }
        }
    }

    // Do not execute arbitrary PATH entries or search the current project directory.
    private static IEnumerable<string> Roots()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        using var versions = machine.OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions");
        foreach (var arch in new[] { "x64", "x86", "arm64", "arm" })
        {
            using var key = versions?.OpenSubKey(arch);
            if (key?.GetValue("InstallLocation") is string root && Path.IsPathFullyQualified(root))
                yield return Path.TrimEndingDirectorySeparator(root);
        }

        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var path = Environment.GetFolderPath(folder);
            if (path.Length == 0) continue;
            yield return Path.Combine(path, "dotnet");
            yield return Path.Combine(path, "dotnet", "x64");
        }
    }

    // Opening the version directory resolves junctions and symlinks in every ancestor.
    public static string CanonicalDirectory(string path)
    {
        const uint backupSemantics = 0x02000000;
        using var handle = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero, FileMode.Open, backupSemantics, IntPtr.Zero);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), path);
        var buffer = new StringBuilder(512);
        while (true)
        {
            var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
            if (length == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), path);
            if (length < buffer.Capacity)
            {
                var final = buffer.ToString();
                return final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)
                    ? @"\\" + final[8..] : final[4..];
            }
            buffer.EnsureCapacity(checked((int)length + 1));
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder buffer,
        uint size, uint flags);
}
