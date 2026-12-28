using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

// Another computer. Its id is the fingerprint of its certificate, so nobody else can pose as it.
public class Peer
{
    public string Id, Name, Given; // Given: what the user calls it, null when nothing else than its own name
    public bool Paired, Grouped; // Grouped: together in a group, see Groups.cs
    public bool Trusted { get { return Paired || Grouped; } }
    public bool Asks, Checking, Told, Telling; // Asks: wants to pair; Told: is up to date about the groups
    public DateTime TellAgain;
    public IPEndPoint At; // where it was last heard, maybe before a restart; null when never
    public DateTime Seen;
    public string Called { get { return Given ?? Name; } }
    // Of a trusted computer only after it has proven its id, see Heard.
    public bool Online { get { return (DateTime.UtcNow - Seen).TotalSeconds < 3.2 * Lan.AnnounceSeconds; } }
}

public enum TransferState { Waiting, Moving, Done, Refused, Failed }

public class Transfer
{
    public string Name, SavedAs;
    public long Size, Moved;
    public TransferState State;
    volatile bool cancelled;
    Link link;

    // The other side sees the connection break.
    public void Cancel()
    {
        cancelled = true;
        var open = link;
        if (open != null) open.Dispose();
    }

    internal void Use(Link opened)
    {
        link = opened;
        if (cancelled) opened.Dispose();
    }
}

// One encrypted connection (TLS), in which both sides have proven that they own their certificate.
class Link : IDisposable
{
    readonly TcpClient tcp;
    readonly SslStream tls;
    public string Id; // of the other side

    // "expected" is null for whoever comes in; who that is gets checked before anything it says is used.
    Link(TcpClient tcp, string expected)
    {
        this.tcp = tcp;
        tcp.NoDelay = true;
        tls = new SslStream(tcp.GetStream(), false, (sender, certificate, chain, errors) =>
        {
            if (certificate == null) return false;
            Id = Lan.IdOf(certificate);
            return expected == null || Id == expected;
        }, (sender, host, mine, theirs, issuers) => mine[0]);
        Wait(10);
    }

    public static Link Accept(TcpClient tcp, X509Certificate2 me)
    {
        var link = new Link(tcp, null);
        try { link.tls.AuthenticateAsServer(me, true, SslProtocols.Tls12, false); link.RefuseFixedKey(); }
        catch { link.Dispose(); throw; }
        return link;
    }

    public static Link Open(IPEndPoint at, string id, X509Certificate2 me)
    {
        var tcp = new TcpClient(AddressFamily.InterNetwork);
        Link link = null;
        try
        {
            if (!tcp.ConnectAsync(at.Address, at.Port).Wait(4000)) throw new IOException(Lang.T("Bağlantı kurulamadı."));
            link = new Link(tcp, id);
            link.tls.AuthenticateAsClient("OCP", new X509CertificateCollection { me }, SslProtocols.Tls12, false);
            link.RefuseFixedKey();
            return link;
        }
        catch { tcp.Close(); if (link != null) link.Dispose(); throw; }
    }

    // Every connection must use a key of its own, so that recorded traffic stays unreadable even if a certificate is stolen later.
    void RefuseFixedKey() { if (tls.KeyExchangeAlgorithm == ExchangeAlgorithmType.RsaKeyX) throw new AuthenticationException(); }

    public void Wait(int seconds) { tls.ReadTimeout = tls.WriteTimeout = seconds * 1000; }

    public byte[] Read(int count)
    {
        var bytes = new byte[count];
        for (int at = 0; at < count;)
        {
            int got = tls.Read(bytes, at, count - at);
            if (got == 0) throw new EndOfStreamException();
            at += got;
        }
        return bytes;
    }

    public int ReadSome(byte[] buffer, int most)
    {
        int got = tls.Read(buffer, 0, most);
        if (got == 0) throw new EndOfStreamException();
        return got;
    }

    public byte ReadByte() { return Read(1)[0]; }
    public long ReadLong() { return BitConverter.ToInt64(Read(8), 0); }

    public string ReadText(int most)
    {
        int length = BitConverter.ToInt32(Read(4), 0);
        if (length < 0 || length > most) throw new InvalidDataException();
        return Encoding.UTF8.GetString(Read(length));
    }

    public void Write(byte[] bytes, int count) { tls.Write(bytes, 0, count); }

