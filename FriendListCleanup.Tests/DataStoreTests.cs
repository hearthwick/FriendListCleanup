using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FriendListCleanup.Storage;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace FriendListCleanup.Tests;

public sealed class DataStoreTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("flc-tests-").FullName;
    private byte[]? dalamudCopy;
    private Exception? writeError;

    private string DataFile => Path.Combine(folder, "FriendListCleanup.json");
    private string BackupFolder => Path.Combine(folder, "backups");
    private string[] Backups(string pattern) => Directory.Exists(BackupFolder) ? Directory.GetFiles(BackupFolder, pattern) : [];

    public void Dispose() => Directory.Delete(folder, true);

    private DataStore NewStore() => new(DataFile, BackupFolder, () => dalamudCopy, Write, (_, _) => { });

    /// <summary>Saves with the same JSON settings as Dalamud, to the file and to Dalamud's second copy.</summary>
    private void Write(Configuration config)
    {
        if (writeError is not null)
            throw writeError;

        var json = JsonConvert.SerializeObject(config, Formatting.Indented, new JsonSerializerSettings
        {
            TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
            TypeNameHandling = TypeNameHandling.Objects,
        });
        File.WriteAllText(DataFile, json);
        dalamudCopy = Encoding.UTF8.GetBytes(json);
    }

    private static string Sample(int version) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", $"v{version}.json"));

    /// <summary>The JSON without type names, which contain the assembly name (different in these tests).</summary>
    private static JToken Comparable(string json)
    {
        using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None };
        var token = JToken.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        foreach (var type in token.SelectTokens("$..['$type']").ToList())
            type.Parent!.Remove();
        return token;
    }

    public static IEnumerable<object[]> AllVersions => Enumerable.Range(1, Configuration.CurrentVersion).Select(v => new object[] { v });

    /// <summary>Fails when CurrentVersion goes up without a sample file for the new version.</summary>
    [Theory, MemberData(nameof(AllVersions))]
    public void Every_version_loads_with_all_friends_and_settings(int version)
    {
        File.WriteAllText(DataFile, Sample(version));

        var store = NewStore();
        var config = store.Load();

        Assert.False(store.SavingBlocked);
        Assert.Null(store.Notice);
        Assert.Equal(Configuration.CurrentVersion, config.Version);
        Assert.Equal(3, config.Records.Count);
        Assert.True(config.Records[1].Starred);
        Assert.Equal(400, config.InactiveAfterDays);
        Assert.False(config.ShowServerBarWarning);
        Assert.Equal("aaaa1111", config.Records[1].Fingerprint["Gear"]);
        Assert.Equal("Test Zone", config.Records[3].LastSeenZone);
        Assert.Equal(2, config.Records[1].ScanVersion);
        Assert.Equal(0, config.Records[2].ScanVersion);
        Assert.Equal(500, config.RequestDelayMs);
    }

    [Fact]
    public void Upgrading_to_v5_looks_again_for_friends_who_were_not_found()
    {
        var json = JObject.Parse(Sample(4));
        json["Records"]!["2"]!["ScanVersion"] = 2;
        File.WriteAllText(DataFile, json.ToString());

        var config = NewStore().Load();

        Assert.Equal(0, config.Records[2].ScanVersion);
        Assert.False(config.Records[2].NotPublic); // not guessed: the next scan decides
        Assert.Equal(2, config.Records[1].ScanVersion);
    }

    [Theory, MemberData(nameof(AllVersions))]
    public void The_original_file_is_backed_up_before_anything_changes(int version)
    {
        File.WriteAllText(DataFile, Sample(version));

        NewStore().Load();

        var backup = Assert.Single(Backups(version < Configuration.CurrentVersion ? $"before-upgrade_v{version}-*.json" : "daily_*.json"));
        Assert.Equal(Sample(version), File.ReadAllText(backup));
        Assert.Equal(Configuration.CurrentVersion, (int)Comparable(File.ReadAllText(DataFile))["Version"]!);
    }

    [Fact]
    public void Loading_and_saving_changes_nothing()
    {
        File.WriteAllText(DataFile, Sample(Configuration.CurrentVersion));

        NewStore().Load().Save();

        Assert.True(JToken.DeepEquals(Comparable(Sample(Configuration.CurrentVersion)), Comparable(File.ReadAllText(DataFile))));
    }

    [Fact]
    public void Fields_this_version_does_not_know_are_kept()
    {
        var json = JObject.Parse(Sample(Configuration.CurrentVersion));
        json["FutureSetting"] = new JObject { ["When"] = "2027-01-01T00:00:00+02:00" };
        json["Records"]!["1"]!["FutureNote"] = "keep me";
        File.WriteAllText(DataFile, json.ToString());

        NewStore().Load().Save();

        var saved = Comparable(File.ReadAllText(DataFile));
        Assert.Equal("keep me", (string?)saved["Records"]!["1"]!["FutureNote"]);
        Assert.Equal("2027-01-01T00:00:00+02:00", (string?)saved["FutureSetting"]!["When"]);
    }

    [Fact]
    public void A_file_from_a_newer_version_is_never_written_to()
    {
        var json = JObject.Parse(Sample(Configuration.CurrentVersion));
        json["Version"] = Configuration.CurrentVersion + 1;
        json["InactiveAfterDays"] = "a different type now";
        File.WriteAllText(DataFile, json.ToString());

        var store = NewStore();
        store.Load().Save();

        Assert.True(store.SavingBlocked);
        Assert.NotNull(store.Notice);
        Assert.Equal(json.ToString(), File.ReadAllText(DataFile));
    }

    public static IEnumerable<object[]> DamagedFiles()
    {
        var good = Sample(Configuration.CurrentVersion);
        yield return ["empty", ""];
        yield return ["all zero bytes (typical after a power cut)", new string('\0', 4096)];
        yield return ["half-written", good[..(good.Length / 2)]];
        yield return ["null", "null"];
        yield return ["no version", "{}"];
        yield return ["no records", $$"""{"Version": {{Configuration.CurrentVersion}}, "Records": null}"""];
        yield return ["not JSON", "<html></html>"];
    }

    [Theory, MemberData(nameof(DamagedFiles))]
    public void A_damaged_file_is_restored_from_the_last_save(string kind, string contents)
    {
        dalamudCopy = Encoding.UTF8.GetBytes(Sample(Configuration.CurrentVersion));
        AssertRestored(kind, contents);
    }

    [Theory, MemberData(nameof(DamagedFiles))]
    public void A_damaged_file_is_restored_from_our_backup_when_Dalamuds_copy_is_bad_too(string kind, string contents)
    {
        File.WriteAllText(DataFile, Sample(Configuration.CurrentVersion));
        NewStore().Load();
        dalamudCopy = Encoding.UTF8.GetBytes(contents);
        AssertRestored(kind, contents);
    }

    private void AssertRestored(string kind, string contents)
    {
        File.WriteAllText(DataFile, contents);

        var store = NewStore();
        var config = store.Load();

        Assert.True(config.Records.Count == 3, kind);
        Assert.NotNull(store.Notice);
        Assert.False(store.SavingBlocked);
        Assert.Equal(contents, File.ReadAllText(Assert.Single(Backups("damaged_*.json"))));
        Assert.Equal(3, NewStore().Load().Records.Count); // a good file is back in place
    }

    [Fact]
    public void A_damaged_file_with_no_copies_is_kept_and_reported()
    {
        File.WriteAllText(DataFile, "{ \"Version\": 4, \"Rec");

        var store = NewStore();

        Assert.Empty(store.Load().Records);
        Assert.NotNull(store.Notice);
        Assert.Single(Backups("damaged_*.json"));
    }

    [Fact]
    public void A_missing_file_is_restored_from_a_backup()
    {
        File.WriteAllText(DataFile, Sample(Configuration.CurrentVersion));
        NewStore().Load();
        File.Delete(DataFile);

        Assert.Equal(3, NewStore().Load().Records.Count);
    }

    [Fact]
    public void A_new_install_or_a_reset_starts_fresh_without_a_warning()
    {
        // Resetting in Dalamud deletes the file and our folder, but not Dalamud's own copy. That copy shouldn't undo a reset.
        dalamudCopy = Encoding.UTF8.GetBytes(Sample(Configuration.CurrentVersion));

        var store = NewStore();

        Assert.Empty(store.Load().Records);
        Assert.Null(store.Notice);
        Assert.False(store.SavingBlocked);
    }

    [Fact]
    public void Nothing_is_saved_when_the_backup_before_an_upgrade_fails()
    {
        File.WriteAllText(DataFile, Sample(1));
        File.WriteAllText(BackupFolder, "a file where the folder should be");

        var store = NewStore();
        var config = store.Load();
        config.Save();

        Assert.Equal(3, config.Records.Count);
        Assert.True(store.SavingBlocked);
        Assert.Equal(Sample(1), File.ReadAllText(DataFile));
    }

    [Fact]
    public void A_locked_file_is_left_alone()
    {
        File.WriteAllText(DataFile, Sample(1));
        dalamudCopy = Encoding.UTF8.GetBytes(Sample(1));

        var store = NewStore();
        using (new FileStream(DataFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(3, store.Load().Records.Count);

        Assert.True(store.SavingBlocked);
        Assert.Equal(Sample(1), File.ReadAllText(DataFile));
    }

    [Fact]
    public void Only_daily_backups_are_cleaned_up()
    {
        Directory.CreateDirectory(BackupFolder);
        for (var day = 1; day <= 15; day++)
            File.WriteAllText(Path.Combine(BackupFolder, $"daily_2026-01-{day:00}.json"), Sample(4));
        File.WriteAllText(Path.Combine(BackupFolder, "before-upgrade_v1-to-v2_2020-01-01.json"), Sample(1));
        File.WriteAllText(Path.Combine(BackupFolder, "damaged_2020-01-01.json"), "?");
        File.WriteAllText(DataFile, Sample(Configuration.CurrentVersion));

        NewStore().Load();
        NewStore().Load(); // the same day again: no extra copy

        Assert.Equal(DataStore.DailyBackupsToKeep, Backups("daily_*.json").Length);
        Assert.DoesNotContain(Backups("daily_*.json"), f => f.EndsWith("01-06.json"));
        Assert.Single(Backups("before-upgrade_*.json"));
        Assert.Single(Backups("damaged_*.json"));
    }

    [Fact]
    public void A_failed_save_is_reported_and_retried()
    {
        File.WriteAllText(DataFile, Sample(Configuration.CurrentVersion));
        var store = NewStore();
        var config = store.Load();

        writeError = new IOException("disk full");
        config.Save();
        Assert.NotNull(store.Notice);

        writeError = null;
        config.Save();
        Assert.Null(store.Notice);
    }

    [Fact]
    public void Nothing_is_saved_after_closing()
    {
        File.WriteAllText(DataFile, Sample(Configuration.CurrentVersion));
        var store = NewStore();
        var config = store.Load();
        store.Close();
        config.Records.Clear();
        config.Save();

        Assert.Equal(3, NewStore().Load().Records.Count);
    }
}
