// DTXManiaNX updater - checks GitHub Releases and updates the game in place.
//
// Channel layout (assets of the latest non-draft, non-prerelease GitHub release):
//   latest.json            {schema, version, exe:{name,sha256,size}, files?:{name,sha256,size}, notes, published}
//   DTXManiaNX.exe         the game binary (small, always shipped)
//   runtime-files.zip      optional overlay: dll/ja-JP/System/... (never Config.ini, *.db, logs)
//
// Usage:
//   DTXManiaNXUpdater.exe --check              print LATEST / UPDATE and exit
//   DTXManiaNXUpdater.exe --apply [--quiet]    download and install the new build
//   --force      ignore the throttle file
//   --dir <p>    update the copy in <p> instead of the updater's own folder
//   --base <u>   alternate channel root (must end with '/')
//
// The running game keeps its old code; the rename-and-copy trick lets the exe be
// replaced while it is open, so the next launch is the new version.
// Kept C# 5 compatible (built with the .NET Framework 4 csc.exe on the build PC).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace DTXManiaNX.Updater
{
    internal static class Program
    {
        private const string AppExeName = "DTXManiaNX.exe";
        private const string UpdaterExeName = "DTXManiaNXUpdater.exe";
        private const string DefaultBase = "https://github.com/dryoo/DTXmaniaNX/releases/latest/download/";
        private const int ThrottleMinutes = 360;
        private const int HttpTimeoutMs = 45000;

        private static string _dir = "";
        private static string _base = DefaultBase;
        private static string _logPath = "";
        private static bool _apply;
        private static bool _quiet;
        private static bool _force;
        private static bool _explicitCheck;

        private static int Main(string[] args)
        {
            Mutex gate = null;
            try
            {
                if (!ParseArgs(args))
                {
                    Console.WriteLine("usage: DTXManiaNXUpdater.exe [--check] [--apply] [--quiet] [--force] [--dir <path>] [--base <url>]");
                    return 1;
                }

                if (_dir.Length == 0)
                    _dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                _dir = Path.GetFullPath(_dir);
                _logPath = ResolveLogPath();

                bool created;
                gate = new Mutex(false, "DTXManiaNXUpdaterMutex", out created);
                bool owned;
                try
                {
                    owned = gate.WaitOne(0, false);
                }
                catch (AbandonedMutexException)
                {
                    owned = true;
                }
                if (!owned)
                {
                    LogLine("SKIP another updater instance is running");
                    return 0;
                }

                LogLine("---- start " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") +
                        " dir=" + _dir + " apply=" + _apply + " quiet=" + _quiet + " force=" + _force);

                CleanupOldArtifacts();

                if (_quiet && !_force && !_explicitCheck && RecentlyChecked())
                {
                    LogLine("SKIP throttled (last check " + LastCheckText() + ")");
                    return 0;
                }

                Version local = LocalVersion();
                if (local == null)
                    LogLine("WARN cannot read local version of " + AppExeName + " (missing or unreadable)");

                string manifestText;
                try
                {
                    manifestText = FetchText(_base + "latest.json");
                }
                catch (Exception ex)
                {
                    LogLine("ERROR manifest " + Describe(ex));
                    if (!_quiet) Console.WriteLine("ERROR manifest: " + Describe(ex));
                    return 1;
                }

                Dictionary<string, object> manifest = null;
                try
                {
                    manifest = new JavaScriptSerializer().DeserializeObject(manifestText) as Dictionary<string, object>;
                }
                catch (Exception ex)
                {
                    LogLine("ERROR manifest json " + Describe(ex));
                    if (!_quiet) Console.WriteLine("ERROR manifest json: " + Describe(ex));
                    return 1;
                }
                if (manifest == null)
                {
                    LogLine("ERROR manifest is not a json object");
                    return 1;
                }

                Version remote;
                if (!TryParseVersion(Str(manifest, "version"), out remote))
                {
                    LogLine("ERROR manifest version invalid: '" + Str(manifest, "version") + "'");
                    return 1;
                }

                string localText = (local == null) ? "none" : local.ToString();

                if (local != null && remote.CompareTo(local) <= 0)
                {
                    MarkChecked();
                    LogLine("LATEST local=" + localText + " remote=" + remote);
                    if (!_quiet) Console.WriteLine("LATEST local=" + localText + " remote=" + remote);
                    return 0;
                }

                MarkChecked();
                LogLine("UPDATE local=" + localText + " remote=" + remote);
                if (!_quiet) Console.WriteLine("UPDATE local=" + localText + " remote=" + remote);
                string notes = Str(manifest, "notes");
                if (!_quiet && notes != null && notes.Length > 0)
                    Console.WriteLine("notes: " + notes);

                if (!_apply)
                {
                    if (!_quiet) Console.WriteLine("dry run; pass --apply to install");
                    return 0;
                }

                Dictionary<string, object> exeEntry = Sub(manifest, "exe");
                string exeAsset = (exeEntry == null) ? AppExeName : Str(exeEntry, "name");
                if (exeAsset == null || exeAsset.Length == 0) exeAsset = AppExeName;
                string exeSha = (exeEntry == null) ? null : Str(exeEntry, "sha256");
                long exeSize = (exeEntry == null) ? 0 : Num(exeEntry, "size");

                string tmpExe = Path.Combine(_dir, AppExeName + ".new");
                DeleteFile(tmpExe);
                if (!DownloadFile(_base + exeAsset, tmpExe, exeSha, exeSize))
                {
                    LogLine("ERROR download failed: " + exeAsset);
                    if (!_quiet) Console.WriteLine("ERROR download failed: " + exeAsset);
                    return 1;
                }
                if (!InstallExe(tmpExe))
                {
                    LogLine("ERROR install failed");
                    if (!_quiet) Console.WriteLine("ERROR install failed (file locked?)");
                    return 1;
                }
                LogLine("INSTALLED " + AppExeName + " " + remote);

                Dictionary<string, object> filesEntry = Sub(manifest, "files");
                if (filesEntry != null)
                {
                    string filesAsset = Str(filesEntry, "name");
                    if (filesAsset != null && filesAsset.Length > 0)
                    {
                        string filesSha = Str(filesEntry, "sha256");
                        long filesSize = Num(filesEntry, "size");
                        string tmpZip = Path.Combine(Path.GetTempPath(), "dtnx_runtime_" + Guid.NewGuid().ToString("N") + ".zip");
                        try
                        {
                            if (!DownloadFile(_base + filesAsset, tmpZip, filesSha, filesSize))
                            {
                                LogLine("WARN overlay download failed: " + filesAsset);
                            }
                            else if (!ApplyOverlay(tmpZip))
                            {
                                LogLine("WARN overlay extract/copy incomplete");
                            }
                            else
                            {
                                LogLine("INSTALLED overlay " + filesAsset);
                            }
                        }
                        finally
                        {
                            DeleteFile(tmpZip);
                        }
                    }
                }

                // README (small, plain file): refreshed with every release without pulling the overlay zip.
                Dictionary<string, object> readmeEntry = Sub(manifest, "readme");
                if (readmeEntry != null)
                {
                    string readmeAsset = Str(readmeEntry, "name");
                    if (readmeAsset == null || readmeAsset.Length == 0) readmeAsset = "README.md";
                    string readmeDest = Path.Combine(_dir, Path.GetFileName(readmeAsset));
                    string readmeSha = Str(readmeEntry, "sha256");
                    long readmeSize = Num(readmeEntry, "size");
                    string localReadmeSha = FileSha256(readmeDest);
                    if (readmeSha != null && readmeSha.Length > 0 && localReadmeSha != null &&
                        string.Equals(localReadmeSha, readmeSha.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        LogLine("README up-to-date");
                    }
                    else
                    {
                        string tmpReadme = readmeDest + ".new";
                        DeleteFile(tmpReadme);
                        if (DownloadFile(_base + readmeAsset, tmpReadme, readmeSha, readmeSize))
                        {
                            try
                            {
                                File.Copy(tmpReadme, readmeDest, true);
                                LogLine("INSTALLED " + Path.GetFileName(readmeDest));
                            }
                            catch (Exception ex)
                            {
                                LogLine("WARN readme " + Describe(ex));
                            }
                            DeleteFile(tmpReadme);
                        }
                    }
                }

                Version now = LocalVersion();
                LogLine("APPLIED now=" + ((now == null) ? "none" : now.ToString()));

                // The updater itself can also be replaced: renaming a running exe is allowed,
                // so the new copy is used from the next launch of the game.
                Dictionary<string, object> updaterEntry = Sub(manifest, "updater");
                if (updaterEntry != null)
                {
                    string updaterAsset = Str(updaterEntry, "name");
                    if (updaterAsset != null && updaterAsset.Length > 0)
                    {
                        string selfTmp = Path.Combine(_dir, UpdaterExeName + ".new");
                        DeleteFile(selfTmp);
                        if (DownloadFile(_base + updaterAsset, selfTmp, Str(updaterEntry, "sha256"), Num(updaterEntry, "size")))
                        {
                            if (InstallSelf(selfTmp))
                                LogLine("INSTALLED self-update (next run)");
                            else
                                LogLine("WARN self-update failed");
                        }
                    }
                }

                if (!_quiet) Console.WriteLine("APPLIED now=" + ((now == null) ? "none" : now.ToString()) + " (restart the game to use it)");
                return 0;
            }
            catch (Exception ex)
            {
                LogLine("ERROR fatal " + Describe(ex));
                if (!_quiet) Console.WriteLine("ERROR fatal: " + Describe(ex));
                return 1;
            }
            finally
            {
                if (gate != null)
                {
                    try { gate.ReleaseMutex(); } catch { }
                    gate.Close();
                }
            }
        }

        // ---------- arguments ----------

        private static bool ParseArgs(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                switch (a.ToLowerInvariant())
                {
                    case "--apply": _apply = true; break;
                    case "--check": _explicitCheck = true; break;
                    case "--quiet": _quiet = true; break;
                    case "--force": _force = true; break;
                    case "--dir":
                        if (++i >= args.Length) return false;
                        _dir = args[i];
                        break;
                    case "--base":
                        if (++i >= args.Length) return false;
                        _base = args[i];
                        break;
                    default:
                        return false;
                }
            }
            if (!_base.EndsWith("/")) _base += "/";
            return true;
        }

        // ---------- versions ----------

        private static Version LocalVersion()
        {
            try
            {
                string path = Path.Combine(_dir, AppExeName);
                if (!File.Exists(path)) return null;
                return AssemblyName.GetAssemblyName(path).Version;
            }
            catch (Exception ex)
            {
                LogLine("WARN local version " + Describe(ex));
                return null;
            }
        }

        private static bool TryParseVersion(string text, out Version version)
        {
            version = null;
            if (text == null) return false;
            text = text.Trim();
            if (text.StartsWith("v", StringComparison.OrdinalIgnoreCase)) text = text.Substring(1);
            try
            {
                version = new Version(text);
                return true;
            }
            catch
            {
                return false;
            }
        }

        // ---------- install ----------

        private static bool InstallExe(string tmpExe)
        {
            return ReplaceBinary(tmpExe, Path.Combine(_dir, AppExeName));
        }

        private static bool InstallSelf(string tmpExe)
        {
            return ReplaceBinary(tmpExe, Path.Combine(_dir, UpdaterExeName));
        }

        private static bool ReplaceBinary(string tmpExe, string target)
        {
            string stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
            string backup = target + ".old-" + stamp;
            bool renamed = false;
            Exception last = null;

            if (File.Exists(target))
            {
                for (int attempt = 0; attempt < 3 && !renamed; attempt++)
                {
                    try
                    {
                        File.Move(target, backup);
                        renamed = true;
                    }
                    catch (Exception ex)
                    {
                        last = ex;
                        Thread.Sleep(700);
                    }
                }
            }
            else
            {
                renamed = true;
            }

            if (!renamed)
            {
                // Last resort: overwrite in place. Works only when the game is not running.
                try
                {
                    File.Copy(tmpExe, target, true);
                    DeleteFile(tmpExe);
                    LogLine("WARN in-place overwrite (rename failed: " + Describe(last) + ")");
                    return true;
                }
                catch (Exception ex)
                {
                    LogLine("ERROR cannot replace exe: " + Describe(ex));
                    return false;
                }
            }

            try
            {
                File.Copy(tmpExe, target, true);
                DeleteFile(tmpExe);
                return true;
            }
            catch (Exception ex)
            {
                LogLine("ERROR copy new exe: " + Describe(ex));
                // Put the old one back so the game still starts.
                try
                {
                    if (!File.Exists(target) && File.Exists(backup)) File.Move(backup, target);
                }
                catch { }
                return false;
            }
        }

        private static bool ApplyOverlay(string zipPath)
        {
            string stage = Path.Combine(Path.GetTempPath(), "dtnx_overlay_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(stage);
                ZipFile.ExtractToDirectory(zipPath, stage);
                string[] files = Directory.GetFiles(stage, "*", SearchOption.AllDirectories);
                int copied = 0, skipped = 0, failed = 0;
                foreach (string src in files)
                {
                    string rel = src.Substring(stage.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (IsUserStateFile(rel))
                    {
                        skipped++;
                        continue;
                    }
                    string dst = Path.Combine(_dir, rel);
                    try
                    {
                        string parent = Path.GetDirectoryName(dst);
                        if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
                        File.Copy(src, dst, true);
                        copied++;
                    }
                    catch (Exception ex)
                    {
                        // A loaded DLL can be locked while the game runs; the next launch will fix it.
                        failed++;
                        LogLine("WARN overlay skip " + rel + " (" + Describe(ex) + ")");
                    }
                }
                LogLine("OVERLAY copied=" + copied + " skipped=" + skipped + " locked=" + failed);
                return failed == 0;
            }
            catch (Exception ex)
            {
                LogLine("ERROR overlay " + Describe(ex));
                return false;
            }
            finally
            {
                try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { }
            }
        }

        private static bool IsUserStateFile(string rel)
        {
            string name = Path.GetFileName(rel);
            string lower = name.ToLowerInvariant();
            if (lower == "config.ini" || lower == "dtxmanialog.txt") return true;
            if (lower.EndsWith(".db") || lower.EndsWith(".pdb")) return true;
            if (lower.StartsWith("config.ini.bak")) return true;
            if (lower.IndexOf(".old-") >= 0) return true;
            return false;
        }

        private static void CleanupOldArtifacts()
        {
            try
            {
                string[] patterns = new string[] { AppExeName + ".old-*", UpdaterExeName + ".old-*" };
                foreach (string pattern in patterns)
                {
                    string[] olds = Directory.GetFiles(_dir, pattern);
                    foreach (string f in olds)
                    {
                        try
                        {
                            if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-7)) File.Delete(f);
                        }
                        catch { }
                    }
                }
                DeleteFile(Path.Combine(_dir, AppExeName + ".new"));
                DeleteFile(Path.Combine(_dir, UpdaterExeName + ".new"));
            }
            catch { }
        }

        // ---------- http ----------

        private static string FetchText(string url)
        {
            try
            {
                return FetchTextCore(AppendCacheBuster(url));
            }
            catch (WebException)
            {
                // Some CDN edges dislike unknown query strings; retry the plain URL.
                return FetchTextCore(url);
            }
        }

        private static string FetchTextCore(string url)
        {
            HttpWebRequest req = CreateRequest(url);
            using (HttpWebResponse res = (HttpWebResponse)req.GetResponse())
            using (Stream s = res.GetResponseStream())
            using (StreamReader r = new StreamReader(s, new UTF8Encoding(false)))
            {
                return r.ReadToEnd();
            }
        }

        private static bool DownloadFile(string url, string dest, string expectedSha256, long expectedSize)
        {
            DeleteFile(dest);
            try
            {
                DownloadFileCore(AppendCacheBuster(url), dest, expectedSha256, expectedSize);
                return true;
            }
            catch (WebException ex)
            {
                LogLine("WARN direct download failed (" + Describe(ex) + "), retrying without cache buster");
                DeleteFile(dest);
                try
                {
                    DownloadFileCore(url, dest, expectedSha256, expectedSize);
                    return true;
                }
                catch (Exception ex2)
                {
                    LogLine("ERROR download " + url + ": " + Describe(ex2));
                    DeleteFile(dest);
                    return false;
                }
            }
            catch (Exception ex)
            {
                LogLine("ERROR download " + url + ": " + Describe(ex));
                DeleteFile(dest);
                return false;
            }
        }

        private static void DownloadFileCore(string url, string dest, string expectedSha256, long expectedSize)
        {
            HttpWebRequest req = CreateRequest(url);
            using (HttpWebResponse res = (HttpWebResponse)req.GetResponse())
            using (Stream input = res.GetResponseStream())
            using (FileStream output = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 81920))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, read);
                    sha.TransformBlock(buffer, 0, read, null, 0);
                    total += read;
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                output.Flush();

                if (expectedSize > 0 && total != expectedSize)
                    throw new InvalidDataException("size mismatch: got " + total + " expected " + expectedSize);

                if (expectedSha256 != null && expectedSha256.Trim().Length > 0)
                {
                    string actual = ToHex(sha.Hash);
                    if (!string.Equals(actual, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("sha256 mismatch: got " + actual + " expected " + expectedSha256.Trim());
                }
            }
        }

        private static HttpWebRequest CreateRequest(string url)
        {
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
            }
            catch { }
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "DTXManiaNX-Updater/1.0 (+https://github.com/dryoo/DTXmaniaNX)";
            req.Accept = "application/octet-stream";
            req.Timeout = HttpTimeoutMs;
            req.ReadWriteTimeout = HttpTimeoutMs;
            req.AllowAutoRedirect = true;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            req.Headers[HttpRequestHeader.CacheControl] = "no-cache";
            req.Headers[HttpRequestHeader.Pragma] = "no-cache";
            return req;
        }

        private static string AppendCacheBuster(string url)
        {
            return url + (url.IndexOf('?') >= 0 ? "&" : "?") + "ts=" + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
        }

        private static string FileSha256(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (SHA256 sha = SHA256.Create())
                {
                    return ToHex(sha.ComputeHash(fs));
                }
            }
            catch
            {
                return null;
            }
        }

        private static string ToHex(byte[] bytes)
        {
            StringBuilder sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        // ---------- throttle ----------

        private static string StateDir()
        {
            string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (la == null || la.Length == 0) return _dir;
            return Path.Combine(la, "DTXManiaNX");
        }

        private static string ResolveLogPath()
        {
            try
            {
                string dir = StateDir();
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "update.log");
            }
            catch
            {
                return Path.Combine(_dir, "update.log");
            }
        }

        private static string LastCheckFile()
        {
            return Path.Combine(StateDir(), "last_check.txt");
        }

        private static string LastCheckText()
        {
            try
            {
                string p = LastCheckFile();
                return File.Exists(p) ? File.ReadAllText(p).Trim() : "never";
            }
            catch
            {
                return "unknown";
            }
        }

        private static bool RecentlyChecked()
        {
            try
            {
                string p = LastCheckFile();
                if (!File.Exists(p)) return false;
                DateTime when;
                if (!DateTime.TryParse(File.ReadAllText(p).Trim(), CultureInfo.InvariantCulture,
                                       DateTimeStyles.AssumeLocal, out when))
                    return false;
                return DateTime.Now - when < TimeSpan.FromMinutes(ThrottleMinutes);
            }
            catch
            {
                return false;
            }
        }

        private static void MarkChecked()
        {
            try
            {
                Directory.CreateDirectory(StateDir());
                File.WriteAllText(LastCheckFile(), DateTime.Now.ToString("o", CultureInfo.InvariantCulture));
            }
            catch { }
        }

        // ---------- misc ----------

        private static Dictionary<string, object> Sub(Dictionary<string, object> root, string key)
        {
            if (root == null || !root.ContainsKey(key)) return null;
            return root[key] as Dictionary<string, object>;
        }

        private static string Str(Dictionary<string, object> root, string key)
        {
            if (root == null || !root.ContainsKey(key) || root[key] == null) return null;
            return Convert.ToString(root[key], CultureInfo.InvariantCulture);
        }

        private static long Num(Dictionary<string, object> root, string key)
        {
            if (root == null || !root.ContainsKey(key) || root[key] == null) return 0;
            long value;
            if (!long.TryParse(Convert.ToString(root[key], CultureInfo.InvariantCulture), out value)) return 0;
            return value;
        }

        private static void DeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static string Describe(Exception ex)
        {
            if (ex == null) return "unknown";
            WebException we = ex as WebException;
            if (we != null && we.Response is HttpWebResponse)
                return ex.Message + " [HTTP " + (int)((HttpWebResponse)we.Response).StatusCode + "]";
            return ex.Message;
        }

        private static void LogLine(string line)
        {
            try
            {
                string p = _logPath;
                if (p == null || p.Length == 0) return;
                try
                {
                    FileInfo fi = new FileInfo(p);
                    if (fi.Exists && fi.Length > 1024 * 1024)
                    {
                        string bak = p + ".1";
                        DeleteFile(bak);
                        File.Move(p, bak);
                    }
                }
                catch { }
                File.AppendAllText(p, line + Environment.NewLine, new UTF8Encoding(false));
            }
            catch { }
        }
    }
}
