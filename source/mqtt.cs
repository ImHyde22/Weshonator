// Weshonator 3000 – a small MQTT 3.1.1 client over TLS (port 8883), enough for SoulLink: connect with a last will,
// subscribe, publish retained messages, keep-alive pings and automatic reconnects. One instance per relay server.
// Built with app_launcher.cs (C# 5, .NET Framework 4).
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;

class MqttClient
{
    public readonly string Host; readonly int port;
    readonly string clientId;
    public Action<string, byte[]> OnMessage;                   // topic, payload
    public Action OnConnected;
    public volatile bool Connected;
    readonly List<string> subscriptions = new List<string>();
    readonly object writeLock = new object();
    Stream stream; TcpClient tcp;
    volatile bool stopped;
    string willTopic; byte[] willPayload;
    ushort nextId = 1; DateTime connectedAt;
    ushort NextId() { lock (writeLock) { ushort id = nextId++; if (nextId == 0) nextId = 1; return id; } }

    public MqttClient(string host, int port, string clientId) { Host = host; this.port = port; this.clientId = clientId; }

    public void SetWill(string topic, byte[] payload) { willTopic = topic; willPayload = payload; }
    public void Subscribe(string filter) { lock (subscriptions) if (!subscriptions.Contains(filter)) subscriptions.Add(filter); if (Connected) SendSubscribe(filter); }
    public void Start() { new Thread(Run) { IsBackground = true, Name = "mqtt " + Host }.Start(); }
    public void Stop() { stopped = true; try { if (Connected) Send(new byte[] { 0xE0, 0 }); } catch { } Close(); }

    void Run()
    {
        int wait = 2000;
        while (!stopped)
        {
            try
            {
                tcp = new TcpClient();
                IAsyncResult ar = tcp.BeginConnect(Host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(8000)) throw new IOException("timeout");
                tcp.EndConnect(ar);
                tcp.NoDelay = true;
                // a relay that stops answering (but keeps the connection open) must not look connected forever: the
                // handshake and its answer get 15 s; afterwards something comes at least every 30 s (the answers to our
                // pings), so 90 s of silence means it's dead and we connect again. A write that hangs gives up after 20 s.
                tcp.ReceiveTimeout = 15000; tcp.SendTimeout = 20000;
                SslStream ssl = new SslStream(tcp.GetStream(), false);
                ssl.AuthenticateAsClient(Host, null, (SslProtocols)3072, true);       // TLS 1.2
                stream = ssl;
                SendConnect();
                int type; byte[] body = ReadPacket(out type);
                if (type != 2 || body.Length < 2 || body[1] != 0) throw new IOException("refused " + (body.Length > 1 ? body[1] : -1));
                ssl.ReadTimeout = 90000;
                Connected = true; connectedAt = DateTime.UtcNow;   // the wait only shrinks again once the connection held a while
                lock (subscriptions) foreach (string s in subscriptions) SendSubscribe(s);
                if (OnConnected != null) ThreadPool.QueueUserWorkItem(delegate { try { OnConnected(); } catch (Exception e) { Log.Write("mqtt: " + e.Message); } });
                // keep-alive pings on a timer; the reader blocks (the TLS layer buffers data, so polling the socket could miss it)
                using (Timer ping = new Timer(delegate { try { Send(new byte[] { 0xC0, 0 }); } catch { Close(); } }, null, 30000, 30000))
                    while (!stopped)
                    {
                        byte[] p = ReadPacket(out type);
                        if (type == 3) HandlePublish(p);
                    }
            }
            catch (Exception e) { if (!stopped) Log.Write("mqtt " + Host + ": " + e.Message); }
            if (Connected && (DateTime.UtcNow - connectedAt).TotalSeconds >= 30) wait = 2000;   // it stayed up: quick again next time
            Connected = false;
            Close();
            if (stopped) break;
            Thread.Sleep(wait);
            wait = Math.Min(wait * 2, 60000);
        }
    }

    int flags;                                                  // flags of the last packet read
    void HandlePublish(byte[] p)
    {
        int tl = (p[0] << 8) | p[1];
        string topic = Encoding.UTF8.GetString(p, 2, tl);
        int at = 2 + tl, qos = (flags >> 1) & 3;
        if (qos > 0)
        {
            int id = (p[at] << 8) | p[at + 1]; at += 2;
            Send(new byte[] { 0x40, 2, (byte)(id >> 8), (byte)id });          // PUBACK
        }
        byte[] payload = new byte[p.Length - at];
        Array.Copy(p, at, payload, 0, payload.Length);
        if (OnMessage != null) try { OnMessage(topic, payload); } catch (Exception e) { Log.Write("mqtt message: " + e.Message); }
    }

    public bool Publish(string topic, byte[] payload, bool retain)
    {
        if (!Connected) return false;
        List<byte> b = new List<byte>();
        Str(b, topic);
        ushort id = NextId();
        b.Add((byte)(id >> 8)); b.Add((byte)id);               // QoS 1
        b.AddRange(payload);
        try { Send(Packet((byte)(0x32 | (retain ? 1 : 0)), b)); return true; } catch { return false; }
    }

    void SendConnect()
    {
        List<byte> b = new List<byte>();
        Str(b, "MQTT"); b.Add(4);
        byte f = 0x02;                                          // clean session
        if (willTopic != null) f |= 0x04 | 0x08 | 0x20;         // will, QoS 1, retained
        b.Add(f); b.Add(0); b.Add(60);                          // keep-alive 60 s
        Str(b, clientId);
        if (willTopic != null) { Str(b, willTopic); b.Add((byte)(willPayload.Length >> 8)); b.Add((byte)willPayload.Length); b.AddRange(willPayload); }
        Send(Packet(0x10, b));
    }
    void SendSubscribe(string filter)
    {
        List<byte> b = new List<byte>();
        ushort id = NextId();
        b.Add((byte)(id >> 8)); b.Add((byte)id);
        Str(b, filter); b.Add(1);                               // QoS 1: retained state arrives reliably
        try { Send(Packet(0x82, b)); } catch { }
    }

    static void Str(List<byte> b, string s) { byte[] u = Encoding.UTF8.GetBytes(s); b.Add((byte)(u.Length >> 8)); b.Add((byte)u.Length); b.AddRange(u); }
    static byte[] Packet(byte head, List<byte> body)
    {
        List<byte> p = new List<byte> { head };
        int n = body.Count;
        do { byte d = (byte)(n % 128); n /= 128; if (n > 0) d |= 0x80; p.Add(d); } while (n > 0);
        p.AddRange(body);
        return p.ToArray();
    }
    void Send(byte[] data) { lock (writeLock) { stream.Write(data, 0, data.Length); stream.Flush(); } }

    byte[] ReadPacket(out int type)
    {
        int h = stream.ReadByte();
        if (h < 0) throw new IOException("closed");
        type = h >> 4; flags = h & 15;
        int len = 0, mul = 1, d;
        do { d = stream.ReadByte(); if (d < 0) throw new IOException("closed"); len += (d & 127) * mul; mul *= 128; } while ((d & 128) != 0 && mul < 128 * 128 * 128 * 128);
        if (len > 4 * 1024 * 1024) throw new IOException("packet too big");
        byte[] buf = new byte[len];
        int got = 0;
        while (got < len) { int r = stream.Read(buf, got, len - got); if (r <= 0) throw new IOException("closed"); got += r; }
        return buf;
    }

    void Close()
    {
        try { if (stream != null) stream.Dispose(); } catch { }
        try { if (tcp != null) tcp.Close(); } catch { }
        stream = null; tcp = null;
    }
}
