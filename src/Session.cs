using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;

namespace CardCreator;

// Die Karten und Relikte eines Spielers im Mehrspieler
class Collection
{
    public List<CardDef> Cards { get; set; } = new();
    public List<RelicDef> Relics { get; set; } = new();
    // Jeder spielt in seiner Sprache. Darum reisen die Bedeutungen der Namen mit: "schlag" -> STRIKE_IRONCLAD
    public Dictionary<string, string> Names { get; set; } = new();
    public Dictionary<string, string> Powers { get; set; } = new();

    [JsonIgnore] public int Shift; // Abstand zwischen dem Platz beim Besitzer und dem Platz im Run
    List<(string, PowerModel)>? _powers;
    [JsonIgnore] public List<(string Name, PowerModel Power)> PowerNames => _powers ??= Powers
        .Select(p => (p.Key, Power: ModelDb.GetByIdOrNull<PowerModel>(new ModelId("POWER", p.Value))))
        .Where(p => p.Power != null).Select(p => (p.Key, p.Power!))
        .OrderByDescending(p => p.Key.Length).ThenBy(p => p.Key, StringComparer.Ordinal).ToList();

    public T? Find<T>(string kind, string name) where T : AbstractModel
    {
        if (!Names.TryGetValue(kind + name.Trim().ToLowerInvariant(), out var text) || text.Split('.', 2) is not [var category, var entry]) return null;
        return ModelDb.GetByIdOrNull<T>(new ModelId(category, Slots.Move(entry, Shift)));
    }
}

// Im Mehrspieler bekommt jeder Spieler einen eigenen Block von Plätzen. Platz 5 des einen
// und Platz 5 des anderen sind so verschiedene Karten, und jedes Spiel kennt beide.
static class Session
{
    const int Limit = 400_000; // mehr nimmt auch Steam in einem Stück nicht an

