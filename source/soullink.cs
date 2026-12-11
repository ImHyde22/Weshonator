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
    public string RoomId, Kind;                                 // RoomId: made in a Friends room; Kind of the latest attempt: "restart" / "new"
    public string Pair;                                         // a room's run: which of the room's shared runs it is (both players' runs of it share the key)
    public bool Gone;                                           // older versions: a deleted run's empty slot (moved into the room's run list on start)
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
    // written through a .tmp; the previous good file stays as soullink.json.bak
    static void SaveLinks()
    {
        try
        {
            string f = FileLinks;
            if (ReadLinks(f) != null) File.Copy(f, f + ".bak", true);
            Paths.WriteSafe(f, Json.Serialize(links));
        }
        catch (Exception e) { Log.Write("soullink save: " + e.Message); }
    }
    static List<LinkInfo> ReadLinks(string f)
    {
        try { return File.Exists(f) ? Json.Deserialize<List<LinkInfo>>(File.ReadAllText(f)) : null; } catch { return null; }
    }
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
    // a room keeps every run the two build in it, each linked on its own channel: the room's key, my fixed slot, and the
    // run's pair key (both players' runs of the same room run share it). "r0": a room's run from before (the room's own channel).
    public static string PairRoom(string roomId, string pair)
    {
        if (pair == null || pair == "r0") return roomId;
        using (SHA256 h = SHA256.Create()) return ToHex(h.ComputeHash(Encoding.UTF8.GetBytes(roomId + ":" + pair))).Substring(0, 16);
    }
    public static void LinkRoom(string run, string roomId, string roomSecret, string slot, string name, string pair)
    {
        long now = Now();
        LinkInfo l = new LinkInfo { Run = run, Room = PairRoom(roomId, pair), Secret = roomSecret, Slot = slot, Name = Clean(name, slot == "p1" ? "Player 1" : "Player 2"),
                                    RoomId = roomId, Pair = pair, Kind = "new", Attempt = now, Seen = now };
        lock (Lock)
        {   // the same room run built again (after a delete) replaces its old link
            foreach (LinkInfo x in links.Where(x => x.Run == run || (x.RoomId == roomId && x.Pair == pair))) { pending.Remove(x.Run); pendingInfo.Remove(x.Run); }
            links.RemoveAll(x => x.Run == run || (x.RoomId == roomId && x.Pair == pair)); pending.Remove(run);
        }
        Add(l);
    }
    public static List<LinkInfo> RoomLinks(string roomId) { lock (Lock) return links.Where(l => l.RoomId == roomId).ToList(); }
    public static void SetPair(string run, string pair) { lock (Lock) { LinkInfo l = links.FirstOrDefault(x => x.Run == run); if (l != null) { l.Pair = pair; SaveLinks(); } } }
    public static void Leave(string run)
    {
        lock (Lock) { links.RemoveAll(l => l.Run == run); SaveLinks(); pending.Remove(run); pendingInfo.Remove(run); }   // no ask left for a run that left
        try { File.Delete(PartnerFile(run)); } catch { }
    }
    // a run was deleted: its link ends (in a room my side of its channel is emptied); the room's list keeps it as deleted
    // until the partner's run of it is gone too (friends.cs)
    public static void RunDeleted(string run)
    {
        LinkInfo l = LinkFor(run);
        if (l != null)
        {
            if (l.RoomId != null) PublishAll(Topic(l) + "/" + l.Slot + "/state", new byte[0], true);
            Leave(run);
        }
        Friends.RunGone(run);
    }
    // a run's short summary (place, team, catches, deaths), whether it's linked or not
    public static Dictionary<string, object> RunSummary(string run)
    {
        try { string st = MyState(new LinkInfo { Run = run, Name = "", Slot = "", Kind = "" }); return st == null ? null : Short(Json.Deserialize<Dictionary<string, object>>(st)); }
        catch { return null; }
    }
    // the partner's side of a linked run, in short (null: nothing arrived yet)
    public static Dictionary<string, object> PartnerSummary(string run)
    {
        try { return File.Exists(PartnerFile(run)) ? Short(Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(PartnerFile(run)))) : null; }
        catch { return null; }
    }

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
    public static string PlanFile(string run) { return Path.Combine(Folder, run + ".plan.json"); }

    // ---- the linked team builder: my plan (a team of my linked Pokémon – the partner gets the ones linked to them) goes
    // out with my side of the run; the partner's comes in with theirs. View: my side, the partner's side, my plan.
    public static string PlanView(string run)
    {
        LinkInfo l = LinkFor(run);
        Dictionary<string, object> d = new Dictionary<string, object> { { "linked", l != null } };
        if (l == null) return Json.Serialize(d);
        try { string me = MyState(l); if (me != null) d["me"] = Json.Deserialize<Dictionary<string, object>>(me); } catch { }
        try { if (File.Exists(PartnerFile(run))) d["partner"] = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(PartnerFile(run))); } catch { }
        try { if (File.Exists(PlanFile(run))) d["plan"] = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(PlanFile(run))); } catch { }
        d["slot"] = l.Slot; d["name"] = l.Name;
        return Json.Serialize(d);
    }
    public static string SavePlan(string run, string body)
    {
        try
        {
            if (LinkFor(run) == null) return Json.Serialize(new Dictionary<string, object> { { "error", "not a SoulLink run" } });
            Dictionary<string, object> plan = Json.Deserialize<Dictionary<string, object>>(body);
            System.Collections.ArrayList slots = plan.ContainsKey("slots") ? plan["slots"] as System.Collections.ArrayList : null;
            if (slots == null || slots.Count > 6) return Json.Serialize(new Dictionary<string, object> { { "error", "bad plan" } });
            plan["at"] = Now();
            Paths.WriteSafe(PlanFile(run), Json.Serialize(plan));
            ThreadPool.QueueUserWorkItem(delegate { try { Tick(); } catch { } });     // out to the partner right away
            return Json.Serialize(new Dictionary<string, object> { { "ok", true }, { "at", plan["at"] } });
        }
        catch (Exception e) { return Json.Serialize(new Dictionary<string, object> { { "error", e.Message } }); }
    }

    // ---------------------------------------------------------------- start: connect to every relay, publish / receive
    public static void Start()
    {
        // never start empty while a real list exists: a broken soullink.json comes back from its backup (and is kept aside)
        List<LinkInfo> got = ReadLinks(FileLinks);
        if (got == null && File.Exists(FileLinks))
        {
            Log.Write("soullink: soullink.json unreadable" + (File.Exists(FileLinks + ".bak") ? " – restored from soullink.json.bak" : ""));
            try { File.Copy(FileLinks, FileLinks + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true); } catch { }
            got = ReadLinks(FileLinks + ".bak");
        }
        links = got ?? new List<LinkInfo>();
        string id = "wesh-" + Guid.NewGuid().ToString("N").Substring(0, 12);
        Friends.Init();                                        // my profile first: the relays' last will says "offline" for me
        foreach (string[] r in Relays)
        {
            MqttClient c = new MqttClient(r[0], int.Parse(r[1]), id);
            try { c.SetWill(Friends.WillTopic, Friends.Will()); } catch (Exception e) { Log.Write("presence will: " + e.Message); }
            c.OnMessage = Received;
            c.OnConnected = () => { lock (Lock) lastSent.Clear(); Tick(); Friends.Resend(true); Friends.RepublishPlans(); };
            foreach (LinkInfo l in Links) c.Subscribe(Topic(l) + "/#");
            clients.Add(c);
            c.Start();
        }
        timer = new Timer(delegate { Tick(); Friends.Tick(); Friends.RunsTick(); Friends.PresenceTick(); }, null, 3000, 3000);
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
        try { if (File.Exists(PlanFile(l.Run))) s["plan"] = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(PlanFile(l.Run))); } catch { }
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
                foreach (string k in new[] { "species", "level", "hp", "maxHp", "egg", "nick", "pid", "form", "moves" }) if (m.ContainsKey(k)) t[k] = m[k];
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

    // ---------------------------------------------------------------- co-op story fights: the two game windows' messages
    // (meeting at a trainer, picks, every round's choices), the same way as the screen-share messages: encrypted, not
    // retained, through every relay (duplicates dropped by id here, the game puts them in order by its own numbers).
    // The game window talks to the tray over /link/coop (send) and /link/coops (what arrived).
    static readonly Dictionary<string, List<Sig>> coops = new Dictionary<string, List<Sig>>();   // run -> received
    static readonly HashSet<string> coopSeen = new HashSet<string>();
    static long coopSeq;
    public static bool Coop(string run, string data)
    {
        LinkInfo l = LinkFor(run);
        if (l == null || data == null || data.Length > 64 * 1024) return false;
        byte[] id = new byte[8];
        using (RandomNumberGenerator r = RandomNumberGenerator.Create()) r.GetBytes(id);
        string msg = Json.Serialize(new Dictionary<string, object> { { "id", ToHex(id) }, { "at", Now() }, { "data", data } });
        byte[] sealed_ = Seal(l.Secret, msg);
        return clients.Count(c => c.Publish(Topic(l) + "/" + l.Slot + "/coop", sealed_, false)) > 0;
    }
    public static Dictionary<string, object> Coops(string run, long after)
    {
        lock (Lock)
        {
            List<Sig> l;
            if (!coops.TryGetValue(run, out l)) l = new List<Sig>();
            long now = Now();
            l.RemoveAll(x => now - x.At > 60000);
            LinkInfo li = links.FirstOrDefault(x => x.Run == run);
            return new Dictionary<string, object> { { "seq", coopSeq }, { "slot", li != null ? li.Slot : null }, { "relays", clients.Count(c => c.Connected) },
                                                    { "list", l.Where(x => x.Seq > after).Select(x => (object)new Dictionary<string, object> { { "seq", x.Seq }, { "data", x.Data } }).ToList() } };
        }
    }
    static bool coopSkewSaid;
    static void ReceivedCoop(LinkInfo l, byte[] payload)
    {
        string json = Open(l.Secret, payload);
        if (json == null) return;
        Dictionary<string, object> m = Json.Deserialize<Dictionary<string, object>>(json);
        long at = m.ContainsKey("at") ? Convert.ToInt64(m["at"]) : 0;
        // not retained, so nothing old should come – but the two PCs' clocks can be minutes apart: an hour is allowed
        // (the game's first poll skips what was here before it started), a skew is logged once
        long skew = Now() - at;
        if (Math.Abs(skew) > 3600000) { if (!coopSkewSaid) { coopSkewSaid = true; Log.Write("co-op: dropped a message from the partner, their clock is " + (skew / 1000) + " s off"); } return; }
        if (Math.Abs(skew) > 60000 && !coopSkewSaid) { coopSkewSaid = true; Log.Write("co-op: the partner's clock is " + (skew / 1000) + " s off (still fine)"); }
        lock (Lock)
        {
            string id = m["id"] as string;
            if (id == null || !coopSeen.Add(id)) return;
            if (coopSeen.Count > 20000) coopSeen.Clear();
            List<Sig> list;
            if (!coops.TryGetValue(l.Run, out list)) coops[l.Run] = list = new List<Sig>();
            list.Add(new Sig { Seq = ++coopSeq, At = Now(), Data = m["data"] as string });
            if (list.Count > 2000) list.RemoveRange(0, list.Count - 2000);
        }
    }

    // the partner's side arrives: newest wins (each relay may deliver it), written for the game window and the app
    static void Received(string topic, byte[] payload)
    {
        if (topic.StartsWith(Friends.InboxPrefix)) { Friends.Received(topic, payload); return; }
        if (topic.StartsWith(Friends.PresencePrefix)) { Friends.ReceivedPresence(topic, payload); return; }
        if (topic.EndsWith("/plan")) { Friends.ReceivedPlan(topic, payload); return; }   // a room's run plan (friends.cs)
        if (topic.EndsWith("/runs")) { Friends.ReceivedRuns(topic, payload); return; }   // a room's list of runs (friends.cs)
        foreach (LinkInfo l in Links)
        {
            string t = Topic(l);
            if (topic.StartsWith(t + "/") && !topic.StartsWith(t + "/" + l.Slot + "/") && topic.EndsWith("/signal")) { ReceivedSignal(l, payload); return; }
            if (topic.StartsWith(t + "/") && !topic.StartsWith(t + "/" + l.Slot + "/") && topic.EndsWith("/coop")) { ReceivedCoop(l, payload); return; }
            if (!topic.StartsWith(t + "/") || topic.StartsWith(t + "/" + l.Slot + "/") || !topic.EndsWith("/state")) continue;
            if (payload == null || payload.Length == 0) return;      // their side of it was deleted (the room's run list says so)
            string json = Open(l.Secret, payload);
            if (json == null) return;
            Dictionary<string, object> st = Json.Deserialize<Dictionary<string, object>>(json);
            if (st.ContainsKey("gone")) return;                     // an empty slot from an older version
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
                Paths.WriteSafe(f, json);
            }
            catch (Exception e) { Log.Write("soullink partner file: " + e.Message); }
            long pa = 0;
            try { if (st.ContainsKey("attempt")) pa = Convert.ToInt64(st["attempt"]); } catch { }
            lock (Lock)
            {   // they restarted (newer than what I play and than what I already answered): ask me once – rooms ask through plans instead
                if (l.RoomId == null && pa > l.Attempt && pa > l.Seen)
                {
                    pending[l.Run] = new KeyValuePair<string, long>(st.ContainsKey("name") ? st["name"] as string : "Your partner", pa);
                    pendingInfo[l.Run] = new Dictionary<string, object> { { "kind", st.ContainsKey("kind") ? st["kind"] : "restart" },
                        { "lib", st.ContainsKey("lib") ? st["lib"] : null }, { "game", st.ContainsKey("game") ? st["game"] : null }, { "runName", st.ContainsKey("runName") ? st["runName"] : null } };
                }
                else pending.Remove(l.Run);
            }
            return;
        }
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
