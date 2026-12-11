// Co-op story battles (Gen 5 doubles, research build): two players, two games, one double battle. Both games run the same
// battle in lockstep; each player picks only for their own Pokémon with the game's own menu (host: left, partner: right),
// the other side's choice comes over the link and is written into the game. Nothing random happens while the menus are
// open (the battle RNG only moves during the turn), so the games stay identical as long as both get the same two actions.
//
// The battle client's block (Black 2 / White 2 / Volt White 2, found by its "btl_client.c" heap name, B = name + 0x1C):
//   B+0x000 battler list: a header, our 6 in battle order (+4 left, +8 right on the field), our count, the foes' 6, their count;
//          battler +0x0E max HP, +0x10 HP
//   B+0x004 current battler, B+0x008 current action slot, B+0x058 current index (what the menu shows)
//   B+0x120 bytes: how many to choose, current, how many chosen, flag      B+0x128 u32 actions[]
//       action: bits 0-3 kind (1 fight, 3 switch), 4-6 target (6 = not picked yet), 7+ move id / battle party index
//   B+0x194 reserved switch-ins (battle party index each), B+0x19A how many – a reserved Pokémon shows "STAND BY"
// A round: the host's game is told only one Pokémon needs a choice (count 1); the partner's skips to the right Pokémon.
// When a player's choice is complete (about 20 frames before the turn would start) their game holds; the host sends "GO"
// with both actions once it has both, and both games write them in and carry on. Taking a choice back reloads the
// snapshot made when the round started (the menus open again). The host decides every race.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

interface ICoopLink { void Send(string msg); string Poll(); bool PartnerHere { get; } int Restarts { get; } }

// a room's run: through the tray (its local endpoint, sync.txt) and the room's relays to the partner's tray and game.
// Every message gets this game's session id and a running number; the other side puts them back in order (each relay
// delivers its own copy – the tray drops duplicates – and relays can be a moment apart). A heartbeat every 3 seconds
// tells each game whether the other one is running.
class TrayCoopLink : ICoopLink
{
    readonly string run, session;
    readonly Queue<string> outgoing = new Queue<string>(), incoming = new Queue<string>();
    readonly Dictionary<long, string> early = new Dictionary<long, string>();   // arrived before the one it follows
    readonly Dictionary<long, string> sentLog = new Dictionary<long, string>();  // what this game sent, for the partner to ask again
    readonly Queue<string> resend = new Queue<string>();       // ready-made lines asked for again (their own numbers)
    DateTime askedAt = DateTime.MinValue; long theirLast;     // last time this game asked for missing ones / the partner's last number
    // testing: WESH_COOP_DROP="3,9" – these message numbers aren't sent the first time (lost on every relay)
    readonly HashSet<long> drop = new HashSet<long>((Environment.GetEnvironmentVariable("WESH_COOP_DROP") ?? "").Split(',').Select(x => { long v; return long.TryParse(x, out v) ? v : 0; }).Where(v => v > 0));
    readonly object gate = new object();
    string port, token, theirSession; long next = 1, sent, after = -1;
    DateTime heard = DateTime.MinValue, earlySince = DateTime.MinValue, lastBeat = DateTime.MinValue;
    public string Slot;                                          // "p1" (the room's owner: the host) / "p2", once the tray answered
    public TrayCoopLink(string run)
    {
        this.run = run;
        session = Guid.NewGuid().ToString("N").Substring(0, 8);
        new Thread(Loop) { IsBackground = true, Name = "co-op link" }.Start();
    }
    readonly DateTime started = DateTime.UtcNow;
    public bool PartnerHere { get { lock (gate) return (DateTime.UtcNow - heard).TotalSeconds < 10 || (DateTime.UtcNow - started).TotalSeconds < 10; } }   // just started: no heartbeat yet
    int restarts;
    public int Restarts { get { lock (gate) return restarts; } }   // how often the partner's game started again
    public void Send(string msg) { lock (gate) outgoing.Enqueue(msg); }
    public string Poll() { lock (gate) return incoming.Count > 0 ? incoming.Dequeue() : null; }

    string Http(string path, string body)
    {
        if (port == null)
        {
            string[] p = File.ReadAllText(Path.Combine(Paths.Home, "sync.txt")).Trim().Split(' ');
            port = p[0]; token = p[1];
        }
        var r = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + path + "?t=" + token + "&run=" + Uri.EscapeDataString(run) + (body == null ? "&after=" + Math.Max(after, 0) : ""));
        r.Timeout = 3000; r.Proxy = null;
        if (body != null)
        {
            r.Method = "POST";
            byte[] b = Encoding.UTF8.GetBytes(body);
            r.ContentLength = b.Length;
            using (Stream st = r.GetRequestStream()) st.Write(b, 0, b.Length);
        }
        using (var resp = (HttpWebResponse)r.GetResponse())
        using (var rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) return rd.ReadToEnd();
    }

    void Loop()
    {
        var json = new System.Web.Script.Serialization.JavaScriptSerializer();
        int fails = 0;
        while (true)
        {
            try
            {
                string msg = null, line = null;
                lock (gate)
                {
                    if (resend.Count > 0) line = resend.Dequeue();
                    else if (outgoing.Count > 0) msg = outgoing.Dequeue();
                    else line = Ask();
                }
                if (line == null && msg == null && (DateTime.UtcNow - lastBeat).TotalSeconds >= 3) msg = "";   // heartbeat: number 0, then the last one sent
                if (msg != null)
                {
                    if (msg == "") line = session + " 0 " + sent;
                    else
                    {
                        line = session + " " + (++sent) + " " + msg;
                        lock (gate) { sentLog[sent] = line; sentLog.Remove(sent - 1000); }
                        if (drop.Remove(sent)) { Log.Write("test: message " + sent + " dropped"); line = null; }
                    }
                }
                if (line != null || msg != null)
                {
                    lastBeat = DateTime.UtcNow;
                    if (line != null) Http("/link/coop", line);
                    continue;                                    // send everything waiting first
                }
                var d = json.Deserialize<Dictionary<string, object>>(Http("/link/coops", null));
                if (Slot == null && d.ContainsKey("slot")) Slot = d["slot"] as string;
                bool first = after < 0;
                after = Convert.ToInt64(d["seq"]);
                if (!first)                                       // what the tray held from before this game started is old news
                    foreach (Dictionary<string, object> m in (System.Collections.ArrayList)d["list"]) Arrived(m["data"] as string);
                fails = 0;
            }
            catch (Exception e) { if (fails++ % 50 == 0) Log.Write("co-op link: tray not reachable (" + e.Message + ")"); port = null; Thread.Sleep(500); }
            Thread.Sleep(15);
        }
    }

    // missing messages (one lost on every relay, or the newest one, which nothing after it gives away – the heartbeat says
    // how many there are): ask the partner's game for them again, at most once a second
    string Ask()
    {
        bool gap = early.Count > 0 ? (DateTime.UtcNow - earlySince).TotalSeconds > 0.5 : theirLast >= next;   // a gap: give the relays half a second to sort themselves out
        if (theirSession == null || !gap || (DateTime.UtcNow - askedAt).TotalSeconds < 1) return null;
        askedAt = DateTime.UtcNow;
        Log.Write("co-op link: message " + next + " missing, asking for it again");
        return session + " -1 " + theirSession + " " + next;
    }

    void Arrived(string data)
    {
        if (data == null) return;
        string[] p = data.Split(new[] { ' ' }, 3);
        long n;
        if (p.Length < 2 || !long.TryParse(p[1], out n)) return;
        lock (gate)
        {
            heard = DateTime.UtcNow;
            if (n == -1)
            {   // the partner asks for this game's messages again, from a number on
                string[] q = p.Length >= 3 ? p[2].Split(' ') : new string[0]; long from;
                if (q.Length == 2 && q[0] == session && long.TryParse(q[1], out from))
                {
                    int k = 0;
                    for (long i = from; i <= sent && k < 50; i++, k++) { string l; if (sentLog.TryGetValue(i, out l)) resend.Enqueue(l); }
                    Log.Write("co-op link: the partner missed message " + from + ", sending " + k + " again");
                }
                return;
            }
            long last;
            if (p[0] != theirSession)
            {   // their game: first heard of (or started again) – what it sent before this game listened is gone, so the
                // count starts here: at this message, or after the last one its heartbeat says it sent
                theirLast = 0;
                Log.Write(theirSession == null ? "co-op link: the partner's game is there" : "co-op link: the partner's game started again");
                if (theirSession != null) restarts++;
                theirSession = p[0]; early.Clear(); earlySince = DateTime.MinValue;
                next = n > 0 ? n : (p.Length >= 3 && long.TryParse(p[2], out last) ? last + 1 : 1);
            }
            if (n == 0 && p.Length >= 3 && long.TryParse(p[2], out last)) theirLast = last;
            if (n > theirLast) theirLast = n;
            if (n > 0 && p.Length >= 3 && n >= next)
            {
                early[n] = p[2];
                if (n > next && earlySince == DateTime.MinValue) earlySince = DateTime.UtcNow;
                while (early.ContainsKey(next)) { incoming.Enqueue(early[next]); early.Remove(next); next++; }
            }
            if (early.Count == 0) earlySince = DateTime.MinValue;
            else if ((DateTime.UtcNow - earlySince).TotalSeconds > 15)
            {   // one went missing and the partner's game couldn't send it again: carry on with what came after it
                long skipTo = early.Keys.Min();
                Log.Write("co-op link: message " + next + " never arrived, going on with " + skipTo);
                next = skipTo;
                while (early.ContainsKey(next)) { incoming.Enqueue(early[next]); early.Remove(next); next++; }
                earlySince = early.Count > 0 ? DateTime.UtcNow : DateTime.MinValue;
            }
        }
    }
}

// testing: two game windows on one PC, plain UDP on localhost
class UdpCoopLink : ICoopLink
{
    readonly UdpClient udp; readonly IPEndPoint peer;
    public UdpCoopLink(int myPort, int peerPort)
    {
        udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, myPort));
        peer = new IPEndPoint(IPAddress.Loopback, peerPort);
    }
    public void Send(string msg) { byte[] b = Encoding.UTF8.GetBytes(msg); try { udp.Send(b, b.Length, peer); } catch (SocketException) { } }
    public bool PartnerHere { get { return true; } }
    public int Restarts { get { return 0; } }
    // testing: WESH_COOP_LAG=ms holds every incoming message that long (a slow connection between two PCs)
    readonly int lag = LagSetting();
    readonly string[] lagOnly = (Environment.GetEnvironmentVariable("WESH_COOP_LAGMSG") ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
    static int LagSetting() { int ms; return int.TryParse(Environment.GetEnvironmentVariable("WESH_COOP_LAG") ?? "", out ms) ? ms : 0; }
    readonly Queue<KeyValuePair<long, string>> held = new Queue<KeyValuePair<long, string>>();
    readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    public string Poll()
    {
        try
        {
            while (udp.Available > 0)
            {
                IPEndPoint from = null;
                held.Enqueue(new KeyValuePair<long, string>(clock.ElapsedMilliseconds, Encoding.UTF8.GetString(udp.Receive(ref from))));
            }
        }
        catch (SocketException) { }
        if (held.Count == 0) return null;
        if (lagOnly.Length > 0)
        {   // testing: WESH_COOP_LAGMSG="WORD,…" delays only those messages, the rest go straight through
            foreach (var h in held.ToArray())
                if (!lagOnly.Contains(h.Value.Split(' ')[0]) || clock.ElapsedMilliseconds - h.Key >= lag)
                {
                    var keep = held.Where(x => !ReferenceEquals(x.Value, h.Value)).ToList(); held.Clear(); foreach (var k in keep) held.Enqueue(k);
                    return h.Value;
                }
            return null;
        }
        if (clock.ElapsedMilliseconds - held.Peek().Key < lag) return null;
        return held.Dequeue().Value;
    }
}