    static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };
    static readonly Dictionary<ulong, byte[]> Known = new();
    static readonly Collection?[] Seats = new Collection?[Slots.Seats];
    static List<ulong> _order = new();

    // Läuft gerade ein Mehrspieler-Run (oder wird er gestartet)?
    public static bool Multi { get; private set; }

    static readonly Collection Nothing = new();
    static Collection Of(ulong player)
    {
        var seat = _order.IndexOf(player);
        return seat >= 0 && seat < Seats.Length ? Seats[seat] ?? Nothing : Nothing;
    }

    public static IReadOnlyList<CardDef> Cards(ulong player) => Multi ? Of(player).Cards : Store.Cards;
    public static IReadOnlyList<RelicDef> Relics(ulong player) => Multi ? Of(player).Relics : Store.Relics;

    public static CardDef? Card(int slot) => slot <= Slots.Max ? Store.CardShelf.Get(slot)
        : Seats[(slot - 1) / Slots.Max - 1]?.Cards.FirstOrDefault(d => d.Slot == slot);
    public static RelicDef? Relic(int slot) => slot <= Slots.Max ? Store.RelicShelf.Get(slot)
        : Seats[(slot - 1) / Slots.Max - 1]?.Relics.FirstOrDefault(d => d.Slot == slot);

    public static IEnumerable<Def> Guests => Seats.OfType<Collection>().SelectMany(c => c.Cards.Cast<Def>().Concat(c.Relics));

    // Für die Card Blacklist: aus "CUSTOM_CARD_005" eines Spielers wird sein Platz im Run
    public static string Translate(ulong player, string key)
    {
        var seat = Multi ? _order.IndexOf(player) : -1;
        return seat < 0 || seat >= Seats.Length ? key : Slots.Move(key, (seat + 1) * Slots.Max);
    }

    public static void Leave() => Multi = false;

    // Alle Mitspieler stehen fest: Plätze verteilen. Die Reihenfolge ist überall dieselbe.
    public static void Begin(IEnumerable<ulong> players)
    {
        _order = players.Distinct().OrderBy(p => p).ToList();
        Multi = true;
        for (var seat = 0; seat < Seats.Length; seat++)
        {
            var before = Seats[seat];
            Seats[seat] = seat < _order.Count ? Unpack(_order[seat], (seat + 1) * Slots.Max) : null;
            foreach (var slot in (before?.Cards ?? new()).Concat(Seats[seat]?.Cards ?? new()).Select(d => d.Slot).Distinct())
                Slots.Rebuild(slot);
        }
        foreach (var slot in Guests.OfType<CardDef>().Where(d => d.Script.Contains('"')).Select(d => d.Slot).ToList()) Slots.Rebuild(slot);
        Store.WriteTexts();
        GD.Print("[CardCreator] Mehrspieler: " + string.Join(", ", _order.Select((p, i) =>
            $"Spieler {i + 1}: {Cards(p).Count} Karten, {Relics(p).Count} Relikte")));
    }

    // Nicht mehr entpacken, als eine echte Sammlung je braucht
    public static byte[] Unzip(byte[] data, int limit)
    {
        using var zip = new BrotliStream(new MemoryStream(data), CompressionMode.Decompress);
        var plain = new MemoryStream();
        var buffer = new byte[81920];
        for (int n; (n = zip.Read(buffer)) > 0;)
        {
            plain.Write(buffer, 0, n);
            if (plain.Length > limit) throw new InvalidDataException("Sammlung zu groß");
        }
        return plain.ToArray();
    }

    static Collection? Unpack(ulong player, int shift)
    {
        if (!Known.TryGetValue(player, out var data)) { Mod.Error($"Keine Sammlung von Spieler {player}"); return null; }
        try
        {
            var result = JsonSerializer.Deserialize<Collection>(Unzip(data, 20_000_000), Json) ?? new();
            result.Shift = shift;
            result.Cards = result.Cards.Where(d => d.Slot >= 1 && d.Slot <= Slots.Max).DistinctBy(d => d.Slot).ToList();
            result.Relics = result.Relics.Where(d => d.Slot >= 1 && d.Slot <= Slots.Max).DistinctBy(d => d.Slot).ToList();
            foreach (var def in result.Cards.Cast<Def>().Concat(result.Relics))
            {
                def.Home = result;
                // Nie fremde Dateinamen benutzen, auch nicht die eigenen Bilder über einen fremden Eintrag
                if (player != _net?.NetId) def.Image = def.Image == "" ? "" : Guest(player, def.Image);
                def.Slot += shift;
            }
            return result;
        }
        catch (Exception e) { Mod.Error(e); return null; }
    }

    // ---------- Die eigene Sammlung verpacken ----------

    static byte[] Pack()
    {
        var mine = new Collection { Cards = Store.Cards.ToList(), Relics = Store.Relics.ToList() };
        byte[] Zip()
        {
            var target = new MemoryStream();
            using (var zip = new BrotliStream(target, CompressionLevel.Optimal)) zip.Write(JsonSerializer.SerializeToUtf8Bytes(mine, Json));
            return target.ToArray();
        }
        Script.Used = mine.Names;
        try { foreach (var d in mine.Cards.Cast<Def>().Concat(mine.Relics)) { d.Reparse(); _ = d.Parsed; } }
        finally { Script.Used = null; }
        var text = string.Join("\n", mine.Cards.Cast<Def>().Concat(mine.Relics).Select(d => Script.Normalize(d.Script).ToLowerInvariant()));
        foreach (var (name, power) in Script.PowerNames) if (text.Contains(name)) mine.Powers.TryAdd(name, power.Id.Entry);
        var data = Zip();
        if (data.Length <= Limit) return data;
        Mod.Error("Die eigene Sammlung ist zu groß für den Mehrspieler");
        (mine.Cards, mine.Relics) = (new(), new());
        return Zip();
    }

    // ---------- Austausch ----------

    static INetGameService? _net;
    static readonly Queue<(ulong? To, PictureMessage Message)> Outbox = new();
    static ulong _nextPicture;

    public static void Listen(INetGameService net)
    {
        net.RegisterMessageHandler<CollectionMessage>(OnCollection);
        net.RegisterMessageHandler<PictureMessage>(OnPicture);
    }

    // Wer neu in der Lobby ist, bringt seine Sammlung mit. Kurz vor "Bereit" kommt sie noch einmal,
    // und weil der Weg über den Host die Reihenfolge einhält, haben beim Start alle alles.
    public static void Share(INetGameService net, bool pictures)
    {
        if (net.Type is not (NetGameType.Host or NetGameType.Client)) return;
        try
        {
            Use(net);
            Known[net.NetId] = Pack();
            net.SendMessage(new CollectionMessage { PlayerId = net.NetId, Data = Known[net.NetId] });
            if (pictures) SendPictures(null, net.NetId, Store.Cards.Cast<Def>().Concat(Store.Relics), own: true);
        }
        catch (Exception e) { Mod.Error(e); }
    }

    // Der Host gibt Neuen alles weiter, was er von den anderen schon hat
    public static void Forward(INetGameService net, ulong to, IEnumerable<ulong> players)
    {
        if (net.Type != NetGameType.Host || to == net.NetId) return;
        try
        {
            Use(net);
            Known[net.NetId] = Pack();
            foreach (var player in players.Where(p => p != to))
            {
                if (!Known.TryGetValue(player, out var data)) continue;
                net.SendMessage(new CollectionMessage { PlayerId = player, Data = data }, to);
                if (player == net.NetId) SendPictures(to, player, Store.Cards.Cast<Def>().Concat(Store.Relics), own: true);
                else if (Unpack(player, 0) is { } other) SendPictures(to, player, other.Cards.Cast<Def>().Concat(other.Relics), own: false);
            }
        }
        catch (Exception e) { Mod.Error(e); }
    }

    // Geladener Run, bei dem jemand fehlt: der Host kennt dessen Sammlung noch vom letzten Mal
    public static void ShareMissing(INetGameService net, IEnumerable<ulong> players, IEnumerable<ulong> present)
    {
        if (net.Type != NetGameType.Host) return;
        foreach (var player in players.Except(present))
        {
            if (!Known.ContainsKey(player) && Remembered().TryGetValue(player, out var old)) Known[player] = old;
            if (Known.TryGetValue(player, out var data)) net.SendMessage(new CollectionMessage { PlayerId = player, Data = data });
        }
    }

    static void Use(INetGameService net)
    {
        if (ReferenceEquals(_net, net)) return;
        _net = net;
        Outbox.Clear();
    }

    // Nur der Spieler selbst oder der Host darf etwas über einen Spieler sagen
    static bool Trusted(ulong player, ulong sender) => player == sender
        || _net is NetClientGameService client && sender == client.HostNetId && player != client.NetId;

    static void OnCollection(CollectionMessage message, ulong sender)
    {
        if (!Trusted(message.PlayerId, sender) || message.Data.Length is 0 or > Limit) return;
        Known[message.PlayerId] = message.Data;
    }

    // ---------- Merken, falls der Run später ohne jemanden weitergeht ----------

    static string MemoryPath => Path.Combine(Store.Folder, "multiplayer.json");

    static Dictionary<ulong, byte[]> Remembered()
    {
        try { return File.Exists(MemoryPath) ? JsonSerializer.Deserialize<Dictionary<ulong, byte[]>>(File.ReadAllText(MemoryPath)) ?? new() : new(); }
        catch (Exception e) { Mod.Error(e); return new(); }
    }

    public static void Remember()
    {
        try
        {
            File.WriteAllText(MemoryPath, JsonSerializer.Serialize(Known.Where(k => _order.Contains(k.Key)).ToDictionary(k => k.Key, k => k.Value)));
        }
        catch (Exception e) { Mod.Error(e); }
    }

    // ---------- Bilder ----------

    const int PictureLimit = 200_000;
    static string GuestFolder => Path.Combine(Store.Folder, "guests");

    static string Guest(ulong player, string image) => "guests/"
        + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(player + "|" + image)))[..32].ToLowerInvariant() + ".webp";

    static void SendPictures(ulong? to, ulong player, IEnumerable<Def> defs, bool own)
    {
        foreach (var def in defs.Where(d => d.Image != ""))
            Outbox.Enqueue((to, new PictureMessage { PlayerId = player, Name = own ? Guest(player, def.Image) : def.Image, Source = def.Image, Relic = def is RelicDef }));
    }

    // Bilder sind nur Schmuck und groß, darum gehen sie nach und nach auf die Reise
    public static void Tick()
    {
        if (Outbox.Count == 0 || Time.GetTicksMsec() < _nextPicture) return;
        _nextPicture = Time.GetTicksMsec() + 150;
        var (to, message) = Outbox.Dequeue();
        try
        {
            if (_net is not { IsConnected: true }) { Outbox.Clear(); return; }
            var path = Path.Combine(Store.Folder, message.Source);
            if (!File.Exists(path)) return;
            if (message.Source.StartsWith("guests/")) message.Data = File.ReadAllBytes(path);
            else
            {
                if (Pictures.Read(path) is not { } image) return;
                if (message.Relic) image.Resize(256, 256, Image.Interpolation.Lanczos);
                else image.Resize(600, 456, Image.Interpolation.Lanczos);
                message.Data = image.SaveWebpToBuffer(true, 0.85f);
            }
            if (message.Data.Length is 0 or > PictureLimit) return;
            if (to is { } peer) { if (_net is not NetHostGameService host || host.ConnectedPeers.Any(p => p.peerId == peer)) _net.SendMessage(message, peer); }
            else _net.SendMessage(message);
        }
        catch (Exception e) { Mod.Error(e); }
    }

    static void OnPicture(PictureMessage message, ulong sender)
    {
        if (!Trusted(message.PlayerId, sender) || message.Data.Length is 0 or > PictureLimit) return;
        // Der Name entsteht aus einem Fingerabdruck, etwas anderes wird nicht geschrieben
        if (!System.Text.RegularExpressions.Regex.IsMatch(message.Name, @"\Aguests/[0-9a-f]{32}\.webp\z")) return;
        try
        {
            Directory.CreateDirectory(GuestFolder);
            var path = Path.Combine(Store.Folder, message.Name);
            if (!File.Exists(path)) File.WriteAllBytes(path, message.Data);
            else File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch (Exception e) { Mod.Error(e); }
    }

    // Bilder früherer Mitspieler nicht ewig aufheben
    public static void Tidy()
    {
        try
        {
            if (!Directory.Exists(GuestFolder)) return;
            foreach (var file in new DirectoryInfo(GuestFolder).GetFiles("*.webp").OrderByDescending(f => f.LastWriteTimeUtc).Skip(600)) file.Delete();
        }
        catch (Exception e) { Mod.Error(e); }
    }
}

