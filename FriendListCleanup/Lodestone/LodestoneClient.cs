using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace FriendListCleanup.Lodestone;

/// <summary>
/// Fetches public Lodestone pages, politely paced. Finding a character by name lives here;
/// reading the pages' contents lives in ProfileParser.
/// </summary>
public sealed partial class LodestoneClient : IDisposable
{
    /// <summary>One answer from the Lodestone.</summary>
    /// <param name="Html">The page, when it loaded normally. Null otherwise.</param>
    /// <param name="IsRestricted">The Lodestone's own "Access Restricted" page: this profile exists but isn't public.</param>
    /// <param name="IsHiddenSection">Their normal profile page around a section they've hidden, such as achievements.</param>
    public readonly record struct Page(HttpStatusCode Status, string? Html, bool IsRestricted = false, bool IsHiddenSection = false);

    /// <summary>Result of a name search. Id is null when they aren't listed, or when the search itself didn't work.</summary>
    /// <param name="Completed">The search really worked. Only then does "no match" mean anything.</param>
    public readonly record struct SearchResult(string? Id, bool Completed);

    private const string BaseUrl = "https://na.finalfantasyxiv.com";

    private readonly HttpClient http;

    public LodestoneClient(Configuration config, HttpMessageHandler? handler = null)
    {
        this.config = config;
        http = new HttpClient(handler ?? new HttpClientHandler())
        {
            BaseAddress = new Uri(BaseUrl),
            Timeout = TimeSpan.FromSeconds(20),
        };
        // Say who we are: the plugin's name and version, and where to find it.
        var version = typeof(LodestoneClient).Assembly.GetName().Version;
        http.DefaultRequestHeaders.UserAgent.ParseAdd(
            $"FriendListCleanup/{version} (+https://github.com/hearthwick/FriendListCleanup)");
    }

    /// <summary>
    /// Finds a character's Lodestone ID by exact name on their home world. Profiles that aren't public never show up here.
    /// </summary>
    public async Task<SearchResult> FindCharacterIdAsync(string name, string world, CancellationToken ct)
    {
        // First an exact-phrase search: the Lodestone treats a quoted name as a phrase (a short, common name in quotes gave
        // 5 results instead of 799). Then, just in case, the plain search, which matches partial names
        // 50 per page, so we read a few pages of it.
        // Without a world the Lodestone searches every world, which could match a stranger with the same name.
        if (name.Length == 0 || world.Length == 0)
            return new SearchResult(null, Completed: false);

        var phrase = await SearchAsync($"\"{name}\"", name, world, maxPages: 2, ct);
        if (phrase.Id is not null || !phrase.Completed)
            return phrase;
        return await SearchAsync(name, name, world, maxPages: 5, ct);
    }

    private async Task<SearchResult> SearchAsync(string query, string name, string world, int maxPages, CancellationToken ct)
    {
        for (var page = 1; page <= maxPages; page++)
        {
            var url = $"/lodestone/character/?q={Uri.EscapeDataString(query)}&worldname={Uri.EscapeDataString(world)}&page={page}";
            var html = (await GetAsync(url, ct)).Html;
            if (html is null)
                return new SearchResult(null, Completed: false);

            var entries = SearchEntryRegex().Matches(html)
                .Select(m => (Id: m.Groups["id"].Value, Name: WebUtility.HtmlDecode(m.Groups["name"].Value).Trim()))
                .ToList();

            var exact = entries.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
            if (exact.Id is not null)
            {
                if (page > 1 || query != name)
                    Plugin.Log.Information($"Found {name} (search: {query}, page {page}).");
                return new SearchResult(exact.Id, Completed: true);
            }

            // No results is only an answer if the Lodestone says so. Otherwise it's a maintenance page or a redesign.
            if (entries.Count == 0 && page == 1 && !html.Contains("class=\"parts__zero\""))
                return new SearchResult(null, Completed: false);

            if (entries.Count < 50) // last page of results
                break;
        }

        return new SearchResult(null, Completed: true);
    }

    /// <summary>Gets one of a character's pages ("" = profile, "class_job/", "mount/", "minion/", "achievement/").</summary>
    public Task<Page> GetPageAsync(string lodestoneId, string page, CancellationToken ct)
        => GetAsync($"/lodestone/character/{lodestoneId}/{page}", ct);

    // ---------- Polite, adaptive pacing ----------
    // Every request waits its turn. We start at the configured pause and slow down automatically
    // (doubling the pause) whenever the Lodestone pushes back, then ease back towards the configured
    // pause after a run of successful requests. The configured pause is never undercut.

    private readonly Configuration config;
    private int currentDelayMs;
    private int successStreak;
    private DateTime nextRequestUtc = DateTime.MinValue;

    /// <summary>The pause currently used between requests, for display.</summary>
    public int CurrentDelayMs => Math.Max(currentDelayMs, MinDelayMs);

    /// <summary>How long to wait before the second try when the Lodestone is busy or down.</summary>
    internal TimeSpan RetryWait { get; init; } = TimeSpan.FromSeconds(30);

    private int MinDelayMs => Math.Max(250, config.RequestDelayMs);

    private async Task WaitYourTurn(CancellationToken ct)
    {
        var wait = nextRequestUtc - DateTime.UtcNow;
        if (wait > TimeSpan.Zero)
            await Task.Delay(wait, ct);
        nextRequestUtc = DateTime.UtcNow.AddMilliseconds(CurrentDelayMs);
    }

    private void SlowDown()
    {
        currentDelayMs = Math.Min(Math.Max(CurrentDelayMs, 500) * 2, 8000);
        successStreak = 0;
        Plugin.Log.Warning($"Lodestone pushed back; pausing {currentDelayMs} ms between requests for now.");
    }

    private void Succeeded()
    {
        if (++successStreak >= 20 && currentDelayMs > MinDelayMs)
        {
            currentDelayMs = Math.Max(MinDelayMs, (int)(currentDelayMs * 0.8));
            successStreak = 0;
        }
    }

    /// <summary>
    /// One GET request, paced. If the Lodestone says "slow down" (HTTP 429), we slow down, wait 30 seconds and try once more.
    /// </summary>
    private async Task<Page> GetAsync(string url, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await WaitYourTurn(ct);
            using var response = await http.GetAsync(url, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
            {
                SlowDown();
                if (attempt == 0)
                {
                    await Task.Delay(RetryWait, ct);
                    continue;
                }
            }
            else
            {
                Succeeded();
            }

            if (response.IsSuccessStatusCode)
                return new Page(response.StatusCode, await response.Content.ReadAsStringAsync(ct));

            // "Forbidden" alone isn't proof of a private profile (a firewall can answer that too), so look at the page itself.
            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                return new Page(response.StatusCode, null,
                    IsRestricted: body.Contains("error__heading\">Access Restricted<"),
                    IsHiddenSection: body.Contains("frame__chara"));
            }

            return new Page(response.StatusCode, null);
        }

        return new Page(HttpStatusCode.TooManyRequests, null);
    }

    public void Dispose() => http.Dispose();

    // Search results: <a href="/lodestone/character/12345/" class="entry__link"> ... <p class="entry__name">Name</p>
    [GeneratedRegex("""href="/lodestone/character/(?<id>\d+)/"\s+class="entry__link".*?<p class="entry__name">(?<name>[^<]+)</p>""",
        RegexOptions.Singleline)]
    private static partial Regex SearchEntryRegex();


}
