using System;
using System.Globalization;
using SinmaiAssist.Cheat;
using UnityEngine;
using SinmaiAssist.Runtime;

namespace SinmaiAssist.GUI;

public class AutoPlayPanel
{
    internal static readonly string[] Ranks={"D","C","B","BB","BBB","A","AA","AAA","S","S+","SS","SS+","SSS","SSS+"};
    private static readonly string[] DxModeLabels={"Off","Stars (0-5*)","Percent (%)"};
    private static readonly string[] DxStarLabels={"0* (<85%)","1* (85%)","2* (90%)","3* (93%)","4* (95%)","5* (97%+)"};
    private static string _lowerInput;
    private static string _upperInput;
    private static decimal? _lastLower;
    private static decimal? _lastUpper;
    private static string _dxLowerInput;
    private static string _dxUpperInput;
    private static decimal? _lastDxLower;
    private static decimal? _lastDxUpper;

    internal static void SyncInputs()
    {
        _lowerInput = RankAutoPlay.CustomLower.ToString("0.####", CultureInfo.InvariantCulture);
        _upperInput = RankAutoPlay.CustomUpper.ToString("0.####", CultureInfo.InvariantCulture);
        _lastLower = RankAutoPlay.CustomLower;
        _lastUpper = RankAutoPlay.CustomUpper;
        RankAutoPlay.CustomInputValid = true;
        _dxLowerInput = RankAutoPlay.DxLower.ToString("0.##", CultureInfo.InvariantCulture);
        _dxUpperInput = RankAutoPlay.DxUpper.ToString("0.##", CultureInfo.InvariantCulture);
        _lastDxLower = RankAutoPlay.DxLower;
        _lastDxUpper = RankAutoPlay.DxUpper;
        RankAutoPlay.DxInputValid = true;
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
        DrawDxControl();
        CommandUI.Button("auto.rank"); CommandUI.Button("auto.rankOff"); CommandUI.Button("auto.pause");
        if(RankAutoPlay.Active) GUILayout.Label("Active: "+RankAutoPlay.ActiveTarget,MainGUI.Style.Text);
        GUILayout.Label(RankAutoPlay.Status,MainGUI.Style.Text);
        if(!string.IsNullOrEmpty(RankAutoPlay.LastFailure)&&RankAutoPlay.LastFailure!=RankAutoPlay.Status)
            GUILayout.Label("Last failure: "+RankAutoPlay.LastFailure,MainGUI.Style.ErrorMessage);
    }

    private static void DrawDxControl()
    {
        GUILayout.Label("DX Score Control:", MainGUI.Style.Title);
        var nextMode = (DxScoreMode)GUILayout.SelectionGrid((int)RankAutoPlay.DxMode, DxModeLabels, 3, MainGUI.Style.Button);
        if (nextMode != RankAutoPlay.DxMode) Commands.Enqueue("auto.dxMode." + nextMode);

        if (RankAutoPlay.DxMode == DxScoreMode.Stars)
        {
            RankAutoPlay.DxInputValid = true;
            int currentStar = Math.Max(0, Math.Min(5, RankAutoPlay.DxTargetStars));
            int nextStar = GUILayout.SelectionGrid(currentStar, DxStarLabels, 3, MainGUI.Style.Button);
            if (nextStar != currentStar) Commands.Enqueue("auto.dxStar." + nextStar);
        }
        else if (RankAutoPlay.DxMode == DxScoreMode.Percent)
        {
            if (_dxLowerInput == null || _lastDxLower != RankAutoPlay.DxLower)
            {
                _dxLowerInput = RankAutoPlay.DxLower.ToString("0.##", CultureInfo.InvariantCulture);
                _lastDxLower = RankAutoPlay.DxLower;
            }
            if (_dxUpperInput == null || _lastDxUpper != RankAutoPlay.DxUpper)
            {
                _dxUpperInput = RankAutoPlay.DxUpper.ToString("0.##", CultureInfo.InvariantCulture);
                _lastDxUpper = RankAutoPlay.DxUpper;
            }

            GUILayout.BeginHorizontal();
            GUILayout.Label("DX Min:", MainGUI.Style.Text, GUILayout.Width(54));
            _dxLowerInput = CommandUI.Text(_dxLowerInput);
            GUILayout.Label("DX Max:", MainGUI.Style.Text, GUILayout.Width(54));
            _dxUpperInput = CommandUI.Text(_dxUpperInput);
            GUILayout.EndHorizontal();

            bool lowOk = decimal.TryParse(_dxLowerInput, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal lowVal);
            bool highOk = decimal.TryParse(_dxUpperInput, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal highVal);
            bool valid = lowOk && highOk && lowVal >= 0m && highVal <= 100m && lowVal <= highVal;
            RankAutoPlay.DxInputValid = valid;
            if (valid)
            {
                RankAutoPlay.DxLower = lowVal;
                RankAutoPlay.DxUpper = highVal;
                _lastDxLower = lowVal;
                _lastDxUpper = highVal;
                int sLow = ScorePlanner.DxStarRank((int)(lowVal * 100m), 10000);
                int sHigh = ScorePlanner.DxStarRank((int)(highVal * 100m), 10000);
                string starRange = sLow == sHigh ? $"{sLow}*" : $"{sLow}*-{sHigh}*";
                string pctRange = lowVal == highVal ? $"{lowVal:0.##}%" : $"[{lowVal:0.##}%, {highVal:0.##}%]";
                GUILayout.Label($"DX target: {pctRange} ({starRange})  (same Min/Max = exact %)", MainGUI.Style.Text);
            }
            else
            {
                GUILayout.Label("Enter DX % in [0, 100] with Min <= Max (e.g. 95 - 96 or 96 - 96).", MainGUI.Style.ErrorMessage);
            }
        }
        else
        {
            RankAutoPlay.DxInputValid = true;
        }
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
            GUILayout.Label("Enter numbers in [0, 101] with Min <= Max (e.g. 100.5 - 100.6).", MainGUI.Style.ErrorMessage);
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
