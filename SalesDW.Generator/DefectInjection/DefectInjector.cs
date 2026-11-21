using DataValidation.Core.Configuration;
using DataValidation.Core.Data;
using DataValidation.Core.Utilities;
using Microsoft.Data.SqlClient;
using Serilog;
using System.Data.Common;
using System.Text.Json;
using static DataValidation.Core.Data.SqlModels;
using static DataValidation.Core.Utilities.UtilityHelpers;
using static SalesDW.Generator.DefectInjection.SQLDefectInjectionScripts;
using static SalesDW.Generator.NorthwindDataHelpers;

namespace SalesDW.Generator.DefectInjection
{
    public class DefectInjector
    {
        private readonly Random _rng;
        private readonly int _seed;
        private readonly string _tableName;
        private readonly string _connectionString;

        // Allowlist valid columns to safely interpolate column names into dynamic SQL
        private static readonly HashSet<string> AllowedColumns = new(StringComparer.OrdinalIgnoreCase)
        {
            "Quantity", "UnitPrice", "Discount", "Notes", "ShipDate", "StatusId"
        };

        /// <summary>
        /// 
        /// </summary>
        /// <param name="seed"></param>
        /// <param name="connectionString"></param>
        /// <param name="tableName"></param>
        public DefectInjector(int seed, string connectionString, string tableName)
        {
            _seed = seed;
            _rng = new Random(seed);
            _connectionString = connectionString;
            _tableName = tableName;
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="defectSpecifications"></param>
        /// <returns></returns>
        /// <exception cref="InvalidOperationException"></exception>
        public DefectManifest GetDefectManifest(DefectSpecifications defectSpecifications)
        {
            var defects = new List<DefectSpec>();
            foreach (var spec in defectSpecifications.DefectSpecs)
            {
                if (!Enum.TryParse<DefectType>(spec.Type, out DefectType defectType))
                    throw new InvalidOperationException($"Invalid defect type: {spec.Type}");
                DefectManifestEntry defectManifestEntry = new DefectManifestEntry
                {
                    Type = defectType,
                    AffectedColumn = spec.Column,
                };
                defects.Add(new DefectSpec
                {
                    defectManifestEntry = defectManifestEntry,
                    Count = spec.Count
                });
            }
            return new DefectManifest
            {
                Seed = _seed,
                GeneratedAtUtc = DateTime.UtcNow,
                DefectSpecs = defects
            };
        }

        public async Task<DefectManifest> InjectDefectsAsync(
            List<CompositeKey> sortedCleanKeys,
            DefectManifest defectManifest,
            CancellationToken ct = default)
        {
            // 1. Copy and deterministically shuffle the pre-sorted keys (Fisher-Yates)
            sortedCleanKeys.Shuffle(defectManifest.Seed);
            var pool = sortedCleanKeys;

            //var manifest = new DefectManifest { Seed = _seed };
            int cursor = 0;

            await using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);

            try
            {

                // 2. Slice disjoint batches for each existing-row defect
                foreach (var defectSpec in defectManifest.DefectSpecs)
                {
                    if (defectSpec.defectManifestEntry.Type == DefectType.ExtraRows)
                    {
                        for (int i = 0; i < defectSpec.Count; i++)
                        {
                            var syntheticKey = new CompositeKey(999000 + i, 1);

                            await ApplySqlMutationAsync(
                                defectSpec.defectManifestEntry.Type,
                                syntheticKey,
                                defectSpec.defectManifestEntry,
                                conn,
                                tx,
                                ct);
                        }
                        continue;
                    }

                    if (cursor + defectSpec.Count > pool.Count)
                        throw new InvalidOperationException("Not enough clean rows to satisfy non-overlapping defect counts.");

                    var batch = pool.GetRange(cursor, defectSpec.Count);
                    cursor += defectSpec.Count;

                    foreach (var key in batch)
                    {
                        await ApplySqlMutationAsync(
                            defectSpec.defectManifestEntry.Type,
                            key,
                            defectSpec.defectManifestEntry,
                            conn,
                            tx,
                            ct);
                    }
                }

                await tx.CommitAsync(ct);
                return defectManifest;
            }
            catch
            {
                await tx.RollbackAsync(CancellationToken.None);
                throw;
            }
        }

