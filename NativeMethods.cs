using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace BrowserDockBox;

public class WindowInfo
{
    public IntPtr Handle { get; set; }
    public string Title { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public int ProcessId { get; set; }

    public string DisplayName
    {
        get
        {
            string tag = ProcessName.ToLowerInvariant() switch
            {
                "msedge" => "[Edge]",
                "chrome" => "[Chrome]",
                "firefox" => "[Firefox]",
                "brave" => "[Brave]",
                "opera" => "[Opera]",
                _ => $"[{ProcessName}]"
            };
            return $"{tag} {Title}";
        }
    }

    public bool IsBrowser => ProcessName.ToLowerInvariant() is "msedge" or "chrome" or "firefox" or "brave" or "opera" or "vivaldi";
}

internal static class NativeMethods
{
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    public static readonly IntPtr HWND_TOP = IntPtr.Zero;
    public static readonly IntPtr HWND_BOTTOM = new(1);
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public static readonly IntPtr HWND_NOTOPMOST = new(-2);

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_SHOWWINDOW = 0x0040;

    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TOPMOST = 0x00000008;

    public const int SW_MAXIMIZE = 3;
    public const int SW_RESTORE = 9;
    public const int SW_SHOW = 5;
    public const int SW_SHOWNOACTIVATE = 4;

    public const int DWM_TNP_RECTDESTINATION = 0x00000001;
    public const int DWM_TNP_RECTSOURCE = 0x00000002;
    public const int DWM_TNP_OPACITY = 0x00000004;
    public const int DWM_TNP_VISIBLE = 0x00000008;
    public const int DWM_TNP_SOURCECLIENTAREAONLY = 0x00000010;

    public const int WM_HOTKEY = 0x0312;
    public const uint MOD_ALT = 0x0001;
    public const uint VK_Q = 0x51;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PSIZE
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DWM_THUMBNAIL_PROPERTIES
    {
        public int dwFlags;
        public RECT rcDestination;
        public RECT rcSource;
        public byte opacity;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fVisible;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fSourceClientAreaOnly;
    }

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    public static bool IsWindowTopmost(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero || !IsWindow(hWnd)) return false;
        long style = IntPtr.Size == 8
            ? GetWindowLongPtr64(hWnd, GWL_EXSTYLE).ToInt64()
            : GetWindowLong32(hWnd, GWL_EXSTYLE);
        return (style & WS_EX_TOPMOST) != 0;
    }

    public static void SetTopmost(IntPtr hWnd, bool topmost)
    {
        if (hWnd == IntPtr.Zero || !IsWindow(hWnd)) return;
        SetWindowPos(
            hWnd,
            topmost ? HWND_TOPMOST : HWND_NOTOPMOST,
            0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    [DllImport("user32.dll")]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("dwmapi.dll")]
    public static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);

    [DllImport("dwmapi.dll")]
    public static extern int DwmUnregisterThumbnail(IntPtr thumb);

