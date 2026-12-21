using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FriendListCleanup.Storage;

/// <summary>
/// Loads and saves the plugin's data file, and makes sure an update, a damaged file or a downgrade never wipes it.
/// Knows nothing about the game or Dalamud, so the tests can run it on ordinary files.
///
///   - Before an upgrade changes anything, the original file is copied to the backups folder. Those copies are never deleted.
///   - On the first load of each day, the file is copied too. The newest <see cref="DailyBackupsToKeep"/> of those are kept.
///   - A damaged file is copied aside, then the newest good copy is loaded instead of starting over with nothing.
///   - A file from a newer version of the plugin is never written to, because saving would drop what this version doesn't know.
///   - If we can't make a safety copy first, we don't save.
/// </summary>
public sealed class DataStore
{
    public const int DailyBackupsToKeep = 10;

    private readonly string dataFile;
    private readonly string backupFolder;
    private readonly Func<byte[]?> readDalamudCopy;
    private readonly Action<Configuration> write;
    private readonly Action<Exception?, string> log;

    private string? loadNotice;
    private bool saveFailed;
    private bool closed;

    /// <param name="dataFile">The file Dalamud saves our configuration in.</param>
    /// <param name="backupFolder">Where our copies go. Created when first needed.</param>
    /// <param name="readDalamudCopy">Reads the copy of the last save that Dalamud keeps in its own database, or null.</param>
    /// <param name="write">Does the actual save (Dalamud's own, which replaces the file in one step).</param>
    /// <param name="log">Writes a warning to the log.</param>
    public DataStore(string dataFile, string backupFolder, Func<byte[]?> readDalamudCopy, Action<Configuration> write, Action<Exception?, string> log)
    {
        this.dataFile = dataFile;
        this.backupFolder = backupFolder;
        this.readDalamudCopy = readDalamudCopy;
        this.write = write;
        this.log = log;
    }

    /// <summary>True when saving is off for this session, to protect a file we shouldn't overwrite.</summary>
    public bool SavingBlocked { get; private set; }

    /// <summary>Something the player should know about their saved data, or null when all is well.</summary>
    public string? Notice => saveFailed
        ? "Your latest changes couldn't be saved. The plugin will keep trying; see /xllog for the reason."
        : loadNotice;

    public Configuration Load()
    {
        var config = LoadFile();
        config.Store = this;
        return config;
    }

    public void Save(Configuration config)
    {
        if (SavingBlocked || closed)
            return;

        try
        {
            write(config);
            saveFailed = false;
        }
        catch (Exception ex)
        {
            // Dalamud replaces the file in one step, so a failed save leaves the previous one in place.
            saveFailed = true;
            log(ex, "Couldn't save. The previous save is still in place.");
        }
    }

    /// <summary>
    /// Ignores any save after this. Without it, a scan that stops late could save over the file after an updated
    /// copy of the plugin has already loaded it.
    /// </summary>
    public void Close() => closed = true;