        private async Task ApplySqlMutationAsync(
            DefectType defectType,
            CompositeKey key,
            DefectManifestEntry defectManifestEntry,
            DbConnection conn,
            DbTransaction tx,
            CancellationToken ct = default)
        {
            try
            {
                var originalRow = await FetchRowAsDictionaryAsync(conn, tx, key);
                if (originalRow == null && defectType != DefectType.ExtraRows)
                {
                    throw new InvalidOperationException($"Row not found for Key ({key.OrderId}, {key.ProductId})");
                }

                string originalRowJson = originalRow != null ? JsonSerializer.Serialize(originalRow) : "null";

                Log.Information("DefectManifestEntry: {defectType} - Key: ({OrderID}, {ProductID})", defectType.ToString(), key.OrderId, key.ProductId);

                switch (defectType)
                {
                    case DefectType.MissingRows:
                        var deleteStep = CreateStepForKey(
                           description: $"Delete row from {_tableName} for Key ({key.OrderId}, {key.ProductId})",
                           template: RowLevel_MissingRows_Template,
                           key: key,
                           _tableName
                           );

                        await DbExecutor.ExecuteAsync(conn, tx, deleteStep, ct: ct);

                        defectManifestEntry.Key = key;
                        defectManifestEntry.AffectedColumn = null;
                        defectManifestEntry.OriginalValue = originalRowJson;
                        defectManifestEntry.CorruptedValue = null;
                        break;

                    case DefectType.DuplicateRows:
                        var duplicateStep = CreateStepForKey(
                            description: $"Duplicate row in {_tableName} for Key ({key.OrderId}, {key.ProductId})",
                            template: RowLevel_DuplicateRows_Template,
                            key: key,
                           _tableName
                           );

                        await DbExecutor.ExecuteAsync(conn, tx, duplicateStep, ct: ct);

                        defectManifestEntry.Key = key;
                        defectManifestEntry.AffectedColumn = null;
                        defectManifestEntry.OriginalValue = originalRowJson;
                        defectManifestEntry.CorruptedValue = originalRowJson;
                        break;

                    case DefectType.ExtraRows:
                        var newKey = new CompositeKey(key.OrderId, key.ProductId + 9999);
                        var extraRowStep = CreateStepForKey(
                            description: $"Duplicate row in {_tableName} for Key ({key.OrderId}, {key.ProductId})",
                            template: RowLevel_DuplicateRows_Template,
                            key: newKey,
                           _tableName
                           );

                        await DbExecutor.ExecuteAsync(conn, tx, extraRowStep, ct: ct);

                        defectManifestEntry.Key = key;
                        defectManifestEntry.AffectedColumn = null;
                        defectManifestEntry.OriginalValue = null;
                        defectManifestEntry.CorruptedValue = originalRowJson;
                        break;

                    default:
                        break;
                }
            }
            catch
            {
                throw;
            }
        }

        private void ApplyColumnMutation(
            SqlConnection conn,
            SqlTransaction tx,
            CompositeKey key,
            DefectManifestEntry defectManifestEntry,
            DefectType type,
            string column,
            Dictionary<string, object?> originalRow,
            string sqlExpression)
        {
            if (!AllowedColumns.Contains(column))
                throw new ArgumentException($"Column '{column}' is not in the allowlist.");

            string sql = $"UPDATE {_tableName} SET [{column}] = {sqlExpression} WHERE OrderId = @OrderId AND ProductId = @ProductId";
            ExecuteNonQuery(conn, tx, sql, key);

            // Fetch updated value to log exact post-mutation state
            var updatedRow = FetchRowAsDictionary(conn, tx, key);

            defectManifestEntry.AffectedColumn = column;
            defectManifestEntry.OriginalValue = originalRow[column]?.ToString();
            defectManifestEntry.CorruptedValue = updatedRow?[column]?.ToString();

        }

        private static void ExecuteNonQuery(
            SqlConnection conn,
            SqlTransaction tx,
            string sql,
            CompositeKey key,
            params SqlParameter[] extraParams)
        {
            using var cmd = new SqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("@OrderId", key.OrderId);
            cmd.Parameters.AddWithValue("@ProductId", key.ProductId);
            if (extraParams.Length > 0)
            {
                cmd.Parameters.AddRange(extraParams);
            }

            cmd.ExecuteNonQuery();
        }

        public static SqlStep CreateStepForKey(
            string description,
            string sql,
            CompositeKey key,
            IEnumerable<KeyValuePair<string, object?>>? extraParams = null)
        {
            var parameters = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["@OrderId"] = key.OrderId,
                ["@ProductId"] = key.ProductId
            };

