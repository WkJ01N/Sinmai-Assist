using ChimeLib.NET;
using HarmonyLib;
using Manager;
using System.Collections;
using System.Reflection;
using SinmaiAssist.GUI;
using UnityEngine;

namespace SinmaiAssist.Common;

public class DummyChimeLogin
{
    // CameraManager Patch
    [HarmonyPrefix]
    [HarmonyPatch(typeof(CameraManager), "get_IsAvailableCamera")]
    public static bool IsAvailableCamera(ref bool __result)
    {
        __result = true;
        return false;
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(CameraManager), "get_IsAvailableChimeCamera")]
    public static bool IsAvailableChimeCamera(ref bool __result)
    {
        __result = true;
        return false;
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(CameraManager), "get_IsAvailableCameras")]
    public static bool IsAvailableCameras(ref bool[] __result)
    {
        __result = new bool[2] { true, true };
        return false;
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(CameraManager), "GetTexture")]
    public static bool GetTexture(ref WebCamTexture __result)
    {
        __result = null;
        return false;
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(CameraManager), "IsPlayingPhotoCamera")]
    public static bool IsPlayingPhotoCamera(ref bool __result)
    {
        __result = false;
        return false;
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(CameraManager), "PlayPhotoCamera")]
    public static bool PlayPhotoCamera() { return false; }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(CameraManager), "PlayPhotoOnly")]
    public static bool PlayPhotoOnly() { return false; }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(CameraManager), "PausePhoto")]
    public static bool PausePhoto() { return false; }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(CameraManager), "StopPhoto")]
    public static bool StopPhoto() { return false; }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(CameraManager), "GetColor32")]
    public static bool GetColor32(ref Color32[] __result)
    {
        __result = null;
        return false;
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(CameraManager), "CameraInitialize")]
    public static bool CameraInitialize(CameraManager __instance, ref IEnumerator __result)
    {
        __result = CameraInitialize(__instance);
        return false;
    }

    public static IEnumerator CameraInitialize(CameraManager __instance)
    {
        CameraManager.IsReady = true;
        yield break;
    }

    // ChimeDevice Patch
    [HarmonyPrefix]
    [HarmonyPatch(typeof(ChimeDevice), MethodType.Constructor, new[] { typeof(WebCamTexture) })]
    public static bool ChimeDevice(WebCamTexture texture) { return false; }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(ChimeDevice), "HasError")]
    public static bool HasError(ref bool __result)
    {
        __result = false;
        return false;
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(ChimeDevice), "IsReady")]
    public static bool IsReady(ref bool __result)
    {
        __result = true;
        return false;
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(ChimeDevice), "BeginScan")]
    public static bool BeginScan() { return false; }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(ChimeDevice), "EndScan")]
    public static bool EndScan() { return false; }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(ChimeDevice), "GetDecodeStrings")]
    public static bool GetDecodeStrings(ref string[] __result)
    {
        if (DummyLoginPanel.CodeLoginFlag)
        {
            DummyLoginPanel.CodeLoginFlag = false;
            if (DummyLoginPanel.DummyLoginCode == null)
            {
                __result = null;
                return false;
            }
            else
            {
                __result = new string[1] { DummyLoginPanel.DummyLoginCode };
                return false;
            }
        }
        __result = null;
        return false;
    }

    // ChimeReaderManager Patch
    private static readonly FieldInfo ResultField = AccessTools.Field(typeof(ChimeReaderManager), "_result");
    private static readonly FieldInfo AimeIdField = AccessTools.Field(typeof(ChimeReaderManager), "_aimeId");
    private static readonly FieldInfo CurrentStateField = AccessTools.Field(typeof(ChimeReaderManager), "currentState");
    private static readonly MethodInfo ChimeIdMakeMethod =
        System.Type.GetType("ChimeLib.NET.ChimeId, ChimeLib.NET")?.GetMethod("Make", BindingFlags.NonPublic | BindingFlags.Static);

    [HarmonyPrefix]
    [HarmonyPatch(typeof(ChimeReaderManager), "Execute")]
    public static bool Execute(ChimeReaderManager __instance)
    {
        if (!DummyLoginPanel.UserIdLoginFlag) return true;
        if (ResultField == null || AimeIdField == null || CurrentStateField == null || ChimeIdMakeMethod == null ||
            !uint.TryParse(DummyLoginPanel.DummyUserId?.Trim(), out uint userId))
        {
            DummyLoginPanel.UserIdLoginFlag = false;
            return true;
        }

        ChimeId chimeId = (ChimeId)ChimeIdMakeMethod.Invoke(null, new object[] { userId });
        ResultField.SetValue(__instance, ChimeReaderManager.Result.Done);
        AimeIdField.SetValue(__instance, chimeId);
        CurrentStateField.SetValue(__instance, 9);
        return false;
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(ChimeReaderManager), "AdvCheck")]
    public static bool AdvCheck(ref bool __result)
    {
        if (DummyLoginPanel.UserIdLoginFlag)
        {
            __result = true;
            return false;
        }
        else
        {
            return true;
        }
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(Process.Entry.TryAime), "Execute")]
    public static void ClearFlag()
    {
        DummyLoginPanel.UserIdLoginFlag = false;
    }
}