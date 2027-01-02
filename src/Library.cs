using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
using static CardCreator.Lang;
using static CardCreator.Ui;

namespace CardCreator;

enum Sort { Rarity, Type, Cost, Name }

// Die Übersicht: links die Filterleiste aus dem Kompendium des Spiels, rechts alle passenden Karten oder Relikte
abstract class Library<T> where T : Def, new()
{
    public readonly ColorRect Root = new() { Color = new Color(0, 0, 0, 0.9f) };

    protected class Tile
    {
        public T Def = null!;
        public string? Text; // wird erst bei der ersten Suche gebildet
        public Control Root = null!, Art = null!;
        public Button Button = null!;
        public NCard? Card;
        public bool Drawn;
        public Tween? Tween;
    }

    // ---------- Filter, bleiben erhalten, solange man zwischen Übersicht und Editor wechselt ----------

    const int Other = -1; // "Andere" bei Typ und Seltenheit
    const string Misc = "?";
    static string _search = "", _pool = "";  // leer = alle
    static readonly HashSet<int> Types = new(), Rarities = new(), Costs = new();
    static readonly List<Sort> Order = new();
    static readonly HashSet<Sort> Reversed = new();
    protected static bool Upgraded;
    static bool _basic = true, _multi = true;
    static int _scrolled;
    public static int Focus; // dieser Platz soll beim Öffnen zu sehen sein

    public static void Reset()
    {
        (_search, _pool, _basic, _multi, Upgraded, _scrolled, Focus) = ("", "", true, true, false, 0, 0);
        foreach (var set in new[] { Types, Rarities, Costs }) set.Clear();
        Reversed.Clear();
        Order.Clear();
        Order.AddRange(Enum.GetValues<Sort>());
    }

    static Library() => Reset();

    // ---------- Was Karten und Relikte unterscheidet ----------

    protected abstract Shelf<T> Shelf { get; }
    protected abstract bool Relics { get; }
    protected abstract Vector2 Cell { get; }
    protected abstract (string New, string First, string Delete, string DeleteTitle, string Full, string Basic, string BasicTip, string Multi, string MultiTip) Words { get; }
    protected abstract void Draw(Tile tile);
    protected abstract void Clear(Tile tile);
    protected abstract string Describe(T def);
    protected abstract bool IsBasic(T def);
    protected abstract (int Rarity, int Type, int Cost) Keys(T def);   // zum Ordnen
    protected abstract (int Rarity, int Type, int Cost) Groups(T def); // zum Filtern
    protected virtual bool IsMisc(T def) => false;
    protected virtual void Hover(Tile tile, bool on) { }

    readonly List<Tile> _tiles = new();
    List<Tile> _shown = new();
    ScrollContainer _scroll = null!;
    MarginContainer _margin = null!;
    GridContainer _grid = null!;
    Control _first = null!;
    Label _count = null!, _nothing = null!;
    bool _ready, _closed;

    // ---------- Aufbau ----------

