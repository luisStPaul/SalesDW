using Bogus;
using Dapper;
using DataValidation.Core.Configuration;
using DataValidation.Core.Data;
using Microsoft.Data.SqlClient;
using Microsoft.SqlServer.Management.Common;
using Npgsql;
using SalesDW.Generator.DefectInjection;
using Serilog;
using System.Data;
using System.Text.Json;
using Testcontainers.PostgreSql;
using static DataValidation.Core.Data.SqlModels;
using static SalesDW.Generator.NorthwindDataHelpers;
using static SalesDW.Generator.SqlServerDdl;
using static SalesDW.Generator.SQLTemplates;
using ConfigurationSettings = DataValidation.Core.Configuration;

namespace SalesDW.Generator
{
    public static class DataHelpers
    {
        private static ValidationSettings _settings;

        private static ConfigurationSettings.ConnectionSettings _conn;

        private static RunSettings _runSettings;

        private static WarehouseOptions _warehouseOptions;

        private static string _sourceTable;

        private static string _targetTable;

        public static void CreateQADatabase()
        {
            using var connection = new SqlConnection(_conn.Master);
            connection.Open();
            string createDbQuery = @"
                IF NOT EXISTS (SELECT * FROM sys.databases WHERE name = 'DataWarehouseQA')
                BEGIN
                    CREATE DATABASE DataWarehouseQA;
                END";
            using var command = new SqlCommand(createDbQuery, connection);
            command.ExecuteNonQuery();

            _sourceTable = _warehouseOptions.SourceTable;
            _targetTable = _warehouseOptions.TargetTable;
        }

        public static async Task CreateTableInQADatabaseAsync(string tableName, ColumnDef[] columns, IReadOnlyList<string> primaryKey)
        {
            var steps = new[]
            {
                SqlServerDdl.CreateTable(
                tableName,
                columns,
                primaryKey: primaryKey,
                ifExists: IfTableExists.Skip)
            };

            if (primaryKey is { Count: > 0 })
            {
                var names = columns.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var missing = primaryKey.Where(k => !names.Contains(k)).ToList();
                if (missing.Count > 0)
                    throw new ArgumentException(
                        $"CreateTable({tableName}): primary key column(s) not defined: {string.Join(", ", missing)}. " +
                        $"Columns are: {string.Join(", ", names)}");
            }

            var dupes = columns.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                   .Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            if (dupes.Count > 0)
                throw new ArgumentException($"CreateTable({tableName}): duplicate column(s): {string.Join(", ", dupes)}");

            var results = await DbExecutor.ExecuteStepsAsync(
                () => new SqlConnection(_conn.Results), steps);

            foreach (var r in results)
                Console.WriteLine($"{r.Description}: {r.RowsAffected}");

        }

        public static async Task CreateQADatabaseAndTableAsync()
        {
            Log.Information("Verifying QA database and tables exist. Otherwise, create them.");
            _settings = SettingsLoader.Load();

            _conn = _settings.Connections;
            _runSettings = _settings.Run;

            // Persistent results DB: create if missing, never dropped
            await EnsureExistsAsync(_conn.Results);
            await DbExecutor.ExecuteStepsAsync(() => new SqlConnection(_conn.Results), resultsSchema);
        }

        public static async Task CreateFactOrderLineTableAsync()
        {
            Log.Information("Creating FactOrderLine table in QA database.");
            await DbExecutor.ExecuteStepsAsync(() => new SqlConnection(_conn.Source), factOrderLineSchema);
        }

        public static async Task CreateFactOrderLineTableAsync(string destinationTable)
        {
            Log.Information($"Creating {destinationTable} table in QA database.");
            await DbExecutor.ExecuteStepsAsync(() => new SqlConnection(_conn.Source), GetFactOrderLineTableSchema(destinationTable));
        }

