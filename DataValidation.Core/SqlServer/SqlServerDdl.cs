using DataValidation.Core.Data;
using Microsoft.Data.SqlClient;
using System.Text.RegularExpressions;
using static DataValidation.Core.Data.SqlModels;

namespace SalesDW.Generator
{
    public class SqlServerDdl
    {
        //
        /************************** Supporting types **************************************/
        public sealed record ColumnDef(
            string Name,
            string SqlType,              // e.g. "INT", "NVARCHAR(40)", "DECIMAL(12,2)", "DATETIME2(3)"
            bool Nullable = true,
            string? DefaultSql = null,   // raw SQL, e.g. "SYSUTCDATETIME()" - trusted input only
            bool Identity = false);

        public enum IfTableExists
        {
            Fail,   // plain CREATE: error if the table exists (safest default)
            Drop,   // DROP TABLE IF EXISTS, then CREATE
            Skip    // create only if missing; keep the existing table and its data
        }

        /************************** Step Methods *************************************/

        private static readonly string NL = Environment.NewLine;

        /// <summary>
        /// Creates a SQL step that generates a table with the specified columns and optional primary key.
        /// </summary>
        /// <param name="table">The name of the table to create.</param>
        /// <param name="columns">The column definitions for the table.</param>
        /// <param name="primaryKey">The optional column names that make up the table's primary key.</param>
        /// <param name="ifExists">Specifies how to handle an existing table.</param>
        /// <returns>A SQL step that creates the table.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="columns"/> is empty.</exception>
        public static SqlStep CreateTable(
            string table,
            IReadOnlyList<ColumnDef> columns,
            IReadOnlyList<string>? primaryKey = null,
            IfTableExists ifExists = IfTableExists.Fail)
        {
            if (columns.Count == 0)
                throw new ArgumentException("A table needs at least one column.", nameof(columns));

            var t = Q(table);

            var lines = columns.Select(c =>
            {
                ValidateType(c.SqlType);
                var line = $"    {Q(c.Name)} {c.SqlType}";
                if (c.Identity) line += " IDENTITY(1,1)";
                line += (c.Nullable && !c.Identity) ? " NULL" : " NOT NULL";   // identity is always NOT NULL
                if (c.DefaultSql is not null) line += $" DEFAULT {c.DefaultSql}";
                return line;
            }).ToList();

            if (primaryKey is { Count: > 0 })
            {
                var pkName = Q($"PK_{table.Split('.').Last()}");
                lines.Add($"    CONSTRAINT {pkName} PRIMARY KEY ({string.Join(", ", primaryKey.Select(Q))})");
            }

            var create = $"CREATE TABLE {t} ({NL}{string.Join("," + NL, lines)}{NL});";

            return new($"Create {table} ({ifExists})", Wrap(t, create, ifExists));
        }

        // Shared by CreateTable and CopyTable
        private static string Wrap(string quotedTable,
            string sql,
            IfTableExists ifExists) => ifExists switch
            {
                IfTableExists.Drop => $"DROP TABLE IF EXISTS {quotedTable};{NL}{sql}",
                IfTableExists.Skip => $"IF OBJECT_ID(N'{quotedTable.Replace("'", "''")}', N'U') IS NULL{NL}" +
                                      $"BEGIN{NL}{sql}{NL}END;",
                _ => sql
            };

        /// <summary>
        /// Creates a SQL step to drop a table if it exists.
        /// </summary>
        /// <param name="table">The name of the table to drop.</param>
        /// <returns>A SqlStep representing the DROP TABLE IF EXISTS command.</returns>
        public static SqlStep DropTableIfExists(string table) =>
            new($"Drop {table}", $"DROP TABLE IF EXISTS {Q(table)};");

        /// <summary>
        /// Creates a SQL step that copies all rows from a source table to a target table, optionally filtering rows
        /// with a WHERE clause.
        /// </summary>
        /// <param name="source">The name of the source table.</param>
        /// <param name="target">The name of the target table.</param>
        /// <param name="whereSql">An optional SQL WHERE clause to filter rows to copy.</param>
        /// <returns>A SqlStep representing the copy operation.</returns>
        public static SqlStep CopyTable(
            string source, string target,
            string? whereSql = null,
            IfTableExists ifExists = IfTableExists.Fail)
        {
            var copy = $"SELECT * INTO {Q(target)} FROM {Q(source)}" +
                       (whereSql is null ? ";" : $" WHERE {whereSql};");

            return new($"Copy {source} -> {target} ({ifExists})", Wrap(Q(target), copy, ifExists));
        }

