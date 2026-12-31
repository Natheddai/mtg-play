using System.Text.Json;
using MtgPlay;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>The test build's bug report and its list of cards that don't work yet (ROADMAP "Milestone 3 release").</summary>
public static partial class Program
{
    private static void BugReportTests()
    {
        Test("report: the saved file has the build, seed and plain-words log, and its answers replay to the same file", ReportReplays);
        Test("report: --replay gives a game with mulligans, a cancel and a concede back byte for byte, and refuses another version", ReportCommand);
        Test("report P2: the file is the same when seat 1's library order differs", ReportHidesOthers);
        Test("report: after an engine error the page is told, and the file holds the error without paths, names or addresses", ReportAfterError);
        Test("missing: every deck line that is not supported is listed, from the deck files", MissingCards);
    }

    private static string TempDir() => Directory.CreateTempSubdirectory("mtgplay-report").FullName;

    private static string SaveReport(Ui ui, string dir)
    {
        var res = ui.Post("/api/report", new { });
        Assert(res.GetProperty("ok").GetBoolean(), "report refused: " + res);
        return File.ReadAllText(Path.Combine(dir, res.GetProperty("file").GetString()!));
    }

    /// <summary>Starts seed 0 with the frodo deck, clicks <paramref name="clicks"/> times, concedes if asked, saves.</summary>
    private static string ReportAfter(int clicks, bool concede, Func<Runner.Setup, Runner.Setup>? transform = null)
    {
        string dir = TempDir();
        using var ui = new Ui(UiOpts(transform: transform) with { ReportDir = dir });
        Assert(!ui.Post("/api/report", new { }).GetProperty("ok").GetBoolean(), "no report before a game");
        ui.Post("/api/new", new { deck = "frodo", seed = 0 });
        for (int n = 0; n < clicks; n++)
        {
            using var doc = JsonDocument.Parse(ui.State());
            if (doc.RootElement.GetProperty("game").GetProperty("end").ValueKind != JsonValueKind.Null) break;
            ClickFirst(ui, doc.RootElement.GetProperty("view").GetProperty("prompt"));
        }
        if (concede) ui.Post("/api/concede", new { });
        return SaveReport(ui, dir);
    }

    private static void ReportReplays()
    {
        string text = ReportAfter(60, concede: false);
        Assert(text.Contains("Version " + PlayVersion.Current + ", engine "), "build");
        Assert(text.Contains("Seed: 0\r\n") && text.Contains("Your deck: frodo."), "seed and deck");
        Assert(text.Contains(BugReport.LogHeading + "\r\nTurn 1: "), "the log in words:\n" + text);
        Assert(!text.Contains(Root) && !text.Contains(Path.GetTempPath()), "no folder path");

        var lines = text.Split("\r\n").ToList();
        using var data = JsonDocument.Parse(lines[lines.IndexOf(BugReport.ReplayMarker) + 1]);
        string dir = TempDir();
        using var ui = new Ui(UiOpts() with { ReportDir = dir });
        ui.Post("/api/new", new { deck = data.RootElement.GetProperty("deck").GetString(), seed = data.RootElement.GetProperty("seed").GetUInt64() });
        var answers = data.RootElement.GetProperty("answers").EnumerateArray().ToList();
        Assert(answers.Count == 60, $"60 answers kept, got {answers.Count}");
        foreach (var a in answers)
            Assert(ui.Post("/api/answer", new
            {
                requestId = a.GetProperty("requestId").GetInt32(),
                pick = a.GetProperty("pick"),
                pairs = a.GetProperty("pairs"),
                cancel = a.GetProperty("cancel").GetBoolean(),
            }).GetProperty("ok").GetBoolean(), "replayed answer refused");
        Eq(SaveReport(ui, dir), text, "the replayed game's report");
        Eq(SaveReport(ui, dir), text, "a second report of the same game");
        Eq(Directory.GetFiles(dir).Length, 2, "each report is a new file");

        string conceded = ReportAfter(3, concede: true);
        Assert(conceded.Contains("\"concede\":true") && conceded.Contains("The game had ended: "), "a conceded game's report");
    }

