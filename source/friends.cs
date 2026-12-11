// Weshonator 3000 – profile, friends and rooms, over the same encrypted MQTT relays as SoulLink (no server, no account
// to sign up for). Your profile has a friend code (WESHF-…: your id + the key of your inbox). Adding someone by their
// code lets you write to their inbox; each side keeps one retained, encrypted message in the other's inbox with its
// profile and the rooms the two share – so requests, accepts and new rooms arrive even when the other is offline.
// A room is a lasting SoulLink between two friends: every run built in it is linked automatically (no codes), and
// restarts / new runs in it ask the partner to follow.
// Built with app_launcher.cs (C# 5, .NET Framework 4).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

// one of my runs in a room: Pair = which of the room's runs it is (the partner's run of it has the same key); a deleted one
// stays (Gone) until the partner's run of it is gone too; Plan = its game + settings, to build it again
class RoomRun { public string Pair, Run, Name; public long At; public bool Gone; public Dictionary<string, object> Plan; }
// NameAt: when the room was last renamed (the newer name wins, on both sides)
class FriendRoom { public string Id, Secret, Name, Owner; public long Created, Seen, PlanSeen, NameAt; public bool Gone; public List<RoomRun> Runs = new List<RoomRun>(); }
// Pub: the friend's public key (pinned at first sight); TheyHaveMine: they confirmed they have mine; Paired: a message
// sealed with our pair key came from them – from then on only those count (see "pair keys" below)
class FriendInfo { public string Id, Secret, Name, Avatar, Trainer, Status, Pub; public bool TheyHaveMine, Paired; public long Added, LastHeard, SentAt; public List<FriendRoom> Rooms = new List<FriendRoom>(); }   // Status: friend / sent / incoming
class ProfileInfo { public string Id, Secret, Name, Avatar, Trainer, Key, Pub; public long Created; public Dictionary<string, object> Stats = new Dictionary<string, object>(); }
// Removed: friends I removed – their side still sends to my inbox, so they stay ignored until I add their code again
class FriendsFile { public ProfileInfo Me; public List<FriendInfo> Friends = new List<FriendInfo>(); public List<string> Removed = new List<string>(); }

static class Friends
{
    public const string InboxPrefix = "weshonator/v1/inbox/";
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
    static readonly object Lock = new object();
    static FriendsFile data;
    static string FileName { get { return Path.Combine(Paths.Home, "friends.json"); } }
    // the partner's newest run plan per room (their game + randomizer settings + seed), not answered yet
    static readonly Dictionary<string, Dictionary<string, object>> roomPlans = new Dictionary<string, Dictionary<string, object>>();
    // plans answered with "Not now": no pop-up any more, but the room still offers "Build my run" (plan ids)
    static readonly HashSet<string> snoozed = new HashSet<string>();
    // the newest plan per room (either side's): a room's run from before run lists ("r0") is built again from it
    static readonly Dictionary<string, Dictionary<string, object>> lastPlan = new Dictionary<string, Dictionary<string, object>>();
    // the partner's list of runs per room (what they published), and when they sent it
    static readonly Dictionary<string, List<Dictionary<string, object>>> theirRuns = new Dictionary<string, List<Dictionary<string, object>>>();
    static readonly Dictionary<string, long> theirRunsAt = new Dictionary<string, long>();
    // my list as last published per room (sent again only when it changed, or every 5 minutes)
    static readonly Dictionary<string, string> runsSent = new Dictionary<string, string>();
    static readonly Dictionary<string, long> runsSentAt = new Dictionary<string, long>();
    static DateTime lastRunsTick = DateTime.MinValue;

