using DataValidation.Core.Configuration;
using DataValidation.Core.Data;
using Microsoft.Data.SqlClient;
using SalesDW.Generator.DefectInjection;
using Serilog;
using static DataValidation.Core.Data.SqlModels;
using static SalesDW.Generator.DataHelpers;
using static SalesDW.Generator.DefectInjection.SQLDefectInjectionScripts;
using static SalesDW.Generator.SQLTemplates;

namespace SalesDW.Validation
{
    public static class DataValidationQuery
    {
        private static ValidationSettings _settings;

        private static ConnectionSettings _conn;

        private static RunSettings _runSettings;

        private static WarehouseOptions _warehouseOptions;

        /// <summary>The settings object ConnectionSettings. Available after CreateQADatabaseAndTable().</summary>
        public static ConnectionSettings Conn =>
            _conn ?? throw new InvalidOperationException("CreateQADatabaseAndTable() must be called first.");

        /// <summary>The settings object RunSettings. Available after CreateQADatabaseAndTable().</summary>
        public static RunSettings RunSettings =>
            _runSettings ?? throw new InvalidOperationException("CreateQADatabaseAndTable() must be called first.");

        public static WarehouseOptions WarehouseOptions =>
            _warehouseOptions ?? throw new InvalidOperationException("WarehouseOptions has not been loaded from configuration file.");

        /************************************************************************************/
        /*      DATABASE CREATION VERIFICATION
        /************************************************************************************/

