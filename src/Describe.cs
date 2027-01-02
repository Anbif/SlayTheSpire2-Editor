using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using static CardCreator.Lang;

namespace CardCreator;

// Macht aus den verstandenen Regeln den Kartentext im Stil des Spiels.
// Auf Karten stehen Variablen ({Damage0:diff()}), damit Stärke & Co. die Zahlen live ändern,
// bei Mächten feste Zahlen.
class Describe
{
    readonly bool _card;
    readonly bool _upgraded;
    bool _relic;
    Describe(bool card, bool upgraded) { _card = card; _upgraded = upgraded; }

    public static string Relic(Script s) => string.Join("\n", new Describe(false, false) { _relic = true }.Lines(s));

    public static string Card(Script s) => string.Join("\n", new Describe(true, false).Lines(s));

    public static string Power(IEnumerable<Rule> rules, bool upgraded)
    {
        var d = new Describe(false, upgraded);
        return string.Join("\n", rules.Select(r => d.Sentence(r)));
    }

    static string Gold(string s) => $"[gold]{s}[/gold]";
    int Value(Num n) => _upgraded ? n.Up : n.Base;
    string Of(Num n) => n.X
        ? "X" + Part("*", n.Mul, 1) + Part(n.Minus ? "-" : "+", n.Plus, 0)
        : _card ? $"{{{n.Var}:diff()}}" : $"[blue]{Value(n)}[/blue]";
    // "X + 0 (1)" soll erst nach der Verbesserung als "X+1" erscheinen, ebenso "X * 1 (2)"
    string Part(string sign, Num? n, int silent) =>
        n == null ? ""
        : !_card ? Value(n) == silent ? "" : sign + Of(n)
        : n.Base == silent || n.Up == silent ? $"{{{n.Var}:choose({silent}):|{sign}{{:diff()}}}}"
        : sign + Of(n);
    string Plural(Num n, string one, string many) => n.X ? many
        : _card ? $"{{{n.Var}:plural:{one}|{many}}}" : Value(n) == 1 ? one : many;

    IEnumerable<string> Lines(Script s)
    {
        if (s.PlayableIf.Count > 0)
            yield return T("Nur spielbar, ", "Can only be played ") + string.Join(T(" und ", " and "), s.PlayableIf.Select(c => Lower(When(c)))) + ".";
        foreach (var rule in s.Rules) yield return Sentence(rule);
    }

    static string Lower(string s) => s == "" ? s : char.ToLower(s[0]) + s[1..];
    static string Upper(string s) => s == "" ? s : char.ToUpper(s[0]) + s[1..];

    string Sentence(Rule r)
    {
        var head = new List<string>();
        if (r.Trigger != Trigger.Play) head.Add(On(r.Trigger));
        if (r.Else) head.Add(T("sonst", "otherwise"));
        head.AddRange(r.Checks.Select(When));
        if (r.Each != null) head.Add(ForEach(r.Each));
        var acts = string.Join(" ", r.Acts.Select(a => What(a, r.Trigger) + "."));
        if (head.Count == 0) return acts;
        return Upper(string.Join(", ", head.Select((h, i) => i == 0 ? h : Lower(h)))) + ": " + acts;
    }

