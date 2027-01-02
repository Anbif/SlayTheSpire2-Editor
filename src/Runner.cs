using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Factories;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;

namespace CardCreator;

// Führt die Regeln einer Karte oder eines Relikts aus
class Runner
{
    readonly PlayerChoiceContext _choice;
    readonly CustomCard? _card; // leer bei Relikten
    readonly AbstractModel _source;
    readonly Player _player;
    public CardPlay? Play;
    public Creature? Target;
    public int X;
    public bool Lasting; // läuft über eine Macht, nicht über die Karte selbst
    bool _died;          // hat diese Karte gerade einen Gegner besiegt?

    public Func<Check, bool>? Count; // zählt "Jedes 3. Mal" und "Einmal pro Kampf"
    public bool Outside;             // kein Kampf nötig
    public Action? Acted;            // sobald wirklich etwas passiert (Relikt blinkt auf)
    public Action<Act, int>? Reward; // sammelt Kartenbelohnungen, statt sie sofort zu zeigen

    public Runner(PlayerChoiceContext choice, CustomCard card, Player player) => (_choice, _card, _source, _player) = (choice, card, card, player);
    public Runner(PlayerChoiceContext choice, CustomRelic relic, Player player) => (_choice, _source, _player, Lasting) = (choice, relic, player, true);

    // Außerhalb des Kampfes handeln Mitspieler gleichzeitig, darum würfelt dort jeder mit eigenem Zufall
    MegaCrit.Sts2.Core.Random.Rng Luck => Combat == null && Session.Multi ? _player.PlayerRng.Transformations : _player.RunState.Rng.Niche;

    Creature Me => _player.Creature;
    ICombatState? Combat => Me.CombatState;
    PlayerCombatState? Cards => _player.PlayerCombatState;
    CardPile Hand => PileType.Hand.GetPile(_player);

    // In manchen Auslösern kann das Spiel keine Auswahl anzeigen, dann entscheidet der Zufall
    bool CanChoose => _choice is not ThrowingPlayerChoiceContext;

    int Value(Num n) => n.X ? (int)Exact(n) : _card != null && _card.DynamicVars.TryGetValue(n.Var, out var v) ? v.IntValue : n.Base;
    decimal Exact(Num n) => n.X
        ? Math.Max(0, X * (n.Mul == null ? 1 : Exact(n.Mul)) + (n.Plus == null ? 0 : n.Minus ? -Exact(n.Plus) : Exact(n.Plus)))
        : _card != null && _card.DynamicVars.TryGetValue(n.Var, out var v) ? v.BaseValue : n.Base;

    public async Task Execute(IEnumerable<Rule> rules)
    {
        var last = true;
        foreach (var rule in rules)
        {
            if (Me.IsDead || Combat == null && !Outside) return;
            // "Sonst" gilt nur, wenn die Regel davor nicht zutraf
            var ok = (!rule.Else || !last) && All(rule.Checks);
            last = ok || rule.Else && last;
            if (!ok) continue;
            var count = rule.Each == null ? 1 : CountOf(rule.Each);
            if (count <= 0) continue;
            Acted?.Invoke();
            foreach (var act in rule.Acts)
            {
                if (Me.IsDead || Combat == null && !Outside) return;
                await Perform(act, count);
            }
        }
    }

    public bool All(IEnumerable<Check> checks) => checks.All(Holds);

    IEnumerable<Creature> Foes => Target != null ? new[] { Target } : Combat?.HittableEnemies ?? (IReadOnlyList<Creature>)Array.Empty<Creature>();

    IEnumerable<CardModel> Played(bool thisTurn) => CombatManager.Instance.History.CardPlaysFinished
        .Where(e => e.CardPlay.Card.Owner == _player && (!thisTurn || e.HappenedThisTurn(Combat))).Select(e => e.CardPlay.Card);

