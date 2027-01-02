using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using static CardCreator.Lang;
using static CardCreator.Ui;

namespace CardCreator;

// Der Aufbau, den Karten- und Relikteditor teilen:
// links die Liste, in der Mitte die Vorschau zum Anklicken, rechts Funktion und Bausteine
abstract class Workbench<T> where T : Def, new()
{
    public readonly ColorRect Root = new() { Color = new Color(0, 0, 0, 0.9f), Theme = Style.Theme() };

    protected T? Current;
    protected VBoxContainer Left = null!;
    protected Control Zones = null!;        // Klickflächen, Nullpunkt in der Mitte der Vorschau
    protected Control Art = null!;          // die Vorschau selbst
    protected HBoxContainer Options = null!;
    protected TextEdit ScriptField = null!;
    protected LineEdit TitleEdit = null!;

    Control _right = null!, _empty = null!;
    Label _status = null!;
    VBoxContainer _list = null!;
    HFlowContainer _blockList = null!;
    ScrollContainer _blockScroll = null!;
    List<(string Name, List<Blocks.Block> Blocks)> _blocks = new();
    readonly Dictionary<T, (Button Button, Label Name, Label Info)> _rows = new();
    bool _filling; // Felder werden gerade befüllt, nicht getippt
    internal static int _lastSlot;
    static int _tab; // je Editor eigene Werte

    // ---------- Was die Editoren unterscheidet ----------

    protected abstract Shelf<T> Shelf { get; }
    protected abstract bool Relics { get; }
    protected abstract Vector2 AreaSize { get; }
    protected abstract float RightWidth { get; }
    protected abstract (string New, string First, string Delete, string DeleteTitle, string Click, string Full, string Placeholder, string TextTitle, string Hint) Words { get; }
    protected abstract void BuildZones();
    protected abstract void DrawPreview(T? def);
    protected abstract IEnumerable<string> Problems(T def);
    protected abstract string Info(T def);
    public virtual void Closed() { }

    // ---------- Aufbau ----------

    public void Build()
    {
        Root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        var center = new CenterContainer();
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        center.OffsetLeft = 150; // Platz für den Pfeil am linken Rand
        Root.AddChild(center);
        var columns = new HBoxContainer();
        columns.AddThemeConstantOverride("separation", 20);
        center.AddChild(columns);

        // Links: Karten oder Relikte, darunter alle eigenen
        var sidebar = new PanelContainer { CustomMinimumSize = new Vector2(330, 940) };
        sidebar.AddThemeStyleboxOverride("panel", Style.Sidebar());
        columns.AddChild(sidebar);
        Left = new VBoxContainer();
        Left.AddThemeConstantOverride("separation", 10);
        sidebar.AddChild(Left);
        var pages = new HBoxContainer();
        Left.AddChild(pages);
        foreach (var relics in new[] { false, true })
        {
            // Erst nach dem Klick wechseln, denn dabei verschwindet der Knopf selbst
            var page = Btn(pages, relics ? T("Relikte", "Relics") : T("Karten", "Cards"),
                () => { if (relics != Relics) Callable.From(() => Open(relics)).CallDeferred(); });
            page.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            page.FocusMode = Control.FocusModeEnum.None;
            if (relics == Relics) foreach (var c in new[] { "font_color", "font_hover_color" }) page.AddThemeColorOverride(c, StsColors.gold);
            else page.Modulate = new Color(1, 1, 1, 0.6f);
        }
        Btn(Left, Words.New, Create);
        var share = new HBoxContainer();
        Left.AddChild(share);
        foreach (var (name, open) in new (string, Action<Button>)[]
            { (T("Importieren", "Import"), ImportMenu), (T("Exportieren", "Export"), ExportMenu) })
        {
            Button button = null!;
            button = Btn(share, name, () => open(button));
            button.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            button.FocusMode = Control.FocusModeEnum.None;
            button.AddThemeFontSizeOverride("font_size", 19);
        }
        var listScroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        Left.AddChild(listScroll);
        _list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        listScroll.AddChild(_list);

        // Mitte: die Vorschau
        var middle = new VBoxContainer { CustomMinimumSize = new Vector2(AreaSize.X, 0), Alignment = BoxContainer.AlignmentMode.Center };
        middle.AddThemeConstantOverride("separation", 10);
        columns.AddChild(middle);
        middle.AddChild(new Label { Text = Words.Click, HorizontalAlignment = HorizontalAlignment.Center });
        var area = new Control { CustomMinimumSize = AreaSize };
        middle.AddChild(area);
        Art = new Control { Position = new Vector2(AreaSize.X / 2, 390), MouseFilter = Control.MouseFilterEnum.Ignore };
        area.AddChild(Art);
        Options = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        Options.AddThemeConstantOverride("separation", 10);
        middle.AddChild(Options);

        // Rechts: die Funktion als Text und die Bausteine
        _right = new PanelContainer { CustomMinimumSize = new Vector2(RightWidth, 940) };
        _right.AddThemeStyleboxOverride("panel", Style.Sidebar());
        columns.AddChild(_right);
        var form = new VBoxContainer();
        form.AddThemeConstantOverride("separation", 8);
        _right.AddChild(form);
        form.AddChild(Style.Title(T("Funktion", "Function")));
        ScriptField = Field(210, Words.Placeholder);
        form.AddChild(ScriptField);
        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(0, 52) };
        _status.AddThemeFontSizeOverride("font_size", 18);
        form.AddChild(_status);
        // Kategorien als Liste links, ihre Bausteine in einem eigenen Kasten rechts
        var picker = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        picker.AddThemeConstantOverride("separation", 0);
        form.AddChild(picker);
        var tabs = new VBoxContainer();
        tabs.AddThemeConstantOverride("separation", 2);
        picker.AddChild(tabs);
        var tray = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        tray.AddThemeStyleboxOverride("panel", Style.Tray());
        picker.AddChild(tray);
        _blockScroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        tray.AddChild(_blockScroll);
        _blockList = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _blockScroll.AddChild(_blockList);

