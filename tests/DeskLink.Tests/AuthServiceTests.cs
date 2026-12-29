using DeskLink.Core;
using DeskLink.Security;
using Xunit;

namespace DeskLink.Tests;

public sealed class AuthServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ConfigStore _store;
    private DateTimeOffset _now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    public AuthServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "desklink-auth-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _store = new ConfigStore(Path.Combine(_tempDir, "config.json"));
        _store.Update(c => c.PinCode = "246810");
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void LoginWithValidPin_CreatesValidSession()
    {
        var auth = new AuthService(_store, () => _now);
        var res = auth.TryLoginWithPin("246810", "192.168.1.5", "Mozilla/5.0 (iPhone) Safari");

        Assert.True(res.Succeeded);
        Assert.NotNull(res.Session);
        Assert.False(string.IsNullOrWhiteSpace(res.SessionToken));
        Assert.NotNull(auth.ValidateSession(res.SessionToken));
    }

    [Fact]
    public void LoginWithWrongPin_LocksAfterFiveFailures_AndResetsOnSuccess()
    {
        var auth = new AuthService(_store, () => _now);

        for (int i = 0; i < 4; i++)
        {
            var fail = auth.TryLoginWithPin("000000", "10.0.0.2", "Phone");
            Assert.False(fail.Succeeded);
            Assert.Equal("invalid_pin", fail.Error);
        }

        var fifth = auth.TryLoginWithPin("000000", "10.0.0.2", "Phone");
        Assert.False(fifth.Succeeded);
        Assert.Equal("locked", fifth.Error);
        Assert.True(fifth.RetryAfterSeconds >= 30);

        var blocked = auth.TryLoginWithPin("246810", "10.0.0.2", "Phone");
        Assert.False(blocked.Succeeded);
        Assert.Equal("locked", blocked.Error);

        _now = _now.AddSeconds(31);
        var ok = auth.TryLoginWithPin("246810", "10.0.0.2", "Phone");
        Assert.True(ok.Succeeded);

        var nextFail = auth.TryLoginWithPin("000000", "10.0.0.2", "Phone");
        Assert.Equal("invalid_pin", nextFail.Error);
    }

    [Fact]
    public void PairingToken_IsSingleUse_AndExpiresAfterTtl()
    {
        var auth = new AuthService(_store, () => _now);

        string token = auth.GeneratePairingToken();
        var first = auth.TryConsumePairingToken(token, "192.168.1.9", "Phone");
        Assert.True(first.Succeeded);

        var second = auth.TryConsumePairingToken(token, "192.168.1.9", "Phone");
        Assert.False(second.Succeeded);

        string expiring = auth.GeneratePairingToken();
        _now = _now.AddMinutes(6);
        var expired = auth.TryConsumePairingToken(expiring, "192.168.1.9", "Phone");
        Assert.False(expired.Succeeded);
        Assert.Equal("expired_token", expired.Error);
    }

    [Fact]
    public void RevokeAllAndPause_WorkAsExpected()
    {
        var auth = new AuthService(_store, () => _now);
        var r1 = auth.TryLoginWithPin("246810", "1.1.1.1", "A");
        var r2 = auth.TryLoginWithPin("246810", "1.1.1.2", "B");
        Assert.Equal(2, auth.GetActiveSessions().Count);

        auth.RevokeAllSessions();
        Assert.Empty(auth.GetActiveSessions());
        Assert.Null(auth.ValidateSession(r1.SessionToken));
        Assert.Null(auth.ValidateSession(r2.SessionToken));

        auth.SetPaused(true);
        Assert.True(auth.IsPaused);
        string tok = auth.GeneratePairingToken();
        var pausedRes = auth.TryConsumePairingToken(tok, "1.1.1.1", "C");
        Assert.False(pausedRes.Succeeded);
        Assert.Equal("paused", pausedRes.Error);
    }

    [Fact]
    public void TrustedSession_PersistsAcrossRestart_AndStoresOnlyHash()
    {
        var auth1 = new AuthService(_store, () => _now);
        var res = auth1.TryLoginWithPin("246810", "192.168.1.42", "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0) Safari/604.1");
        Assert.True(res.Succeeded);
        Assert.NotNull(res.SessionToken);
        Assert.NotNull(res.Session);

        Assert.True(File.Exists(auth1.SessionStorePath));
        string rawJson = File.ReadAllText(auth1.SessionStorePath);
        Assert.DoesNotContain(res.SessionToken!, rawJson);
        Assert.Contains(SessionStore.HashToken(res.SessionToken!), rawJson);

        // Simulate PC / app restart by constructing a fresh AuthService on the same ConfigStore.
        var auth2 = new AuthService(_store, () => _now);
        var restored = auth2.ValidateSession(res.SessionToken);
        Assert.NotNull(restored);
        Assert.Equal(res.Session!.Id, restored!.Id);
        Assert.Equal("iPhone · Safari", restored.DeviceName);

        // Revoking by public ID removes it from memory and disk.
        Assert.True(auth2.RevokeSessionById(res.Session.Id));
        var auth3 = new AuthService(_store, () => _now);
        Assert.Null(auth3.ValidateSession(res.SessionToken));
        Assert.Empty(auth3.GetActiveSessions());
    }

    [Theory]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 17_0) Version/17.0 Mobile/15E148 Safari/604.1", "iPhone · Safari")]
    [InlineData("Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 Chrome/128.0.0.0 Mobile Safari/537.36", "Android · Chrome")]
    [InlineData("Mozilla/5.0 (Linux; Android 14) Gecko/129.0 Firefox/129.0", "Android · Firefox")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/128.0.0.0 Edg/128.0.0.0", "Windows · Edge")]
    [InlineData("Mozilla/5.0 (iPad; CPU OS 17_0) Version/17.0 Safari/604.1", "iPad · Safari")]
    [InlineData("Mozilla/5.0 (Linux; Android 14) DeskLinkApp/1.3.0", "Android · DeskLink")]
    public void ParseDeviceName_IdentifiesCommonMobileAndDesktopAgents(string ua, string expected)
    {
        Assert.Equal(expected, SessionStore.ParseDeviceName(ua));
    }

    [Fact]
    public void IssueRoamingToken_RotatesHash_AndRevokesOldToken()
    {
        var auth = new AuthService(_store, () => _now);
        var login = auth.TryLoginWithPin("246810", "192.168.1.50", "Android DeskLinkApp/1.3.0");
        Assert.True(login.Succeeded);

        string? roaming = auth.IssueRoamingToken(login.SessionToken);
        Assert.False(string.IsNullOrWhiteSpace(roaming));
        Assert.NotEqual(login.SessionToken, roaming);

        Assert.Null(auth.ValidateSession(login.SessionToken));
        Assert.NotNull(auth.ValidateSession(roaming));

        var resumed = auth.TryResumeWithToken(roaming, "178.1.2.3", "Android DeskLinkApp/1.3.0");
        Assert.True(resumed.Succeeded);
        Assert.Equal("178.1.2.3", resumed.Session!.Ip);
    }

    [Fact]
    public void TryResumeWithToken_RateLimitsInvalidTokens()
    {
        var auth = new AuthService(_store, () => _now);
        for (int i = 0; i < 4; i++)
        {
            var fail = auth.TryResumeWithToken("bad-token", "10.0.0.9", "Android");
            Assert.False(fail.Succeeded);
            Assert.Equal("invalid_token", fail.Error);
        }

        var locked = auth.TryResumeWithToken("bad-token", "10.0.0.9", "Android");
        Assert.False(locked.Succeeded);
        Assert.Equal("locked", locked.Error);
        Assert.True(locked.RetryAfterSeconds >= 30);
    }

    [Fact]
    public void PairingToken_SupportsCustomTtl()
    {
        var auth = new AuthService(_store, () => _now);
        string tok = auth.GeneratePairingToken(TimeSpan.FromHours(12));
        _now = _now.AddHours(6);
        var res = auth.TryConsumePairingToken(tok, "1.2.3.4", "Phone");
        Assert.True(res.Succeeded);
    }

    [Fact]
    public void MergeSessionFiles_CombinesNonExpiredByLatestSeen()
    {
        string dir2 = Path.Combine(_tempDir, "target");
        Directory.CreateDirectory(dir2);
        string targetCfg = Path.Combine(dir2, "config.json");
        var store2 = new ConfigStore(targetCfg);
        store2.Update(c => c.PinCode = "246810");

        var authSrc = new AuthService(_store, () => _now);
        var r1 = authSrc.TryLoginWithPin("246810", "1.1.1.1", "Android");

        var authDst = new AuthService(store2, () => _now.AddMinutes(5));
        var r2 = authDst.TryLoginWithPin("246810", "2.2.2.2", "iPhone");

        int total = SessionStore.MergeSessionFiles(_store.ConfigPath, targetCfg, _now.AddMinutes(10));
        Assert.Equal(2, total);

        var reloaded = new AuthService(store2, () => _now.AddMinutes(10));
        Assert.NotNull(reloaded.ValidateSession(r1.SessionToken));
        Assert.NotNull(reloaded.ValidateSession(r2.SessionToken));
    }
}
