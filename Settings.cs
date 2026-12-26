using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

// The window where the panel is put together. Every change shows on the panel at once.
public class Settings
{
    static readonly string[,] Colors =
    {
        { "", Lang.T("Temanın rengi") }, { "378ADD", Lang.T("Mavi") }, { "1D9E75", Lang.T("Yeşil") }, { "7F77DD", Lang.T("Mor") }, { "D85A30", Lang.T("Turuncu") }, { "D4537E", Lang.T("Pembe") }, { "BA7517", Lang.T("Sarı") }
    };

    static readonly string[] ThemeParts = { Lang.T("Arka plan"), Lang.T("Kutular"), Lang.T("Yazı"), Lang.T("Vurgu") }; // in the order of Theme.Parts

    static readonly string[] Charts = { "ChartLine", "ChartBars", "ChartNone" }; // in the order of Module.Chart

    public readonly Window Window;
    readonly Modules modules;
    readonly Border board;
    readonly Tiles layout;
    readonly Action restyle;
    readonly Dictionary<Module, Grid> tiles = new Dictionary<Module, Grid>();
    readonly List<Module> all; // in a fixed order, for the list on the left
    Module selected;
    Point pressedAt;

    T Find<T>(string name) { return (T)Window.FindName(name); }

    public Settings(Modules modules, ResourceDictionary look, Action restyle)
    {
        this.modules = modules;
        this.restyle = restyle;
        Window = Lang.Load("Settings.xaml");
        Window.Resources = look;
        board = Find<Border>("Board");
        layout = Find<Tiles>("Layout");
        all = Modules.Defaults().Select(d => modules.All.Find(m => m.Id == d.Id)).ToList();
        selected = modules.All[0];

        Find<DockPanel>("Header").MouseLeftButtonDown += (s, e) => Window.DragMove();
        Find<Button>("Close").Click += (s, e) => Window.Hide();
        Window.KeyDown += (s, e) => { if (e.Key == Key.Escape) Window.Hide(); };
        Window.Closing += (s, e) => { e.Cancel = true; Window.Hide(); }; // Alt+F4; it is opened again later
        for (int i = 1; i <= Tiles.Most; i++)
        {
            int count = i;
            if (count > 1) Find<Button>("Columns" + count).Click += (s, e) => { modules.Columns = count; Save(); };
            Find<Button>("Span" + count).Click += (s, e) => { selected.Span = count; selected.Column = Tiles.Column(selected.Column, count, modules.Columns); Save(); };
        }
        foreach (Button button in Find<UniformGrid>("Themes").Children)
        {
            var mode = (string)button.Tag;
            button.Click += (s, e) => ChooseTheme(mode);
        }
        ShowTheme();
        ShowLanguages();
        Find<Button>("OnPanel").Click += (s, e) => { selected.Pinned = false; Save(); };
        Find<Button>("OnDesktop").Click += (s, e) => { selected.Pinned = selected.On = true; Save(); };
        for (int i = 0; i < Charts.Length; i++)
        {
            int chart = i;
            Find<Button>(Charts[i]).Click += (s, e) => { selected.Chart = chart; Save(); };
        }

        foreach (var module in all) tiles[module] = Tile(module);
        board.DragOver += (s, e) => { e.Effects = Dragged(e) == null ? DragDropEffects.None : DragDropEffects.Move; e.Handled = true; Preview(e); };
        board.Drop += (s, e) => { Preview(e); Save(); };
        // The tiles are as high as the modules on the panel, which fold and fill while this window is open.
        modules.Resized += () => { if (Window.IsVisible) ShowLayout(); };
        Window.SizeChanged += (s, e) => ShowLayout();
        Window.IsVisibleChanged += (s, e) => { if (Window.IsVisible) ShowLayout(); };
        Show();
    }

    // ---- Theme and language ----

    void ChooseTheme(string mode)
    {
        if (mode == Theme.Own) // starts as what is on the screen now
        {
            var now = Theme.Now();
            foreach (var part in Theme.Parts) if (Theme.Get(part) == null) Theme.Set(part, now[part]);
        }
        Theme.Mode = mode;
        ShowTheme();
    }

