using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading;

namespace ClaudeMonitor
{
    /// <summary>A published version of the program, as GitHub describes it.</summary>
    sealed class Release
    {
        public Version Number;
        public string Asset;        // where GitHub serves the installer
        public long Size;
        public string Sha256;       // lower-case hex, or null when GitHub published none
    }

    /// <summary>
    /// Looks at the project's GitHub release for a newer installer, once an hour and when asked, and runs that installer
    /// when the person presses Install or has chosen automatic updates. This is the only part of the program that uses the network.
    /// </summary>
    static class Updates
    {
        const string InstallerName = "ClaudeMonitorSetup.exe", GitHubApi = "https://api.github.com/";
        static readonly string Latest = GitHubApi + "repos/" + Brand.Repo.Substring("https://github.com/".Length) + "/releases/latest";
        static readonly AutoResetEvent Wake = new AutoResetEvent(false);
        static Thread thread;
        static volatile bool stopping, installAsked;

        /// <summary>Raised on the worker thread when <see cref="Available"/> or <see cref="Note"/> changed.</summary>
        public static event Action Changed;

        /// <summary>The release that is newer than this copy, or null.</summary>
        public static volatile Release Available;

        /// <summary>One sentence on how the last look went.</summary>
        public static volatile string Note = "Not checked yet.";

        /// <summary>This copy: the version people see, then the build number that orders the releases.</summary>
        public static readonly Version Current = new Version(Version.Parse(Brand.Version).Major, Version.Parse(Brand.Version).Minor, Brand.Build);

        public static string Name(Version number) { return number.ToString(2) + ", build " + number.Build; }

        public static void Start()
        {
            thread = new Thread(Loop) { IsBackground = true, Name = "updates", Priority = ThreadPriority.BelowNormal };
            thread.Start();
        }

        public static void Stop() { stopping = true; Wake.Set(); }

        public static void CheckNow() { Wake.Set(); }

        /// <summary>Looks again and, if a newer version is there, installs it.</summary>
        public static void InstallNow() { installAsked = true; Wake.Set(); }

        public static string Headline(Release release) { return "Update available (Version " + Name(release.Number) + ")"; }

        static void Loop()
        {
            DateTime lastNote = DateTime.MinValue;
            bool asked = Wake.WaitOne(TimeSpan.FromMinutes(1));     // at sign-in the network is often not up yet
            while (!stopping)
            {
                if (asked || Config.Text("updates") != "off")
                {
                    var watch = Stopwatch.StartNew();
                    Cycle();
                    Log.Timing("updates", watch, ref lastNote, 5000);           // a request to GitHub
                }
                asked = Wake.WaitOne(TimeSpan.FromHours(1));
            }
        }

        static void Say(string note)
        {
            Note = note;
            Action changed = Changed;
            if (changed != null) changed();
        }

        static void Cycle()
        {
            bool byHand = installAsked;
            installAsked = false;
            Say("Looking at GitHub...");
            Release latest;
            try
            {
                using (HttpWebResponse response = Send(Latest, "application/vnd.github+json"))
                using (var reader = new StreamReader(response.GetResponseStream()))
                    latest = Read(reader.ReadToEnd());
            }
            catch (Exception e) when (e is WebException || e is IOException || e is FormatException)
            {
                Log.Write("updates", "check failed: " + e.Message);
                Say("Could not check: " + Reason(e));
                return;
            }

            Available = latest.Number > Current ? latest : null;
            if (Available == null) { Say("Up to date. Checked " + Clock.Short(DateTime.Now) + "."); return; }
            Say(Headline(latest));
            // An automatic update closes the program, so it waits while unsaved text is in the settings editor.
            if (!byHand && SettingsPage.Unsaved) { Say(Headline(latest) + ". Waiting: unsaved changes in Settings."); return; }
            if (byHand || (Config.Text("updates") == "auto" && Config.Text("updateTried") != latest.Number.ToString())) Apply(latest, byHand);
        }

