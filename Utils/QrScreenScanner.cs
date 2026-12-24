using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace SinmaiAssist.Utils;

public enum QrScanMode
{
    Region,
    FullScreen,
    Clipboard
}

public sealed class QrScanResult
{
    public QrScanMode Mode { get; }
    public bool Cancelled { get; }
    public bool Success { get; }
    public bool IsMaimaiCode { get; }
    public string Text { get; }
    public string Message { get; }

    public QrScanResult(QrScanMode mode, bool cancelled, bool success, bool isMaimaiCode, string text, string message)
    {
        Mode = mode;
        Cancelled = cancelled;
        Success = success;
        IsMaimaiCode = isMaimaiCode;
        Text = text ?? string.Empty;
        Message = message ?? string.Empty;
    }
}

internal static class QrScreenScanner
{
    private static readonly object Sync = new object();
    private static readonly Queue<QrScanResult> Results = new Queue<QrScanResult>();
    private static int _busy;
    private static IntPtr _activeOverlayHwnd;

    public static bool IsBusy => Volatile.Read(ref _busy) != 0;

    public static bool StartScan(QrScanMode mode, out string error)
    {
        error = null;
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            error = "QR scan is already in progress.";
            return false;
        }

        var thread = new Thread(() => RunWorker(mode))
        {
            IsBackground = true,
            Name = "SinmaiAssist-QrScanner"
        };
        try
        {
            thread.SetApartmentState(ApartmentState.STA);
        }
        catch
        {
            // Ignore if runtime does not support changing apartment state.
        }

