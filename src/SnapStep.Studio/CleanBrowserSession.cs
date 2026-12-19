using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using SnapStep.Core;

namespace SnapStep.Studio;

internal sealed record RecordingBrowser(string Name, string Executable, string PolicyKey)
{
    internal static IReadOnlyList<RecordingBrowser> Installed()
    {
        string[] roots = [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)];
        var result = new List<RecordingBrowser>();
        Add("Microsoft Edge", @"Microsoft\Edge\Application\msedge.exe", @"Microsoft\Edge");
        Add("Google Chrome", @"Google\Chrome\Application\chrome.exe", @"Google\Chrome");
        return result;

        void Add(string name, string relativePath, string policyKey)
        {
            foreach (var root in roots)
            {
                if (!Path.IsPathFullyQualified(root)) continue;
                string executable = Path.Combine(root, relativePath);
                if (!File.Exists(executable)) continue;
                result.Add(new(name, executable, @"SOFTWARE\Policies\" + policyKey));
                break;
            }
        }
    }

    internal bool GuestDisabled()
    {
        using var machine = Registry.LocalMachine.OpenSubKey(PolicyKey);
        using var user = Registry.CurrentUser.OpenSubKey(PolicyKey);
        return machine?.GetValue("BrowserGuestModeEnabled") is 0 || user?.GetValue("BrowserGuestModeEnabled") is 0;
    }
}

internal sealed class CleanBrowserSession
{
    private const string DirectoryPrefix = "SnapStep_browser_";
    private const string GuestDirectory = "Guest Profile";
    private readonly SafeFileHandle job;
    private readonly DirectoryInfo directory;

    private CleanBrowserSession(SafeFileHandle job, DirectoryInfo directory, WindowTarget target)
    {
        this.job = job;
        this.directory = directory;
        Target = target;
    }

    internal WindowTarget Target { get; }
    internal string ProfilePath => Path.Combine(directory.FullName, "Profile");

    internal static async Task<CleanBrowserSession> StartAsync(RecordingBrowser browser, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DirectoryInfo? directory = null;
        SafeFileHandle? job = null;
        StudioException failure;
        try
        {
            if (browser.GuestDisabled())
                throw new StudioException("clean_browser_guest_disabled",
                    $"A browser policy disables Guest mode in {browser.Name}. Try the other browser if it is available.");
            directory = Directory.CreateTempSubdirectory(DirectoryPrefix);
            string profile = Path.Combine(directory.FullName, "Profile");
            const string title = "SnapStep clean browser";
            string page = "data:text/html," + Uri.EscapeDataString($"<title>{title}</title><h1>{title}</h1>" +
                "<p>Enter a website in the address bar to begin.</p>");
            job = StartInJob(browser.Executable, profile, page);
            var elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed < TimeSpan.FromSeconds(12))
            {
                cancellationToken.ThrowIfCancellationRequested();
                // A fresh data directory alone does not prevent Edge from signing in with Windows.
                if (Directory.Exists(Path.Combine(profile, GuestDirectory)) &&
                    File.Exists(Path.Combine(profile, "Local State")) &&
                    WindowTarget.Available().Find(window => window.Title.StartsWith(title, StringComparison.Ordinal) &&
                        InJob(window.ProcessId, job)) is { } target)
                {
                    return new(job, directory, target);
                }
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
            failure = new StudioException("clean_browser_timeout",
                $"Could not verify Guest mode in {browser.Name}. Try the other browser if it is available.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or OperationCanceledException
            or System.Security.SecurityException)
        {
            failure = new StudioException("clean_browser_start",
                $"Could not open a clean {browser.Name} window. Try another browser or choose Window.");
        }
        catch
        {
            job?.Dispose();
            if (directory != null) await RemoveProfileAsync(directory).ConfigureAwait(false);
            throw;
        }
        job?.Dispose();
        if (directory != null && !await RemoveProfileAsync(directory).ConfigureAwait(false))
            throw new StudioException("clean_browser_cleanup", "SnapStep could not remove its temporary browser profile.");
        cancellationToken.ThrowIfCancellationRequested();
        throw failure;
    }

    internal Task<bool> CloseAsync()
    {
        job.Dispose();
        return RemoveProfileAsync(directory);
    }

    private static async Task<bool> RemoveProfileAsync(DirectoryInfo directory)
    {
        if (!directory.Name.StartsWith(DirectoryPrefix, StringComparison.Ordinal) ||
            !string.Equals(directory.Parent?.FullName, Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())),
                StringComparison.OrdinalIgnoreCase)) return false;