    bool Holds(Check c)
    {
        var n = c.N == null ? 0 : Value(c.N);
        switch (c.Kind)
        {
            case Cond.HpBelow: return Me.CurrentHp * 100 < Me.MaxHp * n;
            case Cond.HpFull: return Me.CurrentHp >= Me.MaxHp;
            case Cond.Chance: return Luck.NextInt(100) < n;
            case Cond.Elite: return _player.RunState.CurrentRoom is { RoomType: RoomType.Elite };
            case Cond.Boss: return _player.RunState.CurrentRoom is { RoomType: RoomType.Boss };
            case Cond.EveryNth or Cond.OncePerCombat: return Count?.Invoke(c) ?? false;
        }
        if (Combat == null || Cards == null) return false;
        return c.Kind switch
        {
            Cond.HandEmpty => Others == 0,
            Cond.HandAtLeast => Others >= n,
            Cond.HandAtMost => Others <= n,
            Cond.DrawEmpty => Cards.DrawPile.Cards.Count == 0,
            Cond.DiscardEmpty => Cards.DiscardPile.Cards.Count == 0,
            Cond.FirstCard => !Played(true).Any(),
            Cond.PlayedAtLeast => Played(true).Count() >= n,
            Cond.TurnIs => Cards.TurnNumber == n,
            Cond.HasBlock => Me.Block > 0,
            Cond.NoBlock => Me.Block <= 0,
            Cond.TargetHasBlock => Foes.Any(f => f.Block > 0),
            Cond.TargetNoBlock => Foes.Any(f => f.Block <= 0),
            Cond.OneEnemy => Combat.HittableEnemies.Count == 1,
            Cond.TargetAttacks => Foes.Any(f => f.Monster?.IntendsToAttack ?? false),
            Cond.TargetHasPower => Foes.Any(f => f.HasPower(c.Power!.Id)),
            Cond.SelfHasPower => Me.HasPower(c.Power!.Id),
            Cond.TargetDied => _died,
            Cond.NoEnergy => Cards.Energy <= 0,
            Cond.Upgraded => _card is { IsUpgraded: true },
            _ => false
        };
    }

    // Die Karte selbst zählt nicht zur Hand, auch solange sie noch dort liegt
    int Others => Hand.Cards.Count(c => c != _card);

    int CountOf(Each e)
    {
        var step = e.N == null ? 1 : Math.Max(1, Value(e.N));
        switch (e.Kind)
        {
            case CardCreator.Count.Repeat: return Value(e.N!);
            case CardCreator.Count.Relics: return _player.Relics.Count;
            case CardCreator.Count.MissingHp: return (Me.MaxHp - Me.CurrentHp) / step;
            case CardCreator.Count.Deck: return _player.Deck.Cards.Count / step;
            case CardCreator.Count.Gold: return _player.Gold / step;
        }
        if (Combat == null || Cards == null) return 0;
        int Type(IEnumerable<CardModel> cards, CardType type) => cards.Count(c => c.Type == type);
        var hand = Hand.Cards.Where(c => c != _card);
        return e.Kind switch
        {
            CardCreator.Count.Enemies => Combat.HittableEnemies.Count,
            CardCreator.Count.Hand => Others,
            CardCreator.Count.HandAttacks => Type(hand, CardType.Attack),
            CardCreator.Count.HandSkills => Type(hand, CardType.Skill),
            CardCreator.Count.PlayedTurn => Played(true).Count(),
            CardCreator.Count.AttacksTurn => Type(Played(true), CardType.Attack),
            CardCreator.Count.SkillsTurn => Type(Played(true), CardType.Skill),
            CardCreator.Count.PlayedCombat => Played(false).Count(),
            CardCreator.Count.DrawPile => Cards.DrawPile.Cards.Count,
            CardCreator.Count.DiscardPile => Cards.DiscardPile.Cards.Count,
            CardCreator.Count.ExhaustPile => Cards.ExhaustPile.Cards.Count,
            CardCreator.Count.Energy => Cards.Energy,
            CardCreator.Count.Stars => Cards.Stars,
            CardCreator.Count.Orbs => Cards.OrbQueue.Orbs.Count,
            CardCreator.Count.Turns => Cards.TurnNumber,
            CardCreator.Count.TargetDebuffs => Foes.Sum(f => f.Powers.Count(p => p.TypeForCurrentAmount == PowerType.Debuff)),
            CardCreator.Count.Block => Me.Block / step,
            CardCreator.Count.TargetPower => Foes.Sum(f => f.GetPower(e.Power!.Id)?.Amount ?? 0) / step,
            CardCreator.Count.SelfPower => (Me.GetPower(e.Power!.Id)?.Amount ?? 0) / step,
            _ => 0
        };
    }

