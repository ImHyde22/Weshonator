// Weshonator 3000 – SoulLink: two players' runs linked through public MQTT relays (EMQX, HiveMQ, Mosquitto – all at
// once, for redundancy). Everything is end-to-end encrypted with a key that only exists in the invite code; the relays
// see random bytes on a hashed topic. Each player keeps their side as a retained message, so whoever comes online gets
// the other's latest state even when they're offline – and every PC keeps its own copy too.
// Runs in the tray (always on); the game window and the app read the files it writes.
// Built with app_launcher.cs (C# 5, .NET Framework 4).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

class LinkInfo
{
    public string Run, Room, Secret, Slot, Name;               // Room/Secret: hex; Slot "p1" / "p2"
    public long Attempt, Seen;
    public string RoomId, Kind;
    public bool Gone;                                           // a room's run that was deleted: the slot stays (empty) until both runs are gone                                 // made from a Friends room (its id); Kind of the latest attempt: "restart" / "new"                                  // the attempt both play (stamp of its restart); the newest partner restart already answered
    public string Code { get { return SoulLink.MakeCode(Room, Secret); } }
}

static class SoulLink
{
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
    static readonly string[][] Relays = { new[] { "broker.emqx.io", "8883" }, new[] { "broker.hivemq.com", "8883" }, new[] { "test.mosquitto.org", "8886" } };
    static readonly object Lock = new object();
    static List<LinkInfo> links = new List<LinkInfo>();
    static readonly List<MqttClient> clients = new List<MqttClient>();
    static readonly Dictionary<string, long> lastStamp = new Dictionary<string, long>();      // topic -> newest "at" seen
    static readonly Dictionary<string, string> lastSent = new Dictionary<string, string>();   // run -> state json last published
    static Timer timer;
    static readonly Dictionary<string, string[]> runMeta = new Dictionary<string, string[]>();     // run -> library game, name
    static string FileLinks { get { return Path.Combine(Paths.Home, "soullink.json"); } }
    public static string Folder { get { return Path.Combine(Paths.Home, "nuzlocke"); } }

    // ---------------------------------------------------------------- invite codes: WESH-XXXXX-… (room id 8 bytes + key 16 bytes)
    const string B32 = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";                       // no I, O, 0, 1
    public static string MakeCode(string roomHex, string secretHex)
    {
        byte[] b = Hex(roomHex + secretHex);
        StringBuilder s = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (byte x in b) { buffer = (buffer << 8) | x; bits += 8; while (bits >= 5) { s.Append(B32[(buffer >> (bits - 5)) & 31]); bits -= 5; } }
        if (bits > 0) s.Append(B32[(buffer << (5 - bits)) & 31]);
        string raw = s.ToString(), out_ = "WESH";
        for (int i = 0; i < raw.Length; i += 5) out_ += "-" + raw.Substring(i, Math.Min(5, raw.Length - i));
        return out_;
    }
    public static bool ParseCode(string code, out string room, out string secret)
    {
        room = secret = null;
        string c = (code ?? "").ToUpperInvariant().Replace("WESH", "").Replace("-", "").Replace(" ", "").Trim();
        List<byte> b = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (char ch in c)
        {
            int v = B32.IndexOf(ch);
            if (v < 0) return false;
            buffer = (buffer << 5) | v; bits += 5;
            if (bits >= 8) { b.Add((byte)((buffer >> (bits - 8)) & 0xFF)); bits -= 8; }
        }
        if (b.Count < 24) return false;
        room = ToHex(b.Take(8).ToArray()); secret = ToHex(b.Skip(8).Take(16).ToArray());
        return true;
    }

