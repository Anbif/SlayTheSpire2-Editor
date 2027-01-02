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
// links die Vorschau zum Anklicken, rechts Funktion und Bausteine
abstract class Workbench<T> where T : Def, new()
{
    public readonly ColorRect Root = new() { Color = new Color(0, 0, 0, 0.9f), Theme = Style.Theme() };

    protected T? Current;
    protected Control Zones = null!;        // Klickflächen, Nullpunkt in der Mitte der Vorschau
    protected Control Art = null!;          // die Vorschau selbst
    protected HBoxContainer Options = null!;
    protected TextEdit ScriptField = null!;
    protected LineEdit TitleEdit = null!;

    Control _right = null!;
    Label _status = null!;
    HFlowContainer _blockList = null!;
    ScrollContainer _blockScroll = null!;
    List<(string Name, List<Blocks.Block> Blocks)> _blocks = new();
    bool _filling; // Felder werden gerade befüllt, nicht getippt
    static int _tab; // je Editor eigene Werte

    // ---------- Was die Editoren unterscheidet ----------

    protected abstract bool Relics { get; }
    protected abstract Vector2 AreaSize { get; }
    protected abstract float RightWidth { get; }
    protected abstract (string New, string Click, string Placeholder, string TextTitle, string Hint, string Copy, string CopyPicture) Words { get; }
    protected abstract void BuildZones();
    protected abstract void DrawPreview(T def);
    protected abstract IEnumerable<string> Problems(T def);
    public virtual void Closed() { }

    // ---------- Aufbau ----------

    public void Build(T def, bool title)
    {
        Root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        var center = new CenterContainer();
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        center.OffsetLeft = 150; // Platz für den Pfeil am linken Rand
        Root.AddChild(center);
        var columns = new HBoxContainer();
        columns.AddThemeConstantOverride("separation", 20);
        center.AddChild(columns);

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
        AddBack(Root, () => Open(Relics));

        // Weitergeben, unter dem Zurück-Pfeil
        Button export = null!;
        export = Btn(Root, T("Exportieren", "Export"), () =>
        {
            if (Current != null) Menus.Export(Root, export, new (string, string, IReadOnlyList<Def>)[] { (Words.Copy, Words.CopyPicture, new Def[] { Current }) });
        });
        export.AddThemeFontSizeOverride("font_size", 19);
        export.FocusMode = Control.FocusModeEnum.None;
        export.SetAnchorsPreset(Control.LayoutPreset.BottomLeft);
        (export.OffsetLeft, export.OffsetRight, export.OffsetTop, export.OffsetBottom) = (8, 148, -226, -184);

        Attach(Root, () =>
        {
            Select(def);
            if (title) EditTitle();
        });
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

    // ---------- Verhalten ----------

    protected void Edit(Action<T> change)
    {
        if (Current == null) return;
        change(Current);
        Store.Changed(Current);
        Draw();
    }

    void Select(T def)
    {
        Current = def;
        _filling = true;
        TitleEdit.Hide();
        ScriptField.Text = def.Script;
        _filling = false;
        Draw();
    }

    protected void Draw()
    {
        if (!Root.IsInsideTree()) return;
        if (Current is not { } def) return;
        DrawPreview(def);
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

    // Bild: eigenes von der Festplatte oder eines aus dem Spiel
    protected void EditPicture(Button at, Func<Texture2D?> frame)
    {
        if (Current is not { } def) return;
        Menu(at, new (string, bool, Action)[]
        {
            (T("Eigenes Bild von der Festplatte …", "Your own picture from disk …"), def.Image != "", () => Crop.Open(Root, def, frame(), () => Edit(_ => { }))),
            (T("Bild aus dem Spiel …", "Picture from the game …"), def.GameImage != "", () => Gallery.Open(Root, def, entry => Edit(d => Pictures.UseGame(d, entry))))
        });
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
        Menus.Note(box, T("Hier kannst du schreiben, was du willst. Das ändert nur die Beschreibung, nicht die Funktion. Leer gelassen erscheint der automatische Text.",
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
        Menus.Note(box, T("Text markieren und rechts eine Farbe anklicken, oder die Marken selbst tippen.", "Select text and click a color on the right, or type the tags yourself."), 17);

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

    protected void Menu(Control at, IEnumerable<(string Name, bool Selected, Action Choose)> entries)
    {
        if (Current == null) return;
        var box = Menus.Flyout(Root, at, out var close);
        foreach (var (name, selected, choose) in entries)
        {
            var button = Btn(box, name, () => { close(); choose(); });
            button.CustomMinimumSize = new Vector2(230, 0);
            if (selected) button.AddThemeColorOverride("font_color", StsColors.gold);
        }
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

}
