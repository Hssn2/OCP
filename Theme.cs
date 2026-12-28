using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

// The colours of the panel: from Windows, light, dark, or the user's own.
public static class Theme
{
    public const string Windows = "windows", Light = "light", Dark = "dark", Own = "own";

    // What the user picks for a theme of their own; the other colours are mixed from these.
    public static readonly string[] Parts = { "Back", "Card", "Text", "Accent" };

    const string WindowsKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\", Key = Popup.OwnKey + @"\Theme"; // Mode, and the parts like "1D9E75"

    public static string Mode
    {
        get { return Registry.GetValue(Key, "Mode", null) as string ?? Windows; }
        set { Registry.SetValue(Key, "Mode", value); }
    }

    public static Color? Get(string part)
    {
        var saved = Registry.GetValue(Key, part, null) as string;
        try { return saved == null ? (Color?)null : Modules.Parse(saved); }
        catch (FormatException) { return null; }
    }

    public static void Set(string part, Color color) { Registry.SetValue(Key, part, Hex(color)); }

    public static string Hex(Color color) { return color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2"); }

    static bool LightTaskbar
    {
        get { return (Registry.GetValue(WindowsKey + @"CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) as int?) == 1; }
    }

    // The accent colour as chosen in Windows; on light it is darkened until it stands out from white (contrast 3:1).
    static Color WindowsAccent(bool light)
    {
        var bgr = Registry.GetValue(WindowsKey + "DWM", "AccentColor", null) as int?;
        var accent = bgr == null ? SystemParameters.WindowGlassColor
            : Color.FromRgb((byte)bgr.Value, (byte)(bgr.Value >> 8), (byte)(bgr.Value >> 16));
        while (light && 0.2126f * accent.ScR + 0.7152f * accent.ScG + 0.0722f * accent.ScB > 0.3f)
            accent = Color.FromRgb((byte)(accent.R * 0.96), (byte)(accent.G * 0.96), (byte)(accent.B * 0.96));
        return accent;
    }

    static bool IsLight(Color color) { return TextOn(color) == Colors.Black; }

    public static Color TextOn(Color back) { return back.R * 0.299 + back.G * 0.587 + back.B * 0.114 > 140 ? Colors.Black : Colors.White; }

    public static Dictionary<string, Color> Now()
    {
        var mode = Mode;
        if (mode != Own)
        {
            bool light = mode == Light || mode == Windows && LightTaskbar;
            return Standard(light, WindowsAccent(light));
        }
        var back = Get("Back") ?? Modules.Parse("202020");
        var start = Standard(IsLight(back), WindowsAccent(IsLight(back)));
        return Mixed(back, Get("Card") ?? start["Card"], Get("Text") ?? start["Text"], Get("Accent") ?? start["Accent"]);
    }

    public static Dictionary<string, Color> Standard(bool light, Color accent)
    {
        Func<string, string, Color> pick = (onLight, onDark) => Modules.Parse(light ? onLight : onDark);
        return new Dictionary<string, Color>
        {
            { "Accent", accent }, { "OnAccent", TextOn(accent) },
            { "Back", pick("F3F3F3", "202020") }, { "Card", pick("FFFFFF", "2B2B2B") }, { "CardLine", pick("E3E3E3", "2B2B2B") },
            { "Control", pick("F7F7F7", "383838") }, { "Knob", pick("FFFFFF", "3A3A3A") }, { "Line", pick("CCCCCC", "454545") },
            { "Track", pick("D2D2D2", "5A5A5A") }, { "Muted", pick("606060", "A6A6A6") }, { "Text", pick("1A1A1A", "F2F2F2") },
            { "Low", pick("C42B1C", "FF6B5E") }, { "Good", pick("0F7B0F", "6CCB5F") }, { "Warning", pick("9D5D00", "FFB454") }
        };
    }

    public static Dictionary<string, Color> Mixed(Color back, Color card, Color text, Color accent)
    {
        var all = Standard(IsLight(card), accent);
        Func<double, Color> towardsText = part => Color.FromRgb((byte)(card.R + (text.R - card.R) * part), (byte)(card.G + (text.G - card.G) * part), (byte)(card.B + (text.B - card.B) * part));
        all["Back"] = back;
        all["Card"] = card;
        all["Text"] = text;
        all["CardLine"] = all["Control"] = all["Knob"] = towardsText(0.07);
        all["Line"] = towardsText(0.16);
        all["Track"] = towardsText(0.25);
        all["Muted"] = towardsText(0.65);
        return all;
    }
}
