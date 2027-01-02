using System;
using Godot;
using MegaCrit.Sts2.Core.Helpers;

namespace CardCreator;

// Schriften, Farben und Flächen des Spiels für unsere eigenen Bedienelemente
static class Style
{
    static T? Load<T>(string path) where T : class
    {
        try
        {
            if (ResourceLoader.Load(path) is T resource) return resource;
            GD.PrintErr("[CardCreator] missing: " + path);
        }
        catch (Exception e) { GD.PrintErr($"[CardCreator] {path}: {e}"); }
        return null;
    }

    static StyleBox Plate(Texture2D? texture, float brightness)
    {
        StyleBox box = texture != null
            ? new StyleBoxTexture { Texture = texture, ModulateColor = new Color(brightness, brightness, brightness) }
            : new StyleBoxFlat { BgColor = new Color(0.25f, 0.55f, 0.57f) * brightness };
        box.ContentMarginLeft = box.ContentMarginRight = 16;
        box.ContentMarginTop = box.ContentMarginBottom = 7;
        return box;
    }

    public static Theme Theme()
    {
        var theme = new Theme { DefaultFontSize = 22 };
        if (Load<Font>("res://themes/kreon_regular_glyph_space_one.tres") is { } regular) theme.DefaultFont = regular;
        if (Load<Font>("res://themes/kreon_bold_glyph_space_one.tres") is { } bold) theme.SetFont("font", "Button", bold);

        // Dieselbe Platte wie bei den Sortierknöpfen der Kartenbibliothek
        var plate = Load<Texture2D>("res://images/ui/reward_screen/reward_item_button.png");
        theme.SetStylebox("normal", "Button", Plate(plate, 0.6f));
        theme.SetStylebox("hover", "Button", Plate(plate, 0.85f));
        theme.SetStylebox("pressed", "Button", Plate(plate, 1.1f));
        theme.SetStylebox("hover_pressed", "Button", Plate(plate, 1.2f));
        theme.SetStylebox("disabled", "Button", Plate(plate, 0.35f));
        theme.SetStylebox("focus", "Button", new StyleBoxEmpty());
        foreach (var name in new[] { "font_color", "font_focus_color" })
            theme.SetColor(name, "Button", StsColors.cream);
        foreach (var name in new[] { "font_hover_color", "font_pressed_color", "font_hover_pressed_color" })
            theme.SetColor(name, "Button", StsColors.gold);
        theme.SetColor("font_outline_color", "Button", new Color(0, 0, 0, 0.5f));
        theme.SetConstant("outline_size", "Button", 8);
        theme.SetColor("font_color", "Label", StsColors.cream);
        foreach (var type in new[] { "TextEdit", "LineEdit" })
        {
            var field = new StyleBoxFlat { BgColor = new Color(0.07f, 0.1f, 0.115f), BorderColor = new Color(0.2346f, 0.326f, 0.34f) };
            field.SetBorderWidthAll(2);
            field.SetCornerRadiusAll(6);
            field.SetContentMarginAll(10);
            var active = (StyleBoxFlat)field.Duplicate();
            active.BorderColor = StsColors.gold;
            active.DrawCenter = false;
            theme.SetStylebox("normal", type, field);
            theme.SetStylebox("focus", type, active);
            theme.SetColor("font_color", type, StsColors.cream);
        }
        return theme;
    }

    // Weniger Rand, damit zwei Knöpfe nebeneinander in die Filterleiste passen
    public static void Narrow(Button button)
    {
        var plate = Load<Texture2D>("res://images/ui/reward_screen/reward_item_button.png");
        foreach (var (state, brightness) in new[] { ("normal", 0.6f), ("hover", 0.85f), ("pressed", 1.1f) })
        {
            var box = Plate(plate, brightness);
            box.ContentMarginLeft = box.ContentMarginRight = 4;
            button.AddThemeStyleboxOverride(state, box);
        }
    }

    // Fläche wie die Seitenleiste der Kartenbibliothek
    public static StyleBoxFlat Sidebar()
    {
        var box = new StyleBoxFlat
        {
            BgColor = new Color(0.182f, 0.2604f, 0.28f, 0.5f),
            BorderColor = new Color(0.2346f, 0.326f, 0.34f),
            BorderWidthRight = 4
        };
        box.SetContentMarginAll(16);
        return box;
    }

