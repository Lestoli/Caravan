using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Dalamud.Game.Config;
using ECommons.DalamudServices;
using GameFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

namespace Caravan.Game;

/// <summary>
/// Quality-of-life for running many clients on one PC: each client places its own game window so that together
/// they tile the screen (a plain grid, one big main window with the rest around it, or the main window on one
/// monitor and the rest on another), names its window after its character, and can mute itself when it is not
/// the main one.
/// </summary>
public static class Screens
{
    public static readonly string[] Layouts =
    {
        "Grid that fills one monitor",
        "One big main window, the rest around it",
        "Main window fills one monitor, the rest in a grid on the next",
        "Grid spread across every monitor",
        "Grid that keeps each window 16:9 (may leave a gap)",
    };

    public readonly record struct Rect(int X, int Y, int W, int H);

    // ---- which rectangle each window gets ----

    /// <summary>Slot 0 is the main window. Every client computes the same list, so each just takes its own slot.</summary>
    public static List<Rect> Slots(int layout, int monitor, bool workArea, int count)
    {
        var screens = Monitors(workArea);
        var slots = new List<Rect>();
        if(screens.Count == 0 || count <= 0) return slots;
        var first = screens[Math.Clamp(monitor, 0, screens.Count - 1)];
        if(count == 1) { slots.Add(first); return slots; }
        switch(layout)
        {
            case 1:
                // Main takes the top-left; the others run down the right edge, then along the bottom.
                var k = 2;
                while(2 * k - 1 < count - 1) k++;
                int cw = first.W / k, ch = first.H / k;
                slots.Add(new Rect(first.X, first.Y, cw * (k - 1), ch * (k - 1)));
                for(var i = 0; i < k - 1; i++) slots.Add(new Rect(first.X + cw * (k - 1), first.Y + ch * i, first.W - cw * (k - 1), ch));
                for(var i = 0; i < k; i++) slots.Add(new Rect(first.X + cw * i, first.Y + ch * (k - 1), i == k - 1 ? first.W - cw * (k - 1) : cw, first.H - ch * (k - 1)));
                break;
            case 2 when screens.Count > 1:
                slots.Add(first);
                slots.AddRange(Grid(screens[(Math.Clamp(monitor, 0, screens.Count - 1) + 1) % screens.Count], count - 1));
                break;
            case 3 when screens.Count > 1:
                // Share the windows out evenly, monitor by monitor.
                var left = count;
                for(var i = 0; i < screens.Count; i++)
                {
                    var here = (int)Math.Ceiling(left / (double)(screens.Count - i));
                    slots.AddRange(Grid(screens[i], here));
                    left -= here;
                }
                break;
            default:
                slots.AddRange(Grid(first, count, layout == 4));
                break;
        }
        return slots;
    }

    /// <summary>Splits a rectangle into at least <paramref name="n"/> cells, as close to 16:9 each as possible.</summary>
    private static List<Rect> Grid(Rect area, int n, bool keepShape = false)
    {
        var cells = new List<Rect>();
        if(n <= 0) return cells;
        int bestCols = 1;
        var bestScore = double.MaxValue;
        for(var cols = 1; cols <= n; cols++)
        {
            var rows = (int)Math.Ceiling(n / (double)cols);
            var aspect = (area.W / (double)cols) / (area.H / (double)rows);
            // Empty cells cost a lot unless the user asked to keep the windows' shape. On a tie, more columns wins.
            var score = Math.Abs(Math.Log(aspect / (16.0 / 9.0))) + (cols * rows - n) * (keepShape ? 0.05 : 1.0);
            if(score <= bestScore + 1e-9) { bestScore = score; bestCols = cols; }
        }
        var bestRows = (int)Math.Ceiling(n / (double)bestCols);
        for(var i = 0; i < n; i++)
        {
            int c = i % bestCols, r = i / bestCols;
            cells.Add(new Rect(area.X + area.W * c / bestCols, area.Y + area.H * r / bestRows,
                area.W * (c + 1) / bestCols - area.W * c / bestCols, area.H * (r + 1) / bestRows - area.H * r / bestRows));
        }
        return cells;
    }