// Co-op battles as a patch to the game's battle code (research, WESH_COOP_MODE=patch; US White 2 battle overlay 167).
// The game itself treats the other player's Pokémon like one locked into a move (no menu for it), lets this player choose
// for their own as usual, and before the choices go to the battle it waits – battle still animating, the link-battle
// waiting indicator on – until the other player's choice is in its mailbox. Nothing is frozen or replayed: this class only
// installs the patch when a battle loads and passes the choices between the two mailboxes.
// Patch source: wesh-test/coop/patch/coop_patch.py (assembled with Keystone).
class CoopPatch
{
    const int PatchBase = 0x021FB8C0, Mail = 0x021FD000;
    static readonly byte[] PatchCode = { 0x38, 0xB5, 0x00, 0x92, 0x04, 0x1C, 0x0D, 0x1C, 0x28, 0x68, 0x01, 0x28, 0x06, 0xD0, 0x18, 0xD8, 0x01, 0x20, 0x28, 0x60, 0x60, 0x6D, 0xD3, 0xF7, 0xA3, 0xFC, 0x15, 0xE0, 0x60, 0x6D, 0xD3, 0xF7, 0xAF, 0xFC, 0x00, 0x28, 0x10, 0xD0, 0x02, 0x20, 0x28, 0x60, 0x20, 0x1C, 0x58, 0x30, 0x01, 0x21, 0x00, 0x9A, 0xD5, 0xF7, 0x1B, 0xF9, 0x21, 0x1C, 0x58, 0x31, 0x20, 0x1C, 0xB7, 0xF7, 0x26, 0xFE, 0x02, 0xE0, 0x60, 0x6D, 0xD4, 0xF7, 0x10, 0xFD, 0x38, 0xBD, 0x00, 0x00, 0x10, 0xB5, 0x06, 0x4B, 0x98, 0x61, 0xB8, 0xF7, 0xD1, 0xFE, 0x00, 0x28, 0x04, 0xD1, 0x03, 0x49, 0x09, 0x68, 0xA1, 0x42, 0x00, 0xD1, 0x01, 0x20, 0x10, 0xBD, 0x00, 0xBF, 0x00, 0xD0, 0x1F, 0x02, 0x25, 0x01, 0x00, 0x00, 0x2C, 0x01, 0x00, 0x00, 0x2E, 0x01, 0x00, 0x00, 0x29, 0x01, 0x00, 0x00, 0xB3, 0x01, 0x00, 0x00, 0x98, 0x01, 0x00, 0x00, 0x6D, 0x4E, 0xC6, 0x41, 0x73, 0x60, 0x00, 0x00, 0x69, 0x36, 0x1B, 0x02, 0x38, 0xB5, 0x04, 0x1C, 0xB8, 0xF7, 0xB0, 0xFE, 0x00, 0x28, 0x09, 0xD1, 0x05, 0x4D, 0x06, 0x4A, 0xA2, 0x5C, 0x29, 0x68, 0x91, 0x42, 0x03, 0xD1, 0xAC, 0x61, 0xEA, 0x60, 0x01, 0x20, 0x68, 0x60, 0x38, 0xBD, 0x00, 0xBF, 0x00, 0xD0, 0x1F, 0x02, 0x25, 0x01, 0x00, 0x00, 0x2C, 0x01, 0x00, 0x00, 0x2E, 0x01, 0x00, 0x00, 0x29, 0x01, 0x00, 0x00, 0xB3, 0x01, 0x00, 0x00, 0x98, 0x01, 0x00, 0x00, 0x6D, 0x4E, 0xC6, 0x41, 0x73, 0x60, 0x00, 0x00, 0x69, 0x36, 0x1B, 0x02, 0x38, 0xB5, 0x04, 0x1C, 0xB8, 0xF7, 0x8A, 0xFE, 0x00, 0x28, 0x06, 0xD1, 0x03, 0x4D, 0x04, 0x4A, 0xA2, 0x5C, 0x29, 0x68, 0x91, 0x42, 0x00, 0xD1, 0x01, 0x20, 0x38, 0xBD, 0x00, 0xD0, 0x1F, 0x02, 0x25, 0x01, 0x00, 0x00, 0x2C, 0x01, 0x00, 0x00, 0x2E, 0x01, 0x00, 0x00, 0x29, 0x01, 0x00, 0x00, 0xB3, 0x01, 0x00, 0x00, 0x98, 0x01, 0x00, 0x00, 0x6D, 0x4E, 0xC6, 0x41, 0x73, 0x60, 0x00, 0x00, 0x69, 0x36, 0x1B, 0x02, 0xF8, 0xB5, 0x04, 0x1C, 0x0E, 0x1C, 0x2F, 0x4D, 0xAC, 0x61, 0x30, 0x68, 0x00, 0x28, 0x05, 0xD1, 0x68, 0x69, 0x00, 0x28, 0x02, 0xD1, 0xE8, 0x69, 0x01, 0x30, 0xE8, 0x61, 0xA8, 0x6B, 0x00, 0x28, 0x0E, 0xD1, 0x68, 0x68, 0x00, 0x28, 0x46, 0xD0, 0x02, 0x28, 0x3B, 0xD0, 0x01, 0x20, 0x68, 0x61, 0x20, 0x1C, 0x29, 0x1C, 0x10, 0x31, 0xB8, 0x22, 0xFF, 0xF7, 0x52, 0xFF, 0x00, 0x20, 0xF8, 0xBD, 0x01, 0x28, 0x05, 0xD1, 0x02, 0x20, 0xA8, 0x63, 0x60, 0x6D, 0xD3, 0xF7, 0x01, 0xFC, 0xF5, 0xE7, 0x60, 0x6D, 0xD3, 0xF7, 0x05, 0xFC, 0x00, 0x28, 0xF0, 0xD0, 0x2F, 0x68, 0x01, 0x20, 0x47, 0x40, 0x19, 0x49, 0x67, 0x54, 0x20, 0x1C, 0x39, 0x1C, 0xB8, 0xF7, 0x1C, 0xFE, 0x1A, 0x49, 0x62, 0x5C, 0x12, 0x18, 0x62, 0x54, 0x15, 0x48, 0x20, 0x18, 0xB9, 0x00, 0x40, 0x18, 0xC2, 0xF7, 0x2E, 0xF9, 0x03, 0x28, 0x03, 0xD1, 0x15, 0x48, 0x20, 0x18, 0xB7, 0xF7, 0x82, 0xFF, 0x00, 0x20, 0xA8, 0x63, 0x68, 0x61, 0x28, 0x61, 0xE8, 0x69, 0x01, 0x38, 0xE8, 0x61, 0x20, 0x1C, 0x12, 0x49, 0xB6, 0xF7, 0x93, 0xFB, 0xCB, 0xE7, 0xE8, 0x68, 0x80, 0x00, 0x08, 0x49, 0x09, 0x18, 0xA8, 0x68, 0x60, 0x50, 0x00, 0x20, 0x68, 0x60, 0x28, 0x61, 0x00, 0x20, 0x68, 0x61, 0x20, 0x1C, 0x31, 0x1C, 0xB8, 0xF7, 0x4B, 0xFD, 0xF8, 0xBD, 0x00, 0xD0, 0x1F, 0x02, 0x25, 0x01, 0x00, 0x00, 0x2C, 0x01, 0x00, 0x00, 0x2E, 0x01, 0x00, 0x00, 0x29, 0x01, 0x00, 0x00, 0xB3, 0x01, 0x00, 0x00, 0x98, 0x01, 0x00, 0x00, 0x6D, 0x4E, 0xC6, 0x41, 0x73, 0x60, 0x00, 0x00, 0x69, 0x36, 0x1B, 0x02, 0xF8, 0xB5, 0x0D, 0x1C, 0xBA, 0xF7, 0x28, 0xFA, 0x0D, 0x4E, 0x31, 0x68, 0x49, 0x00, 0x00, 0x22, 0x00, 0x23, 0x00, 0x27, 0x82, 0x42, 0x08, 0xD2, 0xAC, 0x5C, 0x8C, 0x42, 0x01, 0xD1, 0x01, 0x27, 0x01, 0xE0, 0xEC, 0x54, 0x01, 0x33, 0x01, 0x32, 0xF4, 0xE7, 0xF7, 0x62, 0x00, 0x20, 0x00, 0x2B, 0x00, 0xD0, 0x01, 0x20, 0x30, 0x63, 0x01, 0x20, 0x30, 0x62, 0x18, 0x1C, 0xF8, 0xBD, 0x00, 0xBF, 0x00, 0xD0, 0x1F, 0x02, 0x25, 0x01, 0x00, 0x00, 0x2C, 0x01, 0x00, 0x00, 0x2E, 0x01, 0x00, 0x00, 0x29, 0x01, 0x00, 0x00, 0xB3, 0x01, 0x00, 0x00, 0x98, 0x01, 0x00, 0x00, 0x6D, 0x4E, 0xC6, 0x41, 0x73, 0x60, 0x00, 0x00, 0x69, 0x36, 0x1B, 0x02, 0x70, 0xB5, 0x05, 0x1C, 0x04, 0x9C, 0x07, 0x4E, 0x28, 0x1C, 0x82, 0xB0, 0x00, 0x94, 0xD3, 0xF7, 0x0D, 0xFC, 0x02, 0xB0, 0xF0, 0x6A, 0x00, 0x28, 0x02, 0xD0, 0x05, 0x49, 0x01, 0x20, 0x68, 0x54, 0x70, 0xBD, 0x00, 0xBF, 0x00, 0xD0, 0x1F, 0x02, 0x25, 0x01, 0x00, 0x00, 0x2C, 0x01, 0x00, 0x00, 0x2E, 0x01, 0x00, 0x00, 0x29, 0x01, 0x00, 0x00, 0xB3, 0x01, 0x00, 0x00, 0x98, 0x01, 0x00, 0x00, 0x6D, 0x4E, 0xC6, 0x41, 0x73, 0x60, 0x00, 0x00, 0x69, 0x36, 0x1B, 0x02, 0xF8, 0xB5, 0x00, 0x92, 0x04, 0x1C, 0x0E, 0x1C, 0x2A, 0x4D, 0x30, 0x68, 0x04, 0x28, 0x4B, 0xD1, 0x28, 0x6A, 0x00, 0x28, 0x48, 0xD0, 0x01, 0x28, 0x12, 0xD1, 0x28, 0x6B, 0x00, 0x28, 0x0A, 0xD0, 0x26, 0x49, 0x60, 0x58, 0x70, 0x22, 0x90, 0x43, 0x2A, 0x68, 0x01, 0x23, 0x5A, 0x40, 0x12, 0x01, 0x10, 0x43, 0x60, 0x50, 0xA8, 0x62, 0x68, 0x6A, 0x01, 0x30, 0x68, 0x62, 0x02, 0x20, 0x28, 0x62, 0x28, 0x6A, 0x03, 0x28, 0x0E, 0xD0, 0x04, 0x28, 0x26, 0xD0, 0x05, 0x28, 0x29, 0xD0, 0xE8, 0x6A, 0x00, 0x28, 0x26, 0xD0, 0x20, 0x1C, 0x3C, 0x21, 0x49, 0x19, 0xB7, 0x22, 0xFF, 0xF7, 0x70, 0xFE, 0x00, 0x20, 0xF8, 0xBD, 0x6A, 0x6B, 0x15, 0x48, 0x20, 0x18, 0xE4, 0x23, 0xE1, 0x58, 0x2F, 0x6B, 0x00, 0x2F, 0x03, 0xD1, 0x02, 0x60, 0x04, 0x21, 0xE1, 0x50, 0x12, 0xE0, 0x42, 0x50, 0x04, 0x31, 0xE1, 0x50, 0x01, 0x68, 0x42, 0x68, 0x4B, 0x06, 0x5B, 0x0F, 0x57, 0x06, 0x7F, 0x0F, 0x9F, 0x42, 0x07, 0xD2, 0x02, 0x60, 0x41, 0x60, 0x04, 0xE0, 0x00, 0x20, 0x30, 0x60, 0x68, 0x6A, 0x01, 0x38, 0x68, 0x62, 0x00, 0x20, 0x28, 0x62, 0xE8, 0x63, 0x20, 0x1C, 0x31, 0x1C, 0x00, 0x9A, 0xBA, 0xF7, 0x7D, 0xFA, 0xF8, 0xBD, 0x00, 0xD0, 0x1F, 0x02, 0x25, 0x01, 0x00, 0x00, 0x2C, 0x01, 0x00, 0x00, 0x2E, 0x01, 0x00, 0x00, 0x29, 0x01, 0x00, 0x00, 0xB3, 0x01, 0x00, 0x00, 0x98, 0x01, 0x00, 0x00, 0x6D, 0x4E, 0xC6, 0x41, 0x73, 0x60, 0x00, 0x00, 0x69, 0x36, 0x1B, 0x02, 0x07, 0x4B, 0x18, 0x6C, 0x0D, 0x49, 0x0E, 0x4A, 0x48, 0x43, 0x80, 0x18, 0x03, 0x0C, 0x48, 0x43, 0x80, 0x18, 0x03, 0x49, 0x08, 0x64, 0x00, 0x0C, 0x00, 0x04, 0x18, 0x43, 0x70, 0x47, 0x00, 0xBF, 0x00, 0xD0, 0x1F, 0x02, 0x25, 0x01, 0x00, 0x00, 0x2C, 0x01, 0x00, 0x00, 0x2E, 0x01, 0x00, 0x00, 0x29, 0x01, 0x00, 0x00, 0xB3, 0x01, 0x00, 0x00, 0x98, 0x01, 0x00, 0x00, 0x6D, 0x4E, 0xC6, 0x41, 0x73, 0x60, 0x00, 0x00, 0x69, 0x36, 0x1B, 0x02, 0x02, 0x22, 0x6B, 0xE7, 0x01, 0x22, 0x69, 0xE7 };
    static readonly int[] SiteAt = { 0x021B351C, 0x021B36CA, 0x021B386C, 0x021B4534, 0x021B615C, 0x021B6206, 0x021B5FEC, 0x021B5FF8 };
    static readonly byte[][] SiteOld = { new byte[] { 0x01, 0xF0, 0xCC, 0xF8 }, new byte[] { 0x00, 0xF0, 0xF5, 0xFF }, new byte[] { 0x00, 0xF0, 0x24, 0xFF }, new byte[] { 0x39, 0x45, 0x1B, 0x02 }, new byte[] { 0xFF, 0xF7, 0xE2, 0xFE }, new byte[] { 0x19, 0xF0, 0xAB, 0xF8 }, new byte[] { 0x2D, 0x61, 0x1B, 0x02 }, new byte[] { 0x2D, 0x61, 0x1B, 0x02 } };
    static readonly byte[][] SiteNew = { new byte[] { 0x48, 0xF0, 0xF6, 0xF9 }, new byte[] { 0x48, 0xF0, 0x41, 0xF9 }, new byte[] { 0x48, 0xF0, 0x96, 0xF8 }, new byte[] { 0xE1, 0xB9, 0x1F, 0x02 }, new byte[] { 0x45, 0xF0, 0xB6, 0xFC }, new byte[] { 0x45, 0xF0, 0x95, 0xFC }, new byte[] { 0xA5, 0xBC, 0x1F, 0x02 }, new byte[] { 0xA9, 0xBC, 0x1F, 0x02 } };
    static readonly int[] AiAt = { 0x0217F78A, 0x0217F846, 0x0217F862, 0x0217F994, 0x0217FB6E, 0x0217FC44, 0x0217FEB0, 0x02181A12, 0x021B2040 };
    static readonly byte[][] AiOld = { new byte[] { 0xC4, 0xF6, 0xE5, 0xFB }, new byte[] { 0xC4, 0xF6, 0x87, 0xFB }, new byte[] { 0xC4, 0xF6, 0x79, 0xFB }, new byte[] { 0xC4, 0xF6, 0xE0, 0xFA }, new byte[] { 0xC4, 0xF6, 0xF3, 0xF9 }, new byte[] { 0xC4, 0xF6, 0x88, 0xF9 }, new byte[] { 0xC4, 0xF6, 0x52, 0xF8 }, new byte[] { 0xC2, 0xF6, 0xA1, 0xFA }, new byte[] { 0x91, 0xF6, 0x8A, 0xFF } };
    static readonly byte[][] AiNew = { new byte[] { 0x7C, 0xF0, 0x67, 0xFA }, new byte[] { 0x7C, 0xF0, 0x09, 0xFA }, new byte[] { 0x7C, 0xF0, 0xFB, 0xF9 }, new byte[] { 0x7C, 0xF0, 0x62, 0xF9 }, new byte[] { 0x7C, 0xF0, 0x75, 0xF8 }, new byte[] { 0x7C, 0xF0, 0x0A, 0xF8 }, new byte[] { 0x7B, 0xF0, 0xD4, 0xFE }, new byte[] { 0x7A, 0xF0, 0x23, 0xF9 }, new byte[] { 0x49, 0xF0, 0x0C, 0xFE } };
    const int FieldBase = 0x021FC400, FMail = 0x021FCC00, PartyBuf = 0x021FBEC0;
    static readonly byte[] FieldCode = { 0x2E, 0x00, 0x2D, 0x00, 0xEC, 0xD2, 0xF8, 0xB6, 0x57, 0x00, 0x61, 0x00, 0x69, 0x00, 0x74, 0x00, 0x69, 0x00, 0x6E, 0x00, 0x67, 0x00, 0x20, 0x00, 0x66, 0x00, 0x6F, 0x00, 0x72, 0x00, 0x20, 0x00, 0x79, 0x00, 0x6F, 0x00, 0x75, 0x00, 0x72, 0x00, 0x20, 0x00, 0x70, 0x00, 0x61, 0x00, 0x72, 0x00, 0x74, 0x00, 0x6E, 0x00, 0x65, 0x00, 0x72, 0x00, 0x2E, 0x00, 0x2E, 0x00, 0x2E, 0x00, 0xFE, 0xFF, 0x50, 0x00, 0x72, 0x00, 0x65, 0x00, 0x73, 0x00, 0x73, 0x00, 0x20, 0x00, 0x42, 0x00, 0x20, 0x00, 0x74, 0x00, 0x6F, 0x00, 0x20, 0x00, 0x6C, 0x00, 0x65, 0x00, 0x61, 0x00, 0x76, 0x00, 0x65, 0x00, 0x2E, 0x00, 0xFF, 0xFF, 0x29, 0x00, 0x28, 0x00, 0xEC, 0xD2, 0xF8, 0xB6, 0x57, 0x00, 0x61, 0x00, 0x69, 0x00, 0x74, 0x00, 0x69, 0x00, 0x6E, 0x00, 0x67, 0x00, 0x20, 0x00, 0x66, 0x00, 0x6F, 0x00, 0x72, 0x00, 0x20, 0x00, 0x79, 0x00, 0x6F, 0x00, 0x75, 0x00, 0x72, 0x00, 0x20, 0x00, 0x70, 0x00, 0x61, 0x00, 0x72, 0x00, 0x74, 0x00, 0x6E, 0x00, 0x65, 0x00, 0x72, 0x00, 0x2E, 0x00, 0x2E, 0x00, 0x2E, 0x00, 0xFE, 0xFF, 0x50, 0x00, 0x6C, 0x00, 0x65, 0x00, 0x61, 0x00, 0x73, 0x00, 0x65, 0x00, 0x20, 0x00, 0x77, 0x00, 0x61, 0x00, 0x69, 0x00, 0x74, 0x00, 0x2E, 0x00, 0xFF, 0xFF, 0x00, 0x00, 0x05, 0x4B, 0x18, 0x68, 0x02, 0x28, 0x05, 0xD0, 0x03, 0x28, 0x03, 0xD0, 0x04, 0x28, 0x01, 0xD0, 0x00, 0x20, 0x70, 0x47, 0x01, 0x20, 0x70, 0x47, 0x00, 0xCC, 0x1F, 0x02, 0xC1, 0xC4, 0x1F, 0x02, 0x6D, 0x5D, 0x1A, 0x02, 0x00, 0xC4, 0x1F, 0x02, 0x64, 0x01, 0x00, 0x00, 0x09, 0x01, 0x00, 0x00, 0xC0, 0xBE, 0x1F, 0x02, 0xD9, 0x00, 0x02, 0x02, 0x64, 0xC4, 0x1F, 0x02, 0x27, 0x80, 0x00, 0x00, 0xF0, 0xB5, 0x04, 0x1C, 0x0D, 0x1C, 0x47, 0x4E, 0x30, 0x68, 0x02, 0x28, 0x76, 0xD0, 0x03, 0x28, 0x6A, 0xD0, 0x04, 0x28, 0x34, 0xD0, 0x05, 0x28, 0x0E, 0xD0, 0x20, 0x1C, 0x29, 0x1C, 0x58, 0xF7, 0x17, 0xFA, 0x70, 0x60, 0x22, 0x6A, 0x02, 0x3A, 0x22, 0x62, 0x10, 0x88, 0xB0, 0x66, 0xB0, 0x68, 0x01, 0x30, 0xB0, 0x60, 0x01, 0x20, 0x00, 0xE0, 0x06, 0x20, 0x30, 0x60, 0x3C, 0x4F, 0xF1, 0x6E, 0x00, 0x29, 0x04, 0xD1, 0xB1, 0x6E, 0x40, 0x4A, 0x91, 0x42, 0x00, 0xD0, 0x3D, 0x4F, 0x28, 0x1C, 0x02, 0x21, 0xAC, 0xF7, 0x83, 0xF8, 0x28, 0x1C, 0x58, 0xF7, 0x48, 0xFE, 0x06, 0x1C, 0x8C, 0xF7, 0x9F, 0xF8, 0x30, 0x1C, 0x00, 0x21, 0x00, 0x22, 0x3B, 0x1C, 0x8C, 0xF7, 0xA9, 0xF8, 0x22, 0x6A, 0x02, 0x3A, 0x22, 0x62, 0x20, 0x1C, 0x2C, 0x49, 0x19, 0xF6, 0x86, 0xFA, 0x01, 0x20, 0xF0, 0xBD, 0x05, 0x20, 0x30, 0x60, 0x28, 0x1C, 0xAC, 0xF7, 0xB7, 0xF8, 0x28, 0x1C, 0x58, 0xF7, 0x1A, 0xFE, 0x07, 0x1C, 0x28, 0x1C, 0x58, 0xF7, 0x0A, 0xFE, 0x30, 0x64, 0x1A, 0xF6, 0x9D, 0xFA, 0x1A, 0xF6, 0xDD, 0xFE, 0x85, 0xB0, 0x00, 0x90, 0x30, 0x1C, 0x30, 0x30, 0x01, 0x90, 0x08, 0x30, 0x02, 0x90, 0x04, 0x30, 0x03, 0x90, 0x00, 0x20, 0x04, 0x90, 0x30, 0x6C, 0x00, 0x21, 0x17, 0x22, 0x73, 0x6C, 0x65, 0xF7, 0x82, 0xFB, 0x05, 0xB0, 0x30, 0x64, 0x1A, 0xF6, 0x88, 0xFC, 0xD8, 0x30, 0xB1, 0x6C, 0x81, 0x70, 0xF1, 0x6C, 0xC1, 0x70, 0x31, 0x6C, 0x38, 0x1C, 0x57, 0xF7, 0x71, 0xF9, 0x22, 0x6A, 0x02, 0x3A, 0x22, 0x62, 0x01, 0x20, 0xF0, 0xBD, 0x00, 0x20, 0x30, 0x60, 0x28, 0x1C, 0xAC, 0xF7, 0x83, 0xF8, 0x20, 0x1C, 0x19, 0xF6, 0x96, 0xF9, 0x01, 0x20, 0xF0, 0xBD, 0x70, 0x6E, 0x00, 0x28, 0x05, 0xD0, 0x21, 0x6A, 0x08, 0x70, 0x00, 0x0A, 0x48, 0x70, 0x00, 0x20, 0x70, 0x66, 0x00, 0x20, 0x30, 0x60, 0x28, 0x1C, 0xAC, 0xF7, 0x70, 0xF8, 0x20, 0x1C, 0x29, 0x1C, 0xAA, 0xF7, 0xFE, 0xF8, 0xF0, 0xBD, 0x00, 0xBF, 0x00, 0xCC, 0x1F, 0x02, 0xC1, 0xC4, 0x1F, 0x02, 0x6D, 0x5D, 0x1A, 0x02, 0x00, 0xC4, 0x1F, 0x02, 0x64, 0x01, 0x00, 0x00, 0x09, 0x01, 0x00, 0x00, 0xC0, 0xBE, 0x1F, 0x02, 0xD9, 0x00, 0x02, 0x02, 0x64, 0xC4, 0x1F, 0x02, 0x27, 0x80, 0x00, 0x00, 0x03, 0x4B, 0xD9, 0x68, 0x00, 0x29, 0x01, 0xD1, 0x03, 0x49, 0x08, 0x47, 0x00, 0x20, 0x70, 0x47, 0x00, 0xCC, 0x1F, 0x02, 0xC1, 0xC4, 0x1F, 0x02, 0x6D, 0x5D, 0x1A, 0x02, 0x00, 0xC4, 0x1F, 0x02, 0x64, 0x01, 0x00, 0x00, 0x09, 0x01, 0x00, 0x00, 0xC0, 0xBE, 0x1F, 0x02, 0xD9, 0x00, 0x02, 0x02, 0x64, 0xC4, 0x1F, 0x02, 0x27, 0x80, 0x00, 0x00, 0xF0, 0xB5, 0x04, 0x1C, 0x2A, 0x4F, 0x3C, 0x65, 0x78, 0x6D, 0x00, 0x28, 0x4B, 0xD0, 0x21, 0x7B, 0x02, 0x29, 0x48, 0xD1, 0x00, 0x21, 0x79, 0x65, 0xB9, 0x6D, 0x89, 0x00, 0x09, 0x19, 0x28, 0x4A, 0x8D, 0x58, 0x03, 0x28, 0x33, 0xD0, 0x01, 0x28, 0x0F, 0xD1, 0xE8, 0x69, 0x05, 0x28, 0x37, 0xD9, 0x24, 0x4E, 0xA2, 0x5D, 0xF9, 0x6C, 0x8A, 0x42, 0x32, 0xD2, 0x20, 0x1C, 0x29, 0x1C, 0xA2, 0xF7, 0x05, 0xFF, 0xA2, 0x5D, 0x01, 0x32, 0xA2, 0x55, 0x2A, 0xE0, 0xEE, 0x69, 0x05, 0x2E, 0x27, 0xD8, 0x00, 0x25, 0xA9, 0x00, 0x09, 0x19, 0x1A, 0x4A, 0x89, 0x58, 0xCA, 0x69, 0x05, 0x2A, 0x05, 0xD8, 0xB2, 0x42, 0x03, 0xD9, 0x01, 0x3A, 0x20, 0x1C, 0xA2, 0xF7, 0xF0, 0xFE, 0x01, 0x35, 0x06, 0x2D, 0xEF, 0xD3, 0xB9, 0x6D, 0x89, 0x00, 0x09, 0x19, 0x11, 0x4A, 0x89, 0x58, 0x20, 0x1C, 0x06, 0x22, 0xA2, 0xF7, 0xE4, 0xFE, 0x0F, 0x4E, 0xA2, 0x5D, 0x01, 0x3A, 0xA2, 0x55, 0x08, 0xE0, 0xE8, 0x69, 0x05, 0x28, 0x05, 0xD9, 0x07, 0x20, 0xE8, 0x61, 0x20, 0x1C, 0x29, 0x1C, 0xA2, 0xF7, 0x16, 0xFE, 0x20, 0x1C, 0x9E, 0xF7, 0x59, 0xFD, 0x20, 0x1C, 0x9D, 0xF7, 0xD0, 0xFB, 0xF0, 0xBD, 0x00, 0xBF, 0x00, 0xCC, 0x1F, 0x02, 0xC1, 0xC4, 0x1F, 0x02, 0x6D, 0x5D, 0x1A, 0x02, 0x00, 0xC4, 0x1F, 0x02, 0x64, 0x01, 0x00, 0x00, 0x09, 0x01, 0x00, 0x00, 0xC0, 0xBE, 0x1F, 0x02, 0xD9, 0x00, 0x02, 0x02, 0x64, 0xC4, 0x1F, 0x02, 0x27, 0x80, 0x00, 0x00, 0x04, 0x4B, 0x1A, 0x6E, 0x00, 0x2A, 0x03, 0xD0, 0x00, 0x22, 0x1A, 0x66, 0x19, 0x67, 0x07, 0x48, 0x07, 0x4A, 0x10, 0x47, 0x00, 0xCC, 0x1F, 0x02, 0xC1, 0xC4, 0x1F, 0x02, 0x6D, 0x5D, 0x1A, 0x02, 0x00, 0xC4, 0x1F, 0x02, 0x64, 0x01, 0x00, 0x00, 0x09, 0x01, 0x00, 0x00, 0xC0, 0xBE, 0x1F, 0x02, 0xD9, 0x00, 0x02, 0x02, 0x64, 0xC4, 0x1F, 0x02, 0x27, 0x80, 0x00, 0x00, 0x05, 0x4B, 0x1A, 0x69, 0x00, 0x2A, 0x03, 0xD0, 0x00, 0x22, 0x1A, 0x61, 0x1C, 0x1C, 0x20, 0x34, 0x0C, 0xCC, 0x28, 0x1C, 0x70, 0x47, 0x00, 0xBF, 0x00, 0xCC, 0x1F, 0x02, 0xC1, 0xC4, 0x1F, 0x02, 0x6D, 0x5D, 0x1A, 0x02, 0x00, 0xC4, 0x1F, 0x02, 0x64, 0x01, 0x00, 0x00, 0x09, 0x01, 0x00, 0x00, 0xC0, 0xBE, 0x1F, 0x02, 0xD9, 0x00, 0x02, 0x02, 0x64, 0xC4, 0x1F, 0x02, 0x27, 0x80, 0x00, 0x00 };
    static readonly int[] FSiteAt = { 0x0216B78C, 0x0218157A, 0x02017F32, 0x02044104 };
    static readonly byte[][] FSiteOld = { new byte[] { 0x1D, 0x68, 0x1A, 0x02 }, new byte[] { 0x24, 0xF0, 0xF7, 0xFB }, new byte[] { 0x08, 0xF0, 0xD1, 0xF8 }, new byte[] { 0x28, 0x1C, 0x0C, 0xCC } };
    static readonly byte[][] FSiteNew = { new byte[] { 0x01, 0xC5, 0x1F, 0x02 }, new byte[] { 0x7B, 0xF0, 0x67, 0xF8 }, new byte[] { 0xE4, 0xF1, 0x13, 0xFC }, new byte[] { 0xB8, 0xF1, 0x48, 0xFB } };
    static readonly int[] FOptAt = { 0x02199BB4 };
    static readonly byte[][] FOptOld = { new byte[] { 0x00, 0xF0, 0x8C, 0xF9 } };
    static readonly byte[][] FOptNew = { new byte[] { 0x62, 0xF0, 0x66, 0xFD } };
    // story fights: a co-op trainer battle waits for the partner at the same trainer, then both start it with the host's seed
    // choose 1 to 3: both players use the game's own "choose Pokemon" screen at the same time; entering a Pokemon enters its
    // SoulLink partner on the other screen too. The pairs come from the run (RunTracker.LinkedPairs: my PID -> the
    // partner's); both games send their party's PIDs when the screen opens. A Pokemon whose partner isn't in the other
    // party is shown as not allowed, and so are fainted Pokemon and eggs (their PID is sent as -1, so their partner can't be
    // picked either). Testing without a run: WESH_COOP_LINKS "h:p,h:p,…" (host slot : partner slot).
    int lastFieldState;
    const int RuleSet = 9;   // a/1/0/6 #9: multi battle, no level rule, no bans (min/max set to 3 in the loaded copy)
    readonly int[] lastEnt = new int[6], expect = new int[6], expectUntil = new int[6];
    readonly List<int> plQueue = new List<int>();
    string myChosen, partnerChosen;
    readonly int[] links = Links();
    static int[] Links()
    {
        string e = Environment.GetEnvironmentVariable("WESH_COOP_LINKS");
        if (string.IsNullOrEmpty(e)) return null;
        var l = new int[] { -1, -1, -1, -1, -1, -1 };
        foreach (string kv in e.Split(',')) { string[] q = kv.Split(':'); l[int.Parse(q[0])] = int.Parse(q[1]); }
        return l;
    }
    // the battle's party: host 1, partner 1, host 2, partner 2, host 3, partner 3 (a double battle leads with the first two:
    // the host's on the left, the partner's on the right), the same in both games. Afterwards each game puts its own party
    // back, with its own 3 as they came out of the battle.
    const int MonSize = 220, PartySize = 8 + 6 * MonSize;
    readonly bool traceActs = Environment.GetEnvironmentVariable("WESH_COOP_TRACE") == "1"; string lastTrace;
    byte[] ownSnap; int battleTrainer; int[] ownSlots, ownIdx; byte[][] myMons, partnerMons; uint[] combinedPids; bool wbPending; string pendingGo; int pendingGoT;
    static int PartyAt(Func<IntPtr> mem) { return Marshal.ReadInt32(mem(), 0x24) + 0x19720; }   // save data: capacity, count, 6 x 220
    byte[] Read(int addr, int n) { var b = new byte[n]; Marshal.Copy(new IntPtr(mem().ToInt64() + (addr & 0x3FFFFF)), b, 0, n); return b; }
    void Write(int addr, byte[] b) { Marshal.Copy(b, 0, new IntPtr(mem().ToInt64() + (addr & 0x3FFFFF)), b.Length); }

