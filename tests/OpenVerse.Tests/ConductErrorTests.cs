using OpenVerse.Common;

namespace OpenVerse.Tests;

public class ConductErrorTests
{
    const string Sample =
        "ID:100000001 {\\n&&1/10:0:1:102:[bid 12345 vid 100000001]CardID112821010Idx40 IsOperateReceive notHandCard" +
        "&&1/10:0:1:103:[bid 12345 vid 100000001]ConductError" +
        "&&1/10:0:2:202:[bid 12345 vid 100000001]IsOperateReceive actionCard null" +
        "&&1/10:0:2:203:[bid 12345 vid 100000001]ConductError" +
        "&&1/10:0:3:300:[bid 12345 vid 100000001]IsOperateReceive playCard null" +
        "&&1/10:0:3:300:[bid 12345 vid 100000001]ConductError \\n}";

    [Fact]
    public void ReadsEveryRefusalWithItsReason()
    {
        var found = ClientLog.Read(Sample);

        Assert.Equal(3, found.Count);
        Assert.Equal(["IsOperateReceive notHandCard", "IsOperateReceive actionCard null", "IsOperateReceive playCard null"],
                     found.Select(c => c.Reason));
        Assert.All(found, c => Assert.Equal("12345", c.BattleId));
        Assert.All(found, c => Assert.Equal("100000001", c.ViewerId));
    }

    [Fact]
    public void NamesTheCardWhenTheClientDid()
    {
        var first = ClientLog.Read(Sample)[0];

        Assert.Equal(112821010, first.CardId);
        Assert.Equal(40, first.Idx);
        Assert.Contains("112821010", first.ToString());
    }

    [Fact]
    public void CarriesNoCardWhenTheClientNamedNone()
    {
        var second = ClientLog.Read(Sample)[1];

        Assert.Equal(0, second.CardId);
        Assert.DoesNotContain("card", second.ToString());
    }

    [Fact]
    public void ReadsASkillSelectionRefusal()
    {
        var log = "&&1/10:0:4:405:[bid 54321 vid 100000002]IsOperateReceive IsSelectSkillCheck" +
                  "&&1/10:0:4:406:[bid 54321 vid 100000002]ConductError";

        var found = ClientLog.Read(log);

        Assert.Single(found);
        Assert.Equal("IsOperateReceive IsSelectSkillCheck", found[0].Reason);
        Assert.Equal("54321", found[0].BattleId);
    }

    [Fact]
    public void FindsNothingInAnOrdinaryLog()
    {
        var log = "&&1/10:0:5:500:[bid 12345 vid 1001]OnReceived URI:InitNetwork&&SetStatus:RoomReady";

        Assert.Empty(ClientLog.Read(log));
    }

    [Fact]
    public void IgnoresMalformedEntries()
    {
        Assert.Empty(ClientLog.Read(""));
        Assert.Empty(ClientLog.Read("ConductError with no bracket at all"));
    }
}