        public static async Task CreateFactOrderLineStagingTableAsync()
        {
            Log.Information("Creating FactOrderLine staging table in Northwind database.");
            var dbName = new SqlConnectionStringBuilder(_conn.Source).InitialCatalog;

            try
            {
                using (var connection = new SqlConnection(_conn.Source))
                {
                    connection.Open();
                    using var cmd = new SqlCommand(Create_FactOrderLine_StagingTable_Script, connection);
                    await cmd.ExecuteNonQueryAsync();
                    Log.Information($"Staging Table \"dbo.vw_Map_FactOrderLine\" in {dbName} database created successfully.");
                }
            }
            catch (Exception ex)
            {
                Log.Error($"Error creating 'Staging Table FactOrderLine' in {dbName} database: {ex.Message}");
                throw;
            }
        }

        public static async Task LoadFactOrderLineFromStagingTableAsync(string destinationTable)
        {
            Log.Information("Loading FactOrderLine table from Staging table in Northwind database.");
            var dbName = new SqlConnectionStringBuilder(_conn.Source).InitialCatalog;

            try
            {
                using (var connection = new SqlConnection(_conn.Source))
                {
                    connection.Open();
                    using var cmd = new SqlCommand(Load_FactOrderLine_From_Staging_Script(destinationTable), connection);
                    cmd.ExecuteNonQuery();
                    Log.Information($"FactOrderLine table loaded successfully from Staging table in {dbName} database.");
                }
            }
            catch (Exception ex)
            {
                Log.Error($"Error loading 'FactOrderLine' table from Staging table in {dbName} database: {ex.Message}");
                throw;
            }
        }

        /// <summary>
        /// Deletes the Northwind database from the local SQL Server instance if it exists.
        /// </summary>
        /// <remarks>Connects to the 'master' database, forces single-user mode on Northwind to terminate
        /// active connections, and drops the database. Update the server name in the connection string as
        /// needed.</remarks>
        public static void DeleteNorthwindDatabase()
        {
            // Connect to 'master' since you cannot drop a database you are currently connected to.
            // Update the Server name as necessary (e.g., "localhost\\SQLEXPRESS").
            string connectionString = _conn.Master ?? throw new InvalidOperationException("Master connection string is not configured.");

            string dropScript = Drop_NorthwindDatabase_Script;

            try
            {
                using (SqlConnection connection = new SqlConnection(connectionString))
                {
                    connection.Open();

                    using (SqlCommand command = new SqlCommand(dropScript, connection))
                    {
                        command.ExecuteNonQuery();
                        Console.WriteLine("Northwind database deleted successfully.");
                    }
                }

                Log.Information("Northwind database deleted successfully.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error deleting database: {ex.Message}");
                Log.Error("Error deleting Northwind database: {Message}", ex.Message);
            }
        }

        /// <summary>
        /// Drops and recreates the Northwind database, then executes the instnwnd.sql script using SQL Server
        /// Management Objects (SMO).
        /// Note: The official script contains "GO" batches. This requires that the user splits the script into 
        /// batches or uses SMO to execute the script properly.
        /// </summary>
        /// <remarks>Requires the instnwnd.sql script to be present in the application's base directory.
        /// Assumes a local SQL Server instance with trusted connection.</remarks>
        public static void ResetNorthwindDatabaseWithSMO()
        {
            string populateScriptPath = Path.Combine(AppContext.BaseDirectory, "instnwnd.sql");
            string populateScript = File.ReadAllText(populateScriptPath);

            var createScript = Create_Database_Script.Replace("{0}", "Northwind");

            ResetDatabaseWithSMO(_conn.Source, createScript, populateScript);
        }