    private static void ReportCommand()
    {
        string dir = TempDir();
        using var ui = new Ui(UiOpts() with { ReportDir = dir });
        ui.Post("/api/new", new { deck = "frodo", seed = 2000 });
        int mulligans = 0, cancels = 0;
        for (int n = 0; n < 400 && (cancels == 0 || n < 40); n++)
        {
            using var doc = JsonDocument.Parse(ui.State());
            Assert(doc.RootElement.GetProperty("game").GetProperty("end").ValueKind == JsonValueKind.Null, "the game is still going");
            var prompt = doc.RootElement.GetProperty("view").GetProperty("prompt");
            string type = prompt.GetProperty("kind").GetString()!;
            int rid = prompt.GetProperty("requestId").GetInt32();
            var options = prompt.GetProperty("options").EnumerateArray().ToList();
            object? body = null;
            if (type == "MulliganRequest" && mulligans < 2) { mulligans++; body = new { requestId = rid, pick = new[] { 1 } }; }
            else if (cancels == 0 && prompt.GetProperty("cancelable").GetBoolean()) { cancels++; body = new { requestId = rid, cancel = true }; }
            else if (cancels == 0 && type == "PriorityActionRequest")
            {
                // Play a land or start a cast, so that something can be backed out of.
                int i = options.FindIndex(o => o.GetProperty("action").GetString() != "Pass" && o.GetProperty("affordable").GetBoolean());
                if (i >= 0) body = new { requestId = rid, pick = new[] { i } };
            }
            if (body == null) ClickFirst(ui, prompt);
            else Assert(ui.Post("/api/answer", body).GetProperty("ok").GetBoolean(), "answer refused at " + type);
        }
        Eq(mulligans, 2, "mulligans");
        Eq(cancels, 1, "cancels");
        ui.Post("/api/concede", new { });
        string text = SaveReport(ui, dir);
        Assert(text.Contains("\"cancel\":true") && text.Contains("\"concede\":true"), "the report holds both");

        string file = Path.Combine(dir, "in.txt"), again = Path.Combine(dir, "again.txt");
        File.WriteAllText(file, text, new System.Text.UTF8Encoding(false));
        Eq(MtgPlay.Ui.Program.Run(new[] { "--replay", file, "--write", again, "--decks", DecksDir }, _ => null).Result, 0, "exit code");
        Assert(File.ReadAllBytes(again).SequenceEqual(File.ReadAllBytes(file)), "replayed byte for byte:\n" + File.ReadAllText(again));

        var other = new UiServer(new UiOptions { DecksDir = DecksDir })
            .Replay(text.Replace("\"play\":\"" + PlayVersion.Current + "\"", "\"play\":\"0.1.0\""));
        Assert(other.Report == null && other.Error!.Contains("Check out play 0.1.0"), "another version: " + other.Error);
        Assert(new UiServer(new UiOptions { DecksDir = DecksDir }).Replay("hello").Error!.Contains("no replay data"), "not a report");
    }

    private static void ReportHidesOthers()
    {
        // The pair UiNonInterference's search settles on has to leave seat 1's hand alone; take the first that does.
        var lib = Runner.Prepare(DecksDir, UiServer.SeatsFor("frodo")).SeatDecks[1].Library;
        var a = Window(null);
        for (int i = lib.Count - 1; i > 0; i--)
        {
            int j = Enumerable.Range(0, i).Reverse().FirstOrDefault(k => lib[k] != lib[i], -1);
            if (j < 0 || !Window(s => SwapSeat1(s, i, j)).Seat1Hands.SequenceEqual(a.Seat1Hands)) continue;
            Eq(ReportAfter(a.Bodies.Count, false, s => SwapSeat1(s, i, j)), ReportAfter(a.Bodies.Count, false), "report after the swap");
            return;
        }
        throw new Exception("no swap stayed below seat 1's hand");
    }

