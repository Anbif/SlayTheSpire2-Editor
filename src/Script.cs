using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using static CardCreator.Lang;

namespace CardCreator;

// Die Textsprache für Kartenfunktionen. Jede Zeile ist eine Regel:
//   [Auslöser:] [Bedingung:] [Für jede …:] Aktion. Aktion.
// Deutsch und Englisch werden immer beide verstanden.

enum Trigger
{
    Play, TurnStart, TurnEnd, NextTurn, CardPlayed, AttackPlayed, SkillPlayed, PowerPlayed,
    CardDrawn, CardDiscarded, CardExhausted, BlockGained, HpLost, EnemyDied, HandEmptied, Shuffled,
    SelfDrawn, SelfDiscarded, SelfExhausted, SelfInHand,
    // Ab hier nur für Relikte
    Obtained, CombatStart, CombatEnd, RoomEntered, ShopEntered, RestEntered, Rested, ActEntered, PotionUsed
}

enum Cond
{
    HandEmpty, HandAtLeast, HandAtMost, DrawEmpty, DiscardEmpty, FirstCard, PlayedAtLeast, HpBelow, HpFull,
    HasBlock, NoBlock, TargetHasBlock, TargetNoBlock, OneEnemy, TargetAttacks, TargetHasPower, SelfHasPower,
    TargetDied, NoEnergy, Chance, Upgraded, TurnIs, Elite, Boss, EveryNth, OncePerCombat
}

enum Count
{
    Repeat, Enemies, Hand, HandAttacks, HandSkills, PlayedTurn, AttacksTurn, SkillsTurn, PlayedCombat,
    DrawPile, DiscardPile, ExhaustPile, Energy, Stars, Orbs, Relics, TargetDebuffs, Block, MissingHp,
    TargetPower, SelfPower, Turns, Deck, Gold
}

enum Do
{
    Damage, LoseHp, Heal, MaxHp, Block, DoubleBlock, Draw, Discard, Exhaust, Upgrade, GainEnergy, LoseEnergy,
    GainStars, GainGold, LoseGold, Power, Orb, Evoke, AddCard, PlayTop, FromDiscard, FromDraw, CheaperThis, StrongerThis, EndTurn,
    ChooseNew, RandomNew, GainPotion, Summon,
    // Ab hier nur außerhalb des Kampfes, wirkt auf das Deck oder den Besitz
    DeckRemove, DeckUpgrade, DeckTransform, DeckCopy, CardReward, GainRelic, PotionSlot, ChooseRelic
}

enum Scope { None, Target, All, Random, Self }
enum Pick { Choose, Random, All }
// Wie viele Karten gewählt werden: genau 2, bis zu 2, mindestens 2, 1 bis 3, beliebig viele
enum Limit { Exact, UpTo, AtLeast, Range, Any }

// Welche Karten gemeint sind: "seltene Angriffe", "Flüche", "Schlag" …
class Filter
{
    public CardType? Type;
    public CardRarity? Rarity;
    public bool Colorless, Others, Upgraded;
    public List<string> Names = new();
    public List<ModelId> Ids = new(); // dieselben Karten, unabhängig von der Sprache

    public bool Plain => Type == null && Rarity == null && Names.Count == 0;

    public bool Fits(CardModel c) => (Type == null || c.Type == Type) && (Rarity == null || c.Rarity == Rarity)
        && (Names.Count == 0 || Ids.Contains(c.Id) || c is not CustomCard && Names.Any(n => string.Equals(n, (c.IsMutable ? c.CanonicalInstance : c).Title, StringComparison.CurrentCultureIgnoreCase)));
    // Für Karten, die der Spieler schon hat. Bei neuen Karten heißt das: aus diesem Vorrat, schon verbessert.
    public bool FitsOwned(CardModel c) => Fits(c) && (!Upgraded || c.IsUpgraded)
        && (!Colorless || c.Pool is MegaCrit.Sts2.Core.Models.CardPools.ColorlessCardPool);
}

// Zahl mit optionalem Wert nach der Verbesserung: 6 (9), oder X, auch gerechnet: X * 4 (6) + 2
record Num(int Base, int Up, bool X = false)
{
    public string Var = ""; // Name der Variable auf der Karte
    public Num? Mul, Plus;  // nur bei X
    public bool Minus;      // Plus wird abgezogen
}

record Check(Cond Kind, Num? N = null, PowerModel? Power = null);
record Each(Count Kind, Num? N = null, PowerModel? Power = null);

class Act
{
    public Do Kind;
    public Num N = new(1, 1);
    public Num? Times;
    public Scope Scope;
    public Pick Pick;
    public PowerModel? Power;
    public CardModel? Card;
    public PileType Pile = PileType.Hand;
    public string Orb = "";
    public Limit Limit;
    public Num? To;              // "1 bis 3": die obere Zahl
    public Num? From;            // "aus 5"
    public Filter Filter = new();
    public RelicModel? Relic;
    public MegaCrit.Sts2.Core.Entities.Relics.RelicRarity? RelicRarity;
}

class Rule
{
    public Trigger Trigger;
    public bool Else;
    public List<Check> Checks = new();
    public Each? Each;
    public List<Act> Acts = new();
}

class Script
{
    public List<Rule> Rules = new();
    public List<Check> PlayableIf = new();
    public List<CardKeyword> Keywords = new();
    public List<string> Errors = new();
    public List<Num> Numbers = new();

    public IEnumerable<Act> Acts => Rules.SelectMany(r => r.Acts);
    public IEnumerable<Rule> On(Trigger t) => Rules.Where(r => r.Trigger == t);
    // Regeln, die nach dem Ausspielen als Macht weiterwirken
    public static bool Lasting(Trigger t) => t is > Trigger.Play and < Trigger.SelfDrawn;

    // Auslöser, bei denen kein Kampf läuft
    public static bool Outside(Trigger t) => t is Trigger.Obtained or Trigger.CombatEnd or Trigger.RoomEntered or Trigger.ShopEntered
        or Trigger.RestEntered or Trigger.Rested or Trigger.ActEntered;
    public static bool RelicOnly(Trigger t) => t >= Trigger.Obtained;

    // ---------- Namen aus dem Spiel ----------

    // Zustände mit einer einfachen Zahl, die ohne weitere Angaben funktionieren
    static readonly string[] PowerIds =
    {
        "STRENGTH", "DEXTERITY", "WEAK", "VULNERABLE", "FRAIL", "POISON", "REGEN", "THORNS", "PLATING", "ARTIFACT",
        "BUFFER", "INTANGIBLE", "RITUAL", "VIGOR", "FOCUS", "DOOM", "BLUR", "BARRICADE", "NO_DRAW", "RAGE",
        "DEMON_FORM", "NOXIOUS_FUMES", "JUGGERNAUT", "FEEL_NO_PAIN", "DARK_EMBRACE", "AFTERIMAGE", "ENVENOM",
        "ACCURACY", "INFINITE_BLADES", "SLOW", "CONSTRICT", "DOUBLE_DAMAGE", "DUPLICATION", "FREE_ATTACK",
        "FREE_SKILL", "FREE_POWER", "RETAIN_HAND", "FLAME_BARRIER", "RUPTURE", "CORRUPTION", "ECHO_FORM",
        "BURST", "STORM", "LOOP", "CREATIVE_AI", "ACCELERANT"
    };

    static List<PowerModel>? _powers;
    static List<(string Name, PowerModel Power)>? _powerNames;
    static string _namesFor = "";

    public static List<PowerModel> Powers => _powers ??= PowerIds
        .Select(id => ModelDb.GetByIdOrNull<PowerModel>(new ModelId("POWER", id + "_POWER")))
        .Where(p => p != null).ToList()!;

    public static string Name(PowerModel p) => p.Title.GetFormattedText();

    // Beim Lesen der Sammlung eines Mitspielers gelten dessen Namen, denn er spielt vielleicht in einer anderen Sprache
    public static Collection? Home;
    // Merkt sich beim Verpacken der eigenen Sammlung, was die Namen bedeuten
    public static Dictionary<string, string>? Used;

    public static List<(string Name, PowerModel Power)> PowerNames
    {
        get
        {
            if (Home != null) return Home.PowerNames;
            var language = LocManager.Instance?.Language ?? "";
            if (_powerNames != null && _namesFor == language) return _powerNames;
            var names = new List<(string, PowerModel)>();
            foreach (var p in Powers)
            {
                names.Add((Name(p).ToLowerInvariant(), p));
                names.Add((p.Id.Entry.Replace("_POWER", "").Replace('_', ' ').ToLowerInvariant(), p));
            }
            void Alias(string id, params string[] aliases)
            {
                if (Powers.FirstOrDefault(p => p.Id.Entry == id + "_POWER") is { } power)
                    names.AddRange(aliases.Select(a => (a, power)));
            }
            Alias("STRENGTH", "stärke"); Alias("DEXTERITY", "geschicklichkeit", "geschick");
            Alias("WEAK", "schwach", "schwäche"); Alias("VULNERABLE", "verwundbar", "verwundbarkeit");
            Alias("FRAIL", "gebrechlich", "gebrechlichkeit"); Alias("POISON", "gift"); Alias("THORNS", "stacheln", "dornen");
            Alias("REGEN", "erholen", "regeneration"); Alias("PLATING", "panzerung"); Alias("ARTIFACT", "artefakt");
            // Längste zuerst, damit "Doppelter Schaden" nicht an einem kürzeren Namen hängen bleibt
            _powerNames = names.Distinct().OrderByDescending(n => n.Item1.Length).ToList();
            _namesFor = language;
            return _powerNames;
        }
    }

