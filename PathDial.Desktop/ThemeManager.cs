using System.Windows;
using System.Windows.Media;
using Wpf.Ui.Appearance;

namespace PathDial.Desktop;

internal static class ThemeManager
{
    internal const string Graphite = "graphite";
    internal const string Obsidian = "obsidian";
    internal const string Light = "light";

    internal static string Normalize(string? theme) => theme?.ToLowerInvariant() switch
    {
        Obsidian => Obsidian,
        Light => Light,
        _ => Graphite
    };

    internal static void Apply(string? theme)
    {
        var key = Normalize(theme);
        var isLight = key == Light;
        try
        {
            ApplicationThemeManager.Apply(isLight ? ApplicationTheme.Light : ApplicationTheme.Dark);
        }
        catch
        {
            // Headless or pre-window calls can safely proceed with resource updates.
        }

        var resources = Application.Current?.Resources;
        if (resources is null) return;

        var p = key switch
        {
            Obsidian => new Palette(
                Canvas: "#050608", Rail: "#17181C", Panel: "#1C1D22", Stroke: "#2C2E36",
                Field: "#24262D", Hover: "#2C2F38", Selected: "#152538",
                Ink: "#F3F4F8", Muted: "#8E93A0", Mint: "#0A84FF", Sky: "#7B8CFF", Warn: "#FF9F0A",
                PrimaryBg: "#0A84FF", PrimaryInk: "#FFFFFF",
                HeroStart: "#1C1E24", HeroMid: "#171D28", HeroEnd: "#132238", HeroBorder: "#29405E", HeroSub: "#949AA8",
                SparkFillTop: "#380A84FF", SparkFillBot: "#000A84FF",
                MintSoft: "#220A84FF", SkySoft: "#227B8CFF"),
            Light => new Palette(
                Canvas: "#F4F6F9", Rail: "#FFFFFF", Panel: "#FFFFFF", Stroke: "#E2E8F0",
                Field: "#EEF2F6", Hover: "#F1F5F9", Selected: "#EFF6FF",
                Ink: "#0F172A", Muted: "#64748B", Mint: "#2563EB", Sky: "#10B981", Warn: "#EA580C",
                PrimaryBg: "#2563EB", PrimaryInk: "#FFFFFF",
                HeroStart: "#FFFFFF", HeroMid: "#F8FAFF", HeroEnd: "#EFF6FF", HeroBorder: "#BFDBFE", HeroSub: "#475569",
                SparkFillTop: "#302563EB", SparkFillBot: "#002563EB",
                MintSoft: "#1A2563EB", SkySoft: "#1A10B981"),
            _ => new Palette(
                Canvas: "#111215", Rail: "#15171B", Panel: "#191B1F", Stroke: "#272B33",
                Field: "#22252B", Hover: "#262A32", Selected: "#142922",
                Ink: "#F5F7FA", Muted: "#8E94A0", Mint: "#34D399", Sky: "#A78BFA", Warn: "#F59E0B",
                PrimaryBg: "#34D399", PrimaryInk: "#091310",
                HeroStart: "#191C21", HeroMid: "#162120", HeroEnd: "#142923", HeroBorder: "#246652", HeroSub: "#9CA3AF",
                SparkFillTop: "#4034D399", SparkFillBot: "#0034D399",
                MintSoft: "#2234D399", SkySoft: "#22A78BFA")
        };

        var dict = new ResourceDictionary();
        SetBrush(dict, "Canvas", p.Canvas);
        SetBrush(dict, "Rail", p.Rail);
        SetBrush(dict, "Panel", p.Panel);
        SetBrush(dict, "Stroke", p.Stroke);
        SetBrush(dict, "Field", p.Field);
        SetBrush(dict, "Hover", p.Hover);
        SetBrush(dict, "Selected", p.Selected);
        SetBrush(dict, "Ink", p.Ink);
        SetBrush(dict, "Muted", p.Muted);
        SetBrush(dict, "Mint", p.Mint);
        SetBrush(dict, "Sky", p.Sky);
        SetBrush(dict, "Warn", p.Warn);
        SetBrush(dict, "PrimaryBg", p.PrimaryBg);
        SetBrush(dict, "PrimaryInk", p.PrimaryInk);
        SetBrush(dict, "HeroBorder", p.HeroBorder);
        SetBrush(dict, "HeroSub", p.HeroSub);
        SetBrush(dict, "MintSoft", p.MintSoft);
        SetBrush(dict, "SkySoft", p.SkySoft);

        // Translucent window tint lets Win11 Acrylic/Mica shine through while preserving legibility.
        SetBrush(dict, "WindowTint", (isLight ? "#A6" : key == Obsidian ? "#E6" : "#9E") + p.Canvas[1..]);
        dict["Ambient"] = Parse((isLight ? "#2A" : key == Obsidian ? "#30" : "#34") + p.Mint[1..]);
        dict["AccentGlow"] = Parse((isLight ? "#24" : key == Obsidian ? "#32" : "#38") + p.Sky[1..]);
        var glassEdge = Parse(isLight ? "#200C3763" : "#18FFFFFF");
        dict["GlassEdge"] = glassEdge;

        // Clean, deep translucent glass surfaces (no muddy gray top wash).
        SetBrush(dict, "GlassBase", isLight ? "#D2FFFFFF" : (key == Obsidian ? "#C2" : "#B4") + p.Panel[1..]);
        SetBrush(dict, "RailBase", isLight ? "#A8FFFFFF" : (key == Obsidian ? "#9E" : "#7A") + p.Rail[1..]);

        // Whisper-clean translucent active nav capsule (matching Android's Liquid Glass indicator).
        SetBrush(dict, "PillBase", isLight ? "#182563EB" : key == Obsidian ? "#16FFFFFF" : "#1AFFFFFF");
        SetBrush(dict, "PillEdge", isLight ? "#282563EB" : key == Obsidian ? "#1CFFFFFF" : "#22FFFFFF");

        // Restrained, desktop-native button tokens (no plastic gloss).
        SetBrush(dict, "AccentGlassBg", (isLight ? "#16" : key == Obsidian ? "#26" : "#1C") + p.Mint[1..]);
        SetBrush(dict, "AccentGlassHover", (isLight ? "#26" : key == Obsidian ? "#38" : "#2E") + p.Mint[1..]);
        SetBrush(dict, "AccentGlassEdge", (isLight ? "#36" : key == Obsidian ? "#64" : "#3C") + p.Mint[1..]);
        SetBrush(dict, "ButtonBg", isLight ? "#CCFFFFFF" : "#0EFFFFFF");
        SetBrush(dict, "ButtonHover", isLight ? "#F2FFFFFF" : "#1AFFFFFF");
        SetBrush(dict, "ButtonBorder", isLight ? "#1E0F172A" : "#18FFFFFF");
        SetBrush(dict, "ButtonHoverBorder", isLight ? "#320F172A" : "#2CFFFFFF");
        // Ensure WPF-UI TitleBar caption buttons always follow our theme ink.
        SetBrush(dict, "TextFillColorPrimaryBrush", p.Ink);
        SetBrush(dict, "TextFillColorSecondaryBrush", p.Muted);

        // Delicate opposing diagonal specular rim (restrained, never harsh).
        var glassRim = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        glassRim.GradientStops.Add(new GradientStop(Parse(isLight ? "#E6FFFFFF" : key == Obsidian ? "#34FFFFFF" : "#54FFFFFF"), 0));
        glassRim.GradientStops.Add(new GradientStop(glassEdge, 0.24));
        glassRim.GradientStops.Add(new GradientStop(glassEdge, 0.78));
        glassRim.GradientStops.Add(new GradientStop(Parse(isLight ? "#B8FFFFFF" : key == Obsidian ? "#22D8ECFF" : "#34ECF7FF"), 1));
        glassRim.Freeze();
        dict["GlassRim"] = glassRim;

        var hero = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0.7) };
        hero.GradientStops.Add(new GradientStop(Parse(p.HeroStart), 0));
        hero.GradientStops.Add(new GradientStop(Parse(p.HeroMid), 0.55));
        hero.GradientStops.Add(new GradientStop(Parse(p.HeroEnd), 1));
        hero.Freeze();
        dict["HeroBackground"] = hero;

        var sparkFill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        sparkFill.GradientStops.Add(new GradientStop(Parse(p.SparkFillTop), 0));
        sparkFill.GradientStops.Add(new GradientStop(Parse(p.SparkFillBot), 1));
        sparkFill.Freeze();
        dict["SparkFill"] = sparkFill;

        if (activeDict is not null) resources.MergedDictionaries.Remove(activeDict);
        activeDict = dict;
        resources.MergedDictionaries.Add(dict);
    }

    private static ResourceDictionary? activeDict;

    private static void SetBrush(ResourceDictionary resources, string key, string hex)
    {
        var brush = new SolidColorBrush(Parse(hex));
        brush.Freeze();
        resources[key] = brush;
    }

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private sealed record Palette(
        string Canvas, string Rail, string Panel, string Stroke,
        string Field, string Hover, string Selected,
        string Ink, string Muted, string Mint, string Sky, string Warn,
        string PrimaryBg, string PrimaryInk,
        string HeroStart, string HeroMid, string HeroEnd, string HeroBorder, string HeroSub,
        string SparkFillTop, string SparkFillBot, string MintSoft, string SkySoft);
}
