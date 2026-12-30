using System;
using PCaptr.Playnite;
using Xunit;

public class PayloadTests
{
    static readonly Guid Id = Guid.Parse("11111111-2222-3333-4444-555555555555");
    static string Resolve(string id) => @"C:\Playnite\library\files\" + id;

    static GameInfo Game() => new GameInfo
    {
        Id = Id,
        Name = "  ELDEN RING  ",
        InstallDirectory = @"D:\Games\ELDEN RING",
        PlayActionPath = @"Game\eldenring.exe",
        CoverImage = @"abc\cover.jpg",
        BackgroundImage = "https://example.com/bg.jpg",
        Icon = "",
        Platform = "PC (Windows)",
    };

    [Fact]
    public void StartedCarriesGameFields()
    {
        var e = Payloads.Started(Game(), 1234, Resolve);
        Assert.Equal("playnite", e.Source);
        Assert.Equal(Id.ToString(), e.GameId);
        Assert.Equal("ELDEN RING", e.Name);
        Assert.Equal(@"D:\Games\ELDEN RING", e.InstallDir);
        Assert.Equal(@"D:\Games\ELDEN RING\Game\eldenring.exe", e.Exe);
        Assert.Equal(@"C:\Playnite\library\files\abc\cover.jpg", e.CoverPath);
        Assert.Null(e.BackgroundPath);
        Assert.Null(e.IconPath);
        Assert.Equal(1234, e.Pid);
        Assert.Null(e.ElapsedSeconds);
    }

    [Fact]
    public void StoppedCarriesElapsedNotPid()
    {
        var e = Payloads.Stopped(Game(), 3600, Resolve);
        Assert.Equal(3600UL, e.ElapsedSeconds);
        Assert.Null(e.Pid);
    }

    [Fact]
    public void JsonUsesSnakeCaseAndDropsNulls()
    {
        var json = Payloads.ToJson(Payloads.Started(Game(), 0, Resolve));
        Assert.Contains("\"game_id\":\"11111111-2222-3333-4444-555555555555\"", json);
        Assert.Contains("\"install_dir\":", json);
        Assert.Contains("\"cover_path\":", json);
        Assert.DoesNotContain("background_path", json);
        Assert.DoesNotContain("\"pid\"", json);
        Assert.DoesNotContain("elapsed_seconds", json);
        var back = Payloads.FromJson<GameEvent>(json);
        Assert.Equal(@"D:\Games\ELDEN RING\Game\eldenring.exe", back.Exe);
    }

    [Fact]
    public void MissingNameGetsPlaceholder()
    {
        var g = Game();
        g.Name = " ";
        Assert.Equal("Unknown game", Payloads.Started(g, null, Resolve).Name);
    }

    [Theory]
    [InlineData(@"C:\G\game.exe", null, @"C:\G\game.exe")]
    [InlineData("\"C:\\G\\game.exe\"", null, @"C:\G\game.exe")]
    [InlineData(@"\\nas\g\game.exe", null, @"\\nas\g\game.exe")]
    [InlineData(@".\bin\game.exe", @"D:\G\", @"D:\G\bin\game.exe")]
    [InlineData("game.EXE", @"D:\G", @"D:\G\game.EXE")]
    [InlineData("game.exe", null, null)]
    [InlineData("steam://rungameid/1245620", @"D:\G", null)]
    [InlineData(@"D:\G\launch.bat", null, null)]
    [InlineData(@"D:\G\game.lnk", null, null)]
    [InlineData(null, @"D:\G", null)]
    public void ExePath(string action, string dir, string expected) =>
        Assert.Equal(expected, Payloads.ExePath(action, dir));

    [Fact]
    public void ImagePathKeepsAbsoluteAndSurvivesResolverErrors()
    {
        Assert.Equal(@"E:\art\c.png", Payloads.ImagePath(@"E:\art\c.png", _ => throw new Exception("unused")));
        Assert.Null(Payloads.ImagePath("abc.png", _ => throw new InvalidOperationException()));
        Assert.Null(Payloads.ImagePath("http://x/y.png", Resolve));
    }

    [Fact]
    public void SaveAndOpen()
    {
        var s = Payloads.Save(Game());
        Assert.Equal(Id.ToString(), s.GameId);
        Assert.Null(Payloads.Save(null).GameId);

        var open = Payloads.Open(Game(), fullscreen: true);
        Assert.Equal("clips", open.View);
        Assert.Equal("fullscreen", open.Mode);
        var home = Payloads.Open(null, fullscreen: false);
        Assert.Equal("home", home.View);
        Assert.Null(home.Mode);
        Assert.DoesNotContain("mode", Payloads.ToJson(home));
    }
}
