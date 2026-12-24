using System.Runtime.InteropServices;
using System.Text;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Workers;

/// <summary>Hides and shows only the Live Captions window of one process.</summary>
public sealed class EngineWindowControl : IEngineWindowControl
{
    private const string CaptionWindowClassName = "LiveCaptionsDesktopWindow";
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExAppWindow = 0x00040000;
    private const int SwMinimize = 6;
    private const int SwShowNoActivate = 4;

    private readonly object _sync = new();
    private IntPtr _hiddenWindow;
    private int _hiddenProcessId;
    private IntPtr _rememberedExtendedStyle;

    /// <inheritdoc/>
    public bool SetHidden(int processId, bool hidden)
    {
        try
        {
            lock (_sync)
            {
                return hidden ? Hide(processId) : Show(processId);
            }
        }
        catch
        {
            // Window handles can disappear while a native call is in progress.
            // A failed or interrupted change is reported as false, never thrown.
            return false;
        }
    }

    private bool Hide(int processId)
    {
        if (processId <= 0)
        {
            return false;
        }

        if (_hiddenWindow != IntPtr.Zero)
        {
            // A repeated hide must not replace the style saved by the first
            // hide. Recheck the identity before using the saved handle.
            return _hiddenProcessId == processId &&
                   IsCaptionWindow(_hiddenWindow, processId) &&
                   Minimize(_hiddenWindow);
        }

        IntPtr window = FindCaptionWindow(processId);
        if (window == IntPtr.Zero || !TryGetExtendedStyle(window, out IntPtr originalStyle))
        {
            return false;
        }

        IntPtr hiddenStyle = new((originalStyle.ToInt64() | WsExToolWindow) & ~WsExAppWindow);
        if (!TrySetExtendedStyle(window, hiddenStyle))
        {
            return false;
        }

        // Save the original style before changing the window. In particular,
        // a second hide takes the branch above and keeps this value.
        _hiddenWindow = window;
        _hiddenProcessId = processId;
        _rememberedExtendedStyle = originalStyle;
        return Minimize(window);
    }

    private bool Show(int processId)
    {
        if (_hiddenWindow == IntPtr.Zero)
        {
            // There is no saved style to restore and no window to change.
            return true;
        }

        if (_hiddenProcessId != processId || !IsCaptionWindow(_hiddenWindow, processId))
        {
            // Never use a saved handle for a different process, or after its
            // identity has changed.
            return false;
        }

        if (!TrySetExtendedStyle(_hiddenWindow, _rememberedExtendedStyle) ||
            !ShowWithoutActivating(_hiddenWindow))
        {
            return false;
        }

        _hiddenWindow = IntPtr.Zero;
        _hiddenProcessId = 0;
        _rememberedExtendedStyle = IntPtr.Zero;
        return true;
    }

    private static IntPtr FindCaptionWindow(int processId)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindowsProc callback = (window, _) =>
        {
            try
            {
                if (!IsCaptionWindow(window, processId))
                {
                    return true;
                }

                found = window;
                return false;
            }
            catch
            {
                // An inaccessible window is simply not a match. Continue the
                // read-only enumeration and let SetHidden report no match.
                return true;
            }
        };

        _ = EnumWindows(callback, IntPtr.Zero);
        return found;
    }

    private static bool IsCaptionWindow(IntPtr window, int processId)
    {
        if (window == IntPtr.Zero || processId <= 0)
        {
            return false;
        }

        var className = new StringBuilder(256);
        if (GetClassNameW(window, className, className.Capacity) == 0 ||
            !string.Equals(className.ToString(), CaptionWindowClassName, StringComparison.Ordinal))
        {
            return false;
        }

        GetWindowThreadProcessId(window, out uint actualProcessId);
        return actualProcessId == (uint)processId;
    }

    private static bool Minimize(IntPtr window)
    {
        // ShowWindow's return value says whether it was previously visible,
        // not whether the requested change succeeded.
        _ = ShowWindow(window, SwMinimize);
        return IsIconic(window);
    }

    private static bool ShowWithoutActivating(IntPtr window)
    {
        _ = ShowWindow(window, SwShowNoActivate);
        return IsWindowVisible(window) && !IsIconic(window);
    }

    private static bool TryGetExtendedStyle(IntPtr window, out IntPtr style)
    {
        Marshal.SetLastPInvokeError(0);
        style = GetWindowLongPtrW(window, GwlExStyle);
        return style != IntPtr.Zero || Marshal.GetLastPInvokeError() == 0;
    }

    private static bool TrySetExtendedStyle(IntPtr window, IntPtr style)
    {
        Marshal.SetLastPInvokeError(0);
        IntPtr previousStyle = SetWindowLongPtrW(window, GwlExStyle, style);
        return previousStyle != IntPtr.Zero || Marshal.GetLastPInvokeError() == 0;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetClassNameW(
        IntPtr hWnd,
        StringBuilder lpClassName,
        int nMaxCount);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);
}
