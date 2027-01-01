using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace MtgPlay.Ui;

/// <summary>
/// `dotnet run --project src/MtgPlay.Ui -c Release [-- --port 5170] [--no-browser]`: serves the human seat's page on
/// http://127.0.0.1:&lt;port&gt; only and prints the address. UI-3 (one-click start, ruling PLAY-2026-12-23 §6): the page
/// opens in its own window (Microsoft Edge's app mode on Windows, else the default browser), the Quit button stops the
/// program, and starting it a second time opens the running game. 0.8.0: when a different version is running, the
/// player is asked whether to close it (<see cref="OtherCopy"/>), and the program stops a few minutes after its last
/// window closed (<see cref="Presence"/>).
/// </summary>
public static class Program
{
    private const string Usage =
        "usage: MtgPlay.Ui [--port 5170] [--no-browser] [--decks DIR] [--out out/human-games.jsonl] [--replace] [--stop-after 180]\n" +
        "       MtgPlay.Ui --replay BUG-REPORT.txt [--write FILE] [--decks DIR]   replays a report and shows it again\n" +
        "--replace closes a different version that is running, without asking. --stop-after 0 never stops by itself.\n" +
        "Serves the page on http://127.0.0.1:<port> only (never other machines) and opens your browser.";

    public static async Task<int> Main(string[] args)
    {
        // The windowless program has no console: any failure to start is shown, never silent.
        try { return await Run(args, Ask); }
        catch (Exception e)
        {
            Fail($"could not start: {BugReport.Scrub(e.Message)}. Unzip the whole folder again and try once more.");
            return 1;
        }
    }

