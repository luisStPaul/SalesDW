namespace DataValidation.Core.Data
{
    public class SqlModels
    {
        /// <summary>
        /// Represents a SQL operation and its optional parameter values.
        /// </summary>
        /// <param name="Description">A human-readable description of the SQL operation.</param>
        /// <param name="Sql">The SQL statement to execute.</param>
        /// <param name="Parameters">The optional parameter values used by the SQL statement.</param>
        public sealed record SqlStep(
           string Description,
           string Sql,
           IReadOnlyDictionary<string, object?>? Parameters = null);

        /// <summary>
        /// Represents the result of executing a SQL step.
        /// </summary>
        /// <param name="Description">A human-readable description of the executed SQL operation.</param>
        /// <param name="RowsAffected">The number of rows affected by the SQL operation.</param>
        public sealed record StepResult(string Description, int RowsAffected);

        public sealed record QueryResult<T>(string Description, IReadOnlyList<T> Rows);
    }
}