    static long Now() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds; }
    static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }
    static string Rand(int n) { byte[] b = new byte[n]; using (RandomNumberGenerator r = RandomNumberGenerator.Create()) r.GetBytes(b); return Hex(b); }
    static string H(string s) { using (SHA256 h = SHA256.Create()) return Hex(h.ComputeHash(Encoding.UTF8.GetBytes(s))).Substring(0, 32); }
    static string Inbox(string id) { return InboxPrefix + H("inbox:" + id); }

    public static void Init() { if (data == null) Load(); }
    public static void Start()
    {
        Init();
        Migrate();
        SoulLink.SubscribeAll(Inbox(data.Me.Id) + "/#");
        List<FriendInfo> fs; lock (Lock) fs = data.Friends.ToList();
        foreach (FriendInfo f in fs) SubPresence(f);
        foreach (FriendRoom r in AllRooms()) SoulLink.SubscribeAll(SoulLink.RoomTopic(r.Id) + "/#");
        Resend();
    }
    static void Load()
    {
        lock (Lock)
        {
            // never start a blank profile while a real one exists: a missing / broken friends.json comes back from its backup
            data = ReadFile(FileName);
            if (data == null && File.Exists(FileName + ".bak"))
            {
                data = ReadFile(FileName + ".bak");
                if (data != null) Log.Write("friends: " + (File.Exists(FileName) ? "friends.json unreadable" : "friends.json missing") + " – restored from friends.json.bak");
            }
            if (data == null && File.Exists(FileName))
                try { File.Move(FileName, FileName + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")); Log.Write("friends: friends.json unreadable, kept aside"); } catch { }
            if (data == null) data = new FriendsFile();
            if (data.Friends == null) data.Friends = new List<FriendInfo>();
            if (data.Removed == null) data.Removed = new List<string>();
            if (data.Me == null || string.IsNullOrEmpty(data.Me.Id))
            {
                data.Me = new ProfileInfo { Id = Rand(8), Secret = Rand(16), Name = "Trainer", Avatar = "⚡", Created = Now() };
                Save();
            }
            if (data.Me.Stats == null) data.Me.Stats = new Dictionary<string, object>();
            if (string.IsNullOrEmpty(data.Me.Key) || string.IsNullOrEmpty(data.Me.Pub))
                try { NewKeys(); Save(); Log.Write("friends: made this profile's key pair"); } catch (Exception e) { Log.Write("friends: no key pair (" + e.Message + ")"); }
            foreach (FriendInfo f in data.Friends) { if (f.Rooms == null) f.Rooms = new List<FriendRoom>(); foreach (FriendRoom r in f.Rooms) if (r.Runs == null) r.Runs = new List<RoomRun>(); }
        }
    }
    // a room's run from before run lists (one run per room, on the room's own channel) becomes the room's run "r0" – on
    // both sides the same, so the two still pair up; a deleted one (its empty slot) is kept as deleted
    static void Migrate()
    {
        bool changed = false;
        foreach (LinkInfo l in SoulLink.Links.Where(x => x.RoomId != null))
        {
            if (l.Pair == null) { l.Pair = "r0"; SoulLink.SetPair(l.Run, "r0"); }
            FriendRoom r;
            lock (Lock) r = data.Friends.SelectMany(f => f.Rooms).FirstOrDefault(x => x.Id == l.RoomId);
            if (r != null)
                lock (Lock)
                    if (!r.Runs.Any(x => x.Run == l.Run || x.Pair == l.Pair))
                    {
                        r.Runs.Add(new RoomRun { Pair = l.Pair, Run = l.Run, Name = RunName(l.Run), At = l.Attempt, Gone = l.Gone });
                        changed = true;
                        Log.Write("room " + r.Id + ": run " + l.Run + " kept in the room's run list" + (l.Gone ? " (deleted)" : ""));
                    }
            if (l.Gone) SoulLink.Leave(l.Run);
        }
        if (changed) Save();
    }
    static string RunName(string run) { try { string[] m = Watcher.RunMeta(run); return m == null ? null : m[1]; } catch { return null; } }
    static FriendsFile ReadFile(string f)
    {
        try
        {
            if (!File.Exists(f)) return null;
            FriendsFile d = Json.Deserialize<FriendsFile>(File.ReadAllText(f));
            return d != null && d.Me != null && !string.IsNullOrEmpty(d.Me.Id) ? d : null;
        }
        catch (Exception e) { Log.Write("friends file unreadable (" + Path.GetFileName(f) + "): " + e.Message); return null; }
    }
    // the previous version stays as friends.json.bak (only a good one – a broken file never replaces the backup)
    static void Save()
    {
        try
        {
            lock (Lock)
            {
                if (ReadFile(FileName) != null) File.Copy(FileName, FileName + ".bak", true);
                Paths.WriteSafe(FileName, Json.Serialize(data));
            }
        }
        catch (Exception e) { Log.Write("friends save: " + e.Message); }
    }
    static IEnumerable<FriendRoom> AllRooms() { lock (Lock) return data.Friends.Where(f => f.Status == "friend").SelectMany(f => f.Rooms).Where(r => !r.Gone).ToList(); }

    // ---------------------------------------------------------------- pair keys
    // The friend code holds my id and my inbox key, so whoever has the code could read what friends send me (their keys
    // and our rooms' keys with it) and pretend to be one of them. So each profile also has a key pair (ECDH P-256): the
    // public halves are swapped in the first messages, and from then on each friendship uses its own key, made from my
    // private key and their public one – nobody else can make it, the friend code doesn't help. A friend on an older
    // version (no public key) keeps the old way. Their public key is pinned at first sight, and once a pair-keyed message
    // came from them, inbox-key messages claiming to be them are ignored.
    static void NewKeys()
    {
        CngKeyCreationParameters cp = new CngKeyCreationParameters { ExportPolicy = CngExportPolicies.AllowPlaintextExport, KeyCreationOptions = CngKeyCreationOptions.None };
        using (CngKey k = CngKey.Create(CngAlgorithm.ECDiffieHellmanP256, null, cp))
        {
            data.Me.Key = Convert.ToBase64String(k.Export(CngKeyBlobFormat.EccPrivateBlob));
            data.Me.Pub = Convert.ToBase64String(k.Export(CngKeyBlobFormat.EccPublicBlob));
        }
    }
    static readonly Dictionary<string, string> pairKeys = new Dictionary<string, string>();
    static string PairKey(FriendInfo f)
    {
        if (f == null || string.IsNullOrEmpty(f.Pub) || string.IsNullOrEmpty(data.Me.Key)) return null;
        string k;
        lock (Lock) if (pairKeys.TryGetValue(f.Id + " " + f.Pub, out k)) return k;
        try
        {
            using (CngKey mine = CngKey.Import(Convert.FromBase64String(data.Me.Key), CngKeyBlobFormat.EccPrivateBlob))
            using (CngKey theirs = CngKey.Import(Convert.FromBase64String(f.Pub), CngKeyBlobFormat.EccPublicBlob))
            using (ECDiffieHellmanCng dh = new ECDiffieHellmanCng(mine) { KeyDerivationFunction = ECDiffieHellmanKeyDerivationFunction.Hash, HashAlgorithm = CngAlgorithm.Sha256 })
                k = Hex(dh.DeriveKeyMaterial(theirs));
        }
        catch (Exception e) { Log.Write("friends: no pair key with " + f.Id + " (" + e.Message + ")"); return null; }
        lock (Lock) pairKeys[f.Id + " " + f.Pub] = k;
        return k;
    }
    static string PubMark(string pub) { return string.IsNullOrEmpty(pub) ? null : H("pub:" + pub).Substring(0, 16); }
    static bool GoodPub(string pub)
    {
        try { using (CngKey k = CngKey.Import(Convert.FromBase64String(pub), CngKeyBlobFormat.EccPublicBlob)) return k.Algorithm == CngAlgorithm.ECDiffieHellmanP256; }
        catch { return false; }
    }

    public static string MyCode { get { return "WESHF" + SoulLink.MakeCode(data.Me.Id, data.Me.Secret).Substring(4); } }
    public static string MyName { get { return data == null ? null : data.Me.Name; } }

    // ---------------------------------------------------------------- publishing my side to a friend's inbox
    static List<object> RoomsFor(FriendInfo f)
    {   // a copy under the lock: the relays' threads add rooms meanwhile
        lock (Lock) return f.Rooms.Select(r => (object)new Dictionary<string, object> { { "id", r.Id }, { "secret", r.Secret }, { "name", r.Name }, { "owner", r.Owner }, { "created", r.Created }, { "gone", r.Gone }, { "nameAt", r.NameAt } }).ToList();
    }
    static void Send(FriendInfo f, bool gone = false)
    {
        string topic = Inbox(f.Id) + "/" + H("from:" + data.Me.Id);
        if (gone) { SoulLink.PublishAll(topic, new byte[0], true); return; }       // an empty retained message deletes mine there
        Dictionary<string, object> m = new Dictionary<string, object> {
            { "id", data.Me.Id }, { "secret", data.Me.Secret }, { "name", data.Me.Name }, { "avatar", data.Me.Avatar }, { "trainer", data.Me.Trainer }, { "at", Now() },
            { "rooms", RoomsFor(f) } };
        if (!string.IsNullOrEmpty(data.Me.Pub)) m["pub"] = data.Me.Pub;
        if (f.Pub != null) m["peer"] = PubMark(f.Pub);                 // "I have your public key"
        string pk = f.TheyHaveMine ? PairKey(f) : null;
        SoulLink.PublishAll(topic, SoulLink.Seal(pk ?? f.Secret, Json.Serialize(m)), true);
    }
    // all: after a relay (re)connected – everything goes out again there, run lists and presence too; the periodic resend
    // only repeats the small friend messages (run lists go out when they change, or every 5 minutes)
    public static void Resend() { Resend(false); }
    public static void Resend(bool all) { if (data == null) return; if (all) lock (Lock) { runsSent.Clear(); lastPresence = null; } List<FriendInfo> l; lock (Lock) l = data.Friends.Where(f => f.Status != "incoming").ToList(); foreach (FriendInfo f in l) Send(f); }
    // now and then: everything again (retained, tiny) – a message that got lost (relay down at that moment) still arrives
    static DateTime lastResend = DateTime.UtcNow;
    public static void Tick()
    {
        if (data == null || (DateTime.UtcNow - lastResend).TotalSeconds < 60) return;
        lastResend = DateTime.UtcNow;
        try { Resend(false); } catch (Exception e) { Log.Write("friends resend: " + e.Message); }
    }

    // something in my inbox: a friend's side (profile + shared rooms), or a request from someone new
    public static void Received(string topic, byte[] payload)
    {
        if (data == null || !topic.StartsWith(Inbox(data.Me.Id) + "/")) return;
        if (payload == null || payload.Length == 0) return;
        // a known friend's channel: their pair key first
        FriendInfo known;
        lock (Lock) known = data.Friends.FirstOrDefault(x => topic == Inbox(data.Me.Id) + "/" + H("from:" + x.Id));
        string pk = PairKey(known), json = pk != null ? SoulLink.Open(pk, payload) : null;
        bool paired = json != null;
        if (json == null)
        {
            if (known != null && known.Paired) return;                 // they use our pair key: this one is someone else's
            json = SoulLink.Open(data.Me.Secret, payload);
        }
        if (json == null) return;
        Dictionary<string, object> m;
        try { m = Json.Deserialize<Dictionary<string, object>>(json); } catch { return; }
        string id = m.ContainsKey("id") ? m["id"] as string : null, secret = m.ContainsKey("secret") ? m["secret"] as string : null;
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(secret) || id == data.Me.Id || topic != Inbox(data.Me.Id) + "/" + H("from:" + id)) return;
        string pub = m.ContainsKey("pub") ? m["pub"] as string : null, peer = m.ContainsKey("peer") ? m["peer"] as string : null;
        if (pub != null && !GoodPub(pub)) pub = null;
        bool becameFriend = false, resend = false; List<FriendRoom> newRooms = new List<FriendRoom>(); List<string> goneRooms = new List<string>();
        lock (Lock)
        {
            FriendInfo f = data.Friends.FirstOrDefault(x => x.Id == id);
            if (f == null && data.Removed.Contains(id)) return;      // removed by me: not a new request
            if (f != null && f.Secret != null && f.Secret != secret) { Log.Write("friends: a message as " + id + " with another key – ignored"); return; }
            if (f != null && f.Pub != null && pub != null && pub != f.Pub) { Log.Write("friends: a message as " + id + " with another public key – ignored"); return; }
            if (f == null) { f = new FriendInfo { Id = id, Status = "incoming", Added = Now() }; data.Friends.Add(f); }
            else if (f.Status == "sent") { f.Status = "friend"; becameFriend = true; }
            if (f.Pub == null && pub != null) { f.Pub = pub; resend = true; }          // pinned: my next message tells them I have it
            if (!f.TheyHaveMine && peer != null && peer == PubMark(data.Me.Pub)) { f.TheyHaveMine = true; resend = true; }
            if (paired && !f.Paired) { f.Paired = true; Log.Write("friends: " + id + " uses our pair key now"); }
            f.Secret = secret; f.LastHeard = Now();
            f.Name = Clean(m.ContainsKey("name") ? m["name"] as string : null, "Friend");
            f.Avatar = Clean(m.ContainsKey("avatar") ? m["avatar"] as string : null, "🙂", 4);
            f.Trainer = TrainerId(m.ContainsKey("trainer") ? m["trainer"] as string : null);
            try { if (m.ContainsKey("at")) f.SentAt = Math.Max(f.SentAt, Convert.ToInt64(m["at"])); } catch { }
            if (m.ContainsKey("rooms") && m["rooms"] is System.Collections.ArrayList)
                foreach (Dictionary<string, object> r in (System.Collections.ArrayList)m["rooms"])
                {
                    string rid = r["id"] as string, rs = r["secret"] as string;
                    if (string.IsNullOrEmpty(rid) || string.IsNullOrEmpty(rs)) continue;
                    FriendRoom mine = f.Rooms.FirstOrDefault(x => x.Id == rid);
                    bool gone = r.ContainsKey("gone") && r["gone"] is bool && (bool)r["gone"];
                    bool isNew = mine == null;
                    if (isNew) { if (gone) continue; mine = new FriendRoom { Id = rid, Secret = rs, Owner = r["owner"] as string, Created = r.ContainsKey("created") ? Convert.ToInt64(r["created"]) : Now() }; f.Rooms.Add(mine); newRooms.Add(mine); }
                    long nameAt = 0; try { if (r.ContainsKey("nameAt")) nameAt = Convert.ToInt64(r["nameAt"]); } catch { }
                    if (isNew || nameAt > mine.NameAt) { mine.Name = Clean(r["name"] as string, "Our room", 40); mine.NameAt = nameAt; }   // renamed by them more recently
                    if (gone && !mine.Gone) { mine.Gone = true; if (!isNew) goneRooms.Add(mine.Id); }
                }
        }
        foreach (string g in goneRooms)
        {   // they deleted a room we share: its runs go back to the Play page, unlinked (as when I delete one)
            foreach (LinkInfo l in SoulLink.RoomLinks(g)) SoulLink.Leave(l.Run);
            Log.Write("room " + g + ": deleted by the partner, its runs are unlinked");
        }
        Save();
        foreach (FriendRoom r in newRooms) SoulLink.SubscribeAll(SoulLink.RoomTopic(r.Id) + "/#");
        SoulLink.SubscribeAll(PresenceTopic(id));
        if (becameFriend) Log.Write("friends: now friends with " + id);
        if (resend) { FriendInfo f; lock (Lock) f = data.Friends.FirstOrDefault(x => x.Id == id); if (f != null && f.Status != "incoming") Send(f); }
    }

    // ---------------------------------------------------------------- online / offline
    // Each tray keeps one retained, encrypted message on its own presence channel: "online" while the window is open,
    // "playing" while a game runs, "tray" when only the tray icon is left, "off" when it quits. It's sent the moment that
    // changes and every 25 s; the relays send "off" by themselves if the connection drops (MQTT last will). A friend shows
    // as online only while their newest message is live (younger than 70 s by my clock) and says online / playing.
    public const string PresencePrefix = "weshonator/v1/presence/";
    static string PresenceTopic(string id) { return PresencePrefix + H("presence:" + id); }
    class Presence { public string State; public long At, Live; }
    static readonly Dictionary<string, Presence> presence = new Dictionary<string, Presence>();
    static string lastPresence; static DateTime lastPresenceAt = DateTime.MinValue;
    static void SubPresence(FriendInfo f) { if (f != null && f.Id != null) SoulLink.SubscribeAll(PresenceTopic(f.Id)); }
    public static string WillTopic { get { return PresenceTopic(data.Me.Id); } }
    public static byte[] Will() { return SoulLink.Seal(data.Me.Secret, Json.Serialize(new Dictionary<string, object> { { "state", "off" } })); }
    static bool PublishPresence(string s)
    {
        return SoulLink.PublishAll(PresenceTopic(data.Me.Id), SoulLink.Seal(data.Me.Secret, Json.Serialize(new Dictionary<string, object> { { "state", s }, { "at", Now() } })), true) > 0;
    }
    public static void PresenceTick()
    {
        if (data == null) return;
        string s;
        try { s = Watcher.GameOpen() ? "playing" : AppHost.WindowOpen ? "online" : "tray"; } catch { return; }
        string test = Environment.GetEnvironmentVariable("WESH_TEST_PRESENCE");      // testing: test trays have no window
        if (!string.IsNullOrEmpty(test) && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WESHONATOR_HOME"))) s = test;
        if (s == lastPresence && (DateTime.UtcNow - lastPresenceAt).TotalSeconds < 25) return;
        if (PublishPresence(s)) { lastPresence = s; lastPresenceAt = DateTime.UtcNow; }
    }
    public static void PresenceOff() { try { if (data != null) PublishPresence("off"); } catch { } }
    public static void ReceivedPresence(string topic, byte[] payload)
    {
        if (data == null || payload == null || payload.Length == 0) return;
        List<FriendInfo> fs;
        lock (Lock) fs = data.Friends.Where(f => f.Secret != null).ToList();
        FriendInfo fr = fs.FirstOrDefault(f => topic == PresenceTopic(f.Id));
        if (fr == null) return;
        string json = SoulLink.Open(fr.Secret, payload);
        if (json == null) return;
        Dictionary<string, object> m;
        try { m = Json.Deserialize<Dictionary<string, object>>(json); } catch { return; }
        string st = m.ContainsKey("state") ? m["state"] as string : null;
        long at = 0;
        try { if (m.ContainsKey("at")) at = Convert.ToInt64(m["at"]); } catch { }
        lock (Lock)
        {
            Presence p;
            if (!presence.TryGetValue(fr.Id, out p)) presence[fr.Id] = p = new Presence();
            if (at > 0 && at < p.At) return;                       // an older copy (another relay)
            // a relay's last will ("off" without a time) only means that one relay lost them: another relay that heard
            // from them within the last minute knows better (their next heartbeat comes within 25 s anyway)
            if (at == 0 && st == "off" && p.Live > 0 && Now() - p.Live < 60000) return;
            if (at > 0) p.At = at;
            p.State = st;
            if (st == "off") p.Live = 0;                           // quit, or the connection dropped (the relay's last will)
            else if (Math.Abs(Now() - at) < 60000) p.Live = Now(); // live – not an old retained copy from before
        }
    }
    // "playing" / "online" / "offline"
    static string PresenceOf(FriendInfo f)
    {
        Presence p;
        if (presence.TryGetValue(f.Id, out p))
            return (p.State == "online" || p.State == "playing") && Now() - p.Live < 70000 ? p.State : "offline";
        return Online(f) ? "online" : "offline";                  // a friend on an older version: their minutely profile message
    }
    // a trainer picture's name (Showdown's sprite names: hilbert, rosa, …) – letters, digits and dashes only
    static string TrainerId(string s) { s = (s ?? "").Trim().ToLowerInvariant(); return System.Text.RegularExpressions.Regex.IsMatch(s, "^[a-z0-9-]{1,24}$") ? s : null; }
    // online: their tray sends its side every minute while it runs (the time is theirs, so allow some clock difference)
    static bool Online(FriendInfo f) { return f.SentAt > 0 && Math.Abs(Now() - f.SentAt) < 150000; }
    static string Clean(string s, string fallback, int max = 24) { s = (s ?? "").Trim(); return s.Length == 0 ? fallback : s.Length > max ? s.Substring(0, max) : s; }

    public static List<object> Pending()
    {
        lock (Lock) return roomPlans.Values.Where(p => !snoozed.Contains(PlanId(p))).Select(p => (object)PlanInfo(p)).ToList();
    }
    static string PlanId(Dictionary<string, object> p) { return (p.ContainsKey("id") ? p["id"] as string : null) ?? Convert.ToString(p.ContainsKey("at") ? p["at"] : ""); }
    // which of the room's runs a plan is for (plans from before run lists: the room's one run, "r0")
    public static string PlanPair(Dictionary<string, object> p) { return p == null ? null : (p.ContainsKey("pair") ? p["pair"] as string : null) ?? "r0"; }
    static bool IsGone(Dictionary<string, object> d) { return d != null && d.ContainsKey("gone") && d["gone"] is bool && (bool)d["gone"]; }

    // ---------------------------------------------------------------- a room's runs: every run the two built in it
    // Each side publishes its list (retained, encrypted) on the room's channel: per run its key, name, plan and progress.
    // A run is shown while at least one of the two still has it; a deleted one leaves my list once the partner's is gone too.
    public static string RoomOfRun(string run)
    {
        lock (Lock)
            foreach (FriendInfo f in data.Friends.Where(x => x.Status == "friend"))
                foreach (FriendRoom r in f.Rooms) if (!r.Gone && r.Runs.Any(x => x.Run == run && !x.Gone)) return r.Id;
        return null;
    }
    public static string MyRoomRun(string roomId, string pair)
    {
        lock (Lock) { FriendRoom r = RoomById(roomId); RoomRun e = r == null ? null : r.Runs.FirstOrDefault(x => x.Pair == pair && !x.Gone); return e == null ? null : e.Run; }
    }
    // my run was deleted: it stays in the room's list as deleted (an empty half) until the partner's is gone too
    public static void RunGone(string run)
    {
        bool hit = false;
        lock (Lock) foreach (FriendRoom r in data.Friends.SelectMany(f => f.Rooms)) foreach (RoomRun x in r.Runs) if (x.Run == run && !x.Gone) { x.Gone = true; hit = true; }
        if (!hit) return;
        Save();
        Log.Write("room run " + run + " deleted – kept as deleted until the partner's is gone too");
        lastRunsTick = DateTime.MinValue;
    }
    // the plan to build a room's run (again): mine, else the partner's, else the waiting one
    public static Dictionary<string, object> PlanFor(string roomId, string pair)
    {
        lock (Lock)
        {
            FriendRoom r = RoomById(roomId);
            if (r == null || pair == null) return null;
            RoomRun m = r.Runs.FirstOrDefault(x => x.Pair == pair);
            Dictionary<string, object> p = m != null ? m.Plan : null;
            List<Dictionary<string, object>> th;
            if (p == null && theirRuns.TryGetValue(roomId, out th))
            {
                Dictionary<string, object> t = th.FirstOrDefault(x => (x["pair"] as string) == pair);
                if (t != null && t.ContainsKey("plan")) p = t["plan"] as Dictionary<string, object>;
            }
            Dictionary<string, object> w;
            if (p == null && roomPlans.TryGetValue(roomId, out w) && PlanPair(w) == pair) p = w;
            if (p == null && pair == "r0") lastPlan.TryGetValue(roomId, out p);
            if (p == null) return null;
            p = new Dictionary<string, object>(p);
            p["pair"] = pair; p["room"] = r.Id; p["roomName"] = r.Name;
            return p;
        }
    }
    public static void RunsTick()
    {
        if (data == null || (DateTime.UtcNow - lastRunsTick).TotalSeconds < 10) return;
        lastRunsTick = DateTime.UtcNow;
        foreach (FriendRoom r in AllRooms())
            try { PublishRuns(r); } catch (Exception e) { Log.Write("room runs: " + e.Message); }
    }
    static void PublishRuns(FriendRoom r)
    {
        List<RoomRun> mine; bool dropped = false;
        lock (Lock)
        {
            List<Dictionary<string, object>> theirs;
            if (theirRuns.TryGetValue(r.Id, out theirs))   // only once their list is known: a deleted run goes when theirs is gone (or never built)
                dropped = r.Runs.RemoveAll(x => x.Gone && !theirs.Any(t => (t["pair"] as string) == x.Pair && !IsGone(t))) > 0;
            mine = r.Runs.ToList();
        }
        if (dropped) { Save(); Log.Write("room " + r.Id + ": runs deleted on both sides left the room"); }
        List<object> list = mine.Select(x => (object)new Dictionary<string, object> { { "pair", x.Pair }, { "name", x.Name }, { "at", x.At }, { "gone", x.Gone },
            { "plan", x.Plan }, { "st", x.Gone ? null : SoulLink.RunSummary(x.Run) } }).ToList();
        string json = Json.Serialize(list), prev; long last, now = Now();
        lock (Lock) { runsSent.TryGetValue(r.Id, out prev); runsSentAt.TryGetValue(r.Id, out last); }
        if (prev == json && now - last < 5 * 60 * 1000) return;
        string msg = Json.Serialize(new Dictionary<string, object> { { "at", now }, { "runs", list } });
        if (SoulLink.PublishAll(SoulLink.RoomTopic(r.Id) + "/" + MySlot(r) + "/runs", SoulLink.Seal(r.Secret, msg), true) > 0)
            lock (Lock) { runsSent[r.Id] = json; runsSentAt[r.Id] = now; }
    }
    public static void ReceivedRuns(string topic, byte[] payload)
    {
        if (data == null) return;
        foreach (FriendRoom r in AllRooms())
        {
            string t = SoulLink.RoomTopic(r.Id);
            if (!topic.StartsWith(t + "/")) continue;
            if (topic == t + "/" + MySlot(r) + "/runs") return;
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            if (payload != null && payload.Length > 0)
            {
                string json = SoulLink.Open(r.Secret, payload);
                if (json == null) return;
                try
                {
                    Dictionary<string, object> m = Json.Deserialize<Dictionary<string, object>>(json);
                    long at = Convert.ToInt64(m["at"]);
                    lock (Lock) { long prev; if (theirRunsAt.TryGetValue(r.Id, out prev) && prev >= at) return; theirRunsAt[r.Id] = at; }
                    foreach (object o in (System.Collections.ArrayList)m["runs"]) { Dictionary<string, object> d = o as Dictionary<string, object>; if (d != null && d.ContainsKey("pair")) list.Add(d); }
                }
                catch { return; }
            }
            lock (Lock) theirRuns[r.Id] = list;
            lastRunsTick = DateTime.MinValue;                       // tidy up and answer soon
            return;
        }
    }
    public static bool HasPlan(string roomId) { lock (Lock) return roomId != null && roomPlans.ContainsKey(roomId); }

    // ---------------------------------------------------------------- run plans: the host's settings for the partner
    // Whoever builds (or restarts) a run in a room publishes its plan there: the game, every randomizer setting, and
    // the seed when both should play the same one. The partner is asked once and builds the same with one click.
    public static bool RoomExists(string roomId) { return roomId != null && RoomById(roomId) != null; }
    static FriendRoom RoomById(string roomId) { lock (Lock) return data.Friends.Where(f => f.Status == "friend").SelectMany(f => f.Rooms).FirstOrDefault(x => x.Id == roomId && !x.Gone); }
    static string MySlot(FriendRoom r) { return r.Owner == data.Me.Id ? "p1" : "p2"; }
    // my newest plan per room: sent again whenever a relay (re)connects – a relay that was down when it went out gets it too
    static readonly Dictionary<string, KeyValuePair<string, byte[]>> myPlans = new Dictionary<string, KeyValuePair<string, byte[]>>();
    public static void RepublishPlans()
    {
        List<KeyValuePair<string, KeyValuePair<string, byte[]>>> l;
        lock (Lock) l = myPlans.ToList();
        foreach (var kv in l) if (RoomById(kv.Value.Key) != null) SoulLink.PublishAll(kv.Key, kv.Value.Value, true);
    }
    public static void PublishPlan(string roomId, Dictionary<string, object> plan)
    {
        FriendRoom r = RoomById(roomId);
        if (r == null) return;
        plan["id"] = Rand(6); plan["at"] = Now(); plan["name"] = data.Me.Name;
        lock (Lock)
        {
            Dictionary<string, object> mine = new Dictionary<string, object>(plan); mine["room"] = r.Id; mine["roomName"] = r.Name; lastPlan[r.Id] = mine;
            RoomRun e = r.Runs.FirstOrDefault(x => x.Pair == PlanPair(plan));
            if (e != null) e.Plan = new Dictionary<string, object>(plan);       // kept with the run: either of us can build it again
        }
        Save(); lastRunsTick = DateTime.MinValue;
        string topic = SoulLink.RoomTopic(r.Id) + "/" + MySlot(r) + "/plan";
        byte[] msg = SoulLink.Seal(r.Secret, Json.Serialize(plan));
        lock (Lock) myPlans[topic] = new KeyValuePair<string, byte[]>(r.Id, msg);
        int sent = SoulLink.PublishAll(topic, msg, true);
        Log.Write("room " + r.Id + ": run plan " + (sent > 0 ? "sent" : "kept – no relay reachable, it goes out when one is") + " (" + plan["gameName"] + ", seed " + plan["seedMode"] + ")");
    }
    public static void ReceivedPlan(string topic, byte[] payload)
    {
        if (data == null || payload == null) return;
        foreach (FriendRoom r in AllRooms())
        {
            string t = SoulLink.RoomTopic(r.Id);
            if (!topic.StartsWith(t + "/")) continue;
            if (payload.Length == 0) { lock (Lock) { lastPlan.Remove(r.Id); if (topic != t + "/" + MySlot(r) + "/plan") roomPlans.Remove(r.Id); } return; }   // room cleared
            string json = SoulLink.Open(r.Secret, payload);
            if (json == null) return;
            Dictionary<string, object> p;
            try { p = Json.Deserialize<Dictionary<string, object>>(json); } catch { return; }
            long at = 0, att = 0;
            try { at = Convert.ToInt64(p["at"]); if (p.ContainsKey("attempt")) att = Convert.ToInt64(p["attempt"]); } catch { return; }
            p["room"] = r.Id; p["roomName"] = r.Name;
            string pair = PlanPair(p);
            lock (Lock) { Dictionary<string, object> lp; if (!lastPlan.TryGetValue(r.Id, out lp) || Convert.ToInt64(lp["at"]) < at) lastPlan[r.Id] = p; }
            if (topic == t + "/" + MySlot(r) + "/plan")
            {   // my own plan (after a restart of the tray): only remembered, with its run
                lock (Lock) { RoomRun e = r.Runs.FirstOrDefault(x => x.Pair == pair); if (e != null && e.Plan == null) e.Plan = p; }
                return;
            }
            lock (Lock)
            {
                // answered already, or I have (or had) my run of it
                if (at <= r.PlanSeen || r.Runs.Any(x => x.Pair == pair)) { roomPlans.Remove(r.Id); return; }
                // each relay keeps its own copy: one that missed the newest plan can still deliver an older one later
                Dictionary<string, object> have;
                if (roomPlans.TryGetValue(r.Id, out have)) { long hat = 0; try { hat = Convert.ToInt64(have["at"]); } catch { } if (hat > at) return; }
                p["room"] = r.Id; p["roomName"] = r.Name;
                roomPlans[r.Id] = p;
            }
            return;
        }
    }
    static Dictionary<string, object> PlanInfo(Dictionary<string, object> p)
    {
        Dictionary<string, object> d = new Dictionary<string, object> { { "kind", "plan" } };
        foreach (string k in new[] { "room", "roomName", "name", "game", "gameName", "runName", "seedMode", "ds", "changed", "at", "attempt", "replaces" }) if (p.ContainsKey(k)) d[k] = p[k];
        d["pair"] = PlanPair(p);
        string rep = p.ContainsKey("replaces") ? p["replaces"] as string : null, old = rep == null ? null : MyRoomRun((string)p["room"], rep);
        if (old != null) d["run"] = old;                                  // a restart: my run of the attempt it replaces
        d["snoozed"] = snoozed.Contains(PlanId(p));
        return d;
    }
    public static Dictionary<string, object> Plan(string roomId) { lock (Lock) { Dictionary<string, object> p; return roomPlans.TryGetValue(roomId ?? "", out p) ? p : null; } }
    public static Dictionary<string, object> LastPlan(string roomId) { lock (Lock) { Dictionary<string, object> p; return lastPlan.TryGetValue(roomId ?? "", out p) ? p : null; } }
    // answered (built, or "not now"): don't ask again for this plan
    public static void PlanDone(string roomId)
    {
        lock (Lock)
        {
            Dictionary<string, object> p;
            FriendRoom r = data.Friends.SelectMany(f => f.Rooms).FirstOrDefault(x => x.Id == roomId);
            if (r != null && roomPlans.TryGetValue(roomId, out p))
            {
                r.PlanSeen = Math.Max(r.PlanSeen, Convert.ToInt64(p["at"]));
                if (p.ContainsKey("attempt")) r.Seen = Math.Max(r.Seen, Convert.ToInt64(p["attempt"]));
            }
            roomPlans.Remove(roomId);
        }
        Save();
    }
    public static void SkipPlan(string roomId) { PlanDone(roomId); }
    // "Later": stop asking, but keep the plan – the room still offers "Build my run"
    public static void DismissRoom(string roomId)
    {
        lock (Lock) { Dictionary<string, object> p; if (roomPlans.TryGetValue(roomId, out p)) snoozed.Add(PlanId(p)); }
    }

    // ---------------------------------------------------------------- what the page asks
    public static Dictionary<string, object> Status()
    {
        lock (Lock)
            return new Dictionary<string, object> {
                { "me", new Dictionary<string, object> { { "name", data.Me.Name }, { "avatar", data.Me.Avatar }, { "trainer", data.Me.Trainer }, { "code", MyCode }, { "since", data.Me.Created } } },
                { "relays", SoulLink.RelaysUp },
                { "friends", data.Friends.Select(f => (object)new Dictionary<string, object> { { "id", f.Id }, { "name", f.Name ?? "…" }, { "avatar", f.Avatar ?? "🙂" }, { "trainer", f.Trainer },
                    { "status", f.Status }, { "heard", f.LastHeard }, { "online", f.Status == "friend" && PresenceOf(f) != "offline" }, { "playing", f.Status == "friend" && PresenceOf(f) == "playing" },
                    { "rooms", f.Rooms.Where(r => !r.Gone).Select(r => (object)RoomStatus(r)).ToList() } }).ToList() } };
    }
    // one room for the page: the partner's waiting plan, and every run of the room – my half and theirs – newest first
    static Dictionary<string, object> RoomStatus(FriendRoom r)
    {
        try { foreach (RoomRun x in r.Runs.Where(x => !x.Gone).ToList()) if (Watcher.RunFolderGone(x.Run)) SoulLink.RunDeleted(x.Run); }   // deleted outside the app
        catch { }
        Dictionary<string, object> d = new Dictionary<string, object> { { "id", r.Id }, { "name", r.Name }, { "mine", r.Owner == data.Me.Id }, { "created", r.Created }, { "slot", MySlot(r) } };
        Dictionary<string, object> p;
        if (roomPlans.TryGetValue(r.Id, out p)) d["plan"] = PlanInfo(p);
        List<Dictionary<string, object>> theirs;
        if (!theirRuns.TryGetValue(r.Id, out theirs)) theirs = new List<Dictionary<string, object>>();
        List<Dictionary<string, object>> runs = new List<Dictionary<string, object>>();
        foreach (string pair in r.Runs.Select(x => x.Pair).Concat(theirs.Select(t => t["pair"] as string)).Where(x => x != null).Distinct().ToList())
        {
            RoomRun m = r.Runs.FirstOrDefault(x => x.Pair == pair);
            Dictionary<string, object> t = theirs.FirstOrDefault(x => (x["pair"] as string) == pair);
            bool myLive = m != null && !m.Gone, theirLive = t != null && !IsGone(t);
            if (!myLive && !theirLive) continue;                        // deleted on both sides: gone from the room
            Dictionary<string, object> e = new Dictionary<string, object> { { "pair", pair } };
            long at = m != null ? m.At : 0;
            if (m != null) e["me"] = new Dictionary<string, object> { { "run", myLive ? m.Run : null }, { "gone", m.Gone }, { "name", m.Name }, { "st", myLive ? SoulLink.RunSummary(m.Run) : null } };
            if (t != null)
            {
                Dictionary<string, object> st = t.ContainsKey("st") ? t["st"] as Dictionary<string, object> : null;
                if (myLive && theirLive) { Dictionary<string, object> live = SoulLink.PartnerSummary(m.Run); if (live != null && !live.ContainsKey("gone") && live.ContainsKey("runName")) st = live; }   // fresher: through the link
                e["them"] = new Dictionary<string, object> { { "name", t.ContainsKey("name") ? t["name"] : null }, { "gone", !theirLive }, { "st", theirLive ? st : null } };
                try { at = Math.Max(at, Convert.ToInt64(t["at"])); } catch { }
            }
            e["at"] = at;
            if (!myLive) { Dictionary<string, object> bp = PlanFor(r.Id, pair); if (bp != null) e["build"] = PlanInfo(bp); }   // I can build my half (again)
            runs.Add(e);
        }
        d["runs"] = runs.OrderByDescending(x => Convert.ToInt64(x["at"])).Select(x => (object)x).ToList();
        d["known"] = theirRuns.ContainsKey(r.Id);
        return d;
    }
    public static void SetProfile(string name, string avatar, string trainer = null)
    {
        lock (Lock) { if (name != null) data.Me.Name = Clean(name, data.Me.Name); if (avatar != null) data.Me.Avatar = Clean(avatar, data.Me.Avatar, 4); if (trainer != null) data.Me.Trainer = TrainerId(trainer); }
        Save(); Resend();
    }
    public static void Add(string code)
    {
        string c = (code ?? "").Trim().ToUpperInvariant(), id, secret;
        if (!c.StartsWith("WESHF")) throw new InvalidDataException("That isn't a friend code (it starts with WESHF-).");
        if (!SoulLink.ParseCode("WESH" + c.Substring(5), out id, out secret)) throw new InvalidDataException("That friend code isn't complete.");
        if (id == data.Me.Id) throw new InvalidDataException("That's your own code.");
        FriendInfo f;
        lock (Lock)
        {
            f = data.Friends.FirstOrDefault(x => x.Id == id);
            data.Removed.Remove(id);                                    // added again on purpose
            if (f == null) { f = new FriendInfo { Id = id, Secret = secret, Status = "sent", Added = Now() }; data.Friends.Add(f); }
            else if (f.Status == "incoming") f.Status = "friend";
            f.Secret = secret;
        }
        Save(); Send(f); SubPresence(f);
    }
    public static void Accept(string id)
    {
        FriendInfo f;
        lock (Lock) { f = data.Friends.FirstOrDefault(x => x.Id == id); if (f == null) throw new InvalidDataException("not found"); f.Status = "friend"; }
        Save(); Send(f);
        List<FriendRoom> rooms; lock (Lock) rooms = f.Rooms.ToList();
        foreach (FriendRoom r in rooms) SoulLink.SubscribeAll(SoulLink.RoomTopic(r.Id) + "/#");
    }
    public static void Remove(string id)
    {
        FriendInfo f;
        lock (Lock) { f = data.Friends.FirstOrDefault(x => x.Id == id); if (f == null) return; data.Friends.Remove(f); if (!data.Removed.Contains(id)) data.Removed.Add(id); }
        Save(); Send(f, true);
        SoulLink.PublishAll(Inbox(data.Me.Id) + "/" + H("from:" + id), new byte[0], true);   // their stored message in my inbox goes too
    }
    public static string CreateRoom(string friendId, string name)
    {
        FriendInfo f; FriendRoom r;
        lock (Lock)
        {
            f = data.Friends.FirstOrDefault(x => x.Id == friendId && x.Status == "friend");
            if (f == null) throw new InvalidDataException("Rooms are for friends who accepted.");
            r = new FriendRoom { Id = Rand(8), Secret = Rand(16), Name = Clean(name, data.Me.Name + " & " + f.Name, 40), Owner = data.Me.Id, Created = Now() };
            f.Rooms.Add(r);
        }
        Save(); Send(f);
        SoulLink.SubscribeAll(SoulLink.RoomTopic(r.Id) + "/#");
        return r.Id;
    }
    // either of us can rename a room; the partner gets the new name with my next message (now)
    public static void RenameRoom(string roomId, string name)
    {
        FriendInfo f = null;
        lock (Lock)
            foreach (FriendInfo x in data.Friends) foreach (FriendRoom r in x.Rooms)
                if (r.Id == roomId && !r.Gone) { r.Name = Clean(name, r.Name, 40); r.NameAt = Now(); f = x; }
        if (f == null) throw new InvalidDataException("That room doesn't exist (any more).");
        Save(); Send(f);
    }
    public static void RemoveRoom(string roomId)
    {
        FriendInfo f = null;
        lock (Lock)
            foreach (FriendInfo x in data.Friends) foreach (FriendRoom r in x.Rooms) if (r.Id == roomId) { r.Gone = true; f = x; }
        if (f == null) return;
        foreach (LinkInfo l in SoulLink.RoomLinks(roomId)) SoulLink.Leave(l.Run);   // its runs go back to the Play page, unlinked
        Save(); Send(f);
    }
    // a run joins a room: one of the room's runs (pair: building my half of an existing one; else a new one, and my partner
    // is asked to build theirs – replaces: the room run a restart follows on from)
    public static string LinkRun(string run, string roomId, bool follow, string pair = null, Dictionary<string, object> plan = null, string replaces = null)
    {
        FriendRoom r = RoomById(roomId);
        if (r == null) throw new InvalidDataException("That room doesn't exist (any more).");
        if (pair == null) pair = Rand(4);
        lock (Lock)
        {
            RoomRun old = r.Runs.FirstOrDefault(x => x.Pair == pair);
            foreach (FriendRoom o in data.Friends.SelectMany(f => f.Rooms)) o.Runs.RemoveAll(x => x.Run == run || (o == r && x.Pair == pair));
            r.Runs.Add(new RoomRun { Pair = pair, Run = run, Name = RunName(run), At = old != null ? old.At : Now(), Plan = plan ?? (old != null ? old.Plan : null) });
        }
        Save();
        SoulLink.LinkRoom(run, r.Id, r.Secret, MySlot(r), data.Me.Name, pair);
        if (!follow) Watcher.RoomPublishPlan(run, replaces);                 // I started it: my partner is asked to build the same
        lastRunsTick = DateTime.MinValue;
        return pair;
    }
}