    private Configuration LoadFile()
    {
        if (!File.Exists(dataFile))
        {
            // No file and no backups: a new install, or the player reset the plugin (Dalamud deletes both).
            if (BackupsNewestFirst().Length == 0)
                return new Configuration();

            return Recover("Your saved data file was missing");
        }

        byte[] bytes;
        try
        {
            bytes = ReadPatiently(dataFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file may be perfectly fine but locked by something else, so leave it alone.
            log(ex, "Couldn't read the data file. Saving is off for this session.");
            Block("Your saved data file couldn't be opened, so nothing will be saved this session. Restart the game to try again.");
            return Recover("Your saved data file couldn't be opened");
        }

        if (ReadVersion(bytes) is { } version)
        {
            if (version > Configuration.CurrentVersion)
                return LoadNewer(bytes, version);
            if (Parse(bytes) is { } config)
                return BringUpToDate(config, bytes, version);
        }

        log(null, "The data file is damaged. Looking for a good copy.");
        if (!TryBackUp($"damaged_{Timestamp()}.json", bytes))
            Block("Your saved data file is damaged and couldn't be copied, so nothing will be saved this session.");
        return Recover("Your saved data file was damaged");
    }

    private Configuration Recover(string problem)
    {
        var config = FindGoodCopy(problem);
        Save(config); // put a good file back straight away (does nothing when saving is blocked)
        return config;
    }

    /// <summary>Loads the newest good copy: Dalamud's own first (it's as new as the last save), then our backups.</summary>
    private Configuration FindGoodCopy(string problem)
    {
        byte[]? dalamudCopy = null;
        try
        {
            dalamudCopy = readDalamudCopy();
        }
        catch (Exception ex)
        {
            log(ex, "Couldn't read Dalamud's copy of the data.");
        }

        if (dalamudCopy is not null && TryUse(dalamudCopy) is { } latest)
        {
            loadNotice ??= $"{problem}, so the last save was restored from Dalamud's copy.";
            return latest;
        }

        foreach (var file in BackupsNewestFirst())
        {
            try
            {
                if (TryUse(File.ReadAllBytes(file.FullName)) is not { } config)
                    continue;
                loadNotice ??= $"{problem}, so a backup from {file.LastWriteTime:MMM d, h:mm tt} was restored.";
                return config;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log(ex, $"Couldn't read the backup {file.Name}.");
            }
        }

        loadNotice ??= $"{problem} and there was no good copy to restore, so the plugin is starting fresh. Anything left of the old file is in {backupFolder}.";
        return new Configuration();

        Configuration? TryUse(byte[] bytes)
        {
            if (ReadVersion(bytes) is not { } version)
                return null;
            if (version > Configuration.CurrentVersion)
                return LoadNewer(bytes, version);
            return Parse(bytes) is { } config ? BringUpToDate(config, bytes, version) : null;
        }
    }

    private Configuration LoadNewer(byte[] bytes, int version)
    {
        log(null, $"The data was saved by a newer version of the plugin (data version {version}, this one knows {Configuration.CurrentVersion}). Saving is off.");
        Block("Your data was saved by a newer version of this plugin. To protect it, nothing will be saved until you update the plugin.");
        return Parse(bytes) ?? new Configuration();
    }

    /// <summary>Makes the safety copy, then runs the upgrade steps if the data is from an older version.</summary>
    private Configuration BringUpToDate(Configuration config, byte[] original, int version)
    {
        if (version == Configuration.CurrentVersion)
        {
            var today = $"daily_{DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.json";
            if (!File.Exists(Path.Combine(backupFolder, today)) && TryBackUp(today, original))
                DeleteOldDailyBackups();
            return config;
        }

        if (!TryBackUp($"before-upgrade_v{version}-to-v{Configuration.CurrentVersion}_{Timestamp()}.json", original))
            Block("Your data couldn't be backed up before an upgrade, so nothing will be saved this session. Is the disk full?");

        try
        {
            config.Upgrade();
        }
        catch (Exception ex)
        {
            // Don't keep a half-upgraded copy. The file still holds the original.
            log(ex, $"Upgrading the data from version {version} failed. Saving is off.");
            Block("Your data couldn't be upgraded for this version of the plugin. It's safe, but nothing will be saved until this is fixed.");
            return Parse(original)!;
        }

        Save(config);
        return config;
    }

    private void Block(string reason)
    {
        SavingBlocked = true;
        loadNotice = reason;
    }

    /// <summary>The data version in the file, or null if it isn't one of our files or is damaged.</summary>
    private static int? ReadVersion(byte[] bytes)
    {
        try
        {
            // Every file we save has a version. Without one, it's not something we can trust.
            return JObject.Parse(Decode(bytes))[nameof(Configuration.Version)] is { Type: JTokenType.Integer } v ? (int)v : null;
        }
        catch (Exception ex) when (ex is JsonException or OverflowException)
        {
            return null;
        }
    }

    private static Configuration? Parse(byte[] bytes)
    {
        try
        {
            var config = JsonConvert.DeserializeObject<Configuration>(Decode(bytes), new JsonSerializerSettings
            {
                // Dates in fields we don't know stay exactly as they were written.
                DateParseHandling = DateParseHandling.None,
            });

            return config?.Records is null || config.Records.Values.Any(r => r is null) ? null : config;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Decode(byte[] bytes) => Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');

    /// <summary>Another program (a virus scanner, a sync tool) can hold a file for a moment, so try a few times.</summary>
    private static byte[] ReadPatiently(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return File.ReadAllBytes(path);
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(100);
            }
        }
    }

    private FileInfo[] BackupsNewestFirst()
    {
        var folder = new DirectoryInfo(backupFolder);
        return !folder.Exists
            ? []
            : folder.GetFiles("*.json")
                .Where(f => !f.Name.StartsWith("damaged_", StringComparison.Ordinal))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToArray();
    }

    private bool TryBackUp(string name, byte[] bytes)
    {
        try
        {
            Directory.CreateDirectory(backupFolder);
            var path = Path.Combine(backupFolder, name);

            // Written under a temporary name first, so a crash can't leave half a backup that looks complete.
            var temp = path + ".tmp";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log(ex, $"Couldn't write the backup {name}.");
            return false;
        }
    }

    private void DeleteOldDailyBackups()
    {
        // The date is in the name, so sorting by name sorts by day.
        var old = new DirectoryInfo(backupFolder).GetFiles("daily_*.json")
            .OrderByDescending(f => f.Name, StringComparer.Ordinal)
            .Skip(DailyBackupsToKeep);

        foreach (var file in old)
        {
            try
            {
                file.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log(ex, $"Couldn't delete the old backup {file.Name}.");
            }
        }
    }

    private static string Timestamp() => DateTime.Now.ToString("yyyy-MM-dd_HHmmss-fff", CultureInfo.InvariantCulture);
}
