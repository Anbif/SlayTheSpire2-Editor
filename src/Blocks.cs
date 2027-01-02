using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MegaCrit.Sts2.Core.Entities.Cards;
using static CardCreator.Lang;

namespace CardCreator;

// Die Bausteine zum Anklicken neben dem Textfeld
static class Blocks
{
    // Opens: leitet eine Zeile ein ("Wenn …:"), sonst ist es eine Wirkung
    public record Block(string Text, bool Opens = false, bool Keyword = false);

    // Für Relikte: die neuen Auslöser zuerst, und nur was dort auch funktioniert
    static List<(string Name, List<Block> Blocks)> ForRelics(List<(string Name, List<Block> Blocks)> cards)
    {
        Block Open(string de, string en) => new(T(de, en) + ": ", true);
        Block Do(string de, string en) => new(T(de, en));
        bool Works(Block b)
        {
            if (b.Keyword || Regex.IsMatch(b.Text, @"\b(?:Ziels?|target)\b")) return false;
            // Auslöser stehen allein, alles andere braucht einen davor
            var text = b.Opens ? b.Text + T("Ziehe 1 Karte", "Draw 1 card") : b.Text;
            return new[] { "", T("Zu Beginn deines Zuges: ", "At the start of your turn: ") }
                .Any(t => Script.Parse(t + text, CardType.None, relic: true).Errors.Count == 0);
        }
        List<Block> Of(int tab) => cards[tab].Blocks
            .Select(b => b with { Text = Regex.Replace(b.Text, @" \(\d+\)", "") }).Where(Works).ToList();
        List<Block> With(int tab, params Block[] more) => Of(tab).Concat(more).ToList();
        return new()
        {
            (cards[5].Name, new[]
            {
                Open("Beim Aufheben", "Upon pickup"),
                Open("Zu Beginn jedes Kampfes", "At the start of each combat"),
                Open("Nach jedem Kampf", "After each combat"),
                Open("Immer wenn du einen Raum betrittst", "Whenever you enter a room"),
                Open("Immer wenn du einen Händler besuchst", "Whenever you visit a merchant"),
                Open("Immer wenn du einen Rastplatz betrittst", "Whenever you enter a rest site"),
                Open("Immer wenn du rastest", "Whenever you rest"),
                Open("Zu Beginn jedes Akts", "At the start of each act"),
                Open("Immer wenn du einen Trank benutzt", "Whenever you use a potion")
            }.Concat(Of(5)).ToList()),
            (T("Auswahl & Deck", "Choices & deck"), new()
            {
                Do("Wähle genau 1 Karte aus 3", "Choose exactly 1 card from 3"),
                Do("Wähle bis zu 2 Karten aus 5", "Choose up to 2 cards from 5"),
                Do("Wähle mindestens 1 Karte aus 4", "Choose at least 1 card from 4"),
                Do("Wähle 1 bis 3 Karten aus 6", "Choose 1 to 3 cards from 6"),
                Do("Wähle beliebig viele Karten aus 4", "Choose any number of cards from 4"),
                Do("Wähle 1 seltene Karte aus 3", "Choose 1 rare card from 3"),
                Do("Wähle 1 farblose Karte aus 3", "Choose 1 colorless card from 3"),
                Do("Wähle 1 Karte aus 3 Karten anderer Charaktere", "Choose 1 card from 3 cards from other characters"),
                Do("Entferne 1 Karte", "Remove 1 card"),
                Do("Entferne bis zu 3 Karten", "Remove up to 3 cards"),
                Do("Entferne mindestens 1 Karte", "Remove at least 1 card"),
                Do("Entferne beliebig viele Karten", "Remove any number of cards"),
                Do("Entferne 2 zufällige Karten", "Remove 2 random cards"),
                Do("Entferne alle Karten", "Remove all cards"),
                Do("Entferne alle Flüche", "Remove all curses"),
                Do("Entferne alle Basiskarten", "Remove all basic cards"),
                Do("Entferne alle \"Schlag\"", "Remove all \"Strike\""),
                Do("Verbessere 2 Karten aus deinem Deck", "Upgrade 2 cards from your deck"),
                Do("Verbessere alle Karten in deinem Deck", "Upgrade all cards in your deck"),
                Do("Verbessere 2 zufällige Karten aus deinem Deck", "Upgrade 2 random cards from your deck"),
                Do("Verwandle 2 Karten", "Transform 2 cards"),
                Do("Verwandle alle Basiskarten", "Transform all basic cards"),
                Do("Dupliziere 1 Karte", "Duplicate 1 card"),
                Do("Erhalte 1 zufällige seltene Karte", "Gain 1 random rare card"),
                Do("Erhalte 1 zufälligen Fluch", "Gain 1 random curse")
            }),
            (T("Belohnung", "Rewards"), new()
            {
                Do("Erhalte 1 Kartenbelohnung", "Gain 1 card reward"),
                Do("Erhalte 1 Kartenbelohnung mit 5 Karten", "Gain 1 card reward with 5 cards"),
                Do("Erhalte 1 Kartenbelohnung mit 3 seltenen Karten", "Gain 1 card reward with 3 rare cards"),
                Do("Erhalte 1 zufälligen Trank", "Gain 1 random potion"),
                Do("Erhalte 1 Trankplatz", "Gain 1 potion slot"),
                Do("Erhalte 1 zufälliges Relikt", "Gain 1 random relic"),
                Do("Erhalte 1 zufälliges seltenes Relikt", "Gain 1 random rare relic"),
                Do("Wähle 1 Relikt aus 3", "Choose 1 relic from 3"),
                Do("Wähle bis zu 2 Relikte aus 4", "Choose up to 2 relics from 4"),
                Do("Wähle beliebig viele Relikte aus 3", "Choose any number of relics from 3"),
                Do("Wähle 1 seltenes Relikt aus 3", "Choose 1 rare relic from 3"),
                Do("Erhalte 100 Gold", "Gain 100 gold"),
                Do("Verliere 50 Gold", "Lose 50 gold"),
                Do("Erhöhe deine max TP um 10", "Raise your max HP by 10"),
                Do("Heile 3 TP", "Heal 3 HP")
            }),
            (T("Kampf", "Combat"), Of(0)),
            (T("Kampf: Karten", "Combat: cards"), Of(1)),
            (cards[2].Name, Of(2)),
            (cards[3].Name, With(3, Open("Für je 5 Karten im Deck", "For every 5 cards in your deck"), Open("Für je 50 Gold", "For every 50 gold"))),
            (cards[4].Name, With(4, Open("Jedes 3. Mal", "Every 3rd time"), Open("Einmal pro Kampf", "Once per combat"),
                Open("In Zug 1", "On turn 1"), Open("Gegen Eliten", "Against elites"), Open("Gegen Bosse", "Against bosses")))
        };
    }

