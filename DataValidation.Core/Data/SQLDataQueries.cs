using System.Data.Common;
using static DataValidation.Core.Data.SqlModels;

namespace DataValidation.Core.Data
{
    public class SQLDataQueries
    {
        public static async Task<List<QueryRow>> QueryRowsAsync(
        Func<DbConnection> connectionFactory,
        SqlStep step,
        int commandTimeoutSeconds = 120,
        CancellationToken ct = default)
        {
            var rows = new List<QueryRow>();
            await using var connection = connectionFactory();
            await connection.OpenAsync(ct);
            await using var command = DbExecutor.CreateCommand(connection, null, step, commandTimeoutSeconds);
            await using var reader = await command.ExecuteReaderAsync(ct);

            var names = ColumnNames(reader);
            while (await reader.ReadAsync(ct))
            {
                var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < reader.FieldCount; i++)
                    values[names[i]] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                rows.Add(new QueryRow(values));
            }
            return rows;
        }

        /// <summary>For queries that must return exactly one row (like your 4a check).</summary>
        public static async Task<QueryRow> QuerySingleRowAsync(
            Func<DbConnection> connectionFactory,
            SqlStep step,
            int commandTimeoutSeconds = 120,
            CancellationToken ct = default)
        {
            var rows = await QueryRowsAsync(connectionFactory, step, commandTimeoutSeconds, ct);
            return rows.Count == 1
                ? rows[0]
                : throw new InvalidOperationException(
                      $"'{step.Description}' returned {rows.Count} rows; expected exactly 1.");
        }

        // Unnamed columns (SELECT COUNT(*) without AS) get "Column1"...; duplicates get a suffix.
        private static string[] ColumnNames(DbDataReader reader)
        {
            var names = new string[reader.FieldCount];
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < reader.FieldCount; i++)
            {
                var name = string.IsNullOrWhiteSpace(reader.GetName(i)) ? $"Column{i + 1}" : reader.GetName(i);
                var unique = name;
                for (var n = 2; !seen.Add(unique); n++) unique = $"{name}_{n}";
                names[i] = unique;
            }
            return names;
        }
    }
}