            if (extraParams is not null)
            {
                foreach (var (paramName, value) in extraParams)
                {
                    parameters[paramName] = value;
                }
            }

            return new SqlStep(description, sql, parameters);
        }

        public static SqlStep CreateStepForKey(
           string description,
           string template,
           CompositeKey key,
           params string[] identifiers)
        {
            var sql = BuildSql(template, identifiers);

            var parameters = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["@OrderId"] = key.OrderId,
                ["@ProductId"] = key.ProductId
            };

            return new SqlStep(description, sql, parameters);
        }

        public static SqlStep CreateSyntheticExtraRowStep(
            string tableName,
            int seed,
            CompositeKey syntheticKey, // e.g., OrderID = 999001 or -1, ProductID = 999001 or -1
            int loadBatchId = 999999)
        {
            var rng = Random(seed);

            // 1. Pick realistic Northwind-style reference values
            string[] customerIds = ["ALFKI", "ANATR", "ANTON", "BERGS", "BLONP", "QUICK", "SAVEA"];
            string[] customerNames = ["Alfreds Futterkiste", "Ana Trujillo Emparedados", "Quick-Stop", "Save-a-lot Markets"];
            string[] countries = ["Germany", "Mexico", "Sweden", "France", "USA", "UK"];
            string[] productNames = ["Chai", "Chang", "Aniseed Syrup", "Chef Anton's Cajun Seasoning", "Ikura"];
            string[] categories = ["Beverages", "Condiments", "Seafood", "Dairy Products", "Confections"];
            string[] employees = ["Nancy Davolio", "Andrew Fuller", "Janet Leverling", "Margaret Peacock"];
            string[] shippers = ["Speedy Express", "United Package", "Federal Shipping"];

            // 2. Generate consistent dates & shipping metrics
            var orderDate = DateTime.UtcNow.Date.AddDays(-rng.Next(1, 365));
            int orderDateKey = int.Parse(orderDate.ToString("yyyyMMdd"));
            var requiredDate = orderDate.AddDays(rng.Next(7, 21));
            int daysToShip = rng.Next(1, 10);
            var shippedDate = orderDate.AddDays(daysToShip);
            string shipStatus = shippedDate <= requiredDate ? "OnTime" : "Late";

            // 3. Generate consistent financial math
            short quantity = (short)rng.Next(1, 50);
            decimal unitPrice = Math.Round((decimal)(rng.NextDouble() * 90 + 5), 2);
            decimal listPrice = Math.Round(unitPrice * 1.10m, 2);
            decimal discountPct = rng.Next(0, 4) * 0.05m; // 0%, 5%, 10%, or 15%
            decimal grossAmount = Math.Round(quantity * unitPrice, 2);
            decimal netAmount = Math.Round(grossAmount * (1 - discountPct), 2);

            // 4. Generate audit timestamps
            var now = DateTime.UtcNow;
            var createdAt = orderDate.AddHours(rng.Next(1, 12));

            var sql = $@"
        INSERT INTO {tableName} (
            OrderID, ProductID, CustomerID, CustomerName, CustomerCountry,
            ProductName, CategoryName, EmployeeName, ShipperName,
            OrderDate, OrderDateKey, RequiredDate, ShippedDate, ShipStatus, DaysToShip,
            Quantity, UnitPrice, ListPrice, DiscountPct, GrossAmount, NetAmount,
            OrderCreatedAt, OrderModifiedAt, LineCreatedAt, CustomerCreatedAt,
            ProductModifiedAt, SourceLastModifiedAt, LoadBatchId
        )
        VALUES (
            @OrderID, @ProductID, @CustomerID, @CustomerName, @CustomerCountry,
            @ProductName, @CategoryName, @EmployeeName, @ShipperName,
            @OrderDate, @OrderDateKey, @RequiredDate, @ShippedDate, @ShipStatus, @DaysToShip,
            @Quantity, @UnitPrice, @ListPrice, @DiscountPct, @GrossAmount, @NetAmount,
            @OrderCreatedAt, @OrderModifiedAt, @LineCreatedAt, @CustomerCreatedAt,
            @ProductModifiedAt, @SourceLastModifiedAt, @LoadBatchId
        )";

            var parameters = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["@OrderID"] = syntheticKey.OrderId,
                ["@ProductID"] = syntheticKey.ProductId,
                ["@CustomerID"] = customerIds[rng.Next(customerIds.Length)],
                ["@CustomerName"] = customerNames[rng.Next(customerNames.Length)],
                ["@CustomerCountry"] = countries[rng.Next(countries.Length)],
                ["@ProductName"] = productNames[rng.Next(productNames.Length)],
                ["@CategoryName"] = categories[rng.Next(categories.Length)],
                ["@EmployeeName"] = employees[rng.Next(employees.Length)],
                ["@ShipperName"] = shippers[rng.Next(shippers.Length)],
                ["@OrderDate"] = orderDate,
                ["@OrderDateKey"] = orderDateKey,
                ["@RequiredDate"] = requiredDate,
                ["@ShippedDate"] = shippedDate,
                ["@ShipStatus"] = shipStatus,
                ["@DaysToShip"] = daysToShip,
                ["@Quantity"] = quantity,
                ["@UnitPrice"] = unitPrice,
                ["@ListPrice"] = listPrice,
                ["@DiscountPct"] = discountPct,
                ["@GrossAmount"] = grossAmount,
                ["@NetAmount"] = netAmount,
                ["@OrderCreatedAt"] = createdAt,
                ["@OrderModifiedAt"] = now,
                ["@LineCreatedAt"] = createdAt,
                ["@CustomerCreatedAt"] = createdAt.AddMonths(-6),
                ["@ProductModifiedAt"] = createdAt.AddMonths(-2),
                ["@SourceLastModifiedAt"] = now,
                ["@LoadBatchId"] = loadBatchId,
                ["@LoadedAt"] = DateTime.UtcNow
            };

            return new SqlStep(
                Description: $"Insert synthetic extra row ({syntheticKey.OrderId}, {syntheticKey.ProductId})",
                Sql: sql,
                Parameters: parameters);
        }

        private Dictionary<string, object?>? FetchRowAsDictionary(SqlConnection conn, SqlTransaction tx, CompositeKey key)
        {
            string sql = $"SELECT * FROM {_tableName} WHERE OrderId = @OrderId AND ProductId = @ProductId";
            using var cmd = new SqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("@OrderId", key.OrderId);
            cmd.Parameters.AddWithValue("@ProductId", key.ProductId);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < reader.FieldCount; i++)
            {
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }

            return row;
        }

        private async Task<Dictionary<string, object?>?> FetchRowAsDictionaryAsync(DbConnection conn, DbTransaction tx, CompositeKey key)
        {
            string sql = $"SELECT * FROM {_tableName} WHERE OrderId = @OrderId AND ProductId = @ProductId";
            SqlStep sqlStep = CreateStepForKey("Fetch Row", sql, key);

            try
            {
                await using var cmd = DbExecutor.CreateCommand(conn, tx, sqlStep, 120);
                await using var reader = await cmd.ExecuteReaderAsync();
                if (!await reader.ReadAsync())
                {
                    return null;
                }

                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < reader.FieldCount; i++)
                {
                    row[reader.GetName(i)] = await reader.IsDBNullAsync(i) ? null : reader.GetValue(i);
                }

                return row;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Error fetching row for Key ({key.OrderId}, {key.ProductId}): {ex.Message}", ex);
            }
        }
    }
}



