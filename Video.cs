using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using Accessibility;

// The browser's own mini player (picture in picture), opened from outside: in Chromium browsers by pressing the media
// button in the toolbar and then the one in its bubble, through the accessibility interface that screen readers use.
// The buttons are found by their class and number, which are the same in every language.
// shortcut: these names are Chromium's own, look them up again (Inspect.exe) when a browser update breaks this.
public static class FlyingVideo
{
    public const string Command = "ocp:video"; // as a shortcut

    const string BrowserWindow = "Chrome_WidgetWin_1";
    const int Topmost = 8, Layered = 0x80000, ThickFrame = 0x40000;

    delegate bool EachWindow(IntPtr window, IntPtr data);
    [StructLayout(LayoutKind.Sequential)] struct Rectangle { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public Rectangle Monitor, Work; public int Flags; }

    [DllImport("user32.dll")] static extern bool EnumWindows(EachWindow each, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, int which);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rectangle rectangle);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, int flags);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr window, int color, byte alpha, int flags);
    [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr window, out int color, out byte alpha, out int flags);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr window, int message, IntPtr w, IntPtr l, int flags, int milliseconds, IntPtr result);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window, int otherwise);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr window, uint what, ref Guid type, [MarshalAs(UnmanagedType.Interface)] out object found);

    static IntPtr last; // looking into a window takes a moment, so remember which one it was

    // ---- Opening and closing ----

    // Takes up to a few seconds, not for the UI thread.
    static void Press(string action)
    {
        foreach (var browser in Windows().Where(w => GetWindow(w, 4) == IntPtr.Zero && !IsIconic(w)))
        {
            var media = MediaButton(browser);
            if (media == null) continue;
            var before = Windows();
            for (int press = 0; press < 2; press++) // the first press closes the bubble when it was open already
            {
                Press(browser, media);
                for (int wait = 0; wait < 20; wait++)
                {
                    Thread.Sleep(50);
                    foreach (var bubble in Windows().Except(before).Where(w => GetWindow(w, 4) == browser))
                    {
                        var button = VideoButton(bubble, action);
                        if (button == null) continue;
                        Press(bubble, button);
                        return;
                    }
                }
            }
        }
        throw new IOException(Lang.T("Oynayan video bulunamadı. Tarayıcıda videoyu başlat, tarayıcı penceresi simge durumunda olmasın."));
    }

    static AutomationElement Child(AutomationElement parent, string type)
    {
        return parent.FindFirst(TreeScope.Children, new PropertyCondition(AutomationElement.ClassNameProperty, type));
    }

    // First the toolbar, and only then inside it: searching the web page would slow it down for good.
    static AutomationElement MediaButton(IntPtr window)
    {
        try
        {
            var root = Child(AutomationElement.FromHandle(window), "BrowserRootView"); // other programs are made with Chromium too
            var toolbar = root == null ? null : root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "view_1000"));
            return toolbar == null ? null : toolbar.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ClassNameProperty, "MediaToolbarButtonView"));
        }
        catch (ElementNotAvailableException) { return null; } // closed just now
        catch (COMException) { return null; }
    }

    static AutomationElement VideoButton(IntPtr bubble, string action)
    {
        try
        {
            return AutomationElement.FromHandle(bubble).FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ClassNameProperty, "MediaActionButton"),
                new PropertyCondition(AutomationElement.IsEnabledProperty, true),
                new PropertyCondition(AutomationElement.AutomationIdProperty, action)));
        }
        catch (ElementNotAvailableException) { return null; }
        catch (COMException) { return null; }
    }

    static void Press(IntPtr window, AutomationElement button)
    {
        object pattern;
        if (button.TryGetCurrentPattern(InvokePattern.Pattern, out pattern)) { ((InvokePattern)pattern).Invoke(); return; }
        // The media button in the toolbar can only be pressed the older way, which finds things by their place.
        var place = button.Current.BoundingRectangle;
        var type = typeof(IAccessible).GUID;
        object found;
        AccessibleObjectFromWindow(window, 0xFFFFFFFC, ref type, out found);
        var part = found as IAccessible;
        object child = 0;
        while (part != null)
        {
            var hit = part.accHitTest((int)(place.X + place.Width / 2), (int)(place.Y + place.Height / 2));
            if (hit is IAccessible && hit != part) { part = (IAccessible)hit; continue; }
            child = hit is int ? hit : 0;
            break;
        }
        if (part != null) part.accDoDefaultAction(child);
    }

    // Opens or closes it; "opened" gets the new one.
    public static void Toggle(Action<IntPtr> opened)
    {
        bool closing = Find() != IntPtr.Zero;
        try { Press(closing ? "view_11" : "view_10"); } // media actions of Chromium: leave and enter picture in picture
        catch (IOException)
        {
            if (!closing) throw;
            SendMessageTimeout(last, 0x10, IntPtr.Zero, IntPtr.Zero, 2, 2000, IntPtr.Zero); // WM_CLOSE, as when the browser is minimized. This pauses the video.
        }
        if (closing) return;
        for (int wait = 0; wait < 60 && Find() == IntPtr.Zero; wait++) Thread.Sleep(50);
        var window = Find();
        if (window == IntPtr.Zero) throw new IOException(Lang.T("Tarayıcı mini oynatıcıyı açmadı."));
        opened(window);
    }

    // ---- The flying window ----

    // Zero when no video is flying. Also finds one that was opened in the browser itself.
    public static IntPtr Find()
    {
        if (last != IntPtr.Zero && IsWindow(last) && IsWindowVisible(last)) return last;
        return last = Windows().FirstOrDefault(w => (GetWindowLong(w, -20) & Topmost) != 0 && (GetWindowLong(w, -16) & ThickFrame) != 0 && GetWindow(w, 4) == IntPtr.Zero && IsPlayer(w));
    }

    static bool IsPlayer(IntPtr window)
    {
        try
        {
            var part = Child(AutomationElement.FromHandle(window), "RootView");
            if (part != null) part = Child(part, "NonClientView");
            return part != null && Child(part, "OverlayWindowFrameView") != null;
        }
        catch (ElementNotAvailableException) { return false; }
        catch (COMException) { return false; }
    }

    static List<IntPtr> Windows()
    {
        var found = new List<IntPtr>();
        var name = new StringBuilder(64);
        EnumWindows((window, data) =>
        {
            if (IsWindowVisible(window) && GetClassName(window, name, name.Capacity) > 0 && name.ToString() == BrowserWindow) found.Add(window);
            return true;
        }, IntPtr.Zero);
        return found; // the one in front first
    }

    static Int32Rect Bounds(IntPtr window)
    {
        Rectangle r;
        GetWindowRect(window, out r);
        return new Int32Rect(r.Left, r.Top, Math.Max(0, r.Right - r.Left), Math.Max(0, r.Bottom - r.Top));
    }

    static Int32Rect Screen(IntPtr window, bool withTaskbar)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
        GetMonitorInfo(MonitorFromWindow(window, 2), ref info);
        var part = withTaskbar ? info.Monitor : info.Work;
        return new Int32Rect(part.Left, part.Top, part.Right - part.Left, part.Bottom - part.Top);
    }

    // Percent of the width of the screen it is on.
    public static int Size(IntPtr window) { return (int)Math.Round(100.0 * Bounds(window).Width / Screen(window, true).Width); }

    public static void Resize(IntPtr window, int percent)
    {
        var now = Bounds(window);
        if (now.Width == 0) return;
        Put(window, Resized(now, Screen(window, true), percent));
    }

    // Grows away from the corner of the screen that it is nearest to, up to the whole screen.
    public static Int32Rect Resized(Int32Rect now, Int32Rect screen, int percent)
    {
        double by = Math.Min((double)screen.Width * percent / 100 / now.Width, (double)screen.Height / now.Height);
        int width = (int)Math.Round(now.Width * by), height = (int)Math.Round(now.Height * by);
        bool right = now.X + now.Width / 2 > screen.X + screen.Width / 2, bottom = now.Y + now.Height / 2 > screen.Y + screen.Height / 2;
        return Inside(new Int32Rect(right ? now.X + now.Width - width : now.X, bottom ? now.Y + now.Height - height : now.Y, width, height), screen);
    }

    // 0 to 3: top left, top right, bottom left, bottom right.
    public static void Corner(IntPtr window, int corner) { Put(window, Cornered(Bounds(window), Room(window), corner)); }

    // The corner it is in now, -1 when the user has moved it away.
    public static int CornerOf(IntPtr window)
    {
        var now = Bounds(window);
        var room = Room(window);
        for (int corner = 0; corner < 4; corner++)
        {
            var there = Cornered(now, room, corner);
            if (Math.Abs(there.X - now.X) < 4 && Math.Abs(there.Y - now.Y) < 4) return corner;
        }
        return -1;
    }

    // Over the taskbar only when it does not fit otherwise.
    static Int32Rect Room(IntPtr window) { return Screen(window, Bounds(window).Height > Screen(window, false).Height); }

    public static string Place(IntPtr window) { return Bounds(window).X + ";" + Bounds(window).Y; }

    public static void MoveTo(IntPtr window, string place)
    {
        var parts = (place ?? "").Split(';');
        int x, y;
        if (parts.Length != 2 || !int.TryParse(parts[0], out x) || !int.TryParse(parts[1], out y)) return;
        var now = Bounds(window);
        Put(window, new Int32Rect(x, y, now.Width, now.Height));
        Put(window, Inside(Bounds(window), Screen(window, true))); // that monitor can be gone
    }

    static Int32Rect Inside(Int32Rect now, Int32Rect screen)
    {
        return new Int32Rect(Math.Max(screen.X, Math.Min(now.X, screen.X + screen.Width - now.Width)), Math.Max(screen.Y, Math.Min(now.Y, screen.Y + screen.Height - now.Height)), now.Width, now.Height);
    }

    public static Int32Rect Cornered(Int32Rect now, Int32Rect screen, int corner)
    {
        int x = Math.Min(12, Math.Max(0, screen.Width - now.Width)), y = Math.Min(12, Math.Max(0, screen.Height - now.Height));
        return new Int32Rect(corner % 2 == 0 ? screen.X + x : screen.X + screen.Width - now.Width - x, corner < 2 ? screen.Y + y : screen.Y + screen.Height - now.Height - y, now.Width, now.Height);
    }

    static void Put(IntPtr window, Int32Rect place) { SetWindowPos(window, IntPtr.Zero, place.X, place.Y, place.Width, place.Height, 0x414); } // no z-order, no activation, and not asking the window, which would stop it at 80% of the screen

    public static int Opacity(IntPtr window)
    {
        int color, flags;
        byte alpha;
        return (GetWindowLong(window, -20) & Layered) != 0 && GetLayeredWindowAttributes(window, out color, out alpha, out flags) && (flags & 2) != 0 ? (int)Math.Round(alpha / 2.55) : 100;
    }

    public static void Fade(IntPtr window, int percent)
    {
        SetWindowLong(window, -20, GetWindowLong(window, -20) | Layered);
        SetLayeredWindowAttributes(window, 0, (byte)Math.Round(percent * 2.55), 2);
    }
}
