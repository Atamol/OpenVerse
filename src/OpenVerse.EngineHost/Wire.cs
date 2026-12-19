using System;
using System.Collections.Generic;
using System.Reflection;
using Wizard.RoomMatch;

// Keys are the NetworkParameter enum names verbatim, since ConvertReceiveDataToMakeData filters on Enum.IsDefined
public static class Wire
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    public const int SelfVid = 1000;    // whoever is BattlePlayer on this node
    public const int OppoVid = 2000;

    public static WatchDataHandler Handler;

    // With isWatch:true a target's side comes from vid through WatchDataHandler.isOwner and not from isSelf, and
    // without a handler the message is dropped. isOwner reads no instance state, so a blank one will do
    public static void Init()
    {
        var gm = GameMgr.GetIns();
        var infoT = typeof(NetworkUserInfoData);
        var info = gm.GetNetworkUserInfoData();
        if (info == null)
        {
            info = (NetworkUserInfoData)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(infoT);
            var slot = typeof(GameMgr).GetField("_networkUserInfoData", Any);
            slot.SetValue(gm, info);
        }
        infoT.GetField("_selfInfo", Any).SetValue(info, new Dictionary<string, object> { { "viewerId", SelfVid } });

        Handler = (WatchDataHandler)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(WatchDataHandler));

        if (info.GetSelfViewerId() != SelfVid) throw new Exception("viewer id seeding failed");
        if (Handler.isOwner(SelfVid.ToString()) != true) throw new Exception("isOwner(self) should be true");
        if (Handler.isOwner(OppoVid.ToString()) != false) throw new Exception("isOwner(oppo) should be false");
    }

    // TargetData.IsSelf is absolute: true is a card of BattleEnemy, whoever acts
    public static Dictionary<string, object> Target(int idx, bool onEnemySide)
        => new Dictionary<string, object>
        {
            { "targetIdx", idx },
            { "vid", onEnemySide ? OppoVid : SelfVid },
        };

    public static Dictionary<string, object> PlayActions(
        NetworkBattleDefine.PlayActionType type, int playIdx, bool isSelf,
        List<Dictionary<string, object>> targets, int cardId, bool withKnownList)
    {
        var d = new Dictionary<string, object>
        {
            { "time", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() },
            { "type", (int)type },
            { "playIdx", playIdx },
            { "isSelf", isSelf ? 1 : 0 },
        };
        // The stock checker needs knownList, but ReplaceReceivedCard then swaps out BattleEnemy's live card
        if (withKnownList)
            d["knownList"] = new List<object> { new Dictionary<string, object> { { "idx", playIdx }, { "cardId", cardId } } };
        if (targets != null && targets.Count > 0)
        {
            var l = new List<object>();
            foreach (var t in targets) l.Add(t);
            d["targetList"] = l;
        }
        return d;
    }

    public static Dictionary<string, object> Simple() => new Dictionary<string, object>
    {
        { "time", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() },
    };

    // ParseSelectSkillData reads "value" by position: operation, isEvolveTargetSelect, isBurialRite, payload. The
    // payload is a bare index for Start, and a flag char plus a zero-padded three-digit index for Select and Complete
    public static Dictionary<string, object> SelectSkill(
        NetworkBattleSender.SELECT_SKILL_OPERATION op, bool isEvolveSelect, bool isBurialRite,
        string payload, bool actorIsPlayer, bool withEmptyUList = false)
    {
        var d = new Dictionary<string, object>
        {
            { "time", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() },
            { "vid", actorIsPlayer ? SelfVid : OppoVid },
        };
        // BeforeSettingReceiveData reads the last uList on Select and Complete without a null check
        if (withEmptyUList) d["uList"] = new List<object>();
        d["value"] = new List<object> { (int)op, isEvolveSelect, isBurialRite, payload };
        return d;
    }

    public static string SelectPayload(bool isPlayerCardFlag, int index)
        => (isPlayerCardFlag ? "1" : "0") + index.ToString().PadLeft(3, '0');
}
