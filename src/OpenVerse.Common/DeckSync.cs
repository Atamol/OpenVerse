using System.Net.Http.Json;
using System.Text.Json;

namespace OpenVerse.Common;

public sealed class DeckSync(DeckStore store, HttpClient http, Func<string?> header)
{
    const string Decks = "/openverse/decks";

    string? _sent;

    public string State => header() is { } h ? store.State(HeaderCodec.Decode(h)) : "";

    // The host may still have changes from a session that was cut off
    public async Task Bring(CancellationToken stop)
    {
        await TakeBack(stop);
        await Send(Decks, stop);
    }

    public async Task Exchange(CancellationToken stop)
    {
        await TakeBack(stop);
        if (State != _sent) await Send(Decks + "/changes", stop);
    }

    async Task Send(string path, CancellationToken stop)
    {
        // read before the decks, so that one saved in between counts as a change
        var state = State;
        if (header() is not { } h || store.All(HeaderCodec.Decode(h)) is not { Count: > 0 } decks) return;
        using var req = Request(HttpMethod.Post, path, h);
        req.Content = new StringContent(JsonSerializer.Serialize(decks));
        using var res = await http.SendAsync(req, stop);
        res.EnsureSuccessStatusCode();
        _sent = state;
    }

    public async Task TakeBack(CancellationToken stop)
    {
        if (header() is not { } h) return;
        using var req = Request(HttpMethod.Get, Decks, h);
        using var res = await http.SendAsync(req, stop);
        res.EnsureSuccessStatusCode();
        store.Merge(HeaderCodec.Decode(h), await res.Content.ReadFromJsonAsync<List<Deck>>(stop) ?? []);
    }

    static HttpRequestMessage Request(HttpMethod method, string path, string h) => new(method, path) { Headers = { { "UDID", h } } };
}