////public async Task<Action<DefectType, CompositeKey, DefectManifestEntry>> CreateMutationActionAsync()
////{
////    return (defectType, key, defectManifestEntry) =>
////    {
////        using var conn = new SqlConnection(_connectionString);
////        conn.Open();
////        using var tx = conn.BeginTransaction();

////        try
////        {
////            // 1. Snapshot the existing row before mutation for audit/debugging
////            var originalRow = FetchRowAsDictionary(conn, tx, key);
////            if (originalRow == null && defectType != DefectType.ExtraRows)
////            {
////                throw new InvalidOperationException($"Row not found for Key ({key.OrderId}, {key.ProductId})");
////            }

////            string originalRowJson = originalRow != null ? JsonSerializer.Serialize(originalRow) : "null";

////            // 2. Execute the mutation based on DefectType
////            switch (defectType)
////            {
////                case DefectType.MissingRows:
////                    ExecuteNonQuery(conn, tx,
////                        $"DELETE FROM {_tableName} WHERE OrderId = @OrderId AND ProductId = @ProductId",
////                        key);

////                    defectManifestEntry.OriginalValue = originalRowJson;
////                    defectManifestEntry.CorruptedValue = null; // Row deleted
////                    break;

////                case DefectType.DuplicateRows:
////                    // Inserts a duplicate row (assumes table allows duplicate composite keys or generates a new surrogate PK)
////                    ExecuteNonQuery(conn, tx, RowLevel_DuplicateRows_Template,
////                        key);

