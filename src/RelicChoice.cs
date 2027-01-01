using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using static CardCreator.Lang;

namespace CardCreator;

// Die Reliktauswahl des Spiels, mit passender Überschrift und ohne "Überspringen", solange noch etwas gewählt werden muss
[HarmonyPatch(typeof(NChooseARelicSelection), nameof(NChooseARelicSelection._Ready))]
static class RelicChoice
{
    static string? _title;
    static bool _must;

    // leer: fertig gewählt. Die Entscheidung geht über das Spiel auch an die Mitspieler.
    public static Task<RelicModel?> Ask(Player player, IReadOnlyList<RelicModel> relics, int chosen, int min, int max)
    {
        _must = chosen < min;
        _title = max == 1 ? T("Wähle ein Relikt", "Choose a Relic")
            : min == max ? T($"Wähle {max} Relikte ({chosen + 1}/{max})", $"Choose {max} Relics ({chosen + 1}/{max})")
            : min == 0 ? T($"Wähle bis zu {max} Relikte ({chosen + 1}/{max})", $"Choose up to {max} Relics ({chosen + 1}/{max})")
            : T($"Wähle {min} bis {max} Relikte ({chosen + 1}/{max})", $"Choose {min} to {max} Relics ({chosen + 1}/{max})");
        // Der Bildschirm entsteht noch in diesem Aufruf, danach gilt wieder das Übliche
        try { return RelicSelectCmd.FromChooseARelicScreen(player, relics); }
        finally { _title = null; }
    }

    static void Postfix(NChooseARelicSelection __instance, NCommonBanner ____banner, Control ____relicRow, NChoiceSelectionSkipButton ____skipButton)
    {
        if (_title == null) return;
        try
        {
            ____banner.label.SetTextAutoSize(_title);
            if (_must) { ____skipButton.Visible = false; ____skipButton.Disable(); }
            // Im Spiel sind es nie mehr als eine Handvoll, darüber hinaus die Reihe verkleinern
            var count = ____relicRow.GetChildCount();
            if (count > 8)
            {
                ____relicRow.PivotOffset = Vector2.Zero;
                ____relicRow.Scale = Vector2.One * 8 / count;
            }
        }
        catch (Exception e) { Mod.Error(e); }
    }
}