    IReadOnlyList<Creature> Targets(Scope scope)
    {
        var enemies = Combat?.HittableEnemies ?? Array.Empty<Creature>();
        switch (scope)
        {
            case Scope.Self: return new[] { Me };
            case Scope.All: return enemies.ToList();
            case Scope.Target when Target != null: return Target.IsAlive ? new[] { Target } : Array.Empty<Creature>();
            default:
                return _player.RunState.Rng.CombatTargets.NextItem(enemies) is { } one ? new[] { one } : Array.Empty<Creature>();
        }
    }

    async Task Perform(Act act, int count)
    {
        var times = act.Times == null ? 1 : Value(act.Times);
        var amount = Value(act.N);
        var total = amount * count * times;
        switch (act.Kind)
        {
            case Do.Damage: await Damage(act, count * times); break;
            case Do.LoseHp when total > 0:
                await CreatureCmd.Damage(_choice, Me, total, ValueProp.Unblockable | ValueProp.Unpowered | ValueProp.Move, Me, _card, Play);
                break;
            case Do.Heal when total > 0: await CreatureCmd.Heal(Me, total); break;
            case Do.MaxHp when total > 0: await CreatureCmd.GainMaxHp(Me, total); break;
            case Do.Block when total > 0:
                // Geschicklichkeit zählt pro "Mal", nicht pro "für jede …"
                for (var i = 0; i < Math.Min(times, 20); i++)
                    await CreatureCmd.GainBlock(Me, Exact(act.N) * count, Lasting || Play == null ? ValueProp.Unpowered : ValueProp.Move, Play);
                break;
            case Do.DoubleBlock when Me.Block > 0: await CreatureCmd.GainBlock(Me, Me.Block, ValueProp.Unpowered, Play); break;
            case Do.Summon when amount * count > 0:
                // Ruft Osty herbei oder erhöht seine max. TP, auch bei anderen Charakteren
                for (var i = 0; i < Math.Min(times, 20); i++) await OstyCmd.Summon(_choice, _player, amount * count, _source);
                break;
            case Do.Draw when total > 0: await CardPileCmd.Draw(_choice, total, _player); break;
            case Do.Discard or Do.Exhaust or Do.Upgrade: await FromHand(act, total); break;
            case Do.GainEnergy when total > 0: await PlayerCmd.GainEnergy(total, _player); break;
            case Do.LoseEnergy when total > 0: await PlayerCmd.LoseEnergy(total, _player); break;
            case Do.GainStars when total > 0: await PlayerCmd.GainStars(total, _player); break;
            case Do.GainGold when total > 0: await PlayerCmd.GainGold(total, _player); break;
            case Do.LoseGold when total > 0: await PlayerCmd.LoseGold(Math.Min(total, _player.Gold), _player); break;
            case Do.Power when amount != 0:
                for (var i = 0; i < (act.Scope == Scope.Random ? Math.Min(count * times, 50) : 1); i++)
                    foreach (var creature in Targets(act.Scope))
                        await PowerCmd.Apply(_choice, act.Power!.ToMutable(), creature, act.Scope == Scope.Random ? amount : total, Me, Lasting ? null : _card);
                break;
            case Do.Orb:
                for (var i = 0; i < Math.Min(total, 20); i++)
                    await OrbCmd.Channel(_choice, ModelDb.GetById<OrbModel>(new ModelId("ORB", act.Orb)).ToMutable(), _player);
                break;
            case Do.Evoke:
                for (var i = 0; i < Math.Min(count * times, 20) && Cards?.OrbQueue.Orbs.Count > 0; i++) await OrbCmd.EvokeNext(_choice, _player);
                break;
            case Do.AddCard: await AddCards(act, total); break;
            case Do.PlayTop when total > 0: await CardPileCmd.AutoPlayFromDrawPile(_choice, _player, Math.Min(total, 20), CardPilePosition.Top, forceExhaust: false); break;
            case Do.FromDiscard: await Fetch(PileType.Discard.GetPile(_player), act, total); break;
            case Do.FromDraw: await Fetch(PileType.Draw.GetPile(_player), act, total); break;
            case Do.CheaperThis when total > 0 && _card != null: _card.EnergyCost.AddThisCombat(-total); _card.InvokeEnergyCostChanged(); break;
            case Do.StrongerThis when _card != null:
                foreach (var v in _card.DynamicVars.Values.Where(v => v is DamageVar || v.Name.StartsWith("Plus"))) v.BaseValue += total;
                break;
            case Do.ChooseNew:
                for (var i = 0; i < Math.Min(count * times, 20); i++) await ChooseNew(act);
                break;
            case Do.RandomNew when total > 0: await AddNew(Roll(act, Math.Min(total, 20), act.Filter)); break;
            case Do.DeckRemove or Do.DeckUpgrade or Do.DeckTransform or Do.DeckCopy:
                for (var i = 0; i < Math.Min(count * times, 20); i++) await FromDeck(act);
                break;
            case Do.CardReward when total > 0: await CardRewards(act, Math.Min(total, 10)); break;
            case Do.GainPotion:
                for (var i = 0; i < Math.Min(total, 10); i++)
                    await PotionCmd.TryToProcure((Combat != null
                        ? PotionFactory.CreateRandomPotionInCombat(_player, _player.RunState.Rng.CombatPotionGeneration)
                        : PotionFactory.CreateRandomPotionOutOfCombat(_player, Luck)).ToMutable(), _player);
                break;
            case Do.PotionSlot when total > 0: await PlayerCmd.GainMaxPotionCount(Math.Min(total, 10), _player); break;
            case Do.GainRelic:
                for (var i = 0; i < Math.Min(total, 10); i++) await GainRelic(act);
                break;
            case Do.ChooseRelic:
                for (var i = 0; i < Math.Min(count * times, 10); i++) await ChooseRelic(act);
                break;
            case Do.EndTurn: PlayerCmd.EndTurn(_player, canBackOut: false); break;
        }
    }

