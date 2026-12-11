// Weshonator 3000 – a minimal WebSocket server (RFC 6455) on 127.0.0.1 for the embedded game: the emulator sends every
// frame (binary) and small JSON notes (text) to the app page; the page sends keys, touches and commands back.
// Only connections with the right token are accepted. Built with app_launcher.cs (C# 5, .NET Framework 4).
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

class WsServer
{
    readonly TcpListener listener;
    readonly string token;
    public readonly int Port;
    public Action<string> OnText;                               // a message from a page
    public Action OnClient;                                     // a page connected
    readonly List<Client> clients = new List<Client>();

    class Client
    {
        public TcpClient Tcp; public NetworkStream S;
        public readonly object WriteLock = new object();
        public byte[] PendingFrame;                             // newest frame waiting to be sent (older ones are dropped)
        public readonly AutoResetEvent Wake = new AutoResetEvent(false);
        public volatile bool Dead;
    }

    public WsServer(int port, string token)
    {
        this.token = token;
        listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        new Thread(Accept) { IsBackground = true, Name = "ws accept" }.Start();
    }

    public int Count { get { lock (clients) return clients.Count; } }

    void Accept()
    {
        while (true)
        {
            TcpClient t;
            try { t = listener.AcceptTcpClient(); }
            catch (ObjectDisposedException) { return; }
            catch (InvalidOperationException) { return; }
            catch (Exception e) { Log.Write("game connection: accept failed (" + e.Message + "), going on"); Thread.Sleep(100); continue; }
            ThreadPool.QueueUserWorkItem(delegate { Handshake(t); });
        }
    }

    void Handshake(TcpClient t)
    {
        try
        {
            t.NoDelay = true;
            t.SendTimeout = 10000;                                // a stalled page can't hold up the game's thread for long
            t.ReceiveTimeout = 10000;                             // the upgrade request comes at once (cleared after it)
            NetworkStream s = t.GetStream();
            // read the HTTP upgrade request up to the blank line
            StringBuilder req = new StringBuilder();
            int b, crlf = 0;
            while (crlf < 4 && (b = s.ReadByte()) >= 0 && req.Length < 8192)
            {
                req.Append((char)b);
                crlf = (b == '\r' || b == '\n') ? crlf + 1 : 0;
            }
            t.ReceiveTimeout = 0;                                 // from now on the page may be quiet for as long as it likes
            string text = req.ToString(), key = null, path = "";
            foreach (string line in text.Split(new[] { "\r\n" }, StringSplitOptions.None))
            {
                if (line.StartsWith("GET ")) path = line.Split(' ')[1];
                if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase)) key = line.Substring(18).Trim();
            }
            if (key == null || !path.Contains("t=" + token)) { t.Close(); return; }
            string accept;
            using (SHA1 h = SHA1.Create()) accept = Convert.ToBase64String(h.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            byte[] resp = Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");
            s.Write(resp, 0, resp.Length);
            Client c = new Client { Tcp = t, S = s };
            lock (clients) clients.Add(c);
            new Thread(() => Sender(c)) { IsBackground = true, Name = "ws send" }.Start();
            if (OnClient != null) OnClient();
            Reader(c);
        }
        catch { try { t.Close(); } catch { } }
    }

    void Reader(Client c)
    {
        try
        {
            List<byte> message = new List<byte>();
            while (!c.Dead)
            {
                int b0 = c.S.ReadByte(), b1 = c.S.ReadByte();
                if (b0 < 0 || b1 < 0) break;
                int op = b0 & 15; bool fin = (b0 & 0x80) != 0;
                long len = b1 & 127;
                if (len == 126) len = (c.S.ReadByte() << 8) | c.S.ReadByte();
                else if (len == 127) { len = 0; for (int i = 0; i < 8; i++) len = (len << 8) | (uint)c.S.ReadByte(); }
                if (len > 1 << 20) break;
                byte[] mask = new byte[4];
                if ((b1 & 0x80) != 0) ReadAll(c.S, mask, 4);
                byte[] data = new byte[len];
                ReadAll(c.S, data, (int)len);
                for (int i = 0; i < data.Length; i++) data[i] ^= mask[i % 4];
                if (op == 8) break;                             // close
                if (op == 9) { Send(c, 10, data); continue; }   // ping -> pong
                if (op >= 8) continue;                          // other control frames (pong) may come between a message's parts
                if (op == 0 || op == 1 || op == 2) message.AddRange(data);
                if (message.Count > 16 * 1024 * 1024) break;    // a message this big isn't from the page
                if (fin && (op == 0 || op == 1) && message.Count > 0)
                {
                    string msg = Encoding.UTF8.GetString(message.ToArray());
                    message.Clear();
                    if (OnText != null) try { OnText(msg); } catch (Exception e) { Log.Write("ws message: " + e.Message); }
                }
                else if (fin) message.Clear();
            }
        }
        catch { }
        Drop(c);
    }

    static void ReadAll(Stream s, byte[] b, int n)
    {
        int got = 0;
        while (got < n) { int r = s.Read(b, got, n - got); if (r <= 0) throw new IOException("closed"); got += r; }
    }

    void Drop(Client c)
    {
        c.Dead = true; c.Wake.Set();
        lock (clients) clients.Remove(c);
        try { c.Tcp.Close(); } catch { }
    }

    // frames: only the newest one per client is kept, so a slow page skips frames instead of falling behind
    public void SendFrame(byte[] frame)
    {
        lock (clients) foreach (Client c in clients) { c.PendingFrame = frame; c.Wake.Set(); }
    }
    void Sender(Client c)
    {
        while (!c.Dead)
        {
            c.Wake.WaitOne(1000);
            byte[] f = Interlocked.Exchange(ref c.PendingFrame, null);
            if (f == null) continue;
            try { Send(c, 2, f); } catch { Drop(c); }
        }
    }

    public void SendText(string text)
    {
        byte[] b = Encoding.UTF8.GetBytes(text);
        List<Client> l; lock (clients) l = new List<Client>(clients);
        foreach (Client c in l) try { Send(c, 1, b); } catch { Drop(c); }
    }

    static void Send(Client c, int op, byte[] data)
    {
        lock (c.WriteLock)
        {
            byte[] head;
            if (data.Length < 126) head = new byte[] { (byte)(0x80 | op), (byte)data.Length };
            else if (data.Length < 65536) head = new byte[] { (byte)(0x80 | op), 126, (byte)(data.Length >> 8), (byte)data.Length };
            else
            {
                head = new byte[10]; head[0] = (byte)(0x80 | op); head[1] = 127;
                long n = data.Length; for (int i = 9; i >= 2; i--) { head[i] = (byte)n; n >>= 8; }
            }
            c.S.Write(head, 0, head.Length);
            c.S.Write(data, 0, data.Length);
        }
    }

    public void Stop() { try { listener.Stop(); } catch { } lock (clients) foreach (Client c in clients.ToArray()) Drop(c); }
}
