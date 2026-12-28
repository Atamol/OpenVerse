using OpenVerse.Common;

namespace OpenVerse.Tests;

public class LogMaskTests
{
    [Fact]
    public void NoLogKeepsASteamIdOrATicket()
    {
        var seen = LogMask.Request("""{"viewer_id":"100000001","steam_id":76561190000000001,"steam_session_ticket":"14000000abcdef","deck_no":3}""");
        Assert.Equal("""{"viewer_id":"100000001","steam_id":"-","steam_session_ticket":"-","deck_no":3}""", seen);
        Assert.Equal("""{"steam_id" : "-"}""", LogMask.Request("""{"steam_id" : "76561190000000001"}"""));
    }
}
