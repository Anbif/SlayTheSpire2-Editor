using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.Unlocks;
using MegaCrit.Sts2.Core.ValueProps;

namespace CardCreator;

// Ein Relikt, dessen Eigenschaften aus dem Editor kommen
public abstract class CustomRelic : RelicModel
{
    internal int Slot { get; }
    internal RelicDef? Def => Session.Relic(Slot);
    internal static CustomRelic Of(RelicDef def) => Slots.Relic(def.Slot);

    static readonly Script Empty = new();
    Script Script => Def?.Parsed ?? Empty;

    protected CustomRelic() => Slot = Slots.Of(GetType());

    public override RelicRarity Rarity => Def?.Rarity ?? RelicRarity.Event;
    protected override string IconBaseName => "circlet"; // solange es kein eigenes Bild gibt
    public override bool HasUponPickupEffect => Script.On(Trigger.Obtained).Any();
    public override bool SpawnsPets => Script.Acts.Any(a => a.Kind == Do.Summon);
    public override bool IsAllowed(IRunState runState) => Def != null;
    protected override IEnumerable<IHoverTip> ExtraHoverTips =>
        CustomCard.TipsFor(Script, () => HoverTipFactory.ForEnergy(this));

    // ---------- Was der Spielstand sich merkt ----------

    // Startrelikte gibt es, bevor eine Kartenauswahl möglich ist. Dann wirkt "Beim Aufheben" im ersten Raum.
    [SavedProperty(SerializationCondition.SaveIfNotTypeDefault)]
    public bool CreatorWaiting { get; set; }

    // Zählerstände von "Jedes 3. Mal", einer je Regel
    [SavedProperty(SerializationCondition.SaveIfNotTypeDefault)]
    public string? CreatorCounts { get; set; }

    HashSet<Check>? _usedThisCombat;
    List<(Act Act, int Count)>? _rewards;
    bool _busy; // die eigene Wirkung löst sich nicht selbst wieder aus

    protected override void AfterCloned()
    {
        base.AfterCloned();
        (_usedThisCombat, _rewards, _busy, _starting, _later) = (null, null, false, false, null);
    }