    static PowerModel? FindPower(string name) =>
        PowerNames.FirstOrDefault(n => n.Name == name.Trim()).Power;

    static T? Look<T>(string kind, string name, Func<string, T?> search) where T : AbstractModel
    {
        if (Home != null) return Home.Find<T>(kind, name);
        var found = search(name);
        if (found != null) Used?.TryAdd(kind + name.Trim().ToLowerInvariant(), found.Id.Category + "." + found.Id.Entry);
        return found;
    }

    public static CardModel? FindCard(string name) => Look("card:", name, SearchCard);
    public static RelicModel? FindRelic(string name) => Look("relic:", name, SearchRelic);

    static CardModel? SearchCard(string name)
    {
        name = name.Trim();
        bool Same(string title) => string.Equals(title, name, StringComparison.CurrentCultureIgnoreCase);
        return Store.Cards.FirstOrDefault(d => Same(d.Title)) is { } own
            ? CustomCard.Of(own)
            : ModelDb.AllCards.FirstOrDefault(c => Same(c.Title) || Same(c.Id.Entry.Replace('_', ' ')));
    }

    static RelicModel? SearchRelic(string name)
    {
        name = name.Trim();
        bool Same(string title) => string.Equals(title, name, StringComparison.CurrentCultureIgnoreCase);
        return Store.Relics.FirstOrDefault(d => Same(d.Title)) is { } own
            ? CustomRelic.Of(own)
            : ModelDb.AllRelics.Concat(ModelDb.AllAncients.SelectMany(AncientRelics)).FirstOrDefault(c => Same(c.Title.GetFormattedText()) || Same(c.Id.Entry.Replace('_', ' ')));
    }

    static IEnumerable<RelicModel> AncientRelics(AncientEventModel ancient)
    {
        try { return ancient.AllPossibleOptions.Select(o => o.Relic?.CanonicalInstance).OfType<RelicModel>().ToList(); }
        catch { return Array.Empty<RelicModel>(); } // manche Ahnen brauchen dafür einen Spieler
    }

    public static readonly (string Id, string De, string En)[] Orbs =
    {
        ("LIGHTNING_ORB", "Blitz", "Lightning"), ("FROST_ORB", "Frost", "Frost"),
        ("DARK_ORB", "Schatten", "Dark"), ("PLASMA_ORB", "Plasma", "Plasma"), ("GLASS_ORB", "Glas", "Glass")
    };

    // ---------- Lesen ----------

    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    // X, X * 4, 4 * X, jeweils mit "+ 2" oder "- 2" dahinter oder "2 +" davor
    const string XMul = @"(?<xm>\d{1,4})(?:\s*\(\s*(?<xmu>\d{1,4})\s*\))?";
    const string XPlus = @"(?<xa>\d{1,4})(?:\s*\(\s*(?<xau>\d{1,4})\s*\))?";
    const string XCore = @"(?:(?<x>\bx\b)(?:\s*\*\s*" + XMul + @")?|" + XMul + @"\s*\*\s*(?<x>x\b))";
    const string XN = "(?:" + XPlus + @"\s*\+\s*" + XCore + "|" + XCore + @"(?:\s*(?<xo>[+-])\s*" + XPlus + ")?)";
    const string N = "(?:" + XN + @"|(?<n>\d{1,4})(?:\s*\(\s*(?<u>\d{1,4})\s*\))?)";
    const string When = @"(?:(?:immer|jedes mal|nur)?,? ?(?:wenn|falls|sobald)|whenever|when|if|each time) ";
    const string Every = @"(?:(?:für |pro )?jede[nrsm]? |für alle |pro |für je |je |for (?:each|every) |per )";
    const string InHand = @"(?:(?:auf|in) (?:der |deiner |die )?hand|in (?:your |the )?hand)";
    const string ThisTurn = @"(?: (?:in diesem zug|diesen zug|im zug|this turn))?";

    static readonly (string Pattern, Trigger Trigger)[] TriggerPatterns =
    {
        (@"bei(?:m)? (?:erhalt|aufheben|aufnehmen|einsammeln)|(?:when|if) (?:you )?(?:pick(?:ed)? (?:this )?up|obtain(?:ed)?(?: this)?)|(?:up)?on pick ?up|" + When + @"du (?:dieses |das )?(?:relikt|artefakt) (?:erhältst|bekommst|aufhebst|nimmst)|" + When + "you (?:get|obtain|pick up) this(?: relic)?", Trigger.Obtained),
        (@"(?:immer |jeweils )?(?:zu|am|zum) (?:beginn|anfang|start) (?:des|jedes|eines) kampfe?s|(?:zu |am )?kampf(?:beginn|anfang|start)|at the (?:start|beginning) of (?:each |every |the )?combat|(?:each|every) combat|jeden kampf", Trigger.CombatStart),
        (@"(?:immer |jeweils )?(?:am|zum) ende (?:des|jedes|eines) kampfe?s|(?:am )?kampfende|nach (?:jedem|dem|einem) kampf|at the end of (?:each |every )?combat|after (?:each |every )?combat|" + When + "du einen kampf gewinnst|" + When + "you win a combat", Trigger.CombatEnd),
        (When + @"du (?:einen |den )?(?:laden|shop|händler) (?:betrittst|besuchst)|(?:beim|bei jedem) händler|" + When + "you (?:enter|visit) (?:a |the )?(?:shop|merchant)", Trigger.ShopEntered),
        (When + @"du (?:einen |den )?(?:rastplatz|lagerplatz|ruheplatz) (?:betrittst|erreichst|besuchst)|" + When + "you (?:enter|visit|reach) (?:a |the )?rest site", Trigger.RestEntered),
        (When + @"du (?:dich )?(?:rastest|ausruhst|schläfst|ruhst)|" + When + "you rest", Trigger.Rested),
        (When + @"du (?:einen |den )?(?:neuen |nächsten )?raum betrittst|(?:jeden|in jedem) raum|" + When + "you enter a (?:new )?room", Trigger.RoomEntered),
        (@"zu beginn (?:jedes|eines) (?:neuen )?(?:akte?s)|" + When + @"du einen (?:neuen )?akt (?:betrittst|erreichst|beginnst)|at the (?:start|beginning) of each act|" + When + "you enter a new act", Trigger.ActEntered),
        (When + @"du einen trank (?:benutzt|trinkst|verwendest)|" + When + "you (?:use|drink) a potion", Trigger.PotionUsed),
        (@"(?:immer |jeweils )?(?:zu|am|zum) (?:beginn|anfang|start) (?:deines |jedes |eines |des |deiner |jeder )?(?:zuge?s|runde)|(?:zu |am )?(?:zug|runden)(?:beginn|anfang|start)|jeden zug|jede runde|at the (?:start|beginning) of (?:your|each|every) turn|(?:each|every) turn", Trigger.TurnStart),
        (@"(?:immer |jeweils )?(?:zu|am|zum) ende (?:deines |jedes |eines |des |deiner |jeder )?(?:zuge?s|runde)|am (?:zug|runden)ende|at the end of (?:your|each|every) turn", Trigger.TurnEnd),
        (@"(?:(?:im|zu beginn des|zu beginn deines|am anfang deines) nächsten zug(?:es|s)?|nächster zug|(?:on |at the start of )?(?:your )?next turn)", Trigger.NextTurn),
        (When + @"(?:du )?(?:einen |eine )?(?:angriff|attacke|angriffskarte)s? (?:aus)?(?:ge)?spiel(?:st|t wird)|" + When + "you play an attack", Trigger.AttackPlayed),
        (When + @"(?:du )?(?:eine )?(?:fertigkeit|skill) (?:aus)?(?:ge)?spiel(?:st|t wird)|" + When + "you play a skill", Trigger.SkillPlayed),
        (When + @"(?:du )?(?:eine )?(?:macht|macht-karte|machtkarte) (?:aus)?(?:ge)?spiel(?:st|t wird)|" + When + "you play a power", Trigger.PowerPlayed),
        (When + @"(?:du )?eine karte (?:aus)?(?:ge)?spiel(?:st|t wird)|" + When + "you play a card", Trigger.CardPlayed),
        (When + @"(?:du )?diese karte (?:ziehst|gezogen wird)|" + When + "(?:you draw this card|this card is drawn|this is drawn)", Trigger.SelfDrawn),
        (When + @"(?:du )?diese karte (?:abwirfst|abgeworfen wird)|" + When + "(?:you discard this card|this card is discarded|this is discarded)", Trigger.SelfDiscarded),
        (When + @"(?:du )?diese karte (?:erschöpfst|erschöpft(?: wird)?)|" + When + "(?:you exhaust this card|this card is exhausted|this is exhausted)", Trigger.SelfExhausted),
        (@"(?:am zugende|am ende (?:deines|des) zuge?s) " + InHand + @"|at the end of your turn in hand|" + When + @"diese karte am (?:zugende|ende (?:deines|des) zuge?s) " + InHand + " ist", Trigger.SelfInHand),
        (When + @"(?:du )?eine karte (?:ziehst|gezogen wird)|" + When + "you draw a card", Trigger.CardDrawn),
        (When + @"(?:du )?eine karte (?:abwirfst|abgeworfen wird)|" + When + "you discard a card", Trigger.CardDiscarded),
        (When + @"(?:du )?eine karte (?:erschöpfst|erschöpft(?: wird)?)|" + When + "(?:you exhaust a card|a card is exhausted)", Trigger.CardExhausted),
        (When + @"du block (?:erhältst|bekommst)|" + When + "you gain block", Trigger.BlockGained),
        (When + @"du (?:schaden (?:nimmst|erleidest|bekommst)|(?:tp|hp|leben) verlierst)|" + When + "you (?:take damage|lose hp)", Trigger.HpLost),
        (When + @"ein gegner (?:stirbt|besiegt wird)|" + When + "an enemy dies", Trigger.EnemyDied),
        (@"(?:immer |sobald |jedes mal )?,?(?:wenn )?(?:deine |die )?hand leer wird|whenever your hand becomes empty", Trigger.HandEmptied),
        (When + @"du (?:deinen |den )?(?:nachziehstapel |ablagestapel )?(?:neu )?mischst|" + When + "you shuffle(?: your draw pile)?", Trigger.Shuffled),
    };

