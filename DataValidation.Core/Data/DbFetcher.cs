using System.Data.Common;

namespace DataValidation.Core.Data
{
    public static class DbFetcher
    {
        /// <summary>
        /// Executes a SQL query asynchronously and maps the result set into a keyed collection with duplicate tracking.
        /// </summary>
        /// <typeparam name="TKey">The type of the key used to identify each record.</typeparam>
        /// <typeparam name="T">The type of the mapped result object.</typeparam>
        /// <param name="connectionFactory">A factory function to create a new database connection.</param>
        /// <param name="sql">The SQL query to execute.</param>
        /// <param name="map">A function to map a data reader row to an object of type T.</param>
        /// <param name="keySelector">A function to extract the key from a mapped object.</param>
        /// <param name="parameters">Optional query parameters.</param>
        /// <param name="commandTimeoutSeconds">The command timeout in seconds.</param>
        /// <param name="ct">A cancellation token to observe while waiting for the task to complete.</param>
        /// <returns>A task representing the asynchronous operation, containing the fetch result with keyed rows and duplicates.</returns>
        public static async Task<FetchResult<TKey, T>> FetchAsync<TKey, T>(
            Func<DbConnection> connectionFactory,          // any engine: SQL Server, PostgreSQL...
            string sql,
            Func<DbDataReader, T> map,                     // how one row becomes a T
            Func<T, TKey> keySelector,                     // which field(s) form the key
            IReadOnlyDictionary<string, object?>? parameters = null,
            int commandTimeoutSeconds = 120,
            CancellationToken ct = default)
            where TKey : notnull
        {
            var result = new FetchResult<TKey, T>();

            await using var connection = connectionFactory();
            await connection.OpenAsync(ct);

            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = commandTimeoutSeconds;

            if (parameters is not null)
            {
                foreach (var (name, value) in parameters)
                {
                    var p = command.CreateParameter();
                    p.ParameterName = name;
                    p.Value = value ?? DBNull.Value;
                    command.Parameters.Add(p);
                }
            }

            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var record = map(reader);
                var key = keySelector(record);
                if (!result.Rows.TryAdd(key, record))
                    result.Duplicates.Add(record);         // don't silently overwrite
            }
            return result;
        }
    }
}