public struct CollectionMessage : INetMessage
{
    public ulong PlayerId;
    public byte[] Data;

    public bool ShouldBroadcast => true;
    public bool ShouldBuffer => false;
    public NetTransferMode Mode => NetTransferMode.Reliable;
    public LogLevel LogLevel => LogLevel.Debug;

    public void Serialize(PacketWriter writer)
    {
        writer.WriteULong(PlayerId);
        writer.WriteInt(Data.Length);
        writer.WriteBytes(Data, Data.Length);
    }

    public void Deserialize(PacketReader reader)
    {
        PlayerId = reader.ReadULong();
        Data = Bytes(reader);
    }

    internal static byte[] Bytes(PacketReader reader)
    {
        var length = reader.ReadInt();
        if (length < 0 || length > reader.Buffer.Length) return Array.Empty<byte>();
        var data = new byte[length];
        reader.ReadBytes(data, length);
        return data;
    }
}

public struct PictureMessage : INetMessage
{
    public ulong PlayerId;
    public string Name;
    public byte[] Data;
    internal string Source; // nur beim Absender
    internal bool Relic;

    public bool ShouldBroadcast => true;
    public bool ShouldBuffer => false;
    public NetTransferMode Mode => NetTransferMode.Reliable;
    public LogLevel LogLevel => LogLevel.Debug;
    public override string ToString() => $"PictureMessage {Name} {Data?.Length}";

