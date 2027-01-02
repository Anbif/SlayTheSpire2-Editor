using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.ValueProps;

namespace CardCreator;

// Eine Karte, deren Eigenschaften aus dem Editor kommen
public abstract class CustomCard : CardModel
{
    internal int Slot { get; }
    internal CardDef? Def => Session.Card(Slot);
    internal static CustomCard Of(CardDef def) => Slots.Card(def.Slot);

    static readonly Script Empty = new();
    Script Script => Def?.Parsed ?? Empty;

    protected CustomCard() : base(1, CardType.Skill, CardRarity.Common, TargetType.Self, shouldShowInCardLibrary: true) =>
        Slot = Slots.Of(GetType());

    public override CardType Type => Def?.Type ?? CardType.Skill;
    public override CardRarity Rarity => Def?.Rarity ?? CardRarity.Common;
    protected override bool HasEnergyCostX => Def is { CostX: true };
    protected override int CanonicalEnergyCost => Def?.Cost ?? -1;
    public override CardMultiplayerConstraint MultiplayerConstraint => Def is { MultiplayerOnly: true } ? CardMultiplayerConstraint.MultiplayerOnly : CardMultiplayerConstraint.None;
    public override int MaxUpgradeLevel => Type is CardType.Curse or CardType.Status ? 0 : 1;
    public override string PortraitPath => MissingPortraitPath;
    public override string BetaPortraitPath => MissingPortraitPath;

    // Im Run gehört die Karte zum Charakter (z. B. fürs Verwandeln), gezeichnet wird sie immer weiß
    public override CardPoolModel Pool => Type == CardType.Curse ? ModelDb.CardPool<CurseCardPool>()
        : IsMutable && Owner?.Character is { } character ? character.CardPool : ModelDb.CardPool<CustomCardPool>();
    public override CardPoolModel VisualCardPool => ModelDb.CardPool<CustomCardPool>();

    public override TargetType TargetType
    {
        get
        {
            var script = Script;
            if (script.NeedsTarget) return TargetType.AnyEnemy;
            var scopes = script.On(Trigger.Play).SelectMany(r => r.Acts).Select(a => a.Scope).ToList();
            return scopes.Contains(Scope.All) ? TargetType.AllEnemies
                : scopes.Contains(Scope.Random) ? TargetType.RandomEnemy : TargetType.Self;
        }
    }

    public override IEnumerable<CardKeyword> CanonicalKeywords
    {
        get
        {
            var keywords = Script.Keywords.ToHashSet();
            if (Def is null or { Cost: < 0, CostX: false }) keywords.Add(CardKeyword.Unplayable);
            return keywords;
        }
    }

    protected override IEnumerable<DynamicVar> CanonicalVars => Script.Numbers.Select(n =>
        n.Var.TrimEnd("0123456789".ToCharArray()) switch
        {
            "Damage" => new DamageVar(n.Var, n.Base, ValueProp.Move),
            "Block" => new BlockVar(n.Var, n.Base, ValueProp.Move),
            "Energy" => new EnergyVar(n.Var, n.Base),
            "Stars" => new StarsVar(n.Var, n.Base),
            "Summon" => new SummonVar(n.Var, n.Base),
            _ => new DynamicVar(n.Var, n.Base)
        });

    public override bool GainsBlock => Script.Acts.Any(a => a.Kind is Do.Block);

    protected override IEnumerable<IHoverTip> ExtraHoverTips => TipsFor(Script, () => EnergyHoverTip);

    internal static IEnumerable<IHoverTip> TipsFor(Script script, Func<IHoverTip> energy)
    {
        var powers = script.Acts.Select(a => a.Power)
            .Concat(script.Rules.SelectMany(r => r.Checks).Select(c => c.Power))
            .Concat(script.Rules.Select(r => r.Each?.Power));
        foreach (var power in powers.Where(p => p != null).Distinct()) yield return HoverTipFactory.FromPower(power!);
        if (script.Acts.Any(a => a.Kind is Do.GainEnergy)) yield return energy();
        if (script.Acts.Any(a => a.Kind is Do.Exhaust)) yield return HoverTipFactory.FromKeyword(CardKeyword.Exhaust);
        if (script.Acts.Any(a => a.Kind is Do.Summon)) yield return HoverTipFactory.Static(StaticHoverTip.SummonStatic);
        if (script.Acts.Any(a => a.Kind is Do.DeckTransform)) yield return HoverTipFactory.Static(StaticHoverTip.Transform);
        foreach (var orb in script.Acts.Where(a => a.Kind == Do.Orb).Select(a => a.Orb).Distinct())
            yield return orb switch
            {
                "LIGHTNING_ORB" => HoverTipFactory.FromOrb<LightningOrb>(),
                "FROST_ORB" => HoverTipFactory.FromOrb<FrostOrb>(),
                "DARK_ORB" => HoverTipFactory.FromOrb<DarkOrb>(),
                "PLASMA_ORB" => HoverTipFactory.FromOrb<PlasmaOrb>(),
                _ => HoverTipFactory.FromOrb<GlassOrb>()
            };
        // Eine Karte, die sich selbst erzeugt, würde sich sonst endlos selbst zeigen
        foreach (var card in script.Acts.Select(a => a.Card).Where(c => c is not (null or CustomCard)).Distinct())
            yield return HoverTipFactory.FromCard(card!);
    }

