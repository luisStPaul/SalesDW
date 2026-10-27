using DataValidation.Core.Data;
using System.Text.RegularExpressions;

namespace DataValidation.Core.SqlServer
{
    public static class SqlServerDdl
    {
        /// <summary>
        /// Creates a SQL step to drop a table if it exists.
        /// </summary>
        /// <param name="table">The name of the table to drop.</param>
        /// <returns>A SqlStep representing the DROP TABLE IF EXISTS command.</returns>
        public static SqlExecutor DropTableIfExists(string table) =>
        new($"Drop {table}", $"DROP TABLE IF EXISTS {Q(table)};");

        /// <summary>
        /// Creates a SQL step that copies all rows from a source table to a target table, optionally filtering rows
        /// with a WHERE clause.
        /// </summary>
        /// <param name="source">The name of the source table.</param>
        /// <param name="target">The name of the target table.</param>
        /// <param name="whereSql">An optional SQL WHERE clause to filter rows to copy.</param>
        /// <returns>A SqlStep representing the copy operation.</returns>
        public static SqlExecutor CopyTable(string source, string target, string? whereSql = null) =>
            new($"Copy {source} -> {target}",
                $"SELECT * INTO {Q(target)} FROM {Q(source)}" +
                (whereSql is null ? ";" : $" WHERE {whereSql};"));

        /// <summary>
        /// Creates a SQL step to add a new column to an existing table.
        /// </summary>
        /// <param name="table">The name of the table to modify.</param>
        /// <param name="column">The name of the column to add.</param>
        /// <param name="sqlType">The SQL data type of the new column.</param>
        /// <param name="notNull">true to add the column as NOT NULL; otherwise, false.</param>
        /// <param name="defaultSql">The default value expression for the new column, or null if none.</param>
        /// <returns>A SqlStep representing the ALTER TABLE statement.</returns>
        public static SqlExecutor AddColumn(string table, string column, string sqlType,
                                        bool notNull = false, string? defaultSql = null)
        {
            ValidateType(sqlType);
            var sql = $"ALTER TABLE {Q(table)} ADD {Q(column)} {sqlType}" +
                      (notNull ? " NOT NULL" : " NULL") +
                      (defaultSql is null ? "" : $" DEFAULT {defaultSql}") + ";";
            return new($"Add {column} to {table}", sql);
        }

        /// <summary>
        /// Creates a SQL step to drop a column from a specified table.
        /// </summary>
        /// <param name="table">The name of the table containing the column to drop.</param>
        /// <param name="column">The name of the column to be dropped.</param>
        /// <returns>A SqlStep representing the drop column operation.</returns>
        public static SqlExecutor DropColumn(string table, string column) =>
            new($"Drop {column} from {table}", $"ALTER TABLE {Q(table)} DROP COLUMN {Q(column)};");

        /// <summary>
        /// Creates a SQL step that truncates the specified table.
        /// </summary>
        /// <param name="table">The name of the table to truncate.</param>
        /// <returns>A SqlStep representing the truncate table operation.</returns>
        public static SqlExecutor Truncate(string table) =>
            new($"Truncate {table}", $"TRUNCATE TABLE {Q(table)};");

        // "dbo.Customers" -> "[dbo].[Customers]"
        public static string Q(string name) =>
            string.Join(".", name.Split('.').Select(p => "[" + p.Replace("]", "]]") + "]"));

        /// <summary>
        /// Validates that the specified SQL type string matches the expected format.
        /// </summary>
        /// <param name="sqlType">The SQL type string to validate.</param>
        /// <exception cref="ArgumentException">Thrown when the SQL type string does not match the expected format.</exception>
        private static void ValidateType(string sqlType)
        {
            if (!Regex.IsMatch(sqlType, @"^[A-Za-z0-9_]+(\(\s*(\d+|max)\s*(,\s*\d+\s*)?\))?$"))
                throw new ArgumentException($"Invalid SQL type: {sqlType}");
        }
    }
}
