using System;
using System.Collections;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using MAI2.Util;
using Manager;
using MelonLoader;
using SinmaiAssist.Utils;
using UnityEngine;

namespace SinmaiAssist.Cheat;

public static class SpeedHack
{
    public const float Step = 0.1f;
    public const float MinSpeed = 0.1f;
    public const float DefaultSpeed = 1.0f;
    public const float MaxTimeScale = 100.0f;
    public const float MaxAudioPitchCents = 2400.0f;
    private static bool _ownsTimeScale;
    private static float _previousTimeScale;
    private static float _appliedTimeScale;

    public static void OnUpdate()
    {
        // Kept as a compatibility hook; Runtime.Commands owns keyboard dispatch.
    }

    public static void IncreaseSpeed()
    {
        ApplySpeed(SinmaiAssist.MainConfig.Cheat.SpeedHack.SpeedMultiplier + Step, true);
    }

    public static void DecreaseSpeed()
    {
        ApplySpeed(SinmaiAssist.MainConfig.Cheat.SpeedHack.SpeedMultiplier - Step, true);
    }

    public static void ResetSpeed()
    {
        ApplySpeed(DefaultSpeed, true);
    }

    public static void ApplyCurrentSpeed(bool notify)
    {
        ApplySpeed(SinmaiAssist.MainConfig.Cheat.SpeedHack.SpeedMultiplier, notify);
    }

    public static void ApplySpeed(float speed, bool notify)
    {
        float clampedSpeed = float.IsNaN(speed) || float.IsInfinity(speed) ? DefaultSpeed : Mathf.Max(MinSpeed, speed);
        clampedSpeed = Mathf.Round(clampedSpeed * 10f) / 10f;
        SinmaiAssist.MainConfig.Cheat.SpeedHack.SpeedMultiplier = clampedSpeed;

        if (PlaySession.Owner != null) NotesManager.UpdateTimer();
        SpeedHackAudioClockPatch.Flush();
        ApplyGlobalSpeedState();
        PlaySession.SyncMovieSpeed();

        try
        {
            float currentPitchCents = PlaybackRate.MusicPitch;
            SpeedHackBgmPitchPatch.UpdateActiveBgmPitch(currentPitchCents);
        }
        catch (Exception e)
        {
            MelonLogger.Warning($"SpeedHack update active BGM pitch failed: {e.Message}");
        }

        if (notify)
        {
            NotifyCurrentSpeed();
        }
    }

    public static bool IsInChartPlay()
    {
        return NotesManager.Instance().IsPlaying();
    }

    public static bool ShouldScaleGameClock()
    {
        var config = SinmaiAssist.MainConfig.Cheat.SpeedHack;
        return !SinmaiAssist.MainConfig.ModSetting.SafeMode && (PracticeLoop.Session || config.Enable && (IsInChartPlay() || config.EnableGlobalSpeed));
    }

    public static bool IsGlobalSpeedActive()
    {
        var config = SinmaiAssist.MainConfig.Cheat.SpeedHack;
        return !SinmaiAssist.MainConfig.ModSetting.SafeMode && config.Enable && config.EnableGlobalSpeed && !PracticeLoop.Session;
    }

    public static bool ShouldApplyTimeScale()
    {
        return IsGlobalSpeedActive() && !PlaySession.Paused;
    }

    public static void ApplyGlobalSpeedState()
    {
        PlaySession.SyncMovieSpeed();
        if (!ShouldApplyTimeScale()) { RestoreGlobalSpeed(); return; }
        if (!_ownsTimeScale) { _previousTimeScale = Time.timeScale; _ownsTimeScale = true; }
        _appliedTimeScale = Mathf.Clamp(PlaybackRate.Effective, MinSpeed, MaxTimeScale);
        Time.timeScale = _appliedTimeScale;
    }

    public static void RestoreGlobalSpeed()
    {
        if (!_ownsTimeScale) return;
        if (Mathf.Approximately(Time.timeScale, _appliedTimeScale)) Time.timeScale = _previousTimeScale;
        _ownsTimeScale = false;
    }

