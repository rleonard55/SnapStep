// Built with the Windows .NET Framework compiler. This helper runs before the
// self-contained runtime can be replaced and never accepts a path from MSI properties.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class CloseSnapStep
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder title, int limit);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    private static bool RequestClose(Process process, bool legacy)
    {
        IntPtr window = process.MainWindowHandle;
        if (window == IntPtr.Zero || !IsWindowEnabled(window)) return false;
        var title = new StringBuilder(256);
        GetWindowText(window, title, title.Capacity);
        string caption = title.ToString();
        // During capture the hidden editor is replaced by a recording toolbar.
        if (legacy ? caption != "SnapSteps Studio" : caption != "SnapStep" &&
            (!caption.StartsWith("SnapStep  \u2022  ", StringComparison.Ordinal) || caption == "SnapStep  \u2022  Recording controls")) return false;
        uint owner;
        GetWindowThreadProcessId(window, out owner);
        return owner == process.Id && PostMessage(window, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
    }

    internal static bool TryClose(string installed, bool interactive, int timeout)
    {
        int session;
        using (var current = Process.GetCurrentProcess()) session = current.SessionId;
        bool ready = true;
        var clock = Stopwatch.StartNew();
        string name = Path.GetFileNameWithoutExtension(installed);
        foreach (var process in Process.GetProcessesByName(name))
        using (process)
        {
            try
            {
                if (process.SessionId != session || !string.Equals(process.MainModule.FileName, installed,
                    StringComparison.OrdinalIgnoreCase)) continue;
                // A silent installation cannot resolve an unsaved-work prompt.
                if (!interactive || !RequestClose(process, name.Equals("SnapSteps", StringComparison.OrdinalIgnoreCase)) ||
                    !process.WaitForExit(Math.Max(0, timeout - (int)clock.ElapsedMilliseconds))) ready = false;
            }
            catch (InvalidOperationException) { if (!process.HasExited) ready = false; }
            catch (Win32Exception) { ready = false; }
        }
        return ready;
    }

    private static string[] LegacyEditors()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\SnapSteps"))
        {
            if (key == null || !Equals(key.GetValue("DisplayName"), "SnapSteps") || !Equals(key.GetValue("Publisher"), "SnapSteps"))
                return new string[0];
            Version version;
            string directory = key.GetValue("InstallLocation") as string;
            if (!Version.TryParse(key.GetValue("DisplayVersion") as string, out version) || version.Major != 1 ||
                string.IsNullOrEmpty(directory) || directory.Length < 3 || directory[1] != ':' || directory[2] != '\\')
                return new string[0];
            directory = Path.GetFullPath(directory);
            return new[] { Path.Combine(directory, "SnapSteps.exe"), Path.Combine(directory, "SnapSteps", "SnapSteps.exe") };
        }
    }

    private static void UpdateLegacyShortcuts(string installed, string[] legacy)
    {
        foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory })
            UpdateLegacyShortcut(Path.Combine(Environment.GetFolderPath(folder), "SnapSteps.lnk"), installed, legacy);
    }

    internal static void UpdateLegacyShortcut(string path, string installed, string[] legacy)
    {
        if (!File.Exists(installed) || legacy.Length == 0 || !Path.IsPathRooted(path) || !File.Exists(path) ||
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return;
        var type = Type.GetTypeFromProgID("WScript.Shell");
        if (type == null) return;
        object shell = Activator.CreateInstance(type);
        try
        {
            var link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
            try
            {
                var linkType = link.GetType();
                string target = linkType.InvokeMember("TargetPath", BindingFlags.GetProperty, null, link, null) as string;
                if (!Array.Exists(legacy, old => string.Equals(old, target, StringComparison.OrdinalIgnoreCase))) return;
                if (!string.IsNullOrEmpty(linkType.InvokeMember("Arguments", BindingFlags.GetProperty, null, link, null) as string)) return;
                linkType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { installed });
                linkType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { Path.GetDirectoryName(installed) });
                linkType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, link, new object[] { installed + ",0" });
                linkType.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        int level;
        bool interactive = args.Length == 1 && int.TryParse(args[0], out level) && level >= 3 && Environment.UserInteractive;
        string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "SnapStep", "SnapStep.exe");
        string[] legacy;
        try { legacy = LegacyEditors(); }
        catch (IOException) { return 1; }
        catch (ArgumentException) { return 1; }
        catch (UnauthorizedAccessException) { return 1; }
        if (args.Length == 1 && args[0] == "migrate-shortcuts")
        {
            try { UpdateLegacyShortcuts(installed, legacy); }
            catch (IOException) { return 1; }
            catch (UnauthorizedAccessException) { return 1; }
            catch (COMException) { return 1; }
            catch (TargetInvocationException) { return 1; }
            return 0;
        }
        while (!TryClose(installed, interactive, 12000) || Array.Exists(legacy, path => !TryClose(path, interactive, 12000)))
        {
            if (!interactive || MessageBox.Show(
                "SnapStep is still open. Finish recording and close it. For SnapSteps 1.x, use Quit from its tray icon. Then choose Retry.",
                "SnapStep upgrade", MessageBoxButtons.RetryCancel, MessageBoxIcon.Information,
                MessageBoxDefaultButton.Button1, MessageBoxOptions.DefaultDesktopOnly) != DialogResult.Retry) return 1;
        }
        return 0;
    }
}
