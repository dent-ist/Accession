using Accession.Core.Runtime;
using Accession.Data.Queries;
using Accession.Data.Repositories;
using Accession.Presentation.Services;
using Accession.Presentation.ViewModels.Dashboard;
using Accession.Tests.TestSupport;
using Dapper;
using Microsoft.Extensions.Logging.Abstractions;

namespace Accession.Tests.Queries;

/// <summary>
/// Duplicates read every hashed file (a minute or more on millions of files), so the last result of each media selection is
/// saved on this computer and shown when the inventory opens, also after the data changed (with a note); Refresh
/// recalculates.
/// </summary>
public sealed class DashboardCacheTests : IAsyncDisposable
{
    private static readonly Guid Inventory = Guid.Parse("7d3f2a8e-1b4c-4f5d-9e6a-0c1b2d3e4f5a");

    private readonly TestSession _test = new();
    private readonly DashboardQueries _queries = new(null, NullLogger<DashboardQueries>.Instance);
    private readonly DashboardCache _cache;
    private readonly long _m1;

    public DashboardCacheTests()
    {
        _cache = new DashboardCache(_test.Temp.Combine("cache"), NullLogger<DashboardCache>.Instance);
        using var scope = _test.Session.Database.Open();
        var media = new MediaRepository(scope);
        _m1 = media.Insert("M1", @"\M1\", _test.Time.GetUtcNow(), "u");
        var folder = ScanRows.AddFolder(scope, _m1, @"\M1\");
        ScanRows.AddFile(scope, _m1, folder, "a.txt", 10, sha1: new string('a', 40));
        ScanRows.AddFile(scope, _m1, folder, "b.txt", 10, sha1: new string('a', 40));
    }

    public ValueTask DisposeAsync()
    {
        _test.Dispose();
        return ValueTask.CompletedTask;
    }

    private static readonly DateTimeOffset Calculated = new(2026, 9, 27, 8, 30, 0, TimeSpan.Zero);

    private static SlowDashboard Sample(long unique) => new(
        new DuplicateSummary { HashedFiles = 100, UniqueFiles = unique, HashedBytes = 1_000, UniqueBytes = 600 },
        [new MediaDuplicates { MediaKey = 1, HashedFiles = 100, UniqueFiles = unique }]);

    private string Version() => DashboardCache.DataVersion(_test.Session.Database, _queries);

    [Fact]
    public void The_last_result_of_each_media_selection_comes_back_with_its_time_and_whether_it_is_current()
    {
        var version = Version();
        _cache.Put(Inventory, version, DashboardFilter.All, Sample(60), Calculated);
        _cache.Put(Inventory, version, new DashboardFilter([3, 1]), Sample(40), Calculated);

        var all = _cache.Get(Inventory, version, DashboardFilter.All)!;
        Assert.Equal((60L, Calculated, true), (all.Value.Duplicates.UniqueFiles, all.CalculatedAtUtc, all.IsCurrent));
        Assert.Equal(40, _cache.Get(Inventory, version, new DashboardFilter([1, 3]))!.Value.PerMedia[0].UniqueFiles); // order does not matter
        Assert.Null(_cache.Get(Inventory, version, new DashboardFilter([1])));
        Assert.Null(_cache.Get(Guid.NewGuid(), version, DashboardFilter.All));

        // The data changed: the saved results stay, marked as calculated before.
        var stale = _cache.Get(Inventory, "another version", new DashboardFilter([1, 3]))!;
        Assert.Equal((40L, false), (stale.Value.Duplicates.UniqueFiles, stale.IsCurrent));

        _cache.Put(Inventory, "another version", DashboardFilter.All, Sample(10), Calculated.AddHours(1)); // recalculated
        Assert.True(_cache.Get(Inventory, "another version", DashboardFilter.All)!.IsCurrent);
        Assert.Equal(10, _cache.Get(Inventory, "another version", DashboardFilter.All)!.Value.Duplicates.UniqueFiles);
        Assert.False(_cache.Get(Inventory, "another version", new DashboardFilter([1, 3]))!.IsCurrent);
    }

    [Fact]
    public void The_data_version_changes_when_scans_or_media_change_the_files()
    {
        var first = Version();
        Assert.Equal(first, Version()); // reading does not change it

        using (var scope = _test.Session.Database.Open())
        {
            scope.Connection.Execute("UPDATE Media SET HashedCount = 2, ScanCount = 1, LastScanCompletedUtc = '2026-09-28T10:00:00.0000000Z'");
        }

        var afterScan = Version();
        Assert.NotEqual(first, afterScan);

        using (var scope = _test.Session.Database.Open())
        {
            scope.Connection.Execute("UPDATE Media SET IsDeleted = 1");
        }

        Assert.NotEqual(afterScan, Version());
    }

    [Fact]
    public void A_damaged_cache_file_is_ignored_and_no_directory_means_no_cache()
    {
        var version = Version();
        _cache.Put(Inventory, version, DashboardFilter.All, Sample(60), Calculated);
        File.WriteAllText(Directory.GetFiles(_test.Temp.Combine("cache"))[0], "{ not json");

        Assert.Null(_cache.Get(Inventory, version, DashboardFilter.All));

        var none = new DashboardCache(null, NullLogger<DashboardCache>.Instance);
        none.Put(Inventory, version, DashboardFilter.All, Sample(60), Calculated);
        Assert.Null(none.Get(Inventory, version, DashboardFilter.All));
    }

    [Fact]
    public async Task The_dashboard_shows_saved_duplicates_says_when_they_are_older_and_Refresh_recalculates()
    {
        var host = new InventoryHost(new InlineUiDispatcher());
        host.Open(_test.Session);
        var settings = new TestSettings();
        var scans = new ScanHost(host, settings, new App(), TimeProvider.System, NullLoggerFactory.Instance, new NoDialogs(), new InlineUiDispatcher());
        var inventory = _test.Session.Config.InventoryGuid;
        DashboardViewModel Open() => new(host, scans, _queries, settings, new FileBrowserNavigator(), NullLogger<DashboardViewModel>.Instance,
            new InlineUiDispatcher(), _test.Time, _cache);

        // What an earlier open calculated and saved (here: made-up numbers, to show they are used).
        _cache.Put(inventory, Version(), DashboardFilter.All, Sample(60), Calculated);
        var vm = Open();
        await vm.LastLoad;
        Assert.Equal(("60", "40", string.Empty), (vm.UniqueFiles, vm.DuplicateFiles, vm.SavedNote));

        // A scan changed the data: the saved numbers are still shown at once, with when they were calculated.
        using (var scope = _test.Session.Database.Open())
        {
            scope.Connection.Execute("UPDATE Media SET ScanCount = 1, HashedCount = 2");
        }

        var again = Open();
        await again.LastLoad;
        Assert.Equal("60", again.UniqueFiles);
        Assert.Contains("Duplicates as calculated on", again.SavedNote, StringComparison.Ordinal);
        Assert.Contains("Refresh to recalculate", again.SavedNote, StringComparison.Ordinal);

        // Refresh recalculates (2 hashed files, 1 unique) and saves the result.
        await again.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(("1", string.Empty), (again.UniqueFiles, again.SavedNote));
        Assert.True(_cache.Get(inventory, Version(), DashboardFilter.All)!.IsCurrent);
        Assert.Equal(1, _cache.Get(inventory, Version(), DashboardFilter.All)!.Value.Duplicates.UniqueFiles);

        // Nothing saved for a selection: calculated right away.
        File.Delete(Directory.GetFiles(_test.Temp.Combine("cache"))[0]);
        var fresh = Open();
        await fresh.LastLoad;
        Assert.Equal("1", fresh.UniqueFiles);

        vm.Dispose();
        again.Dispose();
        fresh.Dispose();
        await scans.ShutdownAsync();
        host.Close();
    }

    private sealed class App : IAppInfo
    {
        public string Version => "0.1.0";
    }
}
