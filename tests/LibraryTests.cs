using System;
using System.Collections.Generic;
using System.Linq;
using PCaptr.Playnite;
using Xunit;

public class LibraryTests
{
    static readonly Guid Hades = Guid.NewGuid(), HadesEpic = Guid.NewGuid(), Celeste = Guid.NewGuid();

    static readonly List<KeyValuePair<Guid, string>> Games = new()
    {
        new(Hades, "Hades II"), new(HadesEpic, "Hades II"), new(Celeste, "Celeste"),
    };

    static ApiItem Clip(string id, string gameId, string name, string at = "2026-12-28T20:00:00Z", bool missing = false) =>
        new() { Id = id, GameId = gameId, GameName = name, RecordedAt = at, Path = $@"Z:\{name}\{id}.mp4", Missing = missing };

    [Fact]
    public void SlugMatchesClipd()
    {
        Assert.Equal("hades-ii", Library.Slug("Hades II"));
        Assert.Equal("café--ω", Library.Slug("Café: Ω"));
        Assert.Equal("a-b", Library.Slug("a😀b"));
    }

    [Fact]
    public void PlayniteIdWinsThenNameDecides()
    {
        var snap = Library.Build(new[]
        {
            Clip("1", $"playnite:{Celeste}", "Celeste"),
            Clip("2", "name:hades-ii", "Hades II"),
            Clip("3", $"playnite:{Guid.NewGuid()}", "Celeste"),
            Clip("4", "name:unknown", "Unknown"),
            Clip("5", $"playnite:{Celeste}", "Celeste", missing: true),
        }, Games, DateTime.Now);

        Assert.Equal(new[] { "1", "3" }, snap.For(Celeste).Select(i => i.Id).OrderBy(x => x));
        // Both copies of a game in Playnite get its media.
        Assert.Equal("2", Assert.Single(snap.For(Hades)).Id);
        Assert.Equal("2", Assert.Single(snap.For(HadesEpic)).Id);
        Assert.Equal(3, snap.ByGame.Count);
        Assert.Equal(4, snap.All.Count);
        Assert.False(snap.ByPath.ContainsKey(@"Z:\Celeste\5.mp4"));
        Assert.True(snap.ByPath.ContainsKey(@"z:\celeste\1.MP4"));
    }

    [Fact]
    public void NewestFirst()
    {
        var snap = Library.Build(new[]
        {
            Clip("old", $"playnite:{Celeste}", "Celeste", "2026-01-01T00:00:00Z"),
            new ApiItem { Id = "shot", Kind = "screenshot", GameId = $"playnite:{Celeste}", CapturedAt = "2026-06-01T00:00:00Z", Path = @"Z:\Celeste\s.png" },
            Clip("new", $"playnite:{Celeste}", "Celeste", "2026-12-01T00:00:00Z"),
        }, Games, DateTime.Now);
        Assert.Equal(new[] { "new", "shot", "old" }, snap.For(Celeste).Select(i => i.Id));
    }

