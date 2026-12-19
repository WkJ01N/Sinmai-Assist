using HarmonyLib;
using Manager;
using Manager.UserDatas;
using MelonLoader;
using Process;
using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using DB;
using Game;
using Datas;
using MAI2.Util;
using Manager.MaiStudio;
using Monitor;

namespace SinmaiAssist.Cheat
{
    public class ForceCurrentIsBest
    {
        private static readonly System.Reflection.FieldInfo UserDataField = AccessTools.Field(typeof(ResultProcess), "_userData");
        private static readonly System.Reflection.FieldInfo UserScoresField = AccessTools.Field(typeof(ResultProcess), "_userScores");
        private static readonly System.Reflection.FieldInfo MusicIdField = AccessTools.Field(typeof(ResultProcess), "_musicID");
        private static readonly System.Reflection.FieldInfo IsNewRecordField = AccessTools.Field(typeof(ResultProcess), "_isNewRecord");
        private static readonly System.Reflection.FieldInfo MonitorsField = AccessTools.Field(typeof(ResultProcess), "_monitors");

        [HarmonyPostfix]
        [HarmonyPatch(typeof(ResultProcess), "OnStart")]
        public static void Postfix(ResultProcess __instance)
        {
            try
            {
                if (UserDataField == null || UserScoresField == null || MusicIdField == null || IsNewRecordField == null || MonitorsField == null)
                    return;

                var userData = (UserData[])UserDataField.GetValue(__instance);
                var userScores = (UserScore[])UserScoresField.GetValue(__instance);
                int musicID = (int)MusicIdField.GetValue(__instance);
                var isNewRecord = (bool[])IsNewRecordField.GetValue(__instance);
                var monitors = (ResultMonitor[])MonitorsField.GetValue(__instance);
                if (userData == null || userScores == null || isNewRecord == null || monitors == null) return;

                MusicData music = Singleton<DataManager>.Instance.GetMusic(musicID);
                if (music == null) return;

                for (int playerIndex = 0; playerIndex < userData.Length; playerIndex++)
                {
                    if (userData[playerIndex] == null || !userData[playerIndex].IsEntry || userScores[playerIndex] == null) continue;

                    int difficulty = GameManager.SelectDifficultyID[playerIndex];
                    if (difficulty < 0 || difficulty >= userData[playerIndex].ScoreDic.Length || userData[playerIndex].ScoreDic[difficulty] == null)
                        continue;

                    if (userData[playerIndex].ScoreDic[difficulty].TryGetValue(musicID, out UserScore historyScore))
                    {
                        bool isDoublePlay = music.utagePlayStyle == UtagePlayStyle.DoublePlayerScore;
                        uint oldAchivement = historyScore.achivement;
                        uint oldDeluxscore = historyScore.deluxscore;

                        historyScore.achivement = userScores[playerIndex].achivement;
                        historyScore.combo = userScores[playerIndex].combo;
                        historyScore.sync = userScores[playerIndex].sync;
                        historyScore.deluxscore = userScores[playerIndex].deluxscore;
                        historyScore.scoreRank = GameManager.GetClearRank(
                            (int)historyScore.achivement,
                            isDoublePlay
                        );

                        uint theoreticalValue = isDoublePlay ? 2020000u : 1010000u;
                        if (userScores[playerIndex].achivement >= theoreticalValue)
                        {
                            historyScore.extNum1++;
                        }
                        else
                        {
                            historyScore.extNum1 = 0;
                        }

                        isNewRecord[playerIndex] = true;
                        int dxFluctuation = (int)historyScore.deluxscore - (int)oldDeluxscore;
                        int totalNotes = difficulty < music.notesData.Count ? music.notesData[difficulty].maxNotes * 3 : 0;
                        int percent = totalNotes > 0 ?
                            (int)(historyScore.deluxscore * 100) / totalNotes : 0;
                        DeluxcorerankrateID dxRank = GameManager.GetDeluxcoreRank(percent);
                        uint achDiff = historyScore.achivement >= oldAchivement
                            ? historyScore.achivement - oldAchivement
                            : oldAchivement - historyScore.achivement;

                        if (monitors[playerIndex] != null)
                        {
                            monitors[playerIndex].SetDxScore(
                                historyScore.deluxscore,
                                dxFluctuation,
                                totalNotes,
                                dxRank
                            );
                            monitors[playerIndex].SetMyBestAchievement(
                                oldAchivement,
                                achDiff,
                                historyScore.achivement >= oldAchivement
                            );
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Error($"ForceCurrentIsBestModuleError: {ex.Message}");
            }
        }
    } 
}