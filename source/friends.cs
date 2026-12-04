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

class FriendRoom { public string Id, Secret, Name, Owner; public long Created, Seen, PlanSeen; public bool Gone; }
class FriendInfo { public string Id, Secret, Name, Avatar, Status; public long Added, LastHeard; public List<FriendRoom> Rooms = new List<FriendRoom>(); }   // Status: friend / sent / incoming
class ProfileInfo { public string Id, Secret, Name, Avatar; public long Created; public Dictionary<string, object> Stats = new Dictionary<string, object>(); }
class FriendsFile { public ProfileInfo Me; public List<FriendInfo> Friends = new List<FriendInfo>(); }

static class Friends
{
    public const string InboxPrefix = "weshonator/v1/inbox/";
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
    static readonly object Lock = new object();
    static FriendsFile data;
    static string FileName { get { return Path.Combine(Paths.Home, "friends.json"); } }
    // a room's partner state that arrived while I have no run in it yet: room id -> (name, attempt, info)
    static readonly Dictionary<string, Dictionary<string, object>> roomPending = new Dictionary<string, Dictionary<string, object>>();
    // the partner's newest run plan per room (their game + randomizer settings + seed), not answered yet
    static readonly Dictionary<string, Dictionary<string, object>> roomPlans = new Dictionary<string, Dictionary<string, object>>();