    async Task Damage(Act act, int hits)
    {
        hits = Math.Min(hits, 50);
        if (hits <= 0) return;
        if (act.Scope != Scope.Self && !Lasting && Play != null && _card != null)
        {
            if (act.Scope == Scope.Target && Target is not { IsAlive: true }) return;
            var attack = DamageCmd.Attack(Exact(act.N)).WithHitCount(hits).FromCard(_card, Play);
            attack = act.Scope switch
            {
                Scope.All => attack.TargetingAllOpponents(Combat!),
                Scope.Random => attack.TargetingRandomOpponents(Combat!),
                _ => attack.Targeting(Target!)
            };
            await attack.WithHitFx("vfx/vfx_attack_slash").Execute(_choice);
            _died |= attack.Results.SelectMany(r => r).Any(r => r.WasTargetKilled);
            return;
        }
        for (var i = 0; i < hits; i++)
        {
            var targets = Targets(act.Scope);
            if (targets.Count == 0) return;
            var results = await CreatureCmd.Damage(_choice, targets, Exact(act.N), ValueProp.Unpowered, act.Scope == Scope.Self ? null : Me, null, null);
            _died |= results.Any(r => r.WasTargetKilled && r.Receiver != Me);
        }
    }

    async Task FromHand(Act act, int total)
    {
        var options = Hand.Cards.Where(c => c != _card && act.Filter.FitsOwned(c) && (act.Kind != Do.Upgrade || c.IsUpgradable)).ToList();
        var (min, max) = Range(act, total, options.Count);
        List<CardModel> chosen;
        if (act.Pick == Pick.All) chosen = options;
        else if (max <= 0) return;
        else if (act.Pick == Pick.Random || !CanChoose) chosen = PickRandom(options, max);
        else if (options.Count <= min) chosen = options;
        else
        {
            var prompt = act.Kind switch
            {
                Do.Discard => CardSelectorPrefs.DiscardSelectionPrompt,
                Do.Exhaust => CardSelectorPrefs.ExhaustSelectionPrompt,
                _ => CardSelectorPrefs.UpgradeSelectionPrompt
            };
            var prefs = act.Limit == Limit.Exact ? new CardSelectorPrefs(prompt, max) : new CardSelectorPrefs(Prompt(act, min, max), min, max);
            chosen = (act.Kind == Do.Discard
                ? await CardSelectCmd.FromHandForDiscard(_choice, _player, prefs, options.Contains, _source)
                : await CardSelectCmd.FromHand(_choice, _player, prefs, options.Contains, _source)).ToList();
        }
        switch (act.Kind)
        {
            case Do.Discard: await CardCmd.Discard(_choice, chosen); break;
            case Do.Exhaust: foreach (var c in chosen) await CardCmd.Exhaust(_choice, c); break;
            default: foreach (var c in chosen) CardCmd.Upgrade(c); break;
        }
    }

