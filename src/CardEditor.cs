using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.UI;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using static CardCreator.Lang;
using static CardCreator.Ui;

namespace CardCreator;

class CardEditor : Workbench<CardDef>
{
    const float CardScale = 1.72f;

    NCard? _card;
    bool _upgraded;
    Button _rarity = null!, _pool = null!, _deck = null!, _upgrade = null!, _multi = null!;

    protected override bool Relics => false;
    protected override Vector2 AreaSize => new(860, 800);
    protected override float RightWidth => 690;
    protected override (string, string, string, string, string, string, string) Words => (
        T("Neue Karte", "New card"),
        T("Klicke auf einen Teil der Karte, um ihn zu ändern", "Click any part of the card to change it"),
        T("Zum Beispiel:\nFüge 6 (9) Schaden zu.\nWenn keine Karten auf der Hand sind: Ziehe 2 Karten.",
            "For example:\nDeal 6 (9) damage.\nIf your hand is empty: Draw 2 cards."),
        T("Kartentext", "Card text"),
        T("Schreibe frei oder klicke unten auf Bausteine. 6 (9) heißt: 6, verbessert 9.",
            "Type freely or click the blocks below. 6 (9) means: 6, upgraded 9."),
        T("Diese Karte kopieren", "Copy this card"), T("Diese Karte mit Bild kopieren", "Copy this card with picture"));

    static string TypeName(CardType type) => type.ToLocString().GetFormattedText();
    static string RarityName(CardRarity rarity) =>
        new LocString("gameplay_ui", "CARD_RARITY." + rarity.ToString().ToUpperInvariant()).GetFormattedText();

    static Color RarityColor(CardRarity rarity) => rarity switch
    {
        CardRarity.Uncommon => new("6FC3E0"), CardRarity.Rare => new("EFC851"),
        CardRarity.Curse => new("C779D9"), CardRarity.Event => new("7FD68A"), _ => new("D8D4CA")
    };

    static List<(string Id, string Name)> PoolNames() => ModelDb.AllCharacters
        .Select(c => (c.CardPool.Id.Entry, c.Title.GetFormattedText()))
        .Prepend(("", T("Alle Charaktere", "All characters")))
        .Append((ModelDb.CardPool<ColorlessCardPool>().Id.Entry, T("Farblose Karten", "Colorless cards")))
        .Append(("-", T("Nirgends", "Nowhere"))).ToList();

    public override void Closed()
    {
        _card?.QueueFreeSafely();
        _card = null;
    }

    protected override void BuildZones()
    {
        // Auf der Karte steckt die Seltenheit nur in der Bannerfarbe, darum zusätzlich ein Schild darunter
        _rarity = new Button
        {
            Position = new Vector2(-130, 216 * CardScale + 4), Size = new Vector2(260, 42),
            TooltipText = T("Seltenheit ändern", "Change rarity"), FocusMode = Control.FocusModeEnum.None
        };
        Zones.AddChild(_rarity);
        _rarity.Pressed += () => Menu(_rarity, new[] { CardRarity.Common, CardRarity.Uncommon, CardRarity.Rare, CardRarity.Basic, CardRarity.Event }
            .Select(r => (RarityName(r), Current!.Rarity == r, (Action)(() => Edit(d => d.Rarity = r)))));
        PlaceTitle(-112, -200, 112, -158, CardScale);

        Zone(-124, -148, 124, 0, CardScale, T("Bild ändern", "Change picture"), at => EditPicture(at, () => CustomCard.Of(Current!).Frame));
        Zone(-122, 40, 122, 176, CardScale, T("Kartentext ändern", "Change card text"), _ => EditText());
        Zone(-100, -204, 138, -150, CardScale, T("Titel ändern", "Change title"), _ => EditTitle());
        Zone(-48, 2, 48, 38, CardScale, T("Kartentyp ändern", "Change type"), zone => Menu(zone,
            new[] { CardType.Attack, CardType.Skill, CardType.Power, CardType.Curse, CardType.Status }
                .Select(t => (TypeName(t), Current!.Type == t, (Action)(() => SetType(t))))));
        Zone(-168, -229, -100, -161, CardScale, T("Kosten ändern", "Change cost"), CostMenu);

        _pool = Option(T("Bei wem die Karte in Belohnungen und beim Händler auftaucht", "Who finds this card in rewards and shops"),
            at => Menu(at, PoolNames().Select(p => (p.Name, Current!.Pool == p.Id, (Action)(() => Edit(d => d.Pool = p.Id))))));
        _deck = Option(T("Jeder neue Run beginnt mit dieser Karte im Deck", "Every new run starts with this card in the deck"),
            _ => Edit(d => d.InStartingDeck = !d.InStartingDeck));
        _multi = Option(T("Die Karte gibt es nur in Runs mit mehreren Spielern", "The card only appears in runs with several players"), _ => Edit(d => d.MultiplayerOnly = !d.MultiplayerOnly));
        _upgrade = Btn(Options, T("Verbessert zeigen", "Show upgraded"), () => { });
        _upgrade.ToggleMode = true;
        _upgrade.Toggled += on => { _upgraded = on; Draw(); };
        foreach (var button in new[] { _pool, _deck, _multi, _upgrade }) button.AddThemeFontSizeOverride("font_size", 19);
    }