    static long Now() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds; }
    static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }
    static string Rand(int n) { byte[] b = new byte[n]; using (RandomNumberGenerator r = RandomNumberGenerator.Create()) r.GetBytes(b); return Hex(b); }
    static string H(string s) { using (SHA256 h = SHA256.Create()) return Hex(h.ComputeHash(Encoding.UTF8.GetBytes(s))).Substring(0, 32); }
    static string Inbox(string id) { return InboxPrefix + H("inbox:" + id); }

    public static void Start()
    {
        Load();
        SoulLink.SubscribeAll(Inbox(data.Me.Id) + "/#");
        foreach (FriendRoom r in AllRooms()) SoulLink.SubscribeAll(SoulLink.RoomTopic(r.Id) + "/#");
        Resend();
    }
    static void Load()
    {
        lock (Lock)
        {
            try { if (File.Exists(FileName)) data = Json.Deserialize<FriendsFile>(File.ReadAllText(FileName)); } catch (Exception e) { Log.Write("friends file unreadable: " + e.Message); }
            if (data == null) data = new FriendsFile();
            if (data.Friends == null) data.Friends = new List<FriendInfo>();
            if (data.Me == null || string.IsNullOrEmpty(data.Me.Id))
            {
                data.Me = new ProfileInfo { Id = Rand(8), Secret = Rand(16), Name = "Trainer", Avatar = "⚡", Created = Now() };
                Save();
            }
            if (data.Me.Stats == null) data.Me.Stats = new Dictionary<string, object>();
        }
    }
    static void Save() { try { lock (Lock) { File.WriteAllText(FileName + ".tmp", Json.Serialize(data)); File.Copy(FileName + ".tmp", FileName, true); File.Delete(FileName + ".tmp"); } } catch (Exception e) { Log.Write("friends save: " + e.Message); } }
    static IEnumerable<FriendRoom> AllRooms() { lock (Lock) return data.Friends.Where(f => f.Status == "friend").SelectMany(f => f.Rooms).Where(r => !r.Gone).ToList(); }

    public static string MyCode { get { return "WESHF" + SoulLink.MakeCode(data.Me.Id, data.Me.Secret).Substring(4); } }
    public static string MyName { get { return data == null ? null : data.Me.Name; } }

    // ---------------------------------------------------------------- publishing my side to a friend's inbox
    static void Send(FriendInfo f, bool gone = false)
    {
        string topic = Inbox(f.Id) + "/" + H("from:" + data.Me.Id);
        if (gone) { SoulLink.PublishAll(topic, new byte[0], true); return; }       // an empty retained message deletes mine there
        Dictionary<string, object> m = new Dictionary<string, object> {
            { "id", data.Me.Id }, { "secret", data.Me.Secret }, { "name", data.Me.Name }, { "avatar", data.Me.Avatar }, { "at", Now() },
            { "rooms", f.Rooms.Select(r => (object)new Dictionary<string, object> { { "id", r.Id }, { "secret", r.Secret }, { "name", r.Name }, { "owner", r.Owner }, { "created", r.Created }, { "gone", r.Gone } }).ToList() } };
        SoulLink.PublishAll(topic, SoulLink.Seal(f.Secret, Json.Serialize(m)), true);
    }
    public static void Resend() { if (data == null) return; List<FriendInfo> l; lock (Lock) l = data.Friends.Where(f => f.Status != "incoming").ToList(); foreach (FriendInfo f in l) Send(f); }
    // now and then: everything again (retained, tiny) – a message that got lost (relay down at that moment) still arrives
    static DateTime lastResend = DateTime.UtcNow;
    public static void Tick()
    {
        if (data == null || (DateTime.UtcNow - lastResend).TotalSeconds < 60) return;
        lastResend = DateTime.UtcNow;
        try { Resend(); } catch (Exception e) { Log.Write("friends resend: " + e.Message); }
    }

    // something in my inbox: a friend's side (profile + shared rooms), or a request from someone new
    public static void Received(string topic, byte[] payload)
    {
        if (data == null || !topic.StartsWith(Inbox(data.Me.Id) + "/")) return;
        if (payload == null || payload.Length == 0) return;
        string json = SoulLink.Open(data.Me.Secret, payload);
        if (json == null) return;
        Dictionary<string, object> m;
        try { m = Json.Deserialize<Dictionary<string, object>>(json); } catch { return; }
        string id = m.ContainsKey("id") ? m["id"] as string : null, secret = m.ContainsKey("secret") ? m["secret"] as string : null;
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(secret) || id == data.Me.Id || topic != Inbox(data.Me.Id) + "/" + H("from:" + id)) return;
        bool becameFriend = false; List<FriendRoom> newRooms = new List<FriendRoom>();
        lock (Lock)
        {
            FriendInfo f = data.Friends.FirstOrDefault(x => x.Id == id);
            if (f == null) { f = new FriendInfo { Id = id, Status = "incoming", Added = Now() }; data.Friends.Add(f); }
            else if (f.Status == "sent") { f.Status = "friend"; becameFriend = true; }
            f.Secret = secret; f.LastHeard = Now();
            f.Name = Clean(m.ContainsKey("name") ? m["name"] as string : null, "Friend");
            f.Avatar = Clean(m.ContainsKey("avatar") ? m["avatar"] as string : null, "🙂", 4);
            if (m.ContainsKey("rooms") && m["rooms"] is System.Collections.ArrayList)
                foreach (Dictionary<string, object> r in (System.Collections.ArrayList)m["rooms"])
                {
                    string rid = r["id"] as string, rs = r["secret"] as string;
                    if (string.IsNullOrEmpty(rid) || string.IsNullOrEmpty(rs)) continue;
                    FriendRoom mine = f.Rooms.FirstOrDefault(x => x.Id == rid);
                    bool gone = r.ContainsKey("gone") && r["gone"] is bool && (bool)r["gone"];
                    if (mine == null) { if (gone) continue; mine = new FriendRoom { Id = rid, Secret = rs, Owner = r["owner"] as string, Created = r.ContainsKey("created") ? Convert.ToInt64(r["created"]) : Now() }; f.Rooms.Add(mine); newRooms.Add(mine); }
                    mine.Name = Clean(r["name"] as string, "Our room", 40);
                    if (gone) mine.Gone = true;
                }
        }
        Save();
        foreach (FriendRoom r in newRooms) SoulLink.SubscribeAll(SoulLink.RoomTopic(r.Id) + "/#");
        if (becameFriend) Log.Write("friends: now friends with " + id);
    }
    static string Clean(string s, string fallback, int max = 24) { s = (s ?? "").Trim(); return s.Length == 0 ? fallback : s.Length > max ? s.Substring(0, max) : s; }

    // a room's state from the partner while I have no run linked to it: remember a new attempt, to ask me
    public static bool RoomState(string topic, byte[] payload)
    {
        foreach (FriendRoom r in AllRooms())
        {
            string t = SoulLink.RoomTopic(r.Id);
            if (!topic.StartsWith(t + "/") || !topic.EndsWith("/state")) continue;
            string mySlot = r.Owner == data.Me.Id ? "p1" : "p2";
            if (topic.StartsWith(t + "/" + mySlot + "/") || SoulLink.RoomLink(r.Id) != null) return true;
            string json = payload == null || payload.Length == 0 ? null : SoulLink.Open(r.Secret, payload);
            if (json == null) return true;
            Dictionary<string, object> st = Json.Deserialize<Dictionary<string, object>>(json);
            long pa = 0; try { if (st.ContainsKey("attempt")) pa = Convert.ToInt64(st["attempt"]); } catch { }
            lock (Lock)
            {
                if (pa > r.Seen && pa > r.Created)
                    roomPending[r.Id] = new Dictionary<string, object> { { "room", r.Id }, { "roomName", r.Name }, { "name", st.ContainsKey("name") ? st["name"] : "Your friend" },
                        { "attempt", pa }, { "kind", "new" }, { "lib", st.ContainsKey("lib") ? st["lib"] : null }, { "game", st.ContainsKey("game") ? st["game"] : null }, { "runName", st.ContainsKey("runName") ? st["runName"] : null } };
                else roomPending.Remove(r.Id);
            }
            return true;
        }
        return false;
    }
    public static List<object> Pending()
    {
        lock (Lock)
        {
            List<object> l = roomPlans.Values.Select(p => (object)PlanInfo(p)).ToList();
            l.AddRange(roomPending.Values.Where(p => SoulLink.RoomLink((string)p["room"]) == null && !roomPlans.ContainsKey((string)p["room"])).Select(p => (object)p));
            return l;
        }
    }
    public static bool HasPlan(string roomId) { lock (Lock) return roomId != null && roomPlans.ContainsKey(roomId); }

    // ---------------------------------------------------------------- run plans: the host's settings for the partner
    // Whoever builds (or restarts) a run in a room publishes its plan there: the game, every randomizer setting, and
    // the seed when both should play the same one. The partner is asked once and builds the same with one click.
    static FriendRoom RoomById(string roomId) { lock (Lock) return data.Friends.Where(f => f.Status == "friend").SelectMany(f => f.Rooms).FirstOrDefault(x => x.Id == roomId && !x.Gone); }
    static string MySlot(FriendRoom r) { return r.Owner == data.Me.Id ? "p1" : "p2"; }
    public static void PublishPlan(string roomId, Dictionary<string, object> plan)
    {
        FriendRoom r = RoomById(roomId);
        if (r == null) return;
        plan["id"] = Rand(6); plan["at"] = Now(); plan["name"] = data.Me.Name;
        SoulLink.PublishAll(SoulLink.RoomTopic(r.Id) + "/" + MySlot(r) + "/plan", SoulLink.Seal(r.Secret, Json.Serialize(plan)), true);
        Log.Write("room " + r.Id + ": run plan sent (" + plan["gameName"] + ", seed " + plan["seedMode"] + ")");
    }
    public static void ReceivedPlan(string topic, byte[] payload)
    {
        if (data == null || payload == null || payload.Length == 0) return;
        foreach (FriendRoom r in AllRooms())
        {
            string t = SoulLink.RoomTopic(r.Id);
            if (!topic.StartsWith(t + "/") || topic == t + "/" + MySlot(r) + "/plan") continue;
            string json = SoulLink.Open(r.Secret, payload);
            if (json == null) return;
            Dictionary<string, object> p;
            try { p = Json.Deserialize<Dictionary<string, object>>(json); } catch { return; }
            long at = 0, att = 0;
            try { at = Convert.ToInt64(p["at"]); if (p.ContainsKey("attempt")) att = Convert.ToInt64(p["attempt"]); } catch { return; }
            LinkInfo mine = SoulLink.RoomLink(r.Id);
            lock (Lock)
            {
                // answered already, or my run in the room already follows that attempt (or a newer one)
                if (at <= r.PlanSeen || (mine != null && att > 0 && mine.Seen >= att)) { roomPlans.Remove(r.Id); return; }
                p["room"] = r.Id; p["roomName"] = r.Name;
                roomPlans[r.Id] = p;
            }
            return;
        }
    }
    static Dictionary<string, object> PlanInfo(Dictionary<string, object> p)
    {
        LinkInfo mine = SoulLink.RoomLink((string)p["room"]);
        Dictionary<string, object> d = new Dictionary<string, object> { { "kind", "plan" } };
        foreach (string k in new[] { "room", "roomName", "name", "game", "gameName", "runName", "seedMode", "ds", "changed", "at" }) if (p.ContainsKey(k)) d[k] = p[k];
        if (mine != null) d["run"] = mine.Run;
        return d;
    }
    public static Dictionary<string, object> Plan(string roomId) { lock (Lock) { Dictionary<string, object> p; return roomPlans.TryGetValue(roomId ?? "", out p) ? p : null; } }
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
            roomPlans.Remove(roomId); roomPending.Remove(roomId);
        }
        Save();
    }
    public static long RoomPendingAttempt(string roomId) { lock (Lock) { Dictionary<string, object> p; return roomPending.TryGetValue(roomId, out p) ? Convert.ToInt64(p["attempt"]) : 0; } }
    public static void DismissRoom(string roomId)
    {
        if (HasPlan(roomId)) { PlanDone(roomId); LinkInfo l = SoulLink.RoomLink(roomId); if (l != null) SoulLink.Dismiss(l.Run); return; }
        lock (Lock)
        {
            Dictionary<string, object> p;
            FriendRoom r = data.Friends.SelectMany(f => f.Rooms).FirstOrDefault(x => x.Id == roomId);
            if (r != null && roomPending.TryGetValue(roomId, out p)) r.Seen = Math.Max(r.Seen, Convert.ToInt64(p["attempt"]));
            roomPending.Remove(roomId);
        }
        Save();
    }

    // ---------------------------------------------------------------- what the page asks
    public static Dictionary<string, object> Status()
    {
        lock (Lock)
            return new Dictionary<string, object> {
                { "me", new Dictionary<string, object> { { "name", data.Me.Name }, { "avatar", data.Me.Avatar }, { "code", MyCode }, { "since", data.Me.Created } } },
                { "relays", SoulLink.RelaysUp },
                { "friends", data.Friends.Select(f => (object)new Dictionary<string, object> { { "id", f.Id }, { "name", f.Name ?? "…" }, { "avatar", f.Avatar ?? "🙂" }, { "status", f.Status }, { "heard", f.LastHeard },
                    { "rooms", f.Rooms.Where(r => !r.Gone).Select(r => { LinkInfo l = SoulLink.RoomLink(r.Id); return (object)new Dictionary<string, object> { { "id", r.Id }, { "name", r.Name }, { "mine", r.Owner == data.Me.Id }, { "run", l == null ? null : l.Run } }; }).ToList() } }).ToList() } };
    }
    public static void SetProfile(string name, string avatar)
    {
        lock (Lock) { if (name != null) data.Me.Name = Clean(name, data.Me.Name); if (avatar != null) data.Me.Avatar = Clean(avatar, data.Me.Avatar, 4); }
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
            if (f == null) { f = new FriendInfo { Id = id, Secret = secret, Status = "sent", Added = Now() }; data.Friends.Add(f); }
            else if (f.Status == "incoming") f.Status = "friend";
            f.Secret = secret;
        }
        Save(); Send(f);
    }
    public static void Accept(string id)
    {
        FriendInfo f;
        lock (Lock) { f = data.Friends.FirstOrDefault(x => x.Id == id); if (f == null) throw new InvalidDataException("not found"); f.Status = "friend"; }
        Save(); Send(f);
        foreach (FriendRoom r in f.Rooms) SoulLink.SubscribeAll(SoulLink.RoomTopic(r.Id) + "/#");
    }
    public static void Remove(string id)
    {
        FriendInfo f;
        lock (Lock) { f = data.Friends.FirstOrDefault(x => x.Id == id); if (f == null) return; data.Friends.Remove(f); }
        Save(); Send(f, true);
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
    public static void RemoveRoom(string roomId)
    {
        FriendInfo f = null;
        lock (Lock)
            foreach (FriendInfo x in data.Friends) foreach (FriendRoom r in x.Rooms) if (r.Id == roomId) { r.Gone = true; f = x; }
        if (f == null) return;
        LinkInfo l = SoulLink.RoomLink(roomId);
        if (l != null) SoulLink.Leave(l.Run);
        Save(); Send(f);
    }
    // a run joins a room: linked through it, no code (follow: it answers the partner's new run there)
    public static void LinkRun(string run, string roomId, bool follow, long followAttempt = 0)
    {
        FriendRoom r;
        lock (Lock) r = data.Friends.Where(f => f.Status == "friend").SelectMany(f => f.Rooms).FirstOrDefault(x => x.Id == roomId && !x.Gone);
        if (r == null) throw new InvalidDataException("That room doesn't exist (any more).");
        long their = followAttempt;
        if (follow && their == 0)
        {
            LinkInfo old = SoulLink.RoomLink(roomId);
            their = old != null ? SoulLink.PendingAttempt(old.Run) : 0;
            if (their == 0) their = RoomPendingAttempt(roomId);
        }
        lock (Lock) { roomPending.Remove(roomId); if (their > 0) r.Seen = Math.Max(r.Seen, their); }
        Save();
        SoulLink.LinkRoom(run, r.Id, r.Secret, r.Owner == data.Me.Id ? "p1" : "p2", data.Me.Name, their);
        if (!follow && their == 0) Watcher.RoomPublishPlan(run);           // I started it: my partner is asked to build the same
    }
}
