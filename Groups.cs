using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

// A group as its owner last described it. Never changed, only replaced (but for Removed), because the screen and the network read it at the same time.
public class Group
{
    public const int Most = 20;

    public string Id, Name, Owner;
    public long Version;
    public bool Left; // by this computer; kept until the others have heard it
    public Dictionary<string, string> Members; // <id> = <name>, with the owner and this computer
    public List<string> Removed = new List<string>(); // by the owner, who has yet to tell them

    // Names have no control characters, see Lan.Clean.
    public string Save()
    {
        return string.Join("\t", new[] { Id, Owner, Version.ToString(), Left ? "1" : "0", Name }.Concat(Members.Select(m => "+" + m.Key + m.Value)).Concat(Removed.Select(r => "-" + r)));
    }

    // Null when it is not a group.
    public static Group Load(string line)
    {
        var part = line.Split('\t');
        long version;
        if (part.Length < 6 || !IsId(part[0], 32) || !IsId(part[1], 64) || !long.TryParse(part[2], out version)) return null;
        var rest = part.Skip(5).Where(p => p.Length >= 65 && IsId(p.Substring(1, 64), 64)).ToList();
        return new Group
        {
            Id = part[0], Owner = part[1], Version = version, Left = part[3] == "1", Name = part[4],
            Members = rest.Where(p => p[0] == '+').GroupBy(p => p.Substring(1, 64)).ToDictionary(p => p.Key, p => p.First().Substring(65)),
            Removed = rest.Where(p => p[0] == '-').Select(p => p.Substring(1)).ToList()
        };
    }

    public static bool IsId(string text, int length) { return text.Length == length && Regex.IsMatch(text, "^[0-9A-F]+$"); }
}

// Groups have no server: every message goes to each member on its own. The owner is paired with all of them and tells them each
// other's ids. That lets them exchange messages and files inside the group, and nothing else.
public partial class Lan
{
    const byte Roster = 4, GroupText = 5, GroupFile = 6, Leaving = 7;

    readonly Dictionary<string, Group> groups = new Dictionary<string, Group>(); // locked with the peers
    readonly Queue<string> seen = new Queue<string>(); // numbers of the last group messages

    public event Action<Peer, Group, string> GroupTextCame;