    public static string On(Trigger t) => t switch
    {
        Trigger.TurnStart => T("Zu Beginn deines Zuges", "At the start of your turn"),
        Trigger.TurnEnd => T("Am Ende deines Zuges", "At the end of your turn"),
        Trigger.NextTurn => T("Im nächsten Zug", "Next turn"),
        Trigger.CardPlayed => T("Immer wenn du eine Karte spielst", "Whenever you play a card"),
        Trigger.AttackPlayed => T("Immer wenn du einen Angriff spielst", "Whenever you play an Attack"),
        Trigger.SkillPlayed => T("Immer wenn du eine Fertigkeit spielst", "Whenever you play a Skill"),
        Trigger.PowerPlayed => T("Immer wenn du eine Macht spielst", "Whenever you play a Power"),
        Trigger.CardDrawn => T("Immer wenn du eine Karte ziehst", "Whenever you draw a card"),
        Trigger.CardDiscarded => T("Immer wenn du eine Karte abwirfst", "Whenever you discard a card"),
        Trigger.CardExhausted => T("Immer wenn eine Karte erschöpft wird", "Whenever a card is Exhausted"),
        Trigger.BlockGained => T("Immer wenn du Block erhältst", "Whenever you gain Block"),
        Trigger.HpLost => T("Immer wenn du TP verlierst", "Whenever you lose HP"),
        Trigger.EnemyDied => T("Immer wenn ein Gegner stirbt", "Whenever an enemy dies"),
        Trigger.HandEmptied => T("Immer wenn deine Hand leer wird", "Whenever your hand becomes empty"),
        Trigger.Shuffled => T("Immer wenn du mischst", "Whenever you shuffle"),
        Trigger.SelfDrawn => T("Wenn du diese Karte ziehst", "When you draw this card"),
        Trigger.SelfDiscarded => T("Wenn du diese Karte abwirfst", "When you discard this card"),
        Trigger.SelfExhausted => T("Wenn diese Karte erschöpft wird", "When this card is Exhausted"),
        Trigger.Obtained => T("Beim Aufheben", "Upon pickup"),
        Trigger.CombatStart => T("Zu Beginn jedes Kampfes", "At the start of each combat"),
        Trigger.CombatEnd => T("Nach jedem Kampf", "After each combat"),
        Trigger.RoomEntered => T("Immer wenn du einen Raum betrittst", "Whenever you enter a room"),
        Trigger.ShopEntered => T("Immer wenn du einen Händler besuchst", "Whenever you visit a merchant"),
        Trigger.RestEntered => T("Immer wenn du einen Rastplatz betrittst", "Whenever you enter a rest site"),
        Trigger.Rested => T("Immer wenn du rastest", "Whenever you rest"),
        Trigger.ActEntered => T("Zu Beginn jedes Akts", "At the start of each act"),
        Trigger.PotionUsed => T("Immer wenn du einen Trank benutzt", "Whenever you use a potion"),
        Trigger.SelfInHand => T("Am Ende deines Zuges auf der Hand", "At the end of your turn in Hand"),
        _ => ""
    };

    string When(Check c)
    {
        var n = c.N == null ? "" : Of(c.N);
        var p = c.Power == null ? "" : Gold(Script.Name(c.Power));
        return c.Kind switch
        {
            Cond.HandEmpty => T("wenn keine Karten auf der Hand sind", "if your Hand is empty"),
            Cond.HandAtLeast => T($"wenn mindestens {n} Karten auf der Hand sind", $"if you have at least {n} cards in Hand"),
            Cond.HandAtMost => T($"wenn höchstens {n} Karten auf der Hand sind", $"if you have at most {n} cards in Hand"),
            Cond.DrawEmpty => T("wenn dein Nachziehstapel leer ist", "if your Draw Pile is empty"),
            Cond.DiscardEmpty => T("wenn dein Ablagestapel leer ist", "if your Discard Pile is empty"),
            Cond.FirstCard => T("wenn dies die erste Karte in diesem Zug ist", "if this is the first card played this turn"),
            Cond.PlayedAtLeast => T($"wenn du in diesem Zug mindestens {n} Karten gespielt hast", $"if you played at least {n} cards this turn"),
            Cond.HpBelow => T($"wenn du unter {n}% TP hast", $"if you are below {n}% HP"),
            Cond.HpFull => T("wenn du volle TP hast", "if you have full HP"),
            Cond.HasBlock => T($"wenn du {Gold("Block")} hast", $"if you have {Gold("Block")}"),
            Cond.NoBlock => T($"wenn du keinen {Gold("Block")} hast", $"if you have no {Gold("Block")}"),
            Cond.TargetHasBlock => T($"wenn das Ziel {Gold("Block")} hat", $"if the target has {Gold("Block")}"),
            Cond.TargetNoBlock => T($"wenn das Ziel keinen {Gold("Block")} hat", $"if the target has no {Gold("Block")}"),
            Cond.OneEnemy => T("wenn nur ein Gegner übrig ist", "if there is only one enemy"),
            Cond.TargetAttacks => T("wenn das Ziel angreifen will", "if the target intends to attack"),
            Cond.TargetHasPower => T($"wenn das Ziel {p} hat", $"if the target has {p}"),
            Cond.SelfHasPower => T($"wenn du {p} hast", $"if you have {p}"),
            Cond.TargetDied => T("wenn das Ziel stirbt", "if this kills the target"),
            Cond.NoEnergy => T("wenn du keine Energie übrig hast", "if you have no Energy left"),
            Cond.Chance => T($"mit {n}% Chance", $"{n}% chance"),
            Cond.TurnIs => T($"in Zug {n}", $"on turn {n}"),
            Cond.Elite => T("gegen Eliten", "against Elites"),
            Cond.Boss => T("gegen Bosse", "against Bosses"),
            Cond.EveryNth => T($"jedes {n}. Mal", $"every {n}{Ending(Value(c.N!))} time"),
            Cond.OncePerCombat => T("einmal pro Kampf", "once per combat"),
            Cond.Upgraded => T("wenn verbessert", "if Upgraded"),
            _ => ""
        };
    }

