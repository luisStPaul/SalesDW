using static DataValidation.Core.Data.SqlModels;

namespace SalesDW.Generator
{
    public static class NorthwindDataHelpers
    {


        /// <summary>
        /// Creates a SQL step that backfills each customer's timestamp with a randomly offset date before their first order, or a fallback date when no order exists.
        /// </summary>
        /// <param name="table">The customer table to update.</param>
        /// <param name="column">The customer timestamp column to backfill.</param>
        /// <param name="ordersTable">The orders table used to determine each customer's first order date.</param>
        /// <param name="maxSecondsBefore">The maximum number of seconds before the first order date to assign.</param>
        /// <param name="fallbackDate">The date to use for customers without an order.</param>
        /// <returns>A SQL step that performs the customer timestamp backfill.</returns>
        public static SqlStep CustomersBackfillCreatedAt(
            string table,
            string column,
            string ordersTable,
            int maxSecondsBefore,
            DateTime fallbackDate)
        {
            var t = SqlServerDdl.Q(table);
            var c = SqlServerDdl.Q(column);
            var o = SqlServerDdl.Q(ordersTable);

            var sql = $@"
                UPDATE b
                SET b.{c} = DATEADD(SECOND,
                                    -(1 + ABS(CAST(CHECKSUM(NEWID()) AS BIGINT)) % @maxSeconds),
                                    COALESCE(f.FirstOrderDate, @fallback))
                FROM {t} b
                LEFT JOIN (SELECT CustomerID, MIN(OrderDate) AS FirstOrderDate
                           FROM {o} GROUP BY CustomerID) f
                       ON f.CustomerID = b.CustomerID;";

            return new($"Backfill {column} on {table}", sql,
                new Dictionary<string, object?>
                {
                    ["@maxSeconds"] = maxSecondsBefore,
                    ["@fallback"] = fallbackDate
                });
        }


        /// <summary>
        /// Creates a SQL step that backfills a table column with a randomly offset timestamp based on the first related order date, or a fallback date when no order exists.
        /// </summary>
        /// <param name="table">The table to update.</param>
        /// <param name="column">The timestamp column to backfill.</param>
        /// <param name="ordersTable">The related orders table used to determine the first order date.</param>
        /// <param name="maxSecondsBefore">The maximum number of seconds before the reference date to assign.</param>
        /// <param name="fallbackDate">The date to use when no related order exists.</param>
        /// <returns>A SQL step that performs the table backfill.</returns>
        public static SqlStep BackfillTable(
            string table,
            string column,
            int maxSecondsBefore,
            DateTime fallbackDate,
            string template,
            params string[] identifiers)
        {
            var sql = BuildSql(template, table, column, identifiers);

            var temp = sql;

            return new($"Backfill {column} on {table}", sql,
                new Dictionary<string, object?>
                {
                    ["@maxSeconds"] = maxSecondsBefore,
                    ["@fallback"] = fallbackDate
                });
        }

        public static SqlStep BackfillTable(
           string table,
           string column,
           bool isDeterministic,
           int maxSecondsBefore,
           DateTime fallbackDate,
           string template,
           params string[] identifiers)
        {
            var sql = BuildSql(template, table, column, identifiers);

            var temp = sql;

            return new($"Backfill {column} on {table}", sql,
                new Dictionary<string, object?>
                {
                    ["@maxSeconds"] = maxSecondsBefore,
                    ["@fallback"] = fallbackDate
                });
        }


        /*
          ModifiedAt is what incremental loads are built on. Instead of reloading everything, an ETL job extracts only the rows where ModifiedAt > @LastLoadTime (the watermark). Testing that logic is a standard interview topic:

          1- Was a row updated after the last load picked up by the next load?
          2- Was a row modified exactly at the watermark time included or skipped? This boundary bug, > vs >=, is very common.
          3- Were rows modified during the load handled correctly?

         */
        /// <summary>
        /// Creates a SQL step that assigns each order row a random time within its calendar date.
        /// </summary>
        /// <param name="table">The orders table to update.</param>
        /// <param name="column">The order timestamp column to backfill.</param>
        /// <param name="ordersTable">The related orders table name.</param>
        /// <param name="maxSecondsBefore">The maximum offset in seconds before the reference date.</param>
        /// <param name="fallbackDate">The fallback date for rows without a reference date.</param>
        /// <returns>A SQL step that performs the order timestamp backfill.</returns>
        public static SqlStep OrdersBackfillCreatedAt(
            string table,
            string column,
            string ordersTable,
            int maxSecondsBefore,
            DateTime fallbackDate)
        {
            var t = SqlServerDdl.Q(table);
            var c = SqlServerDdl.Q(column);
            var o = SqlServerDdl.Q(ordersTable);

            var sql = $@"
                UPDATE b
                SET b.{c} = DATEADD(MILLISECOND,
                        ABS(CHECKSUM(NEWID())) % 86400000,
                        CAST(CAST(b.{c} AS date) AS datetime));";

            return new($"Backfill {column} on {table}", sql,
                new Dictionary<string, object?>
                {
                    ["@maxSeconds"] = maxSecondsBefore,
                    ["@fallback"] = fallbackDate
                });
        }

