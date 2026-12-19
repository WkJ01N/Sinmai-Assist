using HarmonyLib;
using Manager;
using SinmaiAssist.Utils;

namespace SinmaiAssist.Cheat;

public class UnlockMusic
{
    [HarmonyPostfix]
    [HarmonyPatch(typeof(NotesListManager), "IsUnlockBase")]
    public static void UnlockBase(ref bool __result, ref int id, ref int index)
    {
        var user = User.GetUserData(index);
        if (user == null || !user.IsEntry) return;
        if (!__result && SinmaiAssist.MainConfig.Cheat.UnlockMusic.SaveToUserData)
        {
            user.AddUnlockMusic(UserData.MusicUnlock.Base, id);
        }
        __result = true;
    }
}