    public void Write(params object[] parts)
    {
        var all = new MemoryStream();
        foreach (var part in parts)
        {
            var bytes = part is byte ? new[] { (byte)part } : part is long ? BitConverter.GetBytes((long)part) : part as byte[] ?? Encoding.UTF8.GetBytes((string)part);
            if (part is string) all.Write(BitConverter.GetBytes(bytes.Length), 0, 4);
            all.Write(bytes, 0, bytes.Length);
        }
        tls.Write(all.ToArray());
    }

    public void Dispose()
    {
        tls.Dispose();
        tcp.Close();
    }
}

// Finds other OCPs on the local network, pairs with them, and exchanges messages and files with the paired ones.
// The events and questions come from background threads.
public partial class Lan : IDisposable
{
    public const int Port = 47815, AnnounceSeconds = 5, LongestText = 10000;
    const byte Pair = 1, Text = 2, File = 3, No = 0, Yes = 1;
    public const int AnswerSeconds = 120;

    readonly X509Certificate2 me;
    readonly string myId, myName;
    readonly Dictionary<string, Peer> peers = new Dictionary<string, Peer>();
    readonly TcpListener listener;
    readonly UdpClient radio;
    readonly Timer announcing;
    readonly bool everywhere;
    volatile bool closed;
    volatile IPAddress lookingAt;
    int connections, pairingNow;
    DateTime pairingUntil, nextPairing, nextSeek;
    string addresses; // of this computer

    public event Action Changed; // somebody came, went, or was paired
    public event Action<Peer, string> TextCame;
    public event Action<bool> PairingEnded; // true when paired
    public Func<string, string, Task<bool>> CodeShown; // name and code: does the other screen show the same?
    public Func<Peer, Group, Transfer, Task<bool>> FileOffered; // the group is null when it is between the two
    public string Folder; // for files that come in

    // Only a test listens on a loopback address, and does not call around on the network.
    public Lan(X509Certificate2 me, string name, IEnumerable<Peer> paired, IPAddress listenOn, IEnumerable<string> savedGroups = null)
    {
        this.me = me;
        myId = IdOf(me);
        myName = name;
        foreach (var peer in paired) peers[peer.Id] = peer;
        foreach (var group in (savedGroups ?? new string[0]).Select(Group.Load).Where(g => g != null)) groups[group.Id] = group;
        Regroup();
        listener = new TcpListener(listenOn, Port);
        try { listener.Start(); }
        catch (SocketException)
        {
            listener = new TcpListener(listenOn, 0); // taken, for example by another user of this computer; the port is announced anyway
            listener.Start();
        }
        Background(Listen);
        everywhere = listenOn.Equals(IPAddress.Any);
        radio = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        radio.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        radio.Client.Bind(new IPEndPoint(listenOn, Port));
        Background(Hear);
        if (everywhere) announcing = new Timer(s => { Announce(); SeekWhenMissing(); Share(); Raise(Changed); }, null, 0, AnnounceSeconds * 1000);
    }

    public string Id { get { return myId; } }
    public int ListensAt { get { return ((IPEndPoint)listener.LocalEndpoint).Port; } }