    public static float GetCurrentSpeed()
    {
        return Mathf.Max(MinSpeed, SinmaiAssist.MainConfig.Cheat.SpeedHack.SpeedMultiplier);
    }

    public static float GetPitchCents()
    {
        return ClampPitchCents((float)(1200.0 * Math.Log(GetCurrentSpeed(), 2.0)));
    }

    public static float ClampPitchCents(float cents)
    {
        if (float.IsNaN(cents) || float.IsInfinity(cents)) return 0f;
        return Mathf.Clamp(cents, -MaxAudioPitchCents, MaxAudioPitchCents);
    }

    public static void NotifyCurrentSpeed()
    {
        string message = $"SpeedHack: x{SinmaiAssist.MainConfig.Cheat.SpeedHack.SpeedMultiplier:0.0}";
        GameMessageManager.SendMessage(0, message);
        GameMessageManager.SendMessage(1, message);
    }
}

internal static class SpeedHackGameClockPatch
{
    private static readonly FieldInfo MasterTimer = AccessTools.Field(typeof(GameManager), "GameMasterTimer");
    private static readonly FieldInfo MasterTime = AccessTools.Field(typeof(GameManager), "_gameMasterTime");
    private static readonly FieldInfo MasterPreTime = AccessTools.Field(typeof(GameManager), "_gameMasterPreTime");
    private static readonly FieldInfo MasterTimeD = AccessTools.Field(typeof(GameManager), "_gameMasterTimeD");
    private static readonly FieldInfo MasterPreTimeD = AccessTools.Field(typeof(GameManager), "_gameMasterPreTimeD");
    private static readonly FieldInfo MasterFrame = AccessTools.Field(typeof(GameManager), "_gameMasterFrame");
    private static readonly FieldInfo MasterAddFrame = AccessTools.Field(typeof(GameManager), "_gameMasterAddFrame");
    internal static readonly RateClock Clock = new RateClock();

    public static bool UnifiedCompatible => MasterTimer != null && MasterTime != null && MasterPreTime != null &&
        MasterTimeD != null && MasterPreTimeD != null && MasterFrame != null && MasterAddFrame != null;

    [HarmonyPostfix]
    [HarmonyPatch(typeof(GameManager), "UpdateGameTimer")]
    private static void UpdateGameTimerPostfix()
    {
        if (!UnifiedCompatible) return;
        if (!(MasterTimer.GetValue(null) is Stopwatch sw)) return;
        double rawMsec = (double)sw.ElapsedTicks * 1000.0 / Stopwatch.Frequency;
        double rate = SpeedHack.ShouldScaleGameClock() ? PlaybackRate.Effective : 1.0;
        if (!Clock.Initialized)
        {
            Clock.Reset(rawMsec, rawMsec, rate);
        }
        double prev = Clock.Position;
        double curr = Clock.Sample(rawMsec, rate);
        double delta = Math.Max(0.0, curr - prev);

        MasterPreTime.SetValue(null, (long)prev);
        MasterTime.SetValue(null, (long)curr);
        MasterPreTimeD.SetValue(null, prev);
        MasterTimeD.SetValue(null, curr);
        MasterFrame.SetValue(null, (float)curr / 16.666666f);
        MasterAddFrame.SetValue(null, (float)delta / 16.666666f);
    }

    // Fallback delta scalers if future game builds rename GameManager's private timer fields.
    [HarmonyPostfix]
    [HarmonyPatch(typeof(GameManager), "GetGameMSecAddD")]
    private static void GetGameMSecAddDPostfix(ref double __result)
    {
        if (UnifiedCompatible || !SpeedHack.ShouldScaleGameClock()) return;
        __result *= PlaybackRate.Effective;
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(GameManager), "GetGameMSecAdd")]
    private static void GetGameMSecAddPostfix(ref long __result)
    {
        if (UnifiedCompatible || !SpeedHack.ShouldScaleGameClock()) return;
        __result = (long)(__result * PlaybackRate.Effective);
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(GameManager), "GetGameFrameAdd")]
    private static void GetGameFrameAddPostfix(ref float __result)
    {
        if (UnifiedCompatible || !SpeedHack.ShouldScaleGameClock()) return;
        __result *= PlaybackRate.Effective;
    }
}

