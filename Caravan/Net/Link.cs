using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using ECommons.DalamudServices;

namespace Caravan.Net;

/// <summary>
/// Connects every game client on this PC. Whichever client starts first hosts a tiny relay on
/// 127.0.0.1; the rest connect to it. Every line one client sends is passed to all the others.
/// If the hosting client closes, the others notice and one of them takes over.
/// </summary>
public sealed class Link : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    private readonly int port;
    private readonly Thread thread;
    private readonly CancellationTokenSource cts = new();
    private readonly ConcurrentQueue<Packet> inbox = new();
    private readonly ConcurrentQueue<string> outbox = new();
    private readonly object hubLock = new();
    private readonly List<TcpClient> hubClients = new();

    public string State { get; private set; } = "Starting";
    public bool IsHost { get; private set; }

    public Link(int port)
    {
        this.port = port;
        thread = new Thread(Run) { IsBackground = true, Name = "Caravan link" };
        thread.Start();
    }

    public void Send(Packet p)
    {
        if(outbox.Count > 200) return; // not connected; don't pile up
        outbox.Enqueue(JsonSerializer.Serialize(p, Json));
    }

    public bool TryReceive(out Packet p) => inbox.TryDequeue(out p!);

    private void Run()
    {
        var token = cts.Token;
        while(!token.IsCancellationRequested)
        {
            try
            {
                if(!RunAsClient(token)) RunAsHost(token);
            }
            catch(Exception ex)
            {
                if(!token.IsCancellationRequested) Svc.Log.Debug($"Caravan link: {ex.Message}");
            }
            IsHost = false;
            State = "Reconnecting";
            token.WaitHandle.WaitOne(500 + Random.Shared.Next(700));
        }
    }

    /// <summary>Returns false when nobody is hosting yet.</summary>
    private bool RunAsClient(CancellationToken token)
    {
        using var client = new TcpClient { NoDelay = true };
        try { client.Connect(IPAddress.Loopback, port); }
        catch(SocketException) { return false; }
        State = "Linked";
        using var stream = client.GetStream();
        var reader = new Thread(() => ReadLines(stream, line => Deliver(line), token)) { IsBackground = true };
        reader.Start();
        var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        while(!token.IsCancellationRequested && client.Connected && reader.IsAlive)
        {
            while(outbox.TryDequeue(out var line)) writer.WriteLine(line);
            Thread.Sleep(15);
        }
        return true;
    }

    private void RunAsHost(CancellationToken token)
    {
        var listener = new TcpListener(IPAddress.Loopback, port);
        try { listener.Start(); }
        catch(SocketException) { return; } // someone else just took it
        IsHost = true;
        State = "Linked (hosting)";
        try
        {
            while(!token.IsCancellationRequested)
            {
                while(listener.Pending())
                {
                    var c = listener.AcceptTcpClient();
                    c.NoDelay = true;
                    lock(hubLock) hubClients.Add(c);
                    var captured = c;
                    new Thread(() =>
                    {
                        try { ReadLines(captured.GetStream(), line => { Deliver(line); Relay(line, captured); }, token); }
                        catch { }
                        lock(hubLock) hubClients.Remove(captured);
                        try { captured.Close(); } catch { }
                    }) { IsBackground = true }.Start();
                }
                while(outbox.TryDequeue(out var line)) Relay(line, null);
                Thread.Sleep(15);
            }
        }
        finally
        {
            listener.Stop();
            lock(hubLock)
            {
                foreach(var c in hubClients) { try { c.Close(); } catch { } }
                hubClients.Clear();
            }
        }
    }

    private void Relay(string line, TcpClient? except)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        lock(hubLock)
        {
            for(var i = hubClients.Count - 1; i >= 0; i--)
            {
                var c = hubClients[i];
                if(c == except) continue;
                try { c.GetStream().Write(bytes, 0, bytes.Length); }
                catch { try { c.Close(); } catch { } hubClients.RemoveAt(i); }
            }
        }
    }

    private static void ReadLines(NetworkStream stream, Action<string> onLine, CancellationToken token)
    {
        try
        {
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while(!token.IsCancellationRequested)
            {
                var line = reader.ReadLine();
                if(line == null) break;
                if(line.Length > 0) onLine(line);
            }
        }
        catch { }
    }

    private void Deliver(string line)
    {
        try
        {
            var p = JsonSerializer.Deserialize<Packet>(line, Json);
            if(p != null && inbox.Count < 2000) inbox.Enqueue(p);
        }
        catch { }
    }

    public void Dispose()
    {
        cts.Cancel();
        lock(hubLock)
        {
            foreach(var c in hubClients) { try { c.Close(); } catch { } }
        }
    }
}