    void BuildParty()
    {   // the combined party into the patch's buffer; the battle setup copies it instead of the game's party
        resultAt = 0; resultStart = null;                         // nothing left over from a fight that broke off
        byte[][] h = host ? myMons : partnerMons, q = host ? partnerMons : myMons;
        var b = new byte[PartySize];
        Array.Copy(ownSnap, 0, b, 0, 4);                          // capacity
        var idx = new List<int>(); var pids = new List<uint>(); int n = 0;
        for (int k = 0; k < 3; k++)
            for (int side = 0; side < 2; side++)
            {
                byte[][] list = side == 0 ? h : q;
                if (k >= list.Length) continue;
                Array.Copy(list[k], 0, b, 8 + n * MonSize, MonSize);
                if ((side == 0) == host) idx.Add(n);
                else MakeOwn(b, 8 + n * MonSize);
                pids.Add(BitConverter.ToUInt32(list[k], 0));
                n++;
            }
        BitConverter.GetBytes(n).CopyTo(b, 4);
        Write(PartyBuf, b); W32(FMail + 0x60, 1);
        fightRestarts = link.Restarts; awaySince = DateTime.MinValue; fightBroken = false; drifted = false; mySame.Clear(); theirSame.Clear(); sameSent.Clear();
        ownIdx = idx.ToArray(); combinedPids = pids.ToArray(); wbPending = true; battleTrainer = realTrainer >= 0 ? realTrainer : myTrainer;
        Log.Write("co-op field: battle party " + string.Join(",", pids.Select(x => x.ToString("X"))) + " (mine at " + string.Join(",", ownIdx) + ")");
    }

    static readonly string[] Orders = { "ABCD", "ABDC", "ACBD", "ACDB", "ADBC", "ADCB", "BACD", "BADC", "BCAD", "BCDA", "BDAC", "BDCA",
                                        "CABD", "CADB", "CBAD", "CBDA", "CDAB", "CDBA", "DABC", "DACB", "DBAC", "DBCA", "DCAB", "DCBA" };
    static void Crypt(byte[] d, int from, int to, uint seed)
    {
        for (int i = from; i < to; i += 2)
        {
            seed = unchecked(seed * 0x41C64E6Du + 0x6073u);
            ushort v = (ushort)(BitConverter.ToUInt16(d, i) ^ (seed >> 16));
            d[i] = (byte)v; d[i + 1] = (byte)(v >> 8);
        }
    }

    void MakeOwn(byte[] b, int at)
    {   // the other player's Pokemon in this game's copy of the battle party gets this player's trainer (ID, name, gender).
        // Otherwise the game treats it as traded: above the badge level cap it rolls for disobedience, which draws random
        // numbers in this game only, and the two games' battles drift apart. Only this battle copy changes – the other
        // player's own Pokemon is never touched, and it goes back to nobody here (the write-back keeps only own Pokemon).
        // The game's check (PML_UtilCheckForeignOT 0x0201D4E4) compares ID, gender and name.
        int tr = Marshal.ReadInt32(mem(), 0x24) + 0x19D20;           // trainer block (save +0x19400; the party here is at +0x19720 = save +0x18E00)
        byte[] me = Read(tr, 0x24);
        var d = new byte[0x88]; Array.Copy(b, at, d, 0, 0x88);
        ushort chk = BitConverter.ToUInt16(d, 6);
        Crypt(d, 8, 0x88, chk);
        string order = Orders[(int)(((BitConverter.ToUInt32(d, 0) >> 13) & 31) % 24)];
        var o = (byte[])d.Clone();
        for (int k = 0; k < 4; k++) Array.Copy(d, 8 + k * 32, o, 8 + "ABCD".IndexOf(order[k]) * 32, 32);
        int sum = 0;
        for (int i = 8; i < 0x88; i += 2) sum += BitConverter.ToUInt16(o, i);
        if ((ushort)sum != chk) { Log.Write("co-op field: partner Pokemon " + BitConverter.ToUInt32(d, 0).ToString("X") + " didn't decrypt, kept as it is"); return; }
        Array.Copy(me, 0x14, o, 0x0C, 4);                            // block A: OT ID + secret ID
        Array.Copy(me, 0x04, o, 0x68, 0x10);                         // block D: OT name
        o[0x84] = (byte)((o[0x84] & 0x7F) | ((me[0x21] & 1) << 7));  // block D: met level | OT gender
        sum = 0;
        for (int i = 8; i < 0x88; i += 2) sum += BitConverter.ToUInt16(o, i);
        BitConverter.GetBytes((ushort)sum).CopyTo(o, 6);
        var e = (byte[])o.Clone();
        for (int k = 0; k < 4; k++) Array.Copy(o, 8 + "ABCD".IndexOf(order[k]) * 32, e, 8 + k * 32, 32);
        Crypt(e, 8, 0x88, (ushort)sum);
        Array.Copy(e, 0, b, at, 0x88);
    }

