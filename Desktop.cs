using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

// A module on the desktop: under all other windows, dragged by any place that is not a control.
public static class Desktop
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string type, string title);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr window, int index, int value);

    // Zero while Explorer is restarting.
    public static IntPtr Handle { get { return FindWindow("Progman", null); } }

    public static Window Pin(Module module, Window panel, Action<Point> moved)
    {
        var host = new StackPanel();
        host.Children.Add(module.Box);
        var pin = new Window
        {
            Title = "OCP " + module.Name, Content = host, Resources = panel.Resources,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Background = Brushes.Transparent,
            ShowInTaskbar = false, ShowActivated = false, SizeToContent = SizeToContent.Height, UseLayoutRounding = true,
            FontFamily = panel.FontFamily, FontSize = panel.FontSize
        };
        pin.SetResourceReference(Control.ForegroundProperty, "Text");
        NameScope.SetNameScope(pin, NameScope.GetNameScope(panel)); // the bindings inside the module look for names
        // Owned by the desktop, otherwise "show desktop" (Win+D) covers it.
        new WindowInteropHelper(pin).Owner = Handle;
        pin.SourceInitialized += (s, e) =>
        {
            var source = (HwndSource)PresentationSource.FromVisual(pin);
            SetWindowLong(source.Handle, -20, GetWindowLong(source.Handle, -20) | 0x80); // tool window: not in Alt+Tab
            source.AddHook(KeepAtBottom);
        };

        var pressedAt = new Point();
        bool dragging = false;
        pin.PreviewMouseLeftButtonDown += (s, e) => pressedAt = e.GetPosition(pin);
        pin.PreviewMouseMove += (s, e) =>
        {
            var by = e.GetPosition(pin) - pressedAt;
            if (e.LeftButton != MouseButtonState.Pressed || Math.Abs(by.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(by.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            for (var part = e.OriginalSource as DependencyObject; part is Visual; part = VisualTreeHelper.GetParent(part)) if (part is Button || part is TextBoxBase || part is PasswordBox || part is ScrollBar) return;
            if (dragging) return;
            dragging = true;
            Mouse.Capture(null); // the title is a button too, and dragging is not clicking it; this raises another move, inside this one
            if (Mouse.LeftButton == MouseButtonState.Pressed) pin.DragMove(); // throws without the button
            dragging = false;
            moved(new Point(pin.Left, pin.Top));
        };
        return pin;
    }

    static IntPtr KeepAtBottom(IntPtr window, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message != 0x46) return IntPtr.Zero; // WM_WINDOWPOSCHANGING
        int flags = 2 * IntPtr.Size + 16;
        Marshal.WriteIntPtr(l, IntPtr.Size, (IntPtr)1); // HWND_BOTTOM
        Marshal.WriteInt32(l, flags, Marshal.ReadInt32(l, flags) & ~4); // SWP_NOZORDER
        return IntPtr.Zero;
    }
}
