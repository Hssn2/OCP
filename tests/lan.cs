// Two or three computers in one process, over loopback; called by test.ps1.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;

public class LanTest
{
    class Computer
    {
        public Lan Lan;
        public string Code, Text, Ended;
        public bool SaysSame = true, TakesFiles = true;
        public Transfer Came;

        // Each has an address of its own, 127.0.0.2 and up.
        public IPAddress Address = IPAddress.Parse("127.0.0." + (2 + Keys.Count));

        public Computer(string name, string folder, IPAddress address) : this(name, folder) { Address = address; Restart(); }

        public Computer(string name, string folder, params Peer[] paired)
        {
            string key = "OCP test " + Guid.NewGuid();
            Keys.Add(key);
            var made = Lan.Certificate(key, null);
            var again = Lan.Certificate(key, made.RawData); // as after a restart
            Check(Lan.IdOf(made) == Lan.IdOf(again) && again.HasPrivateKey, "certificate survives a restart");
            this.name = name;
            this.folder = folder;
            me = again;
            Start(paired);
        }

        readonly X509Certificate2 me;
        readonly string name, folder;

        void Start(Peer[] paired)
        {
            Lan = new Lan(me, name, paired, Address) { Folder = Path.Combine(folder, name) };
            Lan.CodeShown = (who, code) => { Code = code; return Task.FromResult(SaysSame); };
            Lan.FileOffered = (from, file) => { Came = file; return Task.FromResult(TakesFiles); };
            Lan.TextCame += (from, text) => Text = from.Name + ": " + text;
            Lan.PairingEnded += done => Ended = done.ToString();
        }

        public void Restart(params Peer[] paired)
        {
            var old = Lan;
            old.Dispose();
            Start(paired);
        }

        public Peer Sees(Computer other, bool pairing)
        {
            Lan.Heard("OCP1 " + other.Lan.Id + " " + other.Lan.ListensAt + (pairing ? " 1 " : " 0 ") + "x", other.Address);
            return Finds(other);
        }

        public Peer Finds(Computer other) { return Lan.Peers().Find(p => p.Id == other.Lan.Id); }
    }

    static readonly List<string> Keys = new List<string>();

    static void Check(bool ok, string what) { if (!ok) throw new Exception("olmadı: " + what); }

    static void Record(TcpClient from, TcpClient to, MemoryStream recorded)
    {
        var buffer = new byte[4096];
        try
        {
            for (int got; (got = from.GetStream().Read(buffer, 0, buffer.Length)) > 0;)
            {
                lock (recorded) recorded.Write(buffer, 0, got);
                to.GetStream().Write(buffer, 0, got);
            }
            to.Client.Shutdown(SocketShutdown.Send);
        }
        catch (IOException) { } catch (SocketException) { } catch (ObjectDisposedException) { } // the other end has hung up
    }

    static bool Fails(Action action)
    {
        try { action(); return false; } catch (Exception) { return true; }
    }

    static void Until(Func<bool> done, string what)
    {
        for (int i = 0; i < 100 && !done(); i++) System.Threading.Thread.Sleep(50);
        Check(done(), what);
    }