    string ForEach(Each e)
    {
        var p = e.Power == null ? "" : Script.Name(e.Power);
        // "je 5 Block" statt "jeden Block"
        string Per(string de, string en) => e.N == null ? T("für je 1 " + de, "for every " + en) : T($"für je {Of(e.N)} {de}", $"for every {Of(e.N)} {en}");
        return e.Kind switch
        {
            Count.Repeat => T($"{Of(e.N!)} Mal", $"{Of(e.N!)} times"),
            Count.Enemies => T("für jeden Gegner", "for each enemy"),
            Count.Hand => T("für jede Karte auf der Hand", "for each card in Hand"),
            Count.HandAttacks => T("für jeden Angriff auf der Hand", "for each Attack in Hand"),
            Count.HandSkills => T("für jede Fertigkeit auf der Hand", "for each Skill in Hand"),
            Count.PlayedTurn => T("für jede in diesem Zug gespielte Karte", "for each card played this turn"),
            Count.AttacksTurn => T("für jeden in diesem Zug gespielten Angriff", "for each Attack played this turn"),
            Count.SkillsTurn => T("für jede in diesem Zug gespielte Fertigkeit", "for each Skill played this turn"),
            Count.PlayedCombat => T("für jede in diesem Kampf gespielte Karte", "for each card played this combat"),
            Count.DrawPile => T("für jede Karte im Nachziehstapel", "for each card in your Draw Pile"),
            Count.DiscardPile => T("für jede Karte im Ablagestapel", "for each card in your Discard Pile"),
            Count.ExhaustPile => T("für jede erschöpfte Karte", "for each Exhausted card"),
            Count.Energy => T("für jede übrige Energie", "for each Energy left"),
            Count.Stars => T("für jeden Stern", "for each Star"),
            Count.Orbs => T("für jeden Orb", "for each Orb"),
            Count.Relics => T("für jedes Relikt", "for each Relic"),
            Count.Turns => T("für jeden Zug", "for each turn"),
            Count.TargetDebuffs => T("für jeden Debuff des Ziels", "for each debuff on the target"),
            Count.Deck => e.N == null ? T("für jede Karte im Deck", "for each card in your Deck") : T($"für je {Of(e.N)} Karten im Deck", $"for every {Of(e.N)} cards in your Deck"),
            Count.Gold => Per(Gold("Gold"), Gold("Gold")),
            Count.Block => Per(Gold("Block"), Gold("Block")),
            Count.MissingHp => Per("fehlende TP", "missing HP"),
            Count.TargetPower => Per(Gold(p) + " des Ziels", Gold(p) + " on the target"),
            Count.SelfPower => Per(Gold(p), Gold(p)),
            _ => ""
        };
    }