    public static List<(string Name, List<Block> Blocks)> All(bool relic = false) => relic ? ForRelics(ForCards()) : ForCards();

    static List<(string Name, List<Block> Blocks)> ForCards()
    {
        Block Open(string de, string en) => new(T(de, en) + ": ", true);
        Block Do(string de, string en) => new(T(de, en));
        Block Key(string de, string en) => new(T(de, en), false, true);
        return new()
        {
            (T("Wirkung", "Effects"), new()
            {
                Do("Füge 6 (9) Schaden zu", "Deal 6 (9) damage"),
                Do("Füge allen Gegnern 5 (8) Schaden zu", "Deal 5 (8) damage to all enemies"),
                Do("Füge 3 mal einem zufälligen Gegner 3 Schaden zu", "Deal 3 damage to a random enemy 3 times"),
                Do("Erhalte 5 (8) Block", "Gain 5 (8) Block"),
                Do("Verdopple deinen Block", "Double your Block"),
                Do("Beschwöre 5 (7)", "Summon 5 (7)"),
                Do("Ziehe 1 (2) Karten", "Draw 1 (2) cards"),
                Do("Erhalte 1 (2) Energie", "Gain 1 (2) energy"),
                Do("Erhalte 1 Stern", "Gain 1 star"),
                Do("Heile 3 TP", "Heal 3 HP"),
                Do("Verliere 2 TP", "Lose 2 HP"),
                Do("Erhöhe deine max TP um 1", "Raise your max HP by 1"),
                Do("Erhalte 10 Gold", "Gain 10 gold"),
                Do("Erhalte X * 4 Gold", "Gain X * 4 gold"),
                Do("Erhalte X + 4 Block", "Gain X + 4 Block"),
                Do("Füge X * 3 + 2 Schaden zu", "Deal X * 3 + 2 damage"),
                Do("Beende deinen Zug", "End your turn")
            }),
            (T("Karten", "Cards"), new()
            {
                Do("Wirf 1 Karte ab", "Discard 1 card"),
                Do("Wirf 1 zufällige Karte ab", "Discard 1 random card"),
                Do("Wirf deine Hand ab", "Discard your hand"),
                Do("Erschöpfe 1 Karte", "Exhaust 1 card"),
                Do("Erschöpfe 1 zufällige Karte", "Exhaust 1 random card"),
                Do("Erschöpfe deine Hand", "Exhaust your hand"),
                Do("Verbessere 1 Karte", "Upgrade 1 card"),
                Do("Verbessere alle Handkarten", "Upgrade all cards"),
                Do("Hole 1 Karte aus dem Ablagestapel", "Put 1 card from the discard pile into your hand"),
                Do("Hole 1 Karte aus dem Nachziehstapel", "Put 1 card from the draw pile into your hand"),
                Do("Spiele die oberste Karte vom Nachziehstapel", "Play the top card from the draw pile"),
                Do("Erhalte 2 \"Messer\" auf die Hand", "Add 2 \"Shiv\" into your hand"),
                Do("Lege 1 \"Wunde\" in den Ablagestapel", "Add 1 \"Wound\" into your discard pile"),
                Do("Wähle 1 Karte aus 3", "Choose 1 card from 3"),
                Do("Wähle bis zu 2 Karten aus 5", "Choose up to 2 cards from 5"),
                Do("Wirf bis zu 3 Karten ab", "Discard up to 3 cards"),
                Do("Erschöpfe beliebig viele Karten", "Exhaust any number of cards"),
                Do("Erhalte 1 zufälligen Angriff", "Gain 1 random attack"),
                Do("Diese Karte kostet 1 weniger", "This card costs 1 less"),
                Do("Erhöhe den Schaden dieser Karte um 3", "Increase this card's damage by 3")
            }),
            (T("Zustände", "Powers"), Script.Powers.Select(p => new Block(
                p.Type == MegaCrit.Sts2.Core.Entities.Powers.PowerType.Debuff
                    ? T($"Wende 1 (2) {Script.Name(p)} an", $"Apply 1 (2) {Script.Name(p)}")
                    : T($"Erhalte 1 (2) {Script.Name(p)}", $"Gain 1 (2) {Script.Name(p)}")))
                .Concat(Script.Orbs.Select(o => Do($"Erschaffe 1 {o.De}", $"Channel 1 {o.En}")))
                .Append(Do("Löse einen Orb aus", "Evoke")).ToList()),
            (T("Für jede …", "For each …"), new()
            {
                Open("Für jeden Gegner", "For each enemy"),
                Open("Für jede Karte auf der Hand", "For each card in hand"),
                Open("Für jeden Angriff auf der Hand", "For each attack in hand"),
                Open("Für jede Fertigkeit auf der Hand", "For each skill in hand"),
                Open("Für jede in diesem Zug gespielte Karte", "For each card played this turn"),
                Open("Für jeden in diesem Zug gespielten Angriff", "For each attack played this turn"),
                Open("Für jede in diesem Zug gespielte Fertigkeit", "For each skill played this turn"),
                Open("Für jede in diesem Kampf gespielte Karte", "For each card played this combat"),
                Open("Für jede Karte im Nachziehstapel", "For each card in your draw pile"),
                Open("Für jede Karte im Ablagestapel", "For each card in your discard pile"),
                Open("Für jede erschöpfte Karte", "For each exhausted card"),
                Open("Für jede übrige Energie", "For each remaining energy"),
                Open("Für X Energie", "For X energy"),
                Open("Für je 5 Block", "For every 5 block"),
                Open("Für je 10 verlorene TP", "For every 10 missing HP"),
                Open("Für jeden Debuff des Ziels", "For each debuff on the target"),
                Open("Für je 1 Gift des Ziels", "For every 1 poison on the target"),
                Open("Für je 1 Stärke", "For every 1 strength"),
                Open("Für jeden Orb", "For each orb"),
                Open("Für jeden Stern", "For each star"),
                Open("Für jedes Relikt", "For each relic"),
                Open("Für jeden Zug", "For each turn"),
                Open("3 Mal", "3 times")
            }),
            (T("Bedingung", "Conditions"), new()
            {
                Open("Wenn keine Karten auf der Hand sind", "If your hand is empty"),
                Open("Wenn mindestens 5 Karten auf der Hand sind", "If you have at least 5 cards in hand"),
                Open("Wenn höchstens 2 Karten auf der Hand sind", "If you have at most 2 cards in hand"),
                Open("Wenn dies die erste Karte in diesem Zug ist", "If this is the first card played this turn"),
                Open("Wenn du mindestens 3 Karten in diesem Zug gespielt hast", "If you played at least 3 cards this turn"),
                Open("Wenn das Ziel stirbt", "If this kills the target"),
                Open("Wenn das Ziel angreifen will", "If the target intends to attack"),
                Open("Wenn das Ziel Verwundbar hat", "If the target has Vulnerable"),
                Open("Wenn das Ziel Block hat", "If the target has block"),
                Open("Wenn nur ein Gegner übrig ist", "If there is only one enemy"),
                Open("Wenn du Block hast", "If you have block"),
                Open("Wenn du keinen Block hast", "If you have no block"),
                Open("Wenn du unter 50% TP hast", "If you are below 50% HP"),
                Open("Wenn du volle TP hast", "If you have full HP"),
                Open("Wenn du keine Energie übrig hast", "If you have no energy left"),
                Open("Wenn dein Nachziehstapel leer ist", "If your draw pile is empty"),
                Open("Wenn verbessert", "If upgraded"),
                Open("Mit 50% Chance", "50% chance"),
                Open("Sonst", "Otherwise"),
                new(T("Nur spielbar, wenn keine Karten auf der Hand sind", "Can only be played if your hand is empty"), false, true)
            }),
            (T("Auslöser", "Triggers"), new()
            {
                Open("Zu Beginn deines Zuges", "At the start of your turn"),
                Open("Am Ende deines Zuges", "At the end of your turn"),
                Open("Im nächsten Zug", "Next turn"),
                Open("Immer wenn du eine Karte spielst", "Whenever you play a card"),
                Open("Immer wenn du einen Angriff spielst", "Whenever you play an attack"),
                Open("Immer wenn du eine Fertigkeit spielst", "Whenever you play a skill"),
                Open("Immer wenn du eine Macht spielst", "Whenever you play a power"),
                Open("Immer wenn du eine Karte ziehst", "Whenever you draw a card"),
                Open("Immer wenn du eine Karte abwirfst", "Whenever you discard a card"),
                Open("Immer wenn du eine Karte erschöpfst", "Whenever you exhaust a card"),
                Open("Immer wenn du Block erhältst", "Whenever you gain block"),
                Open("Immer wenn du TP verlierst", "Whenever you lose HP"),
                Open("Immer wenn ein Gegner stirbt", "Whenever an enemy dies"),
                Open("Immer wenn deine Hand leer wird", "Whenever your hand becomes empty"),
                Open("Immer wenn du mischst", "Whenever you shuffle"),
                Open("Wenn du diese Karte ziehst", "When you draw this card"),
                Open("Wenn du diese Karte abwirfst", "When you discard this card"),
                Open("Wenn diese Karte erschöpft wird", "When this card is exhausted"),
                Open("Am Ende deines Zuges auf der Hand", "At the end of your turn in hand")
            }),
            (T("Schlüsselwort", "Keywords"), new()
            {
                Key("Erschöpft", "Exhaust"), Key("Flüchtig", "Ethereal"), Key("Angeboren", "Innate"),
                Key("Behalten", "Retain"), Key("Listig", "Sly"), Key("Ewig", "Eternal"), Key("Unspielbar", "Unplayable")
            })
        };
    }
}