    Runner Run(PlayerChoiceContext choice, CardPlay? play = null) => new(choice, this, Owner)
    {
        Play = play,
        Target = play?.Target,
        X = EnergyCost.CostsX && play != null ? ResolveEnergyXValue() : 0
    };

    protected override bool IsPlayable => Def != null && (Script.PlayableIf.Count == 0
        || new Runner(new ThrowingPlayerChoiceContext(), this, Owner).All(Script.PlayableIf));

    // Goldener Rand, wenn eine Bedingung gerade erfüllt ist
    protected override bool ShouldGlowGoldInternal
    {
        get
        {
            var rules = Script.On(Trigger.Play).Where(r => r.Checks.Count > 0
                && r.Checks.All(c => c.Kind is not (Cond.Chance or Cond.TargetDied or Cond.Upgraded))).ToList();
            if (rules.Count == 0) return false;
            var run = new Runner(new ThrowingPlayerChoiceContext(), this, Owner);
            return rules.Any(r => run.All(r.Checks));
        }
    }

    protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        var script = Script;
        var run = Run(choiceContext, cardPlay);
        if (Type != CardType.Attack)
        {
            var summons = script.On(Trigger.Play).Any(r => r.Acts.Any(a => a.Kind == Do.Summon));
            await CreatureCmd.TriggerAnim(Owner.Creature, summons ? Necrobinder.GetSummonAnimIfApplicable(Owner.Character) : "Cast",
                summons ? Necrobinder.GetSummonDelayIfApplicable(Owner.Character) : Owner.Character.CastAnimDelay);
        }
        await run.Execute(script.On(Trigger.Play));
        if (Owner.Creature.IsDead || Def == null) return;
        foreach (var once in new[] { false, true })
            if (CustomCardPower.RulesOf(Def, once).Any())
                await CustomCardPower.Install(choiceContext, this, once, run.X);
    }

    Task Own(Trigger trigger, PlayerChoiceContext choice) =>
        Script.On(trigger).Any() ? Run(choice).Execute(Script.On(trigger)) : Task.CompletedTask;

    public override Task AfterCardDrawn(PlayerChoiceContext choiceContext, CardModel card, bool fromHandDraw) =>
        card == this ? Own(Trigger.SelfDrawn, choiceContext) : Task.CompletedTask;

    public override Task AfterCardDiscarded(PlayerChoiceContext choiceContext, CardModel card) =>
        card == this ? Own(Trigger.SelfDiscarded, choiceContext) : Task.CompletedTask;

    public override Task AfterCardExhausted(PlayerChoiceContext choiceContext, CardModel card, bool causedByEthereal) =>
        card == this ? Own(Trigger.SelfExhausted, choiceContext) : Task.CompletedTask;

    public override bool HasTurnEndInHandEffect => Script.On(Trigger.SelfInHand).Any();
    protected override Task OnTurnEndInHand(PlayerChoiceContext choiceContext) => Own(Trigger.SelfInHand, choiceContext);

    protected override void OnUpgrade()
    {
        if (Def is not { } def) return;
        foreach (var n in Script.Numbers)
            if (n.Up != n.Base && DynamicVars.TryGetValue(n.Var, out var variable)) variable.UpgradeValueBy(n.Up - n.Base);
        if (!def.CostX && def.Cost >= 0) EnergyCost.UpgradeBy(def.UpgradeCost - def.Cost);
    }
}

// Liefert die weiße Farbe und für die Card Blacklist die Liste der eigenen Karten.
// Das Spiel selbst zieht nie aus diesem Pool, das regelt PoolPatch.
public sealed class CustomCardPool : CardPoolModel
{
    public override string Title => "custom";
    public override string EnergyColorName => "colorless";
    public override string CardFrameMaterialPath => "card_frame_colorless";
    public override Godot.Color DeckEntryCardColor => new("F2F0EA");
    public override Godot.Color EnergyOutlineColor => new("4A4A52");
    public override bool IsColorless => false;
    // Immer frisch, denn der Editor ändert die Karten laufend. Statuskarten verteilt das Spiel nie zufällig.
    public override IEnumerable<CardModel> AllCards => Store.Cards.Where(d => d.Type != CardType.Status).Select(CustomCard.Of).ToList();
    protected override CardModel[] GenerateAllCards() => Array.Empty<CardModel>();
}