////                    defectManifestEntry.OriginalValue = originalRowJson;
////                    defectManifestEntry.CorruptedValue = originalRowJson; // Duplicated row data
////                    break;

////                /*
////            case DefectType.ExtraRows:
////                var newKey = new CompositeKey(key.OrderId, key.ProductId + 9999);
////                ExecuteNonQuery(conn, tx,
////                    $@"INSERT INTO {_tableName} (OrderId, ProductId, Quantity, UnitPrice, Discount, Notes, ShipDate, StatusId)
////                   VALUES (@OrderId, @ProductId, 1, 9.99, 0, 'Injected Extra Row', GETUTCDATE(), 1)",
////                    newKey);

////                var insertedRow = FetchRowAsDictionary(conn, tx, newKey);
////                manifest.Add(new DefectManifestEntry
////                {
////                    Type = defectType,
////                    Key = newKey,
////                    OriginalValue = null,
////                    CorruptedValue = JsonSerializer.Serialize(insertedRow)
////                });
////                break;

////            case DefectType.NumericDrift:
////                ApplyColumnMutation(conn, tx, key, manifest, defectType,
////                    column: "UnitPrice",
////                    originalRow: originalRow!,
////                    sqlExpression: "UnitPrice * 1.05"); // +5% drift
////                break;

////            case DefectType.Rounding:
////                ApplyColumnMutation(conn, tx, key, manifest, defectType,
////                    column: "UnitPrice",
////                    originalRow: originalRow!,
////                    sqlExpression: "ROUND(UnitPrice, 0)");
////                break;

////            case DefectType.Truncation:
////                ApplyColumnMutation(conn, tx, key, manifest, defectType,
////                    column: "Notes",
////                    originalRow: originalRow!,
////                    sqlExpression: "LEFT(Notes, 5)");
////                break;

////            case DefectType.StringFormat:
////                ApplyColumnMutation(conn, tx, key, manifest, defectType,
////                    column: "Notes",
////                    originalRow: originalRow!,
////                    sqlExpression: "UPPER(Notes)");
////                break;

////            case DefectType.DateShift:
////                ApplyColumnMutation(conn, tx, key, manifest, defectType,
////                    column: "ShipDate",
////                    originalRow: originalRow!,
////                    sqlExpression: "DATEADD(day, 7, ShipDate)");
////                break;

////            case DefectType.ColumnSwap:
////                // Swaps Quantity and StatusId
////                ExecuteNonQuery(conn, tx,
////                    $@"UPDATE {_tableName} 
////                   SET Quantity = StatusId, StatusId = Quantity 
////                   WHERE OrderId = @OrderId AND ProductId = @ProductId",
////                    key);

////                manifest.Add(new DefectManifestEntry
////                {
////                    Type = defectType,
////                    Key = key,
////                    AffectedColumn = "Quantity <-> StatusId",
////                    OriginalValue = $"{originalRow!["Quantity"]} <-> {originalRow["StatusId"]}",
////                    CorruptedValue = $"{originalRow["StatusId"]} <-> {originalRow["Quantity"]}"
////                });
////                break;

////            case DefectType.UnexpectedNull:
////                ApplyColumnMutation(conn, tx, key, manifest, defectType,
////                    column: "Notes",
////                    originalRow: originalRow!,
////                    sqlExpression: "NULL");
////                break;

////            case DefectType.DefaultSubstitution:
////                ApplyColumnMutation(conn, tx, key, manifest, defectType,
////                    column: "Discount",
////                    originalRow: originalRow!,
////                    sqlExpression: "0.00");
////                break;

////            case DefectType.OrphanedChild:
////                // Sets ProductId to a non-existent foreign key (requires FK constraints disabled or deferred)
////                int orphanProductId = -1;
////                ExecuteNonQuery(conn, tx,
////                    $@"UPDATE {_tableName} SET ProductId = @NewVal 
////                   WHERE OrderId = @OrderId AND ProductId = @ProductId",
////                    key,
////                    new SqlParameter("@NewVal", orphanProductId));

