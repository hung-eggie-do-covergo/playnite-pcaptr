using System;
using System.IO;
using System.Threading.Tasks;

namespace PCaptr.Playnite
{
    /// <summary>clipd's thumbnails, kept in the plugin's own data folder (never next to the clips).</summary>
    public class Thumbs
    {
        readonly ClipdClient api;
        readonly string dir;

        public Thumbs(ClipdClient api, string dir)
        {
            this.api = api;
            this.dir = dir;
        }

        /// <summary>The JPEG's path, fetched once per item id (an id is a content fingerprint); null if clipd has none.</summary>
        public async Task<string> PathAsync(string id)
        {
            var path = Path.Combine(dir, string.Concat(id.Split(Path.GetInvalidFileNameChars())) + ".jpg");
            if (File.Exists(path)) return path;
            var r = await api.GetAsync<byte[]>(ClipdRoutes.Thumb(id)).ConfigureAwait(false);
            if (!r.Ok || r.Value == null || r.Value.Length == 0) return null;
            Directory.CreateDirectory(dir);
            var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(tmp, r.Value);
            try { File.Move(tmp, path); }
            catch (IOException) { File.Delete(tmp); } // another caller got there first
            return File.Exists(path) ? path : null;
        }
    }
}
