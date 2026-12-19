using HarmonyLib;
using Main;
using Manager;
using MelonLoader;
using System;
using System.Reflection;
using UnityEngine;

namespace SinmaiAssist.Common;

public class SinglePlayer
{
    private static readonly FieldInfo RightMonitorField =
        typeof(GameMainObject).GetField("rightMonitor", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo TouchAreaField = AccessTools.Field(typeof(MeshButton), "touchArea");
    private static readonly FieldInfo VertexArrayField = AccessTools.Field(typeof(MeshButton), "vertexArray");

    [HarmonyPostfix]
    [HarmonyPatch(typeof(GameMainObject), "Start")]
    public static void TurnOffRightMonitor(GameMainObject __instance)
    {
        Camera mainCamera = Camera.main;
        if (mainCamera == null) return;

        var position = mainCamera.gameObject.transform.position;
        if (SinmaiAssist.MainConfig.Common.SinglePlayer.HideSubMonitor)
        {
            mainCamera.gameObject.transform.position = new Vector3(-540f, -420f, position.z);
            mainCamera.orthographicSize = 540f;
        }
        else
        {
            mainCamera.gameObject.transform.position = new Vector3(-540f, position.y, position.z);
        }
        if (RightMonitorField?.GetValue(__instance) is Transform rightMonitor)
        {
            rightMonitor.transform.localScale = Vector3.zero;
        }
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(MeshButton), "Awake")]
    public static bool FixDummyTouchPanel(MeshButton __instance)
    {
        CustomGraphic customGraphic = __instance.targetGraphic as CustomGraphic;
        Camera mainCamera = Camera.main;
        if (customGraphic == null || mainCamera == null || TouchAreaField == null || VertexArrayField == null)
        {
            return true;
        }

        TouchAreaField.SetValue(__instance, (Manager.InputManager.TouchPanelArea)Enum.Parse(typeof(Manager.InputManager.TouchPanelArea), __instance.name));

        Vector2[] vertexArray = new Vector2[customGraphic.vertex.Count];

        for (int i = 0; i < customGraphic.vertex.Count; i++)
        {
            if (SinmaiAssist.MainConfig.Common.SinglePlayer.HideSubMonitor)
            {
                vertexArray[i] = RectTransformUtility.WorldToScreenPoint(
                    mainCamera,
                    new Vector2(
                        (__instance.transform.position.x + customGraphic.vertex[i].x + 540f) * mainCamera.orthographicSize / 540f,
                        (__instance.transform.position.y + customGraphic.vertex[i].y + 420f) * mainCamera.orthographicSize / 540f
                    )
                );
            }
            else
            {
                vertexArray[i] = RectTransformUtility.WorldToScreenPoint(
                    mainCamera,
                    new Vector2(
                        __instance.transform.position.x + customGraphic.vertex[i].x + 540f,
                        __instance.transform.position.y + customGraphic.vertex[i].y
                    )
                );
            }
        }
        VertexArrayField.SetValue(__instance, vertexArray);
        return false;
    }
}