    List<CardModel> PickRandom(List<CardModel> options, int count)
    {
        var result = new List<CardModel>();
        while (result.Count < count && options.Count > 0)
        {
            var card = (Combat != null ? _player.RunState.Rng.CombatCardSelection : Luck).NextItem(options)!;
            options.Remove(card);
            result.Add(card);
        }
        return result;
    }

    async Task AddCards(Act act, int total)
    {
        if (act.Pile == PileType.Deck)
        {
            await ToDeck(Enumerable.Range(0, Math.Clamp(total, 0, 20))
                .Select(_ => _player.RunState.CreateCard(ModelDb.GetById<CardModel>(act.Card!.Id), _player)).ToList());
            return;
        }
        for (var i = 0; i < Math.Min(total, 20) && Combat != null && act.Card != null; i++)
        {
            var card = Combat.CreateCard(ModelDb.GetById<CardModel>(act.Card.Id), _player);
            var result = await CardPileCmd.AddGeneratedCardToCombat(card, act.Pile, _player,
                act.Pile == PileType.Draw ? CardPilePosition.Random : CardPilePosition.Bottom);
            if (act.Pile != PileType.Hand) CardCmd.PreviewCardPileAdd(result);
            await Cmd.Wait(0.1f);
        }
    }

    async Task Fetch(CardPile pile, Act act, int total)
    {
        var options = pile.Cards.Where(act.Filter.FitsOwned).ToList();
        var (min, max) = Range(act, total, options.Count);
        if (options.Count == 0 || max <= 0) return;
        var chosen = act.Pick == Pick.All || options.Count <= min ? options
            : act.Pick == Pick.Random || !CanChoose ? PickRandom(options, max)
            : (await CardSelectCmd.FromCombatPile(_choice, pile, _player, act.Limit == Limit.Exact
                ? new CardSelectorPrefs(new LocString("cards", "CARD_CREATOR.pick"), max) : new CardSelectorPrefs(Prompt(act, min, max), min, max), options.Contains)).ToList();
        foreach (var card in chosen) await CardPileCmd.Add(card, PileType.Hand);
    }

    // ---------- Auswahl, Deck und Belohnungen ----------

    // Wie viele von "available" Karten gewählt werden dürfen
    (int Min, int Max) Range(Act act, int n, int available)
    {
        var (min, max) = act.Limit switch
        {
            Limit.UpTo => (0, n),
            Limit.AtLeast => (n, available),
            Limit.Range => (n, act.To == null ? n : Value(act.To)),
            Limit.Any => (0, available),
            _ => (n, n)
        };
        max = Math.Clamp(max, 0, available);
        return (Math.Clamp(min, 0, max), max);
    }

    static LocString Prompt(Act act, int min, int max)
    {
        // Mitspieler können gleichzeitig etwas anderes auswählen, darum je Frage ein eigener Eintrag
        var key = $"CARD_CREATOR.prompt_{act.Kind}_{min}_{max}";
        LocManager.Instance.GetTable("cards").MergeWith(new() { [key] = Describe.Prompt(act.Kind, min, max) });
        return new LocString("cards", key);
    }