        public static async Task DataCreation_GrainCheck_VerificationAsync()
        {
            try
            {
                _settings = SettingsLoader.Load();
                _warehouseOptions = _settings.WarehouseOptions;
                _conn = _settings.Connections;

                var sourceTable = _warehouseOptions.SourceTable;

                var grain = await SQLDataQueries.QuerySingleRowAsync(() => new SqlConnection(_conn.Target),
                    new SqlStep("Grain check", GrainCheck_Script(sourceTable)));
                int sourceLines = grain.Get<int>("SourceLines");
                int targetRows = grain.Get<int>("TargetRows");
                int duplicateKeys = grain.Get<int>("DuplicateKeys");
                Assert.IsTrue(sourceLines == targetRows && duplicateKeys == 0);

                Log.Information("Grain check for {sourceTable} -  SourceLines: {SourceLines}, TargetRows: {TargetRows}, DuplicateKeys: {DuplicateKeys}", sourceTable, sourceLines, targetRows, duplicateKeys);

                var targetTable = _warehouseOptions.TargetTable;

                grain = await SQLDataQueries.QuerySingleRowAsync(() => new SqlConnection(_conn.Target),
                    new SqlStep("Grain check", GrainCheck_Script(targetTable)));
                sourceLines = grain.Get<int>("SourceLines");
                targetRows = grain.Get<int>("TargetRows");
                duplicateKeys = grain.Get<int>("DuplicateKeys");
                Assert.IsTrue(sourceLines == targetRows && duplicateKeys == 0);

                Log.Information("Grain check for {targetTable} -  SourceLines: {SourceLines}, TargetRows: {TargetRows}, DuplicateKeys: {DuplicateKeys}", targetTable, sourceLines, targetRows, duplicateKeys);

            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during Grain Check verification: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task DataCreation_LookupDefaults_VerificationAsync()
        {
            try
            {
                var sourceTable = _warehouseOptions.SourceTable;

                var grain = await SQLDataQueries.QuerySingleRowAsync(() => new SqlConnection(_conn.Target), new SqlStep("Lookup Defaults", LookupDefaults_Script(sourceTable)));
                int UnknownCustomers = grain.Get<int>("UnknownCustomers");
                int Uncategorized = grain.Get<int>("Uncategorized");
                int Unassigned = grain.Get<int>("Unassigned");
                int UnknownShippers = grain.Get<int>("UnknownShippers");
                Assert.IsTrue(UnknownCustomers == 0 && Uncategorized == 0 && Unassigned == 0 && UnknownShippers == 0);

                Log.Information("Lookup Defaults in {sourceTable} -  UnknownCustomers: {UnknownCustomers}, Uncategorized: {Uncategorized}, Unassigned: {Unassigned}, UnknownShippers: {UnknownShippers}",
                    sourceTable, UnknownCustomers, Uncategorized, Unassigned, UnknownShippers);

                var targetTable = _warehouseOptions.TargetTable;

                grain = await SQLDataQueries.QuerySingleRowAsync(() => new SqlConnection(_conn.Target), new SqlStep("Lookup Defaults", LookupDefaults_Script(targetTable)));
                UnknownCustomers = grain.Get<int>("UnknownCustomers");
                Uncategorized = grain.Get<int>("Uncategorized");
                Unassigned = grain.Get<int>("Unassigned");
                UnknownShippers = grain.Get<int>("UnknownShippers");
                Assert.IsTrue(UnknownCustomers == 0 && Uncategorized == 0 && Unassigned == 0 && UnknownShippers == 0);

                Log.Information("Lookup Defaults in {targetTable} -  UnknownCustomers: {UnknownCustomers}, Uncategorized: {Uncategorized}, Unassigned: {Unassigned}, UnknownShippers: {UnknownShippers}",
                    targetTable, UnknownCustomers, Uncategorized, Unassigned, UnknownShippers);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during Lookup Defaults verification: {Message}", ex.Message);
                throw;
            }
        }

        /************************************************************************************/
        /*      DEFECTS VERIFICATION
        /************************************************************************************/

        public static async Task<int> ErrorsFound_InTarget_CountAsync(DefectType defectType)
        {
            try
            {
                switch (defectType)
                {
                    case DefectType.MissingRows:
                        return (await MissingRows_InSourceNotInTarget_QueryAsync()).Count();
                    case DefectType.DuplicateRows:
                        return (await DuplicateRows_InTable_QueryAsync(_warehouseOptions.TargetTable)).Count();
                    case DefectType.ExtraRows:
                        return (await ExtraRows_InTargetNotInSource_QueryAsync()).Count();
                    case DefectType.NumericDrift:
                        return (await NumericDrift_InTarget_QueryAsync()).Count();
                    case DefectType.Rounding:
                        return (await RoundingErrors_InTarget_QueryAsync()).Count();
                    case DefectType.Truncation:
                        return (await Truncation_InTarget_QueryAsync()).Count();
                    case DefectType.StringFormat:
                        return (await StringFormat_InTarget_QueryAsync()).Count();
                    case DefectType.DateShift:
                        return (await DateShift_InTarget_QueryAsync()).Count();
                    case DefectType.ColumnSwap:
                        return (await ColumnSwap_InTarget_QueryAsync()).Count();
                    case DefectType.UnexpectedNull:
                        return (await UnexpectedNull_InTarget_QueryAsync()).Count();
                    case DefectType.DefaultSubstitution:
                        return (await DefaultSubstitution_InTarget_QueryAsync()).Count();
                    case DefectType.OrphanedChild:
                        return (await OrphanedChild_InTarget_QueryAsync()).Count();
                    case DefectType.WrongLookup:
                        return (await WrongLookup_InTarget_QueryAsync()).Count();
                    case DefectType.RuleViolation:
                        return (await RuleViolation_InTarget_QueryAsync()).Count();
                    default:
                        throw new ArgumentOutOfRangeException(
                            nameof(defectType), defectType, "Unsupported defect type.");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during Errors Found count: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task MissingRows_InSourceNotInTarget_VerificationAsync(int expectedResults)
        {
            try
            {
                var missingRows = await MissingRows_InSourceNotInTarget_QueryAsync();

                Assert.IsTrue(missingRows.Count() == expectedResults,
                    $"The found count of missing rows: {missingRows.Count()} is not the expected count: {expectedResults}");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during Missing Rows verification: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task DuplicateRows_InTarget_VerificationAsync(int expectedResults)
        {
            try
            {
                var targetTable = _warehouseOptions.TargetTable;

                var duplicateRows = await DuplicateRows_InTable_QueryAsync(targetTable);

                Assert.IsTrue(duplicateRows.Count() == expectedResults,
                    $"The found count of duplicate rows: {duplicateRows.Count()} is not the expected count: {expectedResults}");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during Duplicate Rows verification: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task ExtraRows_InTarget_VerificationAsync(int expectedResults)
        {
            try
            {
                var duplicateRows = await ExtraRows_InTargetNotInSource_QueryAsync();

                Assert.IsTrue(duplicateRows.Count() == expectedResults,
                    $"The found count of duplicate rows: {duplicateRows.Count()} is not the expected count: {expectedResults}");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during Duplicate Rows verification: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task RoundingErrors_InTarget_VerificationAsync(int expectedResults)
        {
            try
            {
                var roundingErrorRows = await RoundingErrors_InTarget_QueryAsync();

                Assert.IsTrue(roundingErrorRows.Count() == expectedResults,
                    $"The found Rounding Errors rows: {roundingErrorRows.Count()} is not the expected count: {expectedResults}");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during Rounding Errors verification: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task NumericDrift_InTarget_VerificationAsync(int expectedResults)
        {
            try
            {
                var numericDriftRows = await NumericDrift_InTarget_QueryAsync();

                Assert.IsTrue(numericDriftRows.Count() == expectedResults,
                    $"The found Numeric Drift rows: {numericDriftRows.Count()} is not the expected count: {expectedResults}");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during Numeric Drift verification: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task Truncation_InTarget_VerificationAsync(int expectedResults)
        {
            try
            {
                var truncatedRows = await Truncation_InTarget_QueryAsync();

                Assert.IsTrue(truncatedRows.Count() == expectedResults,
                    $"The found Truncated rows: {truncatedRows.Count()} is not the expected count: {expectedResults}");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during Truncation verification: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task StringFormat_InTarget_VerificationAsync(int expectedResults)
        {
            try
            {
                var stringFormatRows = await StringFormat_InTarget_QueryAsync();

                Assert.IsTrue(stringFormatRows.Count() == expectedResults,
                    $"The found String Format rows: {stringFormatRows.Count()} is not the expected count: {expectedResults}");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during String Format verification: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task UnexpectedNull_InTarget_VerificationAsync(int expectedResults)
        {
            try
            {
                var unexpectedNullRows = await UnexpectedNull_InTarget_QueryAsync();

                Assert.IsTrue(unexpectedNullRows.Count() == expectedResults,
                    $"The found Unexpected Null rows: {unexpectedNullRows.Count()} is not the expected count: {expectedResults}");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during Unexpected Null verification: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task DefaultSubstitution_InTarget_VerificationAsync(int expectedResults)
        {
            try
            {
                var defaultSubstitutionRows = await DefaultSubstitution_InTarget_QueryAsync();

                Assert.IsTrue(defaultSubstitutionRows.Count() == expectedResults,
                    $"The found Default Substitution rows: {defaultSubstitutionRows.Count()} is not the expected count: {expectedResults}");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during Default Substitution verification: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task WrongLookup_InTarget_VerificationAsync(int expectedResults)
        {
            try
            {
                var wrongLookupRows = await WrongLookup_InTarget_QueryAsync();

                Assert.IsTrue(wrongLookupRows.Count() == expectedResults,
                    $"The found Wrong Lookup rows: {wrongLookupRows.Count()} is not the expected count: {expectedResults}");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during Wrong Lookup verification: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task OrphanedChild_InTarget_VerificationAsync(int expectedResults)
        {
            try
            {
                var orphanedChildRows = await OrphanedChild_InTarget_QueryAsync();

                Assert.IsTrue(orphanedChildRows.Count() == expectedResults,
                    $"The found Orphaned Child rows: {orphanedChildRows.Count()} is not the expected count: {expectedResults}");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during Orphaned Child verification: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task DateShift_InTarget_VerificationAsync(int expectedResults)
        {
            try
            {
                var dateShiftRows = await DateShift_InTarget_QueryAsync();

                Assert.IsTrue(dateShiftRows.Count() == expectedResults,
                    $"The found Date Shift rows: {dateShiftRows.Count()} is not the expected count: {expectedResults}");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during Date Shift verification: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task ColumnSwap_InTarget_VerificationAsync(int expectedResults)
        {
            try
            {
                var columnSwapRows = await ColumnSwap_InTarget_QueryAsync();

                Assert.IsTrue(columnSwapRows.Count() == expectedResults,
                    $"The found Column Swap rows: {columnSwapRows.Count()} is not the expected count: {expectedResults}");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during Column Swap verification: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task RuleViolation_InTarget_VerificationAsync(int expectedResults)
        {
            try
            {
                var ruleViolationRows = await RuleViolation_InTarget_QueryAsync();

                Assert.IsTrue(ruleViolationRows.Count() == expectedResults,
                    $"The found Rule Violation rows: {ruleViolationRows.Count()} is not the expected count: {expectedResults}");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during Rule Violation verification: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task Defects_InTarget_CountVerificationAsync(DefectManifest? defectManifest = default(DefectManifest))
        {
            await MissingRows_InSourceNotInTarget_VerificationAsync(defectManifest?.DefectCount(DefectType.MissingRows) ?? 0);
            await DuplicateRows_InTarget_VerificationAsync(defectManifest?.DefectCount(DefectType.DuplicateRows) ?? 0);
            await ExtraRows_InTarget_VerificationAsync(defectManifest?.DefectCount(DefectType.ExtraRows) ?? 0);
            await RoundingErrors_InTarget_VerificationAsync(defectManifest?.DefectCount(DefectType.Rounding) ?? 0);
            await NumericDrift_InTarget_VerificationAsync(defectManifest?.DefectCount(DefectType.NumericDrift) ?? 0);
            await Truncation_InTarget_VerificationAsync(defectManifest?.DefectCount(DefectType.Truncation) ?? 0);
            await StringFormat_InTarget_VerificationAsync(defectManifest?.DefectCount(DefectType.StringFormat) ?? 0);
            await UnexpectedNull_InTarget_VerificationAsync(defectManifest?.DefectCount(DefectType.UnexpectedNull) ?? 0);
            await DefaultSubstitution_InTarget_VerificationAsync(defectManifest?.DefectCount(DefectType.DefaultSubstitution) ?? 0);
            await WrongLookup_InTarget_VerificationAsync(defectManifest?.DefectCount(DefectType.WrongLookup) ?? 0);
            await OrphanedChild_InTarget_VerificationAsync(defectManifest?.DefectCount(DefectType.OrphanedChild) ?? 0);
            await DateShift_InTarget_VerificationAsync(defectManifest?.DefectCount(DefectType.DateShift) ?? 0);
            await ColumnSwap_InTarget_VerificationAsync(defectManifest?.DefectCount(DefectType.ColumnSwap) ?? 0);
            await RuleViolation_InTarget_VerificationAsync(defectManifest?.DefectCount(DefectType.RuleViolation) ?? 0);
        }

        /************************************************************************************/

        public static async Task<List<CompositeKey>> MissingRows_InSourceNotInTarget_QueryAsync()
        {
            try
            {
                var sourceTable = _warehouseOptions.SourceTable;
                var targetTable = _warehouseOptions.TargetTable;

                SqlExecutor sqlExecutor = new SqlExecutor(() => new SqlConnection(_conn.Source));

                var keyResult = await sqlExecutor.QueryAsync(
                        new SqlStep("MissingRows: in source, not in target", MissingRowsComparison_Script(sourceTable, targetTable)),
                        reader => new CompositeKey(
                        OrderId: reader.GetInt32(reader.GetOrdinal("OrderID")),
                        ProductId: reader.GetInt32(reader.GetOrdinal("ProductID"))
                    ));

                List<CompositeKey> compositeKeyList = keyResult.Rows.ToList();

                return compositeKeyList;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error retrieving composite keys from FactOrderLine: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task<List<CompositeKey>> ExtraRows_InTargetNotInSource_QueryAsync()
        {
            try
            {
                var sourceTable = _warehouseOptions.SourceTable;
                var targetTable = _warehouseOptions.TargetTable;

                SqlExecutor sqlExecutor = new SqlExecutor(() => new SqlConnection(_conn.Source));

                var keyResult = await sqlExecutor.QueryAsync(
                        new SqlStep("ExtraRows: in target, not in source", ExtraRowsComparison_Script(sourceTable, targetTable)),
                        reader => new CompositeKey(
                        OrderId: reader.GetInt32(reader.GetOrdinal("OrderID")),
                        ProductId: reader.GetInt32(reader.GetOrdinal("ProductID"))
                    ));

                List<CompositeKey> compositeKeyList = keyResult.Rows.ToList();

                return compositeKeyList;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error retrieving composite keys from FactOrderLine: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task<List<DuplicateKey>> DuplicateRows_InTable_QueryAsync(string table)
        {
            try
            {
                SqlExecutor sqlExecutor = new SqlExecutor(() => new SqlConnection(_conn.Source));

                var duplicates = await sqlExecutor.QueryAsync(
                    new SqlStep("DuplicateRows: same key more than once in target", DuplicateRows_Script(table)),
                    reader => new DuplicateKey(
                        reader.GetInt32(reader.GetOrdinal("OrderID")),
                        reader.GetInt32(reader.GetOrdinal("ProductID")),
                        reader.GetInt32(reader.GetOrdinal("Cnt"))));

                List<DuplicateKey> duplicatesList = duplicates.Rows.ToList();
                return duplicatesList;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error retrieving composite keys from FactOrderLine: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task<List<NumericDriftKey>> RoundingErrors_InTarget_QueryAsync()
        {
            try
            {
                var sourceTable = _warehouseOptions.SourceTable;
                var targetTable = _warehouseOptions.TargetTable;

                SqlExecutor sqlExecutor = new SqlExecutor(() => new SqlConnection(_conn.Source));

                var keyResult = await sqlExecutor.QueryAsync(
                        new SqlStep("Rounding Errors in target", RoundingRows_Scripts(sourceTable, targetTable)),
                        reader => new NumericDriftKey(
                        OrderId: reader.GetInt32(reader.GetOrdinal("OrderID")),
                        ProductId: reader.GetInt32(reader.GetOrdinal("ProductID")),
                        AffectedColumn: reader.GetString(reader.GetOrdinal("AffectedColumn")),
                        SourceValue: reader.GetDecimal(reader.GetOrdinal("SourceValue")),
                        TargetValue: reader.GetDecimal(reader.GetOrdinal("TargetValue"))
                    ));

                List<NumericDriftKey> compositeKeyList = keyResult.Rows.ToList();

                return compositeKeyList;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error retrieving rounding errors from FactOrderLine: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task<List<NumericDriftKey>> NumericDrift_InTarget_QueryAsync()
        {
            try
            {
                var sourceTable = _warehouseOptions.SourceTable;
                var targetTable = _warehouseOptions.TargetTable;

                SqlExecutor sqlExecutor = new SqlExecutor(() => new SqlConnection(_conn.Source));

                var keyResult = await sqlExecutor.QueryAsync(
                        new SqlStep("Numeric Drift in target", NumericDrift_Scripts(sourceTable, targetTable)),
                        reader => new NumericDriftKey(
                        OrderId: reader.GetInt32(reader.GetOrdinal("OrderID")),
                        ProductId: reader.GetInt32(reader.GetOrdinal("ProductID")),
                        AffectedColumn: reader.GetString(reader.GetOrdinal("AffectedColumn")),
                        SourceValue: reader.GetDecimal(reader.GetOrdinal("SourceValue")),
                        TargetValue: reader.GetDecimal(reader.GetOrdinal("TargetValue"))
                    ));

                List<NumericDriftKey> compositeKeyList = keyResult.Rows.ToList();

                return compositeKeyList;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error retrieving numeric drift errors from FactOrderLine: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task<List<Finding>> Truncation_InTarget_QueryAsync()
        {
            try
            {
                var sourceTable = _warehouseOptions.SourceTable;
                var targetTable = _warehouseOptions.TargetTable;

                SqlExecutor sqlExecutor = new SqlExecutor(() => new SqlConnection(_conn.Source));

                var temp = Truncation_Script(sourceTable, targetTable);

                var keyResult = await sqlExecutor.QueryAsync(
                        new SqlStep("Truncation in target", Truncation_Script(sourceTable, targetTable)),
                        reader => new Finding(
                        OrderId: reader.GetInt32(reader.GetOrdinal("OrderID")),
                        ProductId: reader.GetInt32(reader.GetOrdinal("ProductID")),
                        AffectedColumn: reader.GetString(reader.GetOrdinal("AffectedColumn")),
                        SourceValue: reader.GetString(reader.GetOrdinal("SourceValue")),
                        TargetValue: reader.GetString(reader.GetOrdinal("TargetValue"))
                    ));

                List<Finding> compositeKeyList = keyResult.Rows.ToList();

                return compositeKeyList;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error retrieving truncation errors from FactOrderLine: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task<List<Finding>> StringFormat_InTarget_QueryAsync()
        {
            try
            {
                var sourceTable = _warehouseOptions.SourceTable;
                var targetTable = _warehouseOptions.TargetTable;

                SqlExecutor sqlExecutor = new SqlExecutor(() => new SqlConnection(_conn.Source));

                var keyResult = await sqlExecutor.QueryAsync(
                        new SqlStep("String Format in target", StringFormat_Script(sourceTable, targetTable)),
                        reader => new Finding(
                        OrderId: reader.GetInt32(reader.GetOrdinal("OrderID")),
                        ProductId: reader.GetInt32(reader.GetOrdinal("ProductID")),
                        AffectedColumn: reader.GetString(reader.GetOrdinal("AffectedColumn")),
                        SourceValue: reader.GetString(reader.GetOrdinal("SourceValue")),
                        TargetValue: reader.GetString(reader.GetOrdinal("TargetValue"))
                    ));

                List<Finding> compositeKeyList = keyResult.Rows.ToList();

                return compositeKeyList;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error retrieving string format errors from FactOrderLine: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task<List<Finding>> UnexpectedNull_InTarget_QueryAsync()
        {
            try
            {
                var sourceTable = _warehouseOptions.SourceTable;
                var targetTable = _warehouseOptions.TargetTable;

                SqlExecutor sqlExecutor = new SqlExecutor(() => new SqlConnection(_conn.Source));

                var keyResult = await sqlExecutor.QueryAsync(
                        new SqlStep("String Format in target", UnexpectedNull_Script(sourceTable, targetTable)),
                        reader => new Finding(
                        OrderId: reader.GetInt32(reader.GetOrdinal("OrderID")),
                        ProductId: reader.GetInt32(reader.GetOrdinal("ProductID")),
                        AffectedColumn: reader.GetString(reader.GetOrdinal("AffectedColumn")),
                        SourceValue: reader.GetString(reader.GetOrdinal("SourceValue")),
                        TargetValue: reader.IsDBNull(reader.GetOrdinal("TargetValue"))
                             ? null
                             : reader.GetString(reader.GetOrdinal("TargetValue"))
                    ));

                List<Finding> compositeKeyList = keyResult.Rows.ToList();

                return compositeKeyList;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error retrieving Unexpected Null errors from FactOrderLine: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task<List<Finding>> DefaultSubstitution_InTarget_QueryAsync()
        {
            try
            {
                var sourceTable = _warehouseOptions.SourceTable;
                var targetTable = _warehouseOptions.TargetTable;

                SqlExecutor sqlExecutor = new SqlExecutor(() => new SqlConnection(_conn.Source));

                var keyResult = await sqlExecutor.QueryAsync(
                        new SqlStep("Default Substitution in target", DefaultSubstitution_Script(sourceTable, targetTable)),
                        reader => new Finding(
                        OrderId: reader.GetInt32(reader.GetOrdinal("OrderID")),
                        ProductId: reader.GetInt32(reader.GetOrdinal("ProductID")),
                        AffectedColumn: reader.GetString(reader.GetOrdinal("AffectedColumn")),
                        SourceValue: reader.GetString(reader.GetOrdinal("SourceValue")),
                        TargetValue: reader.GetString(reader.GetOrdinal("TargetValue"))
                    ));

                List<Finding> compositeKeyList = keyResult.Rows.ToList();

                return compositeKeyList;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error retrieving Default Substitution errors from FactOrderLine: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task<List<Finding>> WrongLookup_InTarget_QueryAsync()
        {
            try
            {
                var sourceTable = _warehouseOptions.SourceTable;
                var targetTable = _warehouseOptions.TargetTable;

                SqlExecutor sqlExecutor = new SqlExecutor(() => new SqlConnection(_conn.Source));

                var keyResult = await sqlExecutor.QueryAsync(
                        new SqlStep("Wrong Lookup in target", WrongLookup_Script(sourceTable, targetTable)),
                        reader => new Finding(
                        OrderId: reader.GetInt32(reader.GetOrdinal("OrderID")),
                        ProductId: reader.GetInt32(reader.GetOrdinal("ProductID")),
                        AffectedColumn: reader.GetString(reader.GetOrdinal("AffectedColumn")),
                        SourceValue: reader.GetString(reader.GetOrdinal("SourceValue")),
                        TargetValue: reader.GetString(reader.GetOrdinal("TargetValue"))
                    ));

                List<Finding> compositeKeyList = keyResult.Rows.ToList();

                return compositeKeyList;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error retrieving Wrong Lookup errors from FactOrderLine: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task<List<Finding>> OrphanedChild_InTarget_QueryAsync()
        {
            try
            {
                var sourceTable = _warehouseOptions.SourceTable;
                var targetTable = _warehouseOptions.TargetTable;

                SqlExecutor sqlExecutor = new SqlExecutor(() => new SqlConnection(_conn.Source));

                var keyResult = await sqlExecutor.QueryAsync(
                        new SqlStep("Orphaned Child in target", OrphanedChild_Script(sourceTable, targetTable)),
                        reader => new Finding(
                        OrderId: reader.GetInt32(reader.GetOrdinal("OrderID")),
                        ProductId: reader.GetInt32(reader.GetOrdinal("ProductID")),
                        AffectedColumn: reader.GetString(reader.GetOrdinal("AffectedColumn")),
                        SourceValue: reader.GetString(reader.GetOrdinal("SourceValue")),
                        TargetValue: reader.GetString(reader.GetOrdinal("TargetValue"))
                    ));

                List<Finding> compositeKeyList = keyResult.Rows.ToList();

                return compositeKeyList;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error retrieving Orphaned Child errors from FactOrderLine: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task<List<FindingDateTime>> DateShift_InTarget_QueryAsync()
        {
            try
            {
                var sourceTable = _warehouseOptions.SourceTable;
                var targetTable = _warehouseOptions.TargetTable;

                SqlExecutor sqlExecutor = new SqlExecutor(() => new SqlConnection(_conn.Source));

                var keyResult = await sqlExecutor.QueryAsync(
                        new SqlStep("Date Shift in target", DateShift_Script(sourceTable, targetTable)),
                        reader => new FindingDateTime(
                        OrderId: reader.GetInt32(reader.GetOrdinal("OrderID")),
                        ProductId: reader.GetInt32(reader.GetOrdinal("ProductID")),
                        AffectedColumn: reader.GetString(reader.GetOrdinal("AffectedColumn")),
                        SourceValue: reader.GetDateTime(reader.GetOrdinal("SourceValue")),
                        TargetValue: reader.GetDateTime(reader.GetOrdinal("TargetValue"))
                    ));

                List<FindingDateTime> compositeKeyList = keyResult.Rows.ToList();

                return compositeKeyList;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error retrieving Date Shift errors from FactOrderLine: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task<List<ColumnSwapSpec>> ColumnSwap_InTarget_QueryAsync()
        {
            try
            {
                var sourceTable = _warehouseOptions.SourceTable;
                var targetTable = _warehouseOptions.TargetTable;

                SqlExecutor sqlExecutor = new SqlExecutor(() => new SqlConnection(_conn.Source));

                var keyResult = await sqlExecutor.QueryAsync(
                        new SqlStep("Column Swap in target", ColumnSwap_Script(sourceTable, targetTable)),
                        reader => new ColumnSwapSpec(
                        OrderId: reader.GetInt32(reader.GetOrdinal("OrderID")),
                        ProductId: reader.GetInt32(reader.GetOrdinal("ProductID")),
                        SourceColumn: reader.GetString(reader.GetOrdinal("SourceColumn")),
                        TargetColumn: reader.GetString(reader.GetOrdinal("TargetColumn")),
                        SourceValue: reader.GetDateTime(reader.GetOrdinal("SourceValue")),
                        TargetValue: reader.GetDateTime(reader.GetOrdinal("TargetValue"))
                    ));

                List<ColumnSwapSpec> compositeKeyList = keyResult.Rows.ToList();

                return compositeKeyList;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error retrieving Date Shift errors from FactOrderLine: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task<List<RuleViolationSpec>> RuleViolation_InTarget_QueryAsync()
        {
            try
            {
                var sourceTable = _warehouseOptions.SourceTable;
                var targetTable = _warehouseOptions.TargetTable;

                SqlExecutor sqlExecutor = new SqlExecutor(() => new SqlConnection(_conn.Source));

                var keyResult = await sqlExecutor.QueryAsync(
                        new SqlStep("Date Shift in target", RuleViolation_Script(sourceTable, targetTable)),
                        reader => new RuleViolationSpec(
                        OrderId: reader.GetInt32(reader.GetOrdinal("OrderID")),
                        ProductId: reader.GetInt32(reader.GetOrdinal("ProductID")),
                        Quantity: Convert.ToInt32(reader.GetValue(reader.GetOrdinal("Quantity"))),
                        UnitPrice: reader.GetDecimal(reader.GetOrdinal("UnitPrice")),
                        DiscountPct: reader.GetDecimal(reader.GetOrdinal("DiscountPct"))
                    ));

                List<RuleViolationSpec> compositeKeyList = keyResult.Rows.ToList();

                return compositeKeyList;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error retrieving Rule Violation errors from FactOrderLine: {Message}", ex.Message);
                throw;
            }
        }

        /************************************************************************************/
    }
}
