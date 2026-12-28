using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using AssetsTools.NET.Texture;

namespace OpenVerse.Decker.Data;

// BGRA, with the bottom row first like Unity keeps it
public readonly record struct ClientTexture(byte[] Pixels, int Width, int Height);

public sealed class ClientBundle : IDisposable
{
    private readonly AssetsManager _manager = new();
    private readonly BundleFileInstance _bundle;
    private readonly AssetsFileInstance _assets;

    public ClientBundle(string path)
    {
        try
        {
            _bundle = _manager.LoadBundleFile(path, true);
            _assets = _manager.LoadAssetsFileFromBundle(_bundle, 0, false);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public IEnumerable<AssetTypeValueField> Assets(AssetClassID type) =>
        _assets.file.GetAssetsOfType(type).Select(info => _manager.GetBaseField(_assets, info));

    public ClientTexture? Texture(string name)
    {
        foreach (var field in Assets(AssetClassID.Texture2D))
        {
            var texture = TextureFile.ReadTextureFile(field);
            if (texture.m_Name == name)
            {
                // The pixels can be in a .resS entry of this bundle instead of the asset itself
                return Decode(texture, (path, at, size) =>
                    BundleHelper.LoadAssetDataFromBundle(_bundle.file, Path.GetFileName(path)).AsSpan((int)at, size).ToArray());
            }
        }
        return null;
    }

    // The assets files of the game leave out the layout of their types, so it comes from a texture in this bundle
    public ClientTexture? TextureOf(string assetsPath, string name)
    {
        var layout = _manager.GetTemplateBaseField(_assets, _assets.file.GetAssetsOfType(AssetClassID.Texture2D)[0]);
        var file = _manager.LoadAssetsFile(assetsPath, false).file;
        foreach (var info in file.GetAssetsOfType(AssetClassID.Texture2D))
        {
            var texture = TextureFile.ReadTextureFile(layout.MakeValue(file.Reader, info.GetAbsoluteByteOffset(file)));
            if (texture.m_Name == name)
            {
                return Decode(texture, (path, at, size) =>
                {
                    using var pixels = File.OpenRead(Path.Combine(Path.GetDirectoryName(assetsPath)!, path));
                    pixels.Position = at;
                    var bytes = new byte[size];
                    pixels.ReadExactly(bytes);
                    return bytes;
                });
            }
        }
        return null;
    }

    private static ClientTexture? Decode(TextureFile texture, Func<string, long, int, byte[]> read)
    {
        var raw = texture.pictureData;
        if (raw is not { Length: > 0 })
        {
            var stream = texture.m_StreamData;
            if (string.IsNullOrEmpty(stream.path))
            {
                return null;
            }
            raw = read(stream.path, (long)stream.offset, (int)stream.size);
        }

        var pixels = TextureFile.DecodeManagedData(
            raw, (TextureFormat)texture.m_TextureFormat, texture.m_Width, texture.m_Height, true, null);
        return pixels is null ? null : new(pixels, texture.m_Width, texture.m_Height);
    }

    public void Dispose() => _manager.UnloadAll();
}
