using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;

namespace CardCreator;

// Karten- und Reliktbilder und die weißen Texturen
static class Pictures
{
    static readonly Dictionary<string, Texture2D> Loaded = new();
    static readonly Dictionary<string, Texture2D> Whites = new();

    static string PathOf(string file) => Path.Combine(Store.Folder, file);
    // Bilder von Mitspielern kommen nach und nach an
    static bool Missing(Def def) => def.Home != null && !File.Exists(PathOf(def.Image));
    public static string SourceOf(Def def) => PathOf($"{def.FileName}_original.png");

    // ---------- Bilder aus dem Spiel ----------

    public static CardModel? GameCard(string? entry) => string.IsNullOrEmpty(entry) ? null
        : ModelDb.GetByIdOrNull<CardModel>(new ModelId(ModelDb.GetCategory(typeof(CardModel)), entry)) is { } card and not CustomCard && Usable(card) ? card : null;
    public static RelicModel? GameRelic(string? entry) => string.IsNullOrEmpty(entry) ? null
        : ModelDb.GetByIdOrNull<RelicModel>(new ModelId(ModelDb.GetCategory(typeof(RelicModel)), entry)) is { } relic and not CustomRelic && Usable(relic) ? relic : null;

    // Ahnenkarten haben ein Hochformat, das nicht ins Bildfeld passt
    public static bool Usable(CardModel card) => card.Rarity != CardRarity.Ancient && ResourceLoader.Exists(card.PortraitPath);
    public static bool Usable(RelicModel relic) => ResourceLoader.Exists(relic.PackedIconPath);
    public static bool Known(Def def) => def is RelicDef ? GameRelic(def.GameImage) != null : GameCard(def.GameImage) != null;

    // Das eigene Original bleibt liegen, damit man später dorthin zurückkann
    public static void UseGame(Def def, string entry)
    {
        if (def.Image != "") Remove(PathOf(def.Image));
        (def.Image, def.GameImage) = ("", entry);
    }

    // ---------- Eigene Bilder ----------

    // Reliktbild in der gewünschten Größe, auf Wunsch rund
    public static Texture2D? Relic(RelicDef def, int size)
    {
        if (GameRelic(def.GameImage) is { } relic) return size > 100 ? relic.BigIcon : relic.Icon;
        if (def.Image == "") return null;
        var key = $"{def.Image}@{size}{(def.Round ? "r" : "")}";
        if (Loaded.TryGetValue(key, out var texture)) return texture;
        if (Missing(def) || Read(PathOf(def.Image)) is not { } image) return null;
        var opaque = image.DetectAlpha() == Image.AlphaMode.None;
        image.Resize(size, size, Image.Interpolation.Lanczos);
        if (opaque && def.Round) Circle(image, 0);
        return Loaded[key] = ImageTexture.CreateFromImage(image);
    }