    void ShowTheme()
    {
        restyle();
        var mode = Theme.Mode;
        var modes = new[] { Theme.Windows, Theme.Light, Theme.Dark, Theme.Own };
        var buttons = Find<UniformGrid>("Themes").Children;
        for (int i = 0; i < modes.Length; i++) ((Button)buttons[i]).Tag = mode == modes[i] ? "selected" : null;
        var own = Find<StackPanel>("OwnColors");
        own.Children.Clear();
        if (mode != Theme.Own) return;
        for (int i = 0; i < Theme.Parts.Length; i++)
        {
            var part = Theme.Parts[i];
            var color = Theme.Now()[part];
            var swatch = new Button { Width = 48, Background = new SolidColorBrush(color), ToolTip = Lang.T("Rengi değiştir") };
            AutomationProperties.SetName(swatch, ThemeParts[i] + " #" + Theme.Hex(color));
            swatch.Click += (s, e) => PickColor(part, color);
            DockPanel.SetDock(swatch, Dock.Right);
            var row = new DockPanel { Margin = new Thickness(0, 0, -3, 6) };
            row.Children.Add(swatch);
            row.Children.Add(new TextBlock { Text = ThemeParts[i], VerticalAlignment = VerticalAlignment.Center });
            own.Children.Add(row);
        }
    }

    void PickColor(string part, Color now)
    {
        using (var dialog = new Forms.ColorDialog { FullOpen = true, Color = Drawing.Color.FromArgb(now.R, now.G, now.B) })
        {
            if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
            Theme.Set(part, Color.FromRgb(dialog.Color.R, dialog.Color.G, dialog.Color.B));
        }
        ShowTheme();
    }

    void ShowLanguages()
    {
        var buttons = Find<UniformGrid>("Languages");
        for (int i = -1; i < Lang.Codes.Length; i++)
        {
            var code = i < 0 ? "" : Lang.Codes[i];
            var button = new Button { Content = i < 0 ? "Windows" : Lang.Names[i], Margin = new Thickness(3, 0, 3, 6), Tag = Lang.Chosen == code ? "selected" : null, ToolTip = Lang.T("OCP bu dilde yeniden açılır") };
            button.Click += (s, e) =>
            {
                if (Lang.Chosen == code) return;
                Lang.Chosen = code;
                Update.RestartWith = "settings"; // back to this window
                Update.Restart = true;
                Application.Current.Shutdown();
            };
            buttons.Children.Add(button);
        }
    }

    // ---- Layout ----

    void Save()
    {
        modules.Save();
        Show();
    }

    static Module Dragged(DragEventArgs e) { return e.Data.GetData(typeof(Module)) as Module; }

    // The tiles already move while dragging; the panel follows when the module is dropped.
    void Preview(DragEventArgs e)
    {
        var module = Dragged(e);
        if (module == null) return;
        var at = e.GetPosition(board);
        var middles = tiles.Where(t => t.Key != module && t.Key.On && t.Value.IsVisible)
            .ToDictionary(t => t.Key, t => t.Value.TranslatePoint(new Point(0, t.Value.ActualHeight / 2), board).Y);
        int column = (int)(at.X / board.ActualWidth * modules.Columns);
        // A wide module hangs by its middle, or by its left column when it has none.
        Reorder(Modules.Move(modules.All, module, column - (Tiles.Span(module.Span, modules.Columns) - 1) / 2, at.Y, middles, modules.Columns));
        ShowLayout();
    }

    void Reorder(List<Module> order)
    {
        modules.All.Clear();
        modules.All.AddRange(order);
    }

    Grid Tile(Module module)
    {
        var tile = new Button { Content = Title(module), Margin = new Thickness(0), Cursor = Cursors.SizeAll };
        AutomationProperties.SetName(tile, module.Name);
        tile.Click += (s, e) => Select(module);
        tile.PreviewKeyDown += (s, e) =>
        {
            if (!(Keyboard.Modifiers == ModifierKeys.Control ? Step(module, e.Key) : Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && Grow(module, e.Key))) return;
            e.Handled = true;
            Save();
            tile.Focus();
        };
        MakeDraggable(tile, module);
        var whole = new Grid { Margin = new Thickness(6, 6, 0, 0) };
        whole.Children.Add(tile);
        foreach (var side in new[] { HorizontalAlignment.Left, HorizontalAlignment.Right }) whole.Children.Add(Handle(module, "Edge", side));
        var corner = Handle(module, "Grip", HorizontalAlignment.Right);
        corner.Cursor = module.Stretch.Count > 0 ? Cursors.SizeNWSE : Cursors.SizeWE;
        // In the colour of the text on the tile, which changes when it is selected.
        corner.SetBinding(Control.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { Source = tile });
        whole.Children.Add(corner);
        return whole;
    }

