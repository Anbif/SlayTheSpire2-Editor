using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using static CardCreator.Lang;
using static CardCreator.Ui;

namespace CardCreator;

class RelicEditor : Workbench<RelicDef>
{
    const float Zoom = 0.9f;

    // Teile der Reliktansicht des Spiels
    Control? _view;
    MegaLabel _name = null!, _rarityLabel = null!;
    MegaRichTextLabel _description = null!;
    TextureRect _image = null!;
    ShaderMaterial? _frame;
    Button _pool = null!, _ancients = null!, _start = null!, _shape = null!;

    protected override Shelf<RelicDef> Shelf => Store.RelicShelf;
    protected override bool Relics => true;
    protected override Vector2 AreaSize => new(700, 800);
    protected override float RightWidth => 610;
    protected override (string, string, string, string, string, string, string, string, string) Words => (
        T("Neues Relikt", "New relic"), T("Erstes Relikt bauen", "Build your first relic"),
        T("Relikt löschen", "Delete relic"), T("Relikt löschen?", "Delete relic?"),
        T("Klicke auf einen Teil des Relikts, um ihn zu ändern", "Click any part of the relic to change it"),
        T($"Mehr als {Slots.Max} Relikte sind nicht möglich", $"You can't have more than {Slots.Max} relics"),
        T("Zum Beispiel:\nBeim Aufheben: Wähle bis zu 2 Karten aus 5.\nNach jedem Kampf: Heile 3 TP.",
            "For example:\nUpon pickup: Choose up to 2 cards from 5.\nAfter each combat: Heal 3 HP."),
        T("Eigener Relikttext (leer lassen für den automatischen)", "Own relic text (leave empty for the automatic one)"),
        T("Schreibe frei oder klicke unten auf Bausteine. Ohne Auslöser wirkt es beim Aufheben.",
            "Type freely or click the blocks below. Without a trigger it happens upon pickup."));

    static readonly RelicRarity[] Rarities =
        { RelicRarity.Common, RelicRarity.Uncommon, RelicRarity.Rare, RelicRarity.Shop, RelicRarity.Ancient, RelicRarity.Event };
    static string RarityName(RelicRarity rarity) =>
        new LocString("gameplay_ui", "RELIC_RARITY." + rarity.ToString().ToUpperInvariant()).GetFormattedText();

    // Nur diese findet man zufällig, die anderen kommen von Ahnen, Startausrüstung oder Effekten
    static bool Random(RelicDef def) => def.Rarity is not (RelicRarity.Ancient or RelicRarity.Event);

    static List<(string Id, string Name)> Owners() => ModelDb.AllCharacters
        .Select(c => (c.CardPool.Id.Entry, c.Title.GetFormattedText()))
        .Prepend(("", T("Alle Charaktere", "All characters"))).ToList();

    static List<(string Id, string Name)> AncientNames() =>
        ModelDb.AllAncients.Select(a => (a.Id.Entry, a.Title.GetFormattedText())).ToList();

    protected override void BuildZones()
    {
        try { BuildView(); }
        catch (Exception e) { Mod.Error(e); _view = null; }

        // Maße der Reliktansicht, gemessen von ihrer Mitte
        PlaceTitle(-250, -392, 250, -330, Zoom);
        Zone(-250, -392, 250, -332, Zoom, T("Titel ändern", "Change title"), _ => EditTitle());
        Zone(-150, -328, 150, -288, Zoom, T("Seltenheit ändern", "Change rarity"), zone => Menu(zone,
            Rarities.Select(r => (RarityName(r), Current!.Rarity == r, (Action)(() => SetRarity(r))))));
        Zone(-130, -243, 130, 17, Zoom, T("Bild ändern", "Change picture"), _ => Crop.Open(Root, Current!, null, () => Edit(_ => { })));
        Zone(-270, 70, 270, 350, Zoom, T("Funktion bearbeiten", "Edit function"), _ => ScriptField.GrabFocus());

        _pool = Option(T("Welche Charaktere das Relikt bekommen können", "Which characters can get this relic"), at =>
            Menu(at, (Random(Current!) ? Owners().Append(("-", T("Nirgends zufällig", "Never at random"))) : Owners())
                .Select(p => (p.Item2, Current!.Pool == p.Item1, (Action)(() => Edit(d => d.Pool = p.Item1))))));
        _ancients = Option(T("Welche Ahnen das Relikt als Belohnung anbieten", "Which Ancients offer this relic as a reward"), AncientMenu);
        _start = Option(T("Jeder neue Run beginnt mit diesem Relikt", "Every new run starts with this relic"), _ => Edit(d => d.AtStart = !d.AtStart));
        _shape = Option(T("Bilder ohne durchsichtigen Hintergrund rund zuschneiden", "Cut pictures without transparency into a circle"), _ => Edit(d => d.Round = !d.Round));
        foreach (var button in new[] { _pool, _ancients, _start, _shape }) button.AddThemeFontSizeOverride("font_size", 19);
    }

