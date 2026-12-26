using System;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;

// The release workflow refuses a tag that differs from this.
[assembly: AssemblyVersion("1.0.0")]

// Finds and installs new versions from the GitHub releases.
public static class Update
{
    const string Releases = "https://github.com/Hssn2/OCP/releases/";

    // Set when Main has to start the new exe after this one has let go of its mutex.
    public static bool Restart;
    public static string RestartWith = ""; // what the new one gets as arguments

    public static Version Current { get { return Assembly.GetExecutingAssembly().GetName().Version; } }

    public static string Exe { get { return Assembly.GetExecutingAssembly().Location; } }

    // Null when this is the newest version.
    public static Task<Version> Check()
    {
        return Task.Run(() =>
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; // GitHub refuses the older default of this compiler
            var request = (HttpWebRequest)WebRequest.Create(Releases + "latest");
            request.Method = "HEAD";
            request.UserAgent = "OCP";
            request.AllowAutoRedirect = false; // the address it points to ends with the version
            using (var response = request.GetResponse())
                return Newer(response.Headers["Location"], Current);
        });
    }

    public static Version Newer(string location, Version current)
    {
        var tag = Regex.Match(location ?? "", @"/tag/v(\d+\.\d+\.\d+)$");
        if (!tag.Success) return null;
        var latest = new Version(tag.Groups[1].Value);
        return latest > current ? latest : null;
    }

    public static async Task Install(Version version)
    {
        await Task.Run(() =>
        {
            string exe = Exe, fresh = Path.ChangeExtension(exe, "new.exe"), old = Path.ChangeExtension(exe, "old.exe");
            using (var web = new WebClient()) web.DownloadFile(Releases + "download/v" + version + "/OCP.exe", fresh);
            if (AssemblyName.GetAssemblyName(fresh).Version.ToString(3) != version.ToString()) throw new InvalidDataException(Lang.T("İndirilen dosya beklenen sürüm değil."));
            // Windows lets a running program be renamed, but not overwritten.
            File.Delete(old);
            File.Move(exe, old);
            try { File.Move(fresh, exe); }
            catch { File.Move(old, exe); throw; }
        });
        Restart = true;
        Application.Current.Shutdown();
    }
}
