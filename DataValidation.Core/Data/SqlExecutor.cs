using Microsoft.Data.SqlClient;
using System.Data;
using System.Data.Common;
using System.Globalization;
using static DataValidation.Core.Data.SqlModels;

namespace DataValidation.Core.Data
{
    public class SqlExecutor
    {
        private readonly Func<DbConnection> _connectionFactory;

        public SqlExecutor(Func<DbConnection> connectionFactory)
        {
            _connectionFactory = connectionFactory;
        }

        // Existing command execution (INSERT, UPDATE, DELETE)
        public async Task<StepResult> ExecuteAsync(SqlStep step, CancellationToken ct = default)
        {
            await using var conn = _connectionFactory();
            if (conn.State != ConnectionState.Open)
                await conn.OpenAsync(ct);

            await using var cmd = CreateCommand(conn, step);
            int affected = await cmd.ExecuteNonQueryAsync(ct);

            return new StepResult(step.Description, affected);
        }

        // New query execution (SELECT) returning typed rows
        public async Task<QueryResult<T>> QueryAsync<T>(
            SqlStep step,
            Func<DbDataReader, T> map,
            CancellationToken ct = default)
        {
            await using var conn = _connectionFactory();
            if (conn.State != ConnectionState.Open)
                await conn.OpenAsync(ct);

            await using var cmd = CreateCommand(conn, step);
            await using var reader = await cmd.ExecuteReaderAsync(ct);

            var results = new List<T>();
            while (await reader.ReadAsync(ct))
            {
                results.Add(map(reader));
            }

            return new QueryResult<T>(step.Description, results);
        }

        public static async Task<List<Dictionary<string, object?>>> QueryAsync(
            SqlConnection conn, string sql, IReadOnlyList<ColumnSpec> columns)
        {
            var rows = new List<Dictionary<string, object?>>();
            using var cmd = new SqlCommand(sql, conn);
            using var reader = await cmd.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in columns)
                {
                    int i = reader.GetOrdinal(c.Name);
                    row[c.Name] = reader.IsDBNull(i) ? null
                                : Convert.ChangeType(reader.GetValue(i), c.Type, CultureInfo.InvariantCulture);
                }
                rows.Add(row);
            }
            return rows;
        }

        // Optional: Fetch a single row (useful for reading "OriginalValue" before mutating)
        public async Task<T?> QuerySingleOrDefaultAsync<T>(
            SqlStep step,
            Func<DbDataReader, T> map,
            CancellationToken ct = default)
        {
            var result = await QueryAsync(step, map, ct);
            return result.Rows.FirstOrDefault();
        }

        private static DbCommand CreateCommand(DbConnection conn, SqlStep step)
        {
            var cmd = conn.CreateCommand();
            cmd.CommandText = step.Sql;

            if (step.Parameters is not null)
            {
                foreach (var (key, value) in step.Parameters)
                {
                    var param = cmd.CreateParameter();
                    param.ParameterName = key.StartsWith('@') ? key : $"@{key}";
                    param.Value = value ?? DBNull.Value;
                    cmd.Parameters.Add(param);
                }
            }

            return cmd;
        }

        public record ColumnSpec(string Name, Type Type);
    }
}

