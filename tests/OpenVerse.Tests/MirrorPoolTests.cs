using OpenVerse.Engine;

namespace OpenVerse.Tests;

// A pair holds one battle at a time, and two rooms on one board answer each other's questions with no sign of it
[Collection("Engine")]
public class MirrorPoolTests
{
    static string? Csv() => Fixtures.CardMasterCsv();

    [Fact]
    public void TwoRoomsGetTwoDifferentPairs()
    {
        if (Csv() is not { } csv) return;
        using var pool = new MirrorPool(csv, cap: 2);

        var one = pool.Rent("room-1");
        var two = pool.Rent("room-2");

        Assert.NotNull(one);
        Assert.NotNull(two);
        Assert.NotSame(one, two);
        Assert.NotSame(one!.A, two!.A);
    }

    [Fact]
    public void TheSameRoomKeepsItsPair()
    {
        if (Csv() is not { } csv) return;
        using var pool = new MirrorPool(csv, cap: 2);

        Assert.Same(pool.Rent("room-1"), pool.Rent("room-1"));
        Assert.Equal(1, pool.Built);
    }

    // Past the limit a battle relays with no engine, since sharing a board is worse than having none
    [Fact]
    public void OverTheCapNoPairIsHandedOut()
    {
        if (Csv() is not { } csv) return;
        using var pool = new MirrorPool(csv, cap: 1);

        Assert.NotNull(pool.Rent("room-1"));
        Assert.Null(pool.Rent("room-2"));
    }

    // The relay calls For and never Rent. How many boards it hands out is up to the machine the tests run on
    [Fact]
    public void TheBridgeNeverHandsTwoRoomsTheSameBoard()
    {
        if (Csv() is not { } csv) return;
        Assert.True(ShadowBridge.Init(csv), ShadowBridge.Failure);

        var rooms = Enumerable.Range(1, 3).Select(i => $"share-{i}").ToArray();
        try
        {
            var handed = rooms.Select(ShadowBridge.For).ToArray();

            Assert.NotNull(handed[0]);
            var live = handed.Where(p => p is not null).ToArray();
            Assert.Equal(live.Length, live.Distinct().Count());
        }
        finally
        {
            foreach (var r in rooms) ShadowBridge.Release(r);
        }
    }

    [Fact]
    public void AReleasedPairIsReusedRatherThanRebuilt()
    {
        if (Csv() is not { } csv) return;
        using var pool = new MirrorPool(csv, cap: 1);

        var first = pool.Rent("room-1");
        Assert.NotNull(first);
        pool.Release("room-1");

        Assert.Same(first, pool.Rent("room-2"));
        Assert.Equal(1, pool.Built);
    }

    [Fact]
    public void ReleasingLetsTheRoomCountFall()
    {
        if (Csv() is not { } csv) return;
        using var pool = new MirrorPool(csv, cap: 2);

        pool.Rent("room-1");
        Assert.Equal(1, pool.Rented);
        pool.Release("room-1");
        Assert.Equal(0, pool.Rented);
    }