        /// <summary>
        /// Creates a SQL step that assigns each row a random time within the date of a reference column.
        /// </summary>
        /// <param name="table">The table to update.</param>
        /// <param name="column">The modified timestamp column to backfill.</param>
        /// <param name="referenceColumn">The column whose date supplies the base date.</param>
        /// <param name="maxSecondsBefore">The maximum offset in seconds before the reference date.</param>
        /// <param name="fallbackDate">The fallback date for rows without a reference date.</param>
        /// <returns>A SQL step that performs the modified timestamp backfill.</returns>
        public static SqlStep OrdersBackfillModifiedAt(
            string table,
            string column,
            string referenceColumn,
            int maxSecondsBefore,
            DateTime fallbackDate)
        {
            var t = SqlServerDdl.Q(table);
            var c = SqlServerDdl.Q(column);
            var o = SqlServerDdl.Q(referenceColumn);





            var sql = $@"
                UPDATE b
                SET b.{c} = DATEADD(MILLISECOND,
                        ABS(CHECKSUM(NEWID())) % 500000,
                        CAST(CAST(b.{o} AS date) AS datetime));";

            return new($"Backfill {column} on {table}", sql,
                new Dictionary<string, object?>
                {
                    ["@maxSeconds"] = maxSecondsBefore,
                    ["@fallback"] = fallbackDate
                });
        }

        /***********************************************************************************/

        /// <summary>
        /// Quotes each segment of a potentially qualified SQL identifier for safe use in a SQL statement.
        /// </summary>
        /// <param name="name">The SQL identifier, optionally qualified with dot-separated segments.</param>
        /// <returns>The identifier with each segment delimited by square brackets.</returns>
        private static string QuoteIdentifier(string name)
        {
            if (int.TryParse(name, out int nameInt))
            {
                return name;
            }
            else if (name.StartsWith("N"))
            {
                return name;
            }
            else
            {
                return string.Join(".", name.Split('.')
                    .Select(part => "[" + part.Trim('[', ']').Replace("]", "]]") + "]"));
            }
        }

        /// <summary>
        /// Formats a SQL template after quoting the table, column, and additional supplied identifiers.
        /// </summary>
        /// <param name="template">The composite-format SQL template.</param>
        /// <param name="table">The table identifier to substitute into the template.</param>
        /// <param name="column">The column identifier to substitute into the template.</param>
        /// <param name="identifiers">Additional identifiers to quote and substitute into the template.</param>
        /// <returns>The formatted SQL statement.</returns>
        /// <exception cref="ArgumentException">Thrown when the template requires more values than were supplied.</exception>
        public static string BuildSql(string template, string table, string column, params string[] identifiers)
        {
            var quoted = new[] { table, column }
                .Concat(identifiers)
                .Select(QuoteIdentifier)
                .ToArray<object>();

            try
            {
                return string.Format(template, quoted);
            }
            catch (FormatException ex)
            {
                throw new ArgumentException(
                    $"Template expects more identifiers than the {quoted.Length} supplied " +
                    $"(table, column + {identifiers.Length} extra).", ex);
            }
        }

        public static string BuildSql(string template, params string[] identifiers)
        {
            var quoted = identifiers
                .Select(QuoteIdentifier)
                .ToArray<object>();

            try
            {
                return string.Format(template, quoted);
            }
            catch (FormatException ex)
            {
                throw new ArgumentException(
                    $"Template expects more identifiers than the {quoted.Length} supplied.", ex);
            }
        }
    }
}