    public static void Run(string folder)
    {
        Directory.CreateDirectory(folder);
        Computer a = null, b = null, c = null;
        var all = new List<Computer>();
        try
        {
            a = new Computer("ali", folder);
            b = new Computer("berna", folder);
            c = new Computer("cem", folder);

            Check(a.Sees(b, true) == null, "strangers stay hidden outside pairing");
            a.Lan.Pairing = true;
            var bAtA = a.Sees(b, true);
            Check(Fails(() => a.Lan.PairWith(bAtA)) && a.Code == null, "no pairing when the other side is not pairing");

            b.Lan.Pairing = true;
            b.SaysSame = false;
            a.Lan.PairWith(bAtA);
            Check(a.Code != null && a.Code == b.Code, "both show the same code");
            Check(a.Ended == "False" && !bAtA.Paired, "one no is enough");
            Check(Fails(() => a.Lan.PairWith(bAtA)), "no second try right away");
            Check(Fails(() => a.Lan.Send(bAtA, "merhaba")) && b.Text == null, "strangers cannot write");

            b.SaysSame = true;
            System.Threading.Thread.Sleep(5200);
            a.Lan.PairWith(bAtA);
            Until(() => b.Ended == "True", "paired on both sides");
            Check(a.Ended == "True" && bAtA.Paired && bAtA.Name == "berna" && !a.Lan.Pairing && !b.Lan.Pairing, "pairing is over");

            var aAtB = b.Sees(a, false);
            Until(() => aAtB.Online, "online after proving its id");
            a.Lan.Send(bAtA, "çok şey 🙂");
            Check(b.Text == "ali: çok şey 🙂", "message");
            b.Lan.Send(aAtB, "selam");
            Check(a.Text == "berna: selam", "message back");

            // Somebody else at b's address: its certificate is another one.
            var where = bAtA.At;
            bAtA.At = new IPEndPoint(c.Address, c.Lan.ListensAt);
            Check(Fails(() => a.Lan.Send(bAtA, "gizli")) && c.Text == null, "an impostor gets nothing");
            bAtA.At = where;

            // Somebody in between records everything, as Wireshark would.
            const string secret = "çok gizli bir cümle 12345";
            var recorded = new MemoryStream();
            var tap = new TcpListener(IPAddress.Loopback, 0);
            tap.Start();
            var tapping = Task.Run(() =>
            {
                using (var left = tap.AcceptTcpClient())
                using (var right = new TcpClient())
                {
                    right.Connect(where);
                    Task.WaitAll(Task.Run(() => Record(left, right, recorded)), Task.Run(() => Record(right, left, recorded)));
                }
            });
            bAtA.At = (IPEndPoint)tap.LocalEndpoint;
            a.Lan.Send(bAtA, secret);
            bAtA.At = where;
            tapping.Wait(5000);
            tap.Stop();
            Check(b.Text == "ali: " + secret, "message through the tap");
            var seen = recorded.ToArray();
            Check(seen.Length > 1000 && seen[0] == 0x16 && seen[1] == 3, "the tap saw TLS");
            foreach (var plain in new[] { Encoding.UTF8.GetBytes(secret), Encoding.Unicode.GetBytes(secret), Encoding.UTF8.GetBytes("12345") })
                Check(!Enumerable.Range(0, seen.Length - plain.Length).Any(i => seen.Skip(i).Take(plain.Length).SequenceEqual(plain)), "the tap reads nothing");

            // After a restart, with only one side knowing where the other was: a direct call is enough, without any broadcast.
            var e = new Computer("ece", folder);
            all.Add(e);
            var d = new Computer("deniz", folder, new Peer { Id = e.Lan.Id, Name = "ece", Paired = true, At = new IPEndPoint(e.Address, 1) });
            all.Add(d);
            e.Restart(new Peer { Id = d.Lan.Id, Name = "deniz", Paired = true });
            Check(!d.Finds(e).Online && !e.Finds(d).Online, "not seen yet");
            d.Lan.Announce();
            Until(() => d.Finds(e).Online && e.Finds(d).Online, "found again at the last address");
            e.Lan.Send(e.Finds(d), "döndüm");
            d.Lan.Send(d.Finds(e), "hoş geldin");
            Check(d.Text == "ece: döndüm" && e.Text == "deniz: hoş geldin", "messages after the restart");

            // A typed address, for two that cannot find each other.
            var f = new Computer("fatma", folder);
            all.Add(f);
            f.Lan.Pairing = true;
            d.Lan.Pairing = true;
            d.Lan.Look(f.Address);
            Until(() => d.Finds(f) != null && f.Finds(d) != null, "found at the typed address");
            Check(d.Finds(f).Name == "fatma" && f.Finds(d).Name == "deniz", "with their names");

            // Both addresses are new, broadcasts do not arrive, and another OCP has taken over the old one.
            var before = e.Address;
            e.Lan.Dispose();
            var g = new Computer("gamze", folder, before);
            all.Add(g);
            e.Address = IPAddress.Parse("127.0.0.13");
            e.Restart(new Peer { Id = d.Lan.Id, Name = "deniz", Paired = true });
            d.Restart(new Peer { Id = e.Lan.Id, Name = "ece", Paired = true, At = new IPEndPoint(before, g.Lan.ListensAt) });
            Check(Fails(() => d.Lan.Send(d.Finds(e), "gizli")) && g.Text == null, "whoever has the old address gets nothing");
            d.Lan.Call(Lan.Neighbours(d.Address, IPAddress.Parse("255.255.255.240")));
            Until(() => d.Finds(e).Online && e.Finds(d).Online, "found by its id at an unknown address");
            d.Lan.Send(d.Finds(e), "buldum");
            Check(e.Text == "deniz: buldum" && g.Text == null, "and written to");

            // Somebody else says to be a paired computer.
            var real = d.Finds(e).At;
            d.Restart(new Peer { Id = e.Lan.Id, Name = "ece", Paired = true, At = real });
            d.Lan.Heard("OCP1 " + e.Lan.Id + " " + g.Lan.ListensAt + " 0 ", g.Address);
            System.Threading.Thread.Sleep(500);
            Check(!d.Finds(e).Online && d.Finds(e).At.Equals(real), "a borrowed id is neither online nor believed");

            var bytes = new byte[3000001];
            new Random(1).NextBytes(bytes);
            var path = Path.Combine(folder, "rapor.bin");
            File.WriteAllBytes(path, bytes);
            foreach (var name in new[] { "rapor.bin", "rapor (2).bin" })
            {
                var sent = new Transfer { Name = @"..\..\rapor.bin" };
                a.Lan.Send(bAtA, path, sent);
                Check(sent.State == TransferState.Done && b.Came.SavedAs == Path.Combine(folder, "berna", name), "file " + name);
                Check(File.ReadAllBytes(b.Came.SavedAs).SequenceEqual(bytes), "file is the same");
            }
            var empty = Path.Combine(folder, "bos.txt");
            File.WriteAllText(empty, "");
            var nothing = new Transfer { Name = "bos.txt" };
            a.Lan.Send(bAtA, empty, nothing);
            Check(nothing.State == TransferState.Done && File.Exists(b.Came.SavedAs), "empty file");

            b.TakesFiles = false;
            var refused = new Transfer { Name = "x" };
            a.Lan.Send(bAtA, path, refused);
            Check(refused.State == TransferState.Refused, "refused file");
            b.TakesFiles = true;
            var cancelled = new Transfer { Name = "y" };
            cancelled.Cancel();
            a.Lan.Send(bAtA, path, cancelled);
            Check(cancelled.State == TransferState.Failed, "cancelled file");
            Until(() => Directory.GetFiles(Path.Combine(folder, "berna")).Length == 3, "no leftovers");

            b.Lan.Forget(aAtB);
            Check(Fails(() => a.Lan.Send(bAtA, "hâlâ orada mısın")) && !b.Text.Contains("orada"), "a removed computer cannot write");
        }
        finally
        {
            foreach (var computer in new[] { a, b, c }.Concat(all)) if (computer != null) computer.Lan.Dispose();
            foreach (var key in Keys) using (var it = CngKey.Open(key)) it.Delete();
        }
    }
}
