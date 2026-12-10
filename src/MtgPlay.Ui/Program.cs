using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace MtgPlay.Ui;

/// <summary>
/// `dotnet run --project src/MtgPlay.Ui -c Release [-- --port 5170] [--no-browser]`: serves the human seat's page on
/// http://127.0.0.1:&lt;port&gt; only, prints the address and opens the default browser.
/// </summary>
public static class Program
{
    private const string Usage =
        "usage: MtgPlay.Ui [--port 5170] [--no-browser] [--decks DIR] [--out out/human-games.jsonl]\n" +
        "Serves the page on http://127.0.0.1:<port> only (never other machines) and opens your browser.";

    public static async Task<int> Main(string[] args)
    {
        int port = 5170;
        bool browser = true;
        string? decks = null, outPath = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--help" or "-h": Console.WriteLine(Usage); return 0;
                case "--no-browser": browser = false; break;
                case "--port" when i + 1 < args.Length: port = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
                case "--decks" when i + 1 < args.Length: decks = args[++i]; break;
                case "--out" when i + 1 < args.Length: outPath = args[++i]; break;
                default: Console.Error.WriteLine($"bad argument '{args[i]}'\n{Usage}"); return 2;
            }
        }

        string home = Home();
        var o = new UiOptions
        {
            Port = port,
            DecksDir = decks ?? Path.Combine(home, "decks"),
            RecordsPath = outPath ?? Path.Combine(home, "out", "human-games.jsonl"),
        };
        await using var server = new UiServer(o);
        try { await server.StartAsync(); }
        catch (IOException e)
        {
            Console.Error.WriteLine($"could not listen on 127.0.0.1:{port} ({e.Message}). Is it already running? Try --port {port + 1}.");
            return 1;
        }
        Console.WriteLine($"MTG play version {PlayVersion.Current} (engine {MtgEngine.EngineVersion.Current}): open {server.Url} in your browser. Close this window to stop.");
        Console.WriteLine($"Finished games are written to {o.RecordsPath}");
        if (browser && HasDesktop()) OpenBrowser(server.Url);

        await server.WaitForShutdownAsync();   // Ctrl+C or closing the window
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

    private static void OpenBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) { Console.WriteLine($"(could not open the browser: {e.Message}; open {url} yourself)"); }
    }
}