    void BuildView()
    {
        var screen = ResourceLoader.Load<PackedScene>("res://scenes/screens/inspect_relic_screen/inspect_relic_screen.tscn").Instantiate<Control>();
        var view = screen.GetNode<Control>("Popup");
        screen.RemoveChild(view);
        screen.Free();
        _name = view.GetNode<MegaLabel>("RelicName");
        _rarityLabel = view.GetNode<MegaLabel>("Rarity");
        _image = view.GetNode<TextureRect>("RelicFrame/RelicImage");
        _description = view.GetNode<MegaRichTextLabel>("VBoxContainer/RelicDescription");
        view.GetNode<Control>("VBoxContainer/Spacer").Hide(); // Trennlinie und Zitat gibt es hier nicht
        view.GetNode<Control>("VBoxContainer/HBoxContainer").Hide();
        var frame = view.GetNode<TextureRect>("RelicFrame/Frame");
        frame.Material = _frame = (ShaderMaterial)frame.Material.Duplicate(); // die Farbe gilt nur hier
        void Ignore(Node node)
        {
            if (node is Control control) control.MouseFilter = Control.MouseFilterEnum.Ignore;
            foreach (var child in node.GetChildren()) Ignore(child);
        }
        Ignore(view);
        view.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
        view.Size = new Vector2(864, 864);
        view.Scale = Vector2.One * Zoom;
        view.Position = -view.Size / 2 * Zoom;
        Art.AddChild(view);
        _view = view;
    }

    void SetRarity(RelicRarity rarity) => Edit(d =>
    {
        d.Rarity = rarity;
        if (rarity == RelicRarity.Ancient && d.Ancients.Count == 0) d.Ancients.Add("NEOW");
    });

    // Mehrere Ahnen ankreuzen, das Menü bleibt dabei offen
    void AncientMenu(Button at)
    {
        var box = Flyout(at, out _);
        box.AddChild(new Label { Text = T("Wird angeboten von", "Offered by") });
        var grid = new GridContainer { Columns = 2 };
        box.AddChild(grid);
        void Mark(Button button, bool on)
        {
            foreach (var color in new[] { "font_color", "font_hover_color" })
                button.AddThemeColorOverride(color, on ? StsColors.gold : StsColors.cream);
            button.Modulate = on ? Colors.White : new Color(1, 1, 1, 0.65f);
        }
        foreach (var (id, name) in AncientNames())
        {
            Button button = null!;
            button = Btn(grid, name, () =>
            {
                Edit(d => { if (!d.Ancients.Remove(id)) d.Ancients.Add(id); });
                Mark(button, Current!.Ancients.Contains(id));
            });
            button.CustomMinimumSize = new Vector2(190, 0);
            Mark(button, Current!.Ancients.Contains(id));
        }
        box.AddChild(new Label { Text = T("Wie oft", "How often") });
        var line = new HBoxContainer();
        box.AddChild(line);
        var chances = new List<(int Chance, Button Button)>();
        foreach (var chance in new[] { 100, 50, 25, 10 })
        {
            var button = Btn(line, chance == 100 ? T("Immer", "Always") : $"{chance} %", () =>
            {
                Edit(d => d.AncientChance = chance);
                foreach (var (c, b) in chances) Mark(b, c == chance);
            });
            chances.Add((chance, button));
            Mark(button, Current!.AncientChance == chance);
        }
    }

    protected override string Info(RelicDef def) => RarityName(def.Rarity);
    protected override IEnumerable<string> Problems(RelicDef def) => def.Parsed.Errors;

    protected override void DrawPreview(RelicDef? def)
    {
        if (_view != null) _view.Visible = def != null;
        if (def == null) return;
        if (_view != null)
        {
            try
            {
                var relic = CustomRelic.Of(def);
                _name.SetTextAutoSize(relic.Title.GetFormattedText());
                _rarityLabel.SetTextAutoSize(RarityName(def.Rarity));
                // Lange Texte kleiner, damit sie nicht ins Bild ragen
                var length = Describe.Plain(relic.DynamicDescription.GetFormattedText()).Length + 40 * def.Parsed.Rules.Count;
                _description.AddThemeFontSizeOverride("normal_font_size", length > 420 ? 18 : length > 300 ? 21 : length > 220 ? 24 : 28);
                _description.SetTextAutoSize(relic.DynamicDescription.GetFormattedText());
                _image.Texture = relic.BigIcon;
                // Dieselben Farben wie in der Reliktansicht des Spiels
                var (color, h, s, v) = def.Rarity switch
                {
                    RelicRarity.Uncommon => (StsColors.blue, 0.426f, 0.8f, 1.1f),
                    RelicRarity.Rare => (StsColors.gold, 1f, 0.8f, 1.15f),
                    RelicRarity.Shop => (StsColors.blue, 0.525f, 2.5f, 0.85f),
                    RelicRarity.Event => (StsColors.green, 0.23f, 0.75f, 0.9f),
                    RelicRarity.Ancient => (StsColors.red, 0.875f, 3f, 0.9f),
                    _ => (StsColors.cream, 0.95f, 0.25f, 0.9f)
                };
                _rarityLabel.Modulate = color;
                _frame?.SetShaderParameter("h", h);
                _frame?.SetShaderParameter("s", s);
                _frame?.SetShaderParameter("v", v);
            }
            catch (Exception e) { Mod.Error(e); }
        }
        var owner = def.Pool == "-" ? Random(def) ? T("Nirgends", "Nowhere") : Owners()[0].Name
            : Owners().FirstOrDefault(p => p.Id == def.Pool).Name ?? def.Pool;
        _pool.Text = (Random(def) ? T("Fundort: ", "Found by: ") : T("Für: ", "For: ")) + owner;
        var names = AncientNames().Where(a => def.Ancients.Contains(a.Id)).Select(a => a.Name).ToList();
        _ancients.Text = T("Ahnen: ", "Ancients: ") + (names.Count switch { 0 => T("keine", "none"), 1 => names[0], _ => $"{names.Count}" })
            + (names.Count > 0 && def.AncientChance < 100 ? $" ({def.AncientChance} %)" : "");
        _start.Text = def.AtStart ? T("Startrelikt: ja", "Starting relic: yes") : T("Startrelikt: nein", "Starting relic: no");
        _shape.Text = def.Round ? T("Rund", "Round") : T("Eckig", "Square");
        _shape.Visible = def.Image != "";
    }
}
