using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Markup;
using Microsoft.Win32;

// The languages. Everything is written in Turkish in the code and looked up in Languages.txt, one line per text.
public static class Lang
{
    // In the order of the columns of Languages.txt.
    public static readonly string[] Codes = { "tr", "en", "es", "zh", "de", "ru" };
    public static readonly string[] Names = { "Türkçe", "English", "Español", "中文", "Deutsch", "Русский" };

    public static string Code = "tr";
    static Dictionary<string, string> words = new Dictionary<string, string>();

    // The user's choice; "" follows Windows, and is English when Windows speaks something else.
    public static string Chosen
    {
        get { return Registry.GetValue(Popup.OwnKey, "Language", null) as string ?? ""; }
        set { Registry.SetValue(Popup.OwnKey, "Language", value); }
    }

    public static string For(string chosen, string windows)
    {
        return Codes.Contains(chosen) ? chosen : Codes.Contains(windows) ? windows : "en";
    }

    public static string OfWindows { get { return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName; } }

    public static void Use(string code)
    {
        Code = code;
        int column = Array.IndexOf(Codes, code);
        words = Lines().ToDictionary(line => line[0], line => line[column]);
    }

    public static List<string[]> Lines()
    {
        return Read("Languages.txt").Split('\n').Select(line => line.Trim()).Where(line => line != "" && line[0] != '#')
            .Select(line => line.Split('|').Select(text => text.Trim().Replace("\\n", "\n")).ToArray()).ToList();
    }

    public static string T(string turkish, params object[] values)
    {
        string text;
        if (!words.TryGetValue(turkish, out text)) text = turkish;
        return values.Length == 0 ? text : string.Format(text, values);
    }

    public static string Percent(object value)
    {
        return Code == "tr" ? "%" + value : Code == "en" || Code == "zh" ? value + "%" : value + " %";
    }

    static string Read(string resource)
    {
        using (var reader = new StreamReader(typeof(Lang).Assembly.GetManifestResourceStream(resource), Encoding.UTF8)) return reader.ReadToEnd();
    }

    public static readonly Regex InXaml = new Regex(@"\b(Text|Content|ToolTip|Title|AutomationProperties\.Name)=""([^""{]+)""");

    public static Window Load(string xaml)
    {
        return (Window)XamlReader.Parse(InXaml.Replace(Read(xaml), found => found.Groups[1].Value + "=\"" + SecurityElement.Escape(T(Plain(found.Groups[2].Value))) + "\""));
    }

    // Icons like "&#xE713;" stay as they are, because Escape writes the character itself.
    public static string Plain(string attribute) { return System.Net.WebUtility.HtmlDecode(attribute); }
}
