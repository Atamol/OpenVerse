using OpenVerse.Battle;

namespace OpenVerse.Tests;

// RESULT_CODE names the recipient's own outcome, so a *Win code means the one who gets it won
public class WinCountTests
{
    [Theory]
    [InlineData(101)]  // LifeWin
    [InlineData(103)]  // DeckoutWin
    [InlineData(105)]  // RetireWin
    [InlineData(201)]  // DisconnectWin
    public void WinCodesMeanTheRecipientWon(int code) => Assert.True(BattleHub.WonBy(code));

    [Theory]
    [InlineData(102)]  // LifeLose
    [InlineData(104)]  // DeckoutLose
    [InlineData(106)]  // RetireLose
    [InlineData(202)]  // DisconnectLose
    public void LoseCodesMeanTheRecipientLost(int code) => Assert.False(BattleHub.WonBy(code));

    [Theory]
    [InlineData(101, 102)]  // natural lethal, the reporter won
    [InlineData(102, 101)]  // natural lethal, the reporter lost
    [InlineData(105, 106)]  // retire, reported by the winner
    public void RelayCodePairsAgreeOnOneWinner(int reporterCode, int peerCode)
    {
        Assert.NotEqual(BattleHub.WonBy(reporterCode), BattleHub.WonBy(peerCode));
    }

    [Theory]
    [InlineData(1)]    // NoContest
    [InlineData(2)]    // Invalid
    [InlineData(0)]
    [InlineData(999)]  // Error
    public void UndecidedCodesDoNotScore(int code) => Assert.Null(BattleHub.WonBy(code));
}