    public void Serialize(PacketWriter writer)
    {
        writer.WriteULong(PlayerId);
        writer.WriteString(Name);
        writer.WriteInt(Data.Length);
        writer.WriteBytes(Data, Data.Length);
    }

    public void Deserialize(PacketReader reader)
    {
        PlayerId = reader.ReadULong();
        Name = reader.ReadString();
        Data = CollectionMessage.Bytes(reader);
    }
}

// ---------- Wann was passiert ----------

[HarmonyPatch]
static class ListenPatch
{
    static IEnumerable<System.Reflection.MethodBase> TargetMethods() => new System.Reflection.MethodBase[]
    {
        AccessTools.Constructor(typeof(NetHostGameService), new[] { typeof(PeerVersionInfo) }),
        AccessTools.Constructor(typeof(NetClientGameService), new[] { typeof(PeerVersionInfo) })
    };
    static void Postfix(INetGameService __instance) => Session.Listen(__instance);
}

[HarmonyPatch(typeof(StartRunLobby))]
static class NewLobbyPatch
{
    [HarmonyPatch(nameof(StartRunLobby.InitializeFromMessage)), HarmonyPostfix]
    static void Joined(StartRunLobby __instance) => Session.Share(__instance.NetService, pictures: true);

    [HarmonyPatch("HandleClientLobbyJoinRequestMessage"), HarmonyPostfix]
    static void Welcome(StartRunLobby __instance, ulong __1)
    {
        if (__instance.Players.Any(p => p.id == __1)) Session.Forward(__instance.NetService, __1, __instance.Players.Select(p => p.id).ToList());
    }