    // After the battle the game compares its party with the battle's party slot by slot (a level went up: that slot may
    // evolve) and then copies the battle's party over its own. The battle's party is the combined one, so the slots wouldn't
    // match (another player's level-100 Pokemon next to this player's Mime Jr. made it "level up" and evolve). So as soon as
    // the battle is over – before the game looks – this player's own party goes into the battle's party: the comparison,
    // the copy and the evolutions all see the right Pokemon. (Missed that moment: the game's party is fixed afterwards.)
    byte[] resultStart; int resultAt;
    void WatchResult()
    {   // the battle writes its result into its party when it ends: that's the moment
        int rp = R32(FMail + 0x70);
        if (rp < 0x02000000 || rp >= 0x02400000) { W32(FMail + 0x70, 0); return; }
        if (rp != resultAt) { resultAt = rp; resultStart = Read(rp, PartySize); return; }
        if (Read(rp, PartySize).SequenceEqual(resultStart)) return;
        Log.Write("co-op field: the battle wrote its result (frame " + frames + ")");
        resultAt = 0; resultStart = null;
        SwapResult();
    }
    void SwapResult()
    {
        int rp = R32(FMail + 0x70);
        W32(FMail + 0x70, 0);
        if (rp < 0x02000000 || rp >= 0x02400000) return;
        int pa = PartyAt(mem);
        bool gameStillOwn = R32(pa + 4) == BitConverter.ToInt32(ownSnap, 4) && R32(pa + 8) == BitConverter.ToInt32(ownSnap, 8);
        if (WriteBack(rp, "the battle's party")) Log.Write("co-op field: own party put into the battle's party" + (gameStillOwn ? " before the game copied it" : " – but the game had copied it already"));
    }

    void WriteBack() { WriteBack(PartyAt(mem), "the game's party"); }
    bool WriteBack(int pa, string into)
    {   // after the battle the battle's party is the combined one (possibly in a new order: a fainted Pokemon trades places
        // with the one sent in): put this player's own party back, with its 3 found by PID as they came out (HP, EXP, levels)
        int n = R32(pa + 4);
        if (n != combinedPids.Length) return false;
        var now = new uint[n];
        for (int i = 0; i < n; i++) now[i] = (uint)R32(pa + 8 + i * MonSize);
        if (!now.OrderBy(x => x).SequenceEqual(combinedPids.OrderBy(x => x))) return false;
        byte[] all = Read(pa, PartySize), back = (byte[])ownSnap.Clone();
        bool lost = Enumerable.Range(0, n).All(i => PartyHp(all, 8 + i * MonSize) == 0);   // every Pokemon down: both blacked out
        var used = new bool[n]; var from = new List<int>();
        for (int k = 0; k < ownSlots.Length; k++)
        {
            uint pid = BitConverter.ToUInt32(myMons[k], 0);
            int at = ownIdx[k] < n && now[ownIdx[k]] == pid && !used[ownIdx[k]] ? ownIdx[k] : -1;   // still in its place (or a test with the same PIDs on both sides)
            for (int i = 0; i < n && at < 0; i++) if (!used[i] && now[i] == pid) at = i;
            if (at < 0) continue;
            used[at] = true; from.Add(at);
            Array.Copy(all, 8 + at * MonSize, back, 8 + ownSlots[k] * MonSize, MonSize);
        }
        Write(pa, back);
        wbPending = false; wbWritten = back; wbWatch = 600;
        if (lost)
        {
            Log.Write("co-op field: lost against trainer " + battleTrainer + " – both blacked out");
            if (onLost != null) try { onLost(battleTrainer, myMons.Select(m => (long)BitConverter.ToUInt32(m, 0)).ToArray()); } catch (Exception e) { Log.Write("co-op field: marking the run lost: " + e.Message); }
        }
        Log.Write("co-op field: party after the battle " + string.Join(",", now.Select(x => x.ToString("X"))) + "; own party back into " + into + " (" + BitConverter.ToInt32(back, 4)
                  + " Pokemon), battle places " + string.Join(",", from) + " -> slots " + string.Join(",", ownSlots));
        return true;
    }
    byte[] wbWritten; int wbWatch;
    static int PartyHp(byte[] b, int at)
    {   // a party Pokemon's current HP: the party part (from +0x88) is encrypted with the PID; HP is its 4th word
        uint s = BitConverter.ToUInt32(b, at), k = 0;
        for (int i = 0; i < 4; i++) { s = s * 0x41C64E6Du + 0x6073u; k = s >> 16; }
        return BitConverter.ToUInt16(b, at + 0x8E) ^ (int)(k & 0xFFFF);
    }
    void NoSendIn()
    {   // the other player's side stays empty. When this game has no send-in of its own either, it answers the battle exactly
        // like the other game does: the game's own "no send-in" word (0x403, sub_21BDC2C) as the only entry. Leaving the
        // list empty instead made this game's battle run differently from there on (extra speed sorts, other turn order).
        if (R32(Mail + 0x30) == 0) { W32(Mail + 0x34, 0x403); W32(Mail + 0x20, 3); }
        else W32(Mail + 0x20, 5);
    }

    // the reopened send-in list can't mark the host's pick as chosen (it resets the game's chosen list), so while it's open
    // that Pokémon shows 0 HP in this game's battle party (client +0x120; only the list reads it, the battle itself keeps its
    // own copy) and can't be picked; its HP goes back as soon as this player picked
    int takenMon, takenHp = -1;
    void MarkTaken(int partyIdx)
    {
        UnmarkTaken();
        int c = R32(Mail + 0x18);
        if (c == 0) return;
        int P = R32(c + 0x120), n = Marshal.ReadByte(mem(), (P + 0x18) & 0x3FFFFF);
        if (partyIdx >= n) return;
        takenMon = R32(P + 4 * partyIdx);
        if (takenMon == 0) return;
        takenHp = Marshal.ReadInt16(mem(), (takenMon + 0x10) & 0x3FFFFF) & 0xFFFF;
        Marshal.WriteInt16(mem(), (takenMon + 0x10) & 0x3FFFFF, 0);
        Log.Write("co-op patch: party member " + partyIdx + " marked as taken (HP " + takenHp + " kept)");
    }
    void UnmarkTaken()
    {
        if (takenHp < 0) return;
        Marshal.WriteInt16(mem(), (takenMon + 0x10) & 0x3FFFFF, (short)takenHp);
        Log.Write("co-op patch: taken mark removed (HP " + takenHp + " back)");
        takenHp = -1;
    }

    bool OtherHasBench()
    {   // the battle's party (client +0x120: battle Pokemon pointers, count at +0x18; places 0 and 1 are on the field):
        // does any Pokemon sit on the bench with HP left? Either player may send in any of them (one shared team).
        // (battle Pokemon: +0 its party data, PID first; +0xE max HP, +0x10 current HP)
        if (partnerMons == null) return true;                // no co-op party: don't guess, wait as before
        int c = R32(Mail + 0x18);
        if (c == 0) return true;
        int P = R32(c + 0x120), n = Marshal.ReadByte(mem(), (P + 0x18) & 0x3FFFFF);
        for (int i = 2; i < n && i < 6; i++)
        {
            int m = R32(P + 4 * i);
            if (m == 0) continue;
            uint pid = (uint)R32(R32(m));
            if ((Marshal.ReadInt16(mem(), (m + 0x10) & 0x3FFFFF) & 0xFFFF) > 0) return true;
        }
        return false;
    }

    void WatchBack()
    {   // testing aid: something changing the party right after the write-back
        wbWatch -= 10;
        byte[] cur = Read(PartyAt(mem), PartySize);
        if (cur.SequenceEqual(wbWritten)) return;
        int n = BitConverter.ToInt32(cur, 4);
        Log.Write("co-op field: party changed after the write-back: " + n + " Pokemon " + string.Join(",", Enumerable.Range(0, Math.Min(n, 6)).Select(i => BitConverter.ToUInt32(cur, 8 + i * MonSize).ToString("X")))
                  + ", bytes differ in slots " + string.Join(",", Enumerable.Range(0, 6).Where(i => !Enumerable.Range(0, MonSize).All(b => cur[8 + i * MonSize + b] == wbWritten[8 + i * MonSize + b]))));
        wbWatch = 0;
    }

    Func<long[]> partyPids; Func<Dictionary<long, long>> pairsOf;
    long[] myParty, partnerParty; Dictionary<long, long> pairs; bool blocked;
    Action<int, long[]> onLost;
    public void SetRun(Func<long[]> party, Func<Dictionary<long, long>> pairs, Action<int, long[]> lost) { partyPids = party; pairsOf = pairs; onLost = lost; }
    Func<int, int> fightKey; int realTrainer = -1;
    public void SetFightKey(Func<int, int> key) { fightKey = key; }
    HashSet<int> runStory;                                   // the run's story trainers (WESH_COOP_STORY overrides)
    public void SetStory(IEnumerable<int> ids) { runStory = new HashSet<int>(ids); }
    int FightKey(int t) { try { return fightKey != null ? fightKey(t) : t; } catch { return t; } }
    int MyLinked(int partnerSlot)
    {   // the partner's party slot -> this game's slot of its SoulLink partner (-1: not in this party)
        if (partnerSlot < 0 || partnerSlot >= 6) return -1;
        if (links != null)
        {
            if (!host) return links[partnerSlot];
            for (int i = 0; i < 6; i++) if (links[i] == partnerSlot) return i;
            return -1;
        }
        if (myParty == null || partnerParty == null || pairs == null || partnerSlot >= partnerParty.Length) return -1;
        for (int i = 0; i < myParty.Length; i++) { long q; if (pairs.TryGetValue(myParty[i], out q) && q == partnerParty[partnerSlot]) return i; }
        return -1;
    }
    bool HasPartner(int mySlot)
    {   // this game's Pokemon has its SoulLink partner in the other party
        if (links != null) return host ? links[mySlot] >= 0 : Array.IndexOf(links, mySlot) >= 0;
        long q;
        return myParty != null && partnerParty != null && pairs != null && mySlot < myParty.Length
            && pairs.TryGetValue(myParty[mySlot], out q) && Array.IndexOf(partnerParty, q) >= 0;
    }
    bool fieldIn; int sightBackAt = -1, fieldWaits, myTrainer = -1, partnerAt = -1;
    // scripted: this story fight is a scene (no leaving: B does nothing, CANCEL picks again). leaveAsked: the partner asked
    // the host to leave after choosing. partnerGone: the partner left while this player was choosing. pickGen: which choose
    // screen the pick messages belong to (both start again after a CANCEL in a scene; old messages are ignored)
    bool scripted, leaveAsked, partnerGone; int pickGen, repickGen = -1;
    readonly string story = Environment.GetEnvironmentVariable("WESH_COOP_STORY");   // testing: "all" or trainer IDs "a,b,…"
    readonly Random rnd = new Random();
    readonly bool host; readonly ICoopLink link; readonly Func<IntPtr> mem; readonly Action<string> say;
    readonly Dictionary<int, int> got = new Dictionary<int, int>();   // the other player's choice for each round
    readonly Dictionary<int, int> gotSw = new Dictionary<int, int>(); // the other player's switch-in for each switch request
    int frames, lastCount, lastSw, myRoundAct, backRound, backGoing, reservedRound, mySw, swGoing; bool installed;
    int reservedAt = -1, reservedIdx;                            // where this game marked the partner's switch-in (STAND BY)
    void UnReserve()
    {
        if (reservedAt >= 0 && Marshal.ReadByte(mem(), reservedAt + 6) == reservedIdx + 1)
        {
            Marshal.WriteByte(mem(), reservedAt + 6, (byte)reservedIdx);
            Log.Write("co-op patch: stand-by taken off again (the partner took the switch back)");
        }
        reservedAt = -1; reservedRound = 0;
    }
    // send-in messages are keyed by round (round * 8 + the n-th request in it), not by a running count: when one side has
    // nothing left the two games don't always both count a request, and a running count would then drift apart for good
    int swKey, swRound, swNth; bool swRedo;
    const int Root = 0x021B3669;   // BattleClient_ActionSelectRoot (the client's step function while a menu is open)
    // each player pays for their own items: the battle takes an item from this game's Bag also when the other player uses
    // it, so the Bag is kept when their item goes in and put back once it was taken
    byte[] bagKeep; int bagAt, bagItem;
    const int BagOffset = 0x18400, BagSize = 0x998;   // the save's item block (all pockets), from the save block in RAM

    readonly Func<byte[]> saveState; readonly Action<byte[]> loadState;
    public CoopPatch(bool host, ICoopLink link, Func<IntPtr> mem, Func<byte[]> saveState, Action<byte[]> loadState, Action<string> say)
    { this.host = host; this.link = link; this.mem = mem; this.saveState = saveState; this.loadState = loadState; this.say = say; }

    int R32(int a) { return Marshal.ReadInt32(mem(), a & 0x3FFFFF); }
    void W32(int a, int v) { Marshal.WriteInt32(mem(), a & 0x3FFFFF, v); }
    bool Has(int a, byte[] b) { for (int i = 0; i < b.Length; i++) if (Marshal.ReadByte(mem(), (a & 0x3FFFFF) + i) != b[i]) return false; return true; }
    void Put(int a, byte[] b) { Marshal.Copy(b, 0, new IntPtr(mem().ToInt64() + (a & 0x3FFFFF)), b.Length); }

    // a battle's code was just loaded: the patch goes in before the first choice
    int aiPut; string battleSeed;   // AI call sites redirected so far (the AI code may load after the battle patch went in)
    void TryAiSites()
    {
        for (int i = 0; i < AiAt.Length; i++)
            if ((aiPut & (1 << i)) == 0 && Has(AiAt[i], AiOld[i])) { Put(AiAt[i], AiNew[i]); aiPut |= 1 << i; }
    }

    // only the shared fight that GO started gets the patch – every other battle (wild Pokémon, normal trainers, Hugh's first
    // fight) is this player's own and plays like the plain game
    bool armed;
    void TryInstall()
    {
        if (!armed) return;
        for (int i = 0; i < SiteAt.Length; i++) if (!Has(SiteAt[i], SiteOld[i])) return;
        Put(PatchBase, PatchCode);
        for (int k = 0; k < 0x40; k += 4) W32(Mail + k, 0);
        W32(Mail, host ? 1 : 0);                                       // the other player's slot: host left (0), partner right (1)
        for (int i = 0; i < SiteAt.Length; i++) Put(SiteAt[i], SiteNew[i]);
        // the foe AI's own dice (patch ai_rand): seeded from the shared battle seed, so both games' foes choose alike
        uint aiSeed = battleSeed != null ? Convert.ToUInt32(battleSeed.Substring(8, 8), 16) ^ 0xA15EED5u : 0xA15EED5u;
        W32(Mail + 0x40, (int)aiSeed); aiPut = 0;
        TryAiSites();
        if (Environment.GetEnvironmentVariable("WESH_COOP_TRACE") == "1" && Has(0x021BD102, new byte[] { 0x0C, 0x4D, 0x04, 0x1C }))
        {   // testing: battle RNG calls counted at 0x021FD300, the last 64 return addresses after it (slot = count % 64)
            Put(0x021FD200, new byte[] { 0x04, 0x1C, 0x05, 0x4D, 0x05, 0x49, 0x0A, 0x68, 0x01, 0x32, 0x0A, 0x60, 0x92, 0x06, 0x12, 0x0E, 0x04, 0x32, 0x03, 0x9B, 0x8B, 0x50, 0x70, 0x47, 0x84, 0xD8, 0x1D, 0x02, 0x00, 0xD3, 0x1F, 0x02 });
            W32(0x021FD300, 0);
            Put(0x021BD102, new byte[] { 0x40, 0xF0, 0x7D, 0xF8 });
        }
        installed = true; lastCount = 0; lastSw = 0; backRound = 0; backGoing = 0; reservedRound = 0; mySw = 0; swGoing = 0; swKey = 0; swRound = 0; swNth = 0; swRedo = false; got.Clear(); gotSw.Clear();
        Log.Write("co-op patch: installed (" + (host ? "host, partner's slot 1" : "partner, host's slot 0") + ")");
    }

