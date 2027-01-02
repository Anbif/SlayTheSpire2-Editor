using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Godot;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;

namespace CardCreator;

// Was Karten und Relikte gemeinsam haben, so wie es gespeichert wird
abstract class Def
{
    public int Slot { get; set; }
    public string Title { get; set; } = "";
    public string Script { get; set; } = "";
    public string Text { get; set; } = "";   // leer = Text aus der Funktion
    public string Pool { get; set; } = "";   // Kartenpool, leer = alle Charaktere, "-" = nirgends
    public string Image { get; set; } = "";  // Dateiname des fertigen Ausschnitts
    public string GameImage { get; set; } = ""; // stattdessen das Bild dieser Karte oder dieses Relikts aus dem Spiel
    public float CropX { get; set; }
    public float CropY { get; set; }
    public float CropZoom { get; set; } = 1;
    public bool MultiplayerOnly { get; set; }
    [JsonIgnore] public bool Allowed => !MultiplayerOnly || Session.Multi; // gibt es das im laufenden Run?

    [JsonIgnore] public abstract Vector2I PictureSize { get; }
    [JsonIgnore] public abstract string FileName { get; }
    [JsonIgnore] public Collection? Home; // Sammlung eines Mitspielers, leer = die eigene
    [JsonIgnore] public Script Parsed
    {
        get
        {
            if (_parsed != null) return _parsed;
            var before = CardCreator.Script.Home;
            CardCreator.Script.Home = Home;
            try { return _parsed = Parse(); }
            finally { CardCreator.Script.Home = before; }
        }
    }
    Script? _parsed;
    protected abstract Script Parse();
    public void Reparse() => _parsed = null;
}

class CardDef : Def
{
    public CardType Type { get; set; } = CardType.Attack;
    public CardRarity Rarity { get; set; } = CardRarity.Common;
    public int Cost { get; set; } = 1;       // -1 = unspielbar
    public int UpgradeCost { get; set; } = 1;
    public bool CostX { get; set; }
    public bool InStartingDeck { get; set; }

    // Seitenverhältnis des Bildfelds auf der Karte (250 x 190)
    [JsonIgnore] public override Vector2I PictureSize => new(1000, 760);
    [JsonIgnore] public override string FileName => $"{Slot:000}";
    protected override Script Parse() => CardCreator.Script.Parse(Script, Type);
}

class RelicDef : Def
{
    public RelicRarity Rarity { get; set; } = RelicRarity.Common;
    public bool AtStart { get; set; }        // jeder neue Run beginnt damit
    public List<string> Ancients { get; set; } = new(); // Ahnen, die es anbieten
    public int AncientChance { get; set; } = 100;
    public bool Round { get; set; } = true;  // Bilder ohne Transparenz rund zuschneiden

    [JsonIgnore] public override Vector2I PictureSize => new(512, 512);
    [JsonIgnore] public override string FileName => $"relic_{Slot:000}";
    protected override Script Parse() => CardCreator.Script.Parse(Script, CardType.None, relic: true);
}

// Eine gespeicherte Liste mit festen Plätzen
class Shelf<T> where T : Def, new()
{
    readonly string _file, _name;
    readonly List<T> _items = new();
    int _next = 1;

    public Shelf(string file, string name) => (_file, _name) = (file, name);
    public IReadOnlyList<T> Items => _items;
    string FilePath => Path.Combine(Store.Folder, _file);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public void Load()
    {
        try
        {
            Directory.CreateDirectory(Store.Folder);
            if (!File.Exists(FilePath)) return;
            var data = JsonNode.Parse(File.ReadAllText(FilePath))!;
            var items = data[_name].Deserialize<List<T>>(Json) ?? new();
            _items.Clear();
            _items.AddRange(items.Where(c => c.Slot >= 1 && c.Slot <= Slots.Max));
            _next = (int?)data["Next"] ?? 1;
        }
        catch (Exception e)
        {
            Mod.Error(e);
            // Nicht mit einer leeren Liste überschreiben
            try { File.Copy(FilePath, FilePath + ".broken", true); } catch { }
        }
    }

    public void Save()
    {
        try
        {
            var data = new JsonObject { ["Next"] = _next, [_name] = JsonSerializer.SerializeToNode(_items, Json) };
            // Erst daneben schreiben, damit ein Absturz die Datei nicht zerstört
            File.WriteAllText(FilePath + ".tmp", data.ToJsonString(Json));
            File.Move(FilePath + ".tmp", FilePath, true);
        }
        catch (Exception e) { Mod.Error(e); }
    }

    public T? Get(int slot) => _items.FirstOrDefault(c => c.Slot == slot);

    // Plätze gelöschter Einträge möglichst spät wiederverwenden, denn
    // gespeicherte Runs merken sich nur die Platznummer
    public T? Create(string title)
    {
        var def = Add(new T { Title = title });
        if (def != null) Store.Changed(def);
        return def;
    }

