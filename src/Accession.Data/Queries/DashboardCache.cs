using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging;

namespace Accession.Data.Queries;

/// <summary>The Dashboard sections that read every hashed file: duplicates, and duplicates per media.</summary>
public sealed record SlowDashboard(DuplicateSummary Duplicates, IReadOnlyList<MediaDuplicates> PerMedia);

/// <summary>Saved duplicates of one media selection: when they were calculated, and whether the data is still the same.</summary>
public sealed record SavedDashboard(SlowDashboard Value, DateTimeOffset CalculatedAtUtc, bool IsCurrent);

/// <summary>
/// Keeps the Dashboard's duplicates on this computer (one small JSON file per inventory in the user's local app data), so
/// opening a large inventory shows them at once instead of reading millions of files again. The last result of each media
/// selection is kept, also after scans changed the data: <see cref="SavedDashboard.IsCurrent"/> then is false and the
/// Dashboard says when it was calculated (Refresh recalculates). <see cref="DataVersion"/> changes when a scan, rescan,
/// retry or media deletion changes the files, and when the dashboard queries change.
/// </summary>
public sealed class DashboardCache
{
    /// <summary>Bump when <see cref="SlowDashboard"/> or its meaning changes: older files are ignored.</summary>
    public const int FormatVersion = 2;

    /// <summary>Media selections kept per inventory (the least recently saved go first).</summary>
    public const int MaxEntries = 50;

    private static readonly Lock Gate = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string? _directory;
    private readonly ILogger<DashboardCache> _logger;

    /// <param name="directory">Where the cache files go; null disables the cache.</param>
    public DashboardCache(string? directory, ILogger<DashboardCache> logger)
    {
        _directory = directory;
        _logger = logger;
    }

    /// <summary>
    /// A fingerprint of everything the slow sections depend on, read from the small Media and ScanLog tables (no pass over
    /// the files): each media's status, scan count, file, hash and byte totals, the latest scan, and the query texts.
    /// </summary>
    public static string DataVersion(InventoryDatabase database, DashboardQueries queries)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(queries);
        using var scope = database.Open();
        var text = new StringBuilder();
        foreach (var row in scope.Connection.Query(
                     """
                     SELECT MediaKey, Status, IsDeleted, ScanCount, LastScanCompletedUtc, FileCount, HashedCount, TotalBytes, ErrorCount
                     FROM Media ORDER BY MediaKey
                     """))
        {
            var fields = (IDictionary<string, object?>)row;
            text.AppendJoin('|', fields.Values.Select(v => Convert.ToString(v, CultureInfo.InvariantCulture))).Append('\n');
        }

        var scans = scope.Connection.QuerySingle("SELECT COUNT(*) AS Scans, MAX(ScanId) AS LastScan, MAX(EndedAtUtc) AS LastEnded FROM ScanLog");
        text.AppendJoin('|', ((IDictionary<string, object?>)scans).Values.Select(v => Convert.ToString(v, CultureInfo.InvariantCulture))).Append('\n');
        foreach (var name in new[] { "Duplicates", "DuplicatesByMedia" })
        {
            text.Append(queries.Runner.LoadSql(name)).Append('\n');
        }

        return Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>The last result saved for this inventory and media selection (of any data version); null when there is none.</summary>
    public SavedDashboard? Get(Guid inventory, string dataVersion, DashboardFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (Load(inventory) is not { FormatVersion: FormatVersion } file || file.Entries.LastOrDefault(e => e.Filter == Key(filter)) is not { } entry)
        {
            return null;
        }

        return new SavedDashboard(entry.Value, entry.CalculatedAtUtc, entry.DataVersion == dataVersion);
    }

    /// <summary>Saves the result of a media selection, replacing its previous one.</summary>
    public void Put(Guid inventory, string dataVersion, DashboardFilter filter, SlowDashboard value, DateTimeOffset calculatedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(value);
        if (_directory is null)
        {
            return;
        }

        lock (Gate)
        {
            var file = Load(inventory);
            var entries = file is { FormatVersion: FormatVersion } ? file.Entries : [];
            var key = Key(filter);
            entries = [.. entries.Where(e => e.Filter != key).TakeLast(MaxEntries - 1), new CacheEntry(key, dataVersion, calculatedAtUtc, value)];
            Save(inventory, new CacheFile(FormatVersion, entries));
        }
    }

    /// <summary>"all" or the selected media keys in order, e.g. "1,4,9".</summary>
    internal static string Key(DashboardFilter filter) =>
        filter.MediaKeys is null ? "all" : string.Join(',', filter.MediaKeys.Order().Select(k => k.ToString(CultureInfo.InvariantCulture)));

    private string? PathOf(Guid inventory) => _directory is null ? null : Path.Combine(_directory, inventory.ToString("N") + ".json");

    private CacheFile? Load(Guid inventory)
    {
        if (PathOf(inventory) is not { } path || !File.Exists(path))
        {
            return null;
        }

        try
        {
            lock (Gate)
            {
                return JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(path), Json);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(ex, "Ignoring the dashboard cache {Path}", path);
            return null;
        }
    }

    private void Save(Guid inventory, CacheFile file)
    {
        var path = PathOf(inventory)!;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var partial = path + ".partial";
            File.WriteAllText(partial, JsonSerializer.Serialize(file, Json));
            File.Move(partial, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not save the dashboard cache {Path}", path);
        }
    }

    private sealed record CacheFile(int FormatVersion, IReadOnlyList<CacheEntry> Entries);

    private sealed record CacheEntry(string Filter, string DataVersion, DateTimeOffset CalculatedAtUtc, SlowDashboard Value);
}
