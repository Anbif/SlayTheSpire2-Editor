using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.ValueProps;

namespace CardCreator;

// Wirkt nach dem Ausspielen weiter: "Immer wenn …", "Zu Beginn deines Zuges" usw.
public sealed class CustomCardPower : PowerModel
{
    internal CustomCard? Source { get; private set; }
    bool _once;      // "Im nächsten Zug": nur einmal
    bool _upgraded;
    int _x;
    bool _busy;      // die eigene Wirkung löst sich nicht selbst wieder aus
    bool _fresh;     // das Ausspielen der Karte selbst zählt noch nicht

    public override PowerType Type => PowerType.Buff;
    public override PowerStackType StackType => PowerStackType.Counter;
    public override PowerInstanceType InstanceType => PowerInstanceType.Instanced;
    public override LocString Title => Source == null ? base.Title : new LocString("cards", Source.Id.Entry + ".title");
    protected override string SmartDescriptionLocKey => Source == null ? base.SmartDescriptionLocKey : Key(Source.Slot, _once, _upgraded) + ".smartDescription";

    internal static string Key(int slot, bool once, bool upgraded) => $"CUSTOM_CARD_POWER_{slot}_{(once ? "ONCE" : "ALWAYS")}_{(upgraded ? "UP" : "BASE")}";

    internal static IEnumerable<Rule> RulesOf(CardDef def, bool once) => def.Parsed.Rules
        .Where(r => Script.Lasting(r.Trigger) && r.Trigger == Trigger.NextTurn == once);

    internal static async Task Install(PlayerChoiceContext choice, CustomCard card, bool once, int x)
    {
        var owner = card.Owner.Creature;
        var same = owner.Powers.OfType<CustomCardPower>().FirstOrDefault(p =>
            p.Source?.Slot == card.Slot && p._once == once && p._upgraded == card.IsUpgraded && p._x == x);
        if (same != null)
        {
            same._fresh = true;
            await PowerCmd.ModifyAmount(choice, same, 1, owner, card);
            return;
        }
        var power = (CustomCardPower)ModelDb.Power<CustomCardPower>().ToMutable();
        (power.Source, power._once, power._upgraded, power._x, power._fresh) = (card, once, card.IsUpgraded, x, true);
        await PowerCmd.Apply(choice, power, owner, 1, owner, card);
    }

    async Task Fire(PlayerChoiceContext choice, params Trigger[] triggers)
    {
        if (_busy || Source?.Def is not { } def || Owner.Player is not { } player || Owner.IsDead) return;
        var rules = RulesOf(def, _once).Where(r => triggers.Contains(r.Trigger)).ToList();
        if (rules.Count == 0) return;
        _busy = true;
        try
        {
            Flash();
            for (var i = 0; i < Amount && Owner.IsAlive; i++)
                await new Runner(choice, Source, player) { X = _x, Lasting = true }.Execute(rules);
        }
        finally { _busy = false; }
    }

    bool Mine(Player player) => player == Owner.Player;

    public override async Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
    {
        if (!Mine(player)) return;
        await Fire(choiceContext, Trigger.TurnStart, Trigger.NextTurn);
        if (_once) await PowerCmd.Remove(this);
    }

    public override Task BeforeSideTurnEnd(PlayerChoiceContext choiceContext, CombatSide side, IEnumerable<Creature> participants) =>
        participants.Contains(Owner) ? Fire(choiceContext, Trigger.TurnEnd) : Task.CompletedTask;

    public override Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        if (!Mine(cardPlay.Card.Owner)) return Task.CompletedTask;
        if (_fresh && (cardPlay.Card as CustomCard)?.Slot == Source?.Slot)
        {
            if (cardPlay.IsLastInSeries) _fresh = false;
            return Task.CompletedTask;
        }
        return cardPlay.Card.Type switch
        {
            CardType.Attack => Fire(choiceContext, Trigger.CardPlayed, Trigger.AttackPlayed),
            CardType.Skill => Fire(choiceContext, Trigger.CardPlayed, Trigger.SkillPlayed),
            CardType.Power => Fire(choiceContext, Trigger.CardPlayed, Trigger.PowerPlayed),
            _ => Fire(choiceContext, Trigger.CardPlayed)
        };
    }

    public override Task AfterCardDrawn(PlayerChoiceContext choiceContext, CardModel card, bool fromHandDraw) =>
        Mine(card.Owner) ? Fire(choiceContext, Trigger.CardDrawn) : Task.CompletedTask;

    public override Task AfterCardDiscarded(PlayerChoiceContext choiceContext, CardModel card) =>
        Mine(card.Owner) ? Fire(choiceContext, Trigger.CardDiscarded) : Task.CompletedTask;

    public override Task AfterCardExhausted(PlayerChoiceContext choiceContext, CardModel card, bool causedByEthereal) =>
        Mine(card.Owner) ? Fire(choiceContext, Trigger.CardExhausted) : Task.CompletedTask;

    public override Task AfterBlockGained(Creature creature, decimal amount, ValueProp props, CardModel? cardSource) =>
        creature == Owner && amount > 0 ? Fire(new ThrowingPlayerChoiceContext(), Trigger.BlockGained) : Task.CompletedTask;

    public override Task AfterDamageReceived(PlayerChoiceContext choiceContext, Creature target, DamageResult result, ValueProp props, Creature? dealer, CardModel? cardSource) =>
        target == Owner && result.UnblockedDamage > 0 ? Fire(choiceContext, Trigger.HpLost) : Task.CompletedTask;

    public override Task AfterDeath(PlayerChoiceContext choiceContext, Creature creature, bool wasRemovalPrevented, float deathAnimLength) =>
        creature.Side != Owner.Side && !wasRemovalPrevented ? Fire(choiceContext, Trigger.EnemyDied) : Task.CompletedTask;

    public override Task AfterHandEmptied(PlayerChoiceContext choiceContext, Player player) =>
        Mine(player) ? Fire(choiceContext, Trigger.HandEmptied) : Task.CompletedTask;

    public override Task AfterShuffle(PlayerChoiceContext choiceContext, Player shuffler) =>
        Mine(shuffler) ? Fire(choiceContext, Trigger.Shuffled) : Task.CompletedTask;
}
