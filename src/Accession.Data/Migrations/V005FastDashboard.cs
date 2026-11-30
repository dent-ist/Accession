using Accession.Data.Schema;
using Dapper;
using Microsoft.Data.Sqlite;

namespace Accession.Data.Migrations;

/// <summary>
/// Schema v5: a covering SHA-1 index and the files-per-year summary, so the Dashboard stays quick on millions of files.
/// Reads every file once (a minute or more on very large inventories).
/// </summary>
internal sealed class V005FastDashboard : IMigration
{
    public const string Script = "V005_FastDashboard.sql";

    public int ToVersion => 5;

    public void Apply(SqliteConnection connection, SqliteTransaction transaction) =>
        connection.Execute(InventorySchema.LoadScript(Script), transaction: transaction, commandTimeout: 0);
}
