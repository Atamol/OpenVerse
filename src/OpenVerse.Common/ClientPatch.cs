using System.Buffers.Binary;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenVerse.Common;

// Changes a copy of Assembly-CSharp.dll without moving a byte, since the client's Mono crashes on a file Cecil has rewritten
public static class ClientPatch
{
    const string Api = "utoongaize.shadowverse.jp/shadowverse/";
    const string Cdn = "shadowverse.akamaized.net/";
    const string Portal = "shadowverse-portal.com/api/v1/game_api/";

    // long strings the PC client never shows. The new addresses go here, since the portal's own string also makes QR codes
    static readonly string[] Spare =
    [
        "[Steamworks.NET] DllCheck Test returned false",
        "[Steamworks.NET] Packsize Test returned false",
        "https://appleid.apple.com/auth/authorize?client_id=",
    ];

    const byte Ldarg1 = 0x03, Ldloc0 = 0x06, StargS = 0x10, LdcI40 = 0x16, LdcI41 = 0x17, LdcI4S = 0x1F, Call = 0x28, Ret = 0x2A,
               BrS = 0x2B, BrtrueS = 0x2D, BgtS = 0x30, BleS = 0x31, Or = 0x60, Callvirt = 0x6F, Ldstr = 0x72, Newobj = 0x73,
               Ldfld = 0x7B, Stfld = 0x7D;

    public static byte[] Apply(byte[] dll, string api, string cdn)
    {
        var b = (byte[])dll.Clone();
        using var pe = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray((byte[])dll.Clone()));
        var md = pe.GetMetadataReader();
        var heap = pe.PEHeaders.MetadataStartOffset + md.GetHeapMetadataOffset(HeapIndex.UserString);

        var strings = new Dictionary<string, int>();
        for (var h = md.GetNextHandle(MetadataTokens.UserStringHandle(0)); !h.IsNil; h = md.GetNextHandle(h))
            strings.TryAdd(md.GetUserString(h), MetadataTokens.GetHeapOffset(h));

        int Token(string s) => strings.TryGetValue(s, out var at) ? 0x70000000 | at : throw Unknown($"no \"{s}\"");

        var setUp = Body(pe, md, FindMethod(md, "SetUp", "InitFrameWorkSettings"));
        var bodies = md.MethodDefinitions.Select(m => Body(pe, md, m)).Where(x => x.Length > 0).ToList();