    const string Foe = @"(?:das ziel|der gegner|ein gegner|dein ziel|the target|the enemy|an enemy)";

    static readonly (string Pattern, Cond Cond)[] CondPatterns =
    {
        (@"jede[srn]? (?<n>\d{1,3})\. ?mal|every (?<n>\d{1,3})(?:st|nd|rd|th) time|" + N + @" ?mal zählen", Cond.EveryNth),
        (@"(?:nur )?(?:einmal|1 ?mal) (?:pro|je|in jedem) kampf|(?:only )?once (?:per|each) combat", Cond.OncePerCombat),
        (@"(?:nur )?(?:im |in )(?<n>\d{1,3})\. ?zug|(?:nur )?in zug (?<n>\d{1,3})|(?:only )?on turn (?<n>\d{1,3})", Cond.TurnIs),
        (@"(?:nur )?(?:gegen (?:eliten?|elitegegner)|im elitekampf|in elitekämpfen)|(?:only )?(?:against|in) elites?(?: combats?)?", Cond.Elite),
        (@"(?:nur )?(?:gegen (?:den |einen )?boss(?:e|en)?|im bosskampf|in bosskämpfen)|(?:only )?(?:against|in) (?:the |a )?boss(?:es)?(?: combats?)?", Cond.Boss),
        (When + @"(?:du )?(?:keine (?:andere |weitere )?(?:karten?|handkarten?)(?: mehr)?(?: " + InHand + @")?(?: ist| sind| hast| hältst)?|(?:deine |die )?hand leer(?: ist)?)|" + When + "(?:(?:there are |you have )?no (?:other )?cards " + InHand + "|your hand is empty)", Cond.HandEmpty),
        (When + @"(?:du )?mindestens " + N + @" (?:karten " + InHand + @"|handkarten)(?: hast| sind)?|" + When + "(?:you have )?at least " + N + " cards " + InHand, Cond.HandAtLeast),
        (When + @"(?:du )?höchstens " + N + @" (?:karten? " + InHand + @"|handkarten?)(?: hast| sind)?|" + When + "(?:you have )?at most " + N + " cards? " + InHand, Cond.HandAtMost),
        (When + @"(?:keine karten (?:im|in deinem) nachziehstapel(?: sind)?|(?:dein |der )?nachziehstapel leer(?: ist)?)|" + When + "(?:your )?draw pile is empty", Cond.DrawEmpty),
        (When + @"(?:keine karten (?:im|in deinem) ablagestapel(?: sind)?|(?:dein |der )?ablagestapel leer(?: ist)?)|" + When + "(?:your )?discard pile is empty", Cond.DiscardEmpty),
        (When + @"(?:dies |das |diese karte )?(?:die |deine )?erste karte(?: (?:in diesem|im|dieses|des|deines) zuge?s?)?(?: ist)?|" + When + "this is (?:the|your) first card(?: played)?(?: this turn)?", Cond.FirstCard),
        (When + @"(?:du )?(?:in diesem zug )?(?:schon |bereits )?mindestens " + N + @" karten" + ThisTurn + @" (?:aus)?gespielt(?: hast| wurden)?|" + When + "(?:you(?: have|'ve)? )?played at least " + N + " cards" + ThisTurn, Cond.PlayedAtLeast),
        (When + @"(?:du )?(?:weniger als|unter) " + N + @" ?% (?:deiner )?(?:tp|hp|leben)(?: hast| bist)?|" + When + @"(?:deine )?(?:tp|hp) unter " + N + @" ?%(?: sind| liegen)?|" + When + "(?:you(?:r hp is| have| are)? )?(?:below|less than) " + N + " ?%(?: hp)?", Cond.HpBelow),
        (When + @"(?:du )?volle (?:tp|hp|leben)(?: hast)?|" + When + "(?:you(?: have| are at)? )?full hp", Cond.HpFull),
        (When + @"du keinen block hast|" + When + "you have no block", Cond.NoBlock),
        (When + @"du block hast|" + When + "you have block", Cond.HasBlock),
        (When + Foe + @" (?:keinen block hat|has no block)", Cond.TargetNoBlock),
        (When + Foe + @" (?:block hat|has block)", Cond.TargetHasBlock),
        (When + @"(?:nur (?:noch )?ein gegner(?: übrig)?(?: ist| lebt| da ist)?|(?:there is )?only one enemy(?: left)?)", Cond.OneEnemy),
        (When + Foe + @" (?:angreift|angreifen will|angreifen möchte|attacks|intends to attack|wants to attack)", Cond.TargetAttacks),
        (When + Foe + @" (?:dadurch |dabei |hierdurch )?(?:stirbt|getötet wird|dies)|(?:bei|wenn|falls) tödlich|if fatal|" + When + "(?:du )?(?:das ziel|den gegner) (?:dadurch |dabei )?tötest|" + When + "this kills(?: the (?:target|enemy))?", Cond.TargetDied),
        (When + @"(?:du )?keine energie(?: mehr)?(?: übrig)?(?: hast)?|" + When + "you have no energy(?: left)?", Cond.NoEnergy),
        (@"(?:mit (?:einer )?|zu |with (?:a )?)?" + N + @" ?%(?: ?-?(?:chance|wahrscheinlichkeit|ige[rn]? chance|ige[rn]? wahrscheinlichkeit))?", Cond.Chance),
        (When + @"(?:diese karte )?(?:verbessert|upgraded)(?: ist)?|" + When + "this(?: card)? is upgraded", Cond.Upgraded),
        (When + Foe + @" (?<p>.+?) (?:hat|ist)|" + When + Foe + " (?:has|is) (?<p>.+)", Cond.TargetHasPower),
        (When + @"du (?<p>.+?) (?:hast|bist)|" + When + "you (?:have|are) (?<p>.+)", Cond.SelfHasPower),
    };

