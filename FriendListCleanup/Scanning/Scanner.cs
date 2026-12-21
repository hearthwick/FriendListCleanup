using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FriendListCleanup.Friends;
using FriendListCleanup.Lodestone;

namespace FriendListCleanup.Scanning;

/// <summary>
/// Runs a scan in the background: for each friend, look them up on the Lodestone at a polite pace
/// and save what we find. The window reads progress and results from here every frame.
/// </summary>
public sealed class Scanner : IDisposable
{
    private readonly Configuration config;
    private readonly LodestoneClient lodestone;
    private readonly FriendChecker checker;

    /// <summary>The pause currently used between Lodestone requests (it grows if the Lodestone pushes back).</summary>
    public int CurrentDelayMs => lodestone.CurrentDelayMs;
    private CancellationTokenSource? cts;

    /// <summary>Guards the records, which the scan writes and the window reads at the same time.</summary>
    public object Gate => config.Gate;

    /// <summary>Content IDs of everyone on the friend list right now, in game order.</summary>
    private List<ulong> current = new();

    /// <summary>The last read that differed from <see cref="current"/>, waiting to be confirmed.</summary>
    private List<ulong>? pending;

    /// <summary>When <see cref="pending"/> was first seen. A changed list is accepted once it has stayed the same this long.</summary>
    private DateTime pendingSinceUtc;

    /// <summary>How long a changed list must stay unchanged before we trust it (the window reads every 500 ms).</summary>
    private static readonly TimeSpan StableFor = TimeSpan.FromSeconds(1);

    /// <summary>
    /// True while the game seems to be reloading the friend list (two reads in a row disagree).
    /// The window shows "updating" instead of a half-loaded list.
    /// </summary>
    public bool IsUpdating => listChanging || DateTime.UtcNow < holdUntilUtc;

    private bool listChanging;
    private DateTime holdUntilUtc = DateTime.MinValue;

    /// <summary>
    /// Treat the list as "updating" for a moment, e.g. right after a removal, before the game has started reloading.
    /// It stays locked until then AND until two reads in a row agree.
    /// </summary>
    public void HoldUpdates(TimeSpan duration) => holdUntilUtc = DateTime.UtcNow + duration;

    public bool IsRunning { get; private set; }
    public int Total { get; private set; }
    public int Done { get; private set; }
    public string? CurrentName { get; private set; }

    public Scanner(Configuration config)
    {
        this.config = config;
        lodestone = new LodestoneClient(config);
        checker = new FriendChecker(config, lodestone);
    }

    /// <summary>
    /// Updates who is on the friend list. New friends get a blank record; renamed or transferred
    /// friends keep their record (it's keyed by content ID) with the new name and world.
    /// </summary>
    public void SetFriends(List<FriendEntry> friends)
    {
        lock (Gate)
        {
            var ids = friends.Select(f => f.ContentId).ToList();

            // After a removal the game clears and refills the list. A changed list is only accepted once it has
            // stayed exactly the same for StableFor, so we never show (or let you click) a half-loaded list.
            if (current.Count > 0 && !ids.SequenceEqual(current))
            {
                if (ids.Count == 0 || pending is null || !ids.SequenceEqual(pending))
                {
                    pending = ids;
                    pendingSinceUtc = DateTime.UtcNow;
                    listChanging = true;
                    return;
                }

                if (DateTime.UtcNow - pendingSinceUtc < StableFor)
                {
                    listChanging = true;
                    return;
                }
            }

            pending = null;
            listChanging = false;

            foreach (var f in friends)
            {
                if (!config.Records.TryGetValue(f.ContentId, out var rec))
                {
                    rec = new FriendRecord { ContentId = f.ContentId };
                    config.Records[f.ContentId] = rec;
                }
                else if (rec.Name != f.Name || rec.World != f.World)
                {
                    // Name or world changed: the old Lodestone ID is still right, but re-check the data.
                    rec.CheckedUtc = null;
                }

                rec.Name = f.Name;
                rec.World = f.World;
                rec.Unretrievable = f.Unretrievable;
                rec.FriendedUtc = f.FriendedUtc;

                if (f.Online)
                {
                    // Seen online right now: the most direct activity signal there is.
                    rec.LastSeenOnlineUtc = DateTime.UtcNow;
                    if (f.Zone.Length > 0)
                        rec.LastSeenZone = f.Zone;
                }
            }

            current = ids;

            // Remember the count for the friend count warning, which needs it before the game loads the list next session.
            if (ids.Count > 0 && config.LastKnownFriendCount != ids.Count)
            {
                config.LastKnownFriendCount = ids.Count;
                config.Save();
            }
        }
    }

    /// <summary>Friends currently on the list, for the window. Call inside lock (Gate).</summary>
    public IEnumerable<FriendRecord> CurrentRecords()
        => current.Where(config.Records.ContainsKey).Select(id => config.Records[id]);

    public int FriendCount { get { lock (Gate) return current.Count; } }

    /// <summary>Starts a scan. With recheckAll = false, friends checked recently are skipped.</summary>
    public void Start(bool recheckAll)
    {
        if (IsRunning)
            return;

        List<FriendRecord> todo;
        lock (Gate)
        {
            var now = DateTime.UtcNow;
            todo = CurrentRecords()
                .Where(r => !r.Unretrievable) // nothing to look up: the character is gone
                .Where(r => recheckAll || Verdicts.VerdictRules.IsDue(r, now, config))
                .ToList();
        }

        Total = todo.Count;
        Done = 0;
        if (Total == 0)
            return;

        cts = new CancellationTokenSource();
        IsRunning = true;
        _ = Task.Run(() => RunAsync(todo, cts.Token));
    }

    public void Stop() => cts?.Cancel();

    private async Task RunAsync(List<FriendRecord> todo, CancellationToken ct)
    {
        try
        {
            foreach (var rec in todo)
            {
                ct.ThrowIfCancellationRequested();
                string name, world; string? knownId;
                lock (Gate) { name = rec.Name; world = rec.World; knownId = rec.LodestoneId; }
                CurrentName = name;

                await checker.CheckAsync(rec, name, world, knownId, ct);

                Done++;
                if (Done % 10 == 0)
                    SaveOnFrameworkThread();
            }

            lock (Gate)
                config.LastScanUtc = DateTime.UtcNow;
        }
        catch (OperationCanceledException)
        {
            Plugin.Log.Information("Scan stopped by the player.");
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Scan failed.");
        }
        finally
        {
            IsRunning = false;
            CurrentName = null;
            SaveOnFrameworkThread();
        }
    }

    private void SaveOnFrameworkThread()
        => Plugin.Framework.RunOnFrameworkThread(config.Save);

    public void Dispose()
    {
        cts?.Cancel();
        lodestone.Dispose();
    }
}
