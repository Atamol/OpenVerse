using OpenVerse.Common;

namespace OpenVerse.Tests;

public class GameDataTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("openverse-tests-gamedata").FullName;
    string Client => Path.Combine(_dir, "client");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    static string Master(int clan, int resurgent = 0) =>
        string.Join('\n', Enumerable.Range(1, 150).Select(id => $"{id},,,,,,,{clan},{resurgent}"));

    void Cache(string name, string csv)
    {
        var dir = Directory.CreateDirectory(Path.Combine(Client, "cardmaster")).FullName;
        File.WriteAllText(Path.Combine(dir, name), "a line that is not the card master\n" + WireCrypto.EncryptNode(csv, new string('k', 32)));
    }

    string? Take() => GameData.CardMaster(Client, Path.Combine(_dir, "data"), _ => { });

    [Fact]
    public void AMasterWithoutClassesIsPassedOver()
    {
        Cache("card_master_1", Master(clan: 0));
        Cache("card_master_2", Master(clan: 3));
        Assert.Equal(Master(clan: 3), Take());
    }

    [Fact]
    public void TheMasterForBattlesIsTakenOverTheOneForTheEditor()
    {
        Cache("card_master_1", Master(clan: 3));
        Cache("card_master_2", Master(clan: 3, resurgent: 1));
        Assert.Equal(Master(clan: 3, resurgent: 1), Take());
    }

    [Fact]
    public void WhatWasTakenBeforeStaysWhenTheGameLosesIt()
    {
        Cache("card_master_1", Master(clan: 3));
        Take();
        Directory.Delete(Client, recursive: true);
        Assert.Equal(Master(clan: 3), Take());
    }

    [Fact]
    public void AGameWithoutOneGivesNothing() => Assert.Null(Take());
}