        try
        {
            thread.Start();
            return true;
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _busy, 0);
            error = "Failed to start QR scan thread: " + ex.Message;
            return false;
        }
    }

    public static bool TryDequeueResult(out QrScanResult result)
    {
        lock (Sync)
        {
            if (Results.Count > 0)
            {
                result = Results.Dequeue();
                return true;
            }
        }
        result = null;
        return false;
    }

    public static void Shutdown()
    {
        IntPtr hwnd = Interlocked.Exchange(ref _activeOverlayHwnd, IntPtr.Zero);
        if (hwnd != IntPtr.Zero)
        {
            PostMessageW(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }
    }

    private static void RunWorker(QrScanMode mode)
    {
        QrScanResult result;
        try
        {
            result = mode switch
            {
                QrScanMode.Region => ScanRegion(),
                QrScanMode.FullScreen => ScanFullScreen(),
                QrScanMode.Clipboard => ScanClipboard(),
                _ => new QrScanResult(mode, false, false, false, string.Empty, "Unknown scan mode.")
            };
        }
        catch (Exception ex)
        {
            result = new QrScanResult(mode, false, false, false, string.Empty, "QR scan failed: " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _activeOverlayHwnd, IntPtr.Zero);
            Interlocked.Exchange(ref _busy, 0);
        }

        lock (Sync)
        {
            Results.Enqueue(result);
        }
    }

    private static QrScanResult ScanFullScreen()
    {
        if (!CaptureVirtualScreen(out byte[] bgra, out int width, out int height, out _, out _))
        {
            return new QrScanResult(QrScanMode.FullScreen, false, false, false, string.Empty, "Screen capture failed.");
        }

        QrDecodeOutcome outcome = QrCodeDecoder.DecodeBgra32(bgra, width, height, enableTileSearch: true);
        return BuildDecodeResult(QrScanMode.FullScreen, "Full screen", outcome);
    }

    private static QrScanResult ScanRegion()
    {
        if (!CaptureVirtualScreen(out byte[] bgra, out int width, out int height, out int vx, out int vy))
        {
            return new QrScanResult(QrScanMode.Region, false, false, false, string.Empty, "Screen capture failed.");
        }

        if (!SelectRegionOverlay(bgra, width, height, vx, vy, out RECT selected))
        {
            return new QrScanResult(QrScanMode.Region, true, false, false, string.Empty, "QR region selection cancelled.");
        }

        int selW = selected.Right - selected.Left;
        int selH = selected.Bottom - selected.Top;
        if (selW < 16 || selH < 16)
        {
            return new QrScanResult(QrScanMode.Region, true, false, false, string.Empty, "Selected area is too small.");
        }

        byte[] cropped = QrCodeDecoder.CropBgra32(bgra, width, height, selected.Left, selected.Top, selW, selH);
        QrDecodeOutcome outcome = QrCodeDecoder.DecodeBgra32(cropped, selW, selH, enableTileSearch: false);
        return BuildDecodeResult(QrScanMode.Region, "Selected region", outcome);
    }

    private static QrScanResult ScanClipboard()
    {
        if (!TryOpenClipboardWithRetry())
        {
            return new QrScanResult(QrScanMode.Clipboard, false, false, false, string.Empty, "Clipboard is busy; please try again.");
        }

        byte[] dibBytes = null;
        string clipText = null;
        try
        {
            if (IsClipboardFormatAvailable(CF_DIB))
            {
                IntPtr handle = GetClipboardData(CF_DIB);
                if (handle != IntPtr.Zero)
                {
                    IntPtr ptr = GlobalLock(handle);
                    if (ptr != IntPtr.Zero)
                    {
                        try
                        {
                            UIntPtr rawSize = GlobalSize(handle);
                            ulong size = rawSize.ToUInt64();
                            if (size >= 40 && size <= 128UL * 1024UL * 1024UL)
                            {
                                dibBytes = new byte[(int)size];
                                Marshal.Copy(ptr, dibBytes, 0, dibBytes.Length);
                            }
                        }
                        finally
                        {
                            GlobalUnlock(handle);
                        }
                    }
                }
            }
            else if (IsClipboardFormatAvailable(CF_UNICODETEXT))
            {
                IntPtr handle = GetClipboardData(CF_UNICODETEXT);
                if (handle != IntPtr.Zero)
                {
                    IntPtr ptr = GlobalLock(handle);
                    if (ptr != IntPtr.Zero)
                    {
                        try
                        {
                            clipText = Marshal.PtrToStringUni(ptr);
                        }
                        finally
                        {
                            GlobalUnlock(handle);
                        }
                    }
                }
            }
        }
        finally
        {
            CloseClipboard();
        }

        if (dibBytes != null)
        {
            if (!QrCodeDecoder.TryConvertDibToBgra32(dibBytes, out byte[] bgra, out int width, out int height))
            {
                return new QrScanResult(QrScanMode.Clipboard, false, false, false, string.Empty, "Unsupported clipboard image format.");
            }
            QrDecodeOutcome outcome = QrCodeDecoder.DecodeBgra32(bgra, width, height, enableTileSearch: true);
            return BuildDecodeResult(QrScanMode.Clipboard, "Clipboard image", outcome);
        }

        string normalized = QrCodeDecoder.NormalizeQrText(clipText);
        if (normalized.Length > 0)
        {
            bool isMaimai = QrCodeDecoder.IsMaimaiQr(normalized);
            string msg = isMaimai
                ? $"Loaded Maimai code from clipboard text (len={normalized.Length})."
                : $"Loaded clipboard text (not SGWCMAID, len={normalized.Length}).";
            return new QrScanResult(QrScanMode.Clipboard, false, true, isMaimai, normalized, msg);
        }

        return new QrScanResult(QrScanMode.Clipboard, false, false, false, string.Empty, "Clipboard has no image or QR text.");
    }

    private static QrScanResult BuildDecodeResult(QrScanMode mode, string sourceLabel, QrDecodeOutcome outcome)
    {
        if (outcome == null || !outcome.Success)
        {
            return new QrScanResult(mode, false, false, false, string.Empty, $"{sourceLabel}: no QR code detected.");
        }

        string msg = outcome.IsMaimaiCode
            ? $"{sourceLabel}: Maimai QR decoded (len={outcome.Text.Length})."
            : $"{sourceLabel}: QR decoded (non-SGWCMAID, len={outcome.Text.Length}).";
        return new QrScanResult(mode, false, true, outcome.IsMaimaiCode, outcome.Text, msg);
    }

    private static bool TryOpenClipboardWithRetry()
    {
        for (int i = 0; i < 6; i++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                return true;
            }
            Thread.Sleep(25);
        }
        return false;
    }

    private static bool CaptureVirtualScreen(out byte[] bgra, out int width, out int height, out int vx, out int vy)
    {
        bgra = null;
        vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
        vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        width = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        height = GetSystemMetrics(SM_CYVIRTUALSCREEN);

        if (width <= 0 || height <= 0)
        {
            vx = 0;
            vy = 0;
            width = GetSystemMetrics(SM_CXSCREEN);
            height = GetSystemMetrics(SM_CYSCREEN);
        }

        if (width <= 0 || height <= 0 || width > 16384 || height > 16384)
        {
            return false;
        }

        IntPtr hdcScreen = IntPtr.Zero;
        IntPtr hdcMem = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr hOld = IntPtr.Zero;
        try
        {
            hdcScreen = GetDC(IntPtr.Zero);
            if (hdcScreen == IntPtr.Zero) return false;

            hdcMem = CreateCompatibleDC(hdcScreen);
            if (hdcMem == IntPtr.Zero) return false;

            BITMAPINFO bmi = CreateTopDownBmi(width, height);
            hBitmap = CreateDIBSection(hdcMem, ref bmi, DIB_RGB_COLORS, out IntPtr bits, IntPtr.Zero, 0);
            if (hBitmap == IntPtr.Zero || bits == IntPtr.Zero) return false;

            hOld = SelectObject(hdcMem, hBitmap);
            if (!BitBlt(hdcMem, 0, 0, width, height, hdcScreen, vx, vy, SRCCOPY | CAPTUREBLT))
            {
                if (!BitBlt(hdcMem, 0, 0, width, height, hdcScreen, vx, vy, SRCCOPY))
                {
                    return false;
                }
            }

            GdiFlush();
            bgra = new byte[checked(width * height * 4)];
            Marshal.Copy(bits, bgra, 0, bgra.Length);
            return true;
        }
        finally
        {
            if (hOld != IntPtr.Zero && hdcMem != IntPtr.Zero) SelectObject(hdcMem, hOld);
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (hdcMem != IntPtr.Zero) DeleteDC(hdcMem);
            if (hdcScreen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hdcScreen);
        }
    }

    private static bool SelectRegionOverlay(byte[] originalBgra, int width, int height, int vx, int vy, out RECT selectedRect)
    {
        selectedRect = default;
        byte[] dimmedBgra = CreateDimmedCopy(originalBgra);

        IntPtr hInstance = GetModuleHandleW(null);
        string className = "SinmaiAssistQrOverlay_" + Guid.NewGuid().ToString("N");

        IntPtr hdcScreen = IntPtr.Zero;
        IntPtr hdcOrig = IntPtr.Zero;
        IntPtr hdcDim = IntPtr.Zero;
        IntPtr hdcBack = IntPtr.Zero;
        IntPtr hBmpOrig = IntPtr.Zero;
        IntPtr hBmpDim = IntPtr.Zero;
        IntPtr hBmpBack = IntPtr.Zero;
        IntPtr oldOrig = IntPtr.Zero;
        IntPtr oldDim = IntPtr.Zero;
        IntPtr oldBack = IntPtr.Zero;
        IntPtr hBorderPen = IntPtr.Zero;
        IntPtr hTipBrush = IntPtr.Zero;
        IntPtr hTipFont = IntPtr.Zero;
        bool classRegistered = false;

        bool dragging = false;
        bool accepted = false;
        int startX = 0, startY = 0, curX = 0, curY = 0;
        RECT resultRect = default;

        int primaryW = GetSystemMetrics(SM_CXSCREEN);
        if (primaryW <= 0) primaryW = width;
        int bannerCenterX = Math.Max(0, Math.Min(width, -vx + primaryW / 2));

        try
        {
            hdcScreen = GetDC(IntPtr.Zero);
            if (hdcScreen == IntPtr.Zero) return false;

            hdcOrig = CreateCompatibleDC(hdcScreen);
            hdcDim = CreateCompatibleDC(hdcScreen);
            hdcBack = CreateCompatibleDC(hdcScreen);
            if (hdcOrig == IntPtr.Zero || hdcDim == IntPtr.Zero || hdcBack == IntPtr.Zero) return false;

            hBmpOrig = CreateDibFromBgra(hdcOrig, originalBgra, width, height);
            hBmpDim = CreateDibFromBgra(hdcDim, dimmedBgra, width, height);
            hBmpBack = CreateCompatibleBitmap(hdcScreen, width, height);
            if (hBmpOrig == IntPtr.Zero || hBmpDim == IntPtr.Zero || hBmpBack == IntPtr.Zero) return false;

            oldOrig = SelectObject(hdcOrig, hBmpOrig);
            oldDim = SelectObject(hdcDim, hBmpDim);
            oldBack = SelectObject(hdcBack, hBmpBack);

            // BGR 0x0082DC00 => RGB(0, 220, 130)
            hBorderPen = CreatePen(PS_SOLID, 2, 0x0082DC00u);
            hTipBrush = CreateSolidBrush(0x001E1E1Eu);
            hTipFont = CreateFontW(-20, 0, 0, 0, 700, 0, 0, 0, DEFAULT_CHARSET, 0, 0, CLEARTYPE_QUALITY, 0, "Microsoft YaHei UI");

            WndProcDelegate wndProc = (hwnd, msg, wParam, lParam) =>
            {
                switch (msg)
                {
                    case WM_ERASEBKGND:
                        return new IntPtr(1);

                    case WM_LBUTTONDOWN:
                        dragging = true;
                        startX = Clamp(GetLowWordSigned(lParam), 0, width - 1);
                        startY = Clamp(GetHighWordSigned(lParam), 0, height - 1);
                        curX = startX;
                        curY = startY;
                        SetCapture(hwnd);
                        InvalidateRect(hwnd, IntPtr.Zero, false);
                        return IntPtr.Zero;

                    case WM_MOUSEMOVE:
                        if (dragging)
                        {
                            curX = Clamp(GetLowWordSigned(lParam), 0, width - 1);
                            curY = Clamp(GetHighWordSigned(lParam), 0, height - 1);
                            InvalidateRect(hwnd, IntPtr.Zero, false);
                        }
                        return IntPtr.Zero;

                    case WM_LBUTTONUP:
                        if (dragging)
                        {
                            dragging = false;
                            ReleaseCapture();
                            curX = Clamp(GetLowWordSigned(lParam), 0, width - 1);
                            curY = Clamp(GetHighWordSigned(lParam), 0, height - 1);
                            resultRect = NormalizeRect(startX, startY, curX, curY, width, height);
                            accepted = (resultRect.Right - resultRect.Left) >= 16 && (resultRect.Bottom - resultRect.Top) >= 16;
                            DestroyWindow(hwnd);
                        }
                        return IntPtr.Zero;

                    case WM_RBUTTONDOWN:
                        accepted = false;
                        if (dragging)
                        {
                            dragging = false;
                            ReleaseCapture();
                        }
                        DestroyWindow(hwnd);
                        return IntPtr.Zero;

                    case WM_KEYDOWN:
                        if ((int)wParam == VK_ESCAPE)
                        {
                            accepted = false;
                            if (dragging)
                            {
                                dragging = false;
                                ReleaseCapture();
                            }
                            DestroyWindow(hwnd);
                            return IntPtr.Zero;
                        }
                        break;

                    case WM_PAINT:
                    {
                        IntPtr hdc = BeginPaint(hwnd, out PAINTSTRUCT ps);
                        try
                        {
                            BitBlt(hdcBack, 0, 0, width, height, hdcDim, 0, 0, SRCCOPY);

                            if (dragging)
                            {
                                RECT sel = NormalizeRect(startX, startY, curX, curY, width, height);
                                int sw = sel.Right - sel.Left;
                                int sh = sel.Bottom - sel.Top;
                                if (sw > 0 && sh > 0)
                                {
                                    BitBlt(hdcBack, sel.Left, sel.Top, sw, sh, hdcOrig, sel.Left, sel.Top, SRCCOPY);
                                    IntPtr prevPen = SelectObject(hdcBack, hBorderPen);
                                    IntPtr prevBrush = SelectObject(hdcBack, GetStockObject(NULL_BRUSH));
                                    Rectangle(hdcBack, sel.Left, sel.Top, sel.Right, sel.Bottom);
                                    SelectObject(hdcBack, prevBrush);
                                    SelectObject(hdcBack, prevPen);
                                }
                            }

                            DrawBanner(hdcBack, bannerCenterX, Math.Max(0, -vy) + 24, width, hTipBrush, hTipFont);
                            BitBlt(hdc, 0, 0, width, height, hdcBack, 0, 0, SRCCOPY);
                        }
                        finally
                        {
                            EndPaint(hwnd, ref ps);
                        }
                        return IntPtr.Zero;
                    }

                    case WM_CLOSE:
                        accepted = false;
                        DestroyWindow(hwnd);
                        return IntPtr.Zero;

                    case WM_DESTROY:
                        PostQuitMessage(0);
                        return IntPtr.Zero;
                }

                return DefWindowProcW(hwnd, msg, wParam, lParam);
            };

            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf(typeof(WNDCLASSEXW)),
                style = CS_HREDRAW | CS_VREDRAW,
                lpfnWndProc = wndProc,
                hInstance = hInstance,
                hCursor = LoadCursorW(IntPtr.Zero, (IntPtr)IDC_CROSS),
                lpszClassName = className
            };

            if (RegisterClassExW(ref wc) == 0)
            {
                return false;
            }
            classRegistered = true;

            IntPtr hwndOverlay = CreateWindowExW(
                WS_EX_TOPMOST | WS_EX_TOOLWINDOW,
                className,
                "Sinmai-Assist QR Selector",
                WS_POPUP | WS_VISIBLE,
                vx, vy, width, height,
                IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);

            if (hwndOverlay == IntPtr.Zero)
            {
                return false;
            }

            Interlocked.Exchange(ref _activeOverlayHwnd, hwndOverlay);
            SetWindowPos(hwndOverlay, HWND_TOPMOST, vx, vy, width, height, SWP_SHOWWINDOW);
            SetForegroundWindow(hwndOverlay);
            SetFocus(hwndOverlay);
            UpdateWindow(hwndOverlay);

            while (GetMessageW(out MSG message, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref message);
                DispatchMessageW(ref message);
            }

            GC.KeepAlive(wndProc);
            selectedRect = resultRect;
            return accepted;
        }
        finally
        {
            Interlocked.Exchange(ref _activeOverlayHwnd, IntPtr.Zero);
            if (classRegistered) UnregisterClassW(className, hInstance);
            if (hTipFont != IntPtr.Zero) DeleteObject(hTipFont);
            if (hTipBrush != IntPtr.Zero) DeleteObject(hTipBrush);
            if (hBorderPen != IntPtr.Zero) DeleteObject(hBorderPen);
            if (oldBack != IntPtr.Zero && hdcBack != IntPtr.Zero) SelectObject(hdcBack, oldBack);
            if (oldDim != IntPtr.Zero && hdcDim != IntPtr.Zero) SelectObject(hdcDim, oldDim);
            if (oldOrig != IntPtr.Zero && hdcOrig != IntPtr.Zero) SelectObject(hdcOrig, oldOrig);
            if (hBmpBack != IntPtr.Zero) DeleteObject(hBmpBack);
            if (hBmpDim != IntPtr.Zero) DeleteObject(hBmpDim);
            if (hBmpOrig != IntPtr.Zero) DeleteObject(hBmpOrig);
            if (hdcBack != IntPtr.Zero) DeleteDC(hdcBack);
            if (hdcDim != IntPtr.Zero) DeleteDC(hdcDim);
            if (hdcOrig != IntPtr.Zero) DeleteDC(hdcOrig);
            if (hdcScreen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hdcScreen);
        }
    }

    private static void DrawBanner(IntPtr hdc, int centerX, int topY, int maxWidth, IntPtr bgBrush, IntPtr font)
    {
        const string tip = "拖动鼠标框选二维码，松手自动识别并填入 DummyLogin（右键或 ESC 取消）";
        int bannerW = Math.Min(maxWidth - 20, 740);
        int bannerH = 40;
        int left = Clamp(centerX - bannerW / 2, 10, Math.Max(10, maxWidth - bannerW - 10));
        var rect = new RECT { Left = left, Top = topY, Right = left + bannerW, Bottom = topY + bannerH };

        FillRect(hdc, ref rect, bgBrush);
        IntPtr prevFont = font != IntPtr.Zero ? SelectObject(hdc, font) : IntPtr.Zero;
        int prevBk = SetBkMode(hdc, TRANSPARENT);
        uint prevColor = SetTextColor(hdc, 0x00FFFFFFu);
        DrawTextW(hdc, tip, tip.Length, ref rect, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
        SetTextColor(hdc, prevColor);
        SetBkMode(hdc, prevBk);
        if (prevFont != IntPtr.Zero) SelectObject(hdc, prevFont);
    }

    private static byte[] CreateDimmedCopy(byte[] src)
    {
        byte[] dst = new byte[src.Length];
        for (int i = 0; i < src.Length; i += 4)
        {
            dst[i] = (byte)(src[i] * 55 / 100);
            dst[i + 1] = (byte)(src[i + 1] * 55 / 100);
            dst[i + 2] = (byte)(src[i + 2] * 55 / 100);
            dst[i + 3] = 255;
        }
        return dst;
    }

    private static IntPtr CreateDibFromBgra(IntPtr hdc, byte[] bgra, int width, int height)
    {
        BITMAPINFO bmi = CreateTopDownBmi(width, height);
        IntPtr hBmp = CreateDIBSection(hdc, ref bmi, DIB_RGB_COLORS, out IntPtr bits, IntPtr.Zero, 0);
        if (hBmp == IntPtr.Zero || bits == IntPtr.Zero)
        {
            if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
            return IntPtr.Zero;
        }
        Marshal.Copy(bgra, 0, bits, bgra.Length);
        return hBmp;
    }

    private static BITMAPINFO CreateTopDownBmi(int width, int height)
    {
        return new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER)),
                biWidth = width,
                biHeight = -height, // top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = BI_RGB
            }
        };
    }

    private static RECT NormalizeRect(int x1, int y1, int x2, int y2, int maxW, int maxH)
    {
        int left = Clamp(Math.Min(x1, x2), 0, maxW);
        int top = Clamp(Math.Min(y1, y2), 0, maxH);
        int right = Clamp(Math.Max(x1, x2), 0, maxW);
        int bottom = Clamp(Math.Max(y1, y2), 0, maxH);
        return new RECT { Left = left, Top = top, Right = right, Bottom = bottom };
    }

    private static int GetLowWordSigned(IntPtr value) => unchecked((short)(value.ToInt64() & 0xFFFF));
    private static int GetHighWordSigned(IntPtr value) => unchecked((short)((value.ToInt64() >> 16) & 0xFFFF));
    private static int Clamp(int value, int min, int max) => value < min ? min : (value > max ? max : value);

    #region Win32 Interop

    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    private const uint SRCCOPY = 0x00CC0020;
    private const uint CAPTUREBLT = 0x40000000;
    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;

    private const uint CF_DIB = 8;
    private const uint CF_UNICODETEXT = 13;

    private const uint CS_VREDRAW = 0x0001;
    private const uint CS_HREDRAW = 0x0002;
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_VISIBLE = 0x10000000;
    private const uint WS_EX_TOPMOST = 0x00000008;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
    private const int IDC_CROSS = 32515;

    private const uint WM_DESTROY = 0x0002;
    private const uint WM_PAINT = 0x000F;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_ERASEBKGND = 0x0014;
    private const uint WM_KEYDOWN = 0x0100;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_RBUTTONDOWN = 0x0204;
    private const int VK_ESCAPE = 0x1B;

    private const int PS_SOLID = 0;
    private const int NULL_BRUSH = 5;
    private const int TRANSPARENT = 1;
    private const uint DEFAULT_CHARSET = 1;
    private const uint CLEARTYPE_QUALITY = 5;
    private const uint DT_CENTER = 0x0001;
    private const uint DT_VCENTER = 0x0004;
    private const uint DT_SINGLELINE = 0x0020;

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PAINTSTRUCT
    {
        public IntPtr hdc;
        public bool fErase;
        public RECT rcPaint;
        public bool fRestore;
        public bool fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] rgbReserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, [In] ref BITMAPINFO pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight, IntPtr hdcSrc, int nXSrc, int nYSrc, uint dwRop);

    [DllImport("gdi32.dll")]
    private static extern bool GdiFlush();

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreatePen(int fnPenStyle, int nWidth, uint crColor);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint crColor);

    [DllImport("gdi32.dll")]
    private static extern IntPtr GetStockObject(int fnObject);

    [DllImport("gdi32.dll")]
    private static extern bool Rectangle(IntPtr hdc, int left, int top, int right, int bottom);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(int nHeight, int nWidth, int nEscapement, int nOrientation, int fnWeight, uint fdwItalic, uint fdwUnderline, uint fdwStrikeOut, uint fdwCharSet, uint fdwOutputPrecision, uint fdwClipPrecision, uint fdwQuality, uint fdwPitchAndFamily, string lpszFace);

    [DllImport("gdi32.dll")]
    private static extern int SetBkMode(IntPtr hdc, int iBkMode);

    [DllImport("gdi32.dll")]
    private static extern uint SetTextColor(IntPtr hdc, uint crColor);

    [DllImport("user32.dll")]
    private static extern int FillRect(IntPtr hDC, [In] ref RECT lprc, IntPtr hbr);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DrawTextW(IntPtr hDC, string lpchText, int nCount, ref RECT lpRect, uint uFormat);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW([In] ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool UpdateWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCapture(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);

    [DllImport("user32.dll")]
    private static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);

    [DllImport("user32.dll")]
    private static extern bool EndPaint(IntPtr hWnd, [In] ref PAINTSTRUCT lpPaint);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage([In] ref MSG lpMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessageW([In] ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);

    [DllImport("user32.dll")]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll")]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    private static extern UIntPtr GlobalSize(IntPtr hMem);

    #endregion
}