    /// <summary><paramref name="ask"/> puts a yes/no question to the player; null when there is nobody to ask.</summary>
    public static async Task<int> Run(string[] args, Func<string, bool?> ask)
    {
        int port = 5170;
        bool browser = true, replace = false;
        int stopAfter = 180;   // seconds with no window open
        string? decks = null, outPath = null, replay = null, write = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--help" or "-h": Console.WriteLine(Usage); return 0;
                case "--no-browser": browser = false; break;
                case "--replace": replace = true; break;
                case "--stop-after" when i + 1 < args.Length: stopAfter = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
                case "--port" when i + 1 < args.Length: port = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
                case "--decks" when i + 1 < args.Length: decks = args[++i]; break;
                case "--out" when i + 1 < args.Length: outPath = args[++i]; break;
                case "--replay" when i + 1 < args.Length: replay = args[++i]; break;
                case "--write" when i + 1 < args.Length: write = args[++i]; break;
                default: Console.Error.WriteLine($"bad argument '{args[i]}'\n{Usage}"); return 2;
            }
        }

        string home = Home();
        if (replay != null) return Replay(replay, write, decks ?? Path.Combine(home, "decks"));
        var o = new UiOptions
        {
            Port = port,
            DecksDir = decks ?? Path.Combine(home, "decks"),
            RecordsPath = outPath ?? Path.Combine(home, "out", "human-games.jsonl"),
            ReportDir = Path.Combine(home, "bug-reports"),
            // Outside the program's own folder, so that a new build finds the pictures already downloaded.
            Art = new ArtOptions { Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify), "MtgPlay", "art") },
        };
        o = o with { StopAfterSeconds = stopAfter };
        var server = new UiServer(o);
        try { await server.StartAsync(); }
        catch (IOException e)
        {
            await server.DisposeAsync();
            string url = "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
            var other = await OtherCopy.At(url);
            if (other == null) return PortTaken(port, e);
            if (other.Version == PlayVersion.Current) { if (browser && HasDesktop()) Open(url); return 0; }
            if (!replace)
            {
                bool? yes = ask(other.Question(PlayVersion.Current));
                if (yes == false) return 0;
                if (yes == null)
                {
                    Console.Error.WriteLine($"MTG play version {other.Version} is running on {url}. Start with --replace to close it and start {PlayVersion.Current}.");
                    return 1;
                }
            }
            if (!await OtherCopy.Close(url))
            {
                Fail($"version {other.Version} could not be closed. Press Quit in its window, or restart the PC, then start again.");
                return 1;
            }
            // The old program lets go of the port a moment after it answers.
            for (int attempt = 0; ; attempt++)
            {
                server = new UiServer(o);
                try { await server.StartAsync(); break; }
                catch (IOException again)
                {
                    await server.DisposeAsync();
                    if (attempt == 100) return PortTaken(port, again);
                    await Task.Delay(200);
                }
            }
        }
        await using var running = server;
        Console.WriteLine($"MTG play version {PlayVersion.Current} (engine {MtgEngine.EngineVersion.Current}): open {server.Url} in your browser. Press Quit on the page, or close its window, to stop.");
        Console.WriteLine($"Finished games are written to {o.RecordsPath}");
        if (browser && HasDesktop()) Open(server.Url);

        await server.WaitForShutdownAsync();   // the Quit button, the last window closed, or Ctrl+C
        return 0;
    }

    /// <summary>A bug report played again, then written to <paramref name="write"/> or shown. Records nothing.</summary>
    private static int Replay(string file, string? write, string decks)
    {
        var (report, error) = new UiServer(new UiOptions { DecksDir = decks }).Replay(File.ReadAllText(file));
        if (report == null) { Console.Error.WriteLine(error); return 1; }
        var bytes = new System.Text.UTF8Encoding(false).GetBytes(report);
        if (write != null) File.WriteAllBytes(write, bytes);
        else { using var stdout = Console.OpenStandardOutput(); stdout.Write(bytes); }
        return 0;
    }

    /// <summary>
    /// Where decks/ and out/ are: beside the program when published (the Windows artifact), else the repo root
    /// (dotnet run from a clone).
    /// </summary>
    private static string Home()
    {
        string beside = AppContext.BaseDirectory;
        if (Directory.Exists(Path.Combine(beside, "decks"))) return beside;
        return Decks.FindRepoRoot();
    }

    private static bool HasDesktop()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return true;
        return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) ||
               !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
    }

    private static void Open(string url)
    {
        if (!OpenWindow(url)) OpenBrowser(url);
    }

    /// <summary>The page as its own window: Edge's app mode, when Edge is installed (Windows).</summary>
    private static bool OpenWindow(string url)
    {
        if (!OperatingSystem.IsWindows()) return false;
        string? edge = new[] { "ProgramFiles(x86)", "ProgramFiles", "LocalAppData" }
            .Select(Environment.GetEnvironmentVariable).Where(d => !string.IsNullOrEmpty(d))
            .Select(d => Path.Combine(d!, "Microsoft", "Edge", "Application", "msedge.exe"))
            .FirstOrDefault(File.Exists);
        if (edge == null) return false;
        var start = new ProcessStartInfo(edge) { UseShellExecute = false };
        start.ArgumentList.Add("--app=" + url);
        try { return Process.Start(start) != null; }
        catch (Exception e) { Console.WriteLine($"(could not open the window: {e.Message})"); return false; }
    }

    private static int PortTaken(int port, Exception e)
    {
        Fail($"could not listen on 127.0.0.1:{port} ({e.Message}). Another program uses the port; try --port {port + 1}.");
        return 1;
    }

    /// <summary>A yes/no message box, "No" preselected; null when there is nobody to ask (not Windows, or started with
    /// its output taken).</summary>
    private static bool? Ask(string text)
    {
        if (!OperatingSystem.IsWindows() || !BoxWanted()) return null;
        const uint yesNo = 0x4, warning = 0x30, secondIsDefault = 0x100, foreground = 0x10000, topmost = 0x40000;
        return MessageBoxW(IntPtr.Zero, text, "MTG play", yesNo | warning | secondIsDefault | foreground | topmost) == 6;   // IDYES
    }

    /// <summary>The published Windows program has no console, so a failure is also shown in a message box.</summary>
    private static void Fail(string text)
    {
        Console.Error.WriteLine(text);
        if (OperatingSystem.IsWindows() && BoxWanted()) Message(text);
    }

    private static bool BoxWanted()
    {
        if (!OperatingSystem.IsWindows()) return false;
        nint handle = GetStdHandle(StdErrorHandle);
        uint type = handle is 0 or -1 ? FileTypeUnknown : GetFileType(handle);
        return ShowErrorBox(Console.IsErrorRedirected, type);
    }

    /// <summary>
    /// Whether nobody would otherwise see the error. .NET reports <see cref="Console.IsErrorRedirected"/> true both for
    /// real redirection (a file, a pipe, NUL) and when there is no stream at all, as for a double-clicked program; only
    /// the latter has Win32 file type "unknown".
    /// </summary>
    public static bool ShowErrorBox(bool errorRedirected, uint errorFileType) =>
        !errorRedirected || errorFileType == FileTypeUnknown;

    private const int StdErrorHandle = -12;
    private const uint FileTypeUnknown = 0;

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int which);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(nint handle);

    private static void Message(string text)
    {
        if (OperatingSystem.IsWindows()) MessageBoxW(IntPtr.Zero, text, "MTG play", 0);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr window, string text, string caption, uint type);

    private static void OpenBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) { Console.WriteLine($"(could not open the browser: {e.Message}; open {url} yourself)"); }
    }
}
