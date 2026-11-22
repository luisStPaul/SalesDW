using Bogus;
using DataValidation.Core.Configuration;
using DataValidation.Core.Data;
using DataValidation.Core.Utilities;
using Microsoft.Data.SqlClient;
using Serilog;
using System.Data.Common;
using System.Globalization;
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

        ILogger DefectLog = Log.ForContext("DefectSpec", true);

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
            Randomizer.Seed = new Random(_seed);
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

        public async Task<List<DefectManifestEntry>> InjectDefectsAsync(
            List<CompositeKey> sortedCleanKeys,
            DefectManifest defectManifest,
            CancellationToken ct = default)
        {
            List<DefectManifestEntry> defectManifestEntries = new List<DefectManifestEntry>();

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
                DefectManifestEntry tempEntry = new DefectManifestEntry();

                // 2. Slice disjoint batches for each existing-row defect
                foreach (var defectSpec in defectManifest.DefectSpecs)
                {
                    if (defectSpec.defectManifestEntry.Type == DefectType.ExtraRows)
                    {
                        for (int i = 0; i < defectSpec.Count; i++)
                        {
                            var syntheticKey = new CompositeKey(999000 + i, 1);

                            tempEntry = await ApplySqlMutationAsync(
                                defectSpec.defectManifestEntry.Type,
                                syntheticKey,
                                defectSpec.defectManifestEntry,
                                conn,
                                tx,
                                ct);
                            tempEntry.Key = tempEntry.Key; // Use the synthetic key for logging
                            defectManifestEntries.Add(tempEntry);
                        }
                        continue;
                    }

                    if (defectSpec.defectManifestEntry.Type == DefectType.Rounding)
                    {
                        int counter = 0;
                        while (counter < defectSpec.Count && cursor < pool.Count)
                        {
                            var currentKey = pool[cursor];
                            var rowBeforeEditing = await FetchRowAsDictionaryAsync(conn, tx, currentKey);
                            double.TryParse(rowBeforeEditing["UnitPrice"]?.ToString(), out double unitPriceBefore);
                            if (Math.Round(unitPriceBefore, 0, MidpointRounding.AwayFromZero) == unitPriceBefore)
                            {
                                // Skip this key if rounding would not change the value
                                cursor++;
                            }
                            else
                            {
                                tempEntry = await ApplySqlMutationAsync(
                                    defectSpec.defectManifestEntry.Type,
                                    currentKey,
                                    defectSpec.defectManifestEntry,
                                    conn,
                                    tx,
                                    ct);
                                defectManifestEntries.Add(tempEntry);
                                counter++;
                                cursor++;
                            }
                        }

                        continue;
                    }

                    if (defectSpec.defectManifestEntry.Type == DefectType.StringFormat)
                    {
                        int counter = 0;
                        while (counter < defectSpec.Count && cursor < pool.Count)
                        {
                            var currentKey = pool[cursor];
                            var rowBeforeEditing = await FetchRowAsDictionaryAsync(conn, tx, currentKey);
                            string? originalValue = rowBeforeEditing[defectSpec.defectManifestEntry.AffectedColumn]?.ToString();
                            if (originalValue == null || !originalValue.Contains(" "))
                            {
                                // Skip this key if the original value is null or does not contain spaces
                                cursor++;
                            }
                            else
                            {
                                tempEntry = await ApplySqlMutationAsync(
                                    defectSpec.defectManifestEntry.Type,
                                    currentKey,
                                    defectSpec.defectManifestEntry,
                                    conn,
                                    tx,
                                    ct);
                                defectManifestEntries.Add(tempEntry);
                                counter++;
                                cursor++;
                            }
                        }
                        continue;
                    }

                    if (cursor + defectSpec.Count > pool.Count)
                        throw new InvalidOperationException("Not enough clean rows to satisfy non-overlapping defect counts.");

                    var batch = pool.GetRange(cursor, defectSpec.Count);
                    cursor += defectSpec.Count;

                    foreach (var key in batch)
                    {
                        tempEntry = await ApplySqlMutationAsync(
                            defectSpec.defectManifestEntry.Type,
                            key,
                            defectSpec.defectManifestEntry,
                            conn,
                            tx,
                            ct);
                        defectManifestEntries.Add(tempEntry);
                    }

                }

                await tx.CommitAsync(ct);
                Log.Information("Defect Injection completed successfully.");
                DefectLog.Information("\n\n{DefectManifest}", JsonSerializer.Serialize(defectManifestEntries, new JsonSerializerOptions { WriteIndented = true }));

                var keys = defectManifestEntries
                    .Select(e => (e.Key.OrderId, e.Key.ProductId))
                    .Distinct()
                    .ToList();

                string valuesList = string.Join(",\n       ",
                    keys.Select(k => string.Create(CultureInfo.InvariantCulture,
                                                    $"({k.OrderId},{k.ProductId})")));

                string sql = $"""
                    SELECT f.*
                    FROM [Northwind].[dbo].[FactOrderLine] AS f
                    JOIN (VALUES {valuesList}) AS k(OrderID, ProductID)
                      ON f.OrderID = k.OrderID
                     AND f.ProductID = k.ProductID;
                    """;
                DefectLog.Information("\n\n{sql}", sql);

                return defectManifestEntries;
            }
            catch
            {
                await tx.RollbackAsync(CancellationToken.None);
                throw;
            }
        }

        private async Task<DefectManifestEntry> ApplySqlMutationAsync(
            DefectType defectType,
            CompositeKey key,
            DefectManifestEntry defectManifestEntry,
            DbConnection conn,
            DbTransaction tx,
            CancellationToken ct = default)
        {
            try
            {
                DefectManifestEntry defectManifestEntryResult = new DefectManifestEntry(defectType, key);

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

                        defectManifestEntryResult.AffectedColumn = null;
                        defectManifestEntryResult.OriginalValue = originalRowJson;
                        defectManifestEntryResult.CorruptedValue = null;
                        break;

                    case DefectType.DuplicateRows:
                        var duplicateStep = CreateStepForKey(
                            description: $"Duplicate row in {_tableName} for Key ({key.OrderId}, {key.ProductId})",
                            template: RowLevel_DuplicateRows_Template,
                            key: key,
                           _tableName
                           );

                        await DbExecutor.ExecuteAsync(conn, tx, duplicateStep, ct: ct);

                        defectManifestEntryResult.AffectedColumn = null;
                        defectManifestEntryResult.OriginalValue = originalRowJson;
                        defectManifestEntryResult.CorruptedValue = originalRowJson;
                        break;

                    case DefectType.ExtraRows:
                        var newKey = new CompositeKey(key.OrderId, key.ProductId + _rng.Next());
                        var extraRowStep = CreateSyntheticExtraRowStep(_tableName, newKey, _rng, _seed);
                        await DbExecutor.ExecuteAsync(conn, tx, extraRowStep, ct: ct);

                        defectManifestEntryResult.Key = newKey;
                        defectManifestEntryResult.AffectedColumn = null;
                        defectManifestEntryResult.OriginalValue = null; // Row did not exist originally
                        defectManifestEntryResult.CorruptedValue = JsonSerializer.Serialize(extraRowStep.Parameters);
                        break;

                    case DefectType.NumericDrift:
                        var numericDriftStep = CreateStepForKey(
                                description: $"NumericDrift row in {_tableName} for Key ({key.OrderId}, {key.ProductId})",
                                template: Numeric_NumericDrift_Template,
                                key: key,
                               _tableName
                               );
                        await DbExecutor.ExecuteAsync(conn, tx, numericDriftStep, ct: ct);

                        double.TryParse(originalRow["NetAmount"]?.ToString(), out double netAmount);
                        defectManifestEntryResult.AffectedColumn = "NetAmount";
                        defectManifestEntryResult.OriginalValue = originalRow["NetAmount"]?.ToString();
                        defectManifestEntryResult.CorruptedValue = ((decimal)(netAmount * 1.05)).ToString();
                        break;

                    case DefectType.Rounding:
                        var roundingStep = CreateStepForKey(
                                description: $"Rounding row in {_tableName} for Key ({key.OrderId}, {key.ProductId})",
                                template: Numeric_Rounding_Template,
                                key: key,
                               _tableName
                               );
                        await DbExecutor.ExecuteAsync(conn, tx, roundingStep, ct: ct);
                        decimal.TryParse(originalRow["UnitPrice"]?.ToString(), out decimal unitPrice);
                        defectManifestEntryResult.AffectedColumn = "UnitPrice";
                        defectManifestEntryResult.OriginalValue = originalRow["UnitPrice"]?.ToString();
                        defectManifestEntryResult.CorruptedValue = Math.Round(unitPrice, 0, MidpointRounding.AwayFromZero).ToString();
                        break;

                    case DefectType.Truncation:
                        var columnToTruncate = defectManifestEntry.AffectedColumn;
                        var truncationStep = CreateStepForKey(
                            description: $"Truncation row in {_tableName} for Key ({key.OrderId}, {key.ProductId})",
                            template: String_Truncation_Template,
                            key: key,
                           _tableName,
                           defectManifestEntryResult.AffectedColumn = columnToTruncate
                           );
                        await DbExecutor.ExecuteAsync(conn, tx, truncationStep, ct: ct);
                        defectManifestEntryResult.AffectedColumn = defectManifestEntry.AffectedColumn;
                        defectManifestEntryResult.OriginalValue = originalRow[columnToTruncate]?.ToString();
                        defectManifestEntryResult.CorruptedValue = originalRow[columnToTruncate].ToString()?.Substring(0, Math.Max(0, originalRow[columnToTruncate]?.ToString()?.Length - 3 ?? 0));
                        break;

                    case DefectType.StringFormat:
                        var columnToFormat = defectManifestEntry.AffectedColumn;
                        var stringFormatStep = CreateStepForKey(
                            description: $"StringFormat row in {_tableName} for Key ({key.OrderId}, {key.ProductId})",
                            template: String_StringFormat_Template,
                            key: key,
                           _tableName,
                           defectManifestEntryResult.AffectedColumn = defectManifestEntry.AffectedColumn
                           );
                        await DbExecutor.ExecuteAsync(conn, tx, stringFormatStep, ct: ct);
                        defectManifestEntryResult.AffectedColumn = defectManifestEntry.AffectedColumn;
                        defectManifestEntryResult.OriginalValue = originalRow[columnToFormat]?.ToString();
                        defectManifestEntryResult.CorruptedValue = originalRow[columnToFormat]?.ToString()?.Replace(" ", "_");
                        break;

                    case DefectType.DateShift:
                        var columnToDateShift = defectManifestEntry.AffectedColumn;
                        var dateShiftStep = CreateStepForKey(
                            description: $"DateShift row in {_tableName} for Key ({key.OrderId}, {key.ProductId})",
                            template: Date_DateShift_Template,
                            key: key,
                           _tableName,
                           columnToDateShift
                           );
                        await DbExecutor.ExecuteAsync(conn, tx, dateShiftStep, ct: ct);
                        defectManifestEntryResult.AffectedColumn = columnToDateShift;
                        defectManifestEntryResult.OriginalValue = originalRow[columnToDateShift]?.ToString();
                        defectManifestEntryResult.CorruptedValue = ParseDateTimeAndAddDays(defectManifestEntryResult.OriginalValue ?? string.Empty, 7);
                        break;

                    case DefectType.ColumnSwap:
                        var columnToSwap = defectManifestEntry.AffectedColumn;
                        var columnSwapStep = CreateStepForKey(
                            description: $"ColumnSwap row in {_tableName} for Key ({key.OrderId}, {key.ProductId})",
                            template: Structural_ColumnSwap_Template,
                            key: key,
                           _tableName,
                           columnToSwap,
                           "ProductModifiedAt" // Swap with ShipDate for demonstration
                           );
                        await DbExecutor.ExecuteAsync(conn, tx, columnSwapStep, ct: ct);
                        defectManifestEntryResult.AffectedColumn = columnToSwap;
                        defectManifestEntryResult.OriginalValue = originalRow[columnToSwap]?.ToString();
                        defectManifestEntryResult.CorruptedValue = originalRow["ProductModifiedAt"]?.ToString();
                        break;

                    case DefectType.UnexpectedNull:
                        var columnToNullify = defectManifestEntry.AffectedColumn;
                        var unexpectedNullStep = CreateStepForKey(
                            description: $"UnexpectedNull row in {_tableName} for Key ({key.OrderId}, {key.ProductId})",
                            template: Nullability_UnexpectedNull_Template,
                            key: key,
                           _tableName,
                           columnToNullify,
                            "NULL"
                           );
                        try
                        {
                            await DbExecutor.ExecuteAsync(conn, tx, unexpectedNullStep, ct: ct);
                        }
                        catch (SqlException ex) when (ex.Number == 515)
                        {
                            Log.Warning("NULL rejected for {Column} on {Key}; skipping defect", columnToNullify, key);
                        }

                        string tempStr = @"UPDATE {0} SET {1} = ' ' WHERE OrderID = @OrderId AND ProductID = @ProductId;";
                        string sql = string.Format(tempStr,
                            "[Northwind].[dbo].[FactOrderLine]",
                            columnToNullify);
                        unexpectedNullStep = CreateStepForKey(
                            description: $"UnexpectedNull row in {_tableName} for Key ({key.OrderId}, {key.ProductId})",
                            template: sql,
                            key: key,
                           _tableName
                           );
                        await DbExecutor.ExecuteAsync(conn, tx, unexpectedNullStep, ct: ct);

                        defectManifestEntryResult.AffectedColumn = columnToNullify;
                        defectManifestEntryResult.OriginalValue = originalRow[columnToNullify]?.ToString();
                        defectManifestEntryResult.CorruptedValue = null;
                        break;

                    case DefectType.DefaultSubstitution:
                        var columnToDefault = defectManifestEntry.AffectedColumn;
                        var defaultSubstitutionStep = CreateStepForKey(
                            description: $"DefaultSubstitution row in {_tableName} for Key ({key.OrderId}, {key.ProductId})",
                            template: Nullability_DefaultSubstitution_Template,
                            key: key,
                           _tableName
                           );
                        await DbExecutor.ExecuteAsync(conn, tx, defaultSubstitutionStep, ct: ct);
                        defectManifestEntryResult.AffectedColumn = columnToDefault;
                        defectManifestEntryResult.OriginalValue = originalRow[columnToDefault]?.ToString();
                        defectManifestEntryResult.CorruptedValue = "DEFAULT";
                        break;

                    case DefectType.OrphanedChild:
                        var columnToOrphan = defectManifestEntry.AffectedColumn;
                        var orphanedChildStep = CreateStepForKey(
                            description: $"OrphanedChild row in {_tableName} for Key ({key.OrderId}, {key.ProductId})",
                            template: Relational_OrphanedChild_Template,
                            key: key,
                           _tableName,
                           columnToOrphan
                           );
                        await DbExecutor.ExecuteAsync(conn, tx, orphanedChildStep, ct: ct);

                        defectManifestEntryResult.AffectedColumn = columnToOrphan;
                        defectManifestEntryResult.OriginalValue = originalRow[columnToOrphan]?.ToString();
                        defectManifestEntryResult.CorruptedValue = "INVALID";
                        break;

                    case DefectType.WrongLookup:
                        var columnToWrongLookup = defectManifestEntry.AffectedColumn;
                        var wrongLookupStep = CreateStepForKey(
                                description: $"WrongLookup row in {_tableName} for Key ({key.OrderId}, {key.ProductId})",
                                template: Relational_WrongLookup_Template,
                                key: key,
                            _tableName,
                            columnToWrongLookup
                            );
                        await DbExecutor.ExecuteAsync(conn, tx, wrongLookupStep, ct: ct);

                        defectManifestEntryResult.AffectedColumn = columnToWrongLookup;
                        defectManifestEntryResult.OriginalValue = originalRow[columnToWrongLookup]?.ToString();
                        defectManifestEntryResult.CorruptedValue = "WRONG";
                        break;

                    case DefectType.RuleViolation:
                        var columnToRuleViolation = defectManifestEntry.AffectedColumn;
                        var ruleViolationStep = CreateStepForKey(
                                description: $"RuleViolation row in {_tableName} for Key ({key.OrderId}, {key.ProductId})",
                                template: BusinessLogic_RuleViolation_Template,
                                key: key,
                            _tableName,
                            columnToRuleViolation
                            );
                        await DbExecutor.ExecuteAsync(conn, tx, ruleViolationStep, ct: ct);

                        defectManifestEntryResult.AffectedColumn = columnToRuleViolation;
                        defectManifestEntryResult.OriginalValue = originalRow[columnToRuleViolation]?.ToString();
                        defectManifestEntryResult.CorruptedValue = "-1";
                        break;

                    default:
                        break;
                }

                return defectManifestEntryResult;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error applying defect of type {defectType} for Key ({OrderID}, {ProductID})", defectType.ToString(), key.OrderId, key.ProductId);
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
            CompositeKey syntheticKey,
            Random rng,
            int seed,
            int loadBatchId = 999999)
        {
            var f = new Faker("en_US") { Random = new Randomizer(rng.Next()) };

            // Generate consistent dates & shipping metrics
            var orderDate = DateTime.UtcNow.Date.AddDays(-rng.Next(1, 365));
            int orderDateKey = int.Parse(orderDate.ToString("yyyyMMdd"));
            var requiredDate = orderDate.AddDays(rng.Next(7, 21));
            int daysToShip = rng.Next(1, 10);
            var shippedDate = orderDate.AddDays(daysToShip);
            string shipStatus = shippedDate <= requiredDate ? "OnTime" : "Late";

            // Generate consistent financial math
            short quantity = (short)rng.Next(1, 50);
            decimal unitPrice = Math.Round((decimal)(rng.NextDouble() * 90 + 5), 2);
            decimal listPrice = Math.Round(unitPrice * 1.10m, 2);
            decimal discountPct = rng.Next(0, 4) * 0.05m; // 0%, 5%, 10%, or 15%
            decimal grossAmount = Math.Round(quantity * unitPrice, 2);
            decimal netAmount = Math.Round(grossAmount * (1 - discountPct), 2);

            // Generate audit timestamps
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

            string customerName = Fit(f, x => x.Company.CompanyName(), 40);
            string customerId = MakeCustomerId(customerName, f);
            string country = Fit(f, x => x.Address.Country(), 15);

            var parameters = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["@OrderID"] = syntheticKey.OrderId,
                ["@ProductID"] = syntheticKey.ProductId,
                ["@CustomerName"] = customerName,
                ["@CustomerID"] = customerId,
                ["@CustomerCountry"] = country,
                ["@ProductName"] = f.Commerce.ProductName(),
                ["@CategoryName"] = f.Commerce.Categories(1)[0],
                ["@EmployeeName"] = f.Name.FullName(),
                ["@ShipperName"] = $"{f.Name.LastName()} {f.PickRandom("Express", "Freight", "Logistics", "Shipping")}",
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

        static string MakeCustomerId(string name, Faker f)
        {
            var letters = new string(name.Where(char.IsLetter).ToArray()).ToUpperInvariant();
            return letters.Length >= 5
                ? letters[..5]
                : letters + f.Random.String2(5 - letters.Length, "ABCDEFGHIJKLMNOPQRSTUVWXYZ");
        }

        static string Fit(Faker f, Func<Faker, string> generate, int maxLength, int maxTries = 100)
        {
            for (int i = 0; i < maxTries; i++)
            {
                var value = generate(f);
                if (value.Length <= maxLength) return value;
            }
            throw new InvalidOperationException(
                $"Could not generate a value of length <= {maxLength} after {maxTries} tries.");
        }

        static string ParseDateTimeAndAddDays(string dateTimeStr, int daysToAdd, string format = "yyyy-MM-dd HH:mm:ss")
        {
            string[] formats =
                [
                    "M/d/yyyy h:mm:ss tt",     // 1/7/1997 12:00:00 AM
                    "yyyy-MM-dd HH:mm:ss",     // 1997-01-07 00:00:00
                    "yyyy-MM-dd HH:mm:ss.fff"
                ];

            if (DateTime.TryParseExact(dateTimeStr, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsedDate))
            {
                return parsedDate.AddDays(daysToAdd).ToString("yyyy-MM-dd HH:mm:ss");
            }

            throw new FormatException($"Input string '{dateTimeStr}' was not in the expected format '{format}'.");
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
