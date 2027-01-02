using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using static CardCreator.Lang;

namespace CardCreator;

// Popup: ein Bild aus dem Spiel wählen. Gemerkt wird nur, von welcher Karte oder welchem Relikt es stammt.
static class Gallery
{
    record Entry(string Id, string Title, string Group, Func<Texture2D> Picture);

    public static void Open(Control parent, Def def, Action<string> chosen)
    {
        var relics = def is RelicDef;
        var picture = relics ? new Vector2(108, 108) : new Vector2(200, 152);
        var cell = relics ? new Vector2(151, 168) : new Vector2(216, 196);
        const int width = 1540, height = 720;
        var columns = (int)((width - 20) / cell.X);
        var (group, search) = ("", "");

        var shade = new ColorRect { Color = new Color(0, 0, 0, 0.8f) };
        shade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        parent.AddChild(shade);
        var center = new CenterContainer();
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        shade.AddChild(center);
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", Style.Panel());
        center.AddChild(panel);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 12);
        panel.AddChild(box);

        // Oben: Überschrift, Suche und ein Knopf je Charakter
        var bar = new HBoxContainer();
        bar.AddThemeConstantOverride("separation", 14);
        box.AddChild(bar);
        bar.AddChild(Style.Title(T("Bild aus dem Spiel", "Picture from the game")));
        var field = new LineEdit { PlaceholderText = T("Name suchen", "Search by name"), ClearButtonEnabled = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        bar.AddChild(field);
        var marks = new List<(Button Button, string Group)>();
        foreach (var character in ModelDb.AllCharacters)
        {
            var id = character.Id.Entry;
            var button = new Button
            {
                Icon = character.IconTexture, ExpandIcon = true, CustomMinimumSize = new Vector2(54, 54), FocusMode = Control.FocusModeEnum.None,
                TooltipText = character.Title.GetFormattedText(), MouseDefaultCursorShape = Control.CursorShape.PointingHand
            };
            foreach (var state in new[] { "normal", "hover", "pressed" }) button.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
            bar.AddChild(button);
            marks.Add((button, id));
        }

        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(width, height), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        box.AddChild(scroll);
        var grid = new GridContainer { Columns = columns, MouseFilter = Control.MouseFilterEnum.Pass };
        foreach (var gap in new[] { "h_separation", "v_separation" }) grid.AddThemeConstantOverride(gap, 0);
        scroll.AddChild(grid);
        var nothing = new Label { Text = T("Nichts gefunden", "Nothing found"), HorizontalAlignment = HorizontalAlignment.Center, Visible = false };
        box.AddChild(nothing);
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        box.AddChild(row);
        Ui.Btn(row, T("Abbrechen", "Cancel"), shade.QueueFree);

        var tiles = new List<(Entry Entry, Button Button, TextureRect Picture)>();
        foreach (var entry in (relics ? Relics() : Cards()).OrderBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase)) AddTile(entry);
        foreach (var (button, id) in marks) button.Pressed += () => { group = group == id ? "" : id; Refresh(); };
        field.TextChanged += text => { search = text.Trim(); Refresh(); };
        scroll.GetVScrollBar().ValueChanged += _ => Load();
        Refresh();
        field.GrabFocus();

        void AddTile(Entry entry)
        {
            var button = new Button
            {
                CustomMinimumSize = cell, FocusMode = Control.FocusModeEnum.None, MouseFilter = Control.MouseFilterEnum.Pass,
                MouseDefaultCursorShape = Control.CursorShape.PointingHand, TooltipText = entry.Title
            };
            StyleBoxFlat Box(Color edge, float back)
            {
                var style = new StyleBoxFlat { BgColor = new Color(1, 1, 1, back), BorderColor = edge };
                style.SetBorderWidthAll(3);
                style.SetCornerRadiusAll(8);
                return style;
            }
            var current = entry.Id == def.GameImage;
            button.AddThemeStyleboxOverride("normal", Box(current ? StsColors.gold : Colors.Transparent, 0));
            foreach (var state in new[] { "hover", "pressed" }) button.AddThemeStyleboxOverride(state, Box(StsColors.gold, 0.08f));
            var image = new TextureRect
            {
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                Position = new Vector2((cell.X - picture.X) / 2, 8), Size = picture, MouseFilter = Control.MouseFilterEnum.Ignore
            };
            button.AddChild(image);
            // Umbruch zuerst, sonst merkt sich Godot die ganze Textbreite als Mindestbreite
            var name = new Label
            {
                AutowrapMode = TextServer.AutowrapMode.WordSmart, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, MaxLinesVisible = relics ? 2 : 1, Text = entry.Title,
                HorizontalAlignment = HorizontalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore
            };
            name.AddThemeFontSizeOverride("font_size", 17);
            button.AddChild(name);
            name.Position = new Vector2(6, picture.Y + 10);
            name.Size = new Vector2(cell.X - 12, cell.Y - picture.Y - 12);
            button.Pressed += () => { chosen(entry.Id); shade.QueueFree(); };
            grid.AddChild(button);
            tiles.Add((entry, button, image));
        }

        void Refresh()
        {
            foreach (var (button, id) in marks) button.Modulate = group == id ? Colors.White : new Color(1, 1, 1, group == "" ? 0.75f : 0.35f);
            foreach (var (entry, button, _) in tiles)
                button.Visible = (group == "" || entry.Group == group) && entry.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase);
            nothing.Visible = tiles.All(t => !t.Button.Visible);
            scroll.ScrollVertical = 0;
            Load();
        }

        // Bilder erst laden, wenn sie ins Blickfeld kommen
        void Load()
        {
            var index = 0;
            foreach (var (entry, button, image) in tiles)
            {
                if (!button.Visible) continue;
                var y = index++ / columns * cell.Y;
                if (image.Texture != null || y + cell.Y * 2 < scroll.ScrollVertical || y > scroll.ScrollVertical + height + cell.Y) continue;
                try { image.Texture = entry.Picture(); }
                catch (Exception e) { Mod.Error(e); }
            }
        }
    }

    static IEnumerable<Entry> Cards() => ModelDb.AllCards.Where(c => c is not CustomCard && Pictures.Usable(c)).Distinct().Select(c => new Entry(c.Id.Entry, c.Title,
        ModelDb.AllCharacters.FirstOrDefault(x => x.CardPool.AllCardIds.Contains(c.Id))?.Id.Entry ?? "", () => c.Portrait));

    static IEnumerable<Entry> Relics() => ModelDb.AllRelics.Where(r => r is not CustomRelic && Pictures.Usable(r)).Distinct().Select(r => new Entry(r.Id.Entry, r.Title.GetFormattedText(),
        ModelDb.AllCharacters.FirstOrDefault(x => x.RelicPool.AllRelicIds.Contains(r.Id) || x.StartingRelics.Any(s => s.Id == r.Id))?.Id.Entry ?? "", () => r.Icon));
}