    List<Check> Counters => Script.Rules.SelectMany(r => r.Checks).Where(c => c.Kind == Cond.EveryNth).ToList();
    int[] Counts() => (CreatorCounts ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(t => int.TryParse(t, out var n) ? n : 0).ToArray();

    public override bool ShowCounter => IsMutable && Counters.Count > 0;
    public override int DisplayAmount => Counts().FirstOrDefault();

    bool CountUp(Check check)
    {
        if (check.Kind == Cond.OncePerCombat)
            return (_usedThisCombat ??= new(ReferenceEqualityComparer.Instance)).Add(check);
        var index = Counters.FindIndex(c => ReferenceEquals(c, check));
        if (index < 0) return false;
        var counts = Counts();
        if (counts.Length <= index) Array.Resize(ref counts, index + 1);
        var due = ++counts[index] >= Math.Max(1, check.N?.Base ?? 1);
        if (due) counts[index] = 0;
        CreatorCounts = string.Join(",", counts);
        InvokeDisplayAmountChanged();
        return due;
    }

    // ---------- Auslöser ----------

    async Task Fire(PlayerChoiceContext choice, params Trigger[] triggers)
    {
        if (_busy || Def == null || IsMelted || Owner is not { } player || player.Creature.IsDead) return;
        var rules = Script.Rules.Where(r => triggers.Contains(r.Trigger)).ToList();
        if (rules.Count == 0) return;
        var outside = Script.Outside(triggers[0]);
        if (!outside && player.Creature.CombatState == null) return;
        _busy = true;
        try
        {
            await new Runner(choice, this, player)
            {
                Count = CountUp,
                Outside = outside,
                Acted = Flash,
                // Nach dem Kampf kommen Karten zu den übrigen Belohnungen
                Reward = triggers.Contains(Trigger.CombatEnd) ? (act, count) => (_rewards ??= new()).Add((act, count)) : null
            }.Execute(rules);
        }
        catch (Exception e) { Mod.Error(e); }
        finally { _busy = false; }
    }

    Task Fire(params Trigger[] triggers) => Fire(new BlockingPlayerChoiceContext(), triggers);

    public override Task AfterObtained()
    {
        if (Owner.RunState.CurrentRoom != null) return Fire(Trigger.Obtained);
        CreatorWaiting = HasUponPickupEffect;
        // Im Mehrspieler legt das Spiel die Relikte vor Neow noch einmal neu an, dann beginnt es dort
        if (CreatorWaiting && !(Session.Multi && Owner.RunState.ExtraFields.StartedWithNeow)) _ = StartWhenReady();
        return Task.CompletedTask;
    }

    public override async Task AfterRoomEntered(AbstractRoom room)
    {
        if (CreatorWaiting) _ = StartWhenReady(); // nach dem Laden
        var triggers = new List<Trigger> { Trigger.RoomEntered };
        if (room is MerchantRoom) triggers.Add(Trigger.ShopEntered);
        if (room is RestSiteRoom) triggers.Add(Trigger.RestEntered);
        // Im Mehrspieler könnten andere bei Neow schon weiter sein, bevor hier aufgeblendet ist. Darum zählt der Raum.
        if (StartOfRun) triggers.Insert(0, Trigger.ActEntered);
        // Mitten im Kampfbeginn darf im Mehrspieler niemand allein entscheiden, das folgt dann im ersten Zug
        if (Session.Multi && room is CombatRoom && Script.Rules.Any(r => triggers.Contains(r.Trigger) && r.Acts.Any(Asks)))
        {
            _later = triggers;
            return;
        }
        // Auch hier ist der Bildschirm noch dunkel, eine Auswahl muss warten
        if (Script.Rules.Any(r => triggers.Contains(r.Trigger) && r.Acts.Any(Asks))) _ = FireWhenVisible(triggers);
        else foreach (var trigger in triggers) await Fire(trigger);
    }

    static bool Asks(Act act) => act.Kind is Do.ChooseNew or Do.CardReward or Do.GainRelic or Do.ChooseRelic
        || act.Kind is Do.DeckRemove or Do.DeckUpgrade or Do.DeckTransform or Do.DeckCopy && act.Pick == Pick.Choose;

    List<Trigger>? _later;
    bool StartOfRun => Session.Multi && Owner.RunState is { CurrentActIndex: 0, TotalFloor: <= 1, CurrentRoom: EventRoom };

    Task FireWhenVisible(List<Trigger> triggers) => Turns.Run(Owner, async () =>
    {
        if (!await Blacklist.RunReady(Owner.RunState)) return;
        foreach (var trigger in triggers) await Fire(trigger);
    });

    // Der Run blendet erst auf, wenn der erste Raum fertig ist. Eine Kartenauswahl darf ihn darum nicht
    // aufhalten, und vorher soll die Blacklist gewählt sein. Bis dahin bleibt CreatorWaiting gespeichert.
    async Task StartWhenReady()
    {
        if (_starting) return;
        _starting = true;
        await Turns.Run(Owner, async () =>
        {
            if (!await Blacklist.RunReady(Owner.RunState) || !CreatorWaiting || !Owner.Relics.Contains(this)) return;
            CreatorWaiting = false;
            await Fire(Trigger.Obtained);
        });
        _starting = false;
    }
    bool _starting;

    public override Task AfterActEntered()
    {
        if (!Session.Multi) return Fire(Trigger.ActEntered);
        if (StartOfRun) return Task.CompletedTask; // schon beim Betreten des Raums
        if (!Script.Rules.Any(r => r.Trigger == Trigger.ActEntered && r.Acts.Any(Asks))) return Fire(Trigger.ActEntered);
        _ = FireWhenVisible(new() { Trigger.ActEntered });
        return Task.CompletedTask;
    }

    public override Task AfterRestSiteHeal(Player player, bool isMimicked) =>
        player == Owner ? Fire(Trigger.Rested) : Task.CompletedTask;

    public override Task BeforeCombatStart()
    {
        _usedThisCombat = null;
        _rewards = null;
        return Task.CompletedTask;
    }

    public override Task AfterCombatVictory(CombatRoom room) => Fire(Trigger.CombatEnd);

    public override bool TryModifyRewards(Player player, List<Reward> rewards, AbstractRoom? room)
    {
        if (player != Owner || room is not CombatRoom || _rewards is not { Count: > 0 } waiting) return false;
        _rewards = null;
        var runner = new Runner(new BlockingPlayerChoiceContext(), this, player) { Outside = true };
        foreach (var (act, count) in waiting) rewards.AddRange(runner.MakeRewards(act, count));
        return true;
    }

    public override async Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
    {
        if (player != Owner) return;
        if (_later is { } waiting)
        {
            _later = null;
            foreach (var trigger in waiting) await Fire(choiceContext, trigger);
        }
        if (player.PlayerCombatState?.TurnNumber == 1) await Fire(choiceContext, Trigger.CombatStart);
        await Fire(choiceContext, Trigger.TurnStart);
    }

    public override Task BeforeSideTurnEnd(PlayerChoiceContext choiceContext, CombatSide side, IEnumerable<Creature> participants) =>
        participants.Contains(Owner.Creature) ? Fire(choiceContext, Trigger.TurnEnd) : Task.CompletedTask;

    public override Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay) =>
        cardPlay.Card.Owner != Owner ? Task.CompletedTask : cardPlay.Card.Type switch
        {
            CardType.Attack => Fire(choiceContext, Trigger.CardPlayed, Trigger.AttackPlayed),
            CardType.Skill => Fire(choiceContext, Trigger.CardPlayed, Trigger.SkillPlayed),
            CardType.Power => Fire(choiceContext, Trigger.CardPlayed, Trigger.PowerPlayed),
            _ => Fire(choiceContext, Trigger.CardPlayed)
        };