    DateTime leaveAskedAt;
    // B while waiting for the partner: ask whether the choice can still be changed (only while the partner is still choosing)
    public void TakeBack()
    {
        if (UndoByB()) return;
        if (fieldIn && myTrainer >= 0 && (R32(FMail) == 1 || R32(FMail) == 6))
        {   // waiting at a story trainer: leave, the trainer stays unbeaten
            if (scripted && sceneSnap == null) { say("This story scene started before co-op could save – wait for your partner here"); return; }
            if (!host && R32(FMail) == 6)
            {   // after the choose screen the host may already be starting the fight: the host decides
                if (!link.PartnerHere) { Leave("(the host's game isn't running)", ""); return; }
                if (!leaveAsked) { leaveAsked = true; leaveAskedAt = DateTime.UtcNow; link.Send("LEAVEREQ " + myTrainer + " 0"); Log.Write("co-op field: asking the host to leave trainer " + myTrainer); }
                else if ((DateTime.UtcNow - leaveAskedAt).TotalSeconds > 10) Leave("(no answer from the host's game)", "");
                return;
            }
            Leave("before the fight started", "");
            return;
        }
        if (!installed || backRound != 0 || R32(Mail + 4) != 1 || R32(Mail + 0x14) != 1 || R32(Mail + 0x38) != 0) return;
        backRound = R32(Mail + 0x1C);
        link.Send("BACK " + backRound + " 0");
        Log.Write("co-op patch: asking to take round " + backRound + " back");
    }

    // Scenes (a story fight inside a cutscene) can't simply be ended halfway: the scene may have set story flags or moved
    // people already. So while the player walks freely the game is saved about once a second; when an event starts (the
    // game's current event, game system +0x18, isn't 0) the newest save from before it is kept, and leaving that scene's
    // fight loads it: the player stands just before the scene again, as if it never started.
    const int GameSys = 0x02141134;           // g_GameSystem (White 2 / Volt White 2)
    byte[] freeSnap, freeSnapOld, sceneSnap;
    long freeSnapAt = -1, freeSnapOldAt = -1;
    bool inEvent;
    int atSentAt, partnerAway = -1;           // -1: nothing said yet, 1: said the partner's game isn't running
    int freeSnapTick = Environment.TickCount - 1000;
    void RewindPoints(int st)
    {
        int g = R32(GameSys);
        if (g < 0x02000000 || g >= 0x02400000) { sceneSnap = null; W32(FMail + 0x6C, 0); return; }
        bool ev = R32(g + 0x18) != 0;
        if (!ev && st == 0)
        {
            inEvent = false; sceneSnap = null;
            if ((freeSnapAt < 0 || frames - freeSnapAt >= 60) && Environment.TickCount - freeSnapTick >= 1000)
            {
                try
                {
                    byte[] snap = saveState();
                    freeSnapOld = freeSnap; freeSnapOldAt = freeSnapAt;
                    freeSnap = snap; freeSnapAt = frames; freeSnapTick = Environment.TickCount;
                }
                catch (Exception e) { freeSnapTick = Environment.TickCount; Log.Write("co-op field: rewind point not saved (" + e.Message + ")"); }
            }
        }
        else if (ev && !inEvent)
        {   // an event just started: a save from the last moment might catch the player mid-step onto the scene's
            // trigger, so it has to be at least half a second old
            inEvent = true;
            sceneSnap = freeSnap != null && frames - freeSnapAt >= 30 ? freeSnap : freeSnapOld != null && frames - freeSnapOldAt >= 30 ? freeSnapOld : null;
        }
        W32(FMail + 0x6C, sceneSnap != null || (!ev && freeSnap != null) ? 1 : 0);   // the wait box says "Press B to leave." then
    }

    // The partner's game gone during a shared fight (closed, crashed, lost its connection, the player away): the fight waits
    // for them as long as it takes – the players usually talk, so they know whether it's coming back. B twice undoes it:
    // back to the save from just before the encounter (the rewind point the event kept), the trainer unbeaten, both fight it
    // later. When their game started again it has no fight any more: undone at once. The other game is told too.
    // Both games must play every round the same. When a round starts both are at the same point, so the battle's dice (its
    // 64-bit random state) must match: each game sends its own to the other. Different = the games went apart (a bug) – both
    // players are told at once, and B twice can undo the fight like when the partner's game is gone.
    readonly Dictionary<int, string> mySame = new Dictionary<int, string>(), theirSame = new Dictionary<int, string>();
    readonly HashSet<int> sameSent = new HashSet<int>();
    bool drifted;
    const int BattleRng = 0x021DD88C;
    void CheckSame(int round, string theirs)
    {
        if (theirs == null)
        {   // once a round: when this game chose, or when the partner's choice went in (whichever comes first – the battle
            // stands still while the players choose, so both are the same point)
            if (!sameSent.Add(round)) return;
            string mine = R32(BattleRng + 4).ToString("X8") + R32(BattleRng).ToString("X8");
            if (Environment.GetEnvironmentVariable("WESH_COOP_SKEW") == round.ToString()) mine = "0" + mine.Substring(1);   // testing: pretend this round went apart
            mySame[round] = mine; link.Send("SAME " + round + " " + mine);
        }
        else theirSame[round] = theirs;
        string a, b;
        if (drifted || !mySame.TryGetValue(round, out a) || !theirSame.TryGetValue(round, out b)) return;
        mySame.Remove(round); theirSame.Remove(round);
        if (a == b) return;
        drifted = true;
        Log.Write("co-op battle: the games went apart before round " + round + " (dice " + a + " here, " + b + " in the partner's game)");
        say("Your two games don't match any more (round " + round + ") – the fight may end differently for each of you. Press B twice to undo it");
    }
    int fightRestarts; DateTime awaySince = DateTime.MinValue, undoAskedAt = DateTime.MinValue; bool fightBroken;
    // B as a key: only deliberate presses undo a fight – after B was let go for a moment (turbo B and mashing through text
    // let it go only for a few frames)
    bool bDown; DateTime bUpSince = DateTime.UtcNow; double bUpBefore = 99;
    public void BKey(bool down)
    {
        if (down && !bDown) { bDown = true; bUpBefore = (DateTime.UtcNow - bUpSince).TotalSeconds; }
        else if (!down && bDown) { bDown = false; bUpSince = DateTime.UtcNow; }
    }
    bool UndoByB()
    {   // B while the partner's game is away: first press asks, a second one 1 to 4 seconds later undoes the fight
        if (!wbPending || fightBroken || (awaySince == DateTime.MinValue && !drifted)) return false;
        if (bUpBefore < 0.3) return true;                        // not a deliberate press
        double since = (DateTime.UtcNow - undoAskedAt).TotalSeconds;
        if (since >= 1 && since <= 4) { undoAskedAt = DateTime.MinValue; Abandon(drifted ? "you undid it because the games didn't match" : "you undid it while your partner's game was away", true); }
        else if (since < 1) { }                                  // too quick after the first: not counted
        else { undoAskedAt = DateTime.UtcNow; say("Press B once more (in a second) to undo this fight – back to before it, the trainer stays unbeaten"); }
        return true;
    }
    void WatchPartner()
    {
        if (link.Restarts != fightRestarts) { Abandon("your partner's game started again", true); return; }
        if (link.PartnerHere)
        {
            if (awaySince != DateTime.MinValue) { awaySince = DateTime.MinValue; undoAskedAt = DateTime.MinValue; say("Your partner's game is back – the fight goes on"); Log.Write("co-op battle: partner's game is back"); }
            return;
        }
        if (awaySince == DateTime.MinValue)
        {
            awaySince = DateTime.UtcNow;
            say("Your partner's game isn't responding – the fight waits for them. Press B twice to undo the fight");
            Log.Write("co-op battle: partner's game not responding");
        }
    }
    void Abandon(string why, bool tell)
    {
        fightBroken = true; armed = false; resultAt = 0; resultStart = null;
        if (tell) link.Send("ABANDON " + battleTrainer + " 0");
        if (sceneSnap == null)
        {
            Log.Write("co-op battle: fight broken (" + why + "), no save from before it");
            say("The fight can't go on – " + why + ". Load a save from before the fight");
            return;
        }
        Log.Write("co-op battle: fight against trainer " + battleTrainer + " undone – " + why);
        bagKeep = null; takenHp = -1; wbPending = false; resultAt = 0; resultStart = null;
        loadState(sceneSnap);
        myTrainer = -1; scripted = false; leaveAsked = false; partnerGone = false; partnerAt = -1;
        sceneSnap = null; inEvent = false; freeSnap = freeSnapOld = null; freeSnapAt = freeSnapOldAt = -1;
        fieldWaits = R32(FMail + 8); lastFieldState = R32(FMail);
        say("The fight was undone – " + why + ". You're back before it, the trainer waits for you both");
    }

    // leave the story trainer: the trainer stays unbeaten, the player can walk off (and come back to fight it later)
    void Leave(string why, string toast)
    {
        if (scripted && sceneSnap != null)
        {   // a scene: back to just before it started
            link.Send("LEAVE " + myTrainer + " 0");
            Log.Write("co-op field: left the scene at trainer " + myTrainer + " " + why + ", back to before the scene");
            loadState(sceneSnap);
            myTrainer = -1; leaveAsked = false; partnerGone = false; scripted = false;
            sceneSnap = null; inEvent = false; freeSnap = freeSnapOld = null; freeSnapAt = freeSnapOldAt = -1;
            fieldWaits = R32(FMail + 8); lastFieldState = R32(FMail);
            say(toast != "" ? toast : "Back before the story scene – its fight waits up ahead, walk in when you're both ready");
            return;
        }
        link.Send("LEAVE " + myTrainer + " 0");
        Log.Write("co-op field: left trainer " + myTrainer + " " + why);
        myTrainer = -1; W32(FMail, 3); leaveAsked = false; partnerGone = false;
        W32(FMail + 0xC, 1); sightBackAt = frames + 300;   // about 5 seconds to walk out of the trainer's sight
        say(toast);
    }

    byte[] Bag() { var b = new byte[BagSize]; Marshal.Copy(new IntPtr(mem().ToInt64() + (bagAt & 0x3FFFFF)), b, 0, BagSize); return b; }
    void KeepBag(int item)
    {
        if (bagKeep != null) RestoreBag();
        bagAt = R32(0x02000024) + 0x920 + BagOffset; bagItem = item; bagKeep = Bag();
    }
    bool BagTaken() { var now = Bag(); for (int i = 0; i < BagSize; i++) if (now[i] != bagKeep[i]) return true; return false; }
    void RestoreBag()
    {
        if ((myRoundAct & 0xF) != 2)
        {   // only the other player's item came out: the whole Bag goes back
            Marshal.Copy(bagKeep, 0, new IntPtr(mem().ToInt64() + (bagAt & 0x3FFFFF)), BagSize);
            Log.Write("co-op patch: Bag put back (item " + bagItem + " came from the partner's own Bag)");
        }
        else
        {   // this player used an item in the same round: give back just the other player's one
            var now = Bag(); bool done = false;
            for (int i = 0; i + 4 <= BagSize && !done; i += 4)
                if (BitConverter.ToUInt16(now, i) == bagItem && BitConverter.ToUInt16(now, i + 2) > 0)
                {
                    Marshal.WriteInt16(mem(), (bagAt & 0x3FFFFF) + i + 2, (short)(BitConverter.ToUInt16(now, i + 2) + 1));
                    done = true;
                }
            Log.Write(done ? "co-op patch: partner's item " + bagItem + " given back" : "co-op patch: partner's item " + bagItem + " not found to give back");
        }
        bagKeep = null;
    }

    bool IsStory(int trainer)
    {
        if (string.IsNullOrEmpty(story)) return runStory != null && runStory.Contains(trainer);
        if (story == "all") return true;
        foreach (string t in story.Split(',')) { int id; if (int.TryParse(t, out id) && id == trainer) return true; }
        return false;
    }

    void Field()
    {
        if (!fieldIn)
        {
            for (int i = 0; i < FSiteAt.Length; i++) if (!Has(FSiteAt[i], FSiteOld[i]) && !Has(FSiteAt[i], FSiteNew[i])) return;
            Put(FieldBase, FieldCode);
            for (int k = 0; k < 0x74; k += 4) W32(FMail + k, 0);
            fieldWaits = 0; fieldIn = true;
            Log.Write("co-op field: installed");
        }
        for (int i = 0; i < FSiteAt.Length; i++) if (Has(FSiteAt[i], FSiteOld[i])) Put(FSiteAt[i], FSiteNew[i]);   // field code reloaded
        for (int i = 0; i < FOptAt.Length; i++) if (Has(FOptAt[i], FOptOld[i])) Put(FOptAt[i], FOptNew[i]);        // party screen loaded
        if (!Has(FieldBase, FieldCode)) { Log.Write("co-op field: patch code was overwritten, putting it back"); Put(FieldBase, FieldCode); }
        if (wbPending) WriteBack(); else if (wbWatch > 0) WatchBack();
        int st = R32(FMail);
        if (st != lastFieldState) { Log.Write("co-op field: state " + lastFieldState + " -> " + st); lastFieldState = st; if (st != 5) W32(FMail + 0x50, 0); }
        if (st == 5) PickSync();
        if (st == 6 && myTrainer < 0)
        {   // a choose screen from a loaded save state: nobody meets there any more, the player walks off
            Log.Write("co-op field: a choose screen from before, leaving that trainer");
            W32(FMail, 3); W32(FMail + 0xC, 1); sightBackAt = frames + 300; return;
        }
        RewindPoints(st);
        if (st == 6 && myChosen == null && myTrainer >= 0)
        {   // back from the choose screen
            var o = new byte[6]; Marshal.Copy(new IntPtr(mem().ToInt64() + ((FMail + 0x30) & 0x3FFFFF)), o, 0, 6);
            if (repickGen > pickGen)
            {   // the partner cancelled in a scene meanwhile: this screen doesn't count, both pick again
                Log.Write("co-op field: choose screen closed, picking again with the partner");
                StartChoose(repickGen);
                return;
            }
            if (R32(FMail + 0x38) != 6)
            {   // CANCEL: leave this trainer, like B (a scene: both pick again)
                Log.Write("co-op field: choose screen cancelled");
                if (scripted && sceneSnap == null)
                {
                    link.Send("REPICK " + myTrainer + " " + (pickGen + 1));
                    StartChoose(pickGen + 1);
                    say("This is a story scene – pick your Pokémon again");
                    return;
                }
                if (partnerGone) { Leave("after the partner left", ""); return; }
                TakeBack();
                return;
            }
            myChosen = BitConverter.ToString(o).Replace("-", "");
            ownSnap = Read(PartyAt(mem), PartySize);
            ownSlots = o.Where(x => x > 0).Select(x => x - 1).ToArray();
            myMons = ownSlots.Select(sl => { var m = new byte[MonSize]; Array.Copy(ownSnap, 8 + sl * MonSize, m, 0, MonSize); return m; }).ToArray();
            link.Send("MONS " + myTrainer + " " + BitConverter.ToString(myMons.SelectMany(m => m).ToArray()).Replace("-", "") + " " + pickGen);
            link.Send("CHOSEN " + myTrainer + " " + myChosen + " " + pickGen);
            Log.Write("co-op field: chosen " + myChosen + " (party slot + 1 in order)");
        }
        if (partnerGone && myTrainer >= 0 && st == 6 && myChosen != null)
        {
            Leave("after the partner left", "Your partner left this fight, so you left too – walk back in when you're both ready");
            return;
        }
        if (host && st == 6 && myChosen != null && partnerChosen != null && myMons != null && partnerMons != null)
        {   // both confirmed: the host's picks count (the partner's are its linked ones); start with the host's seed
            Log.Write("co-op field: picks host " + myChosen + ", partner " + partnerChosen);
            var b = new byte[8]; rnd.NextBytes(b);
            string fixedSeed = Environment.GetEnvironmentVariable("WESH_COOP_SEED");   // testing: replay a fight (16 hex digits)
            if (!string.IsNullOrEmpty(fixedSeed) && fixedSeed.Length == 16) for (int k = 0; k < 8; k++) b[k] = Convert.ToByte(fixedSeed.Substring(2 * k, 2), 16);
            string hex = BitConverter.ToString(b).Replace("-", "");
            string testVer = Environment.GetEnvironmentVariable("WESH_COOP_HOSTVER");   // testing: announce another version
            link.Send("GO " + myTrainer + " " + hex + " " + (string.IsNullOrEmpty(testVer) ? realTrainer.ToString() : testVer));   // + the host's own version of the fight
            Go(myTrainer, hex);
        }
        if (sightBackAt >= 0 && frames >= sightBackAt) { W32(FMail + 0xC, 0); sightBackAt = -1; }
        int waits = R32(FMail + 8);
        if (R32(FMail) == 1 && waits != fieldWaits)
        {   // the game stopped at a trainer battle: a story fight waits for the partner, every other battle goes ahead alone
            fieldWaits = waits;
            int t = R32(FMail + 4) & 0xFFFF;
            Log.Write("co-op field: trainer battle " + t + " (script value " + (R32(FMail + 0x68) & 0xFFFF).ToString("X") + ")");
            if (!IsStory(t)) { W32(FMail, 2); return; }
            myTrainer = FightKey(t); realTrainer = t;      // the games meet by fight key (all rival versions are one fight)
            scripted = (R32(FMail + 0x68) & 0xFFFF) != 0x8027;   // normal trainers go through the shared trainer script (variable 0x8027)
            leaveAsked = false; partnerGone = false; pickGen = 0; repickGen = -1;
            link.Send("AT " + myTrainer + " 0"); atSentAt = frames; partnerAway = -1;
            Log.Write("co-op field: at story trainer " + t + (myTrainer != t ? " (fight " + myTrainer + ")" : "") + ", waiting for the partner");
        }
        if (myTrainer >= 0 && R32(FMail) == 1)
        {   // waiting: say "I'm here" again now and then (the partner's game may have started after the first one), and tell
            // the player when the partner's game isn't running at all
            if (frames - atSentAt >= 300) { atSentAt = frames; link.Send("AT " + myTrainer + " 0"); }
            bool here = link.PartnerHere;
            if (!here && partnerAway != 1) { partnerAway = 1; say("Your partner's game isn't running – press B to leave, or wait here until they're back"); }
            else if (here && partnerAway == 1) { partnerAway = 0; say("Your partner's game is running now"); }
        }
        if (host && myTrainer >= 0 && myTrainer == partnerAt && R32(FMail) == 1)
        {   // both are here: both games open the choose screen
            link.Send("CHOOSE " + myTrainer + " 1");
            StartChoose(1);
        }
    }

