using System;
using Godot;
using static CardCreator.Lang;

namespace CardCreator;

// Popup: Bild von der Festplatte wählen und den Ausschnitt für die Karte festlegen
static class Crop
{
    const float Scale = 3.3f; // Anzeige gegenüber der Karte
    static string _folder = "";

    public static void Open(Control parent, Def def, Texture2D? frame, Action done)
    {
        // Karten haben ein breites Bildfeld, Relikte ein quadratisches
        var View = new Vector2(190f * def.PictureSize.X / def.PictureSize.Y, 190) * Scale;
        Image? source = null;
        var zoom = 1f;
        var offset = Vector2.Zero; // linke obere Ecke des Bildes in der Anzeige
        var dragging = false;

        var shade = new ColorRect { Color = new Color(0, 0, 0, 0.8f) };
        shade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        parent.AddChild(shade);
        var center = new CenterContainer();
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        shade.AddChild(center);
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", Style.Panel());
        center.AddChild(panel);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 12);
        panel.AddChild(box);
        box.AddChild(Style.Title(def is RelicDef ? T("Reliktbild", "Relic picture") : T("Kartenbild", "Card picture")));
        var hint = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        box.AddChild(hint);

        var view = new Control { CustomMinimumSize = View, ClipContents = true, SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter };
        box.AddChild(view);
        var back = new ColorRect { Color = new Color(0.1f, 0.12f, 0.14f), MouseFilter = Control.MouseFilterEnum.Ignore };
        back.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        view.AddChild(back);
        var picture = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        view.AddChild(picture);
        if (frame != null)
            // Der Rahmen zeigt, welche Ecken die Karte verdeckt (Bildfeld beginnt bei 25/43)
            view.AddChild(new TextureRect
            {
                Texture = frame,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                Position = new Vector2(-25, -43) * Scale,
                Size = new Vector2(300, 422) * Scale,
                MouseFilter = Control.MouseFilterEnum.Ignore
            });

        var zoomRow = new HBoxContainer();
        zoomRow.AddThemeConstantOverride("separation", 16);
        box.AddChild(zoomRow);
        zoomRow.AddChild(new Label { Text = "Zoom" });
        var slider = new HSlider
        {
            MinValue = 1, MaxValue = 5, Step = 0.01, Value = 1,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter
        };
        zoomRow.AddChild(slider);

        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        row.AddThemeConstantOverride("separation", 16);
        box.AddChild(row);
        var browse = Ui.Btn(row, T("Bild wählen …", "Choose picture …"), () => { });
        var apply = Ui.Btn(row, T("Übernehmen", "Apply"), () => { });
        browse.Pressed += Browse;
        apply.Pressed += Apply;
        Ui.Btn(row, T("Abbrechen", "Cancel"), shade.QueueFree);

        view.GuiInput += input =>
        {
            if (source == null) return;
            switch (input)
            {
                case InputEventMouseButton { ButtonIndex: MouseButton.Left } button:
                    dragging = button.Pressed;
                    break;
                case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel:
                    Zoom(zoom * (wheel.ButtonIndex == MouseButton.WheelUp ? 1.1f : 1 / 1.1f), wheel.Position);
                    slider.SetValueNoSignal(zoom);
                    break;
                case InputEventMouseMotion motion when dragging:
                    offset += motion.Relative;
                    Layout();
                    break;
            }
            view.AcceptEvent();
        };
        slider.ValueChanged += value => Zoom((float)value, View / 2);

        // Vorhandenes Bild wieder öffnen
        if (def.Image != "" && System.IO.File.Exists(Pictures.SourceOf(def)) && Pictures.Read(Pictures.SourceOf(def)) is { } existing)
        {
            Show(existing);
            zoom = Mathf.Clamp(def.CropZoom, 1, 5);
            slider.SetValueNoSignal(zoom);
            offset = -new Vector2(def.CropX, def.CropY) * SizeNow();
            Layout();
        }
        else
        {
            Layout();
            Callable.From(Browse).CallDeferred();
        }

        // Bei Zoom 1 füllt das Bild die Fläche gerade aus
        Vector2 SizeNow()
        {
            var size = (Vector2)source!.GetSize();
            return size * Mathf.Max(View.X / size.X, View.Y / size.Y) * zoom;
        }

        void Zoom(float value, Vector2 around)
        {
            if (source == null) return;
            var before = SizeNow();
            zoom = Mathf.Clamp(value, 1, 5);
            offset = around - (around - offset) / before * SizeNow();
            Layout();
        }

        void Layout()
        {
            apply.Disabled = source == null;
            slider.Editable = source != null;
            hint.Text = source == null ? T("Wähle ein Bild von der Festplatte (PNG, JPG, WEBP, BMP)", "Choose a picture from your disk (PNG, JPG, WEBP, BMP)")
                : T("Ziehen zum Verschieben, Mausrad zum Zoomen", "Drag to move, mouse wheel to zoom");
            if (source == null) return;
            var size = SizeNow();
            offset = offset.Clamp(View - size, Vector2.Zero); // nie über den Bildrand hinaus
            picture.Position = offset;
            picture.Size = size;
        }

        void Show(Image image)
        {
            const int limit = 2400;
            var longest = Math.Max(image.GetWidth(), image.GetHeight());
            if (longest > limit)
                image.Resize(Math.Max(1, image.GetWidth() * limit / longest), Math.Max(1, image.GetHeight() * limit / longest), Image.Interpolation.Lanczos);
            source = image;
            picture.Texture = ImageTexture.CreateFromImage(image);
            zoom = 1;
            slider.SetValueNoSignal(1);
            offset = (View - SizeNow()) / 2;
            Layout();
        }

        void Browse()
        {
            if (!GodotObject.IsInstanceValid(shade) || !shade.IsInsideTree()) return;
            var dialog = new FileDialog
            {
                FileMode = FileDialog.FileModeEnum.OpenFile,
                Access = FileDialog.AccessEnum.Filesystem,
                UseNativeDialog = false,
                Title = T("Bild wählen", "Choose picture"),
                OkButtonText = T("Öffnen", "Open"),
                CancelButtonText = T("Abbrechen", "Cancel"),
                Filters = new[] { T("*.png, *.jpg, *.jpeg, *.webp, *.bmp ; Bilder", "*.png, *.jpg, *.jpeg, *.webp, *.bmp ; Pictures") }
            };
            if (_folder == "") _folder = OS.GetSystemDir(OS.SystemDir.Pictures);
            if (System.IO.Directory.Exists(_folder)) dialog.CurrentDir = _folder;
            dialog.FileSelected += path =>
            {
                _folder = System.IO.Path.GetDirectoryName(path) ?? "";
                if (Pictures.Read(path) is { } image) Show(image);
                else hint.Text = T("Dieses Bild lässt sich nicht öffnen", "This picture can't be opened");
                dialog.QueueFree();
            };
            dialog.Canceled += dialog.QueueFree;
            shade.AddChild(dialog);
            dialog.PopupCentered(new Vector2I(1100, 760));
        }

        void Apply()
        {
            if (source == null) return;
            try
            {
                var factor = source.GetWidth() / SizeNow().X;
                Pictures.Apply(def, source, new Rect2(-offset * factor, View * factor), zoom);
                done();
            }
            catch (Exception e) { Mod.Error(e); }
            shade.QueueFree();
        }
    }
}
