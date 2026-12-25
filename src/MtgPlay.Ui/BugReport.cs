using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MtgEngine;

namespace MtgPlay.Ui;

/// <summary>One thing the human seat sent to the engine, in order: enough, with the deck and seed, to replay the game.</summary>
public sealed record HumanAnswer(int RequestId, int[] Pick, int[][] Pairs, bool Cancel = false, bool Concede = false);

/// <summary>
/// The bug report file the player sends (ROADMAP "Milestone 3 release"): plain words first (the build, the seed, the
/// table now, the game log), then the player's own answers for a replay. Built from seat 0's <see cref="PlayerSeat"/>,
/// its <see cref="GameLog"/> and its answers only, so it holds no hidden card. It holds no name, address or path: the
/// only free text in it is an engine or error message, and that goes through <see cref="Scrub"/>.
/// </summary>
public static class BugReport
{
    /// <summary>The line above the replay data (one line of JSON follows it).</summary>
    public const string ReplayMarker = "Replay data (for the builder):";
    public const string LogHeading = "What happened (game log)";

    public sealed record Input(ulong Seed, string Deck, IReadOnlyList<string> SeatDecks, PlayerSeat Seat, GameLog Log,
        IReadOnlyList<HumanAnswer> Answers, string? LastRejection, string? Problem, string? EndedBy,
        string Opponents, string OpponentVersion);

    private static string N(long n) => n.ToString(CultureInfo.InvariantCulture);

    public static string Write(Input x)
    {
        var sb = new StringBuilder();
        void Line(string s = "") => sb.Append(s).Append("\r\n");   // Notepad on any Windows

        Line("MTG play bug report");
        Line("Please say what went wrong in the message you send this file with.");
        Line();
        Line("Version " + PlayVersion.Current + ", engine " + EngineVersion.Current + ".");
        Line("Your deck: " + x.Deck + ". The other seats: " + string.Join(", ", x.SeatDecks.Skip(1)) + " (computer players, " + x.Opponents + " " + x.OpponentVersion + ").");
        Line("Seed: " + x.Seed.ToString(CultureInfo.InvariantCulture));
        if (x.EndedBy != null) Line("The game had ended: " + x.EndedBy + ".");
        if (x.LastRejection != null) Line("The last answer was refused: " + Scrub(x.LastRejection));
        if (x.Problem != null) { Line("The game hit an error:"); Line(Scrub(x.Problem)); }
        Line();
        Line("The table now");
        try { Table(x, Line); }
        catch (Exception e) { Line("  (could not be read: " + Scrub(e.Message) + ")"); }
        Line();
        Line(LogHeading);
        foreach (var l in x.Log.Lines) Line((l.Kind == "turn" ? "" : l.Kind == "step" ? "  " : "    ") + Text(x, l));
        Line();
        Line(ReplayMarker);
        Line(JsonSerializer.Serialize(new { play = PlayVersion.Current, engine = EngineVersion.Current, deck = x.Deck, seed = x.Seed,
            opponents = x.Opponents, opponentVersion = x.OpponentVersion, answers = x.Answers },
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        return sb.ToString();
    }

    private static string Who(Input x, int seat) => seat == x.Seat.View().Seat ? "you" : x.SeatDecks[seat] + " (seat " + N(seat + 1) + ")";

    private static string Name(Input x, string def) => x.Seat.CardFacts(def)?.Name ?? (x.Log.Facts.TryGetValue(def, out var f) ? f.Name : def);

    private static string Text(Input x, GameLog.Line line)
    {
        var sb = new StringBuilder();
        int me = x.Seat.View().Seat;
        foreach (var p in line.Parts)
        {
            if (p.Text != null) sb.Append(p.Text);
            else if (p.Card != null) sb.Append(Name(x, p.Card));
            else if (p.Seat is int s) sb.Append(p.Possessive ? (s == me ? "your" : x.SeatDecks[s] + "'s") : s == me ? "you" : x.SeatDecks[s]);
        }
        var t = sb.ToString();
        return t.Length > 0 ? char.ToUpperInvariant(t[0]) + t[1..] : t;
    }

    private static void Table(Input x, Action<string> line)
    {
        var v = x.Seat.View();
        string Cards(IEnumerable<string> defs) { var s = string.Join(", ", defs.Select(d => Name(x, d))); return s.Length > 0 ? s : "nothing"; }
        line(v.Status.IsPreGame ? "  Before the game (mulligans)." : "  Turn " + N(v.TurnNumber) + ", " + Who(x, v.ActivePlayer) + " to play, " +
            GameLog.StepNames.GetValueOrDefault(v.Step, v.Step.ToString()) + ".");
        line("  Asked of you: " + (x.Seat.Pending()?.GetType().Name ?? "nothing"));
        line("  Your hand: " + Cards(v.Self.Hand.Select(c => c.DefinitionId)));
        line("  The stack (top last): " + Cards(v.Stack.Select(c => c.DefinitionId)));
        foreach (var s in v.Seats)
        {
            line("  " + Who(x, s.Seat) + ": " + N(s.Life) + " life, " + N(s.HandSize) + " cards in hand");
            line("    battlefield: " + string.Join(", ", v.Battlefield.Where(p => p.Controller == s.Seat).Select(p =>
                Name(x, p.DefinitionId) + (p.IsToken ? " token" : "") + (p.Tapped ? " (tapped)" : ""))));
            line("    graveyard: " + Cards(s.Graveyard.Select(c => c.DefinitionId)));
        }
        line("  Exile: " + Cards(v.Exile.Select(c => c.DefinitionId)));
    }

    private static readonly Regex Email = new(@"[^\s@""'<>()]+@[^\s@""'<>()]+\.[A-Za-z]{2,}");
    /// <summary>A Windows, network-share or Unix path, to the end of its quote or line (folder names hold spaces).</summary>
    private static readonly Regex FolderPath = new(@"(?<![A-Za-z])[A-Za-z]:[\\/](?:[^\r\n""'<>|]|'(?=\w|[^\r\n""<>|:]*[\\/]))*|\\\\(?:[^\r\n""'<>|]|'(?=\w|[^\r\n""<>|:]*\\))+|(?<![\w.])/(?:[^/\s""':]+(?:'[^/\s""':]+)*/)+(?:[^\r\n""':]|'(?=\w|[^\r\n"":]*/))*");

    /// <summary>Takes email addresses, folder paths and this computer's user and machine names out of a message.</summary>
    public static string Scrub(string s)
    {
        s = Email.Replace(s, "(address)");
        s = FolderPath.Replace(s, "(path)");
        foreach (var name in new[] { Environment.UserName, Environment.MachineName })
            if (name.Length >= 3) s = Regex.Replace(s, @"\b" + Regex.Escape(name) + @"\b", "(name)", RegexOptions.IgnoreCase);
        return s;
    }

    /// <summary>Writes the text to a new file in <paramref name="dir"/> and returns the file's name.</summary>
    public static string Save(string dir, ulong seed, string text)
    {
        Directory.CreateDirectory(dir);
        for (int n = 1; ; n++)
        {
            string name = "bug-report-seed-" + seed.ToString(CultureInfo.InvariantCulture) + "-" + N(n) + ".txt";
            string path = Path.Combine(dir, name);
            if (File.Exists(path)) continue;
            using var f = new FileStream(path, FileMode.CreateNew);
            f.Write(new UTF8Encoding(false).GetBytes(text));
            return name;
        }
    }
}