    // 1 to 3 linked pairs: at least one, or a run with a single link (the starter) couldn't take its first story fight
    const int MinPicks = 1, MaxPicks = 3;
    void StartChoose(int gen)
    {
        pickGen = gen; partnerGone = false; leaveAsked = false;
        W32(FMail + 0x44, RuleSet); W32(FMail + 0x48, MinPicks); W32(FMail + 0x4C, MaxPicks); W32(FMail + 0x50, 0); W32(FMail + 0x54, 0);
        for (int i = 0; i < 6; i++) { lastEnt[i] = -1; expect[i] = -1; }
        plQueue.Clear(); myChosen = null; partnerChosen = null; myMons = null; partnerMons = null; pendingGo = null;
        partnerParty = null; blocked = false;
        try { myParty = partyPids != null ? partyPids() : null; pairs = pairsOf != null ? pairsOf() : null; }
        catch (Exception e) { Log.Write("co-op field: run data: " + e.Message); myParty = null; pairs = null; }
        link.Send("PARTY " + myTrainer + " " + (myParty == null || myParty.Length == 0 ? "-" : string.Join(",", myParty.Select(x => x < 0 ? "-1" : x.ToString("X")))));
        Log.Write("co-op field: my party " + (myParty == null ? "unknown" : string.Join(",", myParty.Select(x => x < 0 ? "-1" : x.ToString("X")))) + ", " + (pairs == null ? "no run" : pairs.Count + " SoulLink pairs"));
        W32(FMail, 4);
        Log.Write("co-op field: both at trainer " + myTrainer + ", choose screen" + (gen > 1 ? " (again, " + gen + ")" : "") + (scripted ? ", a scene" : ""));
    }

    void PickSync()
    {   // own ENTER / REMOVE -> PICK to the partner; the partner's -> its linked Pokemon here, through the screen's hook
        int work = R32(FMail + 0x50);
        if (work == 0) return;
        var now = new int[6]; int sum = 0;
        for (int i = 0; i < 6; i++)
        {
            int plate = R32(work + 0x164 + 4 * i);
            now[i] = plate != 0 && (R32(plate + 0x1C) & 0xFF) <= 5 ? 1 : 0; sum += now[i];
        }
        int ps = R32(work + 0xC) & 0xFF;
        if (!blocked && ps == 2 && (partnerParty != null || links != null))
        {   // once: Pokemon without their SoulLink partner in the other party can't be entered
            blocked = true;
            var no = new List<int>();
            for (int i = 0; i < 6; i++) { int plate = R32(work + 0x164 + 4 * i); if (plate != 0 && (R32(plate + 0x1C) & 0xFF) == 6 && !HasPartner(i)) { plQueue.Add(i << 2 | 3); no.Add(i); } }
            Log.Write("co-op field: not allowed (no partner in the other party): " + (no.Count == 0 ? "none" : string.Join(",", no)));
        }
        bool read = sum == (R32(work + 0x108) >> 8 & 0xFF)   // plates and count agree (not mid-change)
                 && ps == 2;                                  // screen state 2 = choosing (1 opening, 6 ENTER menu, C+ confirming / closing: plates reset)
        for (int i = 0; i < 6 && read; i++)
        {
            int ent = now[i];
            if (expect[i] >= 0 && frames > expectUntil[i]) expect[i] = -1;
            if (lastEnt[i] < 0) { lastEnt[i] = ent; continue; }
            if (ent == lastEnt[i]) continue;
            lastEnt[i] = ent;
            if (expect[i] == ent) { expect[i] = -1; continue; }
            link.Send("PICK " + i + " " + ent);
            Log.Write("co-op field: " + (ent == 1 ? "entered" : "removed") + " slot " + i);
        }
        while (R32(FMail + 0x54) == 0 && plQueue.Count > 0)
        {
            int c = plQueue[0]; plQueue.RemoveAt(0);
            int slot = c >> 2, want = (c & 3) == 1 ? 1 : 0;
            if ((c & 3) == 3) { W32(FMail + 0x58, slot); W32(FMail + 0x54, 3); continue; }
            if (lastEnt[slot] == want) continue;
            expect[slot] = want; expectUntil[slot] = frames + 60;
            W32(FMail + 0x58, slot); W32(FMail + 0x54, c & 3);
        }
    }

    static int Gen(string[] p, int i) { int g; return p.Length > i && int.TryParse(p[i], out g) ? g : 1; }

    void Go(int t, string hex)
    {
        if (myMons != null)
        {
            if (partnerMons == null) { pendingGo = hex; pendingGoT = t; Log.Write("co-op field: GO before the partner's Pokemon arrived, waiting"); return; }
            BuildParty();
        }
        for (int i = 0; i < 8; i++) Marshal.WriteByte(mem(), (FMail + 0x20 + i) & 0x3FFFFF, Convert.ToByte(hex.Substring(2 * i, 2), 16));
        battleSeed = hex; armed = true;
        W32(FMail + 0x10, 1); W32(FMail, 2);
        myTrainer = -1; partnerAt = -1;
        say(leaveAsked ? "Too late to leave – your partner already started the fight" : "");
        leaveAsked = false; partnerGone = false;
        Log.Write("co-op field: battle against trainer " + t + " starts, seed " + hex);
    }

    public void AfterFrame()
    {
        frames++;
        string m;
        while ((m = link.Poll()) != null)
            try { Message(m); }
            catch (Exception e) { Log.Write("co-op: message skipped (" + e.Message + "): " + (m.Length > 80 ? m.Substring(0, 80) + "…" : m)); }
        AfterMessages();
    }

    void Message(string m)
    {
        {
            string[] p = m.Split(' '); int r, v;
            if (p.Length >= 3 && p[0] == "GO" && int.TryParse(p[1], out r))
            {
                int hostVersion;
                if (!host && myTrainer == r && R32(FMail) == 6)
                {
                    if (p.Length >= 4 && int.TryParse(p[3], out hostVersion) && hostVersion > 0 && hostVersion != realTrainer)
                    {   // another version of the same fight (the rival's team follows the host's starter): fight the host's
                        W32(FMail + 0x64, hostVersion);
                        Log.Write("co-op field: fighting the host's version, trainer " + hostVersion + " instead of " + realTrainer);
                        realTrainer = hostVersion;
                    }
                    Go(r, p[2]);
                }
                else Log.Write("co-op field: host started trainer " + r + " but this game isn't waiting there");
                return;
            }
            if (p.Length == 3 && p[0] == "PARTY" && int.TryParse(p[1], out r))
            {
                if (myTrainer == r)
                {
                    partnerParty = p[2] == "-" ? new long[0] : p[2].Split(',').Select(x => x == "-1" ? -1L : Convert.ToInt64(x, 16)).ToArray();
                    Log.Write("co-op field: partner's party " + p[2]);
                }
                return;
            }
            if (p.Length >= 3 && p[0] == "MONS" && int.TryParse(p[1], out r))
            {
                if (myTrainer == r && Gen(p, 3) == pickGen)
                {
                    byte[] all = Enumerable.Range(0, p[2].Length / 2).Select(k => Convert.ToByte(p[2].Substring(2 * k, 2), 16)).ToArray();
                    partnerMons = Enumerable.Range(0, all.Length / MonSize).Select(k => { var mm = new byte[MonSize]; Array.Copy(all, k * MonSize, mm, 0, MonSize); return mm; }).ToArray();
                    Log.Write("co-op field: partner's " + partnerMons.Length + " Pokemon arrived");
                    if (pendingGo != null) { string g = pendingGo; pendingGo = null; Go(pendingGoT, g); }
                }
                return;
            }
            if (p.Length >= 3 && p[0] == "CHOSEN" && int.TryParse(p[1], out r))
            {
                if (myTrainer == r && Gen(p, 3) == pickGen) { partnerChosen = p[2]; Log.Write("co-op field: partner confirmed " + p[2]); }
                return;
            }
            if (p.Length == 2 && p[0] == "SWNONE") p = new[] { p[0], p[1], "0" };
            if (p.Length == 3 && p[0] == "SAME" && int.TryParse(p[1], out r)) { if (wbPending) CheckSame(r, p[2]); return; }   // dice: hex, not a number
            if (p.Length != 3 || !int.TryParse(p[1], out r) || !int.TryParse(p[2], out v)) return;
            if (p[0] == "ACT") { got[r] = v; Log.Write("co-op patch: partner's choice " + v.ToString("X") + " for round " + r); }
            else if (p[0] == "SWNONE") { gotSw[r] = 0; Log.Write("co-op patch: partner has nothing to send in for request " + r); }
            else if (p[0] == "SW") { gotSw[r] = v; Log.Write("co-op patch: partner's switch-in " + v.ToString("X") + " for request " + r); }
            else if (p[0] == "AT") { partnerAt = r; Log.Write("co-op field: partner is at trainer " + r); }
            else if (p[0] == "LEAVE")
            {
                if (partnerAt == r) partnerAt = -1;
                Log.Write("co-op field: partner left trainer " + r);
                if (myTrainer == r && R32(FMail) >= 4 && R32(FMail) <= 6)
                {   // this player already reached the choose screen: leave too once it's closed (right away if it is)
                    partnerGone = true;
                    if (R32(FMail) == 6) Leave("after the partner left", "Your partner left this fight, so you left too – walk back in when you're both ready");
                    else say("Your partner left this fight – close the screen (CONFIRM or CANCEL) to leave too");
                }
            }
            else if (p[0] == "LEAVEREQ" && host)
            {   // the partner wants to leave after choosing: fine unless the fight is already starting (then GO is on its way)
                if (myTrainer == r && R32(FMail) >= 4 && R32(FMail) <= 6)
                {
                    link.Send("LEAVEOK " + r + " 0");
                    partnerAt = -1; partnerGone = true;
                    Log.Write("co-op field: partner leaves trainer " + r);
                    if (R32(FMail) == 6) Leave("after the partner left", "Your partner left this fight, so you left too – walk back in when you're both ready");
                    else say("Your partner left this fight – close the screen (CONFIRM or CANCEL) to leave too");
                }
                else Log.Write("co-op field: partner asked to leave trainer " + r + ", but the fight is already starting");
            }
            else if (p[0] == "LEAVEOK") { if (!host && myTrainer == r && leaveAsked) Leave("(the host agreed)", ""); }
            else if (p[0] == "REPICK")
            {   // the partner cancelled the choose screen in a scene: both pick again
                if (myTrainer == r && v > pickGen && v > repickGen)
                {
                    Log.Write("co-op field: partner picks again (" + v + ")");
                    if (R32(FMail) == 6 || R32(FMail) == 1) { StartChoose(v); say("Your partner wants to pick again"); }
                    else { repickGen = v; say("Your partner wants to pick again – press CONFIRM or CANCEL"); }
                }
            }
            else if (p[0] == "CHOOSE") { if (!host && myTrainer == r && R32(FMail) == 1) StartChoose(v > 0 ? v : 1); }
            else if (p[0] == "PICK")
            {
                int mine = MyLinked(r);
                Log.Write("co-op field: partner " + (v == 1 ? "entered" : "removed") + " slot " + r + " -> linked slot " + mine);
                if (mine >= 0 && R32(FMail) == 5) plQueue.Add(mine << 2 | (v == 1 ? 1 : 2));
            }
            else if (p[0] == "BACK")
            {   // the partner wants their choice back: fine as long as this game hasn't used it yet (this player still choosing)
                bool ok = got.Remove(r);
                if (ok && r == reservedRound) UnReserve();             // their switch is taken back: that Pokémon isn't on stand-by any more
                link.Send((ok ? "BACKOK " : "BACKNO ") + r + " 0");
                Log.Write("co-op patch: partner takes round " + r + " back: " + (ok ? "OK" : "too late, already in"));
            }
            else if (p[0] == "BACKOK" && r == backRound)
            {
                backRound = 0;
                if (installed && R32(Mail + 4) == 1 && R32(Mail + 0x14) == 1 && R32(Mail + 0x1C) == r)
                {
                    W32(Mail + 0x38, 1); backGoing = r;   // once the game is back in the menu its next choice counts as round r again
                    Log.Write("co-op patch: round " + r + " taken back");
                }
            }
            else if (p[0] == "ABANDON") { if (wbPending && !fightBroken) Abandon("your partner's game had already undone it", false); }
            else if (p[0] == "BACKNO" && r == backRound) { backRound = 0; Log.Write("co-op patch: round " + r + " can't be taken back, the partner already locked in"); }
        }
    }

    // the partner's game started again while this game waits at a trainer or picks: its side of the meeting is gone
    int seenRestarts;
    void PartnerRestarted()
    {
        partnerAt = -1; partnerChosen = null; partnerMons = null; partnerParty = null; pendingGo = null;
        if (myTrainer < 0) return;
        int st = R32(FMail);
        Log.Write("co-op field: the partner's game started again, its side of trainer " + myTrainer + " is gone");
        if (st >= 4 && st <= 6)
        {
            partnerGone = true;
            if (st == 6) Leave("after the partner's game started again", "Your partner's game started again, so you left this fight – walk back in when you're both ready");
            else say("Your partner's game started again – close the screen (CONFIRM or CANCEL) to leave this fight");
        }
        else say("Your partner's game started again – wait here until they're back, or press B to leave");
    }

    // a save state was loaded or the game reset by the player: whatever co-op was doing belongs to another moment
    public bool Busy { get { return wbPending || myTrainer >= 0; } }
    public void StateLoaded(string what, bool reset)
    {
        if (wbPending && !fightBroken)
        {
            link.Send("ABANDON " + battleTrainer + " 0");
            Log.Write("co-op: " + what + " during the shared fight against trainer " + battleTrainer + ", the fight is undone for the partner");
            say("You loaded " + what + " during a shared fight – it's undone for your partner too");
        }
        else if (myTrainer >= 0) { link.Send("LEAVE " + myTrainer + " 0"); Log.Write("co-op: " + what + " while at trainer " + myTrainer + ", left it"); }
        wbPending = false; fightBroken = false; armed = false; installed = false; resultAt = 0; resultStart = null; bagKeep = null; takenHp = -1;
        myTrainer = -1; partnerAt = -1; scripted = false; leaveAsked = false; partnerGone = false;
        myChosen = null; partnerChosen = null; myMons = null; partnerMons = null; pendingGo = null;
        sceneSnap = null; inEvent = false; freeSnap = freeSnapOld = null; freeSnapAt = freeSnapOldAt = -1;
        awaySince = DateTime.MinValue; drifted = false;
        if (reset) { fieldIn = false; return; }                  // the field patch goes in again once the field code is there
        if (!fieldIn) return;
        int st = R32(FMail);
        fieldWaits = st == 1 ? -1 : R32(FMail + 8); lastFieldState = st;   // waiting at a trainer in the loaded save: met anew
        if (Has(SiteAt[0], SiteNew[0])) say("This save state was made during a shared fight – it can't go on alone. Load one from before the fight");
    }