    [DllImport("dwmapi.dll")]
    public static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out PSIZE size);

    [DllImport("dwmapi.dll")]
    public static extern int DwmUpdateThumbnailProperties(IntPtr hThumb, ref DWM_THUMBNAIL_PROPERTIES props);

    public static string GetTitle(IntPtr hWnd)
    {
        int len = GetWindowTextLength(hWnd);
        if (len <= 0) return "";
        var sb = new StringBuilder(len + 1);
        GetWindowText(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static List<WindowInfo> ListTopLevelWindows(IntPtr excludeSelf)
    {
        var results = new List<WindowInfo>();
        int selfPid = Environment.ProcessId;

        EnumWindows((hWnd, _) =>
        {
            if (hWnd == excludeSelf) return true;
            if (!IsWindowVisible(hWnd)) return true;

            string title = GetTitle(hWnd);
            if (string.IsNullOrWhiteSpace(title)) return true;

            GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == 0 || pid == selfPid) return true;

            string procName = "";
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                procName = proc.ProcessName;
            }
            catch
            {
                return true;
            }

            // Skip Windows shell noise
            if (procName.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase) ||
                procName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) && title == "Program Manager")
            {
                return true;
            }

            results.Add(new WindowInfo
            {
                Handle = hWnd,
                Title = title,
                ProcessName = procName,
                ProcessId = (int)pid
            });
            return true;
        }, IntPtr.Zero);

        // Sort browsers first (Edge, Chrome, etc.), then alphabetically
        results.Sort((a, b) =>
        {
            int brCmp = b.IsBrowser.CompareTo(a.IsBrowser);
            if (brCmp != 0) return brCmp;
            int pCmp = string.Compare(a.ProcessName, b.ProcessName, StringComparison.OrdinalIgnoreCase);
            if (pCmp != 0) return pCmp;
            return string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
        });

        return results;
    }

    public static void BringToFront(IntPtr hWnd, RECT? restoreRect = null, bool clearTopmost = true, bool restoreMaximized = false)
    {
        if (!IsWindow(hWnd)) return;

        if (IsIconic(hWnd))
        {
            ShowWindow(hWnd, SW_RESTORE);
        }

        if (restoreRect.HasValue)
        {
            var r = restoreRect.Value;
            int w = Math.Max(300, r.Width);
            int h = Math.Max(200, r.Height);
            SetWindowPos(hWnd, clearTopmost ? HWND_NOTOPMOST : HWND_TOP, r.Left, r.Top, w, h, SWP_SHOWWINDOW);
        }
        else if (clearTopmost)
        {
            SetWindowPos(hWnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        }

        if (restoreMaximized)
        {
            ShowWindow(hWnd, SW_MAXIMIZE);
        }

        SetWindowPos(hWnd, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        SetForegroundWindow(hWnd);
    }

    public static void MoveWindowKeepSize(IntPtr hWnd, int x, int y, bool topmost)
    {
        if (!IsWindow(hWnd)) return;

        if (IsIconic(hWnd) || IsZoomed(hWnd))
        {
            ShowWindow(hWnd, SW_RESTORE);
        }

        SetWindowPos(
            hWnd,
            topmost ? HWND_TOPMOST : HWND_NOTOPMOST,
            x, y, 0, 0,
            SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    public static void SendToBackground(IntPtr hWnd)
    {
        if (!IsWindow(hWnd)) return;

        // Important: Never minimize (SW_MINIMIZE) because games pause when minimized
        // and DWM thumbnail freezes when a window is minimized.
        if (IsIconic(hWnd))
        {
            ShowWindow(hWnd, SW_SHOWNOACTIVATE);
        }

        SetWindowPos(hWnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        SetWindowPos(hWnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public static void ShrinkAndDock(IntPtr hWnd, int x, int y, int w, int h, bool topmost)
    {
        if (!IsWindow(hWnd)) return;
        if (IsIconic(hWnd))
        {
            ShowWindow(hWnd, SW_SHOWNOACTIVATE);
        }
        SetWindowPos(hWnd, topmost ? HWND_TOPMOST : HWND_NOTOPMOST, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    public static void SetWindowBounds(IntPtr hWnd, int x, int y, int width, int height, bool maximized = false)
    {
        if (hWnd == IntPtr.Zero || !IsWindow(hWnd)) return;

        if (IsIconic(hWnd) || IsZoomed(hWnd))
        {
            ShowWindow(hWnd, SW_RESTORE);
        }

        if (width >= 200 && height >= 150)
        {
            SetWindowPos(hWnd, HWND_TOP, x, y, width, height, SWP_SHOWWINDOW | SWP_NOACTIVATE);
        }

        if (maximized)
        {
            ShowWindow(hWnd, SW_MAXIMIZE);
        }
    }

    public static string TryGetProcessExecutablePath(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.MainModule?.FileName ?? "";
        }
        catch
        {
            return "";
        }
    }
}
