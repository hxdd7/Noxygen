using Microsoft.UI.Xaml;
using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace Noxygen.Helpers;

public sealed class SystemTrayHelper : IDisposable
{
    private const int WM_NULL = 0x0000;
    private const int WM_USER = 0x0400;
    private const int WM_TRAYICON = WM_USER + 20;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONUP = 0x0205;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;

    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x00000010;
    private const uint LR_DEFAULTSIZE = 0x00000040;

    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_NONOTIFY = 0x0080;
    private const uint MF_STRING = 0x00000000;
    private const uint MF_SEPARATOR = 0x00000800;

    private const int CMD_OPEN = 1001;
    private const int CMD_MINIMIZE = 1002;
    private const int CMD_EXIT = 1003;

    // PreferredAppMode values in undocumented/internal uxtheme ordinals (Win10 1903+ / Win11)
    private const int PreferredAppMode_Default = 0;
    private const int PreferredAppMode_AllowDark = 1;
    private const int PreferredAppMode_ForceDark = 2;

    private readonly IntPtr _hwnd;
    private readonly Action _onOpen;
    private readonly Action _onMinimizeToTray;
    private readonly Action _onExit;
    private readonly WndProcDelegate _newWndProc;
    private readonly IntPtr _oldWndProc;
    private IntPtr _hIcon;
    private bool _disposed;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public uint uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImage(
        IntPtr hInst,
        string lpszName,
        uint uType,
        int cxDesired,
        int cyDesired,
        uint fuLoad);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, WndProcDelegate newProc);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtrRaw(IntPtr hWnd, int nIndex, IntPtr newProc);

    [DllImport("user32.dll")]
    private static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, uint uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint fuFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("uxtheme.dll", EntryPoint = "#135", SetLastError = true)]
    private static extern int SetPreferredAppMode(int appMode);

    [DllImport("uxtheme.dll", EntryPoint = "#133", SetLastError = true)]
    private static extern bool AllowDarkModeForWindow(IntPtr hWnd, bool allow);

    [DllImport("uxtheme.dll", EntryPoint = "#136", SetLastError = true)]
    private static extern void FlushMenuThemes();

    public SystemTrayHelper(
        Window window,
        string tooltip,
        Action onOpen,
        Action onMinimizeToTray,
        Action onExit)
    {
        _hwnd = WindowNative.GetWindowHandle(window);
        _onOpen = onOpen;
        _onMinimizeToTray = onMinimizeToTray;
        _onExit = onExit;

        _newWndProc = CustomWndProc;
        _oldWndProc = SetWindowLongPtr(_hwnd, -4, _newWndProc);

        _hIcon = LoadTrayIconHandle();

        var nid = new NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_TRAYICON,
            hIcon = _hIcon,
            szTip = tooltip
        };

        Shell_NotifyIcon(NIM_ADD, ref nid);
    }

    private static bool IsWindowsDarkMode()
    {
        try
        {
            var uiSettings = new UISettings();
            var bg = uiSettings.GetColorValue(UIColorType.Background);
            double luminance = 0.2126 * bg.R + 0.7152 * bg.G + 0.0722 * bg.B;
            return luminance < 128;
        }
        catch
        {
            return false;
        }
    }

    private void ApplyMenuTheme()
    {
        try
        {
            bool isDark = IsWindowsDarkMode();
            SetPreferredAppMode(isDark ? PreferredAppMode_ForceDark : PreferredAppMode_Default);
            AllowDarkModeForWindow(_hwnd, isDark);
            FlushMenuThemes();
        }
        catch
        {
            // Ignore if uxtheme ordinals are unavailable on an older build
        }
    }

    private static IntPtr LoadTrayIconHandle()
    {
        string assetsDir = Path.Combine(AppContext.BaseDirectory, "Assets");
        string icoPath = Path.Combine(assetsDir, "Noxygen.ico");
        string pngPath = Path.Combine(assetsDir, "Noxygen.png");

        if (File.Exists(icoPath))
        {
            IntPtr hIcon = LoadImage(
                IntPtr.Zero,
                icoPath,
                IMAGE_ICON,
                0,
                0,
                LR_LOADFROMFILE | LR_DEFAULTSIZE);

            if (hIcon != IntPtr.Zero)
            {
                return hIcon;
            }
        }

        if (File.Exists(pngPath))
        {
            try
            {
                using var bmp = new Bitmap(pngPath);
                using var resized = new Bitmap(bmp, new Size(32, 32));
                IntPtr hIcon = resized.GetHicon();
                if (hIcon != IntPtr.Zero)
                {
                    return hIcon;
                }
            }
            catch
            {
                // Fall back to default system icon
            }
        }

        return SystemIcons.Application.Handle;
    }

    private IntPtr CustomWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_TRAYICON)
        {
            int mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg == WM_LBUTTONUP)
            {
                _onOpen();
                return IntPtr.Zero;
            }
            else if (mouseMsg == WM_RBUTTONUP)
            {
                ShowContextMenu();
                return IntPtr.Zero;
            }
        }

        return CallWindowProc(_oldWndProc, hWnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        ApplyMenuTheme();

        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;

        try
        {
            AppendMenu(menu, MF_STRING, CMD_OPEN, "Open Noxygen");
            AppendMenu(menu, MF_STRING, CMD_MINIMIZE, "Minimize to Tray");
            AppendMenu(menu, MF_SEPARATOR, 0, null);
            AppendMenu(menu, MF_STRING, CMD_EXIT, "Exit");

            GetCursorPos(out POINT pt);

            uint cmd = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY, pt.X, pt.Y, _hwnd, IntPtr.Zero);
            PostMessage(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);

            if (cmd == CMD_OPEN)
            {
                _onOpen();
            }
            else if (cmd == CMD_MINIMIZE)
            {
                _onMinimizeToTray();
            }
            else if (cmd == CMD_EXIT)
            {
                _onExit();
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        var nid = new NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1
        };
        Shell_NotifyIcon(NIM_DELETE, ref nid);

        if (_oldWndProc != IntPtr.Zero)
        {
            SetWindowLongPtrRaw(_hwnd, -4, _oldWndProc);
        }

        if (_hIcon != IntPtr.Zero && _hIcon != SystemIcons.Application.Handle)
        {
            DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }
    }
}