    public List<Group> Groups()
    {
        lock (peers) return groups.Values.Where(g => !g.Left).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public string[] SavedGroups() { lock (peers) return groups.Values.Select(g => g.Save()).ToArray(); }

    // All that this computer accepts something from: paired, or together in a group.
    public List<Peer> Everyone() { lock (peers) return peers.Values.Where(p => p.Trusted).ToList(); }

    // Makes a group, or changes one of this computer's own when it has an id.
    public Group Make(string id, string name, IEnumerable<string> with)
    {
        Group group;
        lock (peers)
        {
            var old = id == null ? null : groups[id];
            if (old != null && old.Owner != myId) throw new InvalidOperationException();
            var members = new Dictionary<string, string> { { myId, CleanName(myName) } };
            foreach (var other in with) members[other] = peers.ContainsKey(other) ? peers[other].Name : old.Members[other];
            if (members.Count > Group.Most) throw new ArgumentException();
            group = new Group
            {
                Id = old == null ? Guid.NewGuid().ToString("N").ToUpperInvariant() : old.Id, Owner = myId, Name = CleanName(name), Version = old == null ? 1 : old.Version + 1,
                Members = members, Removed = old == null ? new List<string>() : old.Removed.Concat(old.Members.Keys).Distinct().Where(m => !members.ContainsKey(m)).ToList()
            };
            Put(group);
        }
        Share();
        Raise(Changed);
        return group;
    }

    // When the owner leaves, the group ends for everybody.
    public void Leave(Group group)
    {
        lock (peers)
        {
            if (!groups.TryGetValue(group.Id, out group)) return;
            bool own = group.Owner == myId;
            Put(new Group
            {
                Id = group.Id, Owner = group.Owner, Name = group.Name, Version = own ? group.Version + 1 : group.Version, Left = true,
                Members = own ? group.Members.Where(m => m.Key == myId).ToDictionary(m => m.Key, m => m.Value) : group.Members,
                Removed = own ? group.Removed.Concat(group.Members.Keys).Distinct().Where(m => m != myId).ToList() : group.Removed
            });
            if (own && groups[group.Id].Removed.Count == 0) groups.Remove(group.Id); // nobody to tell
        }
        Share();
        Raise(Changed);
    }

    public void ForgetGroups()
    {
        lock (peers) { groups.Clear(); Regroup(); }
        Raise(Changed);
    }

    // The next ones are called inside the lock.

    void Put(Group group)
    {
        groups[group.Id] = group;
        Regroup();
        foreach (var peer in peers.Values) peer.Told = false;
    }

    // Marks the peers that a group needs, also those that this computer is not paired with.
    void Regroup()
    {
        var needed = new Dictionary<string, string>();
        foreach (var group in groups.Values)
        {
            foreach (var member in group.Members) if (!group.Left || member.Key == group.Owner) needed[member.Key] = member.Value;
            foreach (var removed in group.Removed) if (!needed.ContainsKey(removed)) needed[removed] = "?";
        }
        needed.Remove(myId);
        foreach (var one in needed)
        {
            if (!peers.ContainsKey(one.Key)) peers[one.Key] = new Peer { Id = one.Key, Name = one.Value };
            peers[one.Key].Grouped = true;
        }
        foreach (var peer in peers.Values.Where(p => p.Grouped && !needed.ContainsKey(p.Id)).ToList())
        {
            peer.Grouped = false;
            if (!peer.Paired) peers.Remove(peer.Id);
        }
    }

    // ---- Keeping the members up to date ----

    void Share()
    {
        List<Peer> to;
        lock (peers)
        {
            to = peers.Values.Where(p => p.Grouped && p.Online && !p.Told && !p.Telling && DateTime.UtcNow >= p.TellAgain).ToList();
            foreach (var peer in to) peer.Telling = peer.Told = true;
        }
        foreach (var each in to)
        {
            var peer = each;
            Background(() => Tell(peer));
        }
    }

    void Tell(Peer peer)
    {
        bool done = false;
        try
        {
            List<Group> about;
            lock (peers) about = groups.Values.Where(g => g.Owner == myId ? g.Members.ContainsKey(peer.Id) || g.Removed.Contains(peer.Id) : g.Left && g.Owner == peer.Id).ToList();
            foreach (var group in about)
            {
                using (var link = OpenTo(peer))
                {
                    if (group.Owner == myId) link.Write(new object[] { Roster, group.Id, group.Version, group.Name, (long)group.Members.Count }.Concat(group.Members.SelectMany(m => new object[] { m.Key, m.Value })).ToArray());
                    else link.Write(Leaving, group.Id);
                    if (link.ReadByte() != Yes) throw new IOException();
                }
                if (group.Left || !group.Members.ContainsKey(peer.Id)) lock (peers) Settle(group.Id, peer.Id);
            }
            done = true;
        }
        finally
        {
            lock (peers)
            {
                peer.Telling = false;
                if (!done) { peer.Told = false; peer.TellAgain = DateTime.UtcNow.AddSeconds(30); } // for example an older version, without groups
            }
        }
        Raise(Changed);
        Share(); // something may have changed meanwhile
    }

    // Inside the lock: this peer knows that it is out, or that this computer has left.
    void Settle(string id, string peer)
    {
        Group group;
        if (!groups.TryGetValue(id, out group)) return;
        group.Removed = group.Removed.Where(r => r != peer).ToList();
        if (group.Left && group.Removed.Count == 0) groups.Remove(id);
        Regroup();
    }

    void AnswerRoster(Link link, Peer from)
    {
        var group = new Group { Id = link.ReadText(32), Owner = link.Id, Version = link.ReadLong(), Name = CleanName(link.ReadText(400)), Members = new Dictionary<string, string>() };
        long count = link.ReadLong();
        if (!Group.IsId(group.Id, 32) || count < 1 || count > Group.Most) return;
        for (; count > 0; count--)
        {
            string id = link.ReadText(64), name = CleanName(link.ReadText(400));
            if (!Group.IsId(id, 64)) return;
            group.Members[id] = name;
        }
        if (!group.Members.ContainsKey(link.Id)) return;
        lock (peers)
        {
            Group known;
            groups.TryGetValue(group.Id, out known);
            // Only the owner speaks for a group, and only somebody paired can bring in a new one.
            if (known != null ? known.Owner != link.Id : !from.Paired || groups.Count >= 50) return;
            if (!group.Members.ContainsKey(myId)) { if (groups.Remove(group.Id)) Regroup(); }
            else if (known == null || !known.Left && group.Version > known.Version)
            {
                groups[group.Id] = group;
                Regroup();
            }
        }
        link.Write(Yes);
        Raise(Changed);
    }

    void AnswerLeaving(Link link)
    {
        string id = link.ReadText(32);
        lock (peers)
        {
            Group group;
            if (groups.TryGetValue(id, out group) && group.Owner == myId && group.Members.ContainsKey(link.Id))
                Put(new Group { Id = id, Owner = myId, Name = group.Name, Version = group.Version + 1, Left = group.Left, Removed = group.Removed, Members = group.Members.Where(m => m.Key != link.Id).ToDictionary(m => m.Key, m => m.Value) });
        }
        link.Write(Yes);
        Share();
        Raise(Changed);
    }

    // ---- Messages in a group ----

    // The number tells a repeated message from a new one, for when only the confirmation got lost.
    public void Send(Peer to, string group, string number, string text)
    {
        using (var link = OpenTo(to))
        {
            link.Write(GroupText, group, number, text);
            if (link.ReadByte() != Yes) throw new IOException();
        }
    }

    // Null when the two are not together in it, or not yet.
    Group Shared(string id, string with)
    {
        Group group;
        lock (peers) return groups.TryGetValue(id, out group) && !group.Left && group.Members.ContainsKey(with) ? group : null;
    }

    void AnswerGroupText(Link link, Peer from)
    {
        var group = Shared(link.ReadText(32), link.Id);
        string number = link.Id + link.ReadText(32), text = link.ReadText(LongestText * 3);
        if (group == null) { link.Write(No); return; } // the sender tries again later, when the owner has told this computer
        bool again;
        lock (seen)
        {
            again = seen.Contains(number);
            if (!again) seen.Enqueue(number);
            if (seen.Count > 1000) seen.Dequeue();
        }
        if (!again && GroupTextCame != null) GroupTextCame(from, group, text);
        link.Write(Yes);
    }
}
