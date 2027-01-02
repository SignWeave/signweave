using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// The build host processes Roslyn starts for a load. It hands out neither the process nor its id,
/// so they are found as the children of this process that run the build host's assembly. Two loads
/// at once cannot tell whose host is whose, so the hosts are stopped when no other load is left. A
/// host whose target hangs does not end with the process that started it.
/// </summary>
internal sealed partial class BuildHosts : IDisposable
{
    private const string Assembly = "Microsoft.CodeAnalysis.Workspaces.MSBuild.BuildHost";

    private static readonly object Gate = new();
    private static readonly List<BuildHosts> Loads = [];

    private static bool s_leftBehind;

    private BuildHosts()
    {
    }

    /// <summary>Marks the begin of a load; its end is the disposal.</summary>
    public static BuildHosts Track()
    {
        var load = new BuildHosts();
        lock (Gate)
            Loads.Add(load);
        return load;
    }

    public void Dispose()
    {
        lock (Gate)
        {
            Loads.Remove(this);
            if (Loads.Count == 0 && s_leftBehind)
                StopAll();
        }
    }

    /// <summary>Ends the build host of this load and what it started: now, or with the last of the loads that run at the same time.</summary>
    public void Stop()
    {
        lock (Gate)
        {
            if (Loads.Count > 1)
                s_leftBehind = true;
            else
                StopAll();
        }
    }

    private static void StopAll()
    {
        s_leftBehind = false;
        foreach (var id in Children(Environment.ProcessId).Where(c => c.CommandLine.Contains(Assembly, StringComparison.OrdinalIgnoreCase)).Select(c => c.Id))
        {
            try
            {
                using var process = Process.GetProcessById(id);
                process.Kill(entireProcessTree: true);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception or AggregateException or NotSupportedException)
            {
                // It has ended, or may not be ended.
            }
        }
    }

    /// <summary>The processes that <paramref name="parent"/> started, with their command lines. Empty where the system does not say.</summary>
    internal static IReadOnlyList<(int Id, string CommandLine)> Children(int parent)
    {
        try
        {
            return OperatingSystem.IsWindows() ? OnWindows(parent)
                : OperatingSystem.IsLinux() ? OnLinux(parent)
                : OnOtherUnix(parent);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            return [];
        }
    }

    private static List<(int Id, string CommandLine)> OnLinux(int parent)
    {
        var children = new List<(int, string)>();
        foreach (var directory in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(directory), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                continue;
            try
            {
                // "<id> (<name>) <state> <parent> …"; the name can have spaces and parentheses.
                var stat = File.ReadAllText(Path.Combine(directory, "stat"));
                var fields = stat[(stat.LastIndexOf(')') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length > 1 && int.Parse(fields[1], CultureInfo.InvariantCulture) == parent)
                    children.Add((id, File.ReadAllText(Path.Combine(directory, "cmdline")).Replace('\0', ' ')));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The process has ended in the meantime.
            }
        }
        return children;
    }

    private static List<(int Id, string CommandLine)> OnOtherUnix(int parent)
    {
        using var ps = Process.Start(new ProcessStartInfo("ps", ["-axo", "pid=,ppid=,command="]) { RedirectStandardOutput = true, UseShellExecute = false });
        var children = new List<(int, string)>();
        while (ps?.StandardOutput.ReadLine() is { } line)
        {
            if (line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is [var id, var parentId, var command]
                && parentId == parent.ToString(CultureInfo.InvariantCulture))
                children.Add((int.Parse(id, CultureInfo.InvariantCulture), command));
        }
        return children;
    }

    private static List<(int Id, string CommandLine)> OnWindows(int parent)
    {
        var children = new List<(int, string)>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (ParentOf(process.Handle) == parent)
                        children.Add((process.Id, CommandLineOf(process.Handle)));
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException)
                {
                    // Another user's process, or one that has ended.
                }
            }
        }
        return children;
    }

    private const int BasicInformation = 0;
    private const int CommandLineInformation = 60;

    private static int ParentOf(nint process)
    {
        // PROCESS_BASIC_INFORMATION: six pointer-sized fields, the last one the parent's id.
        Span<nint> information = stackalloc nint[6];
        return NtQueryInformationProcess(process, BasicInformation, ref MemoryMarshal.GetReference(MemoryMarshal.AsBytes(information)), information.Length * nint.Size, out _) == 0
            ? (int)information[5]
            : 0;
    }

    private static string CommandLineOf(nint process)
    {
        // A UNICODE_STRING (length in bytes, capacity, pointer) followed by its text.
        var buffer = new byte[2 * nint.Size + 2 * short.MaxValue + 2];
        if (NtQueryInformationProcess(process, CommandLineInformation, ref buffer[0], buffer.Length, out _) != 0)
            return "";
        return System.Text.Encoding.Unicode.GetString(buffer, 2 * nint.Size, BitConverter.ToUInt16(buffer, 0));
    }

    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationProcess(nint process, int informationClass, ref byte information, int length, out int returned);
}
