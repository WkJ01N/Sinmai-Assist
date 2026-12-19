using HarmonyLib;
using System.Reflection;

namespace SinmaiAssist.Common;

public class InputManager
{
    public static bool TouchAreaDisplayButton = false;
    private static readonly FieldInfo IsMouseTouchPanelVisibleField =
        typeof(Manager.InputManager).GetField("_isMouseTouchPanelVisible", BindingFlags.NonPublic | BindingFlags.Static);

    [HarmonyPrefix]
    [HarmonyPatch(typeof(Manager.InputManager), "UpdateAmInput")]
    public static void TouchAreaDisplay()
    {
        if (!TouchAreaDisplayButton) return;
        TouchAreaDisplayButton = false;
        if (IsMouseTouchPanelVisibleField == null) return;
        bool isMouseTouchPanelVisible = !(bool)IsMouseTouchPanelVisibleField.GetValue(null);
        IsMouseTouchPanelVisibleField.SetValue(null, isMouseTouchPanelVisible);
        MouseTouchPanel[] mouseTouchPanel = Manager.InputManager.MouseTouchPanel;
        if (mouseTouchPanel == null) return;
        for (int i = 0; i < mouseTouchPanel.Length; i++)
        {
            mouseTouchPanel[i]?.SetVisible(isMouseTouchPanelVisible);
        }
    }
}