    // Trägt nur ein, danach gehört ein Store.Changed
    public T? Add(T def)
    {
        for (var i = 0; i < Slots.Max; i++)
        {
            var slot = (_next - 1 + i) % Slots.Max + 1;
            if (Get(slot) != null) continue;
            _next = slot % Slots.Max + 1;
            def.Slot = slot;
            _items.Add(def);
            return def;
        }
        return null;
    }

    public void Delete(T def)
    {
        _items.Remove(def);
        Pictures.Delete(def);
        Store.Changed(def);
    }
}

static class Store
{
    public static readonly Shelf<CardDef> CardShelf = new("cards.json", "Cards");
    public static readonly Shelf<RelicDef> RelicShelf = new("relics.json", "Relics");
    public static IReadOnlyList<CardDef> Cards => CardShelf.Items;
    public static IReadOnlyList<RelicDef> Relics => RelicShelf.Items;
    public static string Folder => ProjectSettings.GlobalizePath("user://card_creator");

    public static void Load()
    {
        CardShelf.Load();
        RelicShelf.Load();
    }

    public static CardDef? Create(string title) => CardShelf.Create(title);
    public static void Delete(CardDef def) => CardShelf.Delete(def);

    // Nach jeder Änderung: speichern, Texte erneuern und die Karten im Spiel neu aufbauen
    public static void Changed(Def def) => Changed(new[] { def });

    public static void Changed(IReadOnlyCollection<Def> defs)
    {
        if (defs.Any(d => d is RelicDef)) RelicShelf.Save();
        if (defs.Any(d => d is CardDef)) CardShelf.Save();
        // Karten und Relikte können sich gegenseitig beim Namen nennen
        foreach (var d in Cards) d.Reparse();
        foreach (var d in Relics) d.Reparse();
        foreach (var d in defs) if (d is CardDef) Slots.Rebuild(d.Slot);
        foreach (var d in Cards) if (!defs.Contains(d) && d.Script.Contains('"')) Slots.Rebuild(d.Slot);
        WriteTexts();
    }

    // Trägt Titel und Beschreibungen in die Sprachtabellen des Spiels ein
    public static void WriteTexts()
    {
        if (!Slots.Ready || LocManager.Instance == null) return;
        try
        {
            var cards = new Dictionary<string, string>
            {
                ["CARD_CREATOR.pick"] = Lang.T("Wähle {Amount:plural:eine Karte|[blue]{}[/blue] Karten} für deine [gold]Hand[/gold].",
                    "Choose {Amount:plural:a card|[blue]{}[/blue] cards} for your [gold]Hand[/gold].")
            };
            var relics = new Dictionary<string, string>();
            var powers = new Dictionary<string, string>
            {
                ["CUSTOM_CARD_POWER.title"] = "Card Creator",
                ["CUSTOM_CARD_POWER.description"] = Lang.T("Wirkung einer eigenen Karte.", "Effect of a custom card.")
            };
            // Zuerst alle Titel, denn in Beschreibungen können andere eigene Karten vorkommen
            for (var slot = 1; slot <= Slots.All; slot++)
            {
                cards[Slots.Id(slot).Entry + ".title"] = Session.Card(slot) is { } def ? Describe.Safe(def.Title) : Lang.T("Gelöschte Karte", "Deleted card");
                relics[Slots.RelicId(slot).Entry + ".title"] = Session.Relic(slot) is { } relic ? Describe.Safe(relic.Title) : Lang.T("Gelöschtes Relikt", "Deleted relic");
            }
            LocManager.Instance.GetTable("relics").MergeWith(relics);
            LocManager.Instance.GetTable("cards").MergeWith(cards);
            for (var slot = 1; slot <= Slots.All; slot++)
            {
                var id = Slots.Id(slot).Entry;
                var def = Session.Card(slot);
                cards[id + ".description"] = def == null ? ""
                    : def.Text.Trim() != "" ? Describe.Own(def.Text) : Describe.Card(def.Parsed);
                if (def == null) continue;
                foreach (var once in new[] { false, true })
                foreach (var upgraded in new[] { false, true })
                    powers[CustomCardPower.Key(slot, once, upgraded) + ".smartDescription"] =
                        Describe.Power(CustomCardPower.RulesOf(def, once), upgraded);
            }
            for (var slot = 1; slot <= Slots.All; slot++)
            {
                var id = Slots.RelicId(slot).Entry;
                var def = Session.Relic(slot);
                relics[id + ".description"] = def == null ? ""
                    : def.Text.Trim() != "" ? Describe.Own(def.Text) : Describe.Relic(def.Parsed);
                relics[id + ".flavor"] = "";
            }
            LocManager.Instance.GetTable("relics").MergeWith(relics);
            LocManager.Instance.GetTable("cards").MergeWith(cards);
            LocManager.Instance.GetTable("powers").MergeWith(powers);
        }
        catch (Exception e) { Mod.Error(e); }
    }
}
