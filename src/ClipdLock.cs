using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;

namespace PCaptr.Playnite
{
    public enum LockStatus { Ok, Missing, BadJson, Invalid, Stale }

    public class LockResult
    {
        public LockStatus Status;
        public ClipdLockFile Lock;
        public string Path;
        public string Detail;

        public bool Ok => Status == LockStatus.Ok;
        public Uri BaseUri => Ok ? new Uri($"http://127.0.0.1:{Lock.Port}") : null;
    }

    /// <summary>Finds and reads clipd's lock file. Never throws.</summary>
    public static class ClipdLock
    {
        /// <summary>The plain path, then MSIX's redirected copy, which a packaged clipd writes to instead.</summary>
        public static IEnumerable<string> CandidatePaths(string localAppData)
        {
            yield return System.IO.Path.Combine(localAppData, "PCaptr", "clipd.json");
            var packages = System.IO.Path.Combine(localAppData, "Packages");
            string[] dirs;
            try { dirs = Directory.Exists(packages) ? Directory.GetDirectories(packages, "*PCaptr*") : new string[0]; }
            catch (Exception) { dirs = new string[0]; }
            foreach (var dir in dirs)
                yield return System.IO.Path.Combine(dir, "LocalCache", "Local", "PCaptr", "clipd.json");
        }

        /// <summary>Reads the newest existing candidate.</summary>
        public static LockResult Find(string localAppData, Func<int, bool> pidAlive = null)
        {
            var existing = CandidatePaths(localAppData).Where(File.Exists)
                .OrderByDescending(p => { try { return File.GetLastWriteTimeUtc(p); } catch (Exception) { return DateTime.MinValue; } })
                .ToList();
            if (existing.Count == 0)
                return new LockResult { Status = LockStatus.Missing, Detail = "clipd lock file not found" };
            return Read(existing[0], pidAlive);
        }

        public static LockResult Read(string path, Func<int, bool> pidAlive = null)
        {
            pidAlive = pidAlive ?? PidAlive;
            string text;
            try { text = File.ReadAllText(path, Encoding.UTF8); }
            catch (FileNotFoundException) { return new LockResult { Status = LockStatus.Missing, Path = path }; }
            catch (DirectoryNotFoundException) { return new LockResult { Status = LockStatus.Missing, Path = path }; }
            catch (Exception e) { return new LockResult { Status = LockStatus.Missing, Path = path, Detail = e.Message }; }

            ClipdLockFile lockFile;
            try
            {
                using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(text.TrimStart('\uFEFF'))))
                    lockFile = (ClipdLockFile)new DataContractJsonSerializer(typeof(ClipdLockFile)).ReadObject(ms);
            }
            catch (Exception e) { return new LockResult { Status = LockStatus.BadJson, Path = path, Detail = e.Message }; }

            if (lockFile == null || lockFile.Port < 1 || lockFile.Port > 65535 || string.IsNullOrEmpty(lockFile.Token))
                return new LockResult { Status = LockStatus.Invalid, Path = path, Lock = lockFile, Detail = "port or token missing" };

            // A crash leaves the file behind; a dead pid means the port may now belong to something else.
            if (lockFile.Pid > 0 && !pidAlive(lockFile.Pid))
                return new LockResult { Status = LockStatus.Stale, Path = path, Lock = lockFile, Detail = $"pid {lockFile.Pid} not running" };

            return new LockResult { Status = LockStatus.Ok, Path = path, Lock = lockFile };
        }

        static bool PidAlive(int pid)
        {
            try
            {
                using (var p = Process.GetProcessById(pid))
                    return !p.HasExited;
            }
            catch (ArgumentException) { return false; }
            // Access denied etc.: assume alive and let the request decide.
            catch (Exception) { return true; }
        }
    }
}
