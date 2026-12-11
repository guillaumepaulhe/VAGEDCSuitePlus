using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VAGSuite
{
    /// <summary>A GitHub release that is newer than the running build.</summary>
    public class UpdateInfo
    {
        public Version Version;
        public string Tag = "";
        public string Title = "";
        public string Notes = "";
        public string PageUrl = "";
        /// <summary>The installer asset (VAGEDCSuitePlus-Setup-*.exe); empty when the release has none.</summary>
        public string InstallerUrl = "";
        public string InstallerName = "";
        public long InstallerSize;
        /// <summary>Lower-case hex SHA-256 of the installer, from the asset's digest; empty when GitHub gives none.</summary>
        public string InstallerSha256 = "";
        public bool HasInstaller { get { return InstallerUrl.Length > 0; } }
    }

    /// <summary>
    /// Updates from the GitHub releases of the project (.github/workflows/release.yml publishes them):
    /// reads the latest release, downloads its Setup exe (installer\VAGEDCSuitePlus.iss) and runs it
    /// silently, which closes this app, installs over it and starts it again.
    /// Release builds carry the release tag as their version (build.ps1 -Version); local builds are
    /// "x.y.z-dev" and are never checked automatically.
    /// </summary>
    public static class GitHubUpdater
    {
        public const string Repo = "guillaumepaulhe/VAGEDCSuitePlus";
        public const string ReleasesUrl = "https://github.com/" + Repo + "/releases";
        const string LatestApiUrl = "https://api.github.com/repos/" + Repo + "/releases/latest";
        const string UserAgent = "VAGEDCSuitePlus-Updater";
        const int TimeoutMs = 20000;

        static GitHubUpdater()
        {
            // .NET 3.5 defaults to SSL3/TLS 1.0, which GitHub refuses: add TLS 1.2 (3072) and 1.1 (768).
            // Values are not in the 3.5 enum; Windows 10/11 support them for 3.5 apps. If this
            // throws, Download/GetString fall back to curl.exe.
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)(3072 | 768 | 192);
            }
            catch (Exception) { }
        }

        /// <summary>The running version: the exe's file version (2026.12.11.5 for release v2026.12.11.5).</summary>
        public static Version CurrentVersion
        {
            get
            {
                try
                {
                    return new Version(FileVersionInfo.GetVersionInfo(Application.ExecutablePath).FileVersion);
                }
                catch (Exception)
                {
                    return Assembly.GetExecutingAssembly().GetName().Version;
                }
            }
        }

        /// <summary>True for a build made by the release workflow: its product version is a plain version number.</summary>
        public static bool IsReleaseBuild
        {
            get { return TryParseVersion(Application.ProductVersion) != null; }
        }

        /// <summary>The release page of the running version, or the releases list for a local build.</summary>
        public static string CurrentReleasePageUrl
        {
            get { return IsReleaseBuild ? ReleasesUrl + "/tag/v" + Application.ProductVersion : ReleasesUrl; }
        }

        static Version TryParseVersion(string s)
        {
            if (s == null) return null;
            s = s.Trim();
            if (s.StartsWith("v") || s.StartsWith("V")) s = s.Substring(1);
            if (s.Length == 0) return null;
            foreach (char c in s)
            {
                if (c != '.' && (c < '0' || c > '9')) return null;
            }
            try { return new Version(s); }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// Reads the latest release (drafts and pre-releases are excluded by GitHub). Returns it when it
        /// is newer than the running build, else null. Throws when GitHub cannot be reached.
        /// </summary>
        public static UpdateInfo CheckForUpdate()
        {
            string json = GetString(LatestApiUrl);
            Dictionary<string, object> rel = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            if (rel == null) throw new Exception("Unexpected answer from GitHub.");

            UpdateInfo info = new UpdateInfo();
            info.Tag = Str(rel, "tag_name");
            info.Version = TryParseVersion(info.Tag);
            if (info.Version == null) throw new Exception("The latest release tag '" + info.Tag + "' is not a version.");
            info.Title = Str(rel, "name");
            if (info.Title.Length == 0) info.Title = info.Tag;
            info.Notes = Str(rel, "body").Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
            info.PageUrl = Str(rel, "html_url");
            if (info.PageUrl.Length == 0) info.PageUrl = ReleasesUrl;

            object[] assets = null;
            if (rel.ContainsKey("assets")) assets = rel["assets"] as object[];
            if (assets == null && rel.ContainsKey("assets") && rel["assets"] is ArrayList) assets = ((ArrayList)rel["assets"]).ToArray();
            if (assets != null)
            {
                foreach (object o in assets)
                {
                    Dictionary<string, object> a = o as Dictionary<string, object>;
                    if (a == null) continue;
                    string name = Str(a, "name");
                    if (name.IndexOf("Setup", StringComparison.OrdinalIgnoreCase) < 0
                        || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    info.InstallerName = name;
                    info.InstallerUrl = Str(a, "browser_download_url");
                    long size;
                    if (long.TryParse(Str(a, "size"), out size)) info.InstallerSize = size;
                    string digest = Str(a, "digest");
                    if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                        info.InstallerSha256 = digest.Substring(7).ToLowerInvariant();
                    break;
                }
            }

            return info.Version > CurrentVersion ? info : null;
        }

        static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return "";
            return Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
        }

        public delegate void ProgressHandler(long done, long total);

        /// <summary>
        /// Downloads the installer of <paramref name="info"/> into %TEMP% and checks its size and
        /// SHA-256. Returns its path. Throws on failure, or when <paramref name="cancel"/> turns true.
        /// </summary>
        public static string DownloadInstaller(UpdateInfo info, ProgressHandler progress, Func<bool> cancel)
        {
            if (!info.HasInstaller) throw new InvalidOperationException("This release has no installer.");
            string dir = Path.Combine(Path.GetTempPath(), "VAGEDCSuitePlus-update");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, Path.GetFileName(info.InstallerName));
            string part = path + ".part";
            if (File.Exists(part)) File.Delete(part);

            try
            {
                DownloadWithWebRequest(info.InstallerUrl, part, info.InstallerSize, progress, cancel);
            }
            catch (WebException)
            {
                if (cancel != null && cancel()) throw;
                if (File.Exists(part)) File.Delete(part);
                Curl("-o \"" + part + "\" \"" + info.InstallerUrl + "\"", false);
            }
            if (cancel != null && cancel()) throw new OperationCanceledException();

            try
            {
                long len = new FileInfo(part).Length;
                if (info.InstallerSize > 0 && len != info.InstallerSize)
                    throw new Exception("The download is incomplete (" + len + " of " + info.InstallerSize + " bytes).");
                if (info.InstallerSha256.Length > 0 && Sha256(part) != info.InstallerSha256)
                    throw new Exception("The download does not match the checksum published on GitHub.");
            }
            catch (Exception)
            {
                try { File.Delete(part); }
                catch (Exception) { }
                throw;
            }

            if (File.Exists(path)) File.Delete(path);
            File.Move(part, path);
            return path;
        }

        /// <summary>
        /// Starts the downloaded installer. For an installed copy it runs silently (/UPDATE): it waits
        /// for this app to exit, installs over it into the same folder and starts the new version, so
        /// the caller must exit; returns true. For a portable copy (from the zip) it runs the normal
        /// wizard and the app can stay open; returns false.
        /// </summary>
        public static bool RunInstaller(string installerPath)
        {
            bool silent = IsInstalled;
            ProcessStartInfo psi = new ProcessStartInfo(installerPath,
                silent ? "/SILENT /SUPPRESSMSGBOXES /NORESTART /SP- /UPDATE" : "");
            psi.UseShellExecute = true;
            Process.Start(psi);
            return silent;
        }

        /// <summary>True when the running exe is in a folder the installer manages (it has the uninstaller).</summary>
        public static bool IsInstalled
        {
            get
            {
                try { return File.Exists(Path.Combine(Application.StartupPath, "unins000.exe")); }
                catch (Exception) { return false; }
            }
        }

        public static void OpenUrl(string url)
        {
            try { Process.Start(url); }
            catch (Exception) { }
        }

        static string Sha256(string path)
        {
            using (FileStream fs = File.OpenRead(path))
            using (SHA256 sha = new SHA256Managed())
            {
                byte[] h = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(h.Length * 2);
                foreach (byte b in h) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        static HttpWebRequest NewRequest(string url)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = UserAgent;
            req.Timeout = TimeoutMs;
            req.ReadWriteTimeout = TimeoutMs;
            req.AllowAutoRedirect = true;
            req.CachePolicy = new System.Net.Cache.HttpRequestCachePolicy(System.Net.Cache.HttpRequestCacheLevel.NoCacheNoStore);
            try
            {
                if (req.Proxy != null) req.Proxy.Credentials = CredentialCache.DefaultNetworkCredentials;
            }
            catch (Exception) { }
            return req;
        }

        static string GetString(string url)
        {
            try
            {
                HttpWebRequest req = NewRequest(url);
                req.Accept = "application/vnd.github+json";
                using (WebResponse resp = req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    return sr.ReadToEnd();
                }
            }
            catch (WebException ex)
            {
                // A real HTTP answer (404: no release yet, 403: rate limit) is not a TLS problem.
                HttpWebResponse r = ex.Response as HttpWebResponse;
                if (r != null)
                {
                    if (r.StatusCode == HttpStatusCode.NotFound) throw new Exception("No release is published yet.");
                    throw new Exception("GitHub answered " + (int)r.StatusCode + " " + r.StatusDescription + ".");
                }
                return Curl("-H \"Accept: application/vnd.github+json\" \"" + url + "\"", true);
            }
        }

        static void DownloadWithWebRequest(string url, string dest, long expected, ProgressHandler progress, Func<bool> cancel)
        {
            HttpWebRequest req = NewRequest(url);
            using (WebResponse resp = req.GetResponse())
            using (Stream src = resp.GetResponseStream())
            using (FileStream dst = File.Create(dest))
            {
                long total = resp.ContentLength > 0 ? resp.ContentLength : expected;
                byte[] buf = new byte[81920];
                long done = 0;
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    if (cancel != null && cancel()) throw new OperationCanceledException();
                    dst.Write(buf, 0, n);
                    done += n;
                    if (progress != null) progress(done, total);
                }
            }
        }

        /// <summary>Runs Windows' curl.exe (Windows 10 1803+), for when .NET 3.5 cannot do TLS 1.2.</summary>
        static string Curl(string args, bool captureOutput)
        {
            string curl = Path.Combine(Environment.SystemDirectory, "curl.exe");
            if (!File.Exists(curl))
                throw new Exception("Cannot reach GitHub over HTTPS (TLS 1.2 unavailable and no curl.exe).");
            ProcessStartInfo psi = new ProcessStartInfo(curl, "-fsSL --max-time 600 -A " + UserAgent + " " + args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = captureOutput;
            psi.RedirectStandardError = true;
            if (captureOutput) psi.StandardOutputEncoding = Encoding.UTF8;
            using (Process p = Process.Start(psi))
            {
                // Read stderr on another thread so neither pipe can fill up and block curl.
                string err = "";
                System.Threading.Thread t = new System.Threading.Thread(delegate() { err = p.StandardError.ReadToEnd(); });
                t.IsBackground = true;
                t.Start();
                string output = captureOutput ? p.StandardOutput.ReadToEnd() : "";
                p.WaitForExit();
                t.Join(5000);
                if (p.ExitCode != 0)
                    throw new Exception("Cannot reach GitHub: " + (err.Trim().Length > 0 ? err.Trim() : "curl exit code " + p.ExitCode));
                return output;
            }
        }
    }
}
