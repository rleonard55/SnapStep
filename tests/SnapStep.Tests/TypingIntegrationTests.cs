using System.Diagnostics;
using System.IO;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    [Fact]
    public void LateTypingMovesWithItsOwnLabelAndClickFrame()
    {
        var click = new Observation(30, Gesture.Click, 70, 85, 70, 85, 450, 300, 96);
        var field = click with { Gesture = Gesture.TypeText, Milliseconds = 25 };
        var labels = new Dictionary<int, ClickedControl> { [0] = new("Next", ClickedRole.Button), [1] = new("Filter", ClickedRole.Field) };
        var values = new Dictionary<int, string> { [1] = "123" };
        var frames = new Dictionary<int, byte[]> { [0] = [1, 2, 3] };
        var sequence = RecordingBar.OrderFields([click, field], new() { [field] = click }, labels, values, frames);
        Assert.Equal([field, click], sequence);
        Assert.Equal("123", values[0]);
        Assert.False(values.ContainsKey(1));
        Assert.Equal(new ClickedControl("Filter", ClickedRole.Field), labels[0]);
        Assert.Equal(new ClickedControl("Next", ClickedRole.Button), labels[1]);
        Assert.Equal(frames[0], frames[1]);
    }

    [Fact]
    public void LocalEntrySuggestionsRequireOneUnambiguousShortToken()
    {
        static LocalOcr.Word Word(string text) => new(text, new(0, 0, 60, 20), 0);
        Assert.Equal("123", LocalOcr.SelectEntry([Word("123")]));
        Assert.Null(LocalOcr.SelectEntry([Word("123"), Word("456")]));
        foreach (var text in new[] { "password", "123456", "••••", "a@b", "two words", "x", "" })
            Assert.Null(LocalOcr.SelectEntry([Word(text)]));
    }

    // Dedicated browser processes with temporary profiles. The only document
    // changes its own synthetic input at measured intervals. No user tabs, network
    // endpoints, global key injection, clipboard or remote debugging port.
    [Theory, Trait("Category", "Browser")]
    [InlineData("Chrome")]
    [InlineData("Edge")]
    public Task RapidBrowserFieldEdits(string browser) => Sta(async () =>
    {
        string exe = browser == "Chrome"
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe");
        Assert.True(File.Exists(exe), $"Install {browser} to run this attended check.");
        var root = Directory.CreateTempSubdirectory("SnapStep_Test_");
        string prefix = "SnapStep typing " + Guid.NewGuid().ToString("N");
        string page = Path.Combine(root.FullName, "index.html");
        await File.WriteAllTextAsync(page, $$"""
            <!doctype html><meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline'">
            <title>{{prefix}}</title>
            <p>SnapStep offline typing test</p>
            <input aria-label="First amount" autofocus><input aria-label="Second amount">
            <textarea aria-label="Description"></textarea><button>Finish</button>
            <script>
            const wait = ms => new Promise(r => setTimeout(r, ms));
            (async () => {
              const fields = document.querySelectorAll('input,textarea,button'), gaps = [];
              fields[0].focus();
              while (!document.hasFocus()) await wait(100);
              await wait(4000);
              for (const [i,delay,values] of [
                [0,110,['1','12','129','12','123']],
                [1,65,['4','45','456']],
                [2,35,['Q','Qu','Qui','Quic','Quick']]
              ]) {
                let last, times = [];
                for (const value of values) {
                  await wait(delay);
                  if (!document.hasFocus() || document.activeElement !== fields[i]) return;
                  const now = performance.now();
                  if (last) times.push(Math.round(now-last));
                  last = now;
                  // Exercise the browser editor, including a correction and
                  // the native input events it raises, on this test page only.
                  if (value.length < fields[i].value.length) document.execCommand('delete');
                  else document.execCommand('insertText', false, value.slice(-1));
                  if (fields[i].value !== value) return;
                }
                fields[i+1].focus();
                gaps.push(times.join(','));
              }
              document.title += ' done ' + gaps.join(' / ');
            })();
            </script>
            """);
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var arg in new[] { "--no-first-run", "--no-default-browser-check", "--disable-background-networking",
            "--disable-features=msEdgeFirstRunExperience", "--disable-sync", "--disable-extensions", "--disable-background-mode", "--host-resolver-rules=MAP * ~NOTFOUND",
            "--user-data-dir=" + Path.Combine(root.FullName, "profile"), "--app=" + new Uri(page).AbsoluteUri })
            start.ArgumentList.Add(arg);
        using var launcher = Process.Start(start)!;
        Process? host = null;
        try
        {
            WindowTarget? Find() => WindowTarget.Available().SingleOrDefault(t =>
                t.Title.Contains(prefix, StringComparison.Ordinal) && (host == null || t.ProcessId == host.Id));
            WindowTarget? target = null;
            for (int i = 0; i < 120 && (target = Find()) == null; i++) await Task.Delay(100);
            Assert.NotNull(target);
            // Edge can relaunch the app window in another process. Only attach
            // to this run's unguessable title and the expected executable.
            using var candidate = Process.GetProcessById((int)target.ProcessId);
            Assert.Equal(exe, candidate.MainModule?.FileName, ignoreCase: true);
            host = Process.GetProcessById(candidate.Id);
            var bar = new RecordingBar(target, new(false, true, false)) { ShowActivated = false, Left = 20 };
            bar.Show();
            try
            {
                for (int i = 0; i < 200 && Find()?.Title.Contains(" done ") != true; i++) await Task.Delay(100);
                string title = Find()?.Title ?? "";
                Assert.Contains(" done ", title);
                Console.WriteLine($"{browser} gaps in ms {title.Split(" done ")[1].Split(" - ")[0]}");
                await Task.Delay(600);
            }
            finally { bar.Close(); }
            var recording = await bar.FinishAsync();
            recording.Validate(recording.Id);
            Assert.Equal(["123", "456", "Quick"], recording.Timeline.Steps.Select(s => s.Demo?.Input));
        }
        finally
        {
            using var app = host ?? launcher;
            if (!app.HasExited)
            {
                if (app.MainWindowTitle.Contains(prefix, StringComparison.Ordinal)) app.CloseMainWindow();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await app.WaitForExitAsync(timeout.Token); }
                catch (OperationCanceledException) when (app.Id == launcher.Id) { app.Kill(entireProcessTree: true); await app.WaitForExitAsync(); }
            }
            // Crash reporting helpers sometimes hold the isolated profile briefly after exit.
            for (int attempt = 0; ; attempt++)
            {
                try { root.Delete(true); break; }
                catch (IOException) when (attempt < 24) { await Task.Delay(250); }
            }
        }
    });
}