    // Undurchsichtige Fläche für Menüs und Popups
    public static StyleBoxFlat Panel()
    {
        var box = new StyleBoxFlat { BgColor = new Color(0.12f, 0.17f, 0.19f), BorderColor = new Color(0.35f, 0.48f, 0.5f) };
        box.SetBorderWidthAll(3);
        box.SetCornerRadiusAll(10);
        box.SetContentMarginAll(20);
        return box;
    }

    static readonly Color TrayColor = new(0.055f, 0.085f, 0.1f);

    // Kasten für die Bausteine
    public static StyleBoxFlat Tray()
    {
        var box = new StyleBoxFlat { BgColor = TrayColor };
        box.SetCornerRadiusAll(8);
        box.SetContentMarginAll(12);
        return box;
    }

    // Kategorie: nur Text, die gewählte geht mit goldener Kante in den Kasten über
    public static void Tab(Button button)
    {
        StyleBoxFlat Box(Color back, Color edge)
        {
            var box = new StyleBoxFlat { BgColor = back, BorderColor = edge, BorderWidthLeft = 4, CornerRadiusTopLeft = 6, CornerRadiusBottomLeft = 6 };
            (box.ContentMarginLeft, box.ContentMarginRight, box.ContentMarginTop, box.ContentMarginBottom) = (14, 16, 7, 7);
            return box;
        }
        button.AddThemeStyleboxOverride("normal", Box(Colors.Transparent, Colors.Transparent));
        button.AddThemeStyleboxOverride("hover", Box(new Color(1, 1, 1, 0.07f), Colors.Transparent));
        foreach (var state in new[] { "pressed", "hover_pressed" }) button.AddThemeStyleboxOverride(state, Box(TrayColor, StsColors.gold));
        button.AddThemeColorOverride("font_color", new Color(StsColors.cream, 0.75f));
        button.AddThemeColorOverride("font_hover_color", StsColors.cream);
        button.AddThemeFontSizeOverride("font_size", 19);
        button.Alignment = HorizontalAlignment.Left;
        button.FocusMode = Control.FocusModeEnum.None;
    }

    // Baustein: flaches Kärtchen mit dünnem Rand
    public static void Chip(Button button)
    {
        StyleBoxFlat Box(Color back, Color edge)
        {
            var box = new StyleBoxFlat { BgColor = back, BorderColor = edge };
            box.SetBorderWidthAll(1);
            box.SetCornerRadiusAll(6);
            (box.ContentMarginLeft, box.ContentMarginRight, box.ContentMarginTop, box.ContentMarginBottom) = (10, 10, 5, 5);
            return box;
        }
        button.AddThemeStyleboxOverride("normal", Box(new Color(0.15f, 0.21f, 0.23f), new Color(0.3f, 0.41f, 0.43f)));
        button.AddThemeStyleboxOverride("hover", Box(new Color(0.2f, 0.29f, 0.31f), StsColors.gold));
        button.AddThemeStyleboxOverride("pressed", Box(new Color(0.27f, 0.38f, 0.4f), StsColors.gold));
        if (Load<Font>("res://themes/kreon_regular_glyph_space_one.tres") is { } regular) button.AddThemeFontOverride("font", regular);
        button.AddThemeFontSizeOverride("font_size", 17);
    }

    public static Label Title(string text)
    {
        var label = new Label { Text = text };
        if (Load<Font>("res://themes/kreon_bold_glyph_space_one.tres") is { } bold) label.AddThemeFontOverride("font", bold);
        label.AddThemeFontSizeOverride("font_size", 30);
        label.AddThemeColorOverride("font_color", StsColors.gold);
        label.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.5f));
        label.AddThemeConstantOverride("outline_size", 12);
        return label;
    }

    // Der rote Papierkorb aus der Profilauswahl
    public static Button Trash()
    {
        var button = new Button { ExpandIcon = true, FocusMode = Control.FocusModeEnum.None };
        if (Load<Texture2D>("res://images/packed/main_menu/delete_button.png") is { } icon) button.Icon = icon;
        else button.Text = "×";
        foreach (var state in new[] { "normal", "hover", "pressed", "disabled", "hover_pressed" })
            button.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
        button.AddThemeColorOverride("icon_normal_color", new Color(0.85f, 0.85f, 0.85f));
        button.AddThemeColorOverride("icon_hover_color", new Color(1.2f, 1.2f, 1.2f));
        return button;
    }
}