    public void Build()
    {
        Root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        var theme = Style.Theme();

        // Rechts: oben die beiden Seiten, darunter das Raster
        var right = new VBoxContainer { Theme = theme };
        right.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        (right.OffsetLeft, right.OffsetTop) = (300, 18);
        right.AddThemeConstantOverride("separation", 12);
        Root.AddChild(right);
        var bar = new Control { CustomMinimumSize = new Vector2(0, 54) };
        right.AddChild(bar);
        var pages = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        pages.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        pages.AddThemeConstantOverride("separation", 14);
        bar.AddChild(pages);
        foreach (var relics in new[] { false, true })
        {
            // Erst nach dem Klick wechseln, denn dabei verschwindet der Knopf selbst
            var page = Btn(pages, relics ? T("Relikte", "Relics") : T("Karten", "Cards"),
                () => { if (relics != Relics) Callable.From(() => Open(relics)).CallDeferred(); });
            page.CustomMinimumSize = new Vector2(250, 54);
            page.FocusMode = Control.FocusModeEnum.None;
            page.AddThemeFontSizeOverride("font_size", 28);
            if (relics == Relics) foreach (var c in new[] { "font_color", "font_hover_color" }) page.AddThemeColorOverride(c, StsColors.gold);
            else page.Modulate = new Color(1, 1, 1, 0.55f);
        }
        _count = new Label { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore };
        _count.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _count.OffsetRight = -40;
        bar.AddChild(_count);

        var area = new Control { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        right.AddChild(area);
        _scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _scroll.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _scroll.OffsetRight = -16;
        area.AddChild(_scroll);
        _margin = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        _margin.AddThemeConstantOverride("margin_top", TopMargin);
        _margin.AddThemeConstantOverride("margin_bottom", 40);
        _scroll.AddChild(_margin);
        _grid = new GridContainer { Columns = 5, MouseFilter = Control.MouseFilterEnum.Pass };
        foreach (var gap in new[] { "h_separation", "v_separation" }) _grid.AddThemeConstantOverride(gap, 0);
        _margin.AddChild(_grid);
        _nothing = new Label { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore };
        _nothing.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _nothing.AddThemeFontSizeOverride("font_size", 32);
        area.AddChild(_nothing);
        _first = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _first.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        area.AddChild(_first);
        Btn(_first, Words.First, () => Create(_first)).AddThemeFontSizeOverride("font_size", 34);

        foreach (var def in Shelf.Items) AddTile(def);

        try { BuildSidebar(theme); }
        catch (Exception e)
        {
            // Falls ein Spielupdate die Kartenbibliothek ändert: wenigstens die Knöpfe
            Mod.Error(e);
            var plain = new VBoxContainer { Position = new Vector2(16, 16), CustomMinimumSize = new Vector2(256, 0), Theme = theme };
            Root.AddChild(plain);
            Actions(plain);
        }

        _scroll.Resized += Arrange;
        _scroll.GetVScrollBar().ValueChanged += _ => UpdateTiles();
        Refresh();
        AddBack(Root, Ui.Close);
        Attach(Root, () =>
        {
            _ready = true; // vorher gezeichnete Karten blieben leer
            Arrange();
            ScrollToLast();
        });
    }

    const int TopMargin = 24;

    // Die echte Seitenleiste der Kartenbibliothek
    void BuildSidebar(Theme theme)
    {
        var screen = ResourceLoader.Load<PackedScene>("res://scenes/screens/card_library/card_library.tscn").Instantiate<Control>();
        var bar = screen.GetNode<Control>("Sidebar");
        screen.RemoveChild(bar);
        screen.Free();
        try
        {
            var top = bar.GetNode<Control>("MarginContainer/TopVBox");
            var bottom = bar.GetNode<Control>("MarginContainer/BottomVBox");
            var basic = bottom.GetNode<NLibraryStatTickbox>("Stats");
            var upgrades = bottom.GetNode<NLibraryStatTickbox>("Upgrades");
            bottom.MoveChild(basic, 0);
            upgrades.Visible = top.GetNode<Control>("CardTypeModule").Visible = top.GetNode<Control>("CostModule").Visible = !Relics;
            var actions = new VBoxContainer { Theme = theme };
            bottom.AddChild(actions);
            bottom.MoveChild(actions, 0);
            Actions(actions);

            // Hinweise müssen da sein, bevor die Maus darüber fährt
            LocString Loc(string key) => new("card_library", key);
            var types = new List<(NCardTypeTickbox Box, int Type)>();
            foreach (var (name, type, key) in new[] { ("AttackType", (int)CardType.Attack, "ATTACK"), ("SkillType", (int)CardType.Skill, "SKILL"), ("PowerType", (int)CardType.Power, "POWER"), ("OtherType", Other, "OTHER") })
            {
                var box = top.GetNode<NCardTypeTickbox>("CardTypeModule/CardTypeToggler/" + name);
                box.Loc = Loc($"TYPE_{key}_TIP");
                types.Add((box, type));
            }
            var costs = new List<(NCardCostTickbox Box, int Cost)>();
            foreach (var (name, cost, key) in new[] { ("Cost0", 0, "ZERO"), ("Cost1", 1, "ONE"), ("Cost2", 2, "TWO"), ("Cost3+", 3, "THREE"), ("CostX", CardLibrary.X, "X") })
            {
                var box = top.GetNode<NCardCostTickbox>("CostModule/CostToggler/" + name);
                box.Loc = Loc($"COST_{key}_TIP");
                costs.Add((box, cost));
            }
            var rarities = RarityBoxes(top.GetNode<Control>("RarityModule/RarityToggler"));
            var pools = PoolButtons(top.GetNode<Control>("PoolFilters"));
            var search = top.GetNode<NSearchBar>("SearchBar");
            var sorters = new List<(NCardViewSortButton Button, Sort Sort, string Text)>
            {
                (top.GetNode<NCardViewSortButton>("CardTypeModule/CardTypeSorter"), Sort.Type, "SORT_TYPE"),
                (top.GetNode<NCardViewSortButton>("RarityModule/RaritySorter"), Sort.Rarity, "SORT_RARITY"),
                (top.GetNode<NCardViewSortButton>("CostModule/CostSorter"), Sort.Cost, "SORT_COST"),
                (top.GetNode<NCardViewSortButton>("AlphabetSorter"), Sort.Name, "SORT_ALPHABET")
            };

            // Zustände lassen sich erst setzen, wenn alles im Spiel hängt
            bar.Ready += () =>
            {
                try
                {
                    var field = search.GetNode<LineEdit>("TextArea");
                    field.Text = _search;
                    search.Connect(NSearchBar.SignalName.QueryChanged, Callable.From<string>(text => { _search = text; Changed(); }));
                    foreach (var (button, id) in pools)
                    {
                        button.IsSelected = _pool == id;
                        // Noch ein Klick auf den gewählten zeigt wieder alle
                        button.Connect(NCardPoolFilter.SignalName.Toggled, Callable.From<NCardPoolFilter>(_ =>
                        {
                            _pool = button.IsSelected ? id : "";
                            foreach (var (other, _) in pools) if (other != button && other.IsSelected) other.IsSelected = false;
                            Changed();
                        }));
                    }
                    void Mark(HashSet<int> set, int value, bool on) { if (on) set.Add(value); else set.Remove(value); Changed(); }
                    foreach (var (box, type) in types)
                    {
                        box.IsTicked = Types.Contains(type);
                        box.Connect(NCardTypeTickbox.SignalName.Toggled, Callable.From<NCardTypeTickbox>(_ => Mark(Types, type, box.IsTicked)));
                    }
                    foreach (var (box, cost) in costs)
                    {
                        box.IsTicked = Costs.Contains(cost);
                        box.Connect(NClickableControl.SignalName.Released, Callable.From<NCardCostTickbox>(_ => Mark(Costs, cost, box.IsTicked)));
                    }
                    foreach (var (box, rarity, text) in rarities)
                    {
                        box.SetLabel(text);
                        box.IsTicked = Rarities.Contains(rarity);
                        box.Connect(NTickbox.SignalName.Toggled, Callable.From<NTickbox>(_ => Mark(Rarities, rarity, box.IsTicked)));
                    }
                    foreach (var (button, sort, text) in sorters)
                    {
                        button.SetLabel(new LocString("gameplay_ui", text).GetRawText());
                        button.IsDescending = !Reversed.Contains(sort); // Pfeil nach unten = übliche Reihenfolge
                        button.Connect(NClickableControl.SignalName.Released, Callable.From<NButton>(_ =>
                        {
                            // Der erste Klick ordnet danach, der nächste dreht um
                            if (Order[0] == sort) { if (!Reversed.Remove(sort)) Reversed.Add(sort); }
                            else { Order.Remove(sort); Order.Insert(0, sort); }
                            button.IsDescending = !Reversed.Contains(sort);
                            Changed();
                        }));
                    }
                    void Check(NLibraryStatTickbox box, string text, string tip, bool on, Action<bool> set)
                    {
                        box.SetLabel(text);
                        box.TooltipText = tip;
                        box.IsTicked = on;
                        box.Connect(NTickbox.SignalName.Toggled, Callable.From<NTickbox>(_ => { set(box.IsTicked); Changed(); }));
                    }
                    Check(basic, Words.Basic, Words.BasicTip, _basic, on => _basic = on);
                    Check(bottom.GetNode<NLibraryStatTickbox>("MultiplayerCards"), Words.Multi, Words.MultiTip, _multi, on => _multi = on);
                    Check(upgrades, Loc("VIEW_UPGRADES").GetRawText(), "", Upgraded, on =>
                    {
                        Upgraded = on;
                        foreach (var tile in _tiles) Hide(tile);
                    });
                }
                catch (Exception e) { Mod.Error(e); }
            };
            // Die Leiste selbst ist durchscheinend, das Hauptmenü soll aber nicht hindurchschimmern
            bar.AddChild(new ColorRect { Color = new Color(0.04f, 0.06f, 0.07f), AnchorRight = 1, AnchorBottom = 1, MouseFilter = Control.MouseFilterEnum.Ignore });
            bar.MoveChild(bar.GetChild(-1), 0);
            Root.AddChild(bar);
        }
        catch { bar.QueueFree(); throw; }
    }

    // Neu, Importieren, Exportieren
    void Actions(VBoxContainer box)
    {
        box.AddThemeConstantOverride("separation", 5);
        Button Small(Node parent, string name, Action<Button> click)
        {
            Button button = null!;
            button = Btn(parent, name, () => click(button));
            button.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            button.FocusMode = Control.FocusModeEnum.None;
            button.AddThemeFontSizeOverride("font_size", 18);
            return button;
        }
        Small(box, Words.New, Create).AddThemeFontSizeOverride("font_size", 21);
        var share = new HBoxContainer();
        box.AddChild(share);
        Style.Narrow(Small(share, T("Importieren", "Import"), at => Menus.Import(Root, at, Words.Full)));
        Style.Narrow(Small(share, T("Exportieren", "Export"), at =>
        {
            var all = Store.Cards.Cast<Def>().Concat(Store.Relics).ToList();
            var entries = new List<(string, string, IReadOnlyList<Def>)>();
            if (_shown.Count > 0 && _shown.Count < all.Count)
                entries.Add((T($"Angezeigte kopieren ({_shown.Count})", $"Copy the ones shown ({_shown.Count})"),
                    T("Angezeigte mit Bildern kopieren", "Copy the ones shown with pictures"), _shown.Select(t => (Def)t.Def).ToList()));
            if (all.Count > 0) entries.Add((T($"Alles kopieren ({all.Count})", $"Copy everything ({all.Count})"), T("Alles mit Bildern kopieren", "Copy everything with pictures"), all));
            Menus.Export(Root, at, entries);
        }));
    }

    List<(NCardPoolFilter Button, string Id)> PoolButtons(Control grid)
    {
        var (colorless, misc) = (grid.GetNode<NCardPoolFilter>("ColorlessPool"), grid.GetNode<NCardPoolFilter>("MiscPool"));
        foreach (var child in grid.GetChildren())
            if (Relics || child != colorless && child != misc) { grid.RemoveChild(child); child.QueueFree(); }
        var list = new List<(NCardPoolFilter, string)>();
        var scene = ResourceLoader.Load<PackedScene>("res://scenes/screens/card_library/library_pool_toggle.tscn");
        foreach (var character in ModelDb.AllCharacters)
        {
            var button = scene.Instantiate<NCardPoolFilter>();
            button.GetNode<TextureRect>("Image").Texture = button.GetNode<TextureRect>("Image/Shadow").Texture = character.IconTexture;
            button.TooltipText = character.Title.GetFormattedText();
            grid.AddChild(button);
            grid.MoveChild(button, list.Count);
            list.Add((button, character.CardPool.Id.Entry));
        }
        if (Relics) return list;
        colorless.Loc = new LocString("card_library", "POOL_COLORLESS_TIP");
        misc.TooltipText = T("Flüche, Statuskarten, Ereigniskarten und Karten ohne Fundort", "Curses, Status and Event cards, and cards found nowhere");
        list.Add((colorless, ModelDb.CardPool<ColorlessCardPool>().Id.Entry));
        list.Add((misc, Misc));
        return list;
    }

    protected abstract List<(NCardRarityTickbox Box, int Rarity, string Text)> RarityBoxes(Control parent);

    // ---------- Kacheln ----------

    void AddTile(T def)
    {
        // Pass, damit die Kachel auch über ihren Knöpfen als "Maus darüber" gilt und das Mausrad weiter scrollt
        var root = new Control { CustomMinimumSize = Cell, MouseFilter = Control.MouseFilterEnum.Pass };
        var tile = new Tile { Def = def, Root = root, Art = new Control { Position = Cell / 2, MouseFilter = Control.MouseFilterEnum.Ignore } };
        root.AddChild(tile.Art);
        var button = tile.Button = new Button { MouseFilter = Control.MouseFilterEnum.Pass, FocusMode = Control.FocusModeEnum.None, MouseDefaultCursorShape = Control.CursorShape.PointingHand };
        button.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        foreach (var state in new[] { "normal", "hover", "pressed", "disabled" }) button.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
        button.Pressed += () => Callable.From(() => { if (IsOpen(Root)) Ui.Edit(def); }).CallDeferred();
        root.AddChild(button);

        var remove = Style.Trash();
        root.AddChild(remove);
        remove.AnchorLeft = remove.AnchorRight = 1;
        (remove.OffsetLeft, remove.OffsetRight, remove.OffsetTop, remove.OffsetBottom) = (-62, -4, 2, 60);
        remove.MouseFilter = Control.MouseFilterEnum.Pass;
        remove.MouseDefaultCursorShape = Control.CursorShape.PointingHand;
        remove.TooltipText = Words.Delete;
        remove.Hide();
        remove.Pressed += () => Confirm(Words.DeleteTitle,
            $"[gold]{def.Title.Replace("[", "[lb]")}[/gold] " + T("wird gelöscht.\n\nDas kann nicht rückgängig gemacht werden.",
                "will be deleted.\n\nThis cannot be undone."),
            () =>
            {
                if (!Shelf.Items.Contains(def)) return;
                Shelf.Delete(def);
                if (!IsOpen(Root)) return;
                Hover(tile, false);
                Hide(tile);
                _tiles.Remove(tile);
                root.QueueFree();
                // Andere können das Gelöschte beim Namen nennen
                foreach (var other in _tiles) { other.Text = null; Hide(other); }
                Refresh();
            });

        void Over(bool on)
        {
            if (_closed) return;
            remove.Visible = on;
            root.ZIndex = on ? 1 : 0;
            tile.Tween?.Kill();
            tile.Tween = root.CreateTween();
            tile.Tween.TweenProperty(tile.Art, "scale", Vector2.One * (on ? 1.07f : 1f), on ? 0.06 : 0.2);
            Hover(tile, on);
        }
        root.MouseEntered += () => Over(true);
        root.MouseExited += () => Over(false);
        _tiles.Add(tile);
        _grid.AddChild(root);
    }

    void Show(Tile tile)
    {
        if (tile.Drawn) return;
        tile.Drawn = true;
        try { Draw(tile); }
        catch (Exception e)
        {
            Mod.Error(e);
            Clear(tile);
            tile.Button.Text = tile.Def.Title; // dann wenigstens der Name
        }
    }

    void Hide(Tile tile)
    {
        if (!tile.Drawn) return;
        tile.Drawn = false;
        Clear(tile);
    }

    public void Closed()
    {
        _closed = true;
        _scrolled = _scroll.ScrollVertical;
        foreach (var tile in _tiles) { Hover(tile, false); Hide(tile); }
    }

    // ---------- Filtern und ordnen ----------

    bool Matches(Tile tile)
    {
        var def = tile.Def;
        var groups = Groups(def);
        if (Types.Count > 0 && !Types.Contains(groups.Type) || Rarities.Count > 0 && !Rarities.Contains(groups.Rarity)
            || Costs.Count > 0 && !Costs.Contains(groups.Cost)) return false;
        if (!_basic && IsBasic(def) || !_multi && def.MultiplayerOnly) return false;
        if (_pool == Misc && !IsMisc(def)) return false;
        // Was alle Charaktere finden, gehört zu jedem von ihnen, aber nicht zu den farblosen Karten
        if (_pool is not ("" or Misc) && (IsMisc(def) || def.Pool != _pool
            && (def.Pool != "" || _pool == ModelDb.CardPool<ColorlessCardPool>().Id.Entry))) return false;
        var words = _search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(w => w.TrimStart('#')).Where(w => w != "").ToList();
        if (words.Count == 0) return true;
        tile.Text ??= def.Title + "\n" + Describe(def) + "\n" + def.Script;
        return words.All(w => tile.Text.Contains(w, StringComparison.CurrentCultureIgnoreCase));
    }

    int Compare(Tile a, Tile b)
    {
        var (x, y) = (Keys(a.Def), Keys(b.Def));
        foreach (var sort in Order)
        {
            var result = sort switch
            {
                Sort.Rarity => x.Rarity.CompareTo(y.Rarity), Sort.Type => x.Type.CompareTo(y.Type), Sort.Cost => x.Cost.CompareTo(y.Cost),
                _ => string.Compare(a.Def.Title, b.Def.Title, StringComparison.CurrentCultureIgnoreCase)
            };
            if (result != 0) return Reversed.Contains(sort) ? -result : result;
        }
        return a.Def.Slot.CompareTo(b.Def.Slot);
    }

    void Changed()
    {
        if (_closed) return;
        _scroll.ScrollVertical = 0;
        Refresh();
    }

    void Refresh()
    {
        _tiles.Sort(Compare);
        _shown = _tiles.Where(Matches).ToList();
        for (var i = 0; i < _tiles.Count; i++) _grid.MoveChild(_tiles[i].Root, i);
        foreach (var tile in _tiles) tile.Root.Hide();
        foreach (var tile in _shown) tile.Root.Show();
        _first.Visible = _tiles.Count == 0;
        _nothing.Visible = _tiles.Count > 0 && _shown.Count == 0;
        _nothing.Text = Relics ? T("Keine Relikte gefunden", "No relics found") : new LocString("card_library", "NO_RESULTS").GetFormattedText();
        var number = _shown.Count < _tiles.Count ? $"{_shown.Count} / {_tiles.Count}" : $"{_tiles.Count}";
        _count.Text = _tiles.Count == 0 ? "" : number + " " + (_tiles.Count == 1 ? Relics ? T("Relikt", "relic") : T("Karte", "card")
            : Relics ? T("Relikte", "relics") : T("Karten", "cards"));
        UpdateTiles();
    }

    void Arrange()
    {
        if (_closed) return;
        var width = _scroll.Size.X - 24; // Platz für den Rollbalken
        _grid.Columns = Math.Max(1, (int)(width / Cell.X));
        _margin.AddThemeConstantOverride("margin_left", Math.Max(0, (int)((width - _grid.Columns * Cell.X) / 2)));
        UpdateTiles();
    }

    // Nur was zu sehen ist (plus eine Reihe Rand) wird gezeichnet, denn Karten sind aufwendig
    void UpdateTiles()
    {
        if (_closed || !_ready) return;
        var (from, to) = (_scroll.ScrollVertical - Cell.Y, _scroll.ScrollVertical + _scroll.Size.Y + Cell.Y);
        var show = new HashSet<Tile>();
        for (var i = 0; i < _shown.Count; i++)
        {
            var y = TopMargin + i / _grid.Columns * Cell.Y;
            if (y + Cell.Y > from && y < to) show.Add(_shown[i]);
        }
        foreach (var tile in _tiles) if (!show.Contains(tile)) Hide(tile);
        foreach (var tile in show) Show(tile);
    }

    // Zurück aus dem Editor: dieselbe Stelle, die bearbeitete Karte bleibt im Bild
    async void ScrollToLast()
    {
        try
        {
            // Erst nach dem Anordnen weiß der Rollbereich, wie lang er ist
            for (var i = 0; i < 2; i++) await Root.ToSignal(Root.GetTree(), SceneTree.SignalName.ProcessFrame);
            if (_closed || !GodotObject.IsInstanceValid(_scroll)) return;
            var (target, index) = (_scrolled, _shown.FindIndex(t => t.Def.Slot == Focus));
            if (index >= 0)
            {
                var y = TopMargin + index / _grid.Columns * Cell.Y;
                target = (int)Math.Clamp(target, Math.Max(0, y + Cell.Y + 20 - _scroll.Size.Y), y - TopMargin);
            }
            _scroll.ScrollVertical = target;
            UpdateTiles();
        }
        catch (Exception e) { Mod.Error(e); }
    }

    void Create(Control at)
    {
        var def = Shelf.Create(Words.New);
        if (def == null)
        {
            Menus.Note(Menus.Flyout(Root, at, out _), Words.Full);
            return;
        }
        Reset(); // sonst fehlt die neue Karte nachher in der gefilterten Ansicht
        Callable.From(() => Ui.Edit(def, title: true)).CallDeferred();
    }
}

class CardLibrary : Library<CardDef>
{
    public const int X = 99; // Kosten X
    const float Scale = 0.8f;

    protected override Shelf<CardDef> Shelf => Store.CardShelf;
    protected override bool Relics => false;
    protected override Vector2 Cell => new(284, 378);
    protected override (string, string, string, string, string, string, string, string, string) Words => (
        T("Neue Karte", "New card"), T("Erste Karte bauen", "Build your first card"),
        T("Karte löschen", "Delete card"), T("Karte löschen?", "Delete card?"),
        T($"Mehr als {Slots.Max} Karten sind nicht möglich", $"You can't have more than {Slots.Max} cards"),
        T("Basiskarten", "Basic Cards"), T("Karten der Seltenheit Basis und Karten im Startdeck zeigen", "Show Basic cards and cards in the starting deck"),
        new LocString("card_library", "VIEW_MULTIPLAYER_CARDS").GetRawText(), T("Karten zeigen, die es nur im Mehrspieler gibt", "Show cards that only appear in multiplayer"));

    static readonly CardRarity[] Ranks = { CardRarity.Basic, CardRarity.Common, CardRarity.Uncommon, CardRarity.Rare };

    protected override (int, int, int) Keys(CardDef d) =>
        (Array.IndexOf(Ranks, d.Rarity) is >= 0 and var rank ? rank : 10 + (int)d.Rarity, (int)d.Type, d.CostX ? X : d.Cost);

    protected override (int, int, int) Groups(CardDef d) => (
        d.Rarity is CardRarity.Common or CardRarity.Uncommon or CardRarity.Rare ? (int)d.Rarity : -1,
        d.Type is CardType.Attack or CardType.Skill or CardType.Power ? (int)d.Type : -1,
        d.CostX ? X : Math.Clamp(d.Cost, 0, 3));

    protected override bool IsBasic(CardDef d) => d.Rarity == CardRarity.Basic || d.InStartingDeck;
    protected override bool IsMisc(CardDef d) => d.Pool == "-" || d.Rarity == CardRarity.Event || d.Type is CardType.Curse or CardType.Status;
    protected override string Describe(CardDef d) => CardCreator.Describe.Plain(CustomCard.Of(d).GetDescriptionForPile(PileType.None));

    protected override List<(NCardRarityTickbox, int, string)> RarityBoxes(Control parent)
    {
        var list = new List<(NCardRarityTickbox, int, string)>();
        foreach (var (name, rarity) in new[] { ("Common", (int)CardRarity.Common), ("Uncommon", (int)CardRarity.Uncommon), ("Rare", (int)CardRarity.Rare), ("Other", -1) })
        {
            var box = parent.GetNode<NCardRarityTickbox>(name + "Rarity");
            box.Loc = new LocString("card_library", $"RARITY_{name.ToUpperInvariant()}_TIP");
            list.Add((box, rarity, new LocString("card_library", "RARITY_" + name.ToUpperInvariant()).GetRawText()));
        }
        return list;
    }

    protected override void Draw(Tile tile) => CardEditor.Paint(ref tile.Card, tile.Def, Upgraded, tile.Art, Scale);

    protected override void Clear(Tile tile)
    {
        tile.Card?.QueueFreeSafely(); // geht zurück in den Vorrat des Spiels
        tile.Card = null;
    }
}

class RelicLibrary : Library<RelicDef>
{
    protected override Shelf<RelicDef> Shelf => Store.RelicShelf;
    protected override bool Relics => true;
    protected override Vector2 Cell => new(222, 220);
    protected override (string, string, string, string, string, string, string, string, string) Words => (
        T("Neues Relikt", "New relic"), T("Erstes Relikt bauen", "Build your first relic"),
        T("Relikt löschen", "Delete relic"), T("Relikt löschen?", "Delete relic?"),
        T($"Mehr als {Slots.Max} Relikte sind nicht möglich", $"You can't have more than {Slots.Max} relics"),
        T("Startrelikte", "Starter Relics"), T("Relikte zeigen, mit denen jeder Run beginnt", "Show relics every run starts with"),
        T("Mehrspieler-Relikte", "Multiplayer Relics"), T("Relikte zeigen, die es nur im Mehrspieler gibt", "Show relics that only appear in multiplayer"));

    static readonly RelicRarity[] Ranks = { RelicRarity.Common, RelicRarity.Uncommon, RelicRarity.Rare, RelicRarity.Shop, RelicRarity.Ancient, RelicRarity.Event };

    protected override (int, int, int) Keys(RelicDef d) => (Array.IndexOf(Ranks, d.Rarity), 0, 0);
    protected override (int, int, int) Groups(RelicDef d) => ((int)d.Rarity, 0, 0);
    protected override bool IsBasic(RelicDef d) => d.AtStart;
    protected override string Describe(RelicDef d) => CardCreator.Describe.Plain(CustomRelic.Of(d).DynamicDescription.GetFormattedText());

    public static Color RarityColor(RelicRarity rarity) => rarity switch
    {
        RelicRarity.Uncommon or RelicRarity.Shop => StsColors.blue, RelicRarity.Rare => StsColors.gold,
        RelicRarity.Event => StsColors.green, RelicRarity.Ancient => StsColors.red, _ => StsColors.cream
    };

    protected override List<(NCardRarityTickbox, int, string)> RarityBoxes(Control parent)
    {
        foreach (var child in parent.GetChildren()) { parent.RemoveChild(child); child.QueueFree(); }
        var scene = ResourceLoader.Load<PackedScene>("res://scenes/screens/card_library/rarity_tickbox.tscn");
        var list = new List<(NCardRarityTickbox, int, string)>();
        foreach (var rarity in Ranks)
        {
            var box = scene.Instantiate<NCardRarityTickbox>();
            box.Loc = new LocString("relic_collection", rarity.ToString().ToUpperInvariant());
            box.GetNode<Control>("Label").AddThemeColorOverride("font_color", RarityColor(rarity));
            parent.AddChild(box);
            list.Add((box, (int)rarity, RelicEditor.RarityName(rarity)));
        }
        return list;
    }

    protected override void Draw(Tile tile)
    {
        const float size = 136;
        tile.Art.AddChild(new TextureRect
        {
            Texture = CustomRelic.Of(tile.Def).BigIcon, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            Position = new Vector2(-size / 2, -Cell.Y / 2 + 10), Size = new Vector2(size, size), MouseFilter = Control.MouseFilterEnum.Ignore
        });
        // Umbruch zuerst, sonst merkt sich Godot die ganze Textbreite als Mindestbreite
        var name = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, MaxLinesVisible = 2, Text = tile.Def.Title, HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore, Position = new Vector2(-Cell.X / 2 + 8, -Cell.Y / 2 + size + 14), Size = new Vector2(Cell.X - 16, 62)
        };
        name.AddThemeColorOverride("font_color", RarityColor(tile.Def.Rarity));
        tile.Art.AddChild(name);
    }

    protected override void Clear(Tile tile)
    {
        foreach (var child in tile.Art.GetChildren()) { tile.Art.RemoveChild(child); child.QueueFree(); }
    }

    // Der originale Hinweis des Spiels mit der Beschreibung
    protected override void Hover(Tile tile, bool on)
    {
        try
        {
            NHoverTipSet.Remove(tile.Button);
            if (on) NHoverTipSet.CreateAndShow(tile.Button, CustomRelic.Of(tile.Def).HoverTips, HoverTip.GetHoverTipAlignment(tile.Button));
        }
        catch (Exception e) { Mod.Error(e); }
    }
}
