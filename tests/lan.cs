// Two or three computers in one process, over loopback; called by test.ps1.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading.Tasks;

public class LanTest
{
    class Computer
    {
        public Lan Lan;
        public string Code, Text, Ended;
        public bool SaysSame = true, TakesFiles = true;
        public Transfer Came;

        public Computer(string name, string folder)
        {
            string key = "OCP test " + Guid.NewGuid();
            Keys.Add(key);
            var made = Lan.Certificate(key, null);
            var again = Lan.Certificate(key, made.RawData); // as after a restart
            Check(Lan.IdOf(made) == Lan.IdOf(again) && again.HasPrivateKey, "certificate survives a restart");
            Lan = new Lan(again, name, new Peer[0], IPAddress.Loopback) { Folder = Path.Combine(folder, name) };
            Lan.CodeShown = (who, code) => { Code = code; return Task.FromResult(SaysSame); };
            Lan.FileOffered = (from, file) => { Came = file; return Task.FromResult(TakesFiles); };
            Lan.TextCame += (from, text) => Text = from.Name + ": " + text;
            Lan.PairingEnded += paired => Ended = paired.ToString();
        }

        public Peer Sees(Computer other, bool pairing)
        {
            Lan.Heard("OCP1 " + other.Lan.Id + " " + other.Lan.ListensAt + (pairing ? " 1 " : " 0 ") + "x", IPAddress.Loopback);
            return Lan.Peers().Find(p => p.Id == other.Lan.Id);
        }
    }

    static readonly List<string> Keys = new List<string>();

    static void Check(bool ok, string what) { if (!ok) throw new Exception("olmadı: " + what); }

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
            a.Lan.Send(bAtA, "çok şey 🙂");
            Check(b.Text == "ali: çok şey 🙂", "message");
            b.Lan.Send(aAtB, "selam");
            Check(a.Text == "berna: selam", "message back");

            // Somebody else at b's address: its certificate is another one.
            var where = bAtA.At;
            bAtA.At = new IPEndPoint(IPAddress.Loopback, c.Lan.ListensAt);
            Check(Fails(() => a.Lan.Send(bAtA, "gizli")) && c.Text == null, "an impostor gets nothing");
            bAtA.At = where;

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
            foreach (var computer in new[] { a, b, c }) if (computer != null) computer.Lan.Dispose();
            foreach (var key in Keys) using (var it = CngKey.Open(key)) it.Delete();
        }
    }
}