    static void Hang(ShadowMirror board, ManualResetEventSlim until) =>
        typeof(ShadowMirror).GetMethod("Post", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(board, [(Action)until.Wait]);

    // Every message of the match waits for the answers, and the players' own clocks run on
    [Fact]
    public void AfterTwoUnansweredQuestionsNobodyWaitsForTheBoard()
    {
        if (Csv() is not { } csv) return;
        using var pool = new MirrorPool(csv, cap: 1);
        var pair = pool.Rent("room-1")!;
        int[] deck = [.. Enumerable.Repeat(MirrorPair.Dummy, 40)];
        pair.Begin(7, aFirst: true, deck, deck, [1, 2, 3], [1, 2, 3], _ => { });
        Assert.True(pair.WaitIdle());
        Assert.True(pair.A.TryBoard(out _));

        using var until = new ManualResetEventSlim();
        Hang(pair.A, until);
        for (var i = 0; i < 2; i++)
        {
            Assert.False(pair.Stuck);
            Assert.False(pair.A.TryBoard(out _, timeoutMs: 50));
        }
        Assert.True(pair.Stuck);
        var asked = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(pair.A.TryBoard(out _, timeoutMs: 20_000));
        pair.A.CatchUp(20_000);
        Assert.True(asked.ElapsedMilliseconds < 5000);

        until.Set();
        Assert.True(pair.WaitIdle());
        Assert.False(pair.Stuck);
        Assert.True(pair.A.TryBoard(out _));
    }

    [Fact]
    public void APairThatHangsGoesToNobodyUntilItIsThrough()
    {
        if (Csv() is not { } csv) return;
        using var pool = new MirrorPool(csv, cap: 1);
        var pair = pool.Rent("room-1")!;
        using var until = new ManualResetEventSlim();
        Hang(pair.A, until);
        for (var i = 0; i < 2; i++) pair.A.CatchUp(50);
        pool.Release("room-1");
        Assert.Null(pool.Rent("room-2"));

        until.Set();
        Assert.True(SpinWait.SpinUntil(() => pool.Rent("room-2") is not null, 20_000));
        Assert.Same(pair, pool.Rent("room-2"));
    }

    const long MB = 1L << 20;

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1024, 0)]              // all of it is the spare
    [InlineData(1024 + 249, 0)]
    [InlineData(1024 + 250, 1)]
    [InlineData(1024 + 250 * 40, 40)]
    public void TheMemoryLeftDecidesHowManyRooms(long freeMB, int rooms)
    {
        using var pool = new MirrorPool("", available: () => freeMB * MB, held: () => 0);
        Assert.Equal(rooms, pool.MaxRooms);
    }

    [Fact]
    public void OnlyTheCapLimitsAMachineThatDoesNotSay()
    {
        using var open = new MirrorPool("", available: () => null);
        using var capped = new MirrorPool("", cap: 3, available: () => null);
        using var tight = new MirrorPool("", cap: 3, available: () => (1024 + 250) * MB, held: () => 0);
        Assert.Null(open.MaxRooms);
        Assert.Equal(3, capped.MaxRooms);
        Assert.Equal(1, tight.MaxRooms);
    }

    [Fact]
    public void WhatAPairStillGrowsIntoIsNotFree()
    {
        if (Csv() is not { } csv) return;
        long held = 0, free = (1024 + 250 + 120) * MB;
        using var pool = new MirrorPool(csv, available: () => free, held: () => held);
        Assert.Equal(1, pool.MaxRooms);
        Assert.NotNull(pool.Rent("room-1"));

        held = 130 * MB;
        free = (1024 + 260) * MB;
        Assert.Equal(1, pool.MaxRooms);
        held = 250 * MB;
        Assert.Equal(2, pool.MaxRooms);
        free = 0;
        Assert.Equal(1, pool.MaxRooms);
    }

    // The room was let in while there was space, and the spare is for what came up since
    [Fact]
    public void AnOpenRoomMayTakeTheSpare()
    {
        if (Csv() is not { } csv) return;
        var free = 300 * MB;
        using var pool = new MirrorPool(csv, available: () => free, held: () => 0);
        Assert.Equal(0, pool.MaxRooms);
        Assert.NotNull(pool.Rent("room-1"));
        Assert.Null(pool.Rent("room-2"));
    }

    [Fact]
    public void ThePairTheBridgeBootedIsTheFirstRooms()
    {
        if (Csv() is not { } csv) return;
        var warm = MirrorPair.Boot(csv, "warm");
        Assert.True(warm.Ready, warm.Failure);
        var free = 0L;
        using var pool = new MirrorPool(csv, warm: warm, available: () => free, held: () => 500 * MB);
        Assert.Equal(1, pool.MaxRooms);
        Assert.Same(warm, pool.Rent("room-1"));
        Assert.Null(pool.Rent("room-2"));
        // The boot already used 130 MB, and the other 120 are still to come
        free = (1024 + 250 + 119) * MB;
        Assert.Equal(1, pool.MaxRooms);
        free = (1024 + 250 + 120) * MB;
        Assert.Equal(2, pool.MaxRooms);
    }

    [Fact]
    public void LinuxSaysWhatIsAvailableInKilobytes()
    {
        Assert.Equal(7340032L * 1024, HostMemory.ParseMemInfo(["MemTotal:       16000000 kB", "MemFree:          200000 kB", "MemAvailable:    7340032 kB"]));
        Assert.Null(HostMemory.ParseMemInfo(["MemTotal:       16000000 kB"]));
        if (OperatingSystem.IsWindows()) Assert.True(HostMemory.Available() > 0);
    }

    [Fact]
    public void ReleasingARoomThatNeverRentedIsHarmless()
    {
        if (Csv() is not { } csv) return;
        using var pool = new MirrorPool(csv, cap: 1);
        pool.Release("never-rented");
        Assert.Equal(0, pool.Rented);
    }
}
