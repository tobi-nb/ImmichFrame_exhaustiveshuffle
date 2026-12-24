using ImmichFrame.Core.Logic.Shuffle;
using Microsoft.Data.Sqlite;

namespace ImmichFrame.WebApi.Services;

/// <summary>
/// Stores the shown assets in a SQLite file in the config directory. When the file cannot be used, e.g.
/// because the directory is mounted read-only, the shuffle carries on in memory.
/// </summary>
public class SqliteShownAssetStore(string databasePath, ILogger<SqliteShownAssetStore> logger) : IShownAssetStore
{
    private readonly string _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString();
    private int _failureLogged;

    public async Task<IReadOnlyCollection<Guid>> LoadAsync(string scope)
    {
        var assetIds = new List<Guid>();
        await Try(async connection =>
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT AssetId FROM ShownAssets WHERE Scope = $scope";
            command.Parameters.AddWithValue("$scope", scope);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                assetIds.Add(reader.GetGuid(0));
            }
        });
        return assetIds;
    }

    public Task AddAsync(string scope, Guid assetId) =>
        Execute("INSERT OR IGNORE INTO ShownAssets (Scope, AssetId) VALUES ($scope, $id)", scope, [assetId]);

    public Task RemoveAsync(string scope, IReadOnlyCollection<Guid> assetIds) =>
        Execute("DELETE FROM ShownAssets WHERE Scope = $scope AND AssetId = $id", scope, assetIds);

    private Task Execute(string sql, string scope, IReadOnlyCollection<Guid> assetIds) => Try(async connection =>
    {
        await using var transaction = connection.BeginTransaction();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue("$scope", scope);
        var id = command.Parameters.Add("$id", SqliteType.Text);
        foreach (var assetId in assetIds)
        {
            id.Value = assetId.ToString();
            await command.ExecuteNonQueryAsync();
        }

        await transaction.CommitAsync();
    });

    private async Task Try(Func<SqliteConnection, Task> action)
    {
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText =
                    "CREATE TABLE IF NOT EXISTS ShownAssets (Scope TEXT NOT NULL, AssetId TEXT NOT NULL, PRIMARY KEY (Scope, AssetId)) WITHOUT ROWID";
                await command.ExecuteNonQueryAsync();
            }

            await action(connection);
        }
        catch (SqliteException ex)
        {
            if (Interlocked.Exchange(ref _failureLogged, 1) == 0)
            {
                logger.LogWarning(ex,
                    "Cannot use '{path}'. The shuffle still works, but may forget which images were already shown when ImmichFrame restarts. Make the config directory writable to fix this.",
                    databasePath);
            }
        }
    }
}
