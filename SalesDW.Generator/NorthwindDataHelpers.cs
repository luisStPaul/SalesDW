using static SalesDW.Generator.DataHelpers;

namespace SalesDW.Generator
{
    public static class NorthwindDataHelpers
    {

        public static SqlStep CustomersBackfillCreatedAt(
        string table, string column, string ordersTable,
        int maxSecondsBefore, DateTime fallbackDate)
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





    }
}
