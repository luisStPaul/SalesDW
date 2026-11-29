using Bogus;
using Dapper;
using DataValidation.Core.Configuration;
using DataValidation.Core.Data;
using Microsoft.Data.SqlClient;
using Microsoft.SqlServer.Management.Common;
using Npgsql;
using NUnit.Framework;
using SalesDW.Generator.DefectInjection;
using Serilog;
using System.Data;
using System.Text.Json;
using Testcontainers.PostgreSql;
using static DataValidation.Core.Data.SqlModels;
using static SalesDW.Generator.DefectInjection.SQLDefectInjectionScripts;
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

        /// <summary>The settings object ConnectionSettings. Available after CreateQADatabaseAndTable().</summary>
        public static ConfigurationSettings.ConnectionSettings Conn =>
            _conn ?? throw new InvalidOperationException("CreateQADatabaseAndTable() must be called first.");

        /// <summary>The settings object RunSettings. Available after CreateQADatabaseAndTable().</summary>
        public static RunSettings RunSettings =>
            _runSettings ?? throw new InvalidOperationException("CreateQADatabaseAndTable() must be called first.");

        public static WarehouseOptions WarehouseOptions =>
            _warehouseOptions ?? throw new InvalidOperationException("WarehouseOptions has not been loaded from configuration file.");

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
        /// Drops and recreates the Northwind database using the official creation script.
        /// </summary>
        /// <remarks>Requires the 'instnwnd.sql' script to be present in the project directory. Existing
        /// connections to the Northwind database are forcibly closed before dropping.</remarks>
        public static void ResetDatabase(string connectionString, string databaseCreationScript, string populateDatabaseScript)
        {

            // 1. Validate that the database can be dropped
            var dbName = new SqlConnectionStringBuilder(connectionString).InitialCatalog;
            if (DatabaseCanBeDropped(connectionString, _conn.Results, _conn.Master))
                throw new InvalidOperationException($"Refusing to drop protected database '{dbName}'.");

            using (var connection = new SqlConnection(_conn.Master))
            {
                connection.Open();

                // 1. Kick users out and Drop
                string dropQuery = @"
                    IF EXISTS (SELECT * FROM sys.databases WHERE name = 'Northwind')
                    BEGIN
                        ALTER DATABASE Northwind SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                        DROP DATABASE Northwind;
                    END";

                using (var command = new SqlCommand(dropQuery, connection))
                {
                    command.ExecuteNonQuery();
                }

                // 2. Read and run the official creation script
                // (Assuming you have downloaded 'instnwnd.sql' locally to your project directory)
                string scriptText = File.ReadAllText("instnwnd.sql");

                // Note: The official script contains "GO" batches. 
                // You can split by "GO" or use a library like Microsoft.SqlServer.SqlManagementObjects (SMO) 
                // to execute scripts with batches easily.
                using (var command = new SqlCommand(databaseCreationScript, connection))
                {
                    command.ExecuteNonQuery();
                }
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


        //// Strongly-typed model representing your merged schema layout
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

        public static async Task CreateFlatValidationTableAsync()
        {
            ////await CreateFactOrderLineStagingTableAsync();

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

        public static async Task DropTable_DeleteTableIfExistsAsync(string tableName)
        {
            try
            {
                var steps = new[]
                {
                    SqlServerDdl.DropTableIfExists(tableName),
                };

                var results = await DbExecutor.ExecuteStepsAsync(
                    () => new SqlConnection(_conn.Source), steps);

                foreach (var r in results)
                    Console.WriteLine($"{r.Description}: {r.RowsAffected}");

                var tempp = JsonSerializer.Serialize(steps);

                Log.Information($"Successfully dropped the {tableName} table.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error during {tableName} table dropping: {ex.Message}");
                Log.Error(ex, "Error dropping {TableName} table: {Message}", tableName, ex.Message);
                throw;
            }
        }

        /************************************************************************************/
        /*      DEFECTS VERIFICATION
        /************************************************************************************/

        public static async Task DataCreation_GrainCheck_VerificationAsync()
        {
            try
            {
                var sourceTable = _warehouseOptions.SourceTable;

                var grain = await SQLDataQueries.QuerySingleRowAsync(() => new SqlConnection(_conn.Target),
                    new SqlStep("Grain check", GrainCheck_Script(sourceTable)));
                int sourceLines = grain.Get<int>("SourceLines");
                int targetRows = grain.Get<int>("TargetRows");
                int duplicateKeys = grain.Get<int>("DuplicateKeys");
                Assert.IsTrue(sourceLines == targetRows && duplicateKeys == 0);

                Log.Information("Grain check for {sourceTable} -  SourceLines: {SourceLines}, TargetRows: {TargetRows}, DuplicateKeys: {DuplicateKeys}", sourceTable, sourceLines, targetRows, duplicateKeys);

                var targetTable = _warehouseOptions.SourceTable;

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

                var targetTable = _warehouseOptions.SourceTable;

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

        public static async Task DataCreation_BusinessRules_VerificationAsync()
        {
            try
            {
                var grain = await SQLDataQueries.QuerySingleRowAsync(() => new SqlConnection(_conn.Target), new SqlStep("Lookup Defaults", @"
                            SELECT
                                SUM(CASE WHEN NetAmount > GrossAmount                                   THEN 1 ELSE 0 END) AS NetAboveGross,
                                SUM(CASE WHEN ShipStatus = 'NOT SHIPPED' AND ShippedDate IS NOT NULL    THEN 1 ELSE 0 END) AS StatusVsShippedDate,
                                SUM(CASE WHEN ShipStatus = 'LATE' AND ShippedDate <= RequiredDate       THEN 1 ELSE 0 END) AS LateButOnTime,
                                SUM(CASE WHEN DaysToShip < 0                                            THEN 1 ELSE 0 END) AS ShippedBeforeOrdered,
                                SUM(CASE WHEN OrderDateKey <> CONVERT(INT, CONVERT(CHAR(8), OrderDate, 112)) THEN 1 ELSE 0 END) AS DateKeyMismatch,
                                SUM(CASE WHEN OrderModifiedAt < OrderCreatedAt                          THEN 1 ELSE 0 END) AS ModifiedBeforeCreated,
                                SUM(CASE WHEN OrderCreatedAt < OrderDate                                THEN 1 ELSE 0 END) AS CreatedBeforeOrdered,  -- mind UTC vs local
                                SUM(CASE WHEN SourceLastModifiedAt < OrderModifiedAt                    THEN 1 ELSE 0 END) AS WatermarkTooEarly,
                                SUM(CASE WHEN LoadedAt < SourceLastModifiedAt                           THEN 1 ELSE 0 END) AS LoadedBeforeModified
                            FROM dbo.FactOrderLine;"));

                int NetAboveGross = grain.Get<int>("NetAboveGross");
                int StatusVsShippedDate = grain.Get<int>("StatusVsShippedDate");
                int LateButOnTime = grain.Get<int>("LateButOnTime");
                int ShippedBeforeOrdered = grain.Get<int>("ShippedBeforeOrdered");
                int DateKeyMismatch = grain.Get<int>("DateKeyMismatch");
                int ModifiedBeforeCreated = grain.Get<int>("ModifiedBeforeCreated");
                int CreatedBeforeOrdered = grain.Get<int>("CreatedBeforeOrdered");
                int WatermarkTooEarly = grain.Get<int>("WatermarkTooEarly");
                int LoadedBeforeModified = grain.Get<int>("LoadedBeforeModified");

                Assert.IsTrue(NetAboveGross == 0 && StatusVsShippedDate == 0 && LateButOnTime == 0 && ShippedBeforeOrdered == 0);
                Assert.IsTrue(DateKeyMismatch == 0 && ModifiedBeforeCreated == 0 && LateButOnTime == 0 && ShippedBeforeOrdered == 0);


                ////Log.Information("Lookup Defaults -  UnknownCustomers: {UnknownCustomers}, Uncategorized: {Uncategorized}, Unassigned: {Unassigned}, UnknownShippers: {UnknownShippers}",
                ////    UnknownCustomers, Uncategorized, Unassigned, UnknownShippers);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during Business Rules verification: {Message}", ex.Message);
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

        public static async Task Defects_InTarget_CountVerificationAsync(DefectManifest defectManifest = default(DefectManifest))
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
        /*      DEFECTS FINDING QUERIES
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

        public static async Task<string> GetRandomCustomerName(int seed, string CustomerID)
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

        public static async Task<string> GetOrphanedChild(Random rng, string tableName)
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


/************************************************************************************/

//public static Dictionary<int, UserRecord> FetchFromSqlServer()
//{
//    var data = new Dictionary<int, UserRecord>();
//    using var connection = new SqlConnection(conn.Source);
//    connection.Open();

//    // Note the T-SQL specific syntax if needed, though basic SELECT works on both
//    using var command = new SqlCommand("SELECT Id, Name, CreatedAt, Balance FROM Users", connection);
//    using var reader = command.ExecuteReader();

//    while (reader.Read())
//    {
//        var record = new UserRecord
//        {
//            Id = reader.GetInt32(0),
//            Name = reader.GetString(1),
//            CreatedAt = reader.GetDateTime(2),
//            Balance = reader.GetDecimal(3)
//        };
//        data[record.Id] = record;
//    }
//    return data;
//}

//public static Dictionary<int, UserRecord> FetchFromPostgreSql()
//{
//    var data = new Dictionary<int, UserRecord>();
//    using var connection = new NpgsqlConnection(PostgreSqlConn);
//    connection.Open();

//    using var command = new NpgsqlCommand("SELECT id, name, created_at, balance FROM users", connection);
//    using var reader = command.ExecuteReader();

//    while (reader.Read())
//    {
//        var record = new UserRecord
//        {
//            Id = reader.GetInt32(0),
//            Name = reader.GetString(1),
//            CreatedAt = reader.GetDateTime(2),
//            Balance = reader.GetDecimal(3)
//        };
//        data[record.Id] = record;
//    }
//    return data;
//}

//public static void ValidateData(Dictionary<int, UserRecord> source, Dictionary<int, UserRecord> target)
//{
//    foreach (var sourceKey in source.Keys)
//    {
//        if (!target.TryGetValue(sourceKey, out var targetRecord))
//        {
//            Console.WriteLine($"❌ Error: Record ID {sourceKey} is missing entirely from PostgreSQL!");
//            continue;
//        }

//        var srcRecord = source[sourceKey];

//        // 1. Case Sensitivity & Trim validation
//        if (srcRecord.Name != targetRecord.Name)
//        {
//            Console.WriteLine($"⚠️ Mismatch ID {srcRecord.Id} (Name): SQL Server='{srcRecord.Name}' vs Postgres='{targetRecord.Name}'");
//        }

//        // 2. Datetime Precision validation (ignoring milliseconds if they diverge)
//        if (Math.Abs((srcRecord.CreatedAt - targetRecord.CreatedAt).TotalSeconds) > 1)
//        {
//            Console.WriteLine($"⚠️ Mismatch ID {srcRecord.Id} (CreatedAt): SQL Server={srcRecord.CreatedAt} vs Postgres={targetRecord.CreatedAt}");
//        }

//        // 3. Decimal/Rounding validation
//        if (srcRecord.Balance != targetRecord.Balance)
//        {
//            Console.WriteLine($"⚠️ Mismatch ID {srcRecord.Id} (Balance): SQL Server={srcRecord.Balance} vs Postgres={targetRecord.Balance}");
//        }
//    }

//    // Check for orphaned rows that exist only in Postgres
//    foreach (var targetKey in target.Keys)
//    {
//        if (!source.ContainsKey(targetKey))
//        {
//            Console.WriteLine($"❌ Error: Orphaned Record ID {targetKey} exists in PostgreSQL but not SQL Server!");
//        }
//    }
//}

//public class UserRecord
//{
//    public int Id { get; set; }
//    public string Name { get; set; } = string.Empty;
//    public DateTime CreatedAt { get; set; }
//    public decimal Balance { get; set; }
//}

//public sealed class FetchResult<TKey, T> where TKey : notnull
//{
//    public Dictionary<TKey, T> Rows { get; } = new();
//    public List<T> Duplicates { get; } = new();   // rows whose key was already seen
//}