        public static void ResetDatabaseWithSMO(string connectionString, string createDatabaseScript, string populateDatabaseScript)
        {
            // 1. Validate that the database can be dropped
            var dbName = new SqlConnectionStringBuilder(connectionString).InitialCatalog;
            if (DatabaseCanBeDropped(connectionString, _conn.Results, _conn.Master))
            {
                Log.Error($"Refusing to drop protected database '{dbName}'.");
                throw new InvalidOperationException($"Refusing to drop protected database '{dbName}'.");
            }

            // 2. Drop and recreate the empty database
            try
            {
                using (var connection = new SqlConnection(_conn.Master))
                {
                    connection.Open();
                    using var cmd = new SqlCommand(createDatabaseScript, connection);
                    cmd.ExecuteNonQuery();
                    Log.Information($"{dbName} database created successfully.");
                }
            }
            catch (Exception ex)
            {
                Log.Error($"Error creating database '{dbName}': {ex.Message}");
                throw;
            }

            // 3. Run the script to populate the database (SMO handles GO batches)
            try
            {
                using (var conn = new SqlConnection(connectionString))
                {
                    var serverConnection = new ServerConnection(conn);
                    serverConnection.ExecuteNonQuery(populateDatabaseScript);
                    Log.Information($"{dbName} database populated successfully.");
                }
            }
            catch (Exception ex)
            {
                Log.Error($"Error populating database '{dbName}': {ex.Message}");
                throw;
            }
        }

        public static bool DatabaseCanBeDropped(string connectionString, string protectedConnectionString, string masterConnectionString)
        {
            var bool1 = string.Equals(connectionString, protectedConnectionString, StringComparison.OrdinalIgnoreCase);
            var bool2 = string.Equals(connectionString, masterConnectionString, StringComparison.OrdinalIgnoreCase);

            return bool1 || bool2;
        }

