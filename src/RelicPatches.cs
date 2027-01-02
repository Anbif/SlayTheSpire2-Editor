using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.RelicPools;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;

namespace CardCreator;

// Bringt eigene Relikte ins Spiel: Truhen und Händler, Startausrüstung, Ahnen. Jeder Spieler bekommt seine.
static class RelicPatches
{
    // Kann man es in Truhen, nach Elitekämpfen oder beim Händler finden?
    public static bool Findable(RelicDef def) => def.Pool != "-"
        && def.Rarity is RelicRarity.Common or RelicRarity.Uncommon or RelicRarity.Rare or RelicRarity.Shop;
    public static bool For(RelicDef def, Player player) => def.Allowed && (def.Pool is "" or "-" || def.Pool == player.Character.CardPool.Id.Entry);
}

[HarmonyPatch(typeof(Player), nameof(Player.PopulateRelicGrabBagIfNecessary))]
static class GrabBagPatch
{
    static void Prefix(Player __instance, out bool __state) => __state = !__instance.RelicGrabBag.IsPopulated;

    static void Postfix(Player __instance, bool __state)
    {
        if (!__state || __instance.RunState is not RunState run) return;
        var own = Session.Relics(__instance.NetId).Where(d => RelicPatches.Findable(d) && RelicPatches.For(d, __instance)).ToList();
        if (own.Count == 0) return;
        // Eigener Zufall, damit derselbe Seed sonst denselben Run ergibt
        var random = new Random(run.Rng.StringSeed.Aggregate(17 + run.GetPlayerSlotIndex(__instance), (h, c) => unchecked(h * 31 + c)));
        foreach (var bag in new[] { __instance.RelicGrabBag, run.SharedRelicGrabBag })
        {
            var deques = (Dictionary<RelicRarity, List<RelicModel>>)AccessTools.Field(typeof(RelicGrabBag), "_deques").GetValue(bag)!;
            var originals = (List<RelicModel>?)AccessTools.Field(typeof(RelicGrabBag), "_originalRelics").GetValue(bag);
            foreach (var def in own)
            {
                var relic = CustomRelic.Of(def);
                if (!deques.TryGetValue(def.Rarity, out var deque)) deques[def.Rarity] = deque = new();
                deque.Insert(random.Next(deque.Count + 1), relic);
                originals?.Add(relic);
            }
        }
    }
}

[HarmonyPatch(typeof(Player), "PopulateStartingRelics")]
static class StartRelicPatch
{
    static void Postfix(Player __instance)
    {
        if (!NewRunPatch.Active) return;
        foreach (var def in Session.Relics(__instance.NetId).Where(d => d.AtStart && RelicPatches.For(d, __instance)))
        {
            var relic = CustomRelic.Of(def).ToMutable();
            relic.FloorAddedToDeck = 1;
            __instance.AddRelicInternal(relic);
        }
    }
}

// Ersetzt Angebote der Ahnen durch eigene Relikte
[HarmonyPatch(typeof(AncientEventModel), "GenerateInitialOptionsWrapper")]
static class AncientPatch
{
    static readonly MethodInfo Option = AccessTools.Method(typeof(AncientEventModel), "RelicOption",
        new[] { typeof(RelicModel), typeof(string), typeof(string) });

    static void Postfix(AncientEventModel __instance, IReadOnlyList<EventOption> __result)
    {
        try
        {
            // Ohne Relikte im Angebot (z. B. bei eigenen Runs mit Modifikatoren) bleibt alles, wie es ist
            if (__result is not List<EventOption> options || __instance.Owner is not { } player) return;
            var places = Enumerable.Range(0, options.Count).Where(i => options[i].Relic != null).ToList();
            var offers = Session.Relics(player.NetId).Where(d => d.Ancients.Contains(__instance.Id.Entry) && RelicPatches.For(d, player)
                && !Blacklist.Blocks(player, CustomRelic.Of(d)) && player.Relics.All(r => r.Id != Slots.RelicId(d.Slot))
                && __instance.Rng.NextInt(100) < d.AncientChance).ToList();
            var replaced = new List<(EventOption Own, EventOption Old)>();
            while (offers.Count > 0 && places.Count > 0)
            {
                var def = __instance.Rng.NextItem(offers)!;
                offers.Remove(def);
                // Von hinten ersetzen nähme immer dasselbe Angebot weg, darum zufällig
                var place = __instance.Rng.NextItem(places);
                places.Remove(place);
                var old = options[place];
                options[place] = (EventOption)Option.Invoke(__instance, new object?[]
                    { CustomRelic.Of(def).ToMutable(), "INITIAL", __instance is Neow ? "NEOW.pages.DONE.POSITIVE.description" : null })!;
                replaced.Add((options[place], old));
            }
            if (replaced.Count > 0 && Blacklist.Undecided)
            {
                Task Check() => Recheck(__instance, player, options, replaced);
                _ = Session.Multi ? Turns.Run(player, Check) : Check();
            }
        }
        catch (Exception e) { Mod.Error(e); }
    }

