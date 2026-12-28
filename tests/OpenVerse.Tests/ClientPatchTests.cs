using System.Collections;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using OpenVerse.Common;
using OpenVerse.Engine;

namespace OpenVerse.Tests;

[Collection("Engine")]
public class ClientPatchTests
{
    static readonly string Client = Path.Combine(AppContext.BaseDirectory, "Assembly-CSharp.dll");

    static List<string> Loaded(byte[] dll, string type, string method)
    {
        using var pe = new PEReader(new MemoryStream(dll));
        var md = pe.GetMetadataReader();
        var t = md.TypeDefinitions.Select(md.GetTypeDefinition).Single(t => md.GetString(t.Name) == type && md.GetString(t.Namespace) is "Wizard" or "Cute");
        var il = t.GetMethods().Select(md.GetMethodDefinition).Where(m => md.GetString(m.Name) == method)
            .SelectMany(m => pe.GetMethodBody(m.RelativeVirtualAddress).GetILBytes()!).ToArray();
        var found = new List<string>();
        for (var i = 0; i < il.Length - 4; i++)
            if (il[i] == 0x72 && il[i + 4] == 0x70) found.Add(md.GetUserString(MetadataTokens.UserStringHandle(BitConverter.ToInt32(il, i + 1) & 0xFFFFFF)));
        return found;
    }

    [Fact]
    public void OnlyTheAddressesMoveAndQrCodesKeepTheOfficialOne()
    {
        if (!File.Exists(Client)) return;
        var dll = File.ReadAllBytes(Client);
        var patched = ClientPatch.Apply(dll, "my-host.example:3001", "127.0.0.1:3002");

        Assert.Equal(dll.Length, patched.Length);
        var set = Loaded(patched, "SetUp", "InitFrameWorkSettings");
        Assert.Contains("my-host.example:3001/shadowverse/", set);
        Assert.Contains("127.0.0.1:3002/", set);
        Assert.Contains("my-host.example:3001/api/v1/game_api/", set);
        Assert.DoesNotContain(set, s => s.Contains("shadowverse.jp") || s.Contains("akamaized") || s.Contains("shadowverse-portal"));

        foreach (var method in new[] { "GenerateQRCodeText", "SetDeckFromQRCodeText" })
        {
            var qr = Loaded(patched, "QRCodeUtility", method);
            Assert.Contains("https://", qr);
            Assert.Contains("shadowverse-portal.com/api/v1/game_api/", qr);
            Assert.Equal(Loaded(dll, "QRCodeUtility", method), qr);
        }
        Assert.Equal(["ws://", "ws://"], Loaded(patched, "CustomPreference", "SetOptionalNodeSceme"));
    }

    static Assembly Patched([CallerMemberName] string name = "")
    {
        var dll = ClientPatch.Apply(File.ReadAllBytes(Client), "a:1", "a:1");
        return new EngineContext(name, n => n == "Assembly-CSharp" ? dll : null).LoadFromAssemblyName(new("Assembly-CSharp"));
    }

    static object Blank(Assembly client, string type, params (string Name, object Value)[] members)
    {
        var made = RuntimeHelpers.GetUninitializedObject(client.GetType(type, throwOnError: true)!);
        foreach (var (name, value) in members)
            if (made.GetType().GetProperty(name) is { } p) p.SetValue(made, value);
            else made.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(made, value);
        return made;
    }

    [Theory]
    [InlineData("10000", 200, 0, true)]
    [InlineData("10000", 0, 3, true)]
    [InlineData("10000", 0, 0, false)]
    [InlineData("90000", 0, 0, false)]
    [InlineData("90000", 0, 3, false)]
    public void ACardListLeavesOutSpecialCardsEvenIfTheyAreOwned(string set, int vials, int copies, bool shown)
    {
        if (!File.Exists(Client)) return;
        var client = Patched();
        const int id = 1;
        // Tournaments bring their own collection. The other formats read it from many other parts of the client
        var collection = Blank(client, "Wizard.ConventionDeckList", ("CardPool", new Dictionary<int, int> { [id] = copies }));
        var filter = Blank(client, "UIBase_CardManager+<>c__DisplayClass72_0",
            ("formatBehaviour", Blank(client, "Wizard.ConventionCrossoverFormatBehavior", ("_conventionDeckList", collection))));
        var card = Blank(client, "Wizard.CardParameter", ("CardId", id), ("CardSetId", set), ("UseRedEther", vials));
        var param = Blank(client, "UIBase_CardManager+FilterParameter", ("Craftable", 1));

        var test = filter.GetType().GetMethod("<SelectCardIDInConditionMask>b__2", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.Equal(shown, test.Invoke(filter, [card, param]));
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(50, 3)]
    [InlineData(5000, 0)]
    public void TheDeckEditorOffersEveryClassWithUnlimitedUnlockOn(int raisedLimits, int offered)
    {
        if (!File.Exists(Client)) return;
        var client = Patched();
        var limit = client.GetType("Wizard.UnlimitedRestrictedCard")!;
        var limits = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(limit))!;
        for (var i = 0; i < raisedLimits; i++) limits.Add(Activator.CreateInstance(limit, i, 40));
        client.GetType("Wizard.Data")!.GetProperty("Load")!.SetValue(null,
            Blank(client, "Load", ("data", Blank(client, "LoadDetail", ("UnlimitedRestrictedCardList", limits)))));

        var controller = Blank(client, "FilterController");
        var start = controller.GetType().GetMethod("InitializeFilterForDeckEdit")!;
        var types = start.GetParameters().Select(p => p.ParameterType).ToArray();
        var clan = client.GetType("CardBasePrm+ClanType")!;
        var deck = types[1].GetConstructor([clan])!.Invoke([Enum.ToObject(clan, 3)]);
        // The method ends by setting up the buttons, which do not exist here
        Assert.Throws<TargetInvocationException>(() =>
            start.Invoke(controller, [new List<int>(), deck, Enum.ToObject(types[2], 0), null, Enum.ToObject(types[4], 0)]));

        var set = controller.GetType().GetProperty("ClassSet")!.GetValue(controller)!;
        Assert.Equal(offered, (int)types[1].GetField("MainClass")!.GetValue(set)!);
    }

    [Fact]
    public void APatchedFileIsNotASourceForTheNextAddress()
    {
        if (!File.Exists(Client)) return;
        var once = ClientPatch.Apply(File.ReadAllBytes(Client), "a:1", "b:2");
        Assert.Throws<InvalidDataException>(() => ClientPatch.Apply(once, "c:3", "d:4"));
    }

    [Fact]
    public void AnAddressThatDoesNotFitIsRefused()
    {
        if (!File.Exists(Client)) return;
        Assert.Throws<ArgumentException>(() => ClientPatch.Apply(File.ReadAllBytes(Client), new string('x', 200), "b"));
    }

    [Fact]
    public void AnyOtherFileIsRefused() =>
        Assert.Throws<InvalidDataException>(() => ClientPatch.Apply(File.ReadAllBytes(typeof(ClientPatch).Assembly.Location), "a", "b"));
}