    void AfterMessages()
    {
        int rs = link.Restarts;
        if (rs != seenRestarts) { seenRestarts = rs; if (!wbPending) PartnerRestarted(); }
        if (wbPending && !fightBroken) WatchPartner();
        if (frames % 10 == 0) Field();
        else if (fieldIn && lastFieldState == 5 && R32(FMail) == 5) PickSync();   // the choose screen: every frame
        if (wbPending && R32(FMail + 0x70) != 0) WatchResult();
        if (installed && !Has(SiteAt[0], SiteNew[0])) { installed = false; armed = false; if (bagKeep != null && BagTaken()) RestoreBag(); bagKeep = null; Log.Write("co-op patch: battle over"); }
        if (!installed) { if (frames % 10 == 0) TryInstall(); return; }
        if (aiPut != (1 << AiAt.Length) - 1) TryAiSites();
        int count = R32(Mail + 0x1C);
        if (traceActs)
        {   // testing (WESH_COOP_TRACE): the client's action list and step every time it changes
            int tc = R32(Mail + 0x18);
            if (tc != 0)
            {
                string st = "cnt " + string.Join(",", Read(tc + 0x124, 4).Select(x => x.ToString("X"))) + " acts " + R32(tc + 0x12C).ToString("X") + "," + R32(tc + 0x130).ToString("X")
                          + " step " + R32(tc + 0xD8).ToString("X") + " rng# " + R32(0x021FD300);
                if (st != lastTrace) { lastTrace = st; Log.Write("co-op trace " + (host ? "H" : "P") + ": round " + count + " " + st); }
            }
        }
        if (backGoing != 0 && count == backGoing - 1) { lastCount = count; backGoing = 0; }
        if (count > lastCount)
        {   // this player finished choosing for this round: send their own Pokémon's choice
            lastCount = count;
            int c = R32(Mail + 0x18), own = host ? 0 : 1, v = R32(c + 0x12C + 4 * own);
            link.Send("ACT " + count + " " + v);
            myRoundAct = v;
            Log.Write("co-op patch: round " + count + ", my choice " + v.ToString("X"));
            CheckSame(count, null);
        }
        int answer;
        // STAND BY: the other player already picked a Pokémon to switch in – this player's party list shows it as chosen
        // (the game's own reservation list, the same one its second slot uses in a normal double battle)
        if (reservedRound != count + 1 && got.TryGetValue(count + 1, out answer) && (answer & 0xF) == 3)
        {
            int c = R32(Mail + 0x18);
            if (c != 0 && R32(c + 0xD8) == Root)
            {
                reservedRound = count + 1;
                int res = (c + 0x198) & 0x3FFFFF, n = Marshal.ReadByte(mem(), res + 6);
                if (n < 3)
                {
                    Marshal.WriteByte(mem(), res + n, (byte)((answer >> 7) & 7)); Marshal.WriteByte(mem(), res + 3 + n, (byte)((answer >> 4) & 7));
                    Marshal.WriteByte(mem(), res + 6, (byte)(n + 1));
                    reservedAt = res; reservedIdx = n;
                    Log.Write("co-op patch: party member " + ((answer >> 7) & 7) + " on stand-by (the partner is switching it in)");
                }
            }
        }
        if (R32(Mail + 4) == 1 && R32(Mail + 0x14) == 1 && R32(Mail + 0x38) == 0 && got.TryGetValue(count, out answer)
            && (answer & 0xF) == 3 && (myRoundAct & 0xF) == 3 && ((answer >> 7) & 7) == ((myRoundAct >> 7) & 7))
        {   // both picked the same Pokémon at the same moment: the host's pick stands, the partner picks again
            if (host) { got.Remove(count); Log.Write("co-op patch: partner picked the same Pokémon, waiting for their new choice"); }
            else
            {
                W32(Mail + 0x38, 1); backGoing = count; reservedRound = 0;
                say("Your partner is already sending that Pokémon in – pick another one");
                Log.Write("co-op patch: host picked the same Pokémon, choosing again");
            }
        }
        if (R32(Mail + 4) == 1 && R32(Mail + 0x14) == 1 && R32(Mail + 0x38) == 0 && got.TryGetValue(count, out answer))
        {   // the game waits for the other player's Pokémon and the choice is here: in it goes
            if ((answer & 0xF) == 2) KeepBag((answer >> 7) & 0xFFFF);
            W32(Mail + 8, answer); W32(Mail + 4, 2); got.Remove(count);
            Log.Write("co-op patch: round " + count + " goes, partner's choice " + answer.ToString("X"));
            CheckSame(count, null);
        }
        if (bagKeep != null && frames % 10 == 0 && BagTaken()) RestoreBag();
        // switch-ins (after a faint, U-turn...): each game asks only its own player; the other game waits at the end
        int sw = R32(Mail + 0x24);
        if (swGoing != 0 && sw == swGoing - 1) { lastSw = sw; swGoing = 0; }
        if (sw > lastSw)
        {
            lastSw = sw;
            if (swRedo) { swRedo = false; UnmarkTaken(); }  // picking again after the same Pokemon: still the same request
            else
            {
                swNth = count == swRound ? swNth + 1 : 1; swRound = count; swKey = count * 8 + swNth;
                foreach (int old in gotSw.Keys.Where(k => k < count * 8).ToList()) gotSw.Remove(old);   // left over from a request this game didn't have
            }
            int sv = R32(Mail + 0x28), partySize = combinedPids != null ? combinedPids.Length : 6;
            // the game can count a send-in for this player and then skip its list (nothing of theirs left to send): it then
            // writes its own "no send-in" word (0x403: bit 10 set, sub_21BDC2C) – that's "nothing to send in" too
            if (R32(Mail + 0x30) != 0 && (sv & 0xF) == 3 && (sv & 0x400) == 0 && ((sv >> 7) & 7) < partySize)
            {
                int v = sv;
                link.Send("SW " + swKey + " " + v);
                mySw = v;
                Log.Write("co-op patch: switch request " + swKey + ", my switch-in " + v.ToString("X"));
            }
            else
            {   // none of this player's Pokemon can come in (all of them down): the other game mustn't wait for one
                link.Send("SWNONE " + swKey);
                mySw = 0;
                Log.Write("co-op patch: switch request " + swKey + ", nothing of mine to send in" + (R32(Mail + 0x30) != 0 ? " (the game's word " + sv.ToString("X") + ")" : ""));
            }
        }
        if (R32(Mail + 0x20) == 2 && R32(Mail + 0x2C) != 0 && swGoing == 0 && !gotSw.ContainsKey(swKey) && !OtherHasBench())
        {   // the battle itself says the other player has nothing left to send in (their game may not even ask): go on without
            NoSendIn();
            Log.Write("co-op patch: switch request " + swKey + " goes without the partner's – nothing of theirs left on the bench");
        }
        if (R32(Mail + 0x20) == 2 && R32(Mail + 0x2C) != 0 && swGoing == 0 && gotSw.TryGetValue(swKey, out answer) && answer == 0)
        {   // the other player has nothing left to send in: this game goes on without it
            NoSendIn(); gotSw.Remove(swKey);
            Log.Write("co-op patch: switch request " + swKey + " goes without the partner's switch-in");
        }
        if (R32(Mail + 0x20) == 2 && R32(Mail + 0x2C) != 0 && R32(Mail + 0x30) != 0 && swGoing == 0 && gotSw.TryGetValue(swKey, out answer)
            && ((answer >> 7) & 7) == ((mySw >> 7) & 7))
        {   // both fainted and both picked the same Pokémon: the host's pick stands, the partner's list opens again
            if (host) { gotSw.Remove(swKey); Log.Write("co-op patch: partner sent in the same Pokémon, waiting for their new pick"); }
            else
            {
                W32(Mail + 0x20, 4); swGoing = sw; swRedo = true;
                MarkTaken((answer >> 7) & 7);
                say("Your partner is already sending that Pokémon in – pick another one");
                Log.Write("co-op patch: host sent in the same Pokémon, picking again");
            }
        }
        if (R32(Mail + 0x20) == 2 && R32(Mail + 0x2C) != 0 && swGoing == 0 && gotSw.TryGetValue(swKey, out answer))
        {
            W32(Mail + 0x34, answer); W32(Mail + 0x20, 3); gotSw.Remove(swKey);
            Log.Write("co-op patch: switch request " + swKey + " goes, partner's switch-in " + answer.ToString("X"));
        }
    }
}

class CoopBattle
{
    // story fights that stay normal single battles: Hugh's first fight (one version per starter) – before Poké Balls, so the
    // run hasn't started yet
    public static readonly int[] NotCoop = { 161, 162, 163 };
    public static bool CoopFight(int trainer) { return Array.IndexOf(NotCoop, trainer) < 0; }
    CoopPatch patch;
    enum Phase { Idle, Picking, Locked, Running, Assist }

    readonly bool host;
    readonly ICoopLink link;
    readonly Func<IntPtr> mem;
    readonly Func<byte[]> saveState;
    readonly Action<byte[]> loadState;
    readonly Action<string> say;
    int B = -1, round, scanWait, frames;
    Phase phase = Phase.Idle;
    byte[] snapshot;
    int myAct, otherAct;                       // 0 = none (an action is never 0)
    bool goSent, wantBack, preArmed; byte[] preSnap;
    // each player pays for their own items: when the other player uses one, this game's Bag gets it taken out too (the
    // battle takes it from the save's Bag when the item is used), so keep the Bag and put it back once the round is over
    byte[] bagKeep; int bagAt;
    const int BagOffset = 0x18400, BagSize = 0x998;   // the save's item block (all pockets), from the save block in RAM
    // a round where only one Pokémon chooses (the other is locked into a move, or down): its owner picks as usual, the other
    // game blocks its player and taps the same choice into its own menu
    bool solo; int ownSlot, soloSlot, soloAct, lastBlk, assistAt = -1, assistTries;
    public int Rounds { get { return round; } }

    public CoopBattle(bool host, ICoopLink link, Func<IntPtr> mem, Func<byte[]> saveState, Action<byte[]> loadState, Action<string> say, bool patchMode = false)
    {
        this.host = host; this.link = link; this.mem = mem; this.saveState = saveState; this.loadState = loadState; this.say = say;
        if (patchMode || Environment.GetEnvironmentVariable("WESH_COOP_MODE") == "patch") { patch = new CoopPatch(host, link, mem, saveState, loadState, say); Log.Write("co-op battle: patch mode"); }
    }

    // a room's run built with co-op story fights (run.json rando.extras.coopStory) and linked to the room: the room's owner
    // (SoulLink slot p1) is the host. Messages go through the tray.
    // a run built with co-op story fights (run.json rando.extras.coopStory)
    public static bool IsCoopRun(string runKey)
    {
        try
        {
            if (string.IsNullOrEmpty(runKey) || runKey.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            string runJson = Path.Combine(Paths.OwnRuns, runKey, "run.json");
            if (!File.Exists(runJson)) return false;
            var run = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(runJson));
            object rando, extras, on;
            return run.TryGetValue("rando", out rando) && rando is Dictionary<string, object> && ((Dictionary<string, object>)rando).TryGetValue("extras", out extras)
                && extras is Dictionary<string, object> && ((Dictionary<string, object>)extras).TryGetValue("coopStory", out on) && on is bool && (bool)on;
        }
        catch { return false; }
    }

    public static CoopBattle FromRun(string runKey, Func<IntPtr> mem, Func<byte[]> saveState, Action<byte[]> loadState, Action<string> say)
    {
        try
        {
            if (!IsCoopRun(runKey)) return null;
            var json = new System.Web.Script.Serialization.JavaScriptSerializer();
            string links = Path.Combine(Paths.Home, "soullink.json");
            if (!File.Exists(links)) { Log.Write("co-op: run " + runKey + " has co-op story fights but no SoulLink partner"); return null; }
            var all = json.Deserialize<List<Dictionary<string, object>>>(File.ReadAllText(links));
            var mine = all.FirstOrDefault(l => runKey.Equals(l.ContainsKey("Run") ? l["Run"] as string : null));
            if (mine == null) { Log.Write("co-op: run " + runKey + " has co-op story fights but no SoulLink partner"); return null; }
            bool host = (mine["Slot"] as string) == "p1";
            Log.Write("co-op battle: room run " + runKey + ", " + (host ? "host" : "partner") + ", through the tray");
            return new CoopBattle(host, new TrayCoopLink(runKey), mem, saveState, loadState, say, true);
        }
        catch (Exception e) { Log.Write("co-op: " + e.Message); return null; }
    }

    // testing: WESH_COOP="host,myPort,peerPort" or "partner,myPort,peerPort"
    public static CoopBattle FromEnv(Func<IntPtr> mem, Func<byte[]> saveState, Action<byte[]> loadState, Action<string> say)
    {
        string e = Environment.GetEnvironmentVariable("WESH_COOP");
        if (string.IsNullOrEmpty(e)) return null;
        string[] p = e.Split(',');
        Log.Write("co-op battle: " + p[0] + ", ports " + p[1] + " -> " + p[2]);
        return new CoopBattle(p[0] == "host", new UdpCoopLink(int.Parse(p[1]), int.Parse(p[2])), mem, saveState, loadState, say);
    }

    // the run's SoulLink pairs (my PID -> the partner's) and the party's PIDs, for the choose screen
    // lost(trainer, my 3 PIDs): a story fight was lost – both blacked out, the run is over
    public void SetRun(Func<long[]> party, Func<Dictionary<long, long>> pairs, Action<int, long[]> lost) { if (patch != null) patch.SetRun(party, pairs, lost); }
    public void SetFightKey(Func<int, int> key) { if (patch != null) patch.SetFightKey(key); }
    public void SetStory(IEnumerable<int> ids) { if (patch != null) patch.SetStory(ids); }
    public bool Busy { get { return patch != null && patch.Busy; } }                    // in a shared fight or waiting at a story trainer
    public void StateLoaded(string what, bool reset) { if (patch != null) patch.StateLoaded(what, reset); }

    public bool Holding { get { return phase == Phase.Locked; } }

    // ---- switch-ins after a faint: the fainted Pokémon's owner picks in their own game; the other game waits (its player's
    // input blocked) and then picks the same Pokémon by tapping its party screen, so its menu finishes the normal way
    int[] faintOld = new int[2], faintGot = new int[2];        // the action slot when the faint was seen / the owner's choice
    bool[] faintOn = new bool[2], faintDone = new bool[2];
    int tapAt = -1, tapTries;                                   // frame the current tap sequence started
    public bool BlockInput { get; private set; }
    public bool Touching { get; private set; }
    public int TouchX { get; private set; }                    // libretro pointer coordinates
    public int TouchY { get; private set; }

    int Battler(int k) { return R32(R32(B) + 4 + 4 * k); }
    int Hp(int bp) { return (bp >> 24) == 2 ? Marshal.ReadInt16(mem(), (bp + 0x10) & 0x3FFFFF) & 0xFFFF : 0; }
    bool AnyAlive(int from, int to) { for (int k = from; k <= to; k++) if (Hp(Battler(k)) > 0) return true; return false; }

    void Switchins()
    {
        bool block = false; Touching = false;
        for (int s = 0; s < 2; s++)
        {
            bool fainted = Hp(Battler(s)) == 0 && (Battler(s) >> 24) == 2 && AnyAlive(2, 5) && AnyAlive(7, 12);
            if (!fainted) { faintOn[s] = false; continue; }
            int now = R32(B + 0x128 + 4 * s);
            if (!faintOn[s]) { faintOn[s] = true; faintDone[s] = false; faintOld[s] = now; faintGot[s] = 0; tapAt = -1; tapTries = 0; }
            if (faintDone[s]) continue;
            bool mine = (s == 0) == host;
            bool picked = now != faintOld[s] && SwitchTo(now) >= 0;
            if (mine)
            {
                if (picked) { faintDone[s] = true; link.Send("SWITCHIN " + round + " " + s + " " + now); Log.Write("co-op battle: switch-in " + now.ToString("X") + " sent"); }
                continue;
            }
            block = true;
            if (faintGot[s] == 0) continue;                          // still waiting for the owner
            if (picked && now == faintGot[s]) { faintDone[s] = true; Log.Write("co-op battle: partner's switch-in " + now.ToString("X") + " done"); continue; }
            // tap the Pokémon, then SHIFT; again until the game took it
            if (tapAt < 0 || frames - tapAt > 200) { tapAt = frames; if (++tapTries > 30) { Log.Write("co-op battle: couldn't pick the switch-in"); faintDone[s] = true; continue; } }
            int t = frames - tapAt, idx = SwitchTo(faintGot[s]);
            if (t < 6) Tap(idx % 2 == 0 ? 60 : 190, 210 + 45 * (idx / 2));
            else if (t >= 100 && t < 106) Tap(128, 290);
        }
        BlockInput = block || phase == Phase.Assist;
    }

    void Tap(int x, int y) { Touching = true; TouchX = (int)Math.Round(x / 256.0 * 0xFFFE - 0x7FFF); TouchY = (int)Math.Round(y / 384.0 * 0xFFFE - 0x7FFF); }

    int R32(int a) { return Marshal.ReadInt32(mem(), a & 0x3FFFFF); }
    void W32(int a, int v) { Marshal.WriteInt32(mem(), a & 0x3FFFFF, v); }
    byte R8(int a) { return Marshal.ReadByte(mem(), a & 0x3FFFFF); }
    void W8(int a, int v) { Marshal.WriteByte(mem(), a & 0x3FFFFF, (byte)v); }