    public static string IdOf(X509Certificate certificate)
    {
        using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(certificate.GetRawCertData())).Replace("-", "");
    }

    // The private key stays in the Windows key store under this name and cannot be exported.
    public static X509Certificate2 Certificate(string keyName, byte[] saved)
    {
        if (saved != null && CngKey.Exists(keyName))
        {
            using (var key = new RSACng(CngKey.Open(keyName)))
            using (var known = new X509Certificate2(saved))
            using (var its = known.GetRSAPublicKey())
                if (its.ExportParameters(false).Modulus.SequenceEqual(key.ExportParameters(false).Modulus)) return known.CopyWithPrivateKey(key);
        }
        var create = new CngKeyCreationParameters { KeyCreationOptions = CngKeyCreationOptions.OverwriteExistingKey, ExportPolicy = CngExportPolicies.None };
        create.Parameters.Add(new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.None));
        using (var key = new RSACng(CngKey.Create(CngAlgorithm.Rsa, keyName, create)))
            return new CertificateRequest("CN=OCP", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(50));
    }

    // While true, this computer tells its name around and others can ask to pair. Ends by itself.
    public bool Pairing
    {
        get { return DateTime.UtcNow < pairingUntil; }
        set
        {
            lock (peers) foreach (var old in peers.Values.Where(p => !p.Trusted).ToList()) peers.Remove(old.Id);
            pairingUntil = value ? DateTime.UtcNow.AddSeconds(AnswerSeconds) : default(DateTime);
            lookingAt = null;
            Background(Announce);
        }
    }

    // Also asks at this address while pairing, for networks that keep the computers from finding each other.
    public void Look(IPAddress address)
    {
        lookingAt = address;
        Background(Announce);
    }

    public List<Peer> Peers()
    {
        lock (peers) return peers.Values.Where(p => p.Paired || p.Asks && p.Online && Pairing).OrderBy(p => p.Called, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public void Forget(Peer peer)
    {
        lock (peers)
        {
            peer.Paired = false;
            if (!peer.Grouped) peers.Remove(peer.Id);
        }
        Raise(Changed);
    }

    void Background(Action work)
    {
        Task.Factory.StartNew(() =>
        {
            try { work(); }
            catch (Exception e) { if (!closed && !Broken(e)) throw; }
        }, TaskCreationOptions.LongRunning);
    }

    // What a lost connection, a stranger or nonsense from the other side ends in.
    static bool Broken(Exception e)
    {
        if (e is AggregateException) e = e.GetBaseException();
        return e is IOException || e is SocketException || e is ObjectDisposedException || e is AuthenticationException || e is InvalidDataException || e is InvalidOperationException || e is System.ComponentModel.Win32Exception;
    }

    static void Raise(Action action) { if (action != null) action(); }

    // ---- Finding each other ----

    public void Announce()
    {
        var to = new HashSet<IPAddress>();
        if (everywhere) to.UnionWith(Networks().Select(n => Broadcast(n.Address, n.IPv4Mask)));
        // Some networks drop broadcasts, so the known addresses are called directly as well.
        lock (peers) to.UnionWith(peers.Values.Where(p => p.At != null).Select(p => p.At.Address));
        var typed = lookingAt;
        if (typed != null && Pairing) to.Add(typed);
        Call(to);
    }

    static List<UnicastIPAddressInformation> Networks()
    {
        return NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).ToList();
    }

    // When broadcasts are dropped and both addresses have changed, only asking everybody around for the id is left.
    // Whoever starts or gets another address does so once, and then hourly, so that the network is left in peace.
    void SeekWhenMissing()
    {
        var networks = Networks();
        var now = string.Join(",", networks.Select(n => n.Address));
        if (now != addresses) nextSeek = DateTime.UtcNow.AddSeconds(15); // the usual ways first
        addresses = now;
        if (DateTime.UtcNow < nextSeek) return;
        nextSeek = DateTime.UtcNow.AddHours(1);
        lock (peers) if (!peers.Values.Any(p => p.Trusted && !p.Online)) return;
        Background(() => { foreach (var network in networks) Call(Neighbours(network.Address, network.IPv4Mask)); });
    }

    // Of a large network only the 254 addresses around this one.
    public static List<IPAddress> Neighbours(IPAddress address, IPAddress mask)
    {
        Func<IPAddress, uint> number = ip => BitConverter.ToUInt32(ip.GetAddressBytes().Reverse().ToArray(), 0);
        uint own = number(address), hosts = ~number(mask);
        if (hosts > 1023) hosts = 255;
        var all = new List<IPAddress>();
        for (uint i = 1; i < hosts; i++)
            if (((own & ~hosts) | i) != own) all.Add(new IPAddress(BitConverter.GetBytes((own & ~hosts) | i).Reverse().ToArray()));
        return all;
    }

    public void Call(IEnumerable<IPAddress> to)
    {
        // Only while pairing does the name go out; a paired computer knows the id.
        var hello = Encoding.UTF8.GetBytes("OCP1 " + myId + " " + ListensAt + (Pairing ? " 1 " + myName : " 0 "));
        foreach (var address in to)
        {
            try { radio.Send(hello, hello.Length, new IPEndPoint(address, Port)); }
            catch (SocketException) { } // that network just went away
            catch (ObjectDisposedException) { return; }
        }
    }

    public static IPAddress Broadcast(IPAddress address, IPAddress mask)
    {
        return new IPAddress(address.GetAddressBytes().Zip(mask.GetAddressBytes(), (a, m) => (byte)(a | ~m)).ToArray());
    }

    void Hear()
    {
        while (!closed)
        {
            var from = new IPEndPoint(IPAddress.Any, 0);
            byte[] packet;
            try { packet = radio.Receive(ref from); }
            catch (SocketException) { Thread.Sleep(100); continue; } // Windows reports here that an earlier packet was not wanted
            Heard(Encoding.UTF8.GetString(packet), from.Address);
        }
    }

    // Anybody can send this, also from the address that a paired computer had before. So that one is asked to prove its id first.
    public void Heard(string hello, IPAddress from)
    {
        var part = Regex.Match(hello, @"^OCP1 ([0-9A-F]{64}) (\d{1,5}) ([01]) (.*)$", RegexOptions.Singleline);
        int port;
        if (!part.Success || part.Groups[1].Value == myId || !int.TryParse(part.Groups[2].Value, out port) || port < 1 || port > 65535) return;
        string id = part.Groups[1].Value;
        bool came;
        lock (peers)
        {
            Peer peer;
            if (!peers.TryGetValue(id, out peer))
            {
                if (part.Groups[3].Value != "1" || !Pairing || peers.Values.Count(p => !p.Trusted) >= 50) return;
                peers[id] = peer = new Peer { Id = id, Name = CleanName(part.Groups[4].Value) };
            }
            else if (!peer.Trusted && part.Groups[3].Value != "1") { peers.Remove(id); return; }
            peer.Asks = part.Groups[3].Value == "1";
            came = !peer.Online;
            var at = new IPEndPoint(from, port);
            if (!peer.Trusted) peer.At = at;
            else if (came)
            {
                if (peer.Checking) return;
                peer.Checking = true;
                Background(() => Check(peer, at));
                return;
            }
            else if (!at.Equals(peer.At)) return; // a second network card, or somebody else; a new address counts once the old one is silent
            peer.Seen = DateTime.UtcNow;
        }
        if (came) Welcome();
    }

    void Check(Peer peer, IPEndPoint at)
    {
        try
        {
            using (Link.Open(at, peer.Id, me)) { }
            lock (peers)
            {
                peer.At = at;
                peer.Seen = DateTime.UtcNow;
                peer.Told = false; // it may have missed something
                peer.TellAgain = default(DateTime);
            }
        }
        finally { peer.Checking = false; }
        Welcome();
    }

    void Welcome()
    {
        Announce(); // so that the newcomer need not wait for our turn
        Share();
        Raise(Changed);
    }

    // Short enough to compare by eye; what counts is always the whole id.
    public static string Short(string id) { return id.Substring(0, 4) + "-" + id.Substring(4, 4) + "-" + id.Substring(8, 4); }

    // Names from outside: no control characters, nor ones that turn the text around.
    static string Clean(string name, int most)
    {
        var clean = new string(name.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format).ToArray()).Trim();
        return clean.Length > most ? clean.Substring(0, most) : clean;
    }

    static string CleanName(string name)
    {
        var clean = Clean(name, 40);
        return clean == "" ? Lang.T("Adsız bilgisayar") : clean;
    }

    // ---- Connections that come in ----

    void Listen()
    {
        while (!closed)
        {
            TcpClient tcp;
            try { tcp = listener.AcceptTcpClient(); }
            catch (SocketException) { if (closed) return; Thread.Sleep(100); continue; }
            if (Interlocked.Increment(ref connections) > 20)
            {
                Interlocked.Decrement(ref connections);
                tcp.Close();
                continue;
            }
            Background(() =>
            {
                try { using (tcp) using (var link = Link.Accept(tcp, me)) Answer(link); }
                finally { Interlocked.Decrement(ref connections); }
            });
        }
    }

    void Answer(Link link)
    {
        byte what = link.ReadByte();
        if (what == Pair) { AnswerPairing(link); return; }
        Peer peer;
        lock (peers) if (!peers.TryGetValue(link.Id, out peer) || !peer.Trusted) return; // strangers get no answer
        if (what == Roster) AnswerRoster(link, peer);
        else if (what == Leaving) AnswerLeaving(link);
        else if (what == GroupText) AnswerGroupText(link, peer);
        else if (what == GroupFile)
        {
            var group = Shared(link.ReadText(32), link.Id);
            if (group != null) Receive(link, peer, group);
        }
        else if (!peer.Paired) return; // the rest is only between the two
        else if (what == Text)
        {
            var text = link.ReadText(LongestText * 3);
            if (TextCame != null) TextCame(peer, text);
            link.Write(Yes);
        }
        else if (what == File) Receive(link, peer, null);
    }

    // ---- Pairing: both screens show a code made from both certificates, and both users say that it is the same ----
    // The one who asks first commits to a random number, so that somebody in between cannot search for certificates or
    // numbers that make the two codes equal: there is one try in a million, and the waits below keep the tries few.

    void AnswerPairing(Link link)
    {
        lock (peers) if (!Pairing || DateTime.UtcNow < nextPairing) return;
        if (Interlocked.Exchange(ref pairingNow, 1) == 1) return;
        try
        {
            lock (peers) nextPairing = DateTime.UtcNow.AddSeconds(5);
            var name = CleanName(link.ReadText(400));
            var commitment = link.Read(32);
            var mine = Random();
            link.Write(myName, mine);
            var theirs = link.Read(32);
            if (!Hash(theirs).SequenceEqual(commitment)) return;
            Agree(link, name, Code(link.Id, myId, theirs, mine));
        }
        finally
        {
            lock (peers) nextPairing = DateTime.UtcNow.AddSeconds(5);
            pairingNow = 0;
        }
    }

    public void PairWith(Peer stranger)
    {
        if (Interlocked.Exchange(ref pairingNow, 1) == 1) return;
        try
        {
            using (var link = Link.Open(stranger.At, stranger.Id, me))
            {
                var mine = Random();
                link.Write(Pair, myName, Hash(mine));
                var name = CleanName(link.ReadText(400));
                var theirs = link.Read(32);
                link.Write(mine);
                Agree(link, name, Code(myId, link.Id, mine, theirs));
            }
        }
        finally { pairingNow = 0; }
    }

    void Agree(Link link, string name, string code)
    {
        bool paired = false;
        try
        {
            bool same = Ask(CodeShown(name, code));
            link.Write(same ? Yes : No);
            link.Wait(AnswerSeconds + 10);
            if (!same || link.ReadByte() != Yes) return;
            lock (peers)
            {
                Peer peer;
                if (!peers.TryGetValue(link.Id, out peer)) peers[link.Id] = peer = new Peer { Id = link.Id };
                peer.Name = name;
                peer.Paired = true;
            }
            paired = true;
            Pairing = false;
        }
        catch (Exception e) { if (!Broken(e)) throw; } // the other side said no and hung up
        finally
        {
            if (PairingEnded != null) PairingEnded(paired);
            Raise(Changed);
        }
    }

    static bool Ask(Task<bool> answer) { return answer.Wait(AnswerSeconds * 1000) && answer.Result; }

    public static string Code(string asking, string answering, byte[] askingNumber, byte[] answeringNumber)
    {
        var hash = Hash(Encoding.ASCII.GetBytes("OCP pairing " + asking + " " + answering + " ").Concat(askingNumber).Concat(answeringNumber).ToArray());
        return (BitConverter.ToUInt64(hash, 0) % 1000000).ToString("000 000", CultureInfo.InvariantCulture);
    }

    static byte[] Hash(byte[] bytes) { using (var sha = SHA256.Create()) return sha.ComputeHash(bytes); }

    static byte[] Random()
    {
        var bytes = new byte[32];
        using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
        return bytes;
    }

    // ---- Messages and files ----

    // Throws when it did not arrive.
    public void Send(Peer to, string text)
    {
        using (var link = OpenTo(to))
        {
            link.Write(Text, text);
            if (link.ReadByte() != Yes) throw new IOException();
        }
    }

    Link OpenTo(Peer to)
    {
        if (to.At == null) throw new IOException(Lang.T("Bu bilgisayar ağda görünmüyor."));
        return Link.Open(to.At, to.Id, me);
    }

    // Ends in transfer.State, as does Receive.
    public void Send(Peer to, string path, Transfer transfer, string group = null)
    {
        try
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var link = OpenTo(to))
            {
                transfer.Use(link);
                transfer.Size = file.Length;
                if (group == null) link.Write(File, transfer.Name, transfer.Size);
                else link.Write(GroupFile, group, transfer.Name, transfer.Size);
                link.Wait(AnswerSeconds + 10);
                if (link.ReadByte() != Yes) { transfer.State = TransferState.Refused; return; }
                transfer.State = TransferState.Moving;
                link.Wait(60);
                var buffer = new byte[1 << 16];
                while (transfer.Moved < transfer.Size)
                {
                    int got = file.Read(buffer, 0, buffer.Length);
                    if (got == 0) throw new EndOfStreamException();
                    link.Write(buffer, got);
                    transfer.Moved += got;
                }
                transfer.State = link.ReadByte() == Yes ? TransferState.Done : TransferState.Failed;
            }
        }
        catch (Exception e)
        {
            transfer.State = TransferState.Failed;
            if (!Broken(e) && !(e is UnauthorizedAccessException)) throw;
        }
    }

    void Receive(Link link, Peer from, Group group)
    {
        var transfer = new Transfer { Name = SafeName(link.ReadText(4000)), Size = link.ReadLong() };
        if (transfer.Size < 0) return;
        transfer.Use(link);
        string part = Path.Combine(Folder, transfer.Name + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".ocp");
        try
        {
            if (!Ask(FileOffered(from, group, transfer)))
            {
                transfer.State = TransferState.Refused;
                link.Write(No);
                return;
            }
            Directory.CreateDirectory(Folder);
            using (var file = new FileStream(part, FileMode.CreateNew, FileAccess.Write))
            {
                file.SetLength(transfer.Size); // a full disk fails now, not at the end
                transfer.State = TransferState.Moving;
                link.Write(Yes);
                link.Wait(60);
                var buffer = new byte[1 << 16];
                while (transfer.Moved < transfer.Size)
                {
                    int got = link.ReadSome(buffer, (int)Math.Min(buffer.Length, transfer.Size - transfer.Moved));
                    file.Write(buffer, 0, got);
                    transfer.Moved += got;
                }
            }
            MarkAsForeign(part);
            transfer.SavedAs = MoveToFree(part, Path.Combine(Folder, transfer.Name));
            transfer.State = TransferState.Done;
            link.Write(Yes);
        }
        catch (Exception e)
        {
            if (transfer.State != TransferState.Done)
            {
                transfer.State = TransferState.Failed;
                try { System.IO.File.Delete(part); } catch (IOException) { }
            }
            if (!Broken(e) && !(e is UnauthorizedAccessException)) throw;
        }
    }

    // Never overwrites: "rapor (2).pdf".
    static string MoveToFree(string part, string wanted)
    {
        for (int i = 1; ; i++)
        {
            var path = i == 1 ? wanted : Path.Combine(Path.GetDirectoryName(wanted), Path.GetFileNameWithoutExtension(wanted) + " (" + i + ")" + Path.GetExtension(wanted));
            if (System.IO.File.Exists(path) || Directory.Exists(path)) continue;
            System.IO.File.Move(part, path);
            return path;
        }
    }

    // The sender chooses the name, but not the folder, nor a name that Windows treats specially.
    public static string SafeName(string name)
    {
        name = name.Substring(name.LastIndexOfAny(new[] { '/', '\\' }) + 1);
        name = Clean(new string(name.Where(c => !Path.GetInvalidFileNameChars().Contains(c)).ToArray()), int.MaxValue).TrimEnd('.', ' ');
        var extension = Path.GetExtension(name);
        if (name.Length > 120) name = name.Substring(0, 100) + (extension.Length <= 20 ? extension : "");
        if (name == "") return "dosya";
        return Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM.|LPT.|CONIN\$|CONOUT\$)\s*(\.|$)", RegexOptions.IgnoreCase) ? "_" + name : name;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    // Like a download, so that Windows warns before a program from another computer runs.
    static void MarkAsForeign(string path)
    {
        using (var handle = CreateFile(path + ":Zone.Identifier", 0x40000000, 0, IntPtr.Zero, 2, 0, IntPtr.Zero))
        {
            if (handle.IsInvalid) return; // a disk without this feature
            using (var mark = new FileStream(handle, FileAccess.Write))
            {
                var text = Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
                mark.Write(text, 0, text.Length);
            }
        }
    }

    public void Dispose()
    {
        closed = true;
        listener.Stop();
        if (announcing != null) announcing.Dispose();
        if (radio != null) radio.Close();
    }
}
