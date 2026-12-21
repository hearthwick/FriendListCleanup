using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FriendListCleanup.Lodestone;
using FriendListCleanup.Scanning;
using FriendListCleanup.Verdicts;
using Xunit;

namespace FriendListCleanup.Tests;

/// <summary>Lodestone answers are cut-down copies of real ones (seen 21 Dec 2026), with made-up characters.</summary>
public sealed class FriendCheckerTests
{
    private const string Restricted = "<div class=\"ldst__window ldst__error\"><h1 class=\"error__heading\">Access Restricted</h1></div>";
    private const string NoResults = "<p class=\"parts__zero\">Your search yielded no results.</p>";
    private const string Profile = "<div class=\"frame__chara\"></div>";

    private static string Result(string id, string name) =>
        $"<a href=\"/lodestone/character/{id}/\" class=\"entry__link\"><p class=\"entry__name\">{name}</p></a>";

    private sealed class FakeLodestone(Func<string, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        public readonly List<string> Requests = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.PathAndQuery;
            Requests.Add(path);
            var (status, body) = answer(path);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private readonly Configuration config = new() { RequestDelayMs = 0 };

    /// <summary>A friend scanned before: old achievement, no job at the cap, unchanged for months. The worst case for a wrong flag.</summary>
    private static FriendRecord Known() => new()
    {
        ContentId = 1, Name = "Test Friend", World = "Testworld", LodestoneId = "1001", ScanVersion = 2,
        CheckedUtc = DateTime.UtcNow.AddDays(-30), FriendedUtc = DateTime.UtcNow.AddYears(-3),
        AchievementsPublic = true, NewestAchievementUtc = DateTime.UtcNow.AddYears(-2), AchievementCount = 50,
        TopJobLevel = 83, JobsAtCap = 0, OldestAchievementUtc = DateTime.UtcNow.AddYears(-5),
        Fingerprint = new() { ["Gear"] = "aaaa1111" },
        FingerprintFirstUtc = DateTime.UtcNow.AddDays(-200), FingerprintLastUtc = DateTime.UtcNow.AddDays(-30),
    };

    private async Task<List<string>> Check(FriendRecord rec, Func<string, (HttpStatusCode, string)> answer)
    {
        var fake = new FakeLodestone(answer);
        using var client = new LodestoneClient(config, fake) { RetryWait = TimeSpan.Zero };
        await new FriendChecker(config, client).CheckAsync(rec, rec.Name, rec.World, rec.LodestoneId, CancellationToken.None);
        return fake.Requests;
    }

    private Verdict VerdictOf(FriendRecord rec) => VerdictRules.Evaluate(rec, DateTime.UtcNow, config).Verdict;

    private static void AssertSavedDataKept(FriendRecord rec)
    {
        Assert.Equal("1001", rec.LodestoneId);
        Assert.NotNull(rec.NewestAchievementUtc);
        Assert.Equal(50, rec.AchievementCount);
        Assert.Equal(83, rec.TopJobLevel);
        Assert.Equal("aaaa1111", rec.Fingerprint["Gear"]);
    }

    [Fact]
    public async Task A_private_profile_is_not_public_and_keeps_its_data()
    {
        var rec = Known();
        Assert.Equal(Verdict.LikelyInactive, VerdictOf(rec));

        var requests = await Check(rec, _ => (HttpStatusCode.Forbidden, Restricted));

        Assert.Single(requests);
        Assert.True(rec.NotPublic);
        Assert.Equal(FriendChecker.PrivateProfile, rec.Problem);
        Assert.Equal(Verdict.CantTell, VerdictOf(rec));
        AssertSavedDataKept(rec);
    }

    [Fact]
    public async Task A_friend_no_search_lists_is_not_public()
    {
        var rec = new FriendRecord { Name = "Test Friend", World = "Testworld", FriendedUtc = DateTime.UtcNow.AddYears(-3) };

        await Check(rec, _ => (HttpStatusCode.OK, NoResults));

        Assert.True(rec.NotPublic);
        Assert.Equal(FriendChecker.NotListed, rec.Problem);
        Assert.Equal(Verdict.CantTell, VerdictOf(rec));
        rec.LastSeenOnlineUtc = DateTime.UtcNow.AddDays(-1);
        Assert.Equal(Verdict.Active, VerdictOf(rec));
    }

    [Fact]
    public async Task Not_public_friends_wait_for_the_normal_recheck()
    {
        var rec = Known();
        await Check(rec, _ => (HttpStatusCode.Forbidden, Restricted));

        Assert.False(VerdictRules.IsDue(rec, DateTime.UtcNow, config));
        Assert.True(VerdictRules.IsDue(rec, DateTime.UtcNow.AddDays(config.RecheckAfterDays), config));
    }

    [Fact]
    public async Task A_missing_page_is_searched_for_again_without_losing_the_old_ID()
    {
        var rec = Known();
        await Check(rec, path => path.Contains("?q=") ? (HttpStatusCode.OK, NoResults) : (HttpStatusCode.NotFound, ""));

        Assert.True(rec.NotPublic);
        AssertSavedDataKept(rec);
    }

    [Fact]
    public async Task A_missing_page_found_under_a_new_ID_is_used()
    {
        var rec = Known();
        await Check(rec, path => path.Contains("?q=") ? (HttpStatusCode.OK, Result("2002", "Test Friend"))
            : path.Contains("/1001/") ? (HttpStatusCode.NotFound, "") : (HttpStatusCode.OK, Profile));

        Assert.Equal("2002", rec.LodestoneId);
        Assert.False(rec.NotPublic);
        Assert.Null(rec.Problem);
    }

    public static IEnumerable<object[]> Failures =>
    [
        [HttpStatusCode.ServiceUnavailable, "maintenance"],
        [HttpStatusCode.TooManyRequests, ""],
        [HttpStatusCode.Forbidden, "blocked by a firewall"],
        [HttpStatusCode.OK, "<html>a page we don't recognize</html>"],
    ];

    [Theory, MemberData(nameof(Failures))]
    public async Task A_failed_lookup_changes_nothing_and_stays_due(HttpStatusCode status, string body)
    {
        var known = Known();
        await Check(known, _ => (status, body));
        Assert.False(known.NotPublic);
        AssertSavedDataKept(known);
        Assert.True(VerdictRules.IsDue(known, DateTime.UtcNow, config));

        var unknown = new FriendRecord { Name = "Test Friend", World = "Testworld" };
        await Check(unknown, _ => (status, body));
        Assert.False(unknown.NotPublic);
        Assert.True(VerdictRules.IsDue(unknown, DateTime.UtcNow, config));

        var hidden = Known();
        (hidden.NotPublic, hidden.Problem) = (true, FriendChecker.PrivateProfile);
        await Check(hidden, _ => (status, body));
        Assert.True(hidden.NotPublic);
        Assert.Equal(FriendChecker.PrivateProfile, hidden.Problem);
    }

    [Fact]
    public async Task A_dropped_connection_or_timeout_is_a_failure()
    {
        foreach (var error in new Exception[] { new HttpRequestException("offline"), new TaskCanceledException("timeout") })
        {
            var rec = Known();
            await Check(rec, _ => throw error);
            Assert.False(rec.NotPublic);
            AssertSavedDataKept(rec);
        }
    }

    [Fact]
    public async Task A_profile_that_becomes_public_again_is_read_normally()
    {
        var rec = Known();
        (rec.NotPublic, rec.Problem) = (true, FriendChecker.PrivateProfile);

        await Check(rec, path => path.Contains("achievement") ? (HttpStatusCode.Forbidden, Profile) : (HttpStatusCode.OK, Profile));

        Assert.False(rec.NotPublic);
        Assert.Null(rec.Problem);
        Assert.False(rec.AchievementsPublic);
    }

    [Fact]
    public async Task A_friend_without_a_known_world_is_not_searched_for()
    {
        var rec = new FriendRecord { Name = "Test Friend" };
        Assert.Empty(await Check(rec, _ => (HttpStatusCode.OK, Result("1", "Test Friend"))));
        Assert.Null(rec.LodestoneId);
        Assert.False(rec.NotPublic);
    }
}