    /// <summary>All monitors, left to right then top to bottom, so every client numbers them the same way.</summary>
    public static List<Rect> Monitors(bool workArea)
    {
        var list = new List<Rect>();
        EnumDisplayMonitors(nint.Zero, nint.Zero, (nint handle, nint _, ref RECT _, nint _) =>
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if(GetMonitorInfo(handle, ref info))
            {
                var r = workArea ? info.rcWork : info.rcMonitor;
                list.Add(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
            }
            return true;
        }, nint.Zero);
        return list.OrderBy(r => r.X).ThenBy(r => r.Y).ToList();
    }

    // ---- this client's own window ----

    /// <summary>The game's own window handle; falls back to asking Windows if the game has not filled it in yet.</summary>
    private static unsafe nint Window
    {
        get
        {
            var framework = GameFramework.Instance();
            if(framework != null && framework->GameWindow != null && framework->GameWindow->WindowHandle != nint.Zero)
                return framework->GameWindow->WindowHandle;
            return Process.GetCurrentProcess().MainWindowHandle;
        }
    }

    public static int ProcessId => Environment.ProcessId;

    /// <summary>What went wrong the last time this client's window was placed. Empty when it fits its slot.</summary>
    public static string Problem { get; private set; } = "";

    private static Rect asked;
    private static bool askedBorderless;

    /// <summary>
    /// The game refuses to make its window smaller than 1024x720, which is far bigger than one slot when eight
    /// clients share a monitor: the windows then overlap instead of tiling. Lowering the game's own limit lets a
    /// window shrink to its slot.
    /// </summary>
    private static unsafe void AllowSmallWindow()
    {
        try
        {
            var framework = GameFramework.Instance();
            if(framework == null || framework->GameWindow == null) return;
            var window = framework->GameWindow;
            if(window->MinWidth > 160) window->MinWidth = 160;
            if(window->MinHeight > 90) window->MinHeight = 90;
        }
        catch(Exception ex) { Svc.Log.Warning($"Caravan: could not lower the game's minimum window size: {ex.Message}"); }
    }

    /// <summary>True when the game is in full screen or borderless-windowed mode, where its window cannot be resized.</summary>
    public static bool NotWindowed
    {
        get
        {
            try { return Svc.GameConfig.TryGet(SystemConfigOption.ScreenMode, out uint mode) && mode != 0; }
            catch { return false; }
        }
    }

    /// <summary>Moves and resizes this client's window. Borderless removes the title bar and frame so windows meet edge to edge.</summary>
    public static void Place(Rect r, bool borderless)
    {
        var h = Window;
        if(h == nint.Zero || r.W < 200 || r.H < 150) return;
        asked = r;
        askedBorderless = borderless;
        AllowSmallWindow();
        if(IsIconic(h) || IsZoomed(h)) ShowWindow(h, 9); // restore
        var style = GetWindowLongPtr(h, -16).ToInt64();
        const long frame = 0x00C00000 | 0x00040000 | 0x00080000 | 0x00020000 | 0x00010000; // caption, sizing frame, system menu, min and max boxes
        style = borderless ? style & ~frame : style | frame;
        SetWindowLongPtr(h, -16, new nint(style));
        SetWindowPos(h, nint.Zero, r.X, r.Y, r.W, r.H, 0x0004 | 0x0010 | 0x0020); // keep z-order, do not activate, frame changed
        Problem = Fits(h, out var got) ? "" : $"wanted {r.W}x{r.H} at {r.X},{r.Y} but the window is {got.W}x{got.H} at {got.X},{got.Y}"
            + (NotWindowed ? " (the game is not in Windowed mode)" : "");
    }

