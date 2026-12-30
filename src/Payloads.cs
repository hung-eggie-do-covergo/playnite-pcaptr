using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;

namespace PCaptr.Playnite
{
    /// <summary>The parts of a Playnite game the payload needs, so payloads build without Playnite loaded.</summary>
    public class GameInfo
    {
        public Guid Id;
        public string Name;
        public string InstallDirectory;
        /// <summary>Play action path after Playnite expanded its variables; null if not a file action.</summary>
        public string PlayActionPath;
        public string CoverImage;
        public string BackgroundImage;
        public string Icon;
        public string Platform;
    }

    public static class Payloads
    {
        /// <param name="resolveImage">Playnite's GetFullFilePath: database file id to full path.</param>
        public static GameEvent Started(GameInfo game, int? pid, Func<string, string> resolveImage)
        {
            var e = Base(game, resolveImage);
            e.Pid = pid > 0 ? pid : null;
            return e;
        }

        public static GameEvent Stopped(GameInfo game, ulong elapsedSeconds, Func<string, string> resolveImage)
        {
            var e = Base(game, resolveImage);
            e.ElapsedSeconds = elapsedSeconds;
            return e;
        }

        public static SaveClipRequest Save(GameInfo game) =>
            new SaveClipRequest { GameId = game?.Id.ToString(), Name = Clean(game?.Name) };

        /// <param name="view">Overrides the view; "sharing" opens Settings › Sharing.</param>
        public static OpenUiRequest Open(GameInfo game, bool fullscreen, string view = null) => new OpenUiRequest
        {
            View = view ?? (game == null ? "home" : "clips"),
            GameId = game?.Id.ToString(),
            Name = Clean(game?.Name),
            Mode = fullscreen ? "fullscreen" : null,
        };

        static GameEvent Base(GameInfo game, Func<string, string> resolveImage) => new GameEvent
        {
            GameId = game.Id.ToString(),
            Name = Clean(game.Name) ?? "Unknown game",
            InstallDir = Clean(game.InstallDirectory),
            Exe = ExePath(game.PlayActionPath, game.InstallDirectory),
            CoverPath = ImagePath(game.CoverImage, resolveImage),
            BackgroundPath = ImagePath(game.BackgroundImage, resolveImage),
            IconPath = ImagePath(game.Icon, resolveImage),
            Platform = Clean(game.Platform),
        };

        /// <summary>Only a real .exe counts: launcher URLs, scripts and shortcuts don't name the game process.</summary>
        public static string ExePath(string actionPath, string installDir)
        {
            var path = Clean(actionPath)?.Trim('"');
            if (path == null || path.Contains("://")) return null;
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            if (IsRooted(path)) return path;
            var dir = Clean(installDir);
            return dir == null ? null : dir.TrimEnd('\\', '/') + "\\" + path.TrimStart('\\', '/', '.');
        }

        /// <summary>Local files only; a web URL means Playnite has no local copy yet.</summary>
        public static string ImagePath(string value, Func<string, string> resolveImage)
        {
            var v = Clean(value);
            if (v == null) return null;
            if (v.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || v.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
            string full;
            try { full = IsRooted(v) ? v : resolveImage?.Invoke(v); }
            catch (Exception) { return null; }
            return Clean(full);
        }

        // Windows-style rooted check, so tests on the Mac see the same answers as Playnite does.
        static bool IsRooted(string p) =>
            p.StartsWith("\\\\") || (p.Length >= 3 && char.IsLetter(p[0]) && p[1] == ':' && (p[2] == '\\' || p[2] == '/'));

        static string Clean(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        static readonly DataContractJsonSerializerSettings JsonSettings = new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true };

        public static string ToJson<T>(T value)
        {
            using (var ms = new MemoryStream())
            {
                // The runtime type: callers may pass a body typed as object.
                new DataContractJsonSerializer(value.GetType(), JsonSettings).WriteObject(ms, value);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        public static T FromJson<T>(string json)
        {
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return (T)new DataContractJsonSerializer(typeof(T), JsonSettings).ReadObject(ms);
        }
    }
}