    // Pulling a side or the corner of a tile makes the module as many columns wide as it covers, and the corner also makes its graphs taller.
    Thumb Handle(Module module, string style, HorizontalAlignment side)
    {
        var handle = new Thumb { HorizontalAlignment = side };
        handle.SetResourceReference(FrameworkElement.StyleProperty, style);
        Point from = new Point();
        int span = 0, column = 0, parts = 0;
        double tall = 0, scale = 1;
        handle.DragStarted += (s, e) =>
        {
            from = Mouse.GetPosition(board);
            span = Tiles.Span(module.Span, modules.Columns);
            column = Tiles.Column(module.Column, span, modules.Columns);
            parts = style == "Grip" ? module.Stretch.Count(p => p.IsVisible) : 0;
            tall = module.Tall > 0 ? module.Tall : module.Stretch.Select(p => (double)p.Tag).FirstOrDefault();
            scale = Scale;
            selected = module;
        };
        handle.DragDelta += (s, e) =>
        {
            var by = Mouse.GetPosition(board) - from;
            int more = (int)Math.Round(by.X / (layout.ActualWidth / modules.Columns));
            int was = module.Span;
            if (side == HorizontalAlignment.Right) module.Span = Limit(span + more, module.Least, modules.Columns - column);
            else module.Span = Limit(span - more, module.Least, column + span);
            module.Column = side == HorizontalAlignment.Right ? column : column + span - module.Span;
            double before = module.Tall;
            if (parts > 0 && Math.Abs(by.Y) > 4) module.Tall = Modules.LimitTall(module, tall + by.Y / scale / parts);
            if (was == module.Span && before == module.Tall) return;
            modules.Show();
            ShowLayout();
        };
        handle.DragCompleted += (s, e) =>
        {
            if (e.Canceled) { module.Span = span; module.Column = column; }
            Save();
        };
        return handle;
    }

    static int Limit(int value, int least, int most) { return Math.Max(least, Math.Min(value, most)); }

    // How much lower the layout is than the panel: as much as it is narrower, or until all of it can be seen.
    double Scale { get { return Math.Min(layout.ActualWidth / Tiles.WidthOf(modules.Columns), modules.Height == 0 ? 1 : (board.ActualHeight - 20) / modules.Height); } }

    bool Grow(Module module, Key key)
    {
        if (key == Key.Left || key == Key.Right)
        {
            module.Span = Limit(Tiles.Span(module.Span, modules.Columns) + (key == Key.Left ? -1 : 1), module.Least, modules.Columns);
            module.Column = Tiles.Column(module.Column, module.Span, modules.Columns);
            return true;
        }
        if (key != Key.Up && key != Key.Down) return false;
        if (module.Stretch.Count == 0) return true;
        double tall = module.Tall > 0 ? module.Tall : (double)module.Stretch[0].Tag;
        module.Tall = Modules.LimitTall(module, tall + (key == Key.Up ? -10 : 10));
        return true;
    }

    // Moves by keyboard: up and down past the neighbour in the same columns, left and right to the next column.
    bool Step(Module module, Key key)
    {
        if (key == Key.Left || key == Key.Right)
        {
            module.Column = Tiles.Column(Tiles.Column(module.Column, module.Span, modules.Columns) + (key == Key.Left ? -1 : 1), module.Span, modules.Columns);
            return true;
        }
        if (key != Key.Up && key != Key.Down) return false;
        var order = modules.All;
        var near = order.Where(m => m.InPanel && Modules.Meet(m, module, modules.Columns)).ToList();
        int to = near.IndexOf(module) + (key == Key.Up ? -1 : 1);
        if (to < 0 || to >= near.Count) return true;
        int at = order.IndexOf(near[to]);
        order.Remove(module);
        order.Insert(at, module);
        return true;
    }

