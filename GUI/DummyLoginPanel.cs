using Manager;
using MelonLoader;
using Net.Packet;
using Net.Packet.Helper;
using SinmaiAssist.Common;
using SinmaiAssist.Runtime;
using SinmaiAssist.Utils;
using UnityEngine;

namespace SinmaiAssist.GUI;

public class DummyLoginPanel
{
    public static string DummyLoginCode = "";
    public static string DummyUserId = "";
    public static bool CodeLoginFlag = false;
    public static bool UserIdLoginFlag = false;
    public static bool AutoLoginAfterScan = false;
    public static string QrScanStatus = "Ready: scan QR to auto-fill Code.";
    private static bool _qrStatusIsError = false;

    public static void OnGUI()
    {
        GUILayout.Label("QR Scanner (Auto-fill Code):", MainGUI.Style.Title);
        GUILayout.BeginHorizontal();
        CommandUI.Button("login.scanRegion", QrScreenScanner.IsBusy ? "Scanning..." : "Region QR");
        CommandUI.Button("login.scanScreen", "Screen QR");
        CommandUI.Button("login.scanClipboard", "Clipboard");
        GUILayout.EndHorizontal();
        CommandUI.Toggle("login.autoAfterScan", AutoLoginAfterScan, "Auto trigger Code Login after QR scan");
        if (!string.IsNullOrEmpty(QrScanStatus))
        {
            GUILayout.Label(QrScanStatus, _qrStatusIsError ? MainGUI.Style.ErrorMessage : MainGUI.Style.Text);
        }

        GUILayout.Label("Code:", MainGUI.Style.Text);
        DummyLoginCode = CommandUI.Area(DummyLoginCode, GUILayout.Height(100f));
        CommandUI.Button("login.code","Code Login");
        GUILayout.Label("UserID:", MainGUI.Style.Text);
        DummyUserId = CommandUI.Text(DummyUserId, GUILayout.Height(20f));
        CommandUI.Button("login.id","UserId Login");
        GUILayout.Label($"AMDaemon BootTime: {AMDaemon.Allnet.Auth.AuthTime}", MainGUI.Style.Text);
    }

    internal static void StartQrScan(QrScanMode mode)
    {
        if (!QrScreenScanner.StartScan(mode, out string error))
        {
            QrScanStatus = error;
            _qrStatusIsError = true;
            Commands.Status = error;
            return;
        }

        QrScanStatus = mode switch
        {
            QrScanMode.Region => "Drag on screen to select QR code (Right-click / ESC to cancel)...",
            QrScanMode.FullScreen => "Scanning full screen for QR code...",
            QrScanMode.Clipboard => "Scanning clipboard for QR code...",
            _ => "Scanning QR code..."
        };
        _qrStatusIsError = false;
        Commands.Status = QrScanStatus;
    }

    internal static void ToggleAutoLoginAfterScan()
    {
        AutoLoginAfterScan = !AutoLoginAfterScan;
        if (SinmaiAssist.MainConfig?.Common?.DummyLogin != null)
        {
            SinmaiAssist.MainConfig.Common.DummyLogin.AutoLoginAfterQrScan = AutoLoginAfterScan;
        }
    }

    internal static void Tick()
    {
        while (QrScreenScanner.TryDequeueResult(out QrScanResult result))
        {
            if (result.Cancelled)
            {
                QrScanStatus = result.Message;
                _qrStatusIsError = false;
                Commands.Status = result.Message;
                continue;
            }

            if (!result.Success)
            {
                QrScanStatus = result.Message;
                _qrStatusIsError = true;
                Commands.Status = result.Message;
                MelonLogger.Warning($"[QR Scan] {result.Message}");
                continue;
            }

            DummyLoginCode = result.Text;
            _qrStatusIsError = false;

            if (AutoLoginAfterScan && result.IsMaimaiCode)
            {
                LoginCode();
                QrScanStatus = $"QR filled (len={result.Text.Length}) -> Code Login triggered.";
            }
            else if (AutoLoginAfterScan && !result.IsMaimaiCode)
            {
                QrScanStatus = $"QR filled (non-SGWCMAID, len={result.Text.Length}); auto-login skipped.";
            }
            else
            {
                QrScanStatus = result.Message + " Filled into Code.";
            }

            Commands.Status = QrScanStatus;
            MelonLogger.Msg($"[QR Scan] {QrScanStatus}");
        }
    }

    internal static void LoginCode()
    {
        CodeLoginFlag=true;
        if(SinmaiAssist.GameID!="SDGB") DummyAimeLogin.ReadCard();
    }
    internal static void LoginId()
    {
        UserIdLoginFlag=true;
        if(SinmaiAssist.GameID!="SDGB") DummyAimeLogin.ReadCard("12312312312312312312",DummyLoginCode);
    }
}
