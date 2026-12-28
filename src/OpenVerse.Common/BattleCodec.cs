using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MessagePack;

namespace OpenVerse.Common;

public static class BattleCodec
{
    public static string DecodeMsg(byte[] chunk)
    {
        var data = chunk.Length > 0 && chunk[0] == 0x04 ? chunk[1..] : chunk;
        var encrypted = MessagePackSerializer.Deserialize<string>(data);
        return WireCrypto.DecryptNode(encrypted);
    }

    // "hand" emits have no AES and hold a JSON array [uri, viewerId, udid, pubSeq, ...]
    public static JsonArray DecodeHand(byte[] chunk)
    {
        var data = chunk.Length > 0 && chunk[0] == 0x04 ? chunk[1..] : chunk;
        return JsonNode.Parse(MessagePackSerializer.Deserialize<string>(data))!.AsArray();
    }

    // Echoing it back is what unblocks the client's emit queue
    public static int DecodeHandPubSeq(byte[] chunk) => int.Parse(DecodeHand(chunk)[3]!.ToString());

    public static byte[] EncodeMsg(string json)
    {
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        var encrypted = WireCrypto.EncryptNode(json, key);
        var packed = MessagePackSerializer.Serialize(encrypted);
        var result = new byte[packed.Length + 1];
        result[0] = 0x04;
        packed.CopyTo(result, 1);
        return result;
    }
}