    void MakeDraggable(FrameworkElement handle, Module module)
    {
        handle.PreviewMouseLeftButtonDown += (s, e) => pressedAt = e.GetPosition(Window);
        handle.PreviewMouseMove += (s, e) =>
        {
            var moved = e.GetPosition(Window) - pressedAt;
            if (e.LeftButton != MouseButtonState.Pressed || Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var before = modules.All.ToList();
            int column = module.Column;
            bool on = module.On, pinned = module.Pinned;
            selected = module;
            if (DragDrop.DoDragDrop(handle, new DataObject(typeof(Module), module), DragDropEffects.Move) == DragDropEffects.None)
            {
                // Dropped outside the layout, or Esc.
                Reorder(before);
                module.Column = column;
                module.On = on;
                module.Pinned = pinned;
            }
            Show();
        };
    }

    DockPanel Title(Module module)
    {
        var title = new DockPanel();
        title.Children.Add(Icon(module.Icon, 8));
        title.Children.Add(new TextBlock { Text = module.Name, TextTrimming = TextTrimming.CharacterEllipsis });
        return title;
    }

    TextBlock Icon(string glyph, double gap)
    {
        var icon = new TextBlock { Text = glyph, Margin = new Thickness(0, 0, gap, 0) };
        icon.SetResourceReference(FrameworkElement.StyleProperty, "Icon");
        return icon;
    }

    void Select(Module module)
    {
        selected = module;
        Show();
    }

    void ShowLayout()
    {
        Modules.Arrange(layout, modules.All.Where(m => m.InPanel), m => tiles[m], modules.Columns);
        double scale = Scale;
        foreach (var tile in tiles)
        {
            ((Button)tile.Value.Children[0]).Tag = tile.Key == selected ? "selected" : null;
            tile.Value.Height = Math.Max(34, tile.Key.Box.ActualHeight * scale); // 0 before the panel has been open
        }
    }

    void Show()
    {
        ShowLayout();
        for (int i = 1; i <= Tiles.Most; i++)
        {
            if (i > 1) Mark("Columns" + i, modules.Columns == i);
            Mark("Span" + i, Tiles.Span(selected.Span, modules.Columns) == i);
            Find<Button>("Span" + i).IsEnabled = i >= selected.Least && i <= modules.Columns;
        }
        Find<TextBlock>("Selected").Text = selected.Name;
        Find<StackPanel>("LiveOptions").Visibility = selected.Live ? Visibility.Visible : Visibility.Collapsed;
        Find<StackPanel>("ChartOptions").Visibility = selected.HasGraphs ? Visibility.Visible : Visibility.Collapsed;
        Mark("OnPanel", !selected.Pinned);
        Mark("OnDesktop", selected.Pinned);
        for (int i = 0; i < Charts.Length; i++) Mark(Charts[i], selected.Chart == i);

        var list = Find<StackPanel>("List");
        list.Children.Clear();
        foreach (var each in all)
        {
            var module = each;
            var on = Switch(Lang.T("{0} modülü", module.Name), module.On, value => module.On = value);
            on.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(on, Dock.Right);
            var title = Title(module);
            if (module.Pinned)
            {
                var pin = Icon("\uE718", 0);
                pin.FontSize = 11;
                pin.Margin = new Thickness(6, 0, 0, 0);
                pin.ToolTip = Lang.T("Masaüstünde");
                AutomationProperties.SetName(pin, Lang.T("Masaüstünde"));
                DockPanel.SetDock(pin, Dock.Right);
                title.Children.Insert(1, pin);
            }
            var name = new Border { Child = title, Background = Brushes.Transparent, Padding = new Thickness(0, 7, 0, 7), Cursor = Cursors.SizeAll };
            name.MouseLeftButtonUp += (s, e) => Select(module);
            MakeDraggable(name, module);
            var row = new DockPanel();
            row.Children.Add(on);
            row.Children.Add(name);
            list.Children.Add(row);
        }

        var colors = Find<WrapPanel>("Colors");
        colors.Children.Clear();
        for (int i = 0; i < Colors.GetLength(0); i++)
        {
            string color = Colors[i, 0];
            var swatch = new Button { Width = 25, Margin = new Thickness(3, 0, 3, 6), ToolTip = Colors[i, 1] };
            AutomationProperties.SetName(swatch, Colors[i, 1] + (selected.Color == color ? ", " + Lang.T("seçili") : ""));
            if (color == "") swatch.SetResourceReference(Control.BackgroundProperty, "Accent");
            else swatch.Background = new SolidColorBrush(Modules.Parse(color));
            if (selected.Color == color)
            {
                var check = Icon("\uE73E", 0);
                if (color == "") check.SetResourceReference(TextBlock.ForegroundProperty, "OnAccent");
                else check.Foreground = new SolidColorBrush(Theme.TextOn(Modules.Parse(color)));
                swatch.Content = check;
            }
            swatch.Click += (s, e) => { selected.Color = color; Save(); };
            colors.Children.Add(swatch);
        }

        var items = Find<StackPanel>("Items");
        items.Children.Clear();
        foreach (var each in selected.Items)
        {
            var item = each;
            var box = Switch(item.Name, item.On, value => item.On = value);
            box.Content = new TextBlock { Text = item.Name, TextWrapping = TextWrapping.Wrap };
            box.Margin = new Thickness(0, 0, 0, 10);
            items.Children.Add(box);
        }
    }

    CheckBox Switch(string name, bool on, Action<bool> set)
    {
        var box = new CheckBox { IsChecked = on };
        AutomationProperties.SetName(box, name);
        RoutedEventHandler changed = (s, e) => { set(box.IsChecked == true); modules.Save(); ShowLayout(); };
        box.Checked += changed;
        box.Unchecked += changed;
        return box;
    }

    void Mark(string button, bool on) { Find<Button>(button).Tag = on ? "selected" : null; }
}