        /// <summary>
        /// Creates a SQL step to add a new column to an existing table.
        /// </summary>
        /// <param name="table">The name of the table to modify.</param>
        /// <param name="column">The name of the column to add.</param>
        /// <param name="sqlType">The SQL data type of the new column.</param>
        /// <param name="notNull">true to add the column as NOT NULL; otherwise, false.</param>
        /// <param name="defaultSql">The default value expression for the new column, or null if none.</param>
        /// <returns>A SqlStep representing the ALTER TABLE statement.</returns>
        public static SqlStep AddColumn(string table,
            string column,
            string sqlType,
            bool notNull = false,
            string? defaultSql = null)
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
        public static SqlStep DropColumn(string table, string column) =>
            new($"Drop {column} from {table}", $"ALTER TABLE {Q(table)} DROP COLUMN {Q(column)};");

        /// <summary>
        /// Creates a SQL step that truncates the specified table.
        /// </summary>
        /// <param name="table">The name of the table to truncate.</param>
        /// <returns>A SqlStep representing the truncate table operation.</returns>
        public static SqlStep Truncate(string table) =>
            new($"Truncate {table}", $"TRUNCATE TABLE {Q(table)};");

        /************************** SQL Execution Methods *********************************/

        /// <summary>
        /// Ensures that the database specified by the connection string exists, creating it when necessary.
        /// </summary>
        /// <param name="connectionString">The connection string containing the target database name and server details.</param>
        /// <param name="timeoutSeconds">The command timeout, in seconds, for the database existence check and creation.</param>
        /// <returns>A task that represents the asynchronous database existence check and creation operation.</returns>
        public static async Task EnsureExistsAsync(string connectionString, int timeoutSeconds = 120)
        {
            var csb = new SqlConnectionStringBuilder(connectionString);
            var dbName = csb.InitialCatalog;
            csb.InitialCatalog = "master";

            var sql = $"IF DB_ID(@db) IS NULL CREATE DATABASE {SqlServerDdl.Q(dbName)};";

            await DbExecutor.ExecuteAsync(
                () => new SqlConnection(csb.ConnectionString),
                new SqlStep($"Ensure database {dbName}", sql,
                            new Dictionary<string, object?> { ["@db"] = dbName }),
                timeoutSeconds);
        }

        public static SqlStep EnsureSchema(string schema) =>
            new SqlStep(
                $"Ensure schema [{schema}] exists",
                EnsureSchemaSql,
                new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["@Schema"] = schema });

        public const string EnsureSchemaSql = """            
              IF SCHEMA_ID(@Schema) IS NULL
              BEGIN
                  DECLARE @sql nvarchar(300) = N'CREATE SCHEMA ' + QUOTENAME(@Schema) + N';';
                  EXEC sys.sp_executesql @sql;
              END            
            """;

        /************************* Database Management *********************************/

        /// <summary>
        /// Validates that the specified SQL type string matches the expected format.
        /// </summary>
        /// <param name="sqlType">The SQL type string to validate.</param>
        /// <exception cref="ArgumentException">Thrown when the SQL type string does not match the expected format.</exception>
        private static void ValidateType(string sqlType)
        {
            if (!Regex.IsMatch(sqlType, @"^[A-Za-z0-9_]+(\(\s*(\d+|max)\s*(,\s*\d+\s*)?\))?$",
                       RegexOptions.IgnoreCase))
                throw new ArgumentException($"Invalid SQL type: {sqlType}");
        }

        /// <summary>
        /// Quotes each part of a SQL Server identifier using square brackets:
        /// "dbo.Customers" -> "[dbo].[Customers]"
        /// </summary>
        /// <param name="name">The SQL Server identifier to quote, optionally containing dot-separated parts.</param>
        /// <returns>The identifier with each part enclosed in square brackets.</returns>
        public static string Q(string name) =>
            string.Join(".", name.Split('.').Select(p => "[" + p.Replace("]", "]]") + "]"));
    }
}
