using HarmonyLib;
using MAI2.Util;
using Manager;
using Manager.MaiStudio;
using Manager.UserDatas;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SinmaiAssist.Cheat;

public class AllCollection
{
    private static void EnsureAllItems<TData>(List<UserItem> result, IEnumerable<KeyValuePair<int, TData>> allItems, Func<TData, int> getId)
    {
        if (result == null || allItems == null) return;
        var owned = new HashSet<int>(result.Where(i => i.stock > 0).Select(i => i.itemId));
        foreach (var pair in allItems)
        {
            int id = getId(pair.Value);
            if (owned.Add(id))
            {
                result.Add(new UserItem(id));
            }
        }
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(UserData), "get_FrameList")]
    public static void FrameList(ref List<UserItem> __result)
    {
        EnsureAllItems(__result, Singleton<DataManager>.Instance.GetFrames(), item => item.GetID());
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(UserData), "get_IconList")]
    public static void IconList(ref List<UserItem> __result)
    {
        EnsureAllItems(__result, Singleton<DataManager>.Instance.GetIcons(), item => item.GetID());
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(UserData), "get_PlateList")]
    public static void PlateList(ref List<UserItem> __result)
    {
        EnsureAllItems(__result, Singleton<DataManager>.Instance.GetPlates(), item => item.GetID());
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(UserData), "get_PartnerList")]
    public static void PartnerList(ref List<UserItem> __result)
    {
        EnsureAllItems(__result, Singleton<DataManager>.Instance.GetPartners(), item => item.GetID());
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(UserData), "get_TitleList")]
    public static void TitleList(ref List<UserItem> __result)
    {
        EnsureAllItems(__result, Singleton<DataManager>.Instance.GetTitles(), item => item.GetID());
    }
}