    void SetType(CardType type) => Edit(d =>
    {
        var before = d.Type;
        d.Type = type;
        // Flüche und Statuskarten haben im Spiel ihre feste Seltenheit und sind normalerweise unspielbar
        if (type is CardType.Curse or CardType.Status)
        {
            d.Rarity = type == CardType.Curse ? CardRarity.Curse : CardRarity.Status;
            if (before is not (CardType.Curse or CardType.Status)) { d.Cost = d.UpgradeCost = -1; d.CostX = false; }
        }
        else if (before is CardType.Curse or CardType.Status)
        {
            d.Rarity = CardRarity.Common;
            if (d.Cost < 0) d.Cost = d.UpgradeCost = 1;
        }
    });

    protected override IEnumerable<string> Problems(CardDef def)
    {
        foreach (var error in def.Parsed.Errors) yield return error;
        if (!def.CostX && (def.Parsed.Acts.Any(a => a.N.X || a.Times is { X: true }) || def.Parsed.Rules.Any(r => r.Each?.N is { X: true })))
            yield return T("X zählt nur, wenn die Karte X Mana kostet", "X only works if the card costs X");
    }

    // Zeichnet die Karte so, wie das Spiel sie zeigt. Auch die Übersicht nutzt das.
    public static void Paint(ref NCard? card, CardDef def, bool upgraded, Control parent, float scale)
    {
        CardModel model = CustomCard.Of(def);
        var up = upgraded && model.MaxUpgradeLevel > 0;
        if (up)
        {
            model = model.ToMutable();
            model.UpgradeInternal(); // geänderte Werte erscheinen grün
        }
        if (card == null)
        {
            card = NCard.Create(model);
            if (card == null) return;
            card.Scale = Vector2.One * scale;
            parent.AddChild(card);
        }
        else card.Model = model;
        card.UpdateVisuals(PileType.None, up ? CardPreviewMode.Upgrade : CardPreviewMode.Normal);
    }

    protected override void DrawPreview(CardDef def)
    {
        try { Paint(ref _card, def, _upgraded, Art, CardScale); }
        catch (Exception e)
        {
            Mod.Error(e);
            Closed();
        }
        _upgrade.Disabled = def.Type is CardType.Curse or CardType.Status;
        _rarity.Text = RarityName(def.Rarity);
        _rarity.Disabled = def.Type is CardType.Curse or CardType.Status;
        foreach (var color in new[] { "font_color", "font_disabled_color", "font_hover_color" })
            _rarity.AddThemeColorOverride(color, RarityColor(def.Rarity));
        _pool.Text = T("Fundort: ", "Found by: ") + (def.Type switch
        {
            CardType.Status => T("nur über andere Karten", "only via other cards"),
            CardType.Curse when def.Pool != "-" => T("zufällige Flüche", "random curses"),
            _ => PoolNames().FirstOrDefault(p => p.Id == def.Pool).Name ?? def.Pool
        });
        _pool.Disabled = def.Type == CardType.Status;
        _deck.Text = def.InStartingDeck ? T("Startdeck: ja", "Starting deck: yes") : T("Startdeck: nein", "Starting deck: no");
        _multi.Text = def.MultiplayerOnly ? T("Nur Mehrspieler: ja", "Multiplayer only: yes") : T("Nur Mehrspieler: nein", "Multiplayer only: no");
    }

    void CostMenu(Control at)
    {
        var box = Menus.Flyout(Root, at, out var close);
        box.AddThemeConstantOverride("separation", 10);
        void Row(string title, IEnumerable<(string Name, bool Selected, Action Choose)> entries)
        {
            box.AddChild(new Label { Text = title });
            var line = new HBoxContainer();
            box.AddChild(line);
            foreach (var (name, selected, choose) in entries)
            {
                var button = Btn(line, name, () => { close(); choose(); });
                button.CustomMinimumSize = new Vector2(52, 0);
                if (selected) button.AddThemeColorOverride("font_color", StsColors.gold);
            }
        }
        var def = Current!;
        Row(T("Mana", "Mana"), Enumerable.Range(0, 7)
            .Select(n => (n.ToString(), !def.CostX && def.Cost == n, (Action)(() => Edit(d => { d.Cost = d.UpgradeCost = n; d.CostX = false; }))))
            .Append(("X", def.CostX, () => Edit(d => { d.CostX = true; d.Cost = d.UpgradeCost = 0; })))
            .Append((T("Unspielbar", "Unplayable"), !def.CostX && def.Cost < 0, () => Edit(d => { d.Cost = d.UpgradeCost = -1; d.CostX = false; }))));
        if (!def.CostX && def.Cost >= 0 && def.Type is not (CardType.Curse or CardType.Status))
            Row(T("Mana nach dem Verbessern", "Mana after upgrading"), Enumerable.Range(0, 7)
                .Select(n => (n.ToString(), def.UpgradeCost == n, (Action)(() => Edit(d => d.UpgradeCost = n)))));
    }
}
