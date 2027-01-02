using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

namespace CardCreator;

[ModInitializer(nameof(Init))]
public static class Mod
{
    public static void Init()
    {
        Store.Load();
        new Harmony("cardcreator").PatchAll(typeof(Mod).Assembly);
        Session.Tidy();
        ((SceneTree)Engine.GetMainLoop()).ProcessFrame += Session.Tick;
    }

    public static void Error(object e) => GD.PrintErr("[CardCreator] " + e);
}

// Sobald das Spiel alle Karten kennt, bekommen die belegten Plätze ihre Texte
[HarmonyPatch(typeof(ModelDb), nameof(ModelDb.InitIds))]
static class ReadyPatch
{
    static void Postfix()
    {
        Slots.Ready = true;
        // Manche Muster haben sich schon vor den Texten ein Bild gemacht
        foreach (var def in Store.Cards.ToList()) Slots.Rebuild(def.Slot);
        Store.WriteTexts();
    }
}

[HarmonyPatch(typeof(LocManager), nameof(LocManager.SetLanguage))]
static class LanguagePatch
{
    static void Postfix()
    {
        foreach (var def in Store.Cards) def.Reparse();
        foreach (var def in Store.Relics) def.Reparse();
        foreach (var def in Session.Guests) def.Reparse();
        Store.WriteTexts();
    }
}

// Eigene Karten in Belohnungen, beim Händler und überall sonst, wo das Spiel Karten zieht.
// Läuft vor der Card Blacklist. Im Mehrspieler findet jeder nur seine eigenen.
[HarmonyPatch(typeof(CardPoolModel), nameof(CardPoolModel.GetUnlockedCards))]
static class PoolPatch
{
    public static bool Belongs(CardDef def, CardPoolModel pool) => def.Pool != "-" && pool switch
    {
        CurseCardPool => def.Type == CardType.Curse,
        _ when def.Type is CardType.Curse or CardType.Status => false,
        ColorlessCardPool => def.Pool == pool.Id.Entry,
        _ => def.Pool == pool.Id.Entry || def.Pool == "" && ModelDb.AllCharacters.Any(c => c.CardPool == pool)
    };

    [HarmonyPriority(Priority.First)]
    static void Postfix(CardPoolModel __instance, UnlockState __0, CardMultiplayerConstraint __1, ref IEnumerable<CardModel> __result)
    {
        if (__1 == CardMultiplayerConstraint.None) return;
        IReadOnlyList<CardDef> cards;
        if (__1 == CardMultiplayerConstraint.SingleplayerOnly) cards = Store.Cards;
        // Jeder Spieler hat einen eigenen UnlockState, daran erkennen wir ihn
        else if (Session.Multi && RunManager.Instance.DebugOnlyGetState()?.Players.FirstOrDefault(p => ReferenceEquals(p.UnlockState, __0)) is { } player)
            cards = Session.Cards(player.NetId);
        else return;
        var own = cards.Where(d => d.Allowed && Belongs(d, __instance)).Select(d => (CardModel)CustomCard.Of(d)).ToList();
        if (own.Count > 0) __result = __result.Concat(own).ToList();
    }
}

// "Im Startdeck": nur bei einem neuen Run
[HarmonyPatch]
static class NewRunPatch
{
    static IEnumerable<System.Reflection.MethodBase> TargetMethods() => new System.Reflection.MethodBase[]
    {
        AccessTools.Method(typeof(NGame), nameof(NGame.StartNewSingleplayerRun)),
        AccessTools.Method(typeof(NGame), nameof(NGame.StartNewMultiplayerRun))
    };
    public static bool Active;
    static void Prefix() => Active = true;
    static void Postfix() => Active = false; // der Spieler entsteht noch vor der ersten Wartezeit
    static void Finalizer() => Active = false;
}