    static readonly (string Pattern, Count Count)[] EachPatterns =
    {
        (Every + @"(?:" + N + @" )?(?:karten? (?:im|in deinem) deck|cards? in (?:your )?deck)", Count.Deck),
        (Every + @"(?:" + N + @" )?gold", Count.Gold),
        (N + @" ?(?:mal|x|times)|wiederhole " + N + " ?mal|repeat " + N + " times|(?:für|for) " + XN + "(?: energie| energy)?", Count.Repeat),
        (Every + @"(?:lebenden? )?(?:gegner|feind|enemy)s?(?: im kampf| in combat)?", Count.Enemies),
        (Every + @"(?:angriff|attacke|attack) " + InHand, Count.HandAttacks),
        (Every + @"(?:fertigkeit|skill) " + InHand, Count.HandSkills),
        (Every + @"(?:(?:andere |übrige |weitere |other )?(?:karte|card) " + InHand + "|(?:übrige )?handkarte)", Count.Hand),
        (Every + @"(?:in diesem kampf (?:aus)?gespielten? karte|(?:aus)?gespielten? karte (?:in diesem|im) kampf|card played this combat)", Count.PlayedCombat),
        (Every + @"(?:in diesem zug |bereits |schon )*(?:aus)?gespielte[nr]? (?:angriff|attacke)" + ThisTurn + "|" + Every + "attack (?:already )?played" + ThisTurn, Count.AttacksTurn),
        (Every + @"(?:in diesem zug |bereits |schon )*(?:aus)?gespielten? (?:fertigkeit|skill)" + ThisTurn + "|" + Every + "skill (?:already )?played" + ThisTurn, Count.SkillsTurn),
        (Every + @"(?:in diesem zug |bereits |schon )*(?:aus)?gespielten? karte" + ThisTurn + "|" + Every + "card (?:already )?played" + ThisTurn, Count.PlayedTurn),
        (Every + @"(?:karte (?:im|in deinem) nachziehstapel|card in (?:your )?draw pile)", Count.DrawPile),
        (Every + @"(?:karte (?:im|in deinem) ablagestapel|card in (?:your )?discard pile)", Count.DiscardPile),
        (Every + @"(?:erschöpfte karte|karte (?:im|in deinem) erschöpf\w*stapel|exhausted card|card in (?:your )?exhaust pile)", Count.ExhaustPile),
        (Every + @"(?:übrige |verbleibende |remaining )?(?:energie|energy)(?: übrig| left)?", Count.Energy),
        (Every + @"(?:stern|star)", Count.Stars),
        (Every + @"(?:orb|kugel)", Count.Orbs),
        (Every + @"(?:relikt|artefakt|relic)", Count.Relics),
        (Every + @"(?:vergangenen? )?(?:zug|runde|turn)", Count.Turns),
        (Every + @"(?:debuff|schwächung|negativen zustand)(?: (?:auf dem|beim|des|am|on the) (?:ziels?|gegners?|target|enemy))?", Count.TargetDebuffs),
        (Every + @"(?:" + N + @" )?(?:punkte? )?block(?: von dir)?", Count.Block),
        (Every + @"(?:" + N + @" )?(?:verlorene[nrs]? |fehlende[nrs]? |missing )(?:tp|hp|leben)", Count.MissingHp),
        (Every + @"(?:" + N + @" )?(?:punkte? |stapel )?(?<p>.+?) (?:auf dem|beim|des|am|vom|on the) (?:ziels?|gegners?|target|enemy)", Count.TargetPower),
        (Every + @"(?:" + N + @" )?(?:punkte? |stapel )?(?<p>.+?)(?: (?:auf|bei|von) dir| on you)?", Count.SelfPower),
    };

    static readonly Dictionary<string, CardKeyword> KeywordNames = new()
    {
        ["erschöpft"] = CardKeyword.Exhaust, ["erschöpfen"] = CardKeyword.Exhaust, ["exhaust"] = CardKeyword.Exhaust,
        ["flüchtig"] = CardKeyword.Ethereal, ["ethereal"] = CardKeyword.Ethereal,
        ["angeboren"] = CardKeyword.Innate, ["innate"] = CardKeyword.Innate,
        ["behalten"] = CardKeyword.Retain, ["bewahren"] = CardKeyword.Retain, ["retain"] = CardKeyword.Retain,
        ["listig"] = CardKeyword.Sly, ["sly"] = CardKeyword.Sly,
        ["ewig"] = CardKeyword.Eternal, ["eternal"] = CardKeyword.Eternal,
        ["unspielbar"] = CardKeyword.Unplayable, ["unplayable"] = CardKeyword.Unplayable,
    };

    public static Script Parse(string text, CardType type, bool relic = false)
    {
        var script = new Script { _relic = relic };
        var number = 0;
        foreach (var raw in (text ?? "").Replace("\r", "").Split('\n'))
        {
            number++;
            var line = Normalize(raw);
            if (line == "") continue;
            try { script.Line(line, type); }
            catch (FormatException e) { script.Errors.Add(T($"Zeile {number}: ", $"Line {number}: ") + e.Message); }
        }
        script.Finish();
        if (relic && script.Numbers.Any(n => n.Up != n.Base)) script.Errors.Add(
            T("Relikte werden nicht verbessert, die Zahl in Klammern zählt nicht", "Relics can't be upgraded, the number in brackets is ignored"));
        return script;
    }

    public static string Normalize(string line)
    {
        line = Regex.Replace(line, @"\[/?[a-z]+\]", "", Opt); // Farbmarken wie [gold]
        line = Regex.Replace(line, "[„“”»«]", "\"");
        foreach (var (word, n) in new[] { ("zwei", 2), ("drei", 3), ("vier", 4), ("fünf", 5) })
            line = Regex.Replace(line, $@"\b{word}( ?mal)?\b", m => n + (m.Groups[1].Success ? " mal" : ""), Opt);
        line = Regex.Replace(line, @"\b(max|min)\.", "$1", Opt); // sonst endet hier der Satz
        line = Regex.Replace(line, @"\b(every \d+(?:st|nd|rd|th) time),? (?=you )", "$1, when ", Opt);
        line = Regex.Replace(line, @"\b((?:only )?once per combat|(?:nur )?einmal pro kampf),? (?=(?:wenn|when) )", "$1, ", Opt);
        // Aufzählung von Kartennamen: "A", "B" oder "C"
        if (Regex.IsMatch(line, @"(?:wähle?|choose|pick|entferne|remove|verwandle|transform|verbessere|upgrade|kopiere|copy|duplicate|dupliziere)\b", Opt))
            line = Regex.Replace(line, @"(?<="")(\s*,?\s*(?:und|and|oder|or)\s*|\s*,\s*)(?="")", " ", Opt);
        line = Regex.Replace(line, @"\btwice\b", "2 times", Opt);
        // Rechenzeichen neben X vereinheitlichen
        line = Regex.Replace(line, @"(?<=\bx\s*)[×·](?=\s*\d)|(?<=\d\s*\)?\s*)[×·](?=\s*x\b)", "*", Opt);
        line = Regex.Replace(line, @"(?<=\bx\b[^.:;]*)[–−](?=\s*\d)", "-", Opt);
        return Regex.Replace(line, @"\s+", " ").Trim();
    }

    static FormatException Unknown(string part) =>
        new(T($"»{part.Trim()}« verstehe ich nicht", $"I don't understand “{part.Trim()}”"));

    static Match? Full(string text, string pattern)
    {
        var m = Regex.Match(text, $"^(?:{pattern})$", Opt);
        return m.Success ? m : null;
    }

    static Num? Number(Match? m)
    {
        if (m == null) return null;
        Num? Read(string name, string up)
        {
            if (!m.Groups[name].Success) return null;
            var n = int.Parse(m.Groups[name].Value);
            return new Num(n, m.Groups[up].Success ? int.Parse(m.Groups[up].Value) : n);
        }
        return m.Groups["x"].Success
            ? new Num(0, 0, true) { Mul = Read("xm", "xmu"), Plus = Read("xa", "xau"), Minus = m.Groups["xo"].Value == "-" }
            : Read("n", "u");
    }

    bool _relic;

    // Prüft, ob Auslöser und Wirkung zusammenpassen, und bezieht "Verbessere 1 Karte" außerhalb des Kampfes aufs Deck
    void Line(string line, CardType type)
    {
        var before = Rules.Count;
        var (keywords, playable) = (Keywords.Count, PlayableIf.Count);
        Read(line, type);
        try
        {
            if (_relic && (Keywords.Count > keywords || PlayableIf.Count > playable))
                throw new FormatException(T($"»{line}« gibt es nur bei Karten", $"“{line}” only works on cards"));
            foreach (var rule in Rules.Skip(before)) Adapt(rule);
        }
        catch
        {
            Rules.RemoveRange(before, Rules.Count - before);
            Keywords.RemoveRange(keywords, Keywords.Count - keywords);
            PlayableIf.RemoveRange(playable, PlayableIf.Count - playable);
            throw;
        }
    }

