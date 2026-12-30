using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

// Every shape the plugin exchanges with clipd, in one place, to keep it aligned with docs/specs/local-api.md.
// Field names are snake_case on the wire.
namespace PCaptr.Playnite
{
    /// <summary>Routes on clipd's local API. Every request carries the bearer token.</summary>
    public static class ClipdRoutes
    {
        public const string GameStarted = "/v1/games/started";
        public const string GameStopped = "/v1/games/stopped";
        public const string SaveClip = "/v1/clips/save";
        public const string OpenUi = "/v1/ui/open";
        public const string Games = "/v1/games";
        public const string Clips = "/v1/clips";
        public const string Screenshots = "/v1/screenshots";
        public const string Settings = "/v1/settings";

        public static string Clip(string id) => "/v1/clips/" + Uri.EscapeDataString(id);
        public static string Trim(string clipId) => Clip(clipId) + "/trims";
        public static string Item(ApiItem item) => item.IsClip ? Clip(item.Id) : "/v1/screenshots/" + Uri.EscapeDataString(item.Id);
        public static string Share(ApiItem item) => Item(item) + "/shares";
        public static string Job(string id) => "/v1/jobs/" + Uri.EscapeDataString(id);
        public static string Thumb(string id) => "/v1/thumbs/" + Uri.EscapeDataString(id) + ".jpg";
    }

    /// <summary>Lock file clipd writes at %LOCALAPPDATA%\PCaptr\clipd.json while it runs.</summary>
    [DataContract]
    public class ClipdLockFile
    {
        [DataMember(Name = "port")] public int Port;
        [DataMember(Name = "token")] public string Token;
        /// <summary>clipd's process id; 0 or absent means unknown.</summary>
        [DataMember(Name = "pid")] public int Pid;
        [DataMember(Name = "version")] public string Version;
    }

    /// <summary>Body of game started/stopped.</summary>
    [DataContract]
    public class GameEvent
    {
        [DataMember(Name = "source")] public string Source = "playnite";
        /// <summary>Playnite's game id (a GUID string).</summary>
        [DataMember(Name = "game_id")] public string GameId;
        [DataMember(Name = "name")] public string Name;
        [DataMember(Name = "install_dir", EmitDefaultValue = false)] public string InstallDir;
        /// <summary>Full path of the game exe when Playnite knows it (file play actions only).</summary>
        [DataMember(Name = "exe", EmitDefaultValue = false)] public string Exe;
        /// <summary>Process Playnite started; often a launcher, not the game itself.</summary>
        [DataMember(Name = "pid", EmitDefaultValue = false)] public int? Pid;
        [DataMember(Name = "cover_path", EmitDefaultValue = false)] public string CoverPath;
        [DataMember(Name = "background_path", EmitDefaultValue = false)] public string BackgroundPath;
        [DataMember(Name = "icon_path", EmitDefaultValue = false)] public string IconPath;
        [DataMember(Name = "platform", EmitDefaultValue = false)] public string Platform;
        /// <summary>Set on stop only.</summary>
        [DataMember(Name = "elapsed_seconds", EmitDefaultValue = false)] public ulong? ElapsedSeconds;
    }

    /// <summary>Body of save clip. clipd saves its replay buffer; the game tags the clip if no game is detected.</summary>
    [DataContract]
    public class SaveClipRequest
    {
        [DataMember(Name = "source")] public string Source = "playnite";
        [DataMember(Name = "game_id", EmitDefaultValue = false)] public string GameId;
        [DataMember(Name = "name", EmitDefaultValue = false)] public string Name;
    }

    /// <summary>Body of open UI. View is "home", "clips" or "sharing"; game_id filters clips to one game.</summary>
    [DataContract]
    public class OpenUiRequest
    {
        [DataMember(Name = "view")] public string View = "home";
        [DataMember(Name = "game_id", EmitDefaultValue = false)] public string GameId;
        [DataMember(Name = "name", EmitDefaultValue = false)] public string Name;
        /// <summary>"fullscreen" asks for the 10-foot UI.</summary>
        [DataMember(Name = "mode", EmitDefaultValue = false)] public string Mode;
    }