    [HarmonyPatch(nameof(StartRunLobby.SetReady)), HarmonyPrefix]
    static void Ready(StartRunLobby __instance, bool __0) { if (__0) Session.Share(__instance.NetService, pictures: false); }

    [HarmonyPatch("BeginRunLocally"), HarmonyPrefix]
    static void Begin(StartRunLobby __instance)
    {
        if (__instance.NetService.Type is not (NetGameType.Host or NetGameType.Client)) { Session.Leave(); return; }
        Session.Begin(__instance.Players.Select(p => p.id));
        Session.Remember();
    }
}

[HarmonyPatch(typeof(LoadRunLobby))]
static class LoadLobbyPatch
{
    [HarmonyPatch(MethodType.Constructor, typeof(INetGameService), typeof(ILoadRunLobbyListener), typeof(ClientLoadJoinResponseMessage)), HarmonyPostfix]
    static void Joined(LoadRunLobby __instance) => Session.Share(__instance.NetService, pictures: true);

    [HarmonyPatch("HandleClientLoadJoinRequestMessage"), HarmonyPostfix]
    static void Welcome(LoadRunLobby __instance, ulong __1)
    {
        if (__instance.Players.Any(p => p.id == __1)) Session.Forward(__instance.NetService, __1, __instance.Players.Select(p => p.id).ToList());
    }

    [HarmonyPatch(nameof(LoadRunLobby.SetReady)), HarmonyPrefix]
    static void Ready(LoadRunLobby __instance, bool __0) { if (__0) Session.Share(__instance.NetService, pictures: false); }

    [HarmonyPatch("BeginRunLocally"), HarmonyPrefix]
    static void Begin(LoadRunLobby __instance)
    {
        if (__instance.NetService.Type is not (NetGameType.Host or NetGameType.Client)) { Session.Leave(); return; }
        Session.Begin(__instance.Run.Players.Select(p => p.NetId));
        Session.Remember();
    }

    [HarmonyPatch("TryBeginRunForAllPlayers"), HarmonyPrefix]
    static void Missing(LoadRunLobby __instance) =>
        Session.ShareMissing(__instance.NetService, __instance.Run.Players.Select(p => p.NetId), __instance.Players.Select(p => p.id));
}

[HarmonyPatch]
static class SingleplayerPatch
{
    static IEnumerable<System.Reflection.MethodBase> TargetMethods() => new System.Reflection.MethodBase[]
    {
        AccessTools.Method(typeof(NGame), nameof(NGame.StartNewSingleplayerRun)),
        AccessTools.Method(typeof(RunManager), nameof(RunManager.SetUpNewSingleplayer)),
        AccessTools.Method(typeof(RunManager), nameof(RunManager.SetUpSavedSingleplayer))
    };
    static void Prefix() => Session.Leave();
}
