using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Godot;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Models;
using static CardCreator.Lang;

namespace CardCreator;

// Karten und Relikte als Textcode zum Weitergeben: "CC1:" und dahinter gepacktes JSON in Base64
static class Share
{
    const string Mark = "CC1:"; // die Zahl steigt, falls sich der Aufbau einmal ändert
    const int MaxPlain = 30_000_000, MaxPicture = 600_000;

    static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter(null, false) } };

    // ---------- Exportieren ----------

    static int SlotOf(string entry) =>
        Regex.Match(entry, @"\ACUSTOM_(?:CARD|RELIC)_?(\d{3})\z") is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0;

    // Was die Namen in der Funktion bedeuten, z. B. "card:schlag" -> CARD.STRIKE_IRONCLAD
    static Dictionary<string, string> NamesIn(Def def)
    {
        var names = new Dictionary<string, string>();
        Script.Used = names;
        try { def.Reparse(); _ = def.Parsed; }
        finally { Script.Used = null; }
        return names;
    }

    static Def? Own(string id) => id.Split('.', 2) is not [_, var entry] || SlotOf(entry) is not (> 0 and var slot) ? null
        : entry.StartsWith("CUSTOM_RELIC") ? Store.RelicShelf.Get(slot) : Store.CardShelf.Get(slot);

    public static string Export(IEnumerable<Def> wanted, bool pictures)
    {
        // Eigene Karten und Relikte, die darin vorkommen, kommen mit
        var all = new List<Def>();
        var names = new Dictionary<string, string>();
        var open = new Queue<Def>(wanted);
        while (open.TryDequeue(out var def))
        {
            if (all.Contains(def)) continue;
            all.Add(def);
            foreach (var (name, id) in NamesIn(def))
            {
                names.TryAdd(name, id);
                if (Own(id) is { } other) open.Enqueue(other);
            }
        }
        var powers = new Dictionary<string, string>();
        var text = string.Join("\n", all.Select(d => Script.Normalize(d.Script).ToLowerInvariant()));
        foreach (var (name, power) in Script.PowerNames) if (text.Contains(name)) powers.TryAdd(name, power.Id.Entry);

        var data = new JsonObject();
        void Put(string key, JsonArray list) { if (list.Count > 0) data[key] = list; }
        Put("Cards", new(all.OfType<CardDef>().Select(d => Slim(d, pictures)).ToArray()));
        Put("Relics", new(all.OfType<RelicDef>().Select(d => Slim(d, pictures)).ToArray()));
        if (names.Count > 0) data["Names"] = JsonSerializer.SerializeToNode(names);
        if (powers.Count > 0) data["Powers"] = JsonSerializer.SerializeToNode(powers);
        var target = new MemoryStream();
        using (var zip = new BrotliStream(target, CompressionLevel.SmallestSize)) zip.Write(JsonSerializer.SerializeToUtf8Bytes(data));
        return Mark + Convert.ToBase64String(target.ToArray()).TrimEnd('=');
    }

    // Nur was vom Üblichen abweicht, damit der Code kurz bleibt
    static JsonNode Slim<T>(T def, bool picture) where T : Def, new()
    {
        var node = JsonSerializer.SerializeToNode(def, Json)!.AsObject();
        var usual = JsonSerializer.SerializeToNode(new T(), Json)!.AsObject();
        foreach (var (key, value) in usual)
            if (key is "Image" or "CropX" or "CropY" or "CropZoom" || JsonNode.DeepEquals(node[key], value)) node.Remove(key);
        if (picture && Pictures.Small(def) is { } small) node["Picture"] = Convert.ToBase64String(small);
        return node;
    }

    // ---------- Importieren ----------

    public class Entry
    {
        public Def Def = null!;
        public Image? Picture;
        public Def? Existing;  // genau das gibt es hier schon
        public string OldTitle = "";
        public List<Def> Needs = new(); // andere Teile desselben Codes, die darin vorkommen
        internal Dictionary<string, Def> Parts = new();
        internal Dictionary<string, string> Swaps = new(), Powers = new(); // fremder Name -> hiesiger, für alle im Code gleich
        public bool AddsPicture => Existing is { Image: "", GameImage: "" } && (Picture != null || Def.GameImage != "");
    }

    // Sucht Codes in beliebigem Text. Null, wenn keiner da ist; eine Ausnahme mit Erklärung, wenn er kaputt ist.
    public static List<Entry>? Read(string text)
    {
        var parts = text.Split(Mark);
        if (parts.Length < 2) return null;
        var entries = new List<Entry>();
        foreach (var part in parts.Skip(1))
        {
            // Manche Programme brechen lange Codes um
            var tight = Regex.Match(part, @"\A[A-Za-z0-9+/]+").Value;
            var loose = Regex.Match(part, @"\A[A-Za-z0-9+/\s]+").Value;
            entries.AddRange(Decode(tight) ?? Decode(Regex.Replace(loose, @"\s", "")) ?? throw new FormatException(
                T("Der Code ist unvollständig, beschädigt oder aus einer neueren Version des Card Creator.",
                    "The code is incomplete, damaged or from a newer version of Card Creator.")));
        }
        Compare(entries);
        return entries;
    }

    static List<Entry>? Decode(string code)
    {
        try
        {
            if (code == "") return null;
            var packed = Convert.FromBase64String(code.PadRight((code.Length + 3) / 4 * 4, '='));
            // Ein Nullzugriff kann das ganze Spiel beenden, darum wird hier alles Fehlende vorher geprüft
            if (JsonNode.Parse(Session.Unzip(packed, MaxPlain)) is not JsonObject data) return null;
            Dictionary<string, string> Map(string key) => data[key]?.Deserialize<Dictionary<string, string?>>()?.Where(p => p.Value != null).ToDictionary(p => p.Key, p => p.Value!) ?? new();
            var (names, powers) = (Map("Names"), Map("Powers"));
            var entries = new List<Entry>();
            void Add<T>(string key) where T : Def
            {
                foreach (var node in data[key]?.AsArray() ?? new())
                    entries.Add(new() { Def = Clean(node?.Deserialize<T>(Json) ?? throw new FormatException()), Picture = PictureOf(node) });
            }
            Add<CardDef>("Cards");
            Add<RelicDef>("Relics");
            if (entries.Count == 0) return null;
            var parts = new Dictionary<string, Def>();
            foreach (var (name, id) in names)
                if (id.Split('.', 2) is [_, var entry] && SlotOf(entry) is > 0 and var slot
                    && entries.FirstOrDefault(e => e.Def.Slot == slot && e.Def is RelicDef == entry.StartsWith("CUSTOM_RELIC")) is { } part) parts[name] = part.Def;
            var (swaps, here) = (Swaps(names, parts), PowerSwaps(powers));
            foreach (var e in entries)
            {
                (e.Swaps, e.Powers, e.Parts, e.OldTitle) = (swaps, here, parts, e.Def.Title);
                e.Needs = parts.Where(p => Mentions(e.Def.Script, p.Key)).Select(p => p.Value).Distinct().ToList();
            }
            return entries;
        }
        catch (Exception e) when (e is FormatException or JsonException or InvalidDataException or InvalidOperationException or ArgumentException or IOException) { return null; }
    }

    static string NameOf(string key) => key[(key.IndexOf(':') + 1)..];
    static bool Mentions(string script, string key) =>
        Regex.IsMatch(script, $@"(?<!\w){Regex.Escape(NameOf(key))}(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Ein Code kommt von irgendwoher: nur Werte übernehmen, die der Editor selbst erzeugen könnte
    static Def Clean(Def def)
    {
        static string Cut(string? text, int length) => text == null ? "" : text.Length > length ? text[..length] : text;
        def.Title = Cut(Regex.Replace(def.Title ?? "", @"\s+", " ").Trim(), 40);
        if (def.Title == "") def.Title = T("Ohne Namen", "Unnamed");
        def.Script = Cut(def.Script, 10_000);
        def.Text = Cut(def.Text, 2_000);
        (def.Image, def.CropX, def.CropY, def.CropZoom) = ("", 0, 0, 1);
        if (!Pictures.Known(def)) def.GameImage = "";
        if (def.Pool is null || def.Pool is not ("" or "-") && !ModelDb.AllCardPools.Any(p => p.Id.Entry == def.Pool)) def.Pool = "";
        if (def is CardDef card)
        {
            if (card.Type is not (CardType.Attack or CardType.Skill or CardType.Power or CardType.Curse or CardType.Status)) throw new FormatException();
            card.Cost = Math.Clamp(card.Cost, -1, 99);
            card.UpgradeCost = card.Cost < 0 ? -1 : Math.Clamp(card.UpgradeCost, 0, 99);
            if (card.Type == CardType.Curse) card.Rarity = CardRarity.Curse;
            else if (card.Type == CardType.Status) card.Rarity = CardRarity.Status;
            else if (card.Rarity is not (CardRarity.Common or CardRarity.Uncommon or CardRarity.Rare or CardRarity.Basic or CardRarity.Event)) card.Rarity = CardRarity.Common;
        }
        else if (def is RelicDef relic)
        {
            if (relic.Rarity is not (RelicRarity.Common or RelicRarity.Uncommon or RelicRarity.Rare or RelicRarity.Shop or RelicRarity.Ancient or RelicRarity.Event)) relic.Rarity = RelicRarity.Common;
            relic.Ancients = (relic.Ancients ?? new()).Where(a => ModelDb.AllAncients.Any(x => x.Id.Entry == a)).Distinct().ToList();
            relic.AncientChance = Math.Clamp(relic.AncientChance, 1, 100);
        }
        return def;
    }

    static Image? PictureOf(JsonNode? node)
    {
        if ((string?)node?["Picture"] is not { } text || text.Length > MaxPicture * 4 / 3) return null;
        return Pictures.FromWebp(Convert.FromBase64String(text));
    }

    static readonly StringComparer AnyCase = StringComparer.InvariantCultureIgnoreCase;

    // Namen von Karten und Relikten des Spiels, die hier anders heißen. Was hier schon dasselbe bedeutet, bleibt stehen.
    static Dictionary<string, string> Swaps(Dictionary<string, string> names, Dictionary<string, Def> parts)
    {
        var swaps = new Dictionary<string, string>(AnyCase);
        foreach (var (key, id) in names)
        {
            if (parts.ContainsKey(key) || id.Split('.', 2) is not [var category, var entry]) continue;
            var name = NameOf(key);
            Func<string, AbstractModel?> find = key.StartsWith("relic:") ? Script.FindRelic : Script.FindCard;
            if (find(name)?.Id.Entry == entry) continue;
            var model = ModelDb.GetByIdOrNull<AbstractModel>(new ModelId(category, entry));
            var local = model switch { CardModel c => c.Title, RelicModel r => r.Title.GetFormattedText(), _ => null };
            if (local == null) continue;
            // Heißt hier eine eigene Karte genauso, bleibt die Kennung des Originals eindeutig
            swaps.TryAdd(name, find(local)?.Id.Entry == entry ? local : entry.Replace('_', ' '));
        }
        return swaps;
    }

    static Dictionary<string, string> PowerSwaps(Dictionary<string, string> names)
    {
        var swaps = new Dictionary<string, string>(AnyCase);
        foreach (var (name, id) in names)
            if (!Script.PowerNames.Any(p => p.Name == name && p.Power.Id.Entry == id) && Script.Powers.FirstOrDefault(p => p.Id.Entry == id) is { } power)
                swaps.TryAdd(name, Script.Name(power));
        return swaps;
    }

    // Die Funktion mit den hiesigen Namen
    static string Translate(Entry e, Func<Def, string> title)
    {
        var (script, powers) = (e.Def.Script, e.Powers);
        var swaps = new Dictionary<string, string>(e.Swaps, AnyCase);
        foreach (var (key, part) in e.Parts)
            if (!title(part).Equals(NameOf(key), StringComparison.CurrentCultureIgnoreCase)) swaps.TryAdd(NameOf(key), title(part));
        if (swaps.Count == 0 && powers.Count == 0) return script;
        // In einem Durchgang, damit kein ersetzter Name noch einmal ersetzt wird. Was in Anführungszeichen steht, ist nie ein Zustand.
        string Any(IEnumerable<string> names) => string.Join("|", names.OrderByDescending(n => n.Length).Select(Regex.Escape).DefaultIfEmpty(@"(?!)"));
        return Regex.Replace(script, $"(?<q>[\"„“”«»])(?<in>[^\"„“”«»\n]+)(?<z>[\"„“”«»])|(?<!\\w)(?:(?<p>{Any(powers.Keys)})|(?<c>{Any(swaps.Keys)}))(?!\\w)", m =>
            m.Groups["in"].Success ? swaps.TryGetValue(m.Groups["in"].Value.Trim(), out var q) ? m.Groups["q"].Value + q + m.Groups["z"].Value : m.Value
            : m.Groups["p"].Success ? powers[m.Value]
            : $"\"{swaps[m.Value]}\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    static IEnumerable<Def> Mine(Def like) => like is RelicDef ? Store.Relics : Store.Cards;

    static string Bare(string script) => Regex.Replace(script, "[\"„“”«»]", "");
    static string Loose(string script) => Bare(Regex.Replace(script, @" \(\d+\)(?=[""„“”«»])", "")); // ohne das "(2)" in Namen

    static string Look(Def def, string script)
    {
        var node = def is RelicDef relic ? JsonSerializer.SerializeToNode(relic, Json)! : JsonSerializer.SerializeToNode((CardDef)def, Json)!;
        foreach (var key in new[] { "Slot", "Title", "Image", "GameImage", "CropX", "CropY", "CropZoom" }) node.AsObject().Remove(key);
        node["Script"] = script;
        return node.ToJsonString();
    }

    // Was ist schon da, und was braucht einen anderen Namen?
    static void Compare(List<Entry> entries)
    {
        foreach (var e in entries)
        {
            var look = Look(e.Def, Loose(Translate(e, d => d.Title)));
            // Auch wiedererkennen, was beim ersten Mal wegen des Namens zu "… (2)" wurde
            var title = new Regex($@"\A{Regex.Escape(e.Def.Title)}(?: \(\d+\))?\z", RegexOptions.CultureInvariant);
            e.Existing = Mine(e.Def).Where(d => title.IsMatch(d.Title)).OrderBy(d => d.Title.Length).FirstOrDefault(d => Look(d, Loose(d.Script)) == look);
        }
        // Derselbe Eintrag zählt nur, wenn auch alles darin Genannte da ist und er genau darauf verweist
        string Title(Def d) => (entries.First(x => x.Def == d).Existing ?? d).Title;
        for (var again = true; again;)
        {
            again = false;
            foreach (var e in entries.Where(e => e.Existing != null && (e.Needs.Any(n => entries.First(x => x.Def == n).Existing == null)
                || Bare(Translate(e, Title)) != Bare(e.Existing.Script))).ToList())
                (e.Existing, again) = (null, true);
        }
        var taken = new HashSet<(bool, string)>(Store.Cards.Cast<Def>().Concat(Store.Relics).Select(d => (d is RelicDef, d.Title.ToLowerInvariant())));
        foreach (var e in entries.Where(e => e.Existing == null))
        {
            var (title, n) = (e.Def.Title, 2);
            while (!taken.Add((e.Def is RelicDef, e.Def.Title.ToLowerInvariant())))
            {
                var end = $" ({n++})";
                e.Def.Title = title[..Math.Min(title.Length, 40 - end.Length)] + end;
            }
        }
        foreach (var e in entries) e.Def.Script = Translate(e, Title);
    }

    // So viele Plätze fehlen für Karten oder Relikte
    public static bool Fits(List<Entry> entries) => new[] { true, false }.All(relic =>
        entries.Count(e => e.Existing == null && e.Def is RelicDef == relic) <= Slots.Max - (relic ? Store.Relics.Count : Store.Cards.Count));

    public static void Import(List<Entry> entries)
    {
        foreach (var e in entries)
        {
            if (e.Existing == null)
            {
                if (e.Def is RelicDef relic) Store.RelicShelf.Add(relic); else Store.CardShelf.Add((CardDef)e.Def);
            }
            var def = e.Existing ?? e.Def;
            if (e.AddsPicture && e.Picture == null) def.GameImage = e.Def.GameImage;
            if (e.Picture != null && def.Image == "" && def.GameImage == "") Pictures.Apply(def, e.Picture, new Rect2(Vector2.Zero, e.Picture.GetSize()), 1);
        }
        Store.Changed(entries.Select(e => e.Existing ?? e.Def).ToList());
    }
}
