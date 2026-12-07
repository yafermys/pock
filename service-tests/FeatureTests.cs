using System.Runtime.CompilerServices;
using PhoneControl;
using Xunit;

namespace PhoneControl.Tests;

internal static class TestSetup
{
    /// <summary>The existing tests check Turkish texts; pin the language so they pass on any Windows.</summary>
    [ModuleInitializer]
    internal static void Init() => L.Setting = "tr";
}

public class FeatureTests
{
    [Theory]
    [InlineData("YouTube.com", "youtube.com")]
    [InlineData("https://www.youtube.com/watch?v=1", "youtube.com")]
    [InlineData("m.facebook.com:443/", "m.facebook.com")]
    public void DomainsAreNormalized(string raw, string expected) =>
        Assert.Equal(expected, SiteBlocker.NormalizeDomain(raw));

    [Theory]
    [InlineData("")]
    [InlineData("localhost")]
    [InlineData("not a domain")]
    public void BadDomainsAreRejected(string raw) =>
        Assert.Throws<ArgumentException>(() => SiteBlocker.NormalizeDomain(raw));

    [Fact]
    public void HostsSectionIsRemovedCleanly()
    {
        string original = "127.0.0.1 localhost\r\n# my line\r\n";
        string withSection = original.TrimEnd('\r', '\n') +
            "\r\n\r\n# >>> Pock blocked sites (managed by Pock, do not edit)\r\n0.0.0.0 youtube.com\r\n# <<< Pock blocked sites\r\n";
        string cleaned = SiteBlocker.RemoveSection(withSection);
        Assert.DoesNotContain("youtube", cleaned);
        Assert.Contains("# my line", cleaned);
        Assert.Equal(original, SiteBlocker.RemoveSection(original));
    }

    [Fact]
    public void SiteScheduleBlocksOnlyInside()
    {
        var site = new SiteRule
        {
            Domain = "youtube.com", Always = false,
            Schedule = [new TimeWindow { Days = [1, 2, 3, 4, 5, 6, 7], From = "08:00", To = "16:00" }],
        };
        Assert.True(site.IsBlocked(new DateTime(2026, 12, 7, 10, 0, 0)));
        Assert.False(site.IsBlocked(new DateTime(2026, 12, 7, 18, 0, 0)));
        site.Enabled = false;
        Assert.False(site.IsBlocked(new DateTime(2026, 12, 7, 10, 0, 0)));
    }

    [Fact]
    public void LegacyUsageMovesToFirstAccount()
    {
        var book = new UsageBook();
        book.For(null).ScreenSec = 120;   // counted before accounts were tracked
        Assert.Equal(120, book.For("S-1-5-21-1").ScreenSec);
        Assert.False(book.Users.ContainsKey(""));
        Assert.Equal(0, book.For("S-1-5-21-2").ScreenSec);
    }

    [Fact]
    public void ExemptAccountGetsNoGateAndNoKills()
    {
        var rules = new Rules
        {
            ScreenTime = new ScreenTimeRule { AllowedHours = [new TimeWindow { Days = [1, 2, 3, 4, 5, 6, 7], From = "15:00", To = "16:00" }] },
            Groups = [new AppGroup { Id = "g", Name = "Games", Blocked = true, Apps = [new AppRef { Exe = "game.exe" }] }],
            Users = { ["S-parent"] = new UserRule { Exempt = true } },
        };
        var now = new DateTimeOffset(2026, 12, 7, 20, 0, 0, TimeSpan.Zero);
        var procs = new List<ProcInfo> { new(42, "game.exe", null, null) };

        var kid = new Engine().Tick(rules, new Usage(), new Snapshot(now, false, procs, "S-kid"), 5, out _);
        Assert.Contains(kid, a => a is GateAction);
        Assert.Contains(kid, a => a is KillAction);

        var parent = new Engine().Tick(rules, new Usage(), new Snapshot(now, false, procs, "S-parent"), 5, out _);
        Assert.DoesNotContain(parent, a => a is GateAction or KillAction);
    }

    [Fact]
    public void GroupOnlyAppliesToChosenAccounts()
    {
        var rules = new Rules
        {
            Groups = [new AppGroup { Id = "g", Name = "Games", Blocked = true, Users = ["S-kid"], Apps = [new AppRef { Exe = "game.exe" }] }],
        };
        var now = DateTimeOffset.UtcNow;
        var procs = new List<ProcInfo> { new(42, "game.exe", null, null) };
        Assert.Contains(new Engine().Tick(rules, new Usage(), new Snapshot(now, false, procs, "S-kid"), 5, out _), a => a is KillAction);
        Assert.DoesNotContain(new Engine().Tick(rules, new Usage(), new Snapshot(now, false, procs, "S-other"), 5, out _), a => a is KillAction);
    }

    [Fact]
    public void AccountWithOwnHoursUsesThem()
    {
        var rules = new Rules
        {
            ScreenTime = new ScreenTimeRule(),
            Users = { ["S-kid"] = new UserRule { ScreenTime = new ScreenTimeRule { AllowedHours = [new TimeWindow { Days = [1, 2, 3, 4, 5, 6, 7], From = "09:00", To = "10:00" }] } } },
        };
        var now = new DateTimeOffset(2026, 12, 7, 20, 0, 0, TimeSpan.Zero);
        Assert.Contains(new Engine().Tick(rules, new Usage(), new Snapshot(now, false, [], "S-kid"), 5, out _), a => a is GateAction);
        Assert.DoesNotContain(new Engine().Tick(rules, new Usage(), new Snapshot(now, false, [], "S-other"), 5, out _), a => a is GateAction);
    }

    [Fact]
    public void LanguagePicksText()
    {
        using (L.Use("en")) Assert.Equal("Locked.", L.T("Kilitlendi.", "Locked."));
        using (L.Use("tr")) Assert.Equal("Kilitlendi.", L.T("Kilitlendi.", "Locked."));
    }

    [Fact]
    public void TrustedClockIgnoresSystemClock()
    {
        try
        {
            var fixedTime = new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);
            Clock.Set(fixedTime, TimeZoneInfo.Utc);
            Assert.True((Clock.UtcNow - fixedTime).Duration() < TimeSpan.FromSeconds(5));
            Assert.Equal(12, Clock.ToLocal(Clock.UtcNow).Hour);
        }
        finally
        {
            Clock.Reset();
        }
    }
}