////                manifest.Add(new DefectManifestEntry
////                {
////                    Type = defectType,
////                    Key = key,
////                    AffectedColumn = "ProductId",
////                    OriginalValue = key.ProductId.ToString(),
////                    CorruptedValue = orphanProductId.ToString()
////                });
////                break;

////            case DefectType.WrongLookup:
////                ApplyColumnMutation(conn, tx, key, manifest, defectType,
////                    column: "StatusId",
////                    originalRow: originalRow!,
////                    sqlExpression: "99"); // Valid FK ID, but semantically wrong status
////                break;

////            case DefectType.RuleViolation:
////                ApplyColumnMutation(conn, tx, key, manifest, defectType,
////                    column: "Quantity",
////                    originalRow: originalRow!,
////                    sqlExpression: "-10"); // Violates business rule (Quantity > 0)
////                break;
////            */
////                default:
////                    //throw new ArgumentOutOfRangeException(nameof(defectType), defectType, null);
////                    break; // For now, ignore unimplemented defect types
////            }

////            tx.Commit();
////        }
////        catch
////        {
////            tx.Rollback();
////            throw;
////        }
////    };
////}

////public Task<Func<DefectType, CompositeKey, DefectManifestEntry, CancellationToken, Task>> CreateMutationActionAsync(
////    Func<DbConnection> connectionFactory)
////{
////    // Note: Since there is no 'await' outside the returned lambda, 
////    // we can return Task.FromResult instead of marking the outer method 'async'.
////    Func<DefectType, CompositeKey, DefectManifestEntry, CancellationToken, Task> mutationFunc =
////        async (defectType, key, defectManifestEntry, ct) =>
////        {
////            await using var conn = connectionFactory();
////            await conn.OpenAsync(ct);
////            await using var tx = await conn.BeginTransactionAsync(ct);

////            try
////            {
////                // 1. Snapshot the existing row before mutation for audit/debugging
////                // (Consider making FetchRowAsDictionary async and accepting DbConnection/DbTransaction too)
////                var originalRow = await FetchRowAsDictionaryAsync(conn, tx, key);
////                if (originalRow == null && defectType != DefectType.ExtraRows)
////                {
////                    throw new InvalidOperationException($"Row not found for Key ({key.OrderId}, {key.ProductId})");
////                }

////                string originalRowJson = originalRow != null ? JsonSerializer.Serialize(originalRow) : "null";

////                // 2. Execute the mutation based on DefectType
////                switch (defectType)
////                {
////                    case DefectType.MissingRows:
////                        var deleteStep = CreateStepForKey(
////                            description: $"Delete row from {_tableName}",
////                            sql: $"DELETE FROM {_tableName} WHERE OrderId = @OrderId AND ProductId = @ProductId",
////                            key: key);

////                        await DbExecutor.ExecuteAsync(conn, tx, deleteStep, ct: ct);

////                        defectManifestEntry.OriginalValue = originalRowJson;
////                        defectManifestEntry.CorruptedValue = null; // Row deleted
////                        break;

////                    case DefectType.DuplicateRows:
////                        var duplicateStep = CreateStepForKey(
////                            description: $"Duplicate row in {_tableName}",
////                            sql: $@"INSERT INTO {_tableName} (OrderId, ProductId, Quantity, UnitPrice, Discount, Notes, ShipDate, StatusId)
////                                    SELECT OrderId, ProductId, Quantity, UnitPrice, Discount, Notes, ShipDate, StatusId
////                                    FROM {_tableName} WHERE OrderId = @OrderId AND ProductId = @ProductId",
////                            key: key);

////                        await DbExecutor.ExecuteAsync(conn, tx, duplicateStep, ct: ct);

////                        defectManifestEntry.OriginalValue = originalRowJson;
////                        defectManifestEntry.CorruptedValue = originalRowJson; // Duplicated row data
////                        break;

////                    default:
////                        break; // For now, ignore unimplemented defect types
////                }

////                await tx.CommitAsync(ct);
////            }
////            catch
////            {
////                // RollbackAsync uses CancellationToken.None so a canceled request still rolls back cleanly
////                await tx.RollbackAsync(CancellationToken.None);
////                throw;
////            }
////        };

////    return Task.FromResult(mutationFunc);
////}