    public override Task AfterCardDrawn(PlayerChoiceContext choiceContext, CardModel card, bool fromHandDraw) =>
        card.Owner == Owner ? Fire(choiceContext, Trigger.CardDrawn) : Task.CompletedTask;

    public override Task AfterCardDiscarded(PlayerChoiceContext choiceContext, CardModel card) =>
        card.Owner == Owner ? Fire(choiceContext, Trigger.CardDiscarded) : Task.CompletedTask;

    public override Task AfterCardExhausted(PlayerChoiceContext choiceContext, CardModel card, bool causedByEthereal) =>
        card.Owner == Owner ? Fire(choiceContext, Trigger.CardExhausted) : Task.CompletedTask;

    public override Task AfterBlockGained(Creature creature, decimal amount, ValueProp props, CardModel? cardSource) =>
        creature == Owner.Creature && amount > 0 ? Fire(new ThrowingPlayerChoiceContext(), Trigger.BlockGained) : Task.CompletedTask;

    public override Task AfterDamageReceived(PlayerChoiceContext choiceContext, Creature target, DamageResult result, ValueProp props, Creature? dealer, CardModel? cardSource) =>
        target == Owner.Creature && result.UnblockedDamage > 0 ? Fire(choiceContext, Trigger.HpLost) : Task.CompletedTask;

    public override Task AfterDeath(PlayerChoiceContext choiceContext, Creature creature, bool wasRemovalPrevented, float deathAnimLength) =>
        creature.Side != Owner.Creature.Side && !wasRemovalPrevented ? Fire(choiceContext, Trigger.EnemyDied) : Task.CompletedTask;

    public override Task AfterHandEmptied(PlayerChoiceContext choiceContext, Player player) =>
        player == Owner ? Fire(choiceContext, Trigger.HandEmptied) : Task.CompletedTask;

    public override Task AfterShuffle(PlayerChoiceContext choiceContext, Player shuffler) =>
        shuffler == Owner ? Fire(choiceContext, Trigger.Shuffled) : Task.CompletedTask;

    public override Task AfterPotionUsed(PotionModel potion, Creature? target) =>
        potion.Owner == Owner ? Fire(new ThrowingPlayerChoiceContext(), Trigger.PotionUsed) : Task.CompletedTask;
}

// Liefert der Card Blacklist alle eigenen Relikte.
// Das Spiel selbst kennt diesen Vorrat nicht.
public sealed class CustomRelicPool : RelicPoolModel
{
    public override string EnergyColorName => "colorless";
    protected override IEnumerable<RelicModel> GenerateAllRelics() => Array.Empty<RelicModel>();
    public override IEnumerable<RelicModel> GetUnlockedRelics(UnlockState unlockState) =>
        Store.Relics.Select(CustomRelic.Of).ToList();
}
