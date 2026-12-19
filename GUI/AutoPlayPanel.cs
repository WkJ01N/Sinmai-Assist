using System;
using System.Globalization;
using SinmaiAssist.Cheat;
using UnityEngine;
using SinmaiAssist.Runtime;

namespace SinmaiAssist.GUI;

public class AutoPlayPanel
{
    internal static readonly string[] Ranks={"D","C","B","BB","BBB","A","AA","AAA","S","S+","SS","SS+","SSS","SSS+"};
    private static string _lowerInput;
    private static string _upperInput;
    private static decimal? _lastLower;
    private static decimal? _lastUpper;

    internal static void SyncInputs()
    {
        _lowerInput = RankAutoPlay.CustomLower.ToString("0.####", CultureInfo.InvariantCulture);
        _upperInput = RankAutoPlay.CustomUpper.ToString("0.####", CultureInfo.InvariantCulture);
        _lastLower = RankAutoPlay.CustomLower;
        _lastUpper = RankAutoPlay.CustomUpper;
        RankAutoPlay.CustomInputValid = true;
    }

    public static void OnGUI()
    {
        GUILayout.Label("Mode: "+(SettingsStore.PreferredMode=="Rank" || RankAutoPlay.Requested ? "Rank ("+RankAutoPlay.Stage+")" : AutoPlay.autoPlayMode.ToString()),MainGUI.Style.Title);
        CommandUI.Toggle("auto.disableUpdate",AutoPlay.DisableUpdate,"Disable game mode synchronization");
        foreach(var mode in new[]{"None","Critical","Perfect","Great","Good","Random","RandomAllPerfect","RandomFullComboPlus","RandomFullCombo"})
            CommandUI.Button("auto."+mode);
        GUILayout.Label("Rank / Range AutoPlay",MainGUI.Style.Title);
        GUILayout.Label("Configured target (apply with Enable / replan)",MainGUI.Style.Text);
        CommandUI.Toggle("auto.rangeMode",RankAutoPlay.UseCustomRange,"Use custom score range (%)");
        if(RankAutoPlay.UseCustomRange)
        {
            DrawCustomRange();
        }
        else
        {
            RankAutoPlay.CustomInputValid = true;
            DrawRank(RankAutoPlay.TargetRank,"auto.rankTarget.");
        }
        DrawCombo(RankAutoPlay.Minimum,"auto.rankCombo.");
        CommandUI.Button("auto.rank"); CommandUI.Button("auto.rankOff"); CommandUI.Button("auto.pause");
        if(RankAutoPlay.Active) GUILayout.Label("Active: "+RankAutoPlay.ActiveTarget,MainGUI.Style.Text);
        GUILayout.Label(RankAutoPlay.Status,MainGUI.Style.Text);
        if(!string.IsNullOrEmpty(RankAutoPlay.LastFailure)&&RankAutoPlay.LastFailure!=RankAutoPlay.Status)
            GUILayout.Label("Last failure: "+RankAutoPlay.LastFailure,new GUIStyle(MainGUI.Style.ErrorMessage){wordWrap=true});
    }

    private static void DrawCustomRange()
    {
        if (_lowerInput == null || _lastLower != RankAutoPlay.CustomLower)
        {
            _lowerInput = RankAutoPlay.CustomLower.ToString("0.####", CultureInfo.InvariantCulture);
            _lastLower = RankAutoPlay.CustomLower;
        }
        if (_upperInput == null || _lastUpper != RankAutoPlay.CustomUpper)
        {
            _upperInput = RankAutoPlay.CustomUpper.ToString("0.####", CultureInfo.InvariantCulture);
            _lastUpper = RankAutoPlay.CustomUpper;
        }

        GUILayout.BeginHorizontal();
        GUILayout.Label("Min %:", MainGUI.Style.Text, GUILayout.Width(52));
        _lowerInput = CommandUI.Text(_lowerInput);
        GUILayout.Label("Max %:", MainGUI.Style.Text, GUILayout.Width(52));
        _upperInput = CommandUI.Text(_upperInput);
        GUILayout.EndHorizontal();

        bool lowOk = decimal.TryParse(_lowerInput, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal lowVal);
        bool highOk = decimal.TryParse(_upperInput, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal highVal);
        bool valid = lowOk && highOk && lowVal >= 0m && highVal <= 101m && lowVal <= highVal;
        RankAutoPlay.CustomInputValid = valid;
        if (valid)
        {
            RankAutoPlay.CustomLower = lowVal;
            RankAutoPlay.CustomUpper = highVal;
            _lastLower = lowVal;
            _lastUpper = highVal;
            GUILayout.Label($"Target interval: [{lowVal:0.####}%, {highVal:0.####}%]", MainGUI.Style.Text);
        }
        else
        {
            GUILayout.Label("Enter numbers in [0, 101] with Min <= Max (e.g. 100.5 - 100.6).", new GUIStyle(MainGUI.Style.ErrorMessage) { wordWrap = true });
        }
    }

    internal static void DrawRank(string current,string prefix)
    {
        int selected=System.Array.FindIndex(Ranks,r=>r==current?.Replace("P","+"));
        int next=GUILayout.SelectionGrid(System.Math.Max(0,selected),Ranks,4,MainGUI.Style.Button);
        if(next!=selected) Commands.Enqueue(prefix+Ranks[next]);
    }
    internal static void DrawCombo(MinimumCombo current,string prefix)
    {
        var next=(MinimumCombo)GUILayout.SelectionGrid((int)current,new[]{"Any","FC","FC+","AP","AP+"},3,MainGUI.Style.Button);
        if(next!=current) Commands.Enqueue(prefix+next);
    }
}
