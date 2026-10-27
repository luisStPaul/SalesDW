using System.Data.Common;
using static DataValidation.Core.Data.SqlExecutor;

namespace DataValidation.Core.Data
{
    public class DbExecutor
    {
        /// <summary>
        /// Executes a SQL step asynchronously using a provided database connection factory.
        /// </summary>
        /// <param name="connectionFactory">A function that creates and returns a new database connection.</param>
        /// <param name="step">The SQL step to execute.</param>
        /// <param name="commandTimeoutSeconds">The command timeout in seconds. Defaults to 120 seconds.</param>
        /// <param name="ct">A cancellation token to observe while waiting for the task to complete.</param>
        /// <returns>A task representing the asynchronous operation, containing the number of rows affected.</returns>
        public static async Task<int> ExecuteAsync(
        Func<DbConnection> connectionFactory, SqlStep step,
        int commandTimeoutSeconds = 120, CancellationToken ct = default)
        {
            await using var connection = connectionFactory();
            await connection.OpenAsync(ct);
            await using var command = CreateCommand(connection, null, step, commandTimeoutSeconds);
            return await command.ExecuteNonQueryAsync(ct);
        }

        /// <summary>
        /// Executes a sequence of SQL steps within a single transaction asynchronously.
        /// </summary>
        /// <param name="connectionFactory">A factory function that creates a new database connection.</param>
        /// <param name="steps">The collection of SQL steps to execute.</param>
        /// <param name="commandTimeoutSeconds">The command timeout in seconds. Defaults to 120.</param>
        /// <param name="ct">A cancellation token to observe while waiting for the task to complete.</param>
        /// <returns>A read-only list of results for each executed step.</returns>
        /// <exception cref="InvalidOperationException">Thrown when a step fails during execution.</exception>
        public static async Task<IReadOnlyList<StepResult>> ExecuteStepsAsync(
        Func<DbConnection> connectionFactory, IEnumerable<SqlStep> steps,
        int commandTimeoutSeconds = 120, CancellationToken ct = default)
        {
            var results = new List<StepResult>();
            await using var connection = connectionFactory();
            await connection.OpenAsync(ct);
            await using var tx = await connection.BeginTransactionAsync(ct);

            SqlStep? current = null;
            try
            {
                foreach (var step in steps)
                {
                    current = step;
                    await using var command = CreateCommand(connection, tx, step, commandTimeoutSeconds);
                    var rows = await command.ExecuteNonQueryAsync(ct);   // -1 for DDL statements
                    results.Add(new StepResult(step.Description, rows));
                }
                await tx.CommitAsync(ct);
                return results;
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(ct);
                throw new InvalidOperationException($"Step failed: '{current?.Description}'", ex);
            }
        }

        /// <summary>
        /// Creates and configures a DbCommand using the specified connection, transaction, SQL step, and command
        /// timeout.
        /// </summary>
        /// <param name="connection">The database connection to associate with the command.</param>
        /// <param name="tx">The transaction to associate with the command, or null if none.</param>
        /// <param name="step">The SQL step containing the command text and parameters.</param>
        /// <param name="timeoutSeconds">The command timeout in seconds.</param>
        /// <returns>A configured DbCommand instance.</returns>
        public static DbCommand CreateCommand(
            DbConnection connection, DbTransaction? tx, SqlStep step, int timeoutSeconds)
        {
            var command = connection.CreateCommand();
            command.CommandText = step.Sql;
            command.CommandTimeout = timeoutSeconds;
            command.Transaction = tx;
            if (step.Parameters is not null)
            {
                foreach (var (name, value) in step.Parameters)
                {
                    var p = command.CreateParameter();
                    p.ParameterName = name;
                    p.Value = value ?? DBNull.Value;
                    command.Parameters.Add(p);
                }
            }
            return command;
        }
    }
}
