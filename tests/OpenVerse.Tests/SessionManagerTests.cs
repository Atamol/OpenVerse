using System.Reflection;
using OpenVerse.Battle;

namespace OpenVerse.Tests;

public class SessionManagerTests
{
    readonly SessionManager _all = new();

    Session Join(string device, int since, int heard)
    {
        var now = DateTimeOffset.UtcNow;
        var s = new Session(null!, "room", "1") { Device = device, LastHeard = now.AddSeconds(-heard) };
        typeof(Session).GetField("<Since>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(s, now.AddSeconds(-since));
        _all.Add(s);
        return s;
    }

    [Fact]
    public void NobodyComesBackToALineThatWasGivenUp()
    {
        var host = Join("host", since: 90, heard: 1);
        var old = Join("guest", since: 60, heard: 40);
        var now = Join("guest", since: 30, heard: 6);

        Assert.True(_all.Abandoned(old));
        Assert.Same(now, _all.Returning("room", "guest"));
        Assert.Same(now, _all.Peer(host));
        Assert.Same(host, _all.Peer(now));
    }

    [Fact]
    public void TwoCopiesOnOnePcAreTwoPlayers()
    {
        var host = Join("pc", since: 90, heard: 3);
        var guest = Join("pc", since: 60, heard: 1);
        Assert.False(_all.Abandoned(host));
        Assert.Same(guest, _all.Peer(host));
        Assert.Same(host, _all.Peer(guest));
        host.Detach(null!);
        Assert.Same(host, _all.Returning("room", "pc"));
    }

    [Fact]
    public void TheOpponentOfABattleStaysThatWhileAway()
    {
        var host = Join("host", since: 90, heard: 1);
        var guest = Join("guest", since: 60, heard: 5);
        var other = Join("other", since: 10, heard: 1);
        host.MatchedSent = guest.MatchedSent = true;
        guest.Detach(null!);
        Assert.Same(guest, _all.Peer(host));
        host.MatchedSent = false;
        Assert.Same(other, _all.Peer(host));
    }

    // A battle ends on the old connection, and the client leaves the room from the next one
    [Fact]
    public void APlayerHasLeftWhenTheLastLineSaidSo()
    {
        var before = Join("guest", since: 60, heard: 30);
        before.MatchedSent = true;
        _all.Remove(before);
        Assert.False(_all.HasLeft("room", "guest"));
        var now = Join("guest", since: 20, heard: 1);
        now.Left = true;
        Assert.True(_all.HasLeft("room", "guest"));
        _all.Remove(now);
        Assert.True(_all.HasLeft("room", "guest"));
        Assert.False(_all.HasLeft("room", "host"));
    }

    [Fact]
    public void WhoHasNotEnteredYetComesLast()
    {
        var host = Join("host", since: 90, heard: 1);
        var guest = Join("guest", since: 60, heard: 1);
        guest.Entered = true;
        var back = Join("former", since: 1, heard: 1);
        Assert.Same(guest, _all.Peer(host));
        guest.Left = true;
        Assert.Same(back, _all.Peer(host));
        back.Left = true;
        Assert.Null(_all.Peer(host));
    }

    [Fact]
    public void ASeatStaysTakenUntilItsPlayerLeaves()
    {
        var guest = Join("guest", since: 60, heard: 1);
        Assert.True(_all.HasSeat("room", "guest"));
        Assert.False(_all.HasSeat("room", "host"));
        guest.Detach(null!);
        Assert.True(_all.HasSeat("room", "guest"));

        guest.MatchedSent = true;
        _all.Remove(guest);
        Assert.True(_all.HasSeat("room", "guest"));
        guest.Left = true;
        Assert.False(_all.HasSeat("room", "guest"));
    }
}