    // Weißer Umriss, den das Spiel hinter das kleine Bild legt
    public static Texture2D? Outline(RelicDef def, int size)
    {
        if (GameRelic(def.GameImage) is { } relic) return relic.IconOutline;
        if (def.Image == "") return null;
        var key = $"{def.Image}@{size}{(def.Round ? "r" : "")}o";
        if (Loaded.TryGetValue(key, out var texture)) return texture;
        if (Relic(def, size)?.GetImage() is not { } image) return null;
        var outline = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        const int reach = 3;
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var alpha = 0f;
            for (var dy = -reach; dy <= reach; dy++)
            for (var dx = -reach; dx <= reach; dx++)
                if (dx * dx + dy * dy <= reach * reach && x + dx >= 0 && y + dy >= 0 && x + dx < size && y + dy < size)
                    alpha = Math.Max(alpha, image.GetPixel(x + dx, y + dy).A);
            outline.SetPixel(x, y, new Color(1, 1, 1, alpha));
        }
        return Loaded[key] = ImageTexture.CreateFromImage(outline);
    }

    static void Circle(Image image, float margin)
    {
        var size = image.GetWidth();
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var r = new Vector2(x + 0.5f - size / 2f, y + 0.5f - size / 2f).Length();
            var color = image.GetPixel(x, y);
            color.A = Mathf.Clamp(size / 2f - margin - 1 - r, 0, 1);
            image.SetPixel(x, y, color);
        }
    }

    public static Texture2D? Portrait(CardDef def)
    {
        if (GameCard(def.GameImage) is { } card) return card.Portrait;
        if (def.Image == "") return null;
        if (Loaded.TryGetValue(def.Image, out var texture)) return texture;
        if (Missing(def) || Read(PathOf(def.Image)) is not { } image) return null;
        if (image.GetSize() != def.PictureSize) image.Resize(def.PictureSize.X, def.PictureSize.Y, Image.Interpolation.Lanczos);
        return Loaded[def.Image] = ImageTexture.CreateFromImage(image);
    }

    public static Texture2D? Icon(CardDef def, int size)
    {
        if (Portrait(def) is not { } portrait) return null;
        var key = $"{def.Image}{def.GameImage}@{size}";
        if (Loaded.TryGetValue(key, out var texture)) return texture;
        var image = ImageOf(portrait);
        var (width, height) = (image.GetWidth(), image.GetHeight());
        image = image.GetRegion(new Rect2I(Math.Max(0, (width - height) / 2), 0, Math.Min(width, height), height));
        image.Resize(size, size, Image.Interpolation.Lanczos);
        Circle(image, 0); // runde Form wie die übrigen Symbole
        return Loaded[key] = ImageTexture.CreateFromImage(image);
    }

    // Klein genug für einen Textcode
    public static byte[]? Small(Def def)
    {
        if (def.Image == "" || Read(PathOf(def.Image)) is not { } image) return null;
        image.Resize(def.PictureSize.X / 2, def.PictureSize.Y / 2, Image.Interpolation.Lanczos);
        if (image.DetectAlpha() == Image.AlphaMode.None) image.Convert(Image.Format.Rgb8);
        return image.SaveWebpToBuffer(true, 0.8f);
    }

    // Bild aus einem fremden Code. Die Größe steht am Anfang und wird vor dem Entpacken geprüft.
    public static Image? FromWebp(byte[] data)
    {
        if (data is not [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, 0x56, 0x50, 0x38, ..] || data.Length < 30) return null;
        var (width, height) = (char)data[15] switch
        {
            ' ' => ((data[26] | data[27] << 8) & 0x3FFF, (data[28] | data[29] << 8) & 0x3FFF),
            'L' => (1 + ((data[22] & 0x3F) << 8 | data[21]), 1 + ((data[24] & 0x0F) << 10 | data[23] << 2 | data[22] >> 6)),
            'X' => (1 + (data[24] | data[25] << 8 | data[26] << 16), 1 + (data[27] | data[28] << 8 | data[29] << 16)),
            _ => (0, 0)
        };
        if (width is < 1 or > 2048 || height is < 1 or > 2048) return null;
        var image = new Image();
        if (image.LoadWebpFromBuffer(data) != Godot.Error.Ok || image.IsEmpty()) return null;
        if (image.GetFormat() != Image.Format.Rgba8) image.Convert(Image.Format.Rgba8);
        return image;
    }

    // Erkennt das Format am Inhalt, denn Dateiendungen stimmen oft nicht
    public static Image? Read(string path)
    {
        try
        {
            var data = File.ReadAllBytes(path);
            var image = new Image();
            var error = data switch
            {
                [0x89, 0x50, ..] => image.LoadPngFromBuffer(data),
                [0xFF, 0xD8, ..] => image.LoadJpgFromBuffer(data),
                [0x52, 0x49, 0x46, 0x46, ..] => image.LoadWebpFromBuffer(data),
                [0x42, 0x4D, ..] => image.LoadBmpFromBuffer(data),
                _ => Godot.Error.FileUnrecognized
            };
            if (error != Godot.Error.Ok || image.IsEmpty()) return null;
            if (image.GetFormat() != Image.Format.Rgba8) image.Convert(Image.Format.Rgba8);
            return image;
        }
        catch (Exception e) { Mod.Error(e); return null; }
    }

    // region: gewählter Ausschnitt im Originalbild
    public static void Apply(Def def, Image source, Rect2 region, float zoom)
    {
        var rect = new Rect2I((Vector2I)region.Position.Round(), (Vector2I)region.Size.Round())
            .Intersection(new Rect2I(Vector2I.Zero, source.GetSize()));
        var image = source.GetRegion(rect);
        image.Resize(def.PictureSize.X, def.PictureSize.Y, Image.Interpolation.Lanczos);
        var old = def.Image;
        // Neuer Name je Fassung, damit kein altes Bild im Speicher hängen bleibt
        var file = $"{def.FileName}_{DateTime.Now:yyyyMMddHHmmssfff}.png";
        image.SavePng(PathOf(file));
        source.SavePng(SourceOf(def));
        (def.Image, def.GameImage) = (file, "");
        (def.CropX, def.CropY, def.CropZoom) = (region.Position.X / source.GetWidth(), region.Position.Y / source.GetHeight(), zoom);
        if (old != "") Remove(PathOf(old));
    }

    public static void Delete(Def def)
    {
        if (def.Image != "") Remove(PathOf(def.Image));
        Remove(SourceOf(def));
    }

    static void Remove(string path)
    {
        try { File.Delete(path); } catch (Exception e) { Mod.Error(e); }
    }

    // Erzeugt aus einer Spieltextur die weiße Fassung. Beim Rahmen wird nur der farbige Rand weiß,
    // das Textfeld bleibt dunkel, sonst wäre die helle Kartenschrift nicht mehr lesbar.
    public static Texture2D White(Texture2D original, bool frame)
    {
        var key = original.ResourcePath;
        if (key != "" && Whites.TryGetValue(key, out var done)) return done;
        try
        {
            var image = ImageOf(original);
            var data = image.GetData();
            for (var i = 0; i < data.Length; i += 4)
            {
                if (data[i + 3] == 0) continue;
                float r = data[i] / 255f, g = data[i + 1] / 255f, b = data[i + 2] / 255f;
                var light = 0.299f * r + 0.587f * g + 0.114f * b;
                float white, mix;
                if (frame)
                {
                    var max = Math.Max(r, Math.Max(g, b));
                    var saturation = max <= 0 ? 0 : (max - Math.Min(r, Math.Min(g, b))) / max;
                    mix = Mathf.SmoothStep(0.35f, 0.55f, saturation);
                    white = Mathf.Clamp(0.74f + (light - 0.2f) * 1.15f, 0.2f, 1);
                }
                else (mix, white) = (1, Mathf.Clamp(0.25f + light * 0.95f, 0, 1));
                // Textfeld: neutrales Dunkelgrau statt Braun
                var dark = light * 0.95f;
                data[i] = Byte(Mathf.Lerp(dark, white, mix));
                data[i + 1] = Byte(Mathf.Lerp(dark, white * 0.992f, mix));
                data[i + 2] = Byte(Mathf.Lerp(dark * 1.08f, white * 0.97f, mix));
            }
            var texture = ImageTexture.CreateFromImage(Image.CreateFromData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgba8, data));
            return Whites[key] = texture;
        }
        catch (Exception e)
        {
            Mod.Error(e);
            return Whites[key] = original;
        }
    }

    static byte Byte(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255), 0, 255);

    static Image ImageOf(Texture2D texture)
    {
        // Atlasbilder sind komprimiert: erst entpacken, dann ausschneiden und den leeren Rand wieder anfügen
        var atlas = texture as AtlasTexture;
        var image = (atlas?.Atlas ?? texture).GetImage();
        if (image.IsCompressed()) image.Decompress();
        if (image.GetFormat() != Image.Format.Rgba8) image.Convert(Image.Format.Rgba8);
        if (atlas == null) { image.ClearMipmaps(); return image; }
        var part = image.GetRegion((Rect2I)atlas.Region);
        part.ClearMipmaps();
        if (atlas.Margin.Size == Vector2.Zero && atlas.Margin.Position == Vector2.Zero) return part;
        var size = (Vector2I)(atlas.Region.Size + atlas.Margin.Size);
        var full = Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgba8);
        full.BlitRect(part, new Rect2I(Vector2I.Zero, part.GetSize()), (Vector2I)atlas.Margin.Position);
        return full;
    }
}