    async Task FromDeck(Act act)
    {
        var options = PileType.Deck.GetPile(_player).Cards.Where(c => act.Filter.FitsOwned(c) && act.Kind switch
        {
            Do.DeckRemove => c.IsRemovable,
            Do.DeckUpgrade => c.IsUpgradable,
            Do.DeckTransform => c.IsTransformable && c.Type != CardType.Quest,
            _ => c.Type != CardType.Quest
        }).ToList();
        var (min, max) = Range(act, Value(act.N), options.Count);
        if (options.Count == 0 || act.Pick != Pick.All && max <= 0) return;
        List<CardModel> chosen;
        if (act.Pick == Pick.All) chosen = options;
        else if (act.Pick == Pick.Random || !CanChoose) chosen = PickRandom(options, max);
        else if (act.Kind == Do.DeckUpgrade && min == max && act.Filter is { Plain: true, Colorless: false, Upgraded: false })
            chosen = (await CardSelectCmd.FromDeckForUpgrade(_player, new CardSelectorPrefs(CardSelectorPrefs.UpgradeSelectionPrompt, max))).ToList();
        else
            chosen = (await CardSelectCmd.FromDeckGeneric(_player,
                new CardSelectorPrefs(Prompt(act, min, max), min, max) { Cancelable = min == 0 }, options.Contains)).ToList();
        if (chosen.Count == 0) return;
        var style = chosen.Count > 5 ? CardPreviewStyle.GridLayout : CardPreviewStyle.HorizontalLayout;
        switch (act.Kind)
        {
            case Do.DeckRemove: await CardPileCmd.RemoveFromDeck(chosen, showPreview: chosen.Count <= 5); break;
            case Do.DeckUpgrade: CardCmd.Upgrade(chosen, style); break;
            case Do.DeckTransform:
                await CardCmd.Transform(chosen.Select(c => new CardTransformation(c)).ToList(), Luck, style);
                break;
            default: await ToDeck(chosen.Select(c => _player.RunState.CloneCard(c)).ToList()); break;
        }
    }

    async Task ToDeck(IReadOnlyList<CardModel> cards)
    {
        if (cards.Count == 0) return;
        var results = await CardPileCmd.Add(cards, PileType.Deck);
        CardCmd.PreviewCardPileAdd(results, 1.2f, cards.Count > 5 ? CardPreviewStyle.GridLayout : CardPreviewStyle.HorizontalLayout);
    }

    // Neue Karten kommen im Kampf auf die Hand, sonst ins Deck
    async Task AddNew(List<CardModel> cards)
    {
        if (!Outside && Combat != null)
            foreach (var card in cards) await CardPileCmd.AddGeneratedCardToCombat(card, PileType.Hand, _player);
        else await ToDeck(cards);
    }

    IEnumerable<CardPoolModel> Pools(Filter f) =>
        f.Type == CardType.Curse ? new CardPoolModel[] { ModelDb.CardPool<CurseCardPool>() }
        : f.Colorless ? new CardPoolModel[] { ModelDb.CardPool<ColorlessCardPool>() }
        : f.Others ? Foreign()
        : new[] { _player.Character.CardPool };

    // Andere Charaktere, am liebsten schon freigeschaltete
    List<CardPoolModel> Foreign()
    {
        var unlocked = _player.UnlockState.CharacterCardPools.Where(p => p != _player.Character.CardPool).ToList();
        return unlocked.Count > 0 ? unlocked : ModelDb.AllCharacters.Select(c => c.CardPool).Where(p => p != _player.Character.CardPool).ToList();
    }

    CardCreationOptions Options(Filter f)
    {
        // Mit Einschränkung gleich verteilt, sonst mit den üblichen Chancen für seltene Karten
        var options = new CardCreationOptions(Pools(f), CardCreationSource.Other,
            f.Plain ? CardRarityOddsType.RegularEncounter : CardRarityOddsType.Uniform,
            c => f.Fits(c) && c.Rarity is not (CardRarity.Basic or CardRarity.Ancient) && (c.Type != CardType.Curse || c.CanBeGeneratedByModifiers));
        return f.Upgraded ? options.WithFlags(CardCreationFlags.NoUpgradeRoll) : options;
    }