internal static class SpeedHackBgmPitchPatch
{
    private static readonly int[] BgmPlayerIds =
    {
        (int)SoundManager.PlayerID.Music,
        (int)SoundManager.PlayerID.Bgm,
        (int)SoundManager.PlayerID.Sound_Sepalate_Right
    };

    private static readonly FieldInfo PlayersField = AccessTools.Field(typeof(SoundCtrl), "_players");
    private static readonly FieldInfo PlayerField = PlayersField?.FieldType.IsGenericType == true
        ? AccessTools.Field(PlayersField.FieldType.GetGenericArguments()[1], "Player")
        : null;
    private static float NormalPitch => SinmaiAssist.MainConfig.ModSetting.SafeMode || !SinmaiAssist.MainConfig.Cheat.SpeedHack.Enable ? 0f : SpeedHack.GetPitchCents();
    private static SoundCtrl _activeSoundCtrl;
    private static float _lastPitchCents = float.NaN;
    private static bool _lastGlobalAudio;
    private static bool _loggedPitchApplied = false;
    private static bool _loggedPitchFailed = false;
    private static readonly System.Collections.Generic.Dictionary<System.Type, (MethodInfo setPitchFloat, MethodInfo setPitchInt, MethodInfo updateAll)> MethodCache = new();

    [HarmonyPostfix]
    [HarmonyPatch(typeof(SoundCtrl), "Play")]
    private static void PlayPostfix(SoundCtrl __instance, SoundCtrl.PlaySetting setting)
    {
        if (!IsAudioSpeedCandidate(setting.PlayerID))
        {
            return;
        }

        _activeSoundCtrl = __instance;
        if (!IsScaledPlayer(setting.PlayerID))
        {
            if (_lastGlobalAudio) ApplyPitch(_activeSoundCtrl, setting.PlayerID, 0f, false);
            return;
        }
        float pitchCents = PitchForPlayer(setting.PlayerID, PlaybackRate.MusicPitch);
        SpeedHackAudioClockPatch.Reset(setting.PlayerID, setting.StartTime);
        ApplyPitch(_activeSoundCtrl, setting.PlayerID, pitchCents, true);
    }

    public static void UpdateActiveBgmPitch(float musicPitchCents)
    {
        if (_activeSoundCtrl == null)
        {
            try
            {
                _activeSoundCtrl = Singleton<SoundCtrl>.Instance;
            }
            catch
            {
                return;
            }
        }

        bool globalAudio = SpeedHack.IsGlobalSpeedActive();
        bool hasChange = !Mathf.Approximately(_lastPitchCents, musicPitchCents) || _lastGlobalAudio != globalAudio;

        IDictionary players = GetPlayers(_activeSoundCtrl);
        if (players != null)
        {
            foreach (object key in players.Keys)
            {
                if (!(key is int playerId) || !IsAudioSpeedCandidate(playerId)) continue;
                ApplyPitch(players, playerId, PitchForPlayer(playerId, musicPitchCents), hasChange);
            }
        }
        else
        {
            for (int i = 0; i < BgmPlayerIds.Length; i++)
            {
                ApplyPitch(_activeSoundCtrl, BgmPlayerIds[i], PitchForPlayer(BgmPlayerIds[i], musicPitchCents), hasChange);
            }
        }

        _lastPitchCents = musicPitchCents;
        _lastGlobalAudio = globalAudio;
    }

    internal static bool IsBgmPlayer(int playerId)
    {
        for (int i = 0; i < BgmPlayerIds.Length; i++)
        {
            if (BgmPlayerIds[i] == playerId)
            {
                return true;
            }
        }
        return false;
    }

