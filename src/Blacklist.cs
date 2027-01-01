using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;

namespace CardCreator;

// Verbindung zur Card Blacklist, falls sie installiert ist
static class Blacklist
{
    static readonly Lazy<Type?> Main = new(() => AccessTools.TypeByName("CardBlacklist2.Mod"));
    static readonly Lazy<Func<Player, HashSet<string>?>?> Blocked = new(() =>
        Main.Value is { } type && AccessTools.Method(type, "BlockedFor") is { } method
            ? method.CreateDelegate<Func<Player, HashSet<string>?>>() : null);

    static HashSet<string>? For(Player player)
    {
        try { return Blocked.Value?.Invoke(player); }
        catch (Exception e) { Mod.Error(e); return null; }
    }

    public static bool Blocks(Player player, RelicModel relic) => For(player)?.Contains("RELIC." + relic.Id.Entry) ?? false;

    // Mod vorhanden, aber für diesen Run ist noch nichts gewählt
    public static bool Undecided => Blocked.Value != null
        && RunManager.Instance.DebugOnlyGetState()?.Players is { Count: > 0 } players && players.Any(p => For(p) == null);

    // Wartet, bis der Run sichtbar und die Blacklist gewählt ist. false, wenn der Run vorher endet.
    public static async Task<bool> RunReady(IRunState run)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        for (var calm = 0; calm < 10;)
        {
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            if (!ReferenceEquals(RunManager.Instance.DebugOnlyGetState(), run)) return false;
            calm = run.CurrentRoom == null || NGame.Instance?.Transition.InTransition == true || Undecided ? 0 : calm + 1;
        }
        return true;
    }
}
