using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MtgPlay.Ui;

/// <summary>
/// The game already listening on the port when the program starts (0.8.0, the user's report: opening 0.7.0 showed the
/// running 0.5.0 game with no warning). Read only through GET /api/state and closed only through POST /api/quit, which
/// 0.5.0, 0.6.0 and 0.7.0 already answer.
/// </summary>
public sealed record OtherCopy(string Version, bool GameInProgress)
{
    /// <summary>The game at <paramref name="url"/>; null when what answers there is not this game.</summary>
    public static async Task<OtherCopy?> At(string url)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        // A game in progress can be busy for a while (the computer players answer inside one request): ask a few times.
        for (int attempt = 0; ; attempt++)
        {
            try { return Read(await http.GetStringAsync(url + "/api/state")); }
            catch (TaskCanceledException) when (attempt < 40) { }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { return null; }
        }
    }

    public static OtherCopy? Read(string state)
    {
        using var doc = JsonDocument.Parse(state);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("play", out var play) || !root.TryGetProperty("engine", out _)
            || play.ValueKind != JsonValueKind.String) return null;
        bool inProgress = root.TryGetProperty("game", out var game) && game.ValueKind == JsonValueKind.Object
            && game.TryGetProperty("end", out var end) && end.ValueKind == JsonValueKind.Null;
        return new OtherCopy(play.GetString()!, inProgress);
    }

    /// <summary>The question asked before an other version is closed.</summary>
    public string Question(string mine)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"MTG play version {Version} is still running. You are opening version {mine}.\n\n");
        if (GameInProgress)
            text.Append(CultureInfo.InvariantCulture, $"A game is in progress in version {Version}. If you close it, that game is lost.\n\n");
        text.Append(CultureInfo.InvariantCulture, $"Close version {Version} and start version {mine}?\n\nNo leaves version {Version} running and starts nothing.");
        return text.ToString();
    }

    /// <summary>Asks the game at <paramref name="url"/> to stop. False when it could not be asked.</summary>
    public static async Task<bool> Close(string url)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        try
        {
            using var body = new StringContent("{}", Encoding.UTF8, "application/json");
            using var answer = await http.PostAsync(url + "/api/quit", body);
            return answer.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
    }
}