        // Wenn noch nichts angelegt ist
        _empty = new CenterContainer();
        _empty.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        area.AddChild(_empty);
        Btn(_empty, Words.First, Create).AddThemeFontSizeOverride("font_size", 34);

        Zones = new Control { Position = Art.Position, MouseFilter = Control.MouseFilterEnum.Ignore };
        area.AddChild(Zones);
        TitleEdit = new LineEdit { MaxLength = 40, Alignment = HorizontalAlignment.Center, Visible = false };
        TitleEdit.AddThemeFontSizeOverride("font_size", 36);
        BuildZones();
        Zones.AddChild(TitleEdit); // zuletzt, damit es über den Klickflächen liegt
        TitleEdit.TextChanged += value => { if (!_filling) Edit(d => d.Title = value.Trim() == "" ? Words.New : value.Trim()); };
        TitleEdit.TextSubmitted += _ => TitleEdit.Hide();
        TitleEdit.FocusExited += TitleEdit.Hide;
        ScriptField.TextChanged += () => { if (!_filling) Edit(d => d.Script = ScriptField.Text); };

        _blocks = Blocks.All(Relics);
        _tab = Math.Clamp(_tab, 0, _blocks.Count - 1);
        var group = new ButtonGroup();
        for (var i = 0; i < _blocks.Count; i++)
        {
            var index = i;
            var tab = Btn(tabs, _blocks[i].Name, () => { _tab = index; ShowBlocks(); });
            Style.Tab(tab);
            tab.ToggleMode = true;
            tab.ButtonGroup = group;
            tab.ButtonPressed = i == _tab;
        }
        ShowBlocks();
        BuildList();
        AddBack();