        static string Reason(Exception e)
        {
            var web = e as WebException;
            var response = web == null ? null : web.Response as HttpWebResponse;
            if (web == null) return e.Message;
            if (response == null) return "GitHub could not be reached.";
            if (response.StatusCode == HttpStatusCode.NotFound) return "GitHub shows no release yet.";
            return "GitHub answered " + (int)response.StatusCode + ".";
        }

        /// <summary>Reads GitHub's description of a release. Throws FormatException when it is not one this program can install.</summary>
        public static Release Read(string json)
        {
            var top = Json.Parse(json) as JObject;
            Version number;
            if (top == null || !Version.TryParse(top.Str("tag_name").TrimStart('v'), out number)) throw new FormatException("The release has no version number.");
            // The tag carries the version people see; the release notes end with the build number.
            var build = System.Text.RegularExpressions.Regex.Match(top.Str("body"), @"\bBuild (\d{1,6})\b");
            number = new Version(number.Major, number.Minor, build.Success ? int.Parse(build.Groups[1].Value) : 0);
            JObject asset = (top["assets"] as List<object> ?? new List<object>()).OfType<JObject>().FirstOrDefault(a => a.Str("name") == InstallerName);
            if (asset == null || !asset.Str("url").StartsWith(GitHubApi, StringComparison.Ordinal)) throw new FormatException("The release holds no installer.");
            string digest = asset.Str("digest");
            return new Release
            {
                Number = number, Asset = asset.Str("url"), Size = asset["size"] is long ? (long)asset["size"] : 0,
                Sha256 = digest.StartsWith("sha256:", StringComparison.Ordinal) ? digest.Substring(7).ToLowerInvariant() : null,
            };
        }

        static HttpWebResponse Send(string address, string accept)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(address);
            request.UserAgent = "ClaudeMonitor/" + Brand.Version;
            request.Accept = accept;
            request.Timeout = request.ReadWriteTimeout = 30000;
            return (HttpWebResponse)request.GetResponse();
        }

        static void Apply(Release release, bool byHand)
        {
            string file = Paths.In("update", InstallerName);
            Say("Downloading Version " + Name(release.Number) + "...");
            try { Download(release, file); }
            catch (Exception e) when (e is WebException || e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)
            {
                Log.Write("updates", "Version " + Name(release.Number) + " not installed: " + e.Message);
                Say("Version " + Name(release.Number) + " could not be installed: " + e.Message);
                return;
            }
            // Remembered so that an installer that fails is not run again every hour; cleared when the new version starts.
            Config.Set("updateTried", release.Number.ToString());
            Log.Write("updates", "installing Version " + Name(release.Number));
            Say("Installing Version " + Name(release.Number) + "...");
            Process.Start(new ProcessStartInfo(file, "/silent /update" + (byHand ? "" : " /noopen")) { UseShellExecute = false }).Dispose();
        }

        /// <summary>Fetches the installer and refuses it unless its size, its hash and its own version details are what GitHub announced.</summary>
        static void Download(Release release, string file)
        {
            using (HttpWebResponse response = Send(release.Asset, "application/octet-stream"))
            using (Stream from = response.GetResponseStream())
            using (FileStream to = File.Create(file))
                from.CopyTo(to);

            if (new FileInfo(file).Length != release.Size) throw new InvalidDataException("the download is incomplete.");
            if (release.Sha256 != null)
                using (SHA256 sha = SHA256.Create())
                using (FileStream read = File.OpenRead(file))
                    if (BitConverter.ToString(sha.ComputeHash(read)).Replace("-", "").ToLowerInvariant() != release.Sha256)
                        throw new InvalidDataException("the download does not match what GitHub published.");
            FileVersionInfo about = FileVersionInfo.GetVersionInfo(file);
            if (about.ProductName != Brand.Name || new Version(about.FileMajorPart, about.FileMinorPart, about.FileBuildPart) != release.Number)
                throw new InvalidDataException("the download is not Version " + Name(release.Number) + " of " + Brand.Name + ".");
        }
    }
}