    // Neue, verschiedene Karten auswürfeln
    List<CardModel> Roll(Act act, int count, Filter f)
    {
        List<CardModel> cards;
        if (f.Names.Count > 0)
        {
            var named = f.Ids.Select(ModelDb.GetById<CardModel>).ToList();
            cards = named.Select(c => !Outside && Combat != null ? Combat.CreateCard(c, _player) : _player.RunState.CreateCard(c, _player)).ToList();
        }
        else if (!Outside && Combat != null)
        {
            var options = Options(f).GetPossibleCards(_player).ToList();
            cards = CardFactory.GetDistinctForCombat(_player, options, count, _player.RunState.Rng.CombatCardGeneration).ToList();
        }
        else
        {
            var options = Options(f);
            count = Math.Min(count, options.GetPossibleCards(_player).Distinct().Count());
            cards = count <= 0 ? new() : CardFactory.CreateForReward(_player, count, options).Select(r => r.Card).ToList();
        }
        if (f.Upgraded) foreach (var c in cards.Where(c => c.IsUpgradable)) CardCmd.Upgrade(c, CardPreviewStyle.None);
        return cards;
    }

    async Task ChooseNew(Act act)
    {
        var cards = Roll(act, act.From == null ? 0 : Math.Clamp(Value(act.From), 0, 60), act.Filter);
        var (min, max) = Range(act, Value(act.N), cards.Count);
        if (max <= 0) return;
        var chosen = !CanChoose ? PickRandom(cards, max)
            : cards.Count <= min ? cards
            : (await CardSelectCmd.FromSimpleGrid(_choice, cards, _player, new CardSelectorPrefs(Prompt(act, min, max), min, max))).ToList();
        await AddNew(chosen);
    }

    async Task CardRewards(Act act, int count)
    {
        if (Reward != null) { Reward(act, count); return; }
        await RewardsCmd.OfferCustom(_player, MakeRewards(act, count));
    }

    public List<Reward> MakeRewards(Act act, int count)
    {
        var options = Options(act.Filter);
        var size = Math.Min(Math.Clamp(act.From == null ? 3 : Value(act.From), 1, 10), options.GetPossibleCards(_player).Distinct().Count());
        return size <= 0 ? new() : Enumerable.Range(0, count).Select(_ => (Reward)new CardReward(Options(act.Filter), size, _player)).ToList();
    }

    RelicModel PullRelic(Act act) => act.RelicRarity is { } rarity
        ? RelicFactory.PullNextRelicFromFront(_player, rarity) : RelicFactory.PullNextRelicFromFront(_player);

    // Das Spiel kennt nur "eins oder keins". Für mehrere wird mit den übrigen noch einmal gefragt.
    async Task ChooseRelic(Act act)
    {
        var relics = new List<RelicModel>();
        for (var i = 0; i < Math.Clamp(Value(act.From!), 0, CardCreator.Script.MaxRelics); i++)
        {
            var relic = PullRelic(act);
            // Der Ersatz für einen leeren Vorrat reicht einmal
            if (relic.Id == RelicFactory.FallbackRelic.Id && relics.Any(r => r.Id == relic.Id)) break;
            relics.Add(relic.ToMutable());
        }
        var (min, max) = Range(act, Value(act.N), relics.Count);
        if (max <= 0) return;
        var chosen = new List<RelicModel>();
        if (relics.Count <= min) chosen = relics;
        else if (!CanChoose) chosen = relics.Take(max).ToList(); // ist schon zufällig
        else
            while (chosen.Count < max)
            {
                var left = relics.Except(chosen).ToList();
                if (await RelicChoice.Ask(_player, left, chosen.Count, min, max) is not { } relic) break;
                chosen.Add(relic);
            }
        foreach (var relic in chosen) await RelicCmd.Obtain(relic, _player);
    }

    async Task GainRelic(Act act)
    {
        // Eigene Relikte nur einmal, sonst könnten sie sich endlos gegenseitig erzeugen
        if (act.Relic is CustomRelic && _player.Relics.Any(r => r.Id == act.Relic.Id)) return;
        var relic = act.Relic != null ? ModelDb.GetById<RelicModel>(act.Relic.Id)
            : PullRelic(act);
        await RelicCmd.Obtain(relic.ToMutable(), _player);
    }
}
