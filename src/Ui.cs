using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.UI;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.Fonts;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using static CardCreator.Lang;

namespace CardCreator;

static class Ui
{
    static Control? _root;
    static Action? _onClose;
    static bool _relics; // zuletzt offene Seite

    public static Button Btn(Node parent, string text, Action action)
    {
        var button = new Button { Text = text };
        button.Pressed += action;
        parent.AddChild(button);
        return button;
    }

    public static void Close()
    {
        _onClose?.Invoke();
        _onClose = null;
        if (_root != null && GodotObject.IsInstanceValid(_root)) _root.QueueFree();
        _root = null;
    }

    static LocString Loc(string key) => new("main_menu_ui", key);

    // Dasselbe Popup wie beim Aufgeben eines Runs
    public static async void Confirm(string title, string text, Action confirmed)
    {
        try
        {
            var modals = NModalContainer.Instance;
            if (modals == null || modals.OpenModal != null || NGenericPopup.Create() is not { } popup) return;
            modals.Add(popup);
            var answer = popup.WaitForConfirmation(Loc("ABANDON_RUN_CONFIRMATION.body"),
                Loc("ABANDON_RUN_CONFIRMATION.header"), Loc("GENERIC_POPUP.cancel"), Loc("GENERIC_POPUP.confirm"));
            popup.GetNode<NVerticalPopup>("VerticalPopup").SetText(title, text);
            if (await answer) confirmed();
        }
        catch (Exception e) { Mod.Error(e); }
    }

    // Vom Hauptmenü aus beginnt die Übersicht ohne Filter
    public static void Editor()
    {
        Library<CardDef>.Reset();
        Library<RelicDef>.Reset();
        Open(_relics);
    }

    // Die Übersicht
    public static void Open(bool relics)
    {
        Close();
        if (NGame.Instance == null) return;
        _relics = relics;
        if (relics) Show(new RelicLibrary()); else Show(new CardLibrary());
    }

    static void Show<T>(Library<T> library) where T : Def, new()
    {
        _root = library.Root;
        _onClose = library.Closed;
        library.Build();
    }

    // Der Editor für eine Karte oder ein Relikt, zurück geht es zur Übersicht
    public static void Edit(Def def, bool title = false)
    {
        Close();
        if (NGame.Instance == null) return;
        _relics = def is RelicDef;
        if (def is RelicDef relic) Show(new RelicEditor(), relic, title); else Show(new CardEditor(), (CardDef)def, title);
    }

    static void Show<T>(Workbench<T> editor, T def, bool title) where T : Def, new()
    {
        Library<T>.Focus = def.Slot;
        _root = editor.Root;
        _onClose = editor.Closed;
        editor.Build(def, title);
    }

    // Hängt ein Fenster ins Spiel, Hinweise und Popups bleiben darüber
    public static void Attach(Control root, Action ready)
    {
        var game = NGame.Instance!;
        var tips = game.HoverTipsContainer;
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(root) || root.IsQueuedForDeletion()) return;
            game.AddChild(root);
            if (tips != null) game.MoveChild(root, tips.GetIndex());
            ready();
        }).CallDeferred();
    }

    // Der originale Zurück-Pfeil des Spiels (reagiert auch auf Esc und Controller)
    public static void AddBack(Control root, Action action)
    {
        try
        {
            var back = ResourceLoader.Load<PackedScene>("res://scenes/ui/back_button.tscn").Instantiate<NBackButton>();
            // Erst nach dem Klick wechseln, denn dabei verschwindet der Pfeil selbst
            back.Connect(NClickableControl.SignalName.Released, Callable.From<NClickableControl>(_ =>
                Callable.From(() => { if (IsOpen(root)) action(); }).CallDeferred()));
            back.Ready += () => Callable.From(() =>
            {
                if (GodotObject.IsInstanceValid(back) && back.IsInsideTree()) back.Enable();
            }).CallDeferred();
            root.AddChild(back);
        }
        catch (Exception e)
        {
            Mod.Error(e);
            Btn(root, T("Zurück", "Back"), action).Position = new Vector2(16, 760);
        }
    }

    public static bool IsOpen(Control root) => _root == root;

    // Eigener Menüeintrag vor "Quit". Muss vor _Ready laufen, damit das Spiel
    // ihn wie seine eigenen Einträge behandelt (Markierung beim Darüberfahren).
    [HarmonyPatch(typeof(NMainMenu), nameof(NMainMenu._Ready))]
    static class MenuPatch
    {
        const string Text = "Card Creator";

        static void Prefix(NMainMenu __instance)
        {
            try
            {
                var quit = __instance.GetNode<NMainMenuTextButton>("MainMenuTextButtons/QuitButton");
                var menu = quit.GetParent();
                var entry = (NMainMenuTextButton)quit.Duplicate(
                    (int)(Node.DuplicateFlags.Groups | Node.DuplicateFlags.Scripts | Node.DuplicateFlags.UseInstantiation));
                entry.Name = "CardCreatorButton";
                menu.AddChild(entry);
                menu.MoveChild(entry, quit.GetIndex());

                var label = entry.label!;
                label.Resized += () => label.PivotOffset = label.Size * 0.5f;
                label.Text = Text;
                label.ApplyLocaleFontSubstitution(FontType.Regular, ThemeConstants.Label.Font);
                entry.Connect(NClickableControl.SignalName.Released, Callable.From<NButton>(_ => Editor()));
            }
            catch (Exception e)
            {
                Mod.Error(e);
                Btn(__instance, Text, Editor).Position = new Vector2(40, 90);
            }
        }
    }
}