    // ---------------------------------------------------------------- encryption: AES-256-CBC + HMAC-SHA256 (encrypt-then-MAC)
    static byte[] Key(string secret, string what) { using (SHA256 h = SHA256.Create()) return h.ComputeHash(Encoding.UTF8.GetBytes(what + ":" + secret)); }
    public static byte[] Seal(string secret, string json)
    {
        using (Aes aes = new AesManaged { Key = Key(secret, "enc"), Mode = CipherMode.CBC, Padding = PaddingMode.PKCS7 })
        {
            aes.GenerateIV();
            byte[] plain = Encoding.UTF8.GetBytes(json), ct;
            using (ICryptoTransform e = aes.CreateEncryptor()) ct = e.TransformFinalBlock(plain, 0, plain.Length);
            byte[] body = aes.IV.Concat(ct).ToArray();
            using (HMACSHA256 mac = new HMACSHA256(Key(secret, "mac"))) return body.Concat(mac.ComputeHash(body)).ToArray();
        }
    }
    public static string Open(string secret, byte[] data)
    {
        if (data == null || data.Length < 16 + 16 + 32) return null;
        byte[] body = data.Take(data.Length - 32).ToArray(), tag = data.Skip(data.Length - 32).ToArray();
        using (HMACSHA256 mac = new HMACSHA256(Key(secret, "mac")))
        {
            byte[] want = mac.ComputeHash(body);
            int diff = 0; for (int i = 0; i < 32; i++) diff |= want[i] ^ tag[i];
            if (diff != 0) return null;                         // not ours / tampered
        }
        using (Aes aes = new AesManaged { Key = Key(secret, "enc"), IV = body.Take(16).ToArray(), Mode = CipherMode.CBC, Padding = PaddingMode.PKCS7 })
        using (ICryptoTransform d = aes.CreateDecryptor())
            return Encoding.UTF8.GetString(d.TransformFinalBlock(body, 16, body.Length - 16));
    }

    public static string RoomTopic(string roomHex) { return Topic(new LinkInfo { Room = roomHex }); }
    static string Topic(LinkInfo l)
    {   // the room id never appears on the relay: only a hash of it
        using (SHA256 h = SHA256.Create()) return "weshonator/v1/" + ToHex(h.ComputeHash(Hex(l.Room))).Substring(0, 32);
    }

    // ---------------------------------------------------------------- links (persisted)
    public static List<LinkInfo> Links { get { lock (Lock) return links.ToList(); } }
    static void SaveLinks() { try { File.WriteAllText(FileLinks, Json.Serialize(links)); } catch (Exception e) { Log.Write("soullink save: " + e.Message); } }
    public static LinkInfo LinkFor(string run) { lock (Lock) return links.FirstOrDefault(l => l.Run == run); }