        void Point(IEnumerable<(int Start, int Length)> within, int from, int to)
        {
            var hits = within.SelectMany(x => Find(dll, x, Ldstr, from)).ToList();
            if (hits.Count == 0) throw Unknown($"nothing loads {from:x8}");
            foreach (var at in hits) BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(at + 1), to);
        }

        var slots = Spare.Select(s => strings.FirstOrDefault(x => x.Key.StartsWith(s, StringComparison.Ordinal))).ToArray();
        if (slots.Any(s => s.Key is null)) throw Unknown("no room for the new addresses");
        int Write(int slot, string value)
        {
            WriteString(b, heap + slots[slot].Value, slots[slot].Key.Length, value);
            return 0x70000000 | slots[slot].Value;
        }

        // The overseas build sets the API address and the scheme a second time once it knows the language
        Point(bodies, Token(Api), Write(0, api + "/shadowverse/"));
        Point(bodies, Token(Cdn), Write(1, cdn + "/"));
        Point([setUp], Token(Portal), Write(2, api + "/api/v1/game_api/"));
        // The in-game encryption setting asks for wss, which this server does not speak
        Point(bodies, Token("wss://"), Token("ws://"));

        foreach (var name in new[] { "SetScemeMode", "SetScemeModeCDN" })
        {
            var setter = MetadataTokens.GetToken(FindMethod(md, "CustomPreference", name));
            var calls = bodies.SelectMany(x => Find(dll, x, Call, setter)).ToList();
            if (calls.Count == 0 || calls.Any(at => dll[at - 1] is not (LdcI41 or LdcI40))) throw Unknown($"{name} is not called with a constant");
            foreach (var at in calls) b[at - 1] = LdcI40;
        }
        HideSpecialCards(dll, b, md, bodies);
        FilterByAnyClass(dll, b, md, bodies, Body(pe, md, FindMethod(md, "FilterController", "InitializeFilterForDeckEdit")));
        return b;
    }

    // A card list shows whatever is owned, and special cards only count as owned so that a copied deck keeps them
    static void HideSpecialCards(byte[] dll, byte[] b, MetadataReader md, List<(int Start, int Length)> bodies)
    {
        var ether = Op(Callvirt, Method(md, "CardParameter", "get_UseRedEther"));
        var special = Op(Callvirt, Method(md, "CardParameter", "get_IsTokenCard"));
        var copies = Method(md, "IFormatBehavior", "GetPossessionCardNum");
        var craftable = Field(md, "FilterParameter", "Craftable");
        var at = bodies.SingleOrDefault(x => Find(dll, x, Ldfld, craftable).Any() && Find(dll, x, Callvirt, copies).Any());
        if (at.Length != 49 || Find(dll, at, Callvirt, copies).First() != at.Start + 13) throw Unknown("card lists are filtered differently");

        // craftable || (!special && copies > 0)
        Swap(b, at,
        [
            Ldarg1, .. ether, LdcI40, BgtS, 30,
            Ldarg1, .. special, BrtrueS, 24,
            .. dll.AsSpan(at.Start, 18), LdcI40, 0xFE, 0x02, Ret,
            LdcI41, Ret,
            LdcI40, Ret,
        ]);
    }

    // With Unlimited unlock on (the list of raised copy limits is long then), the deck editor starts with every class and
    // gets the class buttons of the card list screen
    static void FilterByAnyClass(byte[] dll, byte[] b, MetadataReader md, List<(int Start, int Length)> bodies, (int Start, int Length) edit)
    {
        var limits = Method(md, "LoadDetail", "get_UnlimitedRestrictedCardList");
        var count = bodies.SelectMany(x => Find(dll, x, Callvirt, limits)).SingleOrDefault(at => dll[at + 5] == Callvirt);
        var stores = Find(dll, edit, Stfld, Field(md, "FilterParameter", "Class")).Select(at => at - edit.Start);
        if (count == 0 || dll[count - 10] != Call || dll[count - 5] != Ldfld || edit.Length != 222 || !stores.SequenceEqual([0x24, 0x4B]))
            throw Unknown("the deck editor is set up differently");
        var allClasses = Op(Newobj, md.TypeDefinitions.Select(md.GetTypeDefinition).Single(t => md.StringComparer.Equals(t.Name, "ClassSet"))
            .GetMethods().Where(m => md.GetMethodDefinition(m) is var d && md.StringComparer.Equals(d.Name, ".ctor") && d.GetParameters().Count == 1)
            .Select(m => MetadataTokens.GetToken(m)).Single());
        Span<byte> Old(int from, int to) => dll.AsSpan(edit.Start + from, to - from);

        // Both branches of the old if store the same mask, which leaves the room
        Swap(b, (edit.Start + 6, 74),
        [
            .. dll.AsSpan(count - 10, 20), LdcI4S, 100, BleS, 10,
            LdcI40, .. allClasses, StargS, 2, BrS, 31,
            Ldloc0, .. Old(0x18, 0x23), .. Old(0x3F, 0x4A), Or, LdcI41, Or, .. Old(0x4B, 0x50),
        ]);
    }

    static byte[] Op(byte op, int token) => [op, .. BitConverter.GetBytes(token)];

    // The rest becomes no-ops, in front so that the code still ends the way it did
    static void Swap(byte[] b, (int Start, int Length) old, byte[] now)
    {
        b.AsSpan(old.Start, old.Length).Clear();
        now.CopyTo(b, old.Start + old.Length - now.Length);
    }

    static InvalidDataException Unknown(string why) => new($"this client build is not one I know ({why})");

    static MethodDefinitionHandle FindMethod(MetadataReader md, string type, string name)
    {
        foreach (var t in md.TypeDefinitions.Select(md.GetTypeDefinition).Where(t => md.StringComparer.Equals(t.Name, type)))
            foreach (var m in t.GetMethods())
                if (md.StringComparer.Equals(md.GetMethodDefinition(m).Name, name)) return m;
        throw Unknown($"no {type}.{name}");
    }

    static int Method(MetadataReader md, string type, string name) => MetadataTokens.GetToken(FindMethod(md, type, name));

    static int Field(MetadataReader md, string type, string name)
    {
        foreach (var t in md.TypeDefinitions.Select(md.GetTypeDefinition).Where(t => md.StringComparer.Equals(t.Name, type)))
            foreach (var f in t.GetFields())
                if (md.StringComparer.Equals(md.GetFieldDefinition(f).Name, name)) return MetadataTokens.GetToken(f);
        throw Unknown($"no {type}.{name}");
    }

    static (int Start, int Length) Body(PEReader pe, MetadataReader md, MethodDefinitionHandle m)
    {
        var rva = md.GetMethodDefinition(m).RelativeVirtualAddress;
        if (rva == 0) return default;
        var s = pe.PEHeaders.SectionHeaders[pe.PEHeaders.GetContainingSectionIndex(rva)];
        var il = pe.GetMethodBody(rva).GetILReader();
        var header = pe.GetEntireImage().GetReader(rva - s.VirtualAddress + s.PointerToRawData, 1).ReadByte();
        return (rva - s.VirtualAddress + s.PointerToRawData + ((header & 3) == 2 ? 1 : 12), il.Length);
    }

    static IEnumerable<int> Find(byte[] dll, (int Start, int Length) body, byte op, int token)
    {
        for (var i = body.Start; i <= body.Start + body.Length - 5; i++)
            if (dll[i] == op && BinaryPrimitives.ReadInt32LittleEndian(dll.AsSpan(i + 1)) == token) yield return i;
    }

    static void WriteString(byte[] b, int at, int room, string value)
    {
        if (value.Length > room) throw new ArgumentException($"the address is too long by {value.Length - room} characters");
        var size = value.Length * 2 + 1;
        // The slot has a two byte length and keeps it. Mono only looks at the top bits, so a short string is fine there
        if ((b[at] & 0xC0) != 0x80) throw Unknown("a spare string is not where it should be");
        b[at] = (byte)(0x80 | size >> 8);
        b[at + 1] = (byte)size;
        Encoding.Unicode.GetBytes(value, b.AsSpan(at + 2));
        b[at + 2 + size - 1] = (byte)(value.Contains('-') ? 1 : 0);
    }
}
