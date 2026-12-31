using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ResticDesktop.UI.Views;

/// <summary>
/// Lightweight Win32 notification-area (system tray) icon helper with zero WinForms dependency.
/// </summary>
public sealed class TrayIconHelper : IDisposable
{
    private const int WmTrayCallback = 0x8000 + 42;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;
    private const int NimAdd = 0x00000000;
    private const int NimModify = 0x00000001;
    private const int NimDelete = 0x00000002;
    private const int NifMessage = 0x00000001;
    private const int NifIcon = 0x00000002;
    private const int NifTip = 0x00000004;
    private const int NifInfo = 0x00000010;
    private const int NiifInfo = 0x00000001;
    private const int NiifError = 0x00000003;
    private const uint MfString = 0x00000000;
    private const uint MfSeparator = 0x00000800;
    private const uint TpmReturnCmd = 0x0100;
    private const uint TpmRightButton = 0x0002;
    private const uint CmdOpen = 1001;
    private const uint CmdQuit = 1002;

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(int dwMessage, ref NotifyIconData lpData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string lpszFile, int nIconIndex, out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIcons);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PointStruct lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private readonly Window _window;
    private readonly Action? _onQuitRequested;
    private readonly IntPtr _hwnd;
    private readonly HwndSource? _hwndSource;
    private IntPtr _iconHandle;
    private bool _added;
    private bool _disposed;

    public TrayIconHelper(Window window, Action? onQuitRequested = null)
    {
        _window = window;
        _onQuitRequested = onQuitRequested;
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.Handle;
        if (_hwnd == IntPtr.Zero) return;

        var exePath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exePath))
        {
            ExtractIconExW(exePath, 0, out IntPtr largeIcon, out IntPtr smallIcon, 1);
            if (largeIcon != IntPtr.Zero) DestroyIcon(largeIcon);
            _iconHandle = smallIcon;
        }

        if (_iconHandle == IntPtr.Zero) return;

        var nid = CreateBaseData();
        nid.uFlags = NifMessage | NifIcon | NifTip;
        nid.uCallbackMessage = WmTrayCallback;
        nid.hIcon = _iconHandle;
        nid.szTip = "Restic Desktop — Backup Console";

        _added = Shell_NotifyIconW(NimAdd, ref nid);
        if (_added)
        {
            _hwndSource = HwndSource.FromHwnd(_hwnd);
            _hwndSource?.AddHook(WndProc);
        }
    }

    public void ShowNotification(string title, string message, bool isError = false)
    {
        if (!_added || _disposed || _hwnd == IntPtr.Zero) return;

        var nid = CreateBaseData();
        nid.uFlags = NifInfo;
        nid.szInfoTitle = title.Length > 60 ? title[..60] : title;
        nid.szInfo = message.Length > 240 ? message[..240] : message;
        nid.dwInfoFlags = (uint)(isError ? NiifError : NiifInfo);
        Shell_NotifyIconW(NimModify, ref nid);
    }

    private NotifyIconData CreateBaseData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
        hWnd = _hwnd,
        uID = 1001
    };

    private void RestoreWindow()
    {
        _window.Dispatcher.BeginInvoke(() =>
        {
            _window.Show();
            if (_window.WindowState == WindowState.Minimized)
            {
                _window.WindowState = WindowState.Normal;
            }
            _window.Activate();
        });
    }

    private void ShowContextMenu()
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            AppendMenuW(menu, MfString, (UIntPtr)CmdOpen, "Open Restic Desktop");
            AppendMenuW(menu, MfSeparator, UIntPtr.Zero, null);
            AppendMenuW(menu, MfString, (UIntPtr)CmdQuit, "Quit");

            GetCursorPos(out var pt);
            SetForegroundWindow(_hwnd);
            uint cmd = TrackPopupMenuEx(menu, TpmReturnCmd | TpmRightButton, pt.X, pt.Y, _hwnd, IntPtr.Zero);
            if (cmd == CmdOpen)
            {
                RestoreWindow();
            }
            else if (cmd == CmdQuit)
            {
                _window.Dispatcher.BeginInvoke(() =>
                {
                    if (_onQuitRequested != null) _onQuitRequested();
                    else _window.Close();
                });
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmTrayCallback)
        {
            int evt = (int)lParam;
            if (evt == WmLButtonDblClk)
            {
                RestoreWindow();
                handled = true;
            }
            else if (evt == WmRButtonUp)
            {
                ShowContextMenu();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _hwndSource?.RemoveHook(WndProc);
        if (_added && _hwnd != IntPtr.Zero)
        {
            var nid = CreateBaseData();
            Shell_NotifyIconW(NimDelete, ref nid);
            _added = false;
        }
        if (_iconHandle != IntPtr.Zero)
        {
            DestroyIcon(_iconHandle);
            _iconHandle = IntPtr.Zero;
        }
    }
}