    string What(Act a, Trigger trigger)
    {
        var n = Of(a.N);
        var times = a.Times == null ? "" : T($" {Of(a.Times)} Mal", $" {Of(a.Times)} times");
        var cards = Plural(a.N, T("Karte", "card"), T("Karten", "cards"));
        if (a.Kind is Do.Discard or Do.Exhaust or Do.Upgrade or Do.FromDiscard or Do.FromDraw)
        {
            // "bis zu 2", "1 bis 3" und "seltene Angriffe"
            (n, cards) = (Many(a), a.Limit == Limit.Exact ? Plural(a.N, Noun(a.Filter, Form.One), Noun(a.Filter, Form.Many)) : Noun(a.Filter, Form.Many));
            if (a.Limit == Limit.UpTo) cards = Plural(a.N, Noun(a.Filter, Form.One), Noun(a.Filter, Form.Many));
            if (a.Limit == Limit.AtLeast) cards = Plural(a.N, Noun(a.Filter, Form.One), Noun(a.Filter, Form.Many));
            if (a.Pick == Pick.All && !Empty(a.Filter)) return AllOf(a);
        }
        var hand = Gold(T("Hand", "Hand"));
        switch (a.Kind)
        {
            case Do.Damage:
                return a.Scope switch
                {
                    Scope.Self => T($"Nimm{times} {n} Schaden", $"Take {n} damage{times}"),
                    Scope.All => T($"Füge ALLEN Gegnern{times} {n} Schaden zu", $"Deal {n} damage to ALL enemies{times}"),
                    Scope.Random => T($"Füge{times} einem zufälligen Gegner {n} Schaden zu", $"Deal {n} damage to a random enemy{times}"),
                    _ => T($"Füge{times} {n} Schaden zu", $"Deal {n} damage{times}")
                };
            case Do.Power:
                var p = Gold(Script.Name(a.Power!));
                return a.Scope switch
                {
                    Scope.Self => T($"Erhalte{times} {n} {p}", $"Gain {n} {p}{times}"),
                    Scope.All => T($"Wende{times} auf ALLE Gegner {n} {p} an", $"Apply {n} {p} to ALL enemies{times}"),
                    Scope.Random => T($"Wende{times} auf einen zufälligen Gegner {n} {p} an", $"Apply {n} {p} to a random enemy{times}"),
                    _ => T($"Wende{times} {n} {p} an", $"Apply {n} {p}{times}")
                };
            case Do.LoseHp: return T($"Verliere{times} {n} TP", $"Lose {n} HP{times}");
            case Do.Heal: return T($"Heile{times} {n} TP", $"Heal {n} HP{times}");
            case Do.MaxHp: return T($"Erhöhe deine max. TP um {n}", $"Raise your Max HP by {n}");
            case Do.Block: return T($"Erhalte{times} {n} {Gold("Block")}", $"Gain {n} {Gold("Block")}{times}");
            case Do.DoubleBlock: return T($"Verdopple deinen {Gold("Block")}", $"Double your {Gold("Block")}");
            case Do.Summon: return T($"{Gold("Beschwöre")}{times} {n}", $"{Gold("Summon")} {n}{times}");
            case Do.Draw: return T($"Ziehe{times} {n} {cards}", $"Draw {n} {cards}{times}");
            case Do.Discard:
                return a.Pick switch
                {
                    Pick.All => T($"Wirf deine {hand} ab", $"Discard your {hand}"),
                    Pick.Random => T($"Wirf {n} zufällige {cards} ab", $"Discard {n} {cards} at random"),
                    _ => T($"Wirf {n} {cards} ab", $"Discard {n} {cards}")
                };
            case Do.Exhaust:
                var ex = Gold(T("Erschöpfe", "Exhaust"));
                return a.Pick switch
                {
                    Pick.All => T($"{ex} deine {hand}", $"{ex} your {hand}"),
                    Pick.Random => T($"{ex} {n} zufällige {cards}", $"{ex} {n} {cards} at random"),
                    _ => $"{ex} {n} {cards}"
                };
            case Do.Upgrade:
                var up = Gold(T("Verbessere", "Upgrade"));
                return a.Pick switch
                {
                    Pick.All => T($"{up} ALLE deine {Gold("Handkarten")}", $"{up} ALL cards in your {hand}"),
                    Pick.Random => T($"{up} {n} zufällige {cards} auf der {hand}", $"{up} {n} random {cards} in your {hand}"),
                    _ => T($"{up} {n} {cards} auf der {hand}", $"{up} {n} {cards} in your {hand}")
                };
            case Do.GainEnergy:
                if (_relic) return T($"Erhalte {{energyPrefix:energyIcons({a.N.Base})}}", $"Gain {{energyPrefix:energyIcons({a.N.Base})}}");
                return _card && !a.N.X ? T($"Erhalte {{{a.N.Var}:energyIcons()}}", $"Gain {{{a.N.Var}:energyIcons()}}")
                    : T($"Erhalte {n} Energie", $"Gain {n} Energy");
            case Do.LoseEnergy: return T($"Verliere {n} Energie", $"Lose {n} Energy");
            case Do.GainStars:
                return _card && !a.N.X ? T($"Erhalte {{{a.N.Var}:starIcons()}}", $"Gain {{{a.N.Var}:starIcons()}}")
                    : T($"Erhalte {n} {Plural(a.N, "Stern", "Sterne")}", $"Gain {n} {Plural(a.N, "Star", "Stars")}");
            case Do.GainGold: return T($"Erhalte {n} {Gold("Gold")}", $"Gain {n} {Gold("Gold")}");
            case Do.LoseGold: return T($"Verliere {n} {Gold("Gold")}", $"Lose {n} {Gold("Gold")}");
            case Do.Orb:
                var orb = Script.Orbs.First(o => o.Id == a.Orb);
                return $"{Gold(T("Erschaffe", "Channel"))} {n} {Gold(T(orb.De, orb.En))}";
            case Do.Evoke: return T("Löse deinen nächsten Orb aus", "Evoke your next Orb");
            case Do.AddCard:
                var name = Gold(Safe(a.Card!.Title));
                return a.Pile switch
                {
                    PileType.Draw => T($"Lege {n} {name} in deinen {Gold("Nachziehstapel")}", $"Add {n} {name} into your {Gold("Draw Pile")}"),
                    PileType.Deck => T($"Lege {n} {name} in dein {Gold("Deck")}", $"Add {n} {name} to your {Gold("Deck")}"),
                    PileType.Discard => T($"Lege {n} {name} in deinen {Gold("Ablagestapel")}", $"Add {n} {name} into your {Gold("Discard Pile")}"),
                    _ => T($"Erhalte {n} {name} auf deine {hand}", $"Add {n} {name} into your {hand}")
                };
            case Do.PlayTop: return T($"Spiele die {Plural(a.N, "oberste", $"obersten {n}")} {cards} deines {Gold("Nachziehstapels")}", $"Play the top {Plural(a.N, "card", $"{n} cards")} of your {Gold("Draw Pile")}");
            case Do.FromDiscard:
                return a.Pick == Pick.Random ? T($"Nimm {n} zufällige {cards} aus deinem {Gold("Ablagestapel")} auf die {hand}", $"Put {n} random {cards} from your {Gold("Discard Pile")} into your {hand}")
                    : T($"Nimm {n} {cards} aus deinem {Gold("Ablagestapel")} auf die {hand}", $"Put {n} {cards} from your {Gold("Discard Pile")} into your {hand}");
            case Do.FromDraw:
                return a.Pick == Pick.Random ? T($"Nimm {n} zufällige {cards} aus deinem {Gold("Nachziehstapel")} auf die {hand}", $"Put {n} random {cards} from your {Gold("Draw Pile")} into your {hand}")
                    : T($"Nimm {n} {cards} aus deinem {Gold("Nachziehstapel")} auf die {hand}", $"Put {n} {cards} from your {Gold("Draw Pile")} into your {hand}");
            case Do.CheaperThis: return T($"Diese Karte kostet in diesem Kampf {n} weniger", $"This card costs {n} less this combat");
            case Do.StrongerThis: return T($"Erhöhe den Schaden dieser Karte in diesem Kampf um {n}", $"Increase this card's damage by {n} this combat");
            case Do.EndTurn: return T("Beende deinen Zug", "End your turn");
            case Do.ChooseNew:
                var goal = Script.Outside(trigger) ? "" : T($" für deine {hand}", $" for your {hand}");
                return a.Filter.Names.Count > 0
                    ? T($"Wähle{times} {Many(a)} aus: {Names(a.Filter)}{goal}", $"Choose{times} {Many(a)} from: {Names(a.Filter)}{goal}")
                    : T($"Wähle{times} {Many(a)} aus {Of(a.From!)} {Noun(a.Filter, Form.From)}{goal}", $"Choose{times} {Many(a)}{(a.Limit == Limit.Any ? "" : " of")} {Of(a.From!)} {Noun(a.Filter, Form.From)}{goal}");
            case Do.RandomNew:
                var where = Script.Outside(trigger) ? "" : T($" auf die {hand}", $" into your {hand}");
                return T($"Erhalte{times} {n} zufällige{(a.Filter.Type is CardType.Attack or CardType.Curse ? Plural(a.N, "n", "") : "")} {Plural(a.N, Noun(a.Filter, Form.One), Noun(a.Filter, Form.Many))}{where}",
                    $"Gain {n} random {Plural(a.N, Noun(a.Filter, Form.One), Noun(a.Filter, Form.Many))}{where}{times}");
            case Do.DeckRemove or Do.DeckUpgrade or Do.DeckTransform or Do.DeckCopy:
                if (a.Pick == Pick.All) return AllOf(a);
                var one = Plural(a.N, Noun(a.Filter, Form.One), Noun(a.Filter, Form.Many));
                if (a.Limit is Limit.Range or Limit.Any) one = Noun(a.Filter, Form.Many);
                var any = a.Pick == Pick.Random ? T("zufällige" + (a.Filter.Type is CardType.Attack or CardType.Curse ? Plural(a.N, "n", "") : "") + " ", "random ") : "";
                return $"{Verb(a.Kind)}{T(times, "")} {Many(a)} {any}{one}{T("", times)}";
            case Do.CardReward:
                var special = Empty(a.Filter) && a.From!.Base == 3 ? "" : T($" mit {Of(a.From!)} {Noun(a.Filter, Form.From)}", $" with {Of(a.From!)} {Noun(a.Filter, Form.From)}");
                return T($"Erhalte{times} {n} {Plural(a.N, "Kartenbelohnung", "Kartenbelohnungen")}{special}", $"Gain {n} card {Plural(a.N, "reward", "rewards")}{special}{times}");
            case Do.GainPotion: return T($"Erhalte{times} {n} {Plural(a.N, "zufälligen Trank", "zufällige Tränke")}", $"Gain {n} random {Plural(a.N, "potion", "potions")}{times}");
            case Do.PotionSlot: return T($"Erhalte{times} {n} {Plural(a.N, "Trankplatz", "Trankplätze")}", $"Gain {n} potion {Plural(a.N, "slot", "slots")}{times}");
            case Do.ChooseRelic:
                var (rare, rareEn) = a.RelicRarity switch
                {
                    MegaCrit.Sts2.Core.Entities.Relics.RelicRarity.Common => ("gewöhnlichen ", "common "),
                    MegaCrit.Sts2.Core.Entities.Relics.RelicRarity.Uncommon => ("ungewöhnlichen ", "uncommon "),
                    MegaCrit.Sts2.Core.Entities.Relics.RelicRarity.Rare => ("seltenen ", "rare "),
                    _ => ("", "")
                };
                return T($"Wähle{times} {Many(a)} aus {Of(a.From!)} {rare}Relikten", $"Choose{times} {Many(a)}{(a.Limit == Limit.Any ? "" : " of")} {Of(a.From!)} {rareEn}relics");
            case Do.GainRelic:
                if (a.Relic != null) return T($"Erhalte das Relikt {Gold(Safe(a.Relic.Title.GetFormattedText()))}", $"Gain the relic {Gold(Safe(a.Relic.Title.GetFormattedText()))}");
                var (de1, de2, en) = a.RelicRarity switch
                {
                    MegaCrit.Sts2.Core.Entities.Relics.RelicRarity.Common => ("gewöhnliches ", "gewöhnliche ", "common "),
                    MegaCrit.Sts2.Core.Entities.Relics.RelicRarity.Uncommon => ("ungewöhnliches ", "ungewöhnliche ", "uncommon "),
                    MegaCrit.Sts2.Core.Entities.Relics.RelicRarity.Rare => ("seltenes ", "seltene ", "rare "),
                    _ => ("", "", "")
                };
                return T($"Erhalte{times} {n} {Plural(a.N, $"zufälliges {de1}Relikt", $"zufällige {de2}Relikte")}", $"Gain {n} random {en}{Plural(a.N, "relic", "relics")}{times}");
            default: return "";
        }
    }