    // Neow bietet schon an, während die Blacklist für den Run noch gewählt wird.
    // Danach bekommen gesperrte eigene Relikte wieder das ursprüngliche Angebot.
    static async Task Recheck(AncientEventModel ancient, Player player, List<EventOption> options, List<(EventOption Own, EventOption Old)> replaced)
    {
        try
        {
            if (!await Blacklist.RunReady(player.RunState)) return;
            var changed = false;
            foreach (var (own, old) in replaced)
            {
                var place = options.IndexOf(own);
                if (place < 0 || own.Relic == null || own.WasChosen || !Blacklist.Blocks(player, own.Relic)) continue;
                options[place] = old;
                changed = true;
            }
            if (!changed || ancient.IsFinished) return;
            AccessTools.Method(typeof(EventModel), "SetEventState").Invoke(ancient, new object?[] { ancient.Description, options.ToList() });
        }
        catch (Exception e) { Mod.Error(e); }
    }
}

// Das Spiel sucht jedes Relikt in seinen eigenen Vorräten
[HarmonyPatch(typeof(RelicModel), nameof(RelicModel.Pool), MethodType.Getter)]
static class RelicPoolPatch
{
    static bool Prefix(RelicModel __instance, ref RelicPoolModel __result)
    {
        if (__instance is not CustomRelic) return true;
        __result = ModelDb.RelicPool<SharedRelicPool>();
        return false;
    }
}

[HarmonyPatch(typeof(RelicModel), nameof(RelicModel.Icon), MethodType.Getter)]
static class RelicIconPatch
{
    static bool Prefix(RelicModel __instance, ref Texture2D __result)
    {
        if (__instance is not CustomRelic { Def: { } def } || Pictures.Relic(def, 96) is not { } icon) return true;
        __result = icon;
        return false;
    }
}

[HarmonyPatch(typeof(RelicModel), nameof(RelicModel.IconOutline), MethodType.Getter)]
static class RelicOutlinePatch
{
    static bool Prefix(RelicModel __instance, ref Texture2D __result)
    {
        if (__instance is not CustomRelic { Def: { } def } || Pictures.Outline(def, 96) is not { } icon) return true;
        __result = icon;
        return false;
    }
}

[HarmonyPatch(typeof(RelicModel), nameof(RelicModel.BigIcon), MethodType.Getter)]
static class RelicBigIconPatch
{
    static bool Prefix(RelicModel __instance, ref Texture2D __result)
    {
        if (__instance is not CustomRelic { Def: { } def } || Pictures.Relic(def, 256) is not { } icon) return true;
        __result = icon;
        return false;
    }
}

// Das Spiel legt alle Karten einer Belohnung in eine Reihe. Ab sechs Karten ragt sie aus dem Bild,
// darum dann zwei etwas kleinere Reihen.
[HarmonyPatch(typeof(NCardRewardSelectionScreen), nameof(NCardRewardSelectionScreen.RefreshOptions))]
static class WideRewardPatch
{
    const float Scale = 0.82f, StepX = 350, StepY = 355;

    static void Postfix(NCardRewardSelectionScreen __instance, IReadOnlyList<CardCreationResult> __0, Control ____cardRow,
        Control ____rewardAlternativesContainer, Tween? ____cardTween)
    {
        try
        {
            if (__0.Count <= 5) return;
            ____cardTween?.Kill(); // wollte alle in eine Reihe schieben
            ____cardRow.PivotOffset = Vector2.Zero;
            ____cardRow.Scale = Vector2.One * Scale;
            var holders = ____cardRow.GetChildren().OfType<NGridCardHolder>().Where(h => !h.IsQueuedForDeletion()).ToList();
            var top = (holders.Count + 1) / 2;
            for (var i = 0; i < holders.Count; i++)
            {
                var (row, place, size) = i < top ? (0, i, top) : (1, i - top, holders.Count - top);
                holders[i].Position = new Vector2((place - (size - 1) / 2f) * StepX, (row - 0.5f) * StepY);
                holders[i].Modulate = Colors.White;
            }
            if (__instance.HasMeta("card_creator_wide")) return;
            __instance.SetMeta("card_creator_wide", true);
            ____rewardAlternativesContainer.Position += new Vector2(0, 75);
        }
        catch (Exception e) { Mod.Error(e); }
    }
}
