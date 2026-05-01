using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace VideoHoverPreview.Storage;

public enum PreviewStatus
{
    Pending = 0,
    Ready = 1,
    Failed = 2
}

public record PreviewRecord(
    string ItemId,
    PreviewStatus Status,
    int FrameCount,
    string? GeneratedAt,
    string? ErrorMsg
);

public class DatabaseManager : IDisposable
{
    private readonly string _dbPath;
    private SqliteConnection? _connection;

    public DatabaseManager(string storagePath)
    {
        _dbPath = Path.Combine(storagePath, "plugin.db");
    }

    public async Task InitializeAsync()
    {
        var dir = Path.GetDirectoryName(_dbPath)!;
        Directory.CreateDirectory(dir);
        _connection = new SqliteConnection($"Data Source={_dbPath}");
        await _connection.OpenAsync();
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS ItemPreview (
                ItemId      TEXT PRIMARY KEY,
                Status      INTEGER NOT NULL DEFAULT 0,
                FrameCount  INTEGER,
                GeneratedAt TEXT,
                ErrorMsg    TEXT
            )
            """;
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task UpsertStatusAsync(string itemId, PreviewStatus status,
        int frameCount = 0, string? errorMsg = null)
    {
        var generatedAt = status == PreviewStatus.Ready
            ? DateTime.UtcNow.ToString("o") : (string?)null;
        using var cmd = _connection!.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ItemPreview (ItemId, Status, FrameCount, GeneratedAt, ErrorMsg)
            VALUES (@id, @status, @count, @gen, @err)
            ON CONFLICT(ItemId) DO UPDATE SET
                Status = @status, FrameCount = @count,
                GeneratedAt = @gen, ErrorMsg = @err
            """;
        cmd.Parameters.AddWithValue("@id", itemId);
        cmd.Parameters.AddWithValue("@status", (int)status);
        cmd.Parameters.AddWithValue("@count", frameCount);
        cmd.Parameters.AddWithValue("@gen", generatedAt ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@err", errorMsg ?? (object)DBNull.Value);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<PreviewRecord?> GetRecordAsync(string itemId)
    {
        using var cmd = _connection!.CreateCommand();
        cmd.CommandText = "SELECT Status, FrameCount, GeneratedAt, ErrorMsg FROM ItemPreview WHERE ItemId = @id";
        cmd.Parameters.AddWithValue("@id", itemId);
        using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return null;
        return new PreviewRecord(
            itemId,
            (PreviewStatus)reader.GetInt32(0),
            reader.IsDBNull(1) ? 0 : reader.GetInt32(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3)
        );
    }

    public async Task<List<string>> GetPendingOrFailedItemIdsAsync()
    {
        var ids = new List<string>();
        using var cmd = _connection!.CreateCommand();
        cmd.CommandText = "SELECT ItemId FROM ItemPreview WHERE Status IN (0, 2)";
        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) ids.Add(reader.GetString(0));
        return ids;
    }

    public void Dispose() => _connection?.Dispose();
}
