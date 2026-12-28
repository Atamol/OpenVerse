using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenVerse.Common;

public sealed record Update(string Version, string Url, string Sha256);

public static class Releases
{
    // releases/latest leaves out anything marked as a pre-release
    const string Address = "https://api.github.com/repos/Atamol/OpenVerse/releases?per_page=10";

    static readonly HttpClient Http = new() { DefaultRequestHeaders = { { "User-Agent", "OpenVerse" } } };
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    public static async Task<Update?> Find(string file)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return Read(await Http.GetStringAsync(Address, limit.Token), BuildInfo.Version, file);
    }

    public static Update? Read(string releases, string current, string file)
    {
        using var doc = JsonDocument.Parse(releases);
        return doc.RootElement.EnumerateArray().Select(r => Installable(r, file)).OfType<Update>()
            .Where(u => Order(u.Version).CompareTo(Order(current)) > 0).MaxBy(u => Order(u.Version));
    }

    static Update? Installable(JsonElement release, string file)
    {
        foreach (var a in release.GetProperty("assets").EnumerateArray())
            if (a.GetProperty("name").GetString() == file
                && a.TryGetProperty("digest", out var d) && d.GetString() is { } digest && digest.StartsWith("sha256:", StringComparison.Ordinal))
                return new(release.GetProperty("tag_name").GetString()!.TrimStart('v'), a.GetProperty("browser_download_url").GetString()!, digest["sha256:".Length..]);
        return null;
    }

    public static async Task<bool> Download(Update update, string to, IProgress<int> progress, HttpClient? http = null)
    {
        using var stalled = new CancellationTokenSource(Patience);
        using var res = await (http ?? Http).GetAsync(update.Url, HttpCompletionOption.ResponseHeadersRead, stalled.Token);
        res.EnsureSuccessStatusCode();
        var total = res.Content.Headers.ContentLength ?? 0;
        await using var from = await res.Content.ReadAsStreamAsync();
        await using var file = File.Create(to);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 16];
        long done = 0;
        for (int n; (n = await from.ReadAsync(buffer, stalled.Token)) > 0;)
        {
            stalled.CancelAfter(Patience);
            await file.WriteAsync(buffer.AsMemory(0, n));
            sha.AppendData(buffer, 0, n);
            done += n;
            if (total > 0) progress.Report((int)(done * 100 / total));
        }
        return Convert.ToHexString(sha.GetHashAndReset()).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    static (Version Number, bool Final, string Label) Order(string v)
    {
        var m = Regex.Match(v, @"(\d+)\.(\d+)(?:\.(\d+))?(?:-([^+]+))?");
        if (!m.Success) return (new(0, 0, 0), false, "");
        int Part(int i) => m.Groups[i].Success ? int.Parse(m.Groups[i].Value) : 0;
        return (new(Part(1), Part(2), Part(3)), !m.Groups[4].Success, m.Groups[4].Value);
    }
}
