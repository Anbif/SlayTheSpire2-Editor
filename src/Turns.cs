using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
using MegaCrit.Sts2.Core.Runs;

namespace CardCreator;

// Im Mehrspieler nummeriert das Spiel die Entscheidungen jedes Spielers durch. Damit die Nummern bei allen
// gleich sind, laufen wartende Reliktwirkungen eines Spielers nacheinander, und was er danach im Raum
// anklickt, wird auf jedem Rechner erst nach ihnen ausgeführt.
static class Turns
{
    class Line { public Task Last = Task.CompletedTask; }
    static readonly ConditionalWeakTable<Player, Line> Lines = new();
    static bool _free; // der gerade nachgeholte Klick darf durch

    static bool Busy(Player player) => Session.Multi && !_free && Lines.TryGetValue(player, out var line) && !line.Last.IsCompleted;

    public static Task Run(Player player, Func<Task> job)
    {
        var line = Lines.GetOrCreateValue(player);
        return line.Last = Chain(line.Last, job);
    }

    static async Task Chain(Task before, Func<Task> job)
    {
        if (!before.IsCompleted) await before;
        try { await job(); }
        catch (Exception e) { Mod.Error(e); }
    }

    // true: später nachholen. Der Klick selbst hält die Reihe nicht auf, nur sein Beginn zählt.
    static bool Later(Player player, Action action)
    {
        if (!Busy(player)) return false;
        _ = Run(player, () =>
        {
            _free = true;
            try { action(); } finally { _free = false; }
            return Task.CompletedTask;
        });
        return true;
    }

    static bool Later<T>(Player player, Func<Task<T>> action, ref Task<T> result)
    {
        var done = new TaskCompletionSource<T>();
        if (!Later(player, () => _ = Pass(action(), done))) return false;
        result = done.Task;
        return true;
    }

    static async Task Pass<T>(Task<T> task, TaskCompletionSource<T> done)
    {
        try { done.SetResult(await task); } catch (Exception e) { done.SetException(e); }
    }

    [HarmonyPatch(typeof(EventSynchronizer), "ChooseOptionForEvent")]
    static class EventPatch
    {
        static bool Prefix(EventSynchronizer __instance, Player __0, int __1) => !Later(__0, () =>
            AccessTools.Method(typeof(EventSynchronizer), "ChooseOptionForEvent").Invoke(__instance, new object[] { __0, __1 }));
    }

    [HarmonyPatch(typeof(RestSiteSynchronizer), "ChooseOption")]
    static class RestPatch
    {
        static bool Prefix(RestSiteSynchronizer __instance, Player __0, int __1, ref Task<bool> __result) => !Later(__0, () =>
            (Task<bool>)AccessTools.Method(typeof(RestSiteSynchronizer), "ChooseOption").Invoke(__instance, new object[] { __0, __1 })!, ref __result);
    }

    [HarmonyPatch(typeof(OneOffSynchronizer), "DoMerchantCardRemoval")]
    static class RemovalPatch
    {
        static bool Prefix(OneOffSynchronizer __instance, Player __0, int __1, bool __2, ref Task<bool> __result) => !Later(__0, () =>
            (Task<bool>)AccessTools.Method(typeof(OneOffSynchronizer), "DoMerchantCardRemoval").Invoke(__instance, new object[] { __0, __1, __2 })!, ref __result);
    }

    // Gekauftes: beim Käufer wartet der ganze Kauf, bei den anderen die Nachricht darüber
    [HarmonyPatch(typeof(MerchantEntry), nameof(MerchantEntry.OnTryPurchaseWrapper))]
    static class BuyPatch
    {
        static bool Prefix(MerchantEntry __instance, MerchantInventory? __0, bool __1, Player ____player, ref Task<bool> __result) =>
            !Later(____player, () => __instance.OnTryPurchaseWrapper(__0, __1), ref __result);
    }

    [HarmonyPatch(typeof(RewardSynchronizer), "HandleRewardObtainedMessage")]
    static class BoughtPatch
    {
        static bool Prefix(RewardSynchronizer __instance, RewardObtainedMessage __0, ulong __1, IPlayerCollection ____playerCollection) =>
            ____playerCollection.GetPlayer(__1) is not { } player || !Later(player, () =>
                AccessTools.Method(typeof(RewardSynchronizer), "HandleRewardObtainedMessage").Invoke(__instance, new object[] { __0, __1 }));
    }
}