    [Fact]
    public void ClipdJsonParses()
    {
        var clips = Payloads.FromJson<List<ApiItem>>(@"[{""id"":""v1-ab"",""game_id"":""name:hades-ii"",""game_name"":""Hades II"",""recorded_at"":""2026-12-28T20:00:00Z"",
            ""duration_s"":61.5,""path"":""Z:\\Hades II\\a.mp4"",""missing"":false,""markers"":[{""id"":""m0"",""t"":1.0}],""shares"":[{""target"":""fireshare"",""url"":""https://f/x"",""created_at"":null,""privacy"":null}],
            ""source"":{""kind"":""ours""},""proxy_url"":null,""codec"":""hevc""}]");
        var c = Assert.Single(clips);
        Assert.True(c.IsClip);
        Assert.Equal(61.5, c.DurationS);
        Assert.Equal("https://f/x", c.Shares[0].Url);
        var shot = Assert.Single(Payloads.FromJson<List<ApiItem>>(@"[{""id"":""s"",""kind"":""screenshot"",""captured_at"":""2026-12-28T20:00:00Z"",""from_clip"":null,""path"":""Z:\\a.png""}]"));
        Assert.False(shot.IsClip);
        var settings = Payloads.FromJson<ApiSettings>(@"{""ui"":{""theme"":""shelf""},""sharing"":{""discord"":{""configured"":true,""available"":true,""screenshots"":true},""youtube"":{""configured"":false,""available"":false,""screenshots"":false}}}");
        Assert.True(settings.Sharing["discord"].Configured);
    }

    [Fact]
    public void MergeKeepsSvItemsAndReplacesOurs()
    {
        var sv1 = new Item(@"C:\shots\a.png");
        var sv2 = new Item(@"Z:\Celeste\1.mp4");
        var oldOurs = new Item(@"Z:\Celeste\old.mp4");
        var dup = new Item(@"z:\celeste\1.MP4");
        var fresh = new Item(@"Z:\Celeste\2.mp4");
        var merged = Library.Merge(new[] { sv1, oldOurs, sv2 }, new[] { oldOurs }, new[] { dup, fresh }, i => i.Path);
        Assert.Equal(new[] { sv1, sv2, fresh }, merged);
        // Off: exactly SV's own items.
        Assert.Equal(new[] { sv1, sv2 }, Library.Merge(merged, new[] { fresh }, new Item[0], i => i.Path));
    }

    internal class Item
    {
        public string Path;
        public Item(string p) => Path = p;
    }

    [Fact]
    public void SvDeleteIsPCaptrsOnlyForClipdPaths()
    {
        var snap = Library.Build(new[] { Clip("1", $"playnite:{Celeste}", "Celeste") }, Games, DateTime.Now);
        var shownOnly = Clip("2", $"playnite:{Celeste}", "Celeste");
        Assert.Equal("1", Library.Owner(@"z:\CELESTE\1.mp4", snap, new ApiItem[0])?.Id);
        Assert.Equal("1", Library.Owner("Z:/Celeste/1.mp4", snap, new ApiItem[0])?.Id);
        Assert.Equal("2", Library.Owner(@"Z:\Celeste\2.mp4", snap, new[] { shownOnly })?.Id);
        Assert.Null(Library.Owner(@"C:\Users\me\Pictures\Celeste\1.png", snap, new[] { shownOnly }));
        Assert.Null(Library.Owner(null, snap, new[] { shownOnly }));
        Assert.Null(Library.Owner("", snap, new[] { shownOnly }));
    }

    [Fact]
    public void WithoutDropsTheItemEverywhere()
    {
        var snap = Library.Build(new[] { Clip("1", "name:hades-ii", "Hades II"), Clip("2", "name:hades-ii", "Hades II") }, Games, DateTime.Now);
        var one = snap.All.Single(i => i.Id == "1");
        var after = snap.Without(one);
        Assert.Equal(new[] { "2" }, after.For(Hades).Select(i => i.Id));
        Assert.Equal(new[] { "2" }, after.For(HadesEpic).Select(i => i.Id));
        Assert.Single(after.All);
        Assert.False(after.ByPath.ContainsKey(one.Path));
        Assert.Equal(2, snap.All.Count);
        Assert.Empty(after.Without(after.All[0]).ByGame);
    }

    [Fact]
    public void DeleteRoutes()
    {
        Assert.Equal("/v1/clips/a%20b", ClipdRoutes.Item(new ApiItem { Id = "a b", Kind = "clip" }));
        Assert.Equal("/v1/screenshots/s1", ClipdRoutes.Item(new ApiItem { Id = "s1", Kind = "screenshot" }));
    }
}

public class CanonicalPathTests
{
    static string Map(string drive) => drive == "Z:" ? @"\\nas\share" : null;

    [Fact]
    public void MappedDriveMatchesItsUncRoot()
    {
        Assert.True(Library.SamePath(@"Z:\windows\Videos\Celeste\a.mp4", @"\\nas\share\windows\Videos\Celeste\a.mp4", Map));
        Assert.True(Library.SamePath(@"z:/windows/videos/celeste/A.MP4", @"\\NAS\share\windows\Videos\Celeste\a.mp4", Map));
        Assert.False(Library.SamePath(@"Z:\windows\Videos\Celeste\a.mp4", @"\\nas\share\windows\Videos\Celeste\a.mp4"));
        Assert.False(Library.SamePath(@"C:\windows\Videos\a.mp4", @"\\nas\share\windows\Videos\a.mp4", Map));
    }

    [Fact]
    public void LongPrefixesAndTrailingSeparators()
    {
        Assert.Equal(@"\\nas\share\x\a.mp4", Library.Canonical(@"\\?\UNC\nas\share\x\a.mp4"));
        Assert.Equal(@"\\nas\share\x\a.mp4", Library.Canonical(@"\\?\Z:\x\a.mp4", Map));
        Assert.Equal(@"C:\x", Library.Canonical(@"C:/x/"));
        Assert.Equal(@"\\nas\share\x", Library.Canonical(@"Z:\x", d => @"\\nas\share\"));
    }

    [Fact]
    public void OwnerUsesTheMap()
    {
        var snap = Library.Build(new[] { new ApiItem { Id = "1", GameId = "name:celeste", Path = @"\\nas\share\windows\Videos\Celeste\1.mp4" } },
            new[] { new KeyValuePair<Guid, string>(Guid.NewGuid(), "Celeste") }, DateTime.Now);
        Assert.Equal("1", Library.Owner(@"Z:\windows\Videos\Celeste\1.mp4", snap, new ApiItem[0], Map)?.Id);
        Assert.Null(Library.Owner(@"Z:\windows\Videos\Celeste\1.mp4", snap, new ApiItem[0]));
    }

    [Fact]
    public void MergeSkipsOurCopyOfAMappedDriveItem()
    {
        var sv = new LibraryTests.Item(@"Z:\windows\Videos\a.mp4");
        var ours = new LibraryTests.Item(@"\\nas\share\windows\Videos\a.mp4");
        Func<string, string> map = d => d.StartsWith("Z", StringComparison.OrdinalIgnoreCase) ? @"\\nas\share" : null;
        Assert.Equal(new[] { sv }, Library.Merge(new[] { sv }, new LibraryTests.Item[0], new[] { ours }, i => i.Path, map));
    }
}