        var game = NGame.Instance!;
        var tips = game.HoverTipsContainer;
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(Root) || Root.IsQueuedForDeletion()) return;
            game.AddChild(Root);
            if (tips != null) game.MoveChild(Root, tips.GetIndex()); // Hinweise und Popups bleiben darüber
            Select(Shelf.Get(_lastSlot) ?? Shelf.Items.FirstOrDefault());
        }).CallDeferred();
    }

    static TextEdit Field(float height, string placeholder) => new()
    {
        CustomMinimumSize = new Vector2(0, height), WrapMode = TextEdit.LineWrappingMode.Boundary,
        PlaceholderText = placeholder, ScrollFitContentHeight = false
    };

    protected void PlaceTitle(float x1, float y1, float x2, float y2, float scale)
    {
        TitleEdit.Position = new Vector2(x1, y1) * scale;
        TitleEdit.Size = new Vector2(x2 - x1, y2 - y1) * scale;
    }

    protected Button Zone(float x1, float y1, float x2, float y2, float scale, string tip, Action<Button> click)
    {
        var zone = new Button
        {
            Position = new Vector2(x1, y1) * scale,
            Size = new Vector2(x2 - x1, y2 - y1) * scale,
            FocusMode = Control.FocusModeEnum.None,
            TooltipText = tip,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        var glow = new StyleBoxFlat { BgColor = new Color(1, 0.85f, 0.3f, 0.12f), BorderColor = StsColors.gold };
        glow.SetBorderWidthAll(3);
        glow.SetCornerRadiusAll(8);
        foreach (var state in new[] { "normal", "pressed", "disabled" }) zone.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
        zone.AddThemeStyleboxOverride("hover", glow);
        zone.Pressed += () => { if (Current != null) click(zone); };
        Zones.AddChild(zone);
        return zone;
    }

    protected Button Option(string tip, Action<Button> click)
    {
        Button button = null!;
        button = Btn(Options, "", () => { if (Current != null) click(button); });
        button.TooltipText = tip;
        return button;
    }

    void AddBack()
    {
        try
        {
            var back = ResourceLoader.Load<PackedScene>("res://scenes/ui/back_button.tscn").Instantiate<NBackButton>();
            back.Connect(NClickableControl.SignalName.Released, Callable.From<NClickableControl>(_ => Ui.Close()));
            back.Ready += () => Callable.From(() =>
            {
                if (GodotObject.IsInstanceValid(back) && back.IsInsideTree()) back.Enable();
            }).CallDeferred();
            Root.AddChild(back);
        }
        catch (Exception e)
        {
            Mod.Error(e);
            Btn(Left, T("Zurück", "Back"), Ui.Close);
        }
    }


    // ---------- Verhalten ----------

    void Create()
    {
        var def = Shelf.Create(Words.New);
        if (def == null)
        {
            _status.Text = Words.Full;
            return;
        }
        BuildList();
        Select(def);
        EditTitle();
    }

    protected void Edit(Action<T> change)
    {
        if (Current == null) return;
        change(Current);
        Store.Changed(Current);
        Draw();
        UpdateRow(Current);
    }

    void Select(T? def)
    {
        Current = def;
        _lastSlot = def?.Slot ?? 0;
        _filling = true;
        TitleEdit.Hide();
        ScriptField.Text = def?.Script ?? "";
        ScriptField.Editable = def != null;
        _filling = false;
        foreach (var d in _rows.Keys) UpdateRow(d);
        Draw();
    }

    protected void Draw()
    {
        if (!Root.IsInsideTree()) return;
        _empty.Visible = Current == null;
        Zones.Visible = Options.Visible = _right.Visible = Current != null;
        DrawPreview(Current);
        if (Current is not { } def) return;
        var problems = Problems(def).ToList();
        _status.Text = problems.Count > 0 ? string.Join("\n", problems.Take(3))
            : def.Script.Trim() == "" ? Words.Hint : T("Alles verstanden", "Everything understood");
        _status.AddThemeColorOverride("font_color", problems.Count > 0 ? new Color(1, 0.5f, 0.45f) : new Color(0.6f, 0.85f, 0.6f));
    }

    protected void EditTitle()
    {
        if (Current == null) return;
        _filling = true;
        TitleEdit.Text = Current.Title;
        _filling = false;
        TitleEdit.Show();
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(TitleEdit) || !TitleEdit.IsInsideTree()) return;
            TitleEdit.GrabFocus();
            TitleEdit.SelectAll();
        }).CallDeferred();
    }

    static readonly (string Tag, Color Color, string De, string En)[] Marks =
    {
        ("gold", StsColors.gold, "Gold", "Gold"), ("blue", StsColors.blue, "Blau", "Blue"), ("red", StsColors.red, "Rot", "Red"),
        ("green", StsColors.green, "Grün", "Green"), ("purple", StsColors.purple, "Lila", "Purple"), ("orange", StsColors.orange, "Orange", "Orange"),
        ("aqua", StsColors.aqua, "Türkis", "Aqua"), ("pink", StsColors.pink, "Rosa", "Pink"),
        ("sine", StsColors.cream, "Wellen", "Wavy"), ("jitter", StsColors.cream, "Zittern", "Shaky")
    };

    // Eigener Beschreibungstext. Das Fenster liegt über der rechten Spalte, damit die Vorschau sichtbar bleibt.
    protected void EditText()
    {
        if (Current is not { } def) return;
        var catcher = new Control();
        catcher.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        Root.AddChild(catcher);
        catcher.GuiInput += input => { if (input is InputEventMouseButton { Pressed: true }) catcher.QueueFree(); };
        var panel = new PanelContainer { Position = _right.GlobalPosition, Size = new Vector2(_right.Size.X, 0) };
        panel.AddThemeStyleboxOverride("panel", Style.Panel());
        catcher.AddChild(panel);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 12);
        panel.AddChild(box);
        box.AddChild(Style.Title(Words.TextTitle));
        Note(box, T("Hier kannst du schreiben, was du willst. Das ändert nur die Beschreibung, nicht die Funktion. Leer gelassen erscheint der automatische Text.",
            "Write whatever you want here. This only changes the description, not the function. Leave it empty for the automatic text."), 18);

        var columns = new HBoxContainer();
        columns.AddThemeConstantOverride("separation", 16);
        box.AddChild(columns);
        var field = Field(400, T("Automatischer Text", "Automatic text"));
        field.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        field.Text = def.Text;
        field.TextChanged += () => Edit(d => d.Text = field.Text);
        columns.AddChild(field);

        // Rechts die Legende: ein Klick färbt das Markierte
        var legend = new VBoxContainer { CustomMinimumSize = new Vector2(215, 0) };
        columns.AddChild(legend);
        legend.AddChild(new Label { Text = T("Farben und Effekte", "Colors and effects") });
        foreach (var (tag, color, de, en) in Marks)
        {
            var button = Btn(legend, $"[{tag}]{T(de, en)}[/{tag}]", () =>
            {
                var marked = field.GetSelectedText();
                field.InsertTextAtCaret($"[{tag}]{marked}[/{tag}]");
                // Ohne Markierung steht der Cursor zwischen den Marken, bereit zum Tippen
                if (marked == "") field.SetCaretColumn(field.GetCaretColumn() - tag.Length - 3);
                field.GrabFocus();
            });
            button.FocusMode = Control.FocusModeEnum.None; // die Markierung im Text bleibt
            button.Alignment = HorizontalAlignment.Left;
            button.AddThemeFontSizeOverride("font_size", 17);
            foreach (var state in new[] { "font_color", "font_hover_color", "font_pressed_color" }) button.AddThemeColorOverride(state, color);
        }
        Note(box, T("Text markieren und rechts eine Farbe anklicken, oder die Marken selbst tippen.", "Select text and click a color on the right, or type the tags yourself."), 17);

        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        row.AddThemeConstantOverride("separation", 12);
        box.AddChild(row);
        Btn(row, T("Leeren", "Clear"), () =>
        {
            field.Text = ""; // meldet selbst keine Änderung
            Edit(d => d.Text = "");
            field.GrabFocus();
        });
        Btn(row, T("Fertig", "Done"), catcher.QueueFree);
        foreach (var button in row.GetChildren().OfType<Button>()) button.AddThemeFontSizeOverride("font_size", 19);
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(field) || !field.IsInsideTree()) return;
            field.GrabFocus();
            field.SetCaretLine(field.GetLineCount() - 1);
            field.SetCaretColumn(field.GetLine(field.GetLineCount() - 1).Length);
        }).CallDeferred();
    }

    // Kleines Menü neben dem angeklickten Teil
    protected VBoxContainer Flyout(Control at, out Action close)
    {
        var catcher = new Control();
        catcher.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        Root.AddChild(catcher);
        close = catcher.QueueFree;
        catcher.GuiInput += input => { if (input is InputEventMouseButton { Pressed: true }) catcher.QueueFree(); };
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", Style.Panel());
        catcher.AddChild(panel);
        var box = new VBoxContainer();
        panel.AddChild(box);
        // Erst wenn die Größe feststeht, lässt sich das Menü im Bild halten
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(panel) || !panel.IsInsideTree()) return;
            var spot = at.GetGlobalRect();
            var wanted = new Vector2(spot.Position.X, spot.End.Y + 6);
            var room = Root.Size - panel.Size - new Vector2(10, 10);
            if (wanted.Y > room.Y) wanted.Y = spot.Position.Y - panel.Size.Y - 6;
            panel.Position = new Vector2(Mathf.Clamp(wanted.X, 10, Mathf.Max(10, room.X)), Mathf.Clamp(wanted.Y, 10, Mathf.Max(10, room.Y)));
        }).CallDeferred();
        return box;
    }

    protected void Menu(Control at, IEnumerable<(string Name, bool Selected, Action Choose)> entries)
    {
        if (Current == null) return;
        var box = Flyout(at, out var close);
        foreach (var (name, selected, choose) in entries)
        {
            var button = Btn(box, name, () => { close(); choose(); });
            button.CustomMinimumSize = new Vector2(230, 0);
            if (selected) button.AddThemeColorOverride("font_color", StsColors.gold);
        }
    }


    // ---------- Weitergeben ----------

    void ExportMenu(Button at)
    {
        var box = Flyout(at, out var close);
        var all = Store.Cards.Cast<Def>().Concat(Store.Relics).ToList();
        if (all.Count == 0) { Note(box, T("Es gibt noch nichts zum Exportieren.", "There is nothing to export yet.")); return; }
        void Add(string name, IReadOnlyList<Def> defs, bool pictures) => Btn(box, name, () =>
        {
            close();
            var code = Share.Export(defs, pictures);
            DisplayServer.ClipboardSet(code);
            Note(Flyout(at, out _), T("Kopiert! Jetzt irgendwo einfügen, zum Beispiel in einen Chat.", "Copied! Now paste it anywhere, for example into a chat.")
                + "\n" + T($"Länge: {code.Length:N0} Zeichen", $"Length: {code.Length:N0} characters"));
        }).CustomMinimumSize = new Vector2(330, 0);
        if (Current is { } def)
        {
            var one = new Def[] { def };
            Add(Relics ? T("Dieses Relikt kopieren", "Copy this relic") : T("Diese Karte kopieren", "Copy this card"), one, false);
            if (def.Image != "") Add(Relics ? T("Dieses Relikt mit Bild kopieren", "Copy this relic with picture") : T("Diese Karte mit Bild kopieren", "Copy this card with picture"), one, true);
        }
        Add(T($"Alles kopieren ({all.Count})", $"Copy everything ({all.Count})"), all, false);
        if (all.Any(d => d.Image != "")) Add(T("Alles mit Bildern kopieren", "Copy everything with pictures"), all, true);
        if (all.Any(d => d.Image != "")) Note(box, T("Codes mit Bild sind viel länger und passen oft nicht in einen Chat.", "Codes with pictures are much longer and often don't fit into a chat."), 17);
    }

    void ImportMenu(Button at)
    {
        var box = Flyout(at, out var close);
        List<Share.Entry>? found;
        try { found = Share.Read(DisplayServer.ClipboardGet()); }
        catch (FormatException e) { Note(box, e.Message); return; }
        if (found == null)
        {
            Note(box, T("In der Zwischenablage ist kein Code.\nKopiere einen (er beginnt mit CC1:) und klicke dann noch einmal hier.",
                "There is no code in the clipboard.\nCopy one (it starts with CC1:), then click here again."));
            return;
        }
        string Line(Share.Entry e) => (e.Def is RelicDef ? T("Relikt: ", "Relic: ") : T("Karte: ", "Card: ")) + e.OldTitle
            + (e.AddsPicture ? T(" (schon da, das Bild kommt dazu)", " (already there, the picture will be added)")
                : e.Existing != null ? T(" (schon da)", " (already there)")
                : e.Def.Title != e.OldTitle ? T($" (wird zu „{e.Def.Title}“)", $" (becomes “{e.Def.Title}”)") : "");
        Note(box, string.Join("\n", found.Take(12).Select(Line)) + (found.Count > 12 ? "\n" + T($"… und {found.Count - 12} weitere", $"… and {found.Count - 12} more") : ""));
        if (!Share.Fits(found)) { Note(box, Words.Full); return; }
        if (found.All(e => e.Existing != null && !e.AddsPicture)) return;
        Btn(box, T("Übernehmen", "Add"), () =>
        {
            close();
            Share.Import(found);
            // Die Seite zeigen, auf der das Erste davon steht
            var first = found.FirstOrDefault(e => e.Existing == null && e.Def is T) ?? found.FirstOrDefault(e => e.Existing == null) ?? found[0];
            var def = first.Existing ?? first.Def;
            if (def is RelicDef) Workbench<RelicDef>._lastSlot = def.Slot; else Workbench<CardDef>._lastSlot = def.Slot;
            Callable.From(() => Open(def is RelicDef)).CallDeferred();
        });
    }

    static void Note(Node box, string text, int size = 20)
    {
        var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(440, 0) };
        label.AddThemeFontSizeOverride("font_size", size);
        box.AddChild(label);
    }


    // ---------- Bausteine ----------

    void ShowBlocks()
    {
        foreach (var child in _blockList.GetChildren()) { _blockList.RemoveChild(child); child.QueueFree(); }
        foreach (var block in _blocks[_tab].Blocks)
        {
            var button = Btn(_blockList, block.Text.Trim(), () => Insert(block));
            Style.Chip(button);
            button.FocusMode = Control.FocusModeEnum.None; // der Textcursor bleibt, wo er ist
        }
        _blockScroll.ScrollVertical = 0;
    }

    void Insert(Blocks.Block block)
    {
        if (Current == null) return;
        var line = ScriptField.GetCaretLine();
        var before = ScriptField.GetLine(line).TrimEnd();
        var opened = before.EndsWith(':');
        // Wirkungen kommen in dieselbe Zeile, alles andere beginnt eine neue.
        // Nach "…:" darf noch eine Bedingung oder ein "für jede" folgen.
        var sameLine = before == "" || opened && !block.Keyword || !block.Opens && !block.Keyword;
        ScriptField.SetCaretColumn(ScriptField.GetLine(line).Length);
        var glue = before == "" ? "" : !sameLine ? "\n" : opened ? (ScriptField.GetLine(line).EndsWith(' ') ? "" : " ")
            : (before.EndsWith('.') ? "" : ".") + (ScriptField.GetLine(line).EndsWith(' ') && before.EndsWith('.') ? "" : " ");
        var piece = block.Opens ? block.Text : block.Text + ".";
        ScriptField.InsertTextAtCaret(glue + piece);
        ScriptField.GrabFocus();
    }


    // ---------- Liste ----------

    void UpdateRow(T def)
    {
        if (!_rows.TryGetValue(def, out var row)) return;
        row.Name.Text = def.Title;
        row.Name.AddThemeColorOverride("font_color", def == Current ? StsColors.gold : StsColors.cream);
        row.Info.Text = Info(def);
        row.Button.SetPressedNoSignal(def == Current);
    }

    void BuildList()
    {
        foreach (var child in _list.GetChildren()) { _list.RemoveChild(child); child.QueueFree(); }
        _rows.Clear();
        foreach (var def in Shelf.Items)
        {
            // Pass, damit die Zeile auch über ihren Knöpfen als "Maus darüber" gilt
            var row = new Control { CustomMinimumSize = new Vector2(0, 70), MouseFilter = Control.MouseFilterEnum.Pass };
            _list.AddChild(row);
            var button = Btn(row, "", () => Select(def));
            button.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            button.MouseFilter = Control.MouseFilterEnum.Pass;
            button.FocusMode = Control.FocusModeEnum.None;
            button.ToggleMode = true;
            Label Line(float top, float height, int fontSize)
            {
                var label = new Label
                {
                    MouseFilter = Control.MouseFilterEnum.Ignore, VerticalAlignment = VerticalAlignment.Center, ClipText = true,
                    AnchorRight = 1, OffsetLeft = 14, OffsetRight = -62, OffsetTop = top, OffsetBottom = top + height
                };
                label.AddThemeFontSizeOverride("font_size", fontSize);
                button.AddChild(label);
                return label;
            }
            _rows[def] = (button, Line(6, 32, 24), Line(38, 24, 15));

            var remove = Style.Trash();
            remove.Pressed += () => Confirm(Words.DeleteTitle,
                $"[gold]{def.Title.Replace("[", "[lb]")}[/gold] " + T("wird gelöscht.\n\nDas kann nicht rückgängig gemacht werden.",
                    "will be deleted.\n\nThis cannot be undone."),
                () =>
                {
                    Shelf.Delete(def);
                    if (!IsOpen(Root)) return;
                    BuildList();
                    Select(def == Current ? Shelf.Items.FirstOrDefault() : Current);
                });
            row.AddChild(remove);
            remove.AnchorLeft = remove.AnchorRight = 1;
            (remove.OffsetLeft, remove.OffsetRight, remove.OffsetTop, remove.OffsetBottom) = (-58, -8, 10, 60);
            remove.MouseFilter = Control.MouseFilterEnum.Pass;
            remove.TooltipText = Words.Delete;
            remove.Modulate = Colors.Transparent;
            row.MouseEntered += () => remove.Modulate = Colors.White;
            row.MouseExited += () => remove.Modulate = Colors.Transparent;
            UpdateRow(def);
        }
    }
}
