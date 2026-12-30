using System;
using System.IO;
using PCaptr.Playnite;
using Xunit;

public class LockTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "pcaptr-tests-" + Guid.NewGuid().ToString("N"));
    string Dir => Path.Combine(root, "PCaptr");
    string LockPath => Path.Combine(Dir, "clipd.json");

    public LockTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    void Write(string json, string path = null)
    {
        path ??= LockPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, json);
    }

    static bool Alive(int pid) => pid == 4242;

    [Fact]
    public void MissingFile()
    {
        var r = ClipdLock.Find(root, Alive);
        Assert.Equal(LockStatus.Missing, r.Status);
        Assert.Null(r.BaseUri);
    }

    [Fact]
    public void ValidFile()
    {
        Write("{\"port\":51234,\"token\":\"abc\",\"pid\":4242,\"version\":\"0.1.0\"}");
        var r = ClipdLock.Find(root, Alive);
        Assert.Equal(LockStatus.Ok, r.Status);
        Assert.Equal("abc", r.Lock.Token);
        Assert.Equal(new Uri("http://127.0.0.1:51234"), r.BaseUri);
    }

    [Fact]
    public void BomAndUnknownFieldsAreFine()
    {
        Write("\uFEFF{\"port\":51234,\"token\":\"abc\",\"future\":[1,2]}");
        Assert.Equal(LockStatus.Ok, ClipdLock.Find(root, Alive).Status);
    }

    [Fact]
    public void DeadPidIsStale()
    {
        Write("{\"port\":51234,\"token\":\"abc\",\"pid\":999}");
        var r = ClipdLock.Find(root, Alive);
        Assert.Equal(LockStatus.Stale, r.Status);
        Assert.False(r.Ok);
    }

    [Fact]
    public void UnknownPidIsTrustedUntilTheRequestFails()
    {
        Write("{\"port\":51234,\"token\":\"abc\"}");
        Assert.Equal(LockStatus.Ok, ClipdLock.Find(root, _ => false).Status);
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("")]
    [InlineData("{\"port\":\"high\",\"token\":\"abc\"}")]
    public void BadJson(string json)
    {
        Write(json);
        Assert.Equal(LockStatus.BadJson, ClipdLock.Find(root, Alive).Status);
    }

    [Theory]
    [InlineData("{\"port\":0,\"token\":\"abc\"}")]
    [InlineData("{\"port\":70000,\"token\":\"abc\"}")]
    [InlineData("{\"port\":51234}")]
    [InlineData("{\"port\":51234,\"token\":\"\"}")]
    [InlineData("null")]
    public void InvalidValues(string json)
    {
        Write(json);
        Assert.Equal(LockStatus.Invalid, ClipdLock.Find(root, Alive).Status);
    }

    [Fact]
    public void PackagedCopyIsFound()
    {
        var packaged = Path.Combine(root, "Packages", "dev.eggnet.PCaptr_abc123", "LocalCache", "Local", "PCaptr", "clipd.json");
        Write("{\"port\":50000,\"token\":\"pkg\",\"pid\":4242}", packaged);
        var r = ClipdLock.Find(root, Alive);
        Assert.Equal(LockStatus.Ok, r.Status);
        Assert.Equal("pkg", r.Lock.Token);
    }

    [Fact]
    public void NewestCandidateWins()
    {
        Write("{\"port\":50000,\"token\":\"old\",\"pid\":4242}");
        File.SetLastWriteTimeUtc(LockPath, DateTime.UtcNow.AddHours(-1));
        var packaged = Path.Combine(root, "Packages", "x.PCaptr_1", "LocalCache", "Local", "PCaptr", "clipd.json");
        Write("{\"port\":50001,\"token\":\"new\",\"pid\":4242}", packaged);
        Assert.Equal("new", ClipdLock.Find(root, Alive).Lock.Token);
    }
}