    static readonly byte[] Name = Encoding.ASCII.GetBytes("btl_client.c");

    // our client: its current action pointer points at its own action slots (the AI's points elsewhere in its block too,
    // but its current battler isn't one of the first two of the position list)
    int FindBlock()
    {
        byte[] ram = new byte[0x100000];
        Marshal.Copy(IntPtr.Add(mem(), 0x200000), ram, 0, ram.Length);
        for (int o = 0; o + Name.Length < ram.Length; o++)
        {
            if (ram[o] != Name[0]) continue;
            int k = 1; while (k < Name.Length && ram[o + k] == Name[k]) k++;
            if (k < Name.Length) continue;
            int b = 0x02200000 + o + 0x1C;
            int list = R32(b), cur = R32(b + 4), act = R32(b + 8);
            if ((list >> 24) != 2 || (cur >> 24) != 2) continue;
            if (act != b + 0x128 && act != b + 0x12C) continue;
            if (cur != R32(list + 4) && cur != R32(list + 8)) continue;
            return b;
        }
        return -1;
    }

    // the menu's record of whose turn it is: {action slot, Pokémon, index} – left Pokémon's, or -1
    int FindMenuRecord(int left)
    {
        byte[] ram = new byte[0x80000];
        Marshal.Copy(IntPtr.Add(mem(), 0x260000), ram, 0, ram.Length);
        for (int o = 0; o + 12 <= ram.Length; o += 4)
            if (BitConverter.ToInt32(ram, o) == B + 0x128 && BitConverter.ToInt32(ram, o + 4) == left && BitConverter.ToInt32(ram, o + 8) == 0)
                return 0x02260000 + o;
        return -1;
    }

    bool BlockAlive() { return B > 0 && R8(B - 0x1C) == Name[0] && R8(B - 0x1C + 4) == Name[4] && (R32(B) >> 24) == 2; }

    static bool Complete(int v) { return v != 0 && !((v & 0xF) == 1 && ((v >> 4) & 7) == 6); }
    static int SwitchTo(int v) { return (v & 0xF) == 3 ? v >> 7 : -1; }

    // ---- once per game frame, on the emulator thread, between frames. True = the game must hold from now on.
    public bool AfterFrame()
    {
        if (patch != null)
        {   // co-op must never stop the game: an error is logged (once a second at most) and the next frame tries again
            try { patch.AfterFrame(); }
            catch (Exception e) { if (Environment.TickCount - errorSaidAt > 1000) { errorSaidAt = Environment.TickCount; Log.Write("co-op: error, the game goes on: " + e); } }
            return false;
        }
        frames++;
        Pump();
        if (B < 0 || frames % 60 == 0 && !BlockAlive())
        {
            if (B >= 0) { RestoreBag(); Log.Write("co-op battle: battle over after " + round + " rounds"); B = -1; phase = Phase.Idle; }
            if (--scanWait > 0) return false;
            scanWait = 30;
            B = FindBlock();
            if (B < 0) return false;
            round = 0; phase = Phase.Idle; otherAct = 0; myAct = 0; lastBlk = R32(B + 0x120);   // the intro's counts aren't a round
            Log.Write("co-op battle: battle client at " + B.ToString("X8") + (host ? " (host, left)" : " (partner, right)"));
        }
        if (bagKeep != null && frames % 10 == 0 && BagTaken()) RestoreBag();   // the partner's item was used: back into this Bag
        Switchins();
        int blk = R32(B + 0x120), cnt = blk & 0xFF, cur = (blk >> 8) & 0xFF;
        // the partner's redirect is best done while the game prepares the round (counts 2, 0, 0xFF): its "What will … do?"
        // text and menu are then built for the right Pokémon. Later (2, 0, 0) still works, with the left one's text.
        // But only for a normal round: the game first checks whether the left Pokémon is locked into a move (Fly's second
        // turn …), so keep a snapshot here, see what the game decides, and rewind to redirect when it's a normal round.
        if (!host && (blk & 0xFFFFFF) == 0xFF0002 && (phase == Phase.Idle || phase == Phase.Running) && !preArmed) { preSnap = saveState(); preArmed = true; }
        else if (preArmed && (blk & 0xFFFFFF) != 0xFF0002)
        {
            preArmed = false;
            if ((blk & 0xFFFFFF) == 0x000002) { loadState(preSnap); lastBlk = R32(B + 0x120); StartRound(true); return false; }
        }
        else if ((blk & 0xFFFFFF) == 0x000002 && blk != lastBlk && phase != Phase.Locked && phase != Phase.Assist) StartRound(false);
        // the first round: the counts were set before the intro and don't change – it starts when the menu's record appears
        else if ((blk & 0xFFFFFF) == 0x000002 && phase == Phase.Idle && round == 0 && frames % 4 == 0 && R32(B + 4) == Battler(0) && FindMenuRecord(Battler(0)) > 0) StartRound(false);
        else if ((phase == Phase.Idle || phase == Phase.Running) && cur < cnt && ((blk >> 16) & 0xFF) != 0xFF && R32(B + 8) == B + 0x128 + 4 * cur
                 && R32(B + 0x128 + 4 * cur) == 0 && (R32(B + 4) == Battler(0) || R32(B + 4) == Battler(1)) && !(cnt == 2 && cur == 0)) SoloRound(cur);
        // the first round sets the menu up for the left Pokémon again without resetting the counts: the right one's again
        else if (!host && phase == Phase.Picking && R32(B + 0x12C) == 0 && (R32(B + 8) != B + 0x12C || R32(B + 4) != R32(R32(B) + 8))) StartRound(false);
        lastBlk = blk;
        if (phase == Phase.Picking)
        {
            int v = R32(B + 0x128 + 4 * ownSlot);
            if (Complete(v)) Lock(v);
        }
        if (phase == Phase.Assist) Assist();
        return phase == Phase.Locked;
    }

    void SoloRound(int slot)
    {
        int who = R32(B + 4), pos = who == Battler(0) ? 0 : who == Battler(1) ? 1 : -1;
        if (pos < 0) return;
        RestoreBag();
        solo = true; soloSlot = slot; soloAct = 0; myAct = 0; otherAct = 0; goSent = false;
        if ((pos == 0) == host) { ownSlot = slot; phase = Phase.Picking; snapshot = saveState(); Log.Write("co-op battle: round " + (round + 1) + " – only your Pokémon chooses"); }
        else { phase = Phase.Assist; assistAt = -1; assistTries = 0; Log.Write("co-op battle: round " + (round + 1) + " – only your partner's Pokémon chooses"); }
    }

    // the other player's choice, tapped into this game's own menu (FIGHT → move → target, or POKéMON → Pokémon → SHIFT)
    void Assist()
    {
        BlockInput = true;
        if (soloAct == 0) return;
        int now = R32(B + 0x128 + 4 * soloSlot);
        if ((soloAct & 0xF) == 2 && Complete(now) && now != soloAct)
        {   // the item went over a move picked here
            W32(B + 0x128 + 4 * soloSlot, soloAct); phase = Phase.Running; BlockInput = false;
            Log.Write("co-op battle: partner's item " + soloAct.ToString("X") + " written in"); return;
        }
        if (now == soloAct) { phase = Phase.Running; BlockInput = false; Log.Write("co-op battle: partner's choice " + soloAct.ToString("X") + " tapped in"); return; }
        if (Complete(now) && assistAt >= 0 && frames - assistAt > 20) { Log.Write("co-op battle: tapped in " + now.ToString("X") + " instead of " + soloAct.ToString("X") + " – the games may differ now"); phase = Phase.Running; BlockInput = false; return; }
        if (assistAt < 0 || frames - assistAt > 420) { assistAt = frames; if (++assistTries > 20) { Log.Write("co-op battle: couldn't tap the partner's choice in"); phase = Phase.Running; BlockInput = false; return; } }
        int t = frames - assistAt;
        if ((soloAct & 0xF) == 3)
        {
            int idx = soloAct >> 7;
            if (t < 6) Tap(220, 355); else if (t >= 120 && t < 126) Tap(idx % 2 == 0 ? 60 : 190, 210 + 45 * (idx / 2)); else if (t >= 240 && t < 246) Tap(128, 290);
            return;
        }
        if ((soloAct & 0xF) == 2)
        {   // an item from the other player's Bag, which this game may not have: pick the first move, then write the item over it
            if (t < 6) Tap(128, 270); else if (t >= 120 && t < 126) Tap(64, 243); else if (t >= 240 && t < 246) Tap(64, 250);
            return;
        }
        int move = soloAct >> 7, target = (soloAct >> 4) & 7, bp = R32(B + 4), k = 0;
        while (k < 4 && (Marshal.ReadInt16(mem(), (bp + 0x104 + 14 * k) & 0x3FFFFF) & 0xFFFF) != move) k++;
        if (k == 4) { Log.Write("co-op battle: the partner's move " + move + " isn't known here"); phase = Phase.Running; BlockInput = false; return; }
        int[] mx = { 64, 192, 64, 192 }, my = { 243, 243, 300, 300 }, tx = { 64, 192, 192, 64 }, ty = { 300, 250, 300, 250 };
        if (t < 6) Tap(128, 270);
        else if (t >= 120 && t < 126) Tap(mx[k], my[k]);
        else if (t >= 240 && t < 246 && target < 4) Tap(tx[target], ty[target]);
    }

    void KeepBag(int otherV)
    {
        if ((otherV & 0xF) != 2 || bagKeep != null) return;
        bagAt = R32(0x02000024) + 0x920 + BagOffset;
        bagKeep = new byte[BagSize];
        Marshal.Copy(new IntPtr(mem().ToInt64() + (bagAt & 0x3FFFFF)), bagKeep, 0, BagSize);
    }

    bool BagTaken()
    {
        var now = new byte[BagSize];
        Marshal.Copy(new IntPtr(mem().ToInt64() + (bagAt & 0x3FFFFF)), now, 0, BagSize);
        for (int i = 0; i < BagSize; i++) if (now[i] != bagKeep[i]) return true;
        return false;
    }

    void RestoreBag()
    {
        if (bagKeep == null) return;
        Marshal.Copy(bagKeep, 0, new IntPtr(mem().ToInt64() + (bagAt & 0x3FFFFF)), BagSize);
        bagKeep = null;
        Log.Write("co-op battle: Bag put back (the partner's item came from their own Bag)");
    }

    void StartRound(bool early)
    {
        if (host) W8(B + 0x120, 1);                                 // only the left Pokémon needs a choice here
        else
        {   // the right one's menu straight away: the client's current Pokémon, and the menu's own record if it has one already
            int left = R32(R32(B) + 4), right = R32(R32(B) + 8);
            W8(B + 0x121, 1); if (!early) W8(B + 0x122, 1);
            W32(B + 4, right); W32(B + 8, B + 0x12C); W32(B + 0x58, 1);
            int ui = FindMenuRecord(left);
            if (ui > 0) { W32(ui, B + 0x12C); W32(ui + 4, right); W32(ui + 8, 1); }
        }
        RestoreBag();
        bool fresh = phase != Phase.Picking;
        solo = false; ownSlot = host ? 0 : 1;
        phase = Phase.Picking; myAct = 0; goSent = false; wantBack = false;
        if (fresh) otherAct = 0;
        ApplyReserved();
        snapshot = saveState();
        if (fresh) Log.Write("co-op battle: round " + (round + 1) + " – your choice");
    }

    void Lock(int v)
    {
        int sw = SwitchTo(v);
        if (host && sw >= 0 && SwitchTo(otherAct) == sw)
        {   // the partner locked this Pokémon in first (the party screen was open before it was greyed out)
            Back(); say("Your partner is already sending that Pokémon in – pick again"); return;
        }
        myAct = v; phase = Phase.Locked;
        link.Send("LOCK " + round + " " + v);
        say("Waiting for your partner… (B: change your choice)");
        Log.Write("co-op battle: locked " + v.ToString("X"));
        if (solo && host) { goSent = true; link.Send("GOSOLO " + round + " " + v); Go(v, v); return; }
        if (host) TryGo();
    }

    void TryGo()
    {
        if (!host || phase != Phase.Locked || otherAct == 0 || goSent) return;
        goSent = true;
        link.Send("GO " + round + " " + myAct + " " + otherAct);
        Go(myAct, otherAct);
    }

    void Go(int left, int right)
    {
        if (solo) { round++; phase = Phase.Running; myAct = 0; otherAct = 0; say(""); Log.Write("co-op battle: round " + round + " goes (one chooser): " + left.ToString("X")); return; }
        KeepBag(host ? right : left);
        if (host) { W32(B + 0x12C, right); W8(B + 0x120, 2); W8(B + 0x121, 1); W8(B + 0x122, 2); }
        else W32(B + 0x128, left);
        round++; phase = Phase.Running; otherAct = 0; myAct = 0;
        Log.Write("co-op battle: round " + round + " goes: " + left.ToString("X") + " / " + right.ToString("X"));
        say("");
    }

    // back to the start of the round's menu: nothing random happened in between, so nothing else changes
    void Back()
    {
        loadState(snapshot);
        phase = Phase.Picking; myAct = 0; goSent = false; wantBack = false;
        ApplyReserved();
    }

    // the other player's locked-in switch shows as "STAND BY" in this game (or is cleared again)
    void ApplyReserved()
    {
        if (B < 0) return;
        int sw = SwitchTo(otherAct);
        if (sw >= 0) { W8(B + 0x194, sw); W8(B + 0x19A, 1); }
        else { W8(B + 0x194, 0); W8(B + 0x19A, 0); }
    }

    // the player pressed B while waiting
    // B pressed (the window's keys): in patch mode the game itself is waiting, the choice is taken back from there
    int errorSaidAt = Environment.TickCount - 2000;
    public void PressB() { if (patch != null) try { patch.TakeBack(); } catch (Exception e) { Log.Write("co-op: B: " + e.Message); } }
    public void BKey(bool down) { if (patch != null) patch.BKey(down); }

    public void TakeBack()
    {
        if (phase != Phase.Locked) return;
        if (host)
        {
            if (goSent) return;
            Back(); link.Send("UNLOCK " + round);
            say("");
            Log.Write("co-op battle: host took the choice back");
        }
        else if (!wantBack) { wantBack = true; link.Send("UNLOCKREQ " + round); }
    }

    // while holding: messages, and nothing else
    public void Pump()
    {
        string m;
        while ((m = link.Poll()) != null)
        {
            string[] p = m.Split(' ');
            int r; if (p.Length < 2 || !int.TryParse(p[1], out r)) continue;
            if (r != round) { Log.Write("co-op battle: ignored '" + m + "' in round " + round); continue; }
            switch (p[0])
            {
                case "LOCK":
                    if (host && phase == Phase.Assist)
                    {   // the partner's Pokémon was the only one choosing: go, and tap its choice in here
                        soloAct = int.Parse(p[2]); KeepBag(soloAct); link.Send("GOSOLO " + round + " " + soloAct); round++;
                        Log.Write("co-op battle: round " + round + " goes (one chooser): " + soloAct.ToString("X"));
                        break;
                    }
                    otherAct = int.Parse(p[2]);
                    if (host && phase == Phase.Locked && SwitchTo(myAct) >= 0 && SwitchTo(myAct) == SwitchTo(otherAct))
                    {   // both want the same Pokémon: the host locked first, the partner picks again
                        otherAct = 0; link.Send("REJECT " + round); break;
                    }
                    if (phase == Phase.Picking) ApplyReserved();
                    TryGo();
                    break;
                case "UNLOCK":                                       // the host took its choice back
                    otherAct = 0;
                    if (phase == Phase.Picking) ApplyReserved();
                    break;
                case "UNLOCKREQ":                                    // the partner wants its choice back
                    if (!host || goSent) break;
                    otherAct = 0; link.Send("UNLOCKOK " + round);
                    if (phase == Phase.Picking) ApplyReserved();
                    break;
                case "UNLOCKOK":
                    if (!host && phase == Phase.Locked) { Back(); say(""); Log.Write("co-op battle: partner took the choice back"); }
                    break;
                case "REJECT":
                    if (!host && phase == Phase.Locked) { Back(); say("Your partner is already sending that Pokémon in – pick again"); }
                    break;
                case "SWITCHIN":
                    { int s = int.Parse(p[2]); if (s == 0 || s == 1) faintGot[s] = int.Parse(p[3]); }
                    break;
                case "GOSOLO":                                       // only one Pokémon chose: nothing to write over the other
                    if (!host && phase == Phase.Assist) { soloAct = int.Parse(p[2]); KeepBag(soloAct); round++; }
                    else if (!host && phase == Phase.Locked) { solo = true; Go(int.Parse(p[2]), int.Parse(p[2])); }
                    break;
                case "GO":
                    if (!host && phase == Phase.Locked) Go(int.Parse(p[2]), int.Parse(p[3]));
                    break;
            }
        }
    }
}
