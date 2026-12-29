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
        var res = auth.TryLoginWithPin("246810", "192.168.1.5", "TestPhone");

        Assert.True(res.Succeeded);
        Assert.NotNull(res.Session);
        Assert.NotNull(auth.ValidateSession(res.Session!.SessionId));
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

        // Even right PIN is blocked while locked.
        var blocked = auth.TryLoginWithPin("246810", "10.0.0.2", "Phone");
        Assert.False(blocked.Succeeded);
        Assert.Equal("locked", blocked.Error);

        // Advance time past lock window -> login succeeds and resets failure counter.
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
        var s1 = auth.TryLoginWithPin("246810", "1.1.1.1", "A").Session!;
        var s2 = auth.TryLoginWithPin("246810", "1.1.1.2", "B").Session!;
        Assert.Equal(2, auth.GetActiveSessions().Count);

        auth.RevokeAllSessions();
        Assert.Empty(auth.GetActiveSessions());
        Assert.Null(auth.ValidateSession(s1.SessionId));
        Assert.Null(auth.ValidateSession(s2.SessionId));

        auth.SetPaused(true);
        Assert.True(auth.IsPaused);
        string tok = auth.GeneratePairingToken();
        var pausedRes = auth.TryConsumePairingToken(tok, "1.1.1.1", "C");
        Assert.False(pausedRes.Succeeded);
        Assert.Equal("paused", pausedRes.Error);
    }
}