    void Adapt(Rule rule)
    {
        // Ohne Auslöser: beim Aufheben, es sei denn, die Bedingung ergibt nur im Kampf Sinn
        if (_relic && rule.Trigger == Trigger.Play)
            rule.Trigger = rule.Checks.Any(c => c.Kind is Cond.Elite or Cond.Boss) ? Trigger.CombatStart
                : rule.Checks.Any(c => c.Kind is not (Cond.HpBelow or Cond.HpFull or Cond.Chance or Cond.EveryNth)) ? Trigger.TurnStart
                : Trigger.Obtained;
        var on = Describe.On(rule.Trigger);
        if (_relic && (rule.Trigger is Trigger.NextTurn or >= Trigger.SelfDrawn and < Trigger.Obtained))
            throw new FormatException(T($"»{on}« gibt es nur bei Karten", $"“{on}” only works on cards"));
        if (!_relic && RelicOnly(rule.Trigger)) throw new FormatException(T($"»{on}« gibt es nur bei Relikten", $"“{on}” only works on relics"));
        var outside = Outside(rule.Trigger);
        foreach (var check in rule.Checks)
        {
            if (!_relic && check.Kind is Cond.EveryNth or Cond.OncePerCombat)
                throw new FormatException(T("Zählen über mehrere Male geht nur bei Relikten", "Counting only works on relics"));
            if (_relic && check.Kind is Cond.Upgraded || outside && check.Kind is not (Cond.HpBelow or Cond.HpFull or Cond.Chance or Cond.EveryNth or Cond.Elite or Cond.Boss))
                throw new FormatException(T($"Die Bedingung passt nicht zu »{on}«", $"That condition doesn't fit “{on}”"));
        }
        if (outside && rule.Each is { Kind: not (Count.Repeat or Count.Relics or Count.MissingHp or Count.Deck or Count.Gold) })
            throw new FormatException(T($"Das »für jede …« passt nicht zu »{on}«", $"That “for each …” doesn't fit “{on}”"));
        foreach (var act in rule.Acts)
        {
            if (_relic && (act.Kind is Do.CheaperThis or Do.StrongerThis || act.N.X || act.Times is { X: true } || rule.Each?.N is { X: true }))
                throw new FormatException(T("X und »diese Karte« gibt es nur bei Karten", "X and “this card” only work on cards"));
            if (outside)
            {
                if (act.Kind == Do.Upgrade) act.Kind = Do.DeckUpgrade;
                if (act.Kind == Do.AddCard)
                {
                    if (act.Pile is PileType.Draw or PileType.Discard) throw new FormatException(T("Außerhalb des Kampfes gibt es nur das Deck", "Outside of combat there is only the deck"));
                    act.Pile = PileType.Deck;
                }
                if (act.Kind is not (Do.LoseHp or Do.Heal or Do.MaxHp or Do.GainGold or Do.LoseGold or Do.AddCard or Do.ChooseNew or Do.RandomNew or Do.GainPotion)
                    && act.Kind < Do.DeckRemove && !(act.Kind == Do.Damage && act.Scope == Scope.Self))
                    throw new FormatException(T($"»{on}« läuft kein Kampf, diese Wirkung geht nur im Kampf", $"“{on}” is outside of combat, this effect needs one"));
            }
            else if (act.Kind >= Do.DeckRemove || act.Pile == PileType.Deck)
                throw new FormatException(_relic
                    ? T("Deck und Belohnungen ändern geht nur außerhalb des Kampfes, z. B. mit »Beim Aufheben:« oder »Nach jedem Kampf:«", "Changing the deck or rewards only works outside of combat, e.g. “Upon pickup:” or “After each combat:”")
                    : T("Deck und Belohnungen ändern geht nur bei Relikten", "Changing the deck or rewards only works on relics"));
        }
        // Zähler erst fragen, wenn alles andere zutrifft
        rule.Checks = rule.Checks.OrderBy(c => c.Kind is Cond.EveryNth or Cond.OncePerCombat).ToList();
    }

    void Read(string line, CardType type)
    {
        // "Nur spielbar, wenn …"
        var only = Regex.Match(line, @"^(?:nur spielbar|nur ausspielbar|spielbar nur|only playable|can only be played),? (?<c>(?:wenn|falls|if) [^.]+)\.?$", Opt);
        if (only.Success)
        {
            var probe = new Rule();
            if (!Prefix(only.Groups["c"].Value, probe, type) || probe.Checks.Count == 0 || probe.Checks.Any(c => c.Kind is Cond.Chance or Cond.TargetDied)) throw Unknown(only.Groups["c"].Value);
            PlayableIf.AddRange(probe.Checks);
            return;
        }

        var rule = new Rule();
        var rest = line;
        var started = false;
        while (true)
        {
            // Alles vor dem Doppelpunkt müssen Bausteine sein
            var colon = Outside(rest, ':');
            if (colon >= 0)
            {
                var head = rest[..colon].Trim();
                if (!Prefix(head, rule, type) && !head.Split(',').All(p => Prefix(p.Trim(), rule, type))) throw Unknown(head);
                rest = rest[(colon + 1)..].Trim();
                started = true;
                continue;
            }
            // Ohne Doppelpunkt reicht ein Komma: "Wenn …, ziehe 1 Karte"
            var comma = Outside(rest, ',');
            if (comma < 0 || !Prefix(rest[..comma].Trim(), rule, type)) break;
            rest = rest[(comma + 1)..].Trim();
            started = true;
        }

        foreach (var sentence in SplitOutside(rest, @"[.;!]"))
        {
            if (!started && KeywordNames.TryGetValue(sentence.ToLowerInvariant(), out var single)) { AddKeyword(single); continue; }
            foreach (var part in SplitOutside(sentence, @",| und dann | und | and then | and | dann "))
            {
                if (!started && KeywordNames.TryGetValue(part.ToLowerInvariant(), out var keyword)) { AddKeyword(keyword); continue; }
                var action = part;
                // Nachgestellt: "Erhalte 2 Block für jeden Gegner"
                var tail = Regex.Match(action, @"^(?<a>.+?) (?<e>(?:für (?:jede|je |alle)|pro |for (?:each|every)|per ).+)$", Opt);
                if (tail.Success)
                {
                    var own = new Rule { Trigger = rule.Trigger };
                    own.Checks.AddRange(rule.Checks);
                    if (!Prefix(tail.Groups["e"].Value, own, CardType.None) || own.Each == null) throw Unknown(tail.Groups["e"].Value);
                    own.Acts.Add(Action(tail.Groups["a"].Value));
                    Rules.Add(own);
                    continue;
                }
                var act = Action(action);
                // "… und wende 1 Schwach auf sie an": dieselben Ziele wie davor
                if (rule.Acts.Count > 0 && Regex.IsMatch(action, @"\b(?:auf sie|auf ihn|auf es|to them|to it)\b", Opt))
                    act.Scope = rule.Acts[^1].Scope;
                rule.Acts.Add(act);
            }
        }
        if (rule.Acts.Count > 0) Rules.Add(rule);
        else if (started && Rules.Count == 0 || started && rest == "") throw new FormatException(
            T($"Nach »{line}« fehlt, was passieren soll", $"“{line}” needs an effect"));
    }

    void AddKeyword(CardKeyword k) { if (!Keywords.Contains(k)) Keywords.Add(k); }

