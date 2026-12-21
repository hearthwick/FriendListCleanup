using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using FriendListCleanup.Lodestone;

namespace FriendListCleanup.Scanning;

/// <summary>
/// Checks one friend on the Lodestone and updates their record. Every check ends one of three ways:
///   - Read: their pages loaded, so the record is refreshed.
///   - Not public: their profile is private, or a search that worked didn't list them. Everything saved earlier is kept.
///   - Failed: an outage, a rate limit or a page we don't recognize. Nothing changes, and they stay due for the next scan.
/// </summary>
public sealed class FriendChecker
{
    public const string PrivateProfile = "Their Lodestone profile is private";
    public const string NotListed = "Not listed on the Lodestone: hidden, or a new, renamed or moved character";
    public const string Failed = "Lodestone request failed";

    private readonly Configuration config;
    private readonly LodestoneClient lodestone;

    public FriendChecker(Configuration config, LodestoneClient lodestone)
    {
        this.config = config;
        this.lodestone = lodestone;
    }

    /// <summary>
    /// Reads one friend's public Lodestone pages (profile, class/job, mounts, minions, achievements), builds their
    /// fingerprint and compares it with the last one. About 5 requests per friend (6 the first time, to find their page),
    /// or just 1 or 2 when they aren't public.
    /// </summary>
    public async Task CheckAsync(FriendRecord rec, string name, string world, string? knownId, CancellationToken ct)
    {
        string? id = knownId;
        string? problem = null;
        var notPublic = false;
        var sections = new Dictionary<string, string>();
        bool? achievementsPublic = null;
        DateTime? newestAchievement = null;
        int? achievementCount = null;
        DateTime? oldestAchievement = null;
        bool needOldest;
        lock (config.Gate)
            needOldest = rec.OldestAchievementUtc is null;
        (int Top, int AtCap, int? Occult)? levels = null;

        try
        {
            LodestoneClient.Page profile = default;
            if (id is not null)
                profile = await lodestone.GetPageAsync(id, "", ct);

            // No saved ID, or its page is gone: search by name. The old ID is only replaced once we find a new one.
            if (id is null || profile.Status == HttpStatusCode.NotFound)
            {
                var search = await lodestone.FindCharacterIdAsync(name, world, ct);
                if (search.Id is not null)
                {
                    id = search.Id;
                    profile = await lodestone.GetPageAsync(id, "", ct);
                }
                else if (search.Completed)
                {
                    (notPublic, problem) = (true, NotListed);
                }
                else
                {
                    problem = Failed;
                }
            }

            if (problem is null && profile.IsRestricted)
                (notPublic, problem) = (true, PrivateProfile);
            else if (problem is null && profile.Html?.Contains("frame__chara") != true)
                problem = Failed; // an outage, or a page that isn't a character profile

            if (problem is null && id is not null)
            {
                ProfileParser.ParseProfile(profile.Html!, sections);

                var html = (await lodestone.GetPageAsync(id, "class_job/", ct)).Html;
                if (html is not null)
                    levels = ProfileParser.ParseClassJob(html, config.LevelCap, sections);

                // A character with no mounts (or no minions) has no page at all: the Lodestone answers "not found".
                // That means 0, not a failure. (Seen 24 Oct on a level 28 character with no minions.)
                var mounts = await lodestone.GetPageAsync(id, "mount/", ct);
                var minions = await lodestone.GetPageAsync(id, "minion/", ct);
                var mountText = mounts.Status == HttpStatusCode.NotFound ? "0" : mounts.Html is null ? null : ProfileParser.ParseCollection(mounts.Html, "mount");
                var minionText = minions.Status == HttpStatusCode.NotFound ? "0" : minions.Html is null ? null : ProfileParser.ParseCollection(minions.Html, "minion");
                if (mountText is not null && minionText is not null)
                    sections["Collections"] = $"mounts {mountText} · minions {minionText}";

                var achievements = await lodestone.GetPageAsync(id, "achievement/", ct);
                if (achievements.IsHiddenSection)
                {
                    achievementsPublic = false;
                }
                else if (achievements.Html is not null)
                {
                    achievementsPublic = true;
                    var (count, points, newest) = ProfileParser.ParseAchievements(achievements.Html);
                    achievementCount = count;
                    newestAchievement = newest;
                    sections["Achievements"] = $"{count} · {points} pts · newest {newest:yyyy-MM-dd}";

                    // Once per friend: their oldest achievement, which is close to when the character was created.
                    // Sorted oldest-first, the first entry is the one we want.
                    if (needOldest)
                    {
                        var oldestPage = (await lodestone.GetPageAsync(id, "achievement/?order=2", ct)).Html;
                        if (oldestPage is not null)
                            oldestAchievement = ProfileParser.ParseAchievements(oldestPage).Newest; // "first entry" on this page = oldest
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Includes timeouts, which .NET also reports as "cancelled".
            (notPublic, problem) = (false, Failed);
            Plugin.Log.Warning(ex, $"Lookup failed for {name} ({world}).");
        }

        var now = DateTime.UtcNow;
        lock (config.Gate)
        {
            rec.CheckedUtc = now;

            if (problem == Failed)
            {
                // We learned nothing: keep the last answer, and stay due for the next scan.
                if (!rec.NotPublic)
                    rec.Problem = problem;
                rec.ScanVersion = Math.Min(rec.ScanVersion, FriendRecord.CurrentScanVersion - 1);
                return;
            }

            rec.LodestoneId = id;
            rec.Problem = problem;
            rec.NotPublic = notPublic;

            // Only a complete check counts as up to date; otherwise this friend stays due for the next Scan.
            // "Not public" is a complete answer too, so they wait for the normal recheck like everyone else.
            var complete = notPublic || (achievementsPublic is not null && levels is not null
                           && sections.ContainsKey("Look") && sections.ContainsKey("Collections"));
            rec.ScanVersion = complete ? FriendRecord.CurrentScanVersion : Math.Min(rec.ScanVersion, FriendRecord.CurrentScanVersion - 1);

            if (achievementsPublic is { } isPublic)
            {
                rec.AchievementsPublic = isPublic;
                rec.NewestAchievementUtc = isPublic ? newestAchievement : null;
                rec.AchievementCount = isPublic ? achievementCount : null;
                if (oldestAchievement is not null)
                    rec.OldestAchievementUtc = oldestAchievement;
            }

            if (levels is { } lv)
            {
                rec.TopJobLevel = lv.Top;
                rec.JobsAtCap = lv.AtCap;
                rec.OccultLevel = lv.Occult;
            }

            UpdateFingerprint(rec, sections, now);
        }
    }

    /// <summary>
    /// Compares this scan's sections with the saved fingerprint. Sections we couldn't read this time are left as they
    /// were, so a failed page never looks like a change.
    /// </summary>
    private static void UpdateFingerprint(FriendRecord rec, Dictionary<string, string> sections, DateTime now)
    {
        if (sections.Count == 0)
            return;

        var hashes = sections.ToDictionary(kv => kv.Key, kv => ProfileParser.ShortHash(kv.Value));

        if (rec.Fingerprint.Count > 0)
        {
            var changed = ProfileParser.SectionOrder
                .Where(k => hashes.TryGetValue(k, out var h) && rec.Fingerprint.TryGetValue(k, out var old) && old != h)
                .ToList();

            if (changed.Count > 0)
            {
                rec.LastChangeWindowStartUtc = rec.FingerprintLastUtc;
                rec.LastChangeUtc = now;
                rec.LastChangeSections = string.Join(", ", changed);
                Plugin.Log.Information($"{rec.Name}: profile changed since {rec.FingerprintLastUtc:yyyy-MM-dd} ({rec.LastChangeSections}).");
            }
        }

        foreach (var (key, hash) in hashes)
            rec.Fingerprint[key] = hash;

        rec.FingerprintFirstUtc ??= now;
        rec.FingerprintLastUtc = now;
    }
}