    /// <summary>Called a moment after <see cref="Place"/>: if the game moved or resized its window again, put it back once.</summary>
    public static void Check()
    {
        var h = Window;
        if(h == nint.Zero || asked.W == 0 || IsIconic(h)) return;
        if(Fits(h, out _)) { Problem = ""; return; }
        Place(asked, askedBorderless);
    }

    private static bool Fits(nint h, out Rect got)
    {
        got = default;
        if(!GetWindowRect(h, out var w)) return true; // cannot tell
        got = new Rect(w.Left, w.Top, w.Right - w.Left, w.Bottom - w.Top);
        return Math.Abs(got.W - asked.W) <= 4 && Math.Abs(got.H - asked.H) <= 4 && Math.Abs(got.X - asked.X) <= 4 && Math.Abs(got.Y - asked.Y) <= 4;
    }

    /// <summary>One line for the problem report: monitors, where this window is, and what the game allows.</summary>
    public static unsafe string Describe()
    {
        try
        {
            var h = Window;
            var where = h != nint.Zero && GetWindowRect(h, out var w) ? $"{w.Right - w.Left}x{w.Bottom - w.Top} at {w.Left},{w.Top}" : "unknown";
            var wanted = asked.W == 0 ? "not arranged" : $"{asked.W}x{asked.H} at {asked.X},{asked.Y}";
            var framework = GameFramework.Instance();
            var min = framework != null && framework->GameWindow != null ? $"{framework->GameWindow->MinWidth}x{framework->GameWindow->MinHeight}" : "unknown";
            var monitors = string.Join(", ", Monitors(false).Select(m => $"{m.W}x{m.H} at {m.X},{m.Y}"));
            return $"window {where}, wanted {wanted}, game minimum {min}, windowed {!NotWindowed}, minimised {h != nint.Zero && IsIconic(h)}, monitors: {monitors}";
        }
        catch(Exception ex) { return "unknown (" + ex.Message + ")"; }
    }

    public static void SetTitle(string title)
    {
        var h = Window;
        if(h != nint.Zero) SetWindowText(h, title);
    }

    /// <summary>Called on the client the user is clicking in, so Windows lets the other client come forward.</summary>
    public static void AllowFocus(int processId) => AllowSetForegroundWindow(processId);

    public static void Focus()
    {
        var h = Window;
        if(h == nint.Zero) return;
        if(IsIconic(h)) ShowWindow(h, 9);
        SetForegroundWindow(h);
    }

    /// <summary>True while this client's window is the one the user is typing and clicking in.</summary>
    public static bool Focused
    {
        get
        {
            var h = Window;
            return h != nint.Zero && GetForegroundWindow() == h;
        }
    }

    public static bool Minimised
    {
        get
        {
            var h = Window;
            return h != nint.Zero && IsIconic(h);
        }
    }

    /// <summary>Sends this client's window to the taskbar. "Show" or "Arrange all windows" brings it back.</summary>
    public static void Minimise()
    {
        var h = Window;
        if(h != nint.Zero && !IsIconic(h)) ShowWindow(h, 6);
    }

    /// <summary>Mute this client (for the ones that are not the main window), and undo the old 30 fps limit.</summary>
    /// <remarks>null = leave that setting alone.</remarks>
    public static void Quiet(bool? mute, bool? slow)
    {
        try
        {
            if(mute != null) Svc.GameConfig.Set(SystemConfigOption.IsSndMaster, mute.Value);
            if(slow != null) Svc.GameConfig.Set(SystemConfigOption.Fps, slow.Value ? 3u : 0u); // 3 = 30 fps, 0 = no limit
        }
        catch(Exception ex) { Svc.Log.Warning($"Caravan: could not change sound or frame rate: {ex.Message}"); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }
    private delegate bool MonitorEnumProc(nint monitor, nint hdc, ref RECT rect, nint data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc callback, nint data);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(nint monitor, ref MONITORINFO info);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out RECT rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowText(nint hwnd, string text);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
}