    // Trennzeichen innerhalb von "Kartennamen" zählen nicht
    static int Outside(string text, char c)
    {
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '"') quoted = !quoted;
            else if (text[i] == c && !quoted) return i;
        }
        return -1;
    }

    static IEnumerable<string> SplitOutside(string text, string pattern)
    {
        var names = new List<string>();
        var masked = Regex.Replace(text, "\"[^\"]*\"", m => { names.Add(m.Value); return $"\u0001{names.Count - 1}\u0002"; });
        return Regex.Split(masked, pattern, Opt).Select(p => p.Trim()).Where(p => p != "")
            .Select(p => Regex.Replace(p, "\u0001(\\d+)\u0002", m => names[int.Parse(m.Groups[1].Value)]));
    }

    static bool Prefix(string text, Rule rule, CardType type)
    {
        if (Full(text, "sonst|ansonsten|andernfalls|otherwise|else") != null) { rule.Else = true; return true; }
        foreach (var (pattern, trigger) in TriggerPatterns)
            if (Full(text, pattern) != null)
            {
                rule.Trigger = trigger;
                return true;
            }
        // "Am Ende deines Zuges, wenn diese Karte auf der Hand ist"
        if (Full(text, When + "(?:diese karte|this(?: card)?)(?: is)? " + InHand + "(?: ist)?") != null)
        {
            rule.Trigger = Trigger.SelfInHand;
            return true;
        }
        foreach (var (pattern, cond) in CondPatterns)
        {
            if (Full(text, pattern) is not { } m) continue;
            PowerModel? power = null;
            if (cond is Cond.TargetHasPower or Cond.SelfHasPower && (power = FindPower(m.Groups["p"].Value.ToLowerInvariant())) == null) continue;
            rule.Checks.Add(new Check(cond, Number(m), power));
            return true;
        }
        foreach (var (pattern, count) in EachPatterns)
        {
            if (Full(text, pattern) is not { } m) continue;
            PowerModel? power = null;
            if (count is Count.TargetPower or Count.SelfPower && (power = FindPower(m.Groups["p"].Value.ToLowerInvariant())) == null) continue;
            // Auf einer Macht-Karte ist "für jede gespielte Karte" dauerhaft gemeint
            if (count is Count.PlayedTurn or Count.AttacksTurn or Count.SkillsTurn && type == CardType.Power
                && rule.Trigger == Trigger.Play && !Regex.IsMatch(text, "zug|turn", Opt))
            {
                rule.Trigger = count switch { Count.AttacksTurn => Trigger.AttackPlayed, Count.SkillsTurn => Trigger.SkillPlayed, _ => Trigger.CardPlayed };
                return true;
            }
            rule.Each = new Each(count, Number(m), power);
            return true;
        }
        // "Wenn A und B"
        var and = Regex.Match(text, "^(?<w>" + When + ")(?<a>.+?) (?:und|and) (?<b>.+)$", Opt);
        if (and.Success)
        {
            var probe = new Rule { Trigger = rule.Trigger };
            if (Prefix(and.Groups["w"].Value + and.Groups["a"].Value, probe, type) && Prefix(and.Groups["w"].Value + and.Groups["b"].Value, probe, type))
            {
                rule.Trigger = probe.Trigger;
                rule.Checks.AddRange(probe.Checks);
                return true;
            }
        }
        return false;
    }

    // Nimmt erkannte Teile aus dem Satz heraus. Bleibt etwas Unbekanntes übrig, ist das ein Fehler,
    // damit keine Anweisung stillschweigend verloren geht.
    class Words
    {
        public string Text;
        public Words(string text) => Text = " " + text.ToLowerInvariant() + " ";
        public bool Has(string pattern) => Regex.IsMatch(Text, pattern, Opt);
        public Match? Take(string pattern)
        {
            var m = Regex.Match(Text, pattern, Opt);
            if (!m.Success) return null;
            Text = Text.Remove(m.Index, m.Length).Insert(m.Index, " ");
            return m;
        }
    }

    const string Filler = @"\b(?:füge|erhalte|bekomme|erhält|verliere|wende|verursache|erleide|nimm|heile|ziehe|zieh|wirf|erschöpfe|verbessere|erhöhe|senke|erschaffe|beschwöre|hole|hol|nehme|spiele|spiel|lege|gib|entferne|verwandle|kopiere|dupliziere|wähle?|remove|transform|copy|duplicate|choose|pick|select|deal|gain|get|lose|apply|draw|discard|exhaust|upgrade|add|heal|take|raise|increase|reduce|channel|put|play|give|zu|an|ab|auf|aus|in|ins|im|um|für|von|vom|der|die|das|den|dem|des|deine[rnms]?|dein|du|dir|dich|it|to|the|your|you|a|an|of|from|by|into|them|sie|es|mal|noch|je|jeweils|bitte)\b";

    static Act Action(string text)
    {
        var w = new Words(text);
        var act = new Act();

        if (Regex.IsMatch(text, @"^(?:wähle?|choose|pick|select)\b.*\b(?:relikte?n?|artefakte?n?|relics?)\b", Opt)) return Relics(act, w, text);

        // Sätze über Karten ("Entferne …", "Wähle …"), hier sind "Namen" nur eine Einschränkung
        if (Regex.IsMatch(text, @"^(?:wähle?|choose|pick|select|entferne|remove|verwandle|transform|verbessere|upgrade|kopiere|copy|duplicate|dupliziere)\b", Opt))
        {
            foreach (Match name in Regex.Matches(text, "\"([^\"]+)\""))
            {
                if (FindCard(name.Groups[1].Value) is not { } known)
                    throw new FormatException(T($"Die Karte »{name.Groups[1].Value}« gibt es nicht", $"There is no card called “{name.Groups[1].Value}”"));
                act.Filter.Names.Add(known is CustomCard { Def: { } own } ? own.Title : known.Title);
                act.Filter.Ids.Add(known.Id);
                w.Take("\"[^\"]+\"");
            }
            act.Times = Number(w.Take(N + @" ?(?:mal|times|×)\b"));
            return Cards(act, w, text);
        }
        if (Possession(act, w, text)) return Done(act, w, text);

        // Reihenfolge: eindeutige Sätze zuerst
        if (Full(text, @"beende (?:deinen|den) zug|end your turn") != null) { act.Kind = Do.EndTurn; return act; }
        if (w.Take(@"(?:verdopp(?:el|le)\w*|double) (?:deinen |your )?block") != null) { act.Kind = Do.DoubleBlock; return Done(act, w, text); }

        var quote = Regex.Match(text, "\"([^\"]+)\"");
        if (!quote.Success)
        {
            // Auch ohne Anführungszeichen: "Erhalte 2 Messer auf die Hand"
            var bare = Regex.Match(text, $@"^(?:erhalte|lege|füge|nimm|add|put|gain) (?:{N} |eine?n? |an? )?(?<c>.+?) (?:auf|in|into|to) (?:die |deine |den |deinen |dein |das |your |the )?(?:hand|nachziehstapel|ablagestapel|draw pile|discard pile|deck)(?: hinzu)?$", Opt);
            if (bare.Success && FindCard(bare.Groups["c"].Value) != null)
            {
                var name = bare.Groups["c"];
                text = text[..name.Index] + '"' + name.Value + '"' + text[(name.Index + name.Length)..];
                w = new Words(text);
                quote = Regex.Match(text, "\"([^\"]+)\"");
            }
        }
        if (quote.Success)
        {
            act.Kind = Do.AddCard;
            act.Card = FindCard(quote.Groups[1].Value)
                ?? throw new FormatException(T($"Die Karte »{quote.Groups[1].Value}« gibt es nicht", $"There is no card called “{quote.Groups[1].Value}”"));
            w.Take("\"[^\"]+\"");
            act.Pile = w.Take(@"\b(?:ins |in das )?deck\b") != null ? PileType.Deck
                : w.Take(@"(?:nachziehstapel|draw pile)") != null ? PileType.Draw
                : w.Take(@"(?:ablagestapel|discard pile)") != null ? PileType.Discard : PileType.Hand;
            w.Take(@"\bhand\b");
            w.Take(@"\bhinzu\b");
            w.Take(@"\bkarten?\b|\bcards?\b|\bkopien?\b|\bcop(?:y|ies)\b");
            act.N = Number(w.Take(N)) ?? One(w);
            return Done(act, w, text);
        }

        var all = w.Take(@"\b(?:an |auf |to )?(?:allen|alle|jedem|jeden|all|every) (?:gegnern?|feinden?|enem(?:y|ies))\b") != null;
        var random = w.Take(@"\b(?:an |auf |to )?(?:einem |einen |a )?(?:zufälligen|zufälliger|random) (?:gegner|feind|ziel|enemy|target)\b") != null;
        var self = w.Take(@"\b(?:dir selbst|dich selbst|an dir|auf dich|to yourself|yourself|to you)\b") != null;
        var target = w.Take(@"\b(?:an |auf )?(?:dem|den|das|the) (?:gegner|ziel|feind|enemy|target)\b") != null;
        act.Scope = all ? Scope.All : random ? Scope.Random : self ? Scope.Self : target ? Scope.Target : Scope.None;
        act.Times = Number(w.Take(N + @" ?(?:mal|times|×)\b"));

        // Veränderungen dieser Karte
        if (w.Take(@"(?:erhöhe |increase )(?:den )?(?:schaden dieser karte|this card's damage)") != null)
        {
            act.Kind = Do.StrongerThis;
            act.N = Need(w, text);
            w.Take("(?:in diesem kampf|für diesen kampf|this combat)");
            return Done(act, w, text);
        }
        if (w.Take(@"(?:(?:senke|reduziere|reduce) (?:die )?kosten dieser karte|reduce this card's cost|diese karte kostet|this card costs)") != null)
        {
            act.Kind = Do.CheaperThis;
            act.N = Need(w, text);
            w.Take("weniger|less"); w.Take("energie|energy"); w.Take("(?:in diesem kampf|für diesen kampf|this combat)");
            return Done(act, w, text);
        }

        // Zustände: "2 Verwundbar"
        foreach (var (name, power) in PowerNames)
        {
            var m = w.Take($@"(?:{N} )?(?:punkte? |stapel )?(?<![\wäöüß]){Regex.Escape(name)}(?![\wäöüß])");
            if (m == null) continue;
            act.Kind = Do.Power;
            act.Power = power;
            act.N = Number(m) ?? Number(w.Take(N)) ?? new Num(1, 1);
            if (act.Scope == Scope.None) act.Scope = power.Type == PowerType.Debuff && !w.Has(@"\b(?:erhalte|gain|bekomme)\b") ? Scope.Target : Scope.Self;
            return Done(act, w, text);
        }

        // "Beschwöre 5", auch "Beschwöre Osty mit 5 TP". "Beschwöre 1 Blitz" meint dagegen einen Orb.
        if (w.Has(@"\b(?:beschwör\w*|summon)\b") && !Orbs.Any(o => w.Has($@"\b(?:{o.De}|{o.En})(?:-?orbs?|-?kugeln?)?\b")))
        {
            act.Kind = Do.Summon;
            act.N = Need(w, text);
            w.Take(@"\b(?:beschwör\w*|summon)\b"); w.Take(@"\bosty\b"); w.Take(@"\b(?:mit|with)\b"); w.Take(@"\b(?:tp|hp|leben)\b");
            return Done(act, w, text);
        }
        if (w.Take(@"\b(?:max(?:imale|imalen|\.)? ?(?:tp|hp|leben))(?!\w)") != null) { act.Kind = Do.MaxHp; act.N = Need(w, text); return Done(act, w, text); }
        if (w.Take(@"\bschadens?\b|\bdamage\b") != null)
        {
            act.Kind = Do.Damage;
            if (act.Scope == Scope.None) act.Scope = w.Has(@"\b(?:nimm|erleide|take)\b") ? Scope.Self : Scope.Target;
            act.N = Need(w, text);
            return Done(act, w, text);
        }
        if (w.Take(@"\bblock\b") != null) { act.Kind = Do.Block; act.N = Need(w, text); return Done(act, w, text); }

        var losing = w.Has(@"\b(?:verliere|lose)\b");
        if (w.Take(@"\b(?:tp|hp|leben|lebenspunkte)\b") != null) { act.Kind = losing ? Do.LoseHp : Do.Heal; act.N = Need(w, text); return Done(act, w, text); }
        if (w.Has(@"\b(?:heile|heal)\b")) { act.Kind = Do.Heal; act.N = Need(w, text); return Done(act, w, text); }
        if (w.Take(@"\b(?:energie|energy|mana)\b") != null) { act.Kind = losing ? Do.LoseEnergy : Do.GainEnergy; act.N = Need(w, text); return Done(act, w, text); }
        if (w.Take(@"\b(?:sterne?|stars?)\b") != null) { act.Kind = Do.GainStars; act.N = Need(w, text); return Done(act, w, text); }
        if (w.Take(@"\bgold\b") != null) { act.Kind = losing ? Do.LoseGold : Do.GainGold; act.N = Need(w, text); return Done(act, w, text); }

        foreach (var (id, de, en) in Orbs)
        {
            if (w.Take($@"\b(?:{de}|{en})(?:-?orbs?|-?kugeln?)?\b") == null) continue;
            act.Kind = Do.Orb;
            act.Orb = id;
            act.N = Number(w.Take(N)) ?? One(w);
            return Done(act, w, text);
        }
        if (w.Take(@"\b(?:rufe|löse|evoke)\b.*?\borb\b(?: hervor| aus)?|\bevoke\b") != null) { act.Kind = Do.Evoke; return Done(act, w, text); }

        return Cards(act, w, text);
    }

    // So viele passen nebeneinander auf den Bildschirm
    public const int MaxRelics = 12;

    // "Wähle bis zu 2 Relikte aus 4"
    static Act Relics(Act act, Words w, string text)
    {
        act.Kind = Do.ChooseRelic;
        act.Times = Number(w.Take(N + @" ?(?:mal|times|×)\b"));
        act.From = Number(w.Take(@"\b(?:aus|von|from|out of|of) (?:den |the )?" + N)) ?? throw new FormatException(
            T($"In »{text}« fehlt, aus wie vielen Relikten gewählt wird (»aus 3«)", $"“{text}” doesn't say how many relics to choose from (“from 3”)"));
        if (Math.Max(act.From.Base, act.From.Up) > MaxRelics) throw new FormatException(
            T($"Es lassen sich höchstens {MaxRelics} Relikte zur Auswahl stellen", $"You can offer at most {MaxRelics} relics to choose from"));
        act.RelicRarity = TakeRarity(w);
        Amount(act, w);
        w.Take(@"\b(?:zufälligen?|random)\b");
        w.Take(@"\b(?:relikte?n?|artefakte?n?|relics?)\b"); w.Take(@"\b(?:relikte?n?|artefakte?n?|relics?)\b");
        return Done(act, w, text);
    }

    static MegaCrit.Sts2.Core.Entities.Relics.RelicRarity? TakeRarity(Words w) =>
        w.Take(@"\b(?:ungewöhnliche[nrs]?|uncommon)\b") != null ? MegaCrit.Sts2.Core.Entities.Relics.RelicRarity.Uncommon
        : w.Take(@"\b(?:gewöhnliche[nrs]?|common)\b") != null ? MegaCrit.Sts2.Core.Entities.Relics.RelicRarity.Common
        : w.Take(@"\b(?:seltene[nrs]?|rare)\b") != null ? MegaCrit.Sts2.Core.Entities.Relics.RelicRarity.Rare : null;

    static Act Cards(Act act, Words w, string text)
    {
        var fromDiscard = w.Take(@"\b(?:(?:aus|von) (?:dem|deinem) ablagestapel|vom ablagestapel|(?:from|of) (?:your |the )?discard pile)\b") != null;
        var fromDraw = w.Take(@"\b(?:(?:aus|von) (?:dem|deinem) nachziehstapel|vom nachziehstapel|(?:des|deines) nachziehstapels|(?:from|of) (?:your |the )?draw pile)\b") != null;
        var top = w.Take(@"\b(?:oberste[nr]?|top)\b") != null;
        if (Regex.IsMatch(text, @"^(?:wähle?|choose|pick|select)\b", Opt))
        {
            act.Kind = Do.ChooseNew;
            act.From = Number(w.Take(@"\b(?:aus|von|from|out of|of) (?:den |the )?" + N));
            TakeFilter(act.Filter, w);
            if (act.From == null && act.Filter.Names.Count == 0) throw new FormatException(
                T($"In »{text}« fehlt, aus wie vielen Karten gewählt wird (»aus 3«)", $"“{text}” doesn't say how many cards to choose from (“from 3”)"));
            if (act.From != null && act.Filter.Names.Count > 0) act.From = null;
            Amount(act, w);
            w.Take(@"\b(?:ins|in dein|in das|(?:auf|für) (?:die|deine)|(?:into|to|in|for) your) (?:deck|hand)\b");
            w.Take(@"\b(?:zufälligen?|random)\b");
            w.Take(@"\b(?:karten?|cards?)\b"); w.Take(@"\b(?:karten?|cards?)\b");
            Known(act, text);
            return Done(act, w, text);
        }
        var deck = w.Take(@"\b(?:(?:aus|in|von|from|of|in) (?:deinem|dem|deines|your|the) deck|im deck|(?:dein(?:es)? |das |your )?(?:ganzes |gesamtes |entire |whole )?deck)\b") != null;
        act.Pick = w.Take(@"\b(?:zufällige[nrs]?|zufällig|at random|random)\b") != null ? Pick.Random
            : w.Take(@"\b(?:alle|all|ganze|gesamte)\b") != null ? Pick.All : Pick.Choose;
        act.Kind = (fromDiscard, fromDraw) switch
        {
            (true, _) => Do.FromDiscard,
            (_, true) => w.Has(@"\b(?:spiele?|play)\b") ? Do.PlayTop : Do.FromDraw,
            _ when w.Has(@"\b(?:spiele?|play)\b") && top => Do.PlayTop,
            _ when w.Has(@"\b(?:ziehe?|draw)\b") || w.Has(@"\bziehen\b") => Do.Draw,
            _ when w.Has(@"\b(?:wirf|discard)\b") => Do.Discard,
            _ when w.Has(@"\b(?:erschöpfe|exhaust)\b") => Do.Exhaust,
            _ when w.Has(@"\b(?:verbessere|upgrade)\b") => Do.Upgrade,
            _ when w.Has(@"\b(?:entferne|remove)\b") => Do.DeckRemove,
            _ when w.Has(@"\b(?:verwandle|transform)\b") => Do.DeckTransform,
            _ when w.Has(@"\b(?:kopiere|dupliziere|copy|duplicate)\b") => Do.DeckCopy,
            _ when act.Pick == Pick.Random && !deck && w.Has(@"\b(?:erhalte|bekomme|gain|get|add|lege|nimm)\b|^\s*\d") => Do.RandomNew,
            _ => throw Unknown(text)
        };
        var noun = TakeFilter(act.Filter, w);
        w.Take(@"\bziehen\b");
        var hand = w.Take(@"\bhand\b") != null;
        var cards = w.Take(@"\b(?:handkarten?|karten?|cards?)\b") != null || noun || act.Filter.Names.Count > 0;
        if (!hand && !cards && !deck) throw Unknown(text);
        if ((hand || deck) && !cards) act.Pick = Pick.All; // "Wirf deine Hand ab"
        Amount(act, w);
        if (deck && act.Kind == Do.Upgrade) act.Kind = Do.DeckUpgrade;
        if (act.Kind == Do.RandomNew) { Known(act, text); act.Pick = Pick.Random; }
        return Done(act, w, text);
    }

    // "genau 2", "bis zu 2", "mindestens 2", "1 bis 3", "beliebig viele"
    static void Amount(Act act, Words w)
    {
        if (act.Pick == Pick.All) { act.N = Number(w.Take(N)) ?? One(w); return; }
        if (w.Take(@"\b(?:beliebig viele|any number(?: of(?! (?:the )?[\d(]))?)\b") != null) { act.Limit = Limit.Any; return; }
        if (w.Take(@"\b(?:zwischen |between )?(?<n>\d{1,4}) ?(?:bis|to|-|–|und|and) ?(?<m>\d{1,4})\b") is { } range)
        {
            var (a, b) = (int.Parse(range.Groups["n"].Value), int.Parse(range.Groups["m"].Value));
            (act.Limit, act.N, act.To) = (Limit.Range, new Num(Math.Min(a, b), Math.Min(a, b)), new Num(Math.Max(a, b), Math.Max(a, b)));
            return;
        }
        var most = w.Take(@"\b(?:bis zu|höchstens|maximal|max|up to|at most)(?= \d| ein)") != null;
        var least = !most && w.Take(@"\b(?:mindestens|minimal|min|at least)(?= \d| ein)") != null;
        if (!most && !least) w.Take(@"\b(?:genau|exakt|exactly)\b");
        act.Limit = most ? Limit.UpTo : least ? Limit.AtLeast : Limit.Exact;
        act.N = Number(w.Take(N)) ?? One(w);
    }

    // true, wenn ein Wort wie "Angriffe" schon sagt, dass es um Karten geht
    static bool TakeFilter(Filter f, Words w)
    {
        foreach (var (pattern, type) in new[]
        {
            (@"\b(?:angriffs?karten?|angriffe?n?|attacken?|attacks?)\b", CardType.Attack),
            (@"\b(?:fertigkeit(?:en|skarten?)?|skills?)\b", CardType.Skill),
            (@"\b(?:macht-?karten?|macht|mächten?|powers?)\b", CardType.Power),
            (@"\b(?:fluch-?karten?|fluch|flüchen?|curses?)\b", CardType.Curse),
            (@"\b(?:status-?karten?|status)\b", CardType.Status)
        })
            if (w.Take(pattern) != null) { f.Type = type; break; }
        foreach (var (pattern, rarity) in new[]
        {
            (@"\b(?:ungewöhnliche[nrs]?|uncommon)\b", CardRarity.Uncommon), (@"\b(?:gewöhnliche[nrs]?|common)\b", CardRarity.Common),
            (@"\b(?:seltene[nrs]?|rare)\b", CardRarity.Rare), (@"\b(?:basis|start)(?=-?karten?\b)|\b(?:basic|starter)\b", CardRarity.Basic)
        })
            if (w.Take(pattern) != null) { f.Rarity = rarity; break; }
        if (f.Rarity == CardRarity.Basic) w.Take(@"(?<=\s)-?(?:karten?|cards?)\b");
        f.Colorless = w.Take(@"\b(?:farblose[nrs]?|graue[nrs]?|colorless)\b") != null;
        f.Upgraded = w.Take(@"\b(?:verbesserte[nrs]?|upgraded)\b") != null;
        f.Others = w.Take(@"\b(?:(?:von |der )?andere[rn]? charakteren?|(?:from |of )?other characters)\b") != null;
        return f.Type != null || f.Rarity == CardRarity.Basic;
    }

    // Aus welchem Vorrat sollen neue Karten kommen?
    static void Known(Act act, string text)
    {
        if (act.Filter.Names.Count == 0 && (act.Filter.Type == CardType.Status || act.Filter.Rarity == CardRarity.Basic)) throw new FormatException(
            T($"»{text}«: Status- und Basiskarten gibt es nicht zufällig, nenne sie beim Namen", $"“{text}”: status and basic cards aren't random, use their names"));
    }

    // Tränke, Relikte und Kartenbelohnungen
    static bool Possession(Act act, Words w, string text)
    {
        if (!w.Has(@"\b(?:erhalte|bekomme|gain|get|add|nimm)\b|^\s*\d")) return false; // "… und 2 Tränke"
        if (w.Take(@"\b(?:trankpl(?:atz|ätze)|trank-?slots?|potion slots?)\b") != null) act.Kind = Do.PotionSlot;
        else if (w.Take(@"\b(?:trank|tränke|potions?)\b") != null) { act.Kind = Do.GainPotion; w.Take(@"\b(?:zufällige[nrs]?|random)\b"); }
        else if (w.Take(@"\b(?:kartenbelohnung(?:en)?|card rewards?)\b") != null)
        {
            act.Kind = Do.CardReward;
            act.From = Number(w.Take(@"\b(?:mit|with|aus|of) (?:je |jeweils )?" + N)) ?? new Num(3, 3);
            TakeFilter(act.Filter, w);
            w.Take(@"\b(?:karten?|cards?)\b"); w.Take(@"\b(?:each|mit|with)\b");
            Known(act, text);
        }
        else if (Regex.Match(text, @"\b(?:relikt|artefakt|relic)\b.*?""(?<r>[^""]+)""|""(?<r>[^""]+)"".*?\b(?:relikt|artefakt|relic)\b", Opt) is { Success: true } named)
        {
            act.Kind = Do.GainRelic;
            act.Relic = FindRelic(named.Groups["r"].Value)
                ?? throw new FormatException(T($"Das Relikt »{named.Groups["r"].Value}« gibt es nicht", $"There is no relic called “{named.Groups["r"].Value}”"));
            w.Take("\"[^\"]+\""); w.Take(@"\b(?:relikt|artefakt|relic)\b");
        }
        // "1 Artefakt" allein ist der gleichnamige Zustand, ein Relikt braucht "zufällig" oder eine Seltenheit
        else if (w.Has(@"\b(?:relikte?|relics?)\b") || w.Has(@"\b(?:zufällige[ns]?|gewöhnliche[ns]?|ungewöhnliche[ns]?|seltene[ns]?)\b.*\bartefakte?\b"))
        {
            act.Kind = Do.GainRelic;
            w.Take(@"\b(?:relikte?|artefakte?|relics?)\b"); w.Take(@"\b(?:zufällige[ns]?|random)\b");
            act.RelicRarity = TakeRarity(w);
        }
        else return false;
        act.N = Number(w.Take(N)) ?? One(w);
        return true;
    }

    static Num Need(Words w, string text) => Number(w.Take(N))
        ?? throw new FormatException(T($"In »{text}« fehlt eine Zahl", $"“{text}” is missing a number"));
    static Num One(Words w) { w.Take(@"\b(?:eine[nrms]?|ein|one)\b"); return new Num(1, 1); }

    static Act Done(Act act, Words w, string text)
    {
        var rest = Regex.Replace(w.Text, Filler, " ", Opt);
        rest = Regex.Replace(rest, @"\b(?:eine[nrms]?|ein)\b", " ", Opt);
        rest = Regex.Replace(rest, @"[\s.,]+", " ").Trim();
        if (rest != "") throw new FormatException(T($"In »{text}« verstehe ich »{rest}« nicht", $"In “{text}” I don't understand “{rest}”"));
        return act;
    }

    void Finish()
    {
        // Ohne Ziel (Auslöser) trifft es einen zufälligen Gegner
        foreach (var rule in Rules.Where(r => r.Trigger != Trigger.Play))
            foreach (var act in rule.Acts.Where(a => a.Scope == Scope.Target)) act.Scope = Scope.Random;

        void Add(Num? n, string kind)
        {
            if (n == null) return;
            if (n.X)
            {
                // Stärke & Co. wirken auf das Ergebnis, nicht auf die einzelnen Zahlen
                Add(n.Mul, "N");
                Add(n.Plus, kind == "Damage" && !n.Minus ? "Plus" : "N");
                return;
            }
            n.Var = kind + Numbers.Count;
            Numbers.Add(n);
        }
        foreach (var c in PlayableIf) Add(c.N, "N");
        foreach (var rule in Rules)
        {
            foreach (var c in rule.Checks) Add(c.N, "N");
            Add(rule.Each?.N, "N");
            foreach (var act in rule.Acts)
            {
                // Nur beim Ausspielen zählen Stärke, Geschicklichkeit usw. mit
                var powered = rule.Trigger == Trigger.Play;
                Add(act.N, act.Kind switch
                {
                    Do.Damage when powered && act.Scope != Scope.Self => "Damage",
                    Do.Block when powered => "Block",
                    Do.GainEnergy => "Energy",
                    Do.GainStars => "Stars",
                    Do.Summon => "Summon",
                    _ => "N"
                });
                Add(act.Times, "N");
                Add(act.To, "N");
                Add(act.From, "N");
            }
        }
    }

    // Braucht die Karte ein angewähltes Ziel?
    public bool NeedsTarget => On(Trigger.Play).Any(r =>
        r.Acts.Any(a => a.Scope == Scope.Target)
        || r.Checks.Any(c => c.Kind is Cond.TargetHasBlock or Cond.TargetNoBlock or Cond.TargetAttacks or Cond.TargetHasPower)
        || r.Each?.Kind is Count.TargetDebuffs or Count.TargetPower);
}
