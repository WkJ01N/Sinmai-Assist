using HarmonyLib;
using Net.Packet;
using Net.Packet.Mai2;
using Net.VO;
using Net.VO.Mai2;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace SinmaiAssist.Cheat;

public class UnlockEvent
{
    private static readonly FieldInfo OnDoneField =
        typeof(PacketGetGameEvent).GetField("_onDone", BindingFlags.NonPublic | BindingFlags.Instance);

    [HarmonyPostfix]
    [HarmonyPatch(typeof(PacketGetGameEvent), "Proc")]
    public static void Unlock(PacketGetGameEvent __instance, ref PacketState __result)
    {
        if (__result != PacketState.Done) return;
        if (!(__instance.Query is NetQuery<GameEventRequestVO, GameEventResponseVO> netQuery)) return;
        var list = new List<GameEvent>();
        var seenIds = new HashSet<int>();

        ReadAllEvents("./Sinmai_Data/StreamingAssets/", list, seenIds);
        if (Directory.Exists("./option"))
        {
            ReadAllEvents("./option", list, seenIds);
        }

        netQuery.Response.gameEventList = list.ToArray();
        var onDone = OnDoneField?.GetValue(__instance) as Action<GameEvent[]>;
        onDone?.Invoke(netQuery.Response.gameEventList ?? Array.Empty<GameEvent>());
    }

    private static void ReadAllEvents(string path, List<GameEvent> list, HashSet<int> seenIds)
    {
        var rootDir = new DirectoryInfo(path);
        if (!rootDir.Exists) return;

        foreach (var optFolder in rootDir.EnumerateDirectories("*", SearchOption.AllDirectories))
        {
            var eventPath = Path.Combine(optFolder.FullName, "event");
            if (optFolder.Name.Length > 1 && int.TryParse(optFolder.Name.Substring(1), out _) && Directory.Exists(eventPath))
            {
                var dir = new DirectoryInfo(eventPath);
                foreach (var eventFolder in dir.EnumerateDirectories("*", SearchOption.AllDirectories))
                {
                    if (eventFolder.Name.StartsWith("event", StringComparison.Ordinal) &&
                        int.TryParse(eventFolder.Name.Substring("event".Length), out var eventId) &&
                        eventId > 0 && seenIds.Add(eventId))
                    {
                        list.Add(new GameEvent
                        {
                            id = eventId,
                            startDate = "2000-01-01 00:00:00",
                            endDate = "2077-07-21 11:45:14",
                            type = 1
                        });
                    }
                }
            }
        }
    }
}