    public static LinkInfo Create(string run, string name)
    {
        byte[] room = new byte[8], secret = new byte[16];
        using (RandomNumberGenerator r = RandomNumberGenerator.Create()) { r.GetBytes(room); r.GetBytes(secret); }
        return Add(new LinkInfo { Run = run, Room = ToHex(room), Secret = ToHex(secret), Slot = "p1", Name = Clean(name, "Player 1") });
    }
    public static LinkInfo Join(string run, string code, string name)
    {
        string room, secret;
        if (!ParseCode(code, out room, out secret)) throw new InvalidDataException("That isn't a Weshonator invite code.");
        return Add(new LinkInfo { Run = run, Room = room, Secret = secret, Slot = "p2", Name = Clean(name, "Player 2") });
    }
    // a restart: the link moves on to the new attempt (same room, same partner). attempt: my own restart's stamp, or the
    // partner's one when I follow them (then nobody gets asked again). The partner's last state stays until theirs arrives.
    public static void MoveLink(string from, string to, long attempt)
    {
        LinkInfo l;
        lock (Lock)
        {
            l = links.FirstOrDefault(x => x.Run == from);
            if (l == null) return;
            links.RemoveAll(x => x.Run == to);
            l.Run = to; l.Attempt = attempt; l.Seen = Math.Max(l.Seen, attempt); l.Kind = "restart";
            pending.Remove(from); pending.Remove(to);
            lastSent.Remove(from);
            SaveLinks();
        }
        try { if (File.Exists(PartnerFile(from)) && !File.Exists(PartnerFile(to))) File.Move(PartnerFile(from), PartnerFile(to)); } catch { }
        Log.Write("soullink: " + from + " -> " + to + " (attempt " + attempt + ")");
        Tick();
    }
    // the partner started a new attempt that I haven't answered: run -> (their name, their attempt)
    static readonly Dictionary<string, KeyValuePair<string, long>> pending = new Dictionary<string, KeyValuePair<string, long>>();
    static readonly Dictionary<string, Dictionary<string, object>> pendingInfo = new Dictionary<string, Dictionary<string, object>>();
    public static List<object> Pending()
    {
        lock (Lock) return pending.Select(p =>
        {
            Dictionary<string, object> d = new Dictionary<string, object> { { "run", p.Key }, { "name", p.Value.Key }, { "attempt", p.Value.Value } };
            Dictionary<string, object> x; LinkInfo l = links.FirstOrDefault(k => k.Run == p.Key);
            if (pendingInfo.TryGetValue(p.Key, out x)) foreach (var kv in x) d[kv.Key] = kv.Value;
            if (l != null && l.RoomId != null) d["room"] = l.RoomId;
            return (object)d;
        }).ToList();
    }
    public static long PendingAttempt(string run) { lock (Lock) { KeyValuePair<string, long> p; return pending.TryGetValue(run, out p) ? p.Value : 0; } }
    public static void Dismiss(string run)
    {
        lock (Lock)
        {
            KeyValuePair<string, long> p;
            LinkInfo l = links.FirstOrDefault(x => x.Run == run);
            if (l != null && pending.TryGetValue(run, out p)) { l.Seen = Math.Max(l.Seen, p.Value); SaveLinks(); }
            pending.Remove(run);
        }
    }
    // a run linked through a room (no code needed): the room's key, my fixed slot; the room's previous run lets go
    public static void LinkRoom(string run, string roomId, string roomSecret, string slot, string name, long follow)
    {
        long now = Now();
        LinkInfo l = new LinkInfo { Run = run, Room = roomId, Secret = roomSecret, Slot = slot, Name = Clean(name, slot == "p1" ? "Player 1" : "Player 2"),
                                    RoomId = roomId, Kind = "new", Attempt = follow > 0 ? follow : now, Seen = follow > 0 ? follow : now };
        lock (Lock)
        {   // the room's previous run lets go – and so do its open questions ("they restarted…")
            foreach (LinkInfo x in links.Where(x => x.Room == roomId || x.Run == run)) { pending.Remove(x.Run); pendingInfo.Remove(x.Run); }
            links.RemoveAll(x => x.Room == roomId || x.Run == run); pending.Remove(run);
        }
        Add(l);
    }
    public static LinkInfo RoomLink(string roomId) { lock (Lock) return links.FirstOrDefault(l => l.RoomId == roomId); }
    public static void Leave(string run)
    {
        lock (Lock) { links.RemoveAll(l => l.Run == run); SaveLinks(); }
        try { File.Delete(PartnerFile(run)); } catch { }
    }
    // a run was deleted: in a room its slot stays, empty, so the partner sees it's gone (and can still be followed / rebuilt);
    // outside a room the link just ends. When the partner's run is gone too, the room's run is cleared for both.
    public static void RunDeleted(string run)
    {
        LinkInfo l = LinkFor(run);
        if (l == null) return;
        if (l.RoomId == null) { Leave(run); return; }
        lock (Lock) { l.Gone = true; pending.Remove(run); pendingInfo.Remove(run); lastSent.Remove(run); SaveLinks(); }
        Log.Write("room " + l.RoomId + ": my run " + run + " deleted – slot empty");
        bool theirsGone = true;
        try
        {
            if (File.Exists(PartnerFile(run)))
            {
                Dictionary<string, object> st = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(PartnerFile(run)));
                theirsGone = st.ContainsKey("gone") && st["gone"] is bool && (bool)st["gone"];
            }
        }
        catch { }
        if (theirsGone) ClearRoom(l); else Tick();
    }
    // both runs of a room are deleted: remove every retained state / plan there, so the room starts empty
    static void ClearRoom(LinkInfo l)
    {
        string t = Topic(l);
        foreach (string slot in new[] { "p1", "p2" })
            foreach (string what in new[] { "state", "plan" }) PublishAll(t + "/" + slot + "/" + what, new byte[0], true);
        Log.Write("room " + l.RoomId + ": both runs deleted – room cleared");
        string roomId = l.RoomId;
        Leave(l.Run);
        Friends.RoomCleared(roomId);
    }
    public static bool IsGone(string run) { LinkInfo l = LinkFor(run); return l != null && l.Gone; }

    static LinkInfo Add(LinkInfo l)
    {
        lock (Lock) { links.RemoveAll(x => x.Run == l.Run); links.Add(l); SaveLinks(); }
        foreach (MqttClient c in clients) c.Subscribe(Topic(l) + "/#");
        lock (Lock) lastSent.Remove(l.Run);
        Tick();
        return l;
    }
    static string Clean(string s, string fallback) { s = (s ?? "").Trim(); return s.Length == 0 ? fallback : s.Length > 20 ? s.Substring(0, 20) : s; }

    public static string RunFile(string run) { return Path.Combine(Folder, run + ".json"); }
    public static string LiveFile(string run) { return Path.Combine(Folder, run + ".live.json"); }
    public static string PartnerFile(string run) { return Path.Combine(Folder, run + ".partner.json"); }

    // ---------------------------------------------------------------- start: connect to every relay, publish / receive
    public static void Start()
    {
        try { if (File.Exists(FileLinks)) links = Json.Deserialize<List<LinkInfo>>(File.ReadAllText(FileLinks)) ?? new List<LinkInfo>(); }
        catch (Exception e) { Log.Write("soullink links unreadable: " + e.Message); }
        string id = "wesh-" + Guid.NewGuid().ToString("N").Substring(0, 12);
        foreach (string[] r in Relays)
        {
            MqttClient c = new MqttClient(r[0], int.Parse(r[1]), id);
            c.OnMessage = Received;
            c.OnConnected = () => { lock (Lock) lastSent.Clear(); Tick(); Friends.Resend(); };
            foreach (LinkInfo l in Links) c.Subscribe(Topic(l) + "/#");
            clients.Add(c);
            c.Start();
        }
        timer = new Timer(delegate { Tick(); Friends.Tick(); }, null, 3000, 3000);
        Friends.Start();
    }
    public static void Stop() { foreach (MqttClient c in clients) c.Stop(); }
    // for Friends: the same relays (publish on all; subscribe on all, also later)
    public static int PublishAll(string topic, byte[] payload, bool retain) { return clients.Count(c => c.Publish(topic, payload, retain)); }
    public static void SubscribeAll(string filter) { foreach (MqttClient c in clients) c.Subscribe(filter); }
    public static int RelaysUp { get { return clients.Count(c => c.Connected); } }

    // every few seconds: publish my side of each linked run when it changed (and at least every 5 minutes, so the
    // relays keep a fresh retained copy and the partner sees "last online")
    static void Tick()
    {
        foreach (LinkInfo l in Links)
        {
            try
            {
                string state = MyState(l);
                if (state == null) continue;
                string prev; bool same;
                lock (Lock) same = lastSent.TryGetValue(l.Run, out prev) && prev == state;
                long now = Now();
                long last; lock (Lock) lastStamp.TryGetValue("sent:" + l.Run, out last);
                if (same && now - last < 5 * 60 * 1000) continue;
                Dictionary<string, object> msg = Json.Deserialize<Dictionary<string, object>>(state);
                msg["at"] = now;
                byte[] sealed_ = Seal(l.Secret, Json.Serialize(msg));
                int ok = clients.Count(c => c.Publish(Topic(l) + "/" + l.Slot + "/state", sealed_, true));
                if (ok > 0) lock (Lock) { lastSent[l.Run] = state; lastStamp["sent:" + l.Run] = now; }
            }
            catch (Exception e) { Log.Write("soullink publish: " + e.Message); }
        }
    }

    // my side: name, game, my picks per route (from the run file), team and place (from the game window's live file)
    static string MyState(LinkInfo l)
    {
        Dictionary<string, object> s = new Dictionary<string, object> { { "name", l.Name }, { "slot", l.Slot }, { "attempt", l.Attempt }, { "kind", l.Kind ?? "restart" } };
        if (l.Gone) { s["gone"] = true; return Json.Serialize(s); }   // my run in the room was deleted: an empty slot
        string[] meta;
        lock (Lock) runMeta.TryGetValue(l.Run, out meta);
        if (meta == null)
            try { meta = Watcher.RunMeta(l.Run) ?? new string[2]; lock (Lock) runMeta[l.Run] = meta; } catch { }
        if (meta != null) { s["lib"] = meta[0]; s["runName"] = meta[1]; }
        if (File.Exists(RunFile(l.Run)))
        {
            Dictionary<string, object> run = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(RunFile(l.Run)));
            s["game"] = run.ContainsKey("Game") ? run["Game"] : null;
            List<object> picks = new List<object>();
            foreach (Dictionary<string, object> e in (System.Collections.ArrayList)run["Encounters"])
            {
                System.Collections.ArrayList ps = e["Picks"] as System.Collections.ArrayList;
                Dictionary<string, object> mine = ps != null && ps.Count > 0 ? ps[0] as Dictionary<string, object> : null;
                if (mine == null) continue;
                Dictionary<string, object> x = PickState(mine);
                x["place"] = e["Place"]; x["name"] = e["Name"];
                picks.Add(x);
            }
            s["picks"] = picks;                                 // one per route (older versions read only these)
            List<object> extras = new List<object>();
            object ex;
            if (run.TryGetValue("Extras", out ex) && ex is System.Collections.ArrayList)
                foreach (Dictionary<string, object> p in (System.Collections.ArrayList)ex) extras.Add(PickState(p));
            s["extras"] = extras;                               // dupes, gifts on a used route, added by hand
            foreach (string k in new[] { "Links", "Beaten", "Started" }) if (run.ContainsKey(k)) s[k.ToLowerInvariant()] = run[k];
        }
        if (File.Exists(LiveFile(l.Run)))
        {
            Dictionary<string, object> live = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(LiveFile(l.Run)));
            foreach (string k in new[] { "place", "placeId", "team", "inBattle" }) if (live.ContainsKey(k)) s[k] = live[k];
            object at; long t = live.TryGetValue("at", out at) ? Convert.ToInt64(at) : 0;
            s["playing"] = Now() - t < 20000;                   // the game window writes it every few seconds while it runs
        }
        else s["playing"] = false;
        return Json.Serialize(s);
    }

    // a room's lobby: both sides of the run linked in it, in short (run, place, team, catches, deaths)
    public static Dictionary<string, object> Lobby(string run)
    {
        LinkInfo l = LinkFor(run);
        Dictionary<string, object> d = new Dictionary<string, object>();
        if (l == null) return d;
        try { string st = MyState(l); if (st != null) d["me"] = Short(Json.Deserialize<Dictionary<string, object>>(st)); } catch { }
        try { if (File.Exists(PartnerFile(run))) d["them"] = Short(Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(PartnerFile(run)))); } catch { }
        return d;
    }
    public static Dictionary<string, object> Short(Dictionary<string, object> s)
    {
        Dictionary<string, object> d = new Dictionary<string, object>();
        foreach (string k in new[] { "runName", "game", "attempt", "place", "playing", "inBattle", "at", "gone" }) if (s.ContainsKey(k)) d[k] = s[k];
        int caught = 0, dead = 0;
        foreach (string k in new[] { "picks", "extras" })
            if (s.ContainsKey(k) && s[k] is System.Collections.ArrayList)
                foreach (object o in (System.Collections.ArrayList)s[k])
                {
                    Dictionary<string, object> x = o as Dictionary<string, object>;
                    if (x == null) continue;
                    bool fled = x.ContainsKey("fled") && x["fled"] is bool && (bool)x["fled"];
                    if (!fled) caught++;
                    if (x.ContainsKey("dead") && x["dead"] is bool && (bool)x["dead"]) dead++;
                }
        d["caught"] = caught; d["dead"] = dead;
        List<object> team = new List<object>();
        if (s.ContainsKey("team") && s["team"] is System.Collections.ArrayList)
            foreach (object o in (System.Collections.ArrayList)s["team"])
            {
                Dictionary<string, object> m = o as Dictionary<string, object>;
                if (m == null) continue;
                Dictionary<string, object> t = new Dictionary<string, object>();
                foreach (string k in new[] { "species", "level", "hp", "maxHp", "egg", "nick" }) if (m.ContainsKey(k)) t[k] = m[k];
                team.Add(t);
            }
        d["team"] = team;
        return d;
    }

    static Dictionary<string, object> PickState(Dictionary<string, object> p)
    {
        Func<string, object> g = k => p.ContainsKey(k) ? p[k] : null;
        return new Dictionary<string, object> { { "id", g("Pid") }, { "place", g("Place") }, { "species", g("Species") }, { "nick", g("Nick") },
            { "level", g("Level") }, { "dead", g("Dead") }, { "fled", g("Fled") }, { "manual", g("Manual") } };
    }

    // ---------------------------------------------------------------- screen share: connection messages (WebRTC offer /
    // answer / network candidates) between the two pages, through the same encrypted relays. Not retained: only a
    // partner who is online right now gets them. Each relay may deliver a message, so they carry an id.
    class Sig { public long Seq, At; public string Data; }
    static readonly Dictionary<string, List<Sig>> sigs = new Dictionary<string, List<Sig>>();    // run -> received
    static readonly HashSet<string> sigSeen = new HashSet<string>();
    static long sigSeq;
    public static bool Signal(string run, string data)
    {
        LinkInfo l = LinkFor(run);
        if (l == null || data == null || data.Length > 64 * 1024) return false;
        byte[] id = new byte[8];
        using (RandomNumberGenerator r = RandomNumberGenerator.Create()) r.GetBytes(id);
        string msg = Json.Serialize(new Dictionary<string, object> { { "id", ToHex(id) }, { "at", Now() }, { "data", data } });
        byte[] sealed_ = Seal(l.Secret, msg);
        return clients.Count(c => c.Publish(Topic(l) + "/" + l.Slot + "/signal", sealed_, false)) > 0;
    }
    // what arrived after `after` (the page polls); messages older than a minute are dropped
    public static Dictionary<string, object> Signals(string run, long after)
    {
        lock (Lock)
        {
            List<Sig> l;
            if (!sigs.TryGetValue(run, out l)) l = new List<Sig>();
            long now = Now();
            l.RemoveAll(x => now - x.At > 60000);
            return new Dictionary<string, object> { { "seq", sigSeq }, { "list", l.Where(x => x.Seq > after).Select(x => (object)new Dictionary<string, object> { { "seq", x.Seq }, { "data", x.Data } }).ToList() } };
        }
    }
    static void ReceivedSignal(LinkInfo l, byte[] payload)
    {
        string json = Open(l.Secret, payload);
        if (json == null) return;
        Dictionary<string, object> m = Json.Deserialize<Dictionary<string, object>>(json);
        long at = m.ContainsKey("at") ? Convert.ToInt64(m["at"]) : 0;
        if (Math.Abs(Now() - at) > 60000) return;                 // stale (or a clock far off)
        lock (Lock)
        {
            string id = m["id"] as string;
            if (id == null || !sigSeen.Add(id)) return;
            if (sigSeen.Count > 5000) sigSeen.Clear();
            List<Sig> list;
            if (!sigs.TryGetValue(l.Run, out list)) sigs[l.Run] = list = new List<Sig>();
            list.Add(new Sig { Seq = ++sigSeq, At = Now(), Data = m["data"] as string });
            if (list.Count > 300) list.RemoveRange(0, list.Count - 300);
        }
    }

    // the partner's side arrives: newest wins (each relay may deliver it), written for the game window and the app
    static void Received(string topic, byte[] payload)
    {
        if (topic.StartsWith(Friends.InboxPrefix)) { Friends.Received(topic, payload); return; }
        if (topic.EndsWith("/plan")) { Friends.ReceivedPlan(topic, payload); return; }   // a room's run plan (friends.cs)
        foreach (LinkInfo l in Links)
        {
            string t = Topic(l);
            if (topic.StartsWith(t + "/") && !topic.StartsWith(t + "/" + l.Slot + "/") && topic.EndsWith("/signal")) { ReceivedSignal(l, payload); return; }
            if (!topic.StartsWith(t + "/") || topic.StartsWith(t + "/" + l.Slot + "/") || !topic.EndsWith("/state")) continue;
            if (payload == null || payload.Length == 0)
            {   // the room's run was cleared (both deleted): my empty slot goes too
                if (l.Gone && l.RoomId != null) { Log.Write("room " + l.RoomId + ": run cleared by the partner"); Leave(l.Run); }
                return;
            }
            string json = Open(l.Secret, payload);
            if (json == null) return;
            Dictionary<string, object> st = Json.Deserialize<Dictionary<string, object>>(json);
            if (l.Gone && st.ContainsKey("gone") && st["gone"] is bool && (bool)st["gone"]) { ClearRoom(l); return; }   // both deleted
            long at = st.ContainsKey("at") ? Convert.ToInt64(st["at"]) : 0;
            lock (Lock)
            {
                long prev;
                if (lastStamp.TryGetValue(topic, out prev) && prev >= at) return;
                lastStamp[topic] = at;
            }
            try
            {
                Directory.CreateDirectory(Folder);
                string f = PartnerFile(l.Run);
                File.WriteAllText(f + ".tmp", json); File.Copy(f + ".tmp", f, true); File.Delete(f + ".tmp");
            }
            catch (Exception e) { Log.Write("soullink partner file: " + e.Message); }
            long pa = 0;
            try { if (st.ContainsKey("attempt")) pa = Convert.ToInt64(st["attempt"]); } catch { }
            lock (Lock)
            {   // they restarted (newer than what I play and than what I already answered): ask me once
                if (pa > l.Attempt && pa > l.Seen)
                {
                    pending[l.Run] = new KeyValuePair<string, long>(st.ContainsKey("name") ? st["name"] as string : "Your partner", pa);
                    pendingInfo[l.Run] = new Dictionary<string, object> { { "kind", st.ContainsKey("kind") ? st["kind"] : "restart" },
                        { "lib", st.ContainsKey("lib") ? st["lib"] : null }, { "game", st.ContainsKey("game") ? st["game"] : null }, { "runName", st.ContainsKey("runName") ? st["runName"] : null } };
                }
                else pending.Remove(l.Run);
            }
            return;
        }
        Friends.RoomState(topic, payload);                      // a friends room I have no run in yet
    }

    public static Dictionary<string, object> Status(string run)
    {
        LinkInfo l = LinkFor(run);
        Dictionary<string, object> d = new Dictionary<string, object> { { "linked", l != null }, { "relays", RelaysUp } };
        if (l == null) return d;
        d["code"] = l.Code; d["name"] = l.Name; d["slot"] = l.Slot;
        try { if (File.Exists(PartnerFile(run))) d["partner"] = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(PartnerFile(run))); } catch { }
        object pa; long their = 0;
        try { if (d.ContainsKey("partner") && ((Dictionary<string, object>)d["partner"]).TryGetValue("attempt", out pa)) their = Convert.ToInt64(pa); } catch { }
        d["partnerBehind"] = l.Attempt > their;                // they haven't followed my restart yet (their old attempt shows)
        d["partnerAhead"] = their > l.Attempt;
        return d;
    }

    // testing: player A publishes a retained, encrypted state; later a fresh player B connects and must read it from
    // every relay. Cleans up afterwards (an empty retained message deletes it).
    public static string RelayTest()
    {
        StringBuilder r = new StringBuilder();
        byte[] room = new byte[8], secret = new byte[16];
        using (RandomNumberGenerator g = RandomNumberGenerator.Create()) { g.GetBytes(room); g.GetBytes(secret); }
        LinkInfo l = new LinkInfo { Room = ToHex(room), Secret = ToHex(secret) };
        string code = l.Code, pr, ps;
        r.AppendLine("code " + code + " parses back: " + (ParseCode(code, out pr, out ps) && pr == l.Room && ps == l.Secret));
        string topic = Topic(l) + "/p1/state";
        string json = "{\"name\":\"Tester\",\"picks\":[{\"place\":13,\"name\":\"Route 1\",\"species\":506,\"nick\":\"Lillipup\",\"level\":5,\"dead\":false}],\"at\":" + Now() + "}";
        byte[] sealed_ = Seal(l.Secret, json);
        foreach (string[] relay in Relays)
        {
            DateTime t0 = DateTime.UtcNow;
            MqttClient a = new MqttClient(relay[0], int.Parse(relay[1]), "wesh-test-a-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            a.Start();
            for (int i = 0; i < 100 && !a.Connected; i++) Thread.Sleep(100);
            if (!a.Connected) { r.AppendLine(relay[0] + ": could not connect"); a.Stop(); continue; }
            double connectMs = (DateTime.UtcNow - t0).TotalMilliseconds;
            a.Publish(topic, sealed_, true);
            Thread.Sleep(1500);
            a.Stop();                                           // A goes offline
            string got = null; DateTime t1 = DateTime.UtcNow; double recvMs = 0;
            MqttClient b = new MqttClient(relay[0], int.Parse(relay[1]), "wesh-test-b-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            b.OnMessage = (tp, p) => { if (tp == topic && got == null) { got = Open(l.Secret, p); recvMs = (DateTime.UtcNow - t1).TotalMilliseconds; } };
            b.Subscribe(Topic(l) + "/#");
            b.Start();
            for (int i = 0; i < 100 && got == null; i++) Thread.Sleep(100);
            b.Publish(topic, new byte[0], true);                // clean up the retained test message
            Thread.Sleep(500);
            b.Stop();
            r.AppendLine(relay[0] + ": connect " + (int)connectMs + " ms; partner got it after going offline: " +
                         (got == json ? "YES, decrypted, " + (int)recvMs + " ms" : got == null ? "NO" : "garbled"));
        }
        string wrong = Open(ToHex(new byte[16]), sealed_);
        r.AppendLine("wrong key opens it: " + (wrong != null));
        return r.ToString();
    }

    // testing: act as the partner (p2) of an invite code on one relay – read p1's state, publish a p2 state; or clean up
    public static string PartnerSim(string code, bool cleanup)
    {
        string room, secret;
        if (!ParseCode(code, out room, out secret)) return "bad code";
        LinkInfo l = new LinkInfo { Room = room, Secret = secret };
        string got = null;
        MqttClient c = new MqttClient(Relays[1][0], int.Parse(Relays[1][1]), "wesh-sim-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        c.OnMessage = (tp, p) => { if (tp == Topic(l) + "/p1/state" && p.Length > 0) got = Open(l.Secret, p); };
        c.Subscribe(Topic(l) + "/#");
        c.Start();
        for (int i = 0; i < 100 && (got == null || !c.Connected); i++) Thread.Sleep(100);
        string r = "p1 state seen: " + (got ?? "none");
        if (cleanup)
            foreach (string[] relay in Relays)
            {   // an empty retained message deletes the stored one, on every relay
                MqttClient x = new MqttClient(relay[0], int.Parse(relay[1]), "wesh-clean-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                x.Start();
                for (int i = 0; i < 80 && !x.Connected; i++) Thread.Sleep(100);
                x.Publish(Topic(l) + "/p1/state", new byte[0], true); x.Publish(Topic(l) + "/p2/state", new byte[0], true);
                Thread.Sleep(800);
                x.Stop();
                r += "\ncleared on " + relay[0] + ": " + x.Host;
            }
        else
        {
            string mine = "{\"name\":\"Partner\",\"slot\":\"p2\",\"game\":\"Black 2 / White 2\",\"playing\":true,\"place\":\"Route 19\",\"at\":" + Now() +
                ",\"team\":[{\"species\":501,\"nick\":\"Otta\",\"level\":9,\"hp\":20,\"maxHp\":28,\"egg\":false}]" +
                ",\"picks\":[{\"place\":13,\"name\":\"Route 1\",\"species\":509,\"nick\":\"Purrloin\",\"level\":6,\"dead\":true}," +
                "{\"place\":14,\"name\":\"Route 2\",\"species\":519,\"nick\":\"Pidove\",\"level\":7,\"dead\":false}]}";
            c.Publish(Topic(l) + "/p2/state", Seal(l.Secret, mine), true);
            r += "\npublished p2 state";
        }
        Thread.Sleep(1500);
        c.Stop();
        return r;
    }

    static long Now() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds; }
    static byte[] Hex(string h) { byte[] b = new byte[h.Length / 2]; for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(h.Substring(2 * i, 2), 16); return b; }
    static string ToHex(byte[] b) { return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }
}