    [DataContract]
    public class ApiGame
    {
        [DataMember(Name = "id")] public string Id;
        [DataMember(Name = "name")] public string Name;
    }

    [DataContract]
    public class ApiShare
    {
        [DataMember(Name = "target")] public string Target;
        [DataMember(Name = "url")] public string Url;
    }

    /// <summary>A clip (GET /v1/clips) or a screenshot (GET /v1/screenshots, kind "screenshot").</summary>
    [DataContract]
    public class ApiItem
    {
        [DataMember(Name = "id")] public string Id;
        [DataMember(Name = "kind")] public string Kind;
        [DataMember(Name = "game_id")] public string GameId;
        [DataMember(Name = "game_name")] public string GameName;
        [DataMember(Name = "recorded_at")] public string RecordedAt;
        [DataMember(Name = "captured_at")] public string CapturedAt;
        [DataMember(Name = "duration_s")] public double? DurationS;
        /// <summary>Full path on this PC; may be a NAS share.</summary>
        [DataMember(Name = "path")] public string Path;
        [DataMember(Name = "missing")] public bool Missing;
        [DataMember(Name = "shares")] public List<ApiShare> Shares;

        public bool IsClip => Kind != "screenshot";

        public DateTime Date => DateTime.TryParse(RecordedAt ?? CapturedAt, null, System.Globalization.DateTimeStyles.RoundtripKind, out var d)
            ? d.ToLocalTime() : DateTime.MinValue;
    }

    [DataContract]
    public class ApiTarget
    {
        [DataMember(Name = "configured")] public bool Configured;
        [DataMember(Name = "available")] public bool Available;
        /// <summary>Takes images, not only videos.</summary>
        [DataMember(Name = "screenshots")] public bool Screenshots;
    }

    /// <summary>The part of GET /v1/settings the plugin reads.</summary>
    [DataContract]
    public class ApiSettings
    {
        [DataMember(Name = "sharing")] public Dictionary<string, ApiTarget> Sharing;
    }

    [DataContract]
    public class ShareRequest
    {
        [DataMember(Name = "target")] public string Target;
    }

    [DataContract]
    public class TrimRequest
    {
        [DataMember(Name = "in_s")] public double InS;
        [DataMember(Name = "out_s")] public double OutS;
    }

    [DataContract]
    public class JobStarted
    {
        [DataMember(Name = "job_id")] public string JobId;
    }

    /// <summary>GET /v1/jobs/{id}: the job's newest job_progress or job_failed event.</summary>
    [DataContract]
    public class JobState
    {
        [DataMember(Name = "type")] public string Type;
        [DataMember(Name = "phase")] public string Phase;
        [DataMember(Name = "progress")] public double? Progress;
        [DataMember(Name = "url")] public string Url;
        [DataMember(Name = "reused")] public bool? Reused;
        [DataMember(Name = "note")] public string Note;
        [DataMember(Name = "code")] public string Code;
        [DataMember(Name = "message")] public string Message;
        /// <summary>Trims only: the new clip, on the last event.</summary>
        [DataMember(Name = "output_clip_id")] public string OutputClipId;

        public bool Failed => Type == "job_failed";
        public bool Done => !Failed && (Phase == "done" || (Phase == null && Progress >= 1));
    }

    /// <summary>clipd's error body: { "error": { "code", "message" } }.</summary>
    [DataContract]
    public class ClipdErrorBody
    {
        [DataMember(Name = "error")] public ClipdErrorInfo Error;
    }

    [DataContract]
    public class ClipdErrorInfo
    {
        [DataMember(Name = "code")] public string Code;
        [DataMember(Name = "message")] public string Message;
    }

    /// <summary>Flat error body, as older builds and some routes answer.</summary>
    [DataContract]
    public class ClipdError
    {
        [DataMember(Name = "error")] public string Error;
        [DataMember(Name = "message")] public string Message;
    }
}
