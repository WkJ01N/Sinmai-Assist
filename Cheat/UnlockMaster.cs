using HarmonyLib;
using Manager;
using SinmaiAssist.Attributes;
using SinmaiAssist.Utils;

namespace SinmaiAssist.Cheat;

public class UnlockMaster
{
    private static void TryUnlock(ref bool result, int musicId, int index, UserData.MusicUnlock kind)
    {
        var user = User.GetUserData(index);
        if (user == null || !user.IsEntry) return;
        if (!result && SinmaiAssist.MainConfig.Cheat.UnlockMaster.SaveToUserData)
        {
            user.AddUnlockMusic(kind, musicId);
        }
        result = true;
    }

    [EnableGameVersion(00000, 25000)]
    [HarmonyPostfix]
    [HarmonyPatch(typeof(NotesListManager), "IsUnlockMaster")]
    public static void IsUnlockMaster(ref bool __result, ref int id, ref int index)
    {
        TryUnlock(ref __result, id, index, UserData.MusicUnlock.Master);
    }

    [EnableGameVersion(26000)]
    [HarmonyPostfix]
    [HarmonyPatch(typeof(NotesListManager), "HasMasterScore")]
    public static void HasMasterScore(ref bool __result, ref int musicId, ref int index)
    {
        TryUnlock(ref __result, musicId, index, UserData.MusicUnlock.Master);
    }

    [EnableGameVersion(00000, 25000)]
    [HarmonyPostfix]
    [HarmonyPatch(typeof(NotesListManager), "IsUnlockReMaster")]
    public static void IsUnlockReMaster(ref bool __result, ref int id, ref int index)
    {
        TryUnlock(ref __result, id, index, UserData.MusicUnlock.ReMaster);
    }

    [EnableGameVersion(26000)]
    [HarmonyPostfix]
    [HarmonyPatch(typeof(NotesListManager), "HasReMasterScore")]
    public static void HasReMasterScore(ref bool __result, ref int musicId, ref int index)
    {
        TryUnlock(ref __result, musicId, index, UserData.MusicUnlock.ReMaster);
    }
}