    private static void ReportAfterError()
    {
        string dir = TempDir();
        string secret = @"C:\Users\Some Person\Downloads\MTG play\decks\frodo.json";
        using var ui = new Ui(UiOpts() with { ReportDir = dir, DebugFault = () => throw new InvalidOperationException($"boom at '{secret}' for someone@example.com") });
        ui.Post("/api/new", new { deck = "frodo", seed = 0 });
        using var doc = JsonDocument.Parse(ui.State());
        var prompt = doc.RootElement.GetProperty("view").GetProperty("prompt");
        var (pick, pairs) = Prompts.FirstOption(prompt);
        var res = ui.Post("/api/answer", new { requestId = prompt.GetProperty("requestId").GetInt32(), pick, pairs });
        Assert(!res.GetProperty("ok").GetBoolean() && res.TryGetProperty("crashed", out _), "the page is told: " + res);
        string text = SaveReport(ui, dir);
        Assert(text.Contains("The game hit an error:") && text.Contains("InvalidOperationException") && text.Contains("boom at"), "the error");
        Assert(!text.Contains("Some Person") && !text.Contains("Downloads") && !text.Contains("example.com") && !text.Contains(Root), "scrubbed:\n" + text);
        Assert(text.Contains("\"answers\":[{"), "the answer that failed is kept");

        Eq(BugReport.Scrub(@"see \\server\share\me"), "see (path)", "share");
        Eq(BugReport.Scrub("in /home/pat smith/games/x.cs:line 5"), "in (path):line 5", "unix path");
        Eq(BugReport.Scrub(@"at C:\Users\O'Name\games\x.cs:line 5"), "at (path)", "an apostrophe in a Windows folder");
        Eq(BugReport.Scrub("in /home/o'name/games/x.cs:line 5"), "in (path):line 5", "an apostrophe in a unix folder");
        Eq(BugReport.Scrub(@"file 'C:\games\x.cs' is gone"), "file '(path)' is gone", "a quoted path");
        Eq(BugReport.Scrub(@"missing C:\Users\O'Name"), "missing (path)", "a path that ends at a folder with an apostrophe");
        Eq(BugReport.Scrub("{T}: Add {R/W}. 2/2"), "{T}: Add {R/W}. 2/2", "game text is left alone");
    }

    private static void MissingCards()
    {
        using var ui = new Ui(UiOpts());
        using var doc = JsonDocument.Parse(ui.Http.GetStringAsync("/api/missing").GetAwaiter().GetResult());
        var decks = doc.RootElement.GetProperty("decks").EnumerateArray().ToList();
        Eq(decks.Count, 4, "decks");
        foreach (var d in decks)
        {
            string name = d.GetProperty("deck").GetString()!;
            using var file = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(DecksDir, name + ".json")));
            var want = file.RootElement.GetProperty("list").EnumerateArray()
                .Where(l => l.GetProperty("status").GetString() != "supported").Select(l => l.GetProperty("name").GetString()!).ToList();
            var got = d.GetProperty("cards").EnumerateArray().ToList();
            Assert(want.SequenceEqual(got.Select(c => c.GetProperty("name").GetString()!)), name + " names");
            Assert(got.All(c => c.GetProperty("why").GetString()!.Length > 0), name + " says why");
            Eq(got.Sum(c => c.GetProperty("count").GetInt32()), Decks.Load(Path.Combine(DecksDir, name + ".json")).StandIns.Count, name + " copies equal its stand-ins");
        }
        var js = File.ReadAllText(Path.Combine(Root, "src", "MtgPlay.Ui", "wwwroot", "app.js"));
        // The start page, the game and the end-of-game box; a report cannot be made before a game.
        Assert(js.Split("click: showMissing").Length == 4 && js.Split("click: reportBug").Length == 3, "app.js: Known problems on three screens, Report a bug on two");
    }
}
