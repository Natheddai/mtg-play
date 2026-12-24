using System.Text.Json;

namespace MtgPlay.Ui;

/// <summary>
/// The cards of the four decks that don't work yet, read from the deck files (never typed by hand): every decklist
/// line whose status is not "supported". <see cref="Decks"/> plays each such copy as a basic land.
/// </summary>
public static class NotWorking
{
    public sealed record Card(string Name, int Count, string Why);
    public sealed record Deck(string Name, int Lines, IReadOnlyList<Card> Cards);

    public static IReadOnlyList<Deck> Read(string decksDir, IEnumerable<string> names)
    {
        var r = new List<Deck>();
        foreach (var name in names)
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(decksDir, name + ".json")));
            var cards = new List<Card>();
            int lines = 0;
            foreach (var line in doc.RootElement.GetProperty("list").EnumerateArray())
            {
                lines++;
                string status = line.GetProperty("status").GetString()!;
                if (status == "supported") continue;
                string? Text(string key) => line.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                cards.Add(new Card(line.GetProperty("name").GetString()!, line.GetProperty("count").GetInt32(),
                    Text("blocker") ?? Text("refusal") ?? status));
            }
            r.Add(new Deck(name, lines, cards));
        }
        return r;
    }
}
