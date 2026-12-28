using System.Security.Cryptography;
using System.Text;

namespace OpenVerse.Api;

// The client throws its files away when it gets manifests of another language, so a joining player runs one of these too
public sealed class AssetServer
{
    static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromMinutes(5) };

    readonly Dictionary<string, byte[]> _manifests = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _fileByHash = new(StringComparer.OrdinalIgnoreCase);
    readonly byte[] _topManifest;
    readonly string? _fallback;

    public static string ManifestDir(string bundleDir) => Path.Combine(bundleDir, "manifest");

    public static bool HasManifests(string bundleDir) =>
        Directory.Exists(ManifestDir(bundleDir)) && Directory.EnumerateFiles(ManifestDir(bundleDir), "*assetmanifest").Any();

    public AssetServer(string bundleDir, string stubDir, string? fallback = null)
    {
        _fallback = fallback;
        // The hashes in the client's own copy may be wrong, but its names and categories survive
        var from = HasManifests(bundleDir) ? ManifestDir(bundleDir) : stubDir;
        if (Directory.Exists(from))
            foreach (var mf in Directory.GetFiles(from))
                _manifests[Path.GetFileName(mf)] = ReadManifest(mf);
        if (Directory.Exists(bundleDir) && _manifests.Count > 0) Index(bundleDir);
        _topManifest = TopManifest(Path.Combine(stubDir, "manifest_assetmanifest"));
    }

    public static bool CanHandle(string path) => path.StartsWith("/dl/", StringComparison.OrdinalIgnoreCase);

    public async Task Handle(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "";
        var name = Path.GetFileName(path);
        var manifest = name == "manifest_assetmanifest" && _topManifest.Length > 0 ? _topManifest : _manifests.GetValueOrDefault(name);
        if (manifest is not null)
        {
            Console.WriteLine($"  -> serving {name} ({manifest.Length} bytes)");
            context.Response.ContentLength = manifest.Length;
            await context.Response.Body.WriteAsync(manifest);
        }
        else if (_fileByHash.TryGetValue(name, out var file) && File.Exists(file))
        {
            Console.WriteLine($"  -> serving {file} ({new FileInfo(file).Length} bytes)");
            await context.Response.SendFileAsync(file);
        }
        else if (_fallback is not null) await Forward(context, path, name);
        else
        {
            Console.WriteLine($"  -> 404 {name}");
            context.Response.StatusCode = 404;
        }
    }

    async Task Forward(HttpContext context, string path, string name)
    {
        try
        {
            using var res = await Http.GetAsync(_fallback + path, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
            Console.WriteLine($"  -> {(int)res.StatusCode} {name} from the host");
            context.Response.StatusCode = (int)res.StatusCode;
            if (!res.IsSuccessStatusCode) return;
            context.Response.ContentLength = res.Content.Headers.ContentLength;
            await res.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !context.Response.HasStarted)
        {
            Console.WriteLine($"  -> 404 {name}, the host did not answer ({e.Message})");
            context.Response.StatusCode = 404;
        }
    }

    void Index(string bundleDir)
    {
        var sidecar = Path.Combine(bundleDir, "openverse-bundles.csv");
        if (!File.Exists(sidecar))
            Console.WriteLine("Bundles: indexing the game's files, this takes a minute or two the first time");
        var index = ManifestIndex.Build(bundleDir, sidecar, Console.WriteLine);

        int rewritten = 0, deferred = 0;
        foreach (var name in _manifests.Keys.ToList())
        {
            _manifests[name] = index.Rewrite(_manifests[name], out var r, out var d);
            rewritten += r;
            deferred += d;
        }

        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in new[] { "a", "b", "s", "v", "m", "f" }.Select(sub => Path.Combine(bundleDir, sub)).Where(Directory.Exists))
            foreach (var f in Directory.EnumerateFiles(dir))
                byName[Path.GetFileName(f)] = f;

        foreach (var line in _manifests.Values.SelectMany(raw => Encoding.UTF8.GetString(raw).Split('\n')))
        {
            var parts = line.Split(',');
            if (parts.Length < 2) continue;
            // Audio manifests prefix the name with a cache subdir (b/, s/, v/), which the cached file name lacks
            var name = parts[0][(parts[0].LastIndexOf('/') + 1)..].Trim();
            if (byName.TryGetValue(name, out var full)) _fileByHash[parts[1]] = full;
        }
        Console.WriteLine($"Bundles: {index.Count} files indexed ({index.Hashed} hashed), {rewritten} manifest rows matched, {deferred} not on this machine");
    }

    // The client adds a BOM on every save and its parser eats only one, so unstripped ones pile up in the first row's name
    static byte[] ReadManifest(string file)
    {
        var b = File.ReadAllBytes(file);
        var i = 0;
        while (i + 3 <= b.Length && b[i] == 0xEF && b[i + 1] == 0xBB && b[i + 2] == 0xBF) i += 3;
        return i == 0 ? b : b[i..];
    }

    // The client never caches manifest_assetmanifest, so it has to be built here. Its sizes are bytes and not MiB
    byte[] TopManifest(string stub)
    {
        if (!File.Exists(stub)) return [];
        var lines = new List<string>();
        foreach (var raw in Encoding.UTF8.GetString(ReadManifest(stub)).Split('\n'))
        {
            var parts = raw.Split(',');
            if (parts.Length >= 6 && _manifests.TryGetValue(parts[0], out var sub))
            {
                var h = Convert.ToHexString(MD5.HashData(sub)).ToLowerInvariant();
                lines.Add($"{parts[0]},{h},{parts[2]},{sub.Length},{h},{sub.Length}");
            }
            else lines.Add(raw);
        }
        return Encoding.UTF8.GetBytes(string.Join('\n', lines));
    }
}
