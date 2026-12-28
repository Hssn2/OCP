using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

public class Waiting
{
    public string To, Text; // the id of the peer
    public bool Sending;
    public Action<string> Show; // why it is still here; null when it has arrived
}

// Messages that have not arrived yet. The file is encrypted with the key that Windows keeps for this user.
public class Outbox
{
    readonly string path;
    public readonly List<Waiting> All = new List<Waiting>();

    public Outbox(string path)
    {
        this.path = path;
        if (!File.Exists(path)) return;
        try
        {
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            using (var reader = new BinaryReader(new MemoryStream(plain)))
                for (int left = reader.ReadInt32(); left > 0; left--) All.Add(new Waiting { To = reader.ReadString(), Text = reader.ReadString() });
        }
        catch (CryptographicException) { } // damaged, or from another user: nobody can read it any more
    }

    public bool OnDisk { get { return File.Exists(path); } }

    public void Save()
    {
        if (All.Count == 0) { if (OnDisk) File.Delete(path); return; }
        var plain = new MemoryStream();
        using (var writer = new BinaryWriter(plain))
        {
            writer.Write(All.Count);
            foreach (var each in All) { writer.Write(each.To); writer.Write(each.Text); }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path + ".new", ProtectedData.Protect(plain.ToArray(), null, DataProtectionScope.CurrentUser));
        if (OnDisk) File.Replace(path + ".new", path, null); else File.Move(path + ".new", path);
    }
}