        for (int attempt = 0; attempt < 16; attempt++)
        {
            try
            {
                if (File.GetAttributes(directory.FullName).HasFlag(FileAttributes.ReparsePoint)) return false;
                directory.Delete(recursive: true);
                return true;
            }
            catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException) { return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt < 15) await Task.Delay(100).ConfigureAwait(false);
            }
        }
        return false;
    }

    private static SafeFileHandle StartInJob(string executable, string profile, string page)
    {
        const uint killOnClose = 0x2000;
        const uint createSuspended = 0x0004;
        const int extendedLimitInformation = 9;
        var job = CreateJobObject(0, 0);
        try
        {
            if (job.IsInvalid) throw new Win32Exception();
            var limits = new JobLimits { Basic = new BasicJobLimits { Flags = killOnClose } };
            if (!SetInformationJobObject(job, extendedLimitInformation, ref limits, (uint)Marshal.SizeOf<JobLimits>()))
                throw new Win32Exception();
            var command = new StringBuilder($"\"{executable}\" --user-data-dir=\"{profile}\" --no-first-run " +
                "--guest --no-default-browser-check --disable-background-mode --disable-background-networking --disable-extensions --disable-sync " +
                $"--disable-features=msEdgeFirstRunExperience --new-window \"{page}\"");
            var startup = new StartupInfo { Size = (uint)Marshal.SizeOf<StartupInfo>() };
            if (!CreateProcess(executable, command, 0, 0, false, createSuspended, 0,
                    Path.GetDirectoryName(executable), ref startup, out var created)) throw new Win32Exception();
            using var process = new SafeProcessHandle(created.Process, true);
            using var thread = new SafeFileHandle(created.Thread, true);
            // Contain the launcher before it can spawn a browser process or create a window.
            if (!AssignProcessToJobObject(job, process))
            {
                var failure = new Win32Exception();
                TerminateProcess(process, 1);
                throw failure;
            }
            if (ResumeThread(thread) == uint.MaxValue) throw new Win32Exception();
            return job;
        }
        catch
        {
            job.Dispose();
            throw;
        }
    }

    private static bool InJob(uint processId, SafeFileHandle job)
    {
        const uint queryLimitedInformation = 0x1000;
        using var process = OpenProcess(queryLimitedInformation, false, processId);
        return !process.IsInvalid && IsProcessInJob(process, job, out bool member) && member;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicJobLimits
    {
        internal long ProcessTime, JobTime;
        internal uint Flags;
        internal nuint MinimumWorkingSet, MaximumWorkingSet;
        internal uint ActiveProcessLimit;
        internal nuint Affinity;
        internal uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        internal BasicJobLimits Basic;
        internal ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        internal nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemory, PeakJobMemory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        internal uint Size;
        internal nint Reserved, Desktop, Title;
        internal uint X, Y, Width, Height, XChars, YChars, Fill, Flags;
        internal ushort ShowWindow, ReservedBytes;
        internal nint ReservedBuffer, StandardInput, StandardOutput, StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        internal nint Process, Thread;
        internal uint ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(nint attributes, nint name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref JobLimits limits, uint length);
    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder command, nint processAttributes, nint threadAttributes,
        bool inheritHandles, uint flags, nint environment, string? currentDirectory, ref StartupInfo startup, out ProcessInfo process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(SafeFileHandle thread);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, uint processId);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsProcessInJob(SafeProcessHandle process, SafeFileHandle job, [MarshalAs(UnmanagedType.Bool)] out bool member);
}