        /// <summary>
        /// Adds and populates the CreatedAt and ModifiedAt columns required by the Northwind tables.
        /// </summary>
        public static async Task InsertColumnsIntoTablesAsync(string effectiveSeed = "")
        {
            try
            {
                Console.WriteLine("Adding and populating CreatedAt column on Customers table...");
                await CustomersTable_AddAndPopulateCreadtedAtColumnAsync(effectiveSeed);

                Console.WriteLine("Adding and populating ModifiedAt column on Orders table...");
                await OrdersTable_AddAndPopulateModifiedAtColumnsAsync(effectiveSeed);

                Console.WriteLine("Adding and populating CreatedAt column on OrderDetails table...");
                await OrderDetailsTable_AddAndPopulateCreatedAtColumnsAsync(effectiveSeed);

                Console.WriteLine("Adding and populating ModifiedAt column on Products table...");
                await ProductsTable_AddAndPopulateModifiedAtColumnAsync(effectiveSeed);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error inserting columns into tables: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task BuildBaselinesAsync(string effectiveSeed = "")
        {
            try
            {
                Log.Information($"Baseline hashes for seed {effectiveSeed}");
                await CustomersTable_AddAndPopulateCreadtedAtColumnAsync(effectiveSeed);
                await OrdersTable_AddAndPopulateModifiedAtColumnsAsync(effectiveSeed);
                await OrderDetailsTable_AddAndPopulateCreatedAtColumnsAsync(effectiveSeed);
                await ProductsTable_AddAndPopulateModifiedAtColumnAsync(effectiveSeed);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error building and hashing Northwind tables: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task CreateAndPopulateFlatValidationTableAsync()
        {
            try
            {
                Console.WriteLine("Creating and loading Flat Validation table ...");

                await CreateFactOrderLineStagingTableAsync();

                ////await CreateFactOrderLineTableAsync();

                ////await LoadFactOrderLineFromStagingTableAsync("dbo.FactOrderLine");

                _warehouseOptions = _settings.WarehouseOptions;
                var sourceTable = _warehouseOptions.SourceTable;

                await CreateFactOrderLineTableAsync(sourceTable);

                await LoadFactOrderLineFromStagingTableAsync(sourceTable);

                var targetTable = _warehouseOptions.TargetTable;

                await CreateFactOrderLineTableAsync(targetTable);

                await LoadFactOrderLineFromStagingTableAsync(targetTable);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error creating and loading Flat Validation table: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task<BaselineHashes> BuildAndHashAsync(int seed)
        {
            try
            {
                //await BuildBaselines(seed.ToString());   // replace with however you invoke the Generator

                await InsertColumnsIntoTablesAsync(seed.ToString());

                using var conn = new SqlConnection(_conn.Source);
                BaselineHashes baselineHashes = conn.QuerySingle<BaselineHashes>(HashSql);

                Log.Information($"Baseline hashes for seed {seed}: Customers={baselineHashes.Customers}, OrderDetails={baselineHashes.OrderDetails}, Orders={baselineHashes.Orders}, Products={baselineHashes.Products}");
                return baselineHashes;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error building and hashing Northwind tables for seed {Seed}: {Message}", seed, ex.Message);
                throw;
            }
        }


        // Strongly-typed model representing your merged schema layout
        public class MergedOrderRow
        {
            public int order_id { get; set; }
            public string customer_id { get; set; } = string.Empty;
            public int product_id { get; set; }
            public decimal freight { get; set; }
        }

        /// <summary>
        /// Starts a PostgreSQL container using Docker, initializes the database, creates an experimental table with a
        /// data mutation, audits for discrepancies, and cleans up the container.
        /// </summary>
        /// <remarks>Intended for integration testing and data auditing scenarios using dynamically
        /// provisioned PostgreSQL containers.</remarks>
        /// <returns>A task representing the asynchronous operation.</returns>
        public static async Task SpinUpPostgreSQLAsync()
        {
            Console.WriteLine("🚀 Spinning up PostgreSQL container dynamically via Docker...");

            // 1. Define and start the PostgreSQL Testcontainer
            // This maps the local northwind-source.sql file straight to the auto-init folder in Postgres
            var postgresContainer = new PostgreSqlBuilder()
                .WithImage("postgres:16-alpine")
                .WithDatabase("northwind_audit")
                .WithUsername("postgres")
                .WithPassword("supersecretpassword")
                .WithBindMount(
                    Path.Combine(AppContext.BaseDirectory, "instnwnd.sql"),
                    "/docker-entrypoint-initdb.d/01-northwind-source.sql")
                .Build();

            await postgresContainer.StartAsync();
            Console.WriteLine("✅ Container is running dynamically!");

            string connectionString = postgresContainer.GetConnectionString();

            try
            {
                using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync();

                // 2. Simulate creating your experimental target table
                // We intentionally introduce a "faulty" copy by mutating a value (setting freight to 999.99 for Order 10248)
                Console.WriteLine("\n🛠️ Creating your experimental target table with a faulty mutation...");
                await connection.ExecuteAsync(@"
                CREATE TABLE experimental_merged_orders AS 
                SELECT o.order_id, o.customer_id, d.product_id, o.freight
                FROM orders o
                JOIN order_details d ON o.order_id = d.order_id;
                
                -- Simulate a discrepancy data error
                UPDATE experimental_merged_orders 
                SET freight = 999.99 
                WHERE order_id = 10248;
            ");

                // 3. Programmatically extract the clean baseline directly via C#
                Console.WriteLine("📥 Fetching pristine source data from the container...");
                var cleanSourceData = (await connection.QueryAsync<MergedOrderRow>(@"
                SELECT o.order_id, o.customer_id, d.product_id, o.freight
                FROM orders o
                JOIN order_details d ON o.order_id = d.order_id
            ")).ToList();

                // 4. Programmatically extract your target experimental data
                Console.WriteLine("📥 Fetching experimental data from the target table...");
                var targetData = (await connection.QueryAsync<MergedOrderRow>(@"
                SELECT order_id, customer_id, product_id, freight 
                FROM experimental_merged_orders
            ")).ToDictionary(row => $"{row.order_id}_{row.product_id}"); // Key by composite business ID

                // 5. Audit and catch the discrepancies using C# LINQ
                Console.WriteLine("\n🔍 Auditing records for discrepancies...");
                int discrepancyCount = 0;

                foreach (var cleanRow in cleanSourceData)
                {
                    string key = $"{cleanRow.order_id}_{cleanRow.product_id}";

                    if (!targetData.TryGetValue(key, out var targetRow))
                    {
                        Console.WriteLine($"❌ Missing Record: Order {cleanRow.order_id}, Product {cleanRow.product_id} is missing in target database.");
                        discrepancyCount++;
                    }
                    else if (cleanRow.freight != targetRow.freight)
                    {
                        Console.WriteLine($"❌ Faulty Data: Order {cleanRow.order_id}, Product {cleanRow.product_id} has mismatched Freight! (Source: {cleanRow.freight} vs Target: {targetRow.freight})");
                        discrepancyCount++;
                    }
                }

                Console.WriteLine($"\n📋 Audit Complete. Found {discrepancyCount} discrepancy issue(s).");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"An error occurred during execution: {ex.Message}");
            }
            finally
            {
                // 6. Automatically dispose and completely destroy the container when done
                Console.WriteLine("\n🧹 Cleaning up Docker environment...");
                await postgresContainer.StopAsync();
                await postgresContainer.DisposeAsync();
                Console.WriteLine("👋 Container stopped and removed cleanly.");
            }
        }

        /************************************************************************************/
        /*      ENLARGED TABLES CREATION  
        /************************************************************************************/

        public static async Task CustomersTable_AddAndPopulateCreadtedAtColumnAsync(string effectiveSeed = "")
        {
            const string Baseline = "dbo.Customers_Baseline";
            if (string.IsNullOrWhiteSpace(effectiveSeed))
            {
                effectiveSeed = _runSettings.EffectiveSeed.ToString();
            }

            try
            {
                var steps = new List<SqlStep>()
                {
                    SqlServerDdl.DropTableIfExists(Baseline),
                    SqlServerDdl.CopyTable("dbo.Customers", Baseline, ifExists: IfTableExists.Drop),
                    SqlServerDdl.AddColumn(Baseline, "CreatedAt", "datetime2(3)",
                                           notNull: true, defaultSql: "SYSUTCDATETIME()"),
                    BackfillTable(table: Baseline,
                        column: "CreatedAt",
                        maxSecondsBefore: 365 * 86400,
                        fallbackDate: new DateTime(1996, 7, 4),
                        template: Set_Customers_CreatedAt_Template,
                        "dbo.Orders",
                        effectiveSeed,
                        "N'Customers_Baseline.CreatedAt'")
                };

                var results = await DbExecutor.ExecuteStepsAsync(
                    () => new SqlConnection(_conn.Source), steps);

                foreach (var r in results)
                    Console.WriteLine($"{r.Description}: {r.RowsAffected}");

                var tempp = JsonSerializer.Serialize(steps);

                Log.Information($"Successfully added and populated CreatedAt column in Customers table.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error during Customers table modification: {ex.Message}");
                Log.Error(ex, "Error adding and populating CreatedAt column on Customers table: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task OrdersTable_AddAndPopulateModifiedAtColumnsAsync(string effectiveSeed = "")
        {
            const string Baseline = "dbo.Orders_Baseline";
            if (string.IsNullOrWhiteSpace(effectiveSeed))
            {
                effectiveSeed = _runSettings.EffectiveSeed.ToString();
            }

            try
            {
                var steps = new List<SqlStep>()
                {
                    SqlServerDdl.DropTableIfExists(Baseline),
                    SqlServerDdl.CopyTable("dbo.Orders", Baseline, ifExists: IfTableExists.Drop),
                    SqlServerDdl.AddColumn(Baseline, "CreatedAt", "datetime2(3)",
                                           notNull: true, defaultSql: "SYSUTCDATETIME()"),
                    BackfillTable(table: Baseline,
                        column: "CreatedAt",
                        maxSecondsBefore: 365 * 86400,
                        fallbackDate: new DateTime(1996, 7, 4),
                        template: Set_Orders_CreatedAt_Template,
                        "OrderDate",
                        effectiveSeed,
                        "N'Orders_Baseline.CreatedAt'")
                };

                var results = await DbExecutor.ExecuteStepsAsync(
                    () => new SqlConnection(_conn.Source), steps);

                foreach (var r in results)
                    Console.WriteLine($"{r.Description}: {r.RowsAffected}");

                steps = new List<SqlStep>()
                {
                    SqlServerDdl.AddColumn(Baseline, "ModifiedAt", "datetime2(3)",
                                           notNull: true, defaultSql: "SYSUTCDATETIME()"),
                    BackfillTable(table: Baseline,
                        column: "ModifiedAt",
                        maxSecondsBefore: 500000,
                        fallbackDate: new DateTime(1996, 7, 4),
                        template: Set_Orders_ModifiedAt_Template,
                        "CreatedAt",
                        effectiveSeed,
                        "N'Orders_Baseline.ModifiedAt'")
                };

                results = await DbExecutor.ExecuteStepsAsync(
                    () => new SqlConnection(_conn.Source), steps);

                foreach (var r in results)
                    Console.WriteLine($"{r.Description}: {r.RowsAffected}");

                Log.Information($"Successfully added and populated CreatedAt and ModifiedAt columns on Orders table.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error during Orders table modification: {ex.Message}");
                Log.Error(ex, "Error adding and populating CreatedAt and ModifiedAt columns on Orders table: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task OrderDetailsTable_AddAndPopulateCreatedAtColumnsAsync(string effectiveSeed = "")
        {
            const string Baseline = "dbo.OrderDetails_Baseline";
            if (string.IsNullOrWhiteSpace(effectiveSeed))
            {
                effectiveSeed = _runSettings.EffectiveSeed.ToString();
            }

            try
            {
                var steps = new List<SqlStep>()
                {
                    SqlServerDdl.DropTableIfExists(Baseline),
                    SqlServerDdl.CopyTable("dbo.OrderDetails", Baseline, ifExists: IfTableExists.Drop),
                    SqlServerDdl.AddColumn(Baseline, "CreatedAt", "datetime2(3)",
                                           notNull: true, defaultSql: "SYSUTCDATETIME()"),
                    BackfillTable(table: Baseline,
                        column: "CreatedAt",
                        maxSecondsBefore: 500000,
                        fallbackDate: new DateTime(1996, 7, 4),
                        template: Set_OrderDetails_CreatedAt_Template,
                        "dbo.Orders_Baseline",
                        "OrderID",
                        effectiveSeed,
                        "N'OrderDetails_Baseline.CreatedAt'")
                };

                var results = await DbExecutor.ExecuteStepsAsync(
                    () => new SqlConnection(_conn.Source), steps);

                foreach (var r in results)
                    Console.WriteLine($"{r.Description}: {r.RowsAffected}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error during OrderDetails table modification: {ex.Message}");
                Log.Error(ex, "Error adding and populating CreatedAt column on OrderDetails table: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task ProductsTable_AddAndPopulateModifiedAtColumnAsync(string effectiveSeed = "")
        {
            const string Baseline = "dbo.Products_Baseline";
            if (string.IsNullOrWhiteSpace(effectiveSeed))
            {
                effectiveSeed = _runSettings.EffectiveSeed.ToString();
            }

            try
            {
                var steps = new List<SqlStep>()
                {
                    SqlServerDdl.DropTableIfExists(Baseline),
                    SqlServerDdl.CopyTable("dbo.Products", Baseline, ifExists: IfTableExists.Drop),
                    SqlServerDdl.AddColumn(Baseline, "ModifiedAt", "datetime2(3)",
                                           notNull: true, defaultSql: "SYSUTCDATETIME()"),
                    BackfillTable(table: Baseline,
                        column: "ModifiedAt",
                        maxSecondsBefore: 365 * 86400,
                        fallbackDate: new DateTime(1996, 7, 4),
                        template: Set_Products_ModifiedAt_Template,
                        effectiveSeed,
                        "N'Products_Baseline.ModifiedAt'")
                };

                var results = await DbExecutor.ExecuteStepsAsync(
                    () => new SqlConnection(_conn.Source), steps);

                foreach (var r in results)
                    Console.WriteLine($"{r.Description}: {r.RowsAffected}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error during Products table modification: {ex.Message}");
                Log.Error(ex, "Error adding and populating ModifiedAt column on Products table: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task<List<CompositeKey>> GetCompositeKeys_FromFactOrderLineAsync()
        {
            try
            {
                SqlExecutor sqlExecutor = new SqlExecutor(() => new SqlConnection(_conn.Source));

                var keyResult = await sqlExecutor.QueryAsync(
                        new SqlStep("Script for Composite Keys from FactOrderLine", Get_CompositeKeys_Script(_warehouseOptions.TargetTable)),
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

        public static async Task<string> GetRandomCustomerNameAsync(int seed, string CustomerID)
        {
            try
            {
                SqlExecutor sqlExecutor = new SqlExecutor(() => new SqlConnection(_conn.Source));

                var parameters = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["@CustomerID"] = CustomerID,
                    ["@Seed"] = seed
                };

                var randomCustomerNameResult = await sqlExecutor.QueryAsync(
                    new SqlStep("Get Random Customer Name", SQLDefectInjectionScripts.BusinessLogic_RandomCustomerName_Template, parameters),
                    reader => reader.GetString(reader.GetOrdinal("CustomerName")));

                return randomCustomerNameResult.Rows.ToList()[0];
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error retrieving random customer name: {Message}", ex.Message);
                throw;
            }
        }

        public static async Task<string> GetOrphanedChildAsync(Random rng, string tableName)
        {
            try
            {
                SqlExecutor sqlExecutor = new SqlExecutor(() => new SqlConnection(_conn.Source));

                var f = new Faker("en_US") { Random = new Randomizer(rng.Next()) };
                var employeeName = Truncate(f.Name.FullName(), 40);
                bool isValid = false;

                while (!isValid)
                {
                    var parameters = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["@EmployeeName"] = employeeName
                    };

                    var valueEmployeeName = await sqlExecutor.QueryAsync(
                        new SqlStep("Verify Employee Name is NOT among existing employees", SQLDefectInjectionScripts.BusinessLogic_OrphanedChild_Template, parameters),
                        reader => reader.GetInt32(reader.GetOrdinal("ExistingCount")));

                    if (int.Parse(valueEmployeeName.Rows.ToList()[0].ToString()) == 0)
                    {
                        isValid = true;
                    }
                    else
                    {
                        employeeName = Truncate(f.Name.FullName(), 40);
                    }
                }

                return employeeName;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error retrieving random customer name: {Message}", ex.Message);
                throw;
            }
        }

        /************************************************************************************/

        public record DuplicateKey(int OrderId, int ProductId, int Count);

        public record NumericDriftKey(int OrderId, int ProductId, string AffectedColumn, decimal SourceValue, decimal TargetValue);

        public record ColumnSpec(string Name, Type Type);

        public record Finding(int OrderId, int ProductId, string AffectedColumn, string? SourceValue, string? TargetValue);

        public record FindingDateTime(int OrderId, int ProductId, string AffectedColumn, DateTime SourceValue, DateTime TargetValue);

        public record ColumnSwapSpec(int OrderId, int ProductId, string SourceColumn, string TargetColumn, DateTime SourceValue, DateTime TargetValue);

        public record RuleViolationSpec(int OrderId, int ProductId, int Quantity, decimal UnitPrice, decimal DiscountPct);

        public static string Truncate(string? value, int maxLength)
        {
            if (string.IsNullOrEmpty(value) || maxLength <= 0)
            {
                return value == null ? string.Empty : string.Empty; // Or return value if null
            }

            return value.Length <= maxLength ? value : value.Substring(0, maxLength);
        }
    }
}