    // ---------- Kartenauswahl in Worten ----------

    public static string Plain(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\[img\].*?\[/img\]|\[/?\w+\]", "");
    static bool Empty(Filter f) => f.Plain && !f.Colorless && !f.Others && !f.Upgraded;
    static string Ending(int n) => (n % 100 is 11 or 12 or 13 ? 0 : n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
    static string Names(Filter f) => string.Join(", ", f.Names.Select(x => Gold(Safe(x))));
    static string Verb(Do kind) => kind switch
    {
        Do.DeckRemove => T("Entferne", "Remove"), Do.DeckTransform => Gold(T("Verwandle", "Transform")),
        Do.DeckCopy => T("Dupliziere", "Duplicate"), Do.Exhaust => Gold(T("Erschöpfe", "Exhaust")),
        _ => Gold(T("Verbessere", "Upgrade"))
    };

    string Many(Act a) => a.Limit switch
    {
        Limit.UpTo => T($"bis zu {Of(a.N)}", $"up to {Of(a.N)}"),
        Limit.AtLeast => T($"mindestens {Of(a.N)}", $"at least {Of(a.N)}"),
        Limit.Range => T($"{Of(a.N)} bis {Of(a.To!)}", $"{Of(a.N)} to {Of(a.To!)}"),
        Limit.Any => T("beliebig viele", "any number of"),
        _ => Of(a.N)
    };

    string AllOf(Act a)
    {
        _all = true;
        var noun = Noun(a.Filter, Form.From);
        _all = false;
        var all = $"{T("ALLE", "ALL")} {noun}";
        switch (a.Kind)
        {
            case Do.Discard: return T($"Wirf {all} auf der {Gold("Hand")} ab", $"Discard {all} in your {Gold("Hand")}");
            case Do.Exhaust or Do.Upgrade: return $"{Verb(a.Kind)} {all} {T($"auf der {Gold("Hand")}", $"in your {Gold("Hand")}")}";
            case Do.FromDiscard: return T($"Hole {all} aus deinem {Gold("Ablagestapel")}", $"Put {all} from your {Gold("Discard Pile")} into your {Gold("Hand")}");
            case Do.FromDraw: return T($"Hole {all} aus deinem {Gold("Nachziehstapel")}", $"Put {all} from your {Gold("Draw Pile")} into your {Gold("Hand")}");
        }
        return $"{Verb(a.Kind)} {T("ALLE", "ALL")} {noun}{(a.Kind >= Do.DeckRemove ? T($" in deinem {Gold("Deck")}", $" in your {Gold("Deck")}") : "")}";
    }

    // One: "1 seltenen Angriff", Many: "2 seltene Angriffe", From: "aus 3 seltenen Angriffen", "ALLE seltenen Angriffe"
    enum Form { One, Many, From }

    string Noun(Filter f, Form form)
    {
        if (f.Names.Count > 0) return Names(f);
        var masculine = f.Type is CardType.Attack or CardType.Curse;
        var words = new List<string>();
        void Word(string de, string en) => words.Add(T(de + (form == Form.From || form == Form.One && masculine ? "en" : "e"), en));
        if (f.Upgraded) Word("verbessert", "Upgraded");
        switch (f.Rarity)
        {
            case CardRarity.Common: Word("gewöhnlich", "Common"); break;
            case CardRarity.Uncommon: Word("ungewöhnlich", "Uncommon"); break;
            case CardRarity.Rare: Word("selten", "Rare"); break;
        }
        if (f.Colorless) Word("farblos", "Colorless");
        var basic = f.Rarity == CardRarity.Basic;
        words.Add((f.Type, form) switch
        {
            (CardType.Attack, Form.One) => T("Angriff", "Attack"), (CardType.Attack, Form.Many) => T("Angriffe", "Attacks"), (CardType.Attack, _) => T(_all ? "Angriffe" : "Angriffen", "Attacks"),
            (CardType.Skill, Form.One) => T("Fertigkeit", "Skill"), (CardType.Skill, _) => T("Fertigkeiten", "Skills"),
            (CardType.Power, Form.One) => T("Macht", "Power"), (CardType.Power, Form.Many) => T("Mächte", "Powers"), (CardType.Power, _) => T(_all ? "Mächte" : "Mächten", "Powers"),
            (CardType.Curse, Form.One) => T("Fluch", "Curse"), (CardType.Curse, Form.Many) => T("Flüche", "Curses"), (CardType.Curse, _) => T(_all ? "Flüche" : "Flüchen", "Curses"),
            (CardType.Status, Form.One) => T("Statuskarte", "Status card"), (CardType.Status, _) => T("Statuskarten", "Status cards"),
            (_, Form.One) => basic ? T("Basiskarte", "Basic card") : T("Karte", "card"),
            _ => basic ? T("Basiskarten", "Basic cards") : T("Karten", "cards")
        });
        if (f.Others) words.Add(T("anderer Charaktere", "from other characters"));
        return string.Join(" ", words);
    }
    bool _all; // "ALLE Flüche" statt "aus 3 Flüchen"

    // Überschrift der Kartenauswahl
    public static string Prompt(Do kind, int min, int max)
    {
        var n = min == max ? $"{max}" : min == 0 ? T($"bis zu {max}", $"up to {max}") : T($"{min} bis {max}", $"{min} to {max}");
        var cards = max == 1 ? T("Karte", "card") : T("Karten", "cards");
        return T($"Wähle [blue]{n}[/blue] {cards}", $"Choose [blue]{n}[/blue] {cards}") + kind switch
        {
            Do.DeckRemove => T(" zum Entfernen", " to remove"), Do.DeckUpgrade or Do.Upgrade => T(" zum Verbessern", " to upgrade"),
            Do.DeckTransform => T(" zum Verwandeln", " to transform"), Do.DeckCopy => T(" zum Duplizieren", " to duplicate"),
            Do.Discard => T(" zum Abwerfen", " to discard"), Do.Exhaust => T(" zum Erschöpfen", " to exhaust"), _ => ""
        } + ".";
    }

    static readonly HashSet<string> Tags = new() { "gold", "blue", "red", "green", "purple", "orange", "aqua", "pink", "sine", "jitter", "thinky_dots", "b", "i", "u" };

    // Ein selbst geschriebener Text. Das Spiel verträgt keine offenen oder falsch verschachtelten Marken,
    // beim Tippen gibt es die aber ständig. Fehlendes wird ergänzt, Unbekanntes erscheint als normaler Text.
    public static string Own(string text)
    {
        var open = new Stack<string>();
        var result = Regex.Replace(Safe(text.Trim()), @"\[img\](?<img>res://images/packed/sprite_fonts/\w+\.png)\[/img\]|\[(?:lb|rb)\]|\[(?<end>/?)(?<tag>\w+)\]|\[", m =>
        {
            if (m.Groups["img"].Success) return Godot.ResourceLoader.Exists(m.Groups["img"].Value) ? m.Value : "";
            if (m.Value is "[lb]" or "[rb]") return m.Value;
            var tag = m.Groups["tag"].Value;
            if (!Tags.Contains(tag)) return "[lb]" + m.Value[1..];
            if (m.Groups["end"].Value == "") { open.Push(tag); return m.Value; }
            if (!open.Contains(tag)) return "";
            var closed = "";
            while (open.Pop() is var top) { closed += $"[/{top}]"; if (top == tag) break; }
            return closed;
        });
        return result + string.Concat(open.Select(t => $"[/{t}]"));
    }

    // Geschweifte Klammern haben in den Spieltexten eine eigene Bedeutung
    public static string Safe(string s) => s.Replace('{', '(').Replace('}', ')');
}
