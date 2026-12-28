using System.Net.Http.Json;
using System.Text.Json;

namespace OpenVerse.Common;

// A code only works on the server that made it, so this goes by the list of this PC's server and asks the host it joined last
public sealed class DeckCodes(DeckCodeStore store, HttpClient? host) : IDisposable
{
    public static DeckCodes OfThisPc()
    {
        var client = HostAddress.Read(LauncherSettings.Load().Joined) is { } text && Uri.TryCreate($"http://{text}/", UriKind.Absolute, out var address)
            ? new HttpClient(new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(3) }) { BaseAddress = address, Timeout = TimeSpan.FromSeconds(5) }
            : null;
        return new(new DeckCodeStore(DeckCodeStore.DefaultPath), client);
    }

    public string? Host => host?.BaseAddress is { } address ? address.Port == HostAddress.DefaultPort ? address.Host : address.Authority : null;

    public void Dispose() => host?.Dispose();

    public async Task<(string Code, bool OnHost)> Make(DeckCodeStore.Entry deck, CancellationToken stop)
    {
        var answer = await Ask(new { clan = deck.Clan, sub_clan = deck.SubClan, deck_format = deck.Format, cardID = deck.CardIds }, stop);
        if (answer?.deck_code is not { Length: > 0 } code) return (store.Add(deck), false);
        store.Save(code, deck);
        return (code, true);
    }

    public async Task<(DeckCodeStore.Entry? Deck, bool Answered)> Find(string code, CancellationToken stop)
    {
        code = code.Trim().ToUpperInvariant();
        if (store.Get(code) is { } known) return (known, true);
        if (host is null) return (null, true);
        var answer = await Ask(new { deck_code = code }, stop);
        return (answer?.deck is { cardID.Length: > 0 } deck ? new(deck.clan, deck.sub_clan, 1, deck.cardID, deck.rotation_id) : null, answer is not null);
    }

    async Task<Answer?> Ask(object question, CancellationToken stop)
    {
        if (host is null) return null;
        try
        {
            using var res = await host.PostAsJsonAsync("/openverse/deckcode", question, stop);
            return res.IsSuccessStatusCode ? await res.Content.ReadFromJsonAsync<Answer>(stop) : null;
        }
        // InvalidOperationException is for an answer in an unknown encoding
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException
                                  || e is OperationCanceledException && !stop.IsCancellationRequested) { return null; }
    }

    sealed record Answer(string? deck_code, Found? deck);
    sealed record Found(int clan, int[] cardID, int sub_clan = 10, string? rotation_id = null);
}
