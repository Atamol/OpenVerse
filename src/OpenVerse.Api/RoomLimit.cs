using System.Net.Http.Json;

namespace OpenVerse.Api;

// Present also holds a room that emptied a moment ago. Playing holds an engine pair
public sealed record BattleRooms(string[] Present, string[] Playing, int? Max);

// The boards live in the battle server, so only that process can tell how many more rooms the machine can take
public sealed class RoomLimit(string url, string key)
{
    // A machine-wide proxy would take the question to itself
    readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };

    public static Func<BattleRooms?>? FromEnvironment() =>
        Environment.GetEnvironmentVariable("OPENVERSE_ROOMS_URL") is { Length: > 0 } url
        && Environment.GetEnvironmentVariable("OPENVERSE_ROOMS_KEY") is { Length: > 0 } key
            ? new RoomLimit(url, key).Ask : null;

    public BattleRooms? Ask()
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("X-Rooms-Key", key);
            using var res = _http.Send(req);
            res.EnsureSuccessStatusCode();
            return res.Content.ReadFromJsonAsync<BattleRooms>().GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        {
            Console.WriteLine($"RoomLimit: the battle server did not say how many rooms it can take ({e.Message}), opening the room anyway");
            return null;
        }
    }
}
