using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using static CardCreator.Lang;
using static CardCreator.Ui;

namespace CardCreator;

// Kleine aufklappende Menüs, die Übersicht und Editor teilen
static class Menus
{
    // Kleines Menü neben dem angeklickten Teil
    public static VBoxContainer Flyout(Control root, Control at, out Action close)
    {
        var catcher = new Control { Theme = Style.Theme() };
        catcher.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        root.AddChild(catcher);
        close = catcher.QueueFree;
        catcher.GuiInput += input => { if (input is InputEventMouseButton { Pressed: true }) catcher.QueueFree(); };
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", Style.Panel());
        catcher.AddChild(panel);
        var box = new VBoxContainer();
        panel.AddChild(box);
        // Erst wenn die Größe feststeht, lässt sich das Menü im Bild halten
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(panel) || !panel.IsInsideTree()) return;
            var spot = at.GetGlobalRect();
            var wanted = new Vector2(spot.Position.X, spot.End.Y + 6);
            var room = root.Size - panel.Size - new Vector2(10, 10);
            if (wanted.Y > room.Y) wanted.Y = spot.Position.Y - panel.Size.Y - 6;
            panel.Position = new Vector2(Mathf.Clamp(wanted.X, 10, Mathf.Max(10, room.X)), Mathf.Clamp(wanted.Y, 10, Mathf.Max(10, room.Y)));
        }).CallDeferred();
        return box;
    }

    // Je Eintrag: Name ohne und mit Bildern, und was kopiert wird
    public static void Export(Control root, Control at, IReadOnlyList<(string Name, string WithPictures, IReadOnlyList<Def> Defs)> entries)
    {
        var box = Flyout(root, at, out var close);
        if (entries.Count == 0) { Note(box, T("Es gibt noch nichts zum Exportieren.", "There is nothing to export yet.")); return; }
        void Add(string name, IReadOnlyList<Def> defs, bool pictures) => Btn(box, name, () =>
        {
            close();
            var code = Share.Export(defs, pictures);
            DisplayServer.ClipboardSet(code);
            Note(Flyout(root, at, out _), T("Kopiert! Jetzt irgendwo einfügen, zum Beispiel in einen Chat.", "Copied! Now paste it anywhere, for example into a chat.")
                + "\n" + T($"Länge: {code.Length:N0} Zeichen", $"Length: {code.Length:N0} characters"));
        }).CustomMinimumSize = new Vector2(330, 0);
        foreach (var (name, withPictures, defs) in entries)
        {
            Add(name, defs, false);
            if (defs.Any(d => d.Image != "")) Add(withPictures, defs, true);
        }
        if (entries.Any(e => e.Defs.Any(d => d.Image != ""))) Note(box, T("Codes mit Bild sind viel länger und passen oft nicht in einen Chat.", "Codes with pictures are much longer and often don't fit into a chat."), 17);
    }

    public static void Import(Control root, Control at, string full)
    {
        var box = Flyout(root, at, out var close);
        List<Share.Entry>? found;
        try { found = Share.Read(DisplayServer.ClipboardGet()); }
        catch (FormatException e) { Note(box, e.Message); return; }
        if (found == null)
        {
            Note(box, T("In der Zwischenablage ist kein Code.\nKopiere einen (er beginnt mit CC1:) und klicke dann noch einmal hier.",
                "There is no code in the clipboard.\nCopy one (it starts with CC1:), then click here again."));
            return;
        }
        string Line(Share.Entry e) => (e.Def is RelicDef ? T("Relikt: ", "Relic: ") : T("Karte: ", "Card: ")) + e.OldTitle
            + (e.AddsPicture ? T(" (schon da, das Bild kommt dazu)", " (already there, the picture will be added)")
                : e.Existing != null ? T(" (schon da)", " (already there)")
                : e.Def.Title != e.OldTitle ? T($" (wird zu „{e.Def.Title}“)", $" (becomes “{e.Def.Title}”)") : "");
        Note(box, string.Join("\n", found.Take(12).Select(Line)) + (found.Count > 12 ? "\n" + T($"… und {found.Count - 12} weitere", $"… and {found.Count - 12} more") : ""));
        if (!Share.Fits(found)) { Note(box, full); return; }
        if (found.All(e => e.Existing != null && !e.AddsPicture)) return;
        Btn(box, T("Übernehmen", "Add"), () =>
        {
            close();
            Share.Import(found);
            // Die Übersicht zeigen, auf der das Erste davon steht
            var first = found.FirstOrDefault(e => e.Existing == null) ?? found[0];
            var def = first.Existing ?? first.Def;
            Library<CardDef>.Reset();
            Library<RelicDef>.Reset();
            if (def is RelicDef) Library<RelicDef>.Focus = def.Slot; else Library<CardDef>.Focus = def.Slot;
            Callable.From(() => Open(def is RelicDef)).CallDeferred();
        });
    }

    public static void Note(Node box, string text, int size = 20)
    {
        var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(440, 0) };
        label.AddThemeFontSizeOverride("font_size", size);
        box.AddChild(label);
    }
}