[HarmonyPatch(typeof(Player), "PopulateStartingDeck")]
static class DeckPatch
{
    static void Postfix(Player __instance)
    {
        if (!NewRunPatch.Active) return;
        foreach (var def in Session.Cards(__instance.NetId).Where(d => d.InStartingDeck && d.Allowed))
        {
            if (def.Pool != "" && def.Pool != "-" && def.Pool != __instance.Character.CardPool.Id.Entry
                && def.Pool != ModelDb.CardPool<ColorlessCardPool>().Id.Entry) continue;
            var card = CustomCard.Of(def).ToMutable();
            card.FloorAddedToDeck = 1;
            __instance.Deck.AddInternal(card, -1, false);
        }
    }
}

// ---------- Aussehen ----------

[HarmonyPatch(typeof(CardModel), nameof(CardModel.Portrait), MethodType.Getter)]
static class PortraitPatch
{
    static bool Prefix(CardModel __instance, ref Texture2D __result)
    {
        if (__instance is not CustomCard { Def: { } def } || Pictures.Portrait(def) is not { } texture) return true;
        __result = texture;
        return false;
    }
}

[HarmonyPatch(typeof(CardModel), nameof(CardModel.Frame), MethodType.Getter)]
static class FramePatch
{
    static void Postfix(CardModel __instance, ref Texture2D __result)
    {
        if (__instance is CustomCard) __result = Pictures.White(__result, frame: true);
    }
}

[HarmonyPatch(typeof(CardModel), nameof(CardModel.EnergyIcon), MethodType.Getter)]
static class EnergyPatch
{
    static void Postfix(CardModel __instance, ref Texture2D __result)
    {
        if (__instance is CustomCard) __result = Pictures.White(__result, frame: false);
    }
}

// Der weiße Rahmen soll vom Spiel nicht noch einmal eingefärbt werden
[HarmonyPatch(typeof(CardPoolModel), nameof(CardPoolModel.FrameMaterial), MethodType.Getter)]
static class MaterialPatch
{
    static ShaderMaterial? _plain;

    static bool Prefix(CardPoolModel __instance, ref Material __result)
    {
        if (__instance is not CustomCardPool) return true;
        if (_plain == null || !GodotObject.IsInstanceValid(_plain))
        {
            _plain = new ShaderMaterial { Shader = ResourceLoader.Load<Shader>("res://shaders/hsv.gdshader") };
            _plain.SetShaderParameter("h", 1f);
            _plain.SetShaderParameter("s", 1f);
            _plain.SetShaderParameter("v", 1f);
        }
        __result = _plain;
        return false;
    }
}

// Mächte eigener Karten zeigen einen Ausschnitt des Kartenbilds
[HarmonyPatch(typeof(PowerModel), nameof(PowerModel.PackedIconPath), MethodType.Getter)]
static class PowerPathPatch
{
    static void Postfix(PowerModel __instance, ref string __result)
    {
        if (__instance is CustomCardPower) __result = "res://images/atlases/power_atlas.sprites/mayhem_power.tres";
    }
}

[HarmonyPatch(typeof(PowerModel), nameof(PowerModel.ResolvedBigIconPath), MethodType.Getter)]
static class PowerBigPathPatch
{
    static bool Prefix(PowerModel __instance, ref string __result)
    {
        if (__instance is not CustomCardPower) return true;
        __result = ModelDb.GetById<PowerModel>(new ModelId("POWER", "MAYHEM_POWER")).ResolvedBigIconPath;
        return false;
    }
}

[HarmonyPatch(typeof(PowerModel), nameof(PowerModel.Icon), MethodType.Getter)]
static class PowerIconPatch
{
    static bool Prefix(PowerModel __instance, ref Texture2D __result)
    {
        if (__instance is not CustomCardPower { Source.Def: { } def } || Pictures.Icon(def, 64) is not { } icon) return true;
        __result = icon;
        return false;
    }
}

[HarmonyPatch(typeof(PowerModel), nameof(PowerModel.BigIcon), MethodType.Getter)]
static class PowerBigIconPatch
{
    static bool Prefix(PowerModel __instance, ref Texture2D __result)
    {
        if (__instance is not CustomCardPower { Source.Def: { } def } || Pictures.Icon(def, 256) is not { } icon) return true;
        __result = icon;
        return false;
    }
}