    // Covers Music, BGM, System/Adv voices, Voice, PartnerVoice, Jingle, and Menu SE for both 1P and 2P,
    // excluding high-frequency in-game judgement SE slots (17..41, 52..75).
    internal static bool IsAudioSpeedCandidate(int playerId)
    {
        if (IsBgmPlayer(playerId)) return true;
        if (playerId >= (int)SoundManager.PlayerID.SystemStart && playerId <= (int)SoundManager.PlayerID.LoopSeEnd) return true;
        if (playerId >= (int)SoundManager.PlayerID.Sound_Sepalate_Right && playerId <= (int)SoundManager.PlayerID.Sound_Sepalate_Right + 9) return true;
        return false;
    }

    internal static bool IsScaledPlayer(int playerId)
    {
        if (IsBgmPlayer(playerId)) return true;
        return SpeedHack.IsGlobalSpeedActive() && IsAudioSpeedCandidate(playerId);
    }

    private static float PitchForPlayer(int playerId, float musicPitchCents)
    {
        if (playerId == (int)SoundManager.PlayerID.Music) return SpeedHack.ClampPitchCents(musicPitchCents);
        if (IsBgmPlayer(playerId)) return SpeedHack.ClampPitchCents(NormalPitch);
        return SpeedHack.IsGlobalSpeedActive() ? SpeedHack.ClampPitchCents(NormalPitch) : 0f;
    }

    private static IDictionary GetPlayers(SoundCtrl soundCtrl)
    {
        if (soundCtrl == null) return null;
        return PlayersField != null
            ? PlayersField.GetValue(soundCtrl) as IDictionary
            : Traverse.Create(soundCtrl).Field("_players").GetValue<IDictionary>();
    }

    private static void ApplyPitch(SoundCtrl soundCtrl, int playerId, float pitchCents, bool hasChange)
    {
        ApplyPitch(GetPlayers(soundCtrl), playerId, pitchCents, hasChange);
    }

    private static void ApplyPitch(IDictionary players, int playerId, float pitchCents, bool hasChange)
    {
        try
        {
            if (players == null || !players.Contains(playerId)) return;

            object playerObj = players[playerId];
            if (playerObj == null) return;

            object player = PlayerField != null
                ? PlayerField.GetValue(playerObj)
                : Traverse.Create(playerObj).Field("Player").GetValue<object>();
            if (player == null) return;

            System.Type playerType = player.GetType();
            if (!MethodCache.TryGetValue(playerType, out var methods))
            {
                methods = (
                    AccessTools.Method(playerType, "SetPitch", new[] { typeof(float) }),
                    AccessTools.Method(playerType, "SetPitch", new[] { typeof(int) }),
                    AccessTools.Method(playerType, "UpdateAll")
                );
                MethodCache[playerType] = methods;
            }

            float safePitch = SpeedHack.ClampPitchCents(pitchCents);
            bool pitchApplied = false;

            if (methods.setPitchFloat != null)
            {
                methods.setPitchFloat.Invoke(player, new object[] { safePitch });
                pitchApplied = true;
            }
            else if (methods.setPitchInt != null)
            {
                methods.setPitchInt.Invoke(player, new object[] { Mathf.RoundToInt(safePitch) });
                pitchApplied = true;
            }

            if (pitchApplied && methods.updateAll != null)
            {
                methods.updateAll.Invoke(player, null);
            }

            if (hasChange && pitchApplied && !_loggedPitchApplied)
            {
                MelonLogger.Msg($"SpeedHack pitch hook applied. player={playerId}, cents={safePitch:0.##}");
                _loggedPitchApplied = true;
                _loggedPitchFailed = false;
            }
            else if (hasChange && !pitchApplied && !_loggedPitchFailed)
            {
                MelonLogger.Warning("SpeedHack pitch hook not applied: SetPitch method not found.");
                _loggedPitchFailed = true;
                _loggedPitchApplied = false;
            }
        }
        catch (Exception e)
        {
            if (hasChange && !_loggedPitchFailed)
            {
                MelonLogger.Warning($"SpeedHack apply BGM pitch failed (player:{playerId}): {e.Message}");
                _loggedPitchFailed = true;
                _loggedPitchApplied = false;
            }
        }
    }
}
