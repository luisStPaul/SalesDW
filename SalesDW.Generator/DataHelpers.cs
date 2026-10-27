using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.SqlServer.Management.Common;
using Microsoft.SqlServer.Management.Smo;
using Npgsql;
using Testcontainers.PostgreSql;

namespace SalesDW.Generator
{
    public static class DataHelpers
    {
        private const string SqlServerMasterConn = "Server=localhost;Database=master;Trusted_Connection=True;TrustServerCertificate=True;";

        private const string SqlServerNorthwindConn = "Server=localhost;Database=Northwind;Trusted_Connection=True;TrustServerCertificate=True;";

        private const string PostgreSqlConn = "Host=localhost;Database=TargetDb;Username=postgres;Password=YourPassword;";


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
            string connectionString = SqlServerMasterConn;

            string dropScript = @"
            IF EXISTS (SELECT * FROM sys.databases WHERE name = 'Northwind')
            BEGIN
                -- Kill all active connections immediately by forcing single-user mode
                ALTER DATABASE Northwind SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                
                -- Drop the database safely
                DROP DATABASE Northwind;
            END";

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
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error deleting database: {ex.Message}");
            }
        }

        /// <summary>
        /// Drops and recreates the Northwind database using the official creation script.
        /// </summary>
        /// <remarks>Requires the 'instnwnd.sql' script to be present in the project directory. Existing
        /// connections to the Northwind database are forcibly closed before dropping.</remarks>
        public static void ResetDatabase()
        {
            string connectionString = SqlServerMasterConn;

            using (var connection = new SqlConnection(connectionString))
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
                using (var command = new SqlCommand(scriptText, connection))
                {
                    command.ExecuteNonQuery();
                }
            }
        }

        /// <summary>
        /// Resets the Northwind database by dropping it if it exists and recreating it using the official creation
        /// script with SQL Server Management Objects (SMO).
        /// </summary>
        /// <remarks>Requires the instnwnd.sql script file to be present in the application directory.
        /// Uses a trusted connection to the local SQL Server instance.</remarks>
        public static void ResetDatabaseWithSMO2()
        {
            string connectionString = SqlServerMasterConn;
            using (var connection = new SqlConnection(connectionString))
            {
                connection.Open();
                Server server = new Server(new ServerConnection(connection));

                // 1. Drop the database if it exists
                if (server.Databases.Contains("Northwind"))
                {
                    server.KillAllProcesses("Northwind");
                    server.Databases["Northwind"].Drop();
                }

                // 2. Read and run the official creation script
                string scriptText = File.ReadAllText("instnwnd.sql");

                // Split the script by "GO" statements
                var commands = scriptText.Split(new[] { "\r\nGO\r\n", "\nGO\n" }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var commandText in commands)
                {
                    if (!string.IsNullOrWhiteSpace(commandText))
                    {
                        server.ConnectionContext.ExecuteNonQuery(commandText);
                    }
                }
            }
        }

        /// <summary>
        /// Drops and recreates the Northwind database, then executes the instnwnd.sql script using SQL Server
        /// Management Objects (SMO).
        /// </summary>
        /// <remarks>Requires the instnwnd.sql script to be present in the application's base directory.
        /// Assumes a local SQL Server instance with trusted connection.</remarks>
        public static void ResetDatabaseWithSMO()
        {
            // 1. Drop and recreate the empty database
            using (var conn = new SqlConnection(SqlServerMasterConn))
            {
                conn.Open();
                using var cmd = new SqlCommand(@"
                    IF DB_ID('Northwind') IS NOT NULL
                    BEGIN
                        ALTER DATABASE Northwind SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                        DROP DATABASE Northwind;
                    END;
                    CREATE DATABASE Northwind;", conn);
                cmd.ExecuteNonQuery();
            }

            // 2. Run the script inside Northwind (SMO handles GO batches)
            string scriptPath = Path.Combine(AppContext.BaseDirectory, "instnwnd.sql");
            string scriptText = File.ReadAllText(scriptPath);

            using (var conn = new SqlConnection(SqlServerNorthwindConn))
            {
                var serverConnection = new ServerConnection(conn);
                serverConnection.ExecuteNonQuery(scriptText);
            }
        }

        /// <summary>
        /// Starts a PostgreSQL container using Docker, initializes the database, creates an experimental table with a
        /// data mutation, audits for discrepancies, and cleans up the container.
        /// </summary>
        /// <remarks>Intended for integration testing and data auditing scenarios using dynamically
        /// provisioned PostgreSQL containers.</remarks>
        /// <returns>A task representing the asynchronous operation.</returns>
        public static async Task SpinUpPostgreSQL()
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

        public static Dictionary<int, UserRecord> FetchFromSqlServer()
        {
            var data = new Dictionary<int, UserRecord>();
            using var connection = new SqlConnection(SqlServerNorthwindConn);
            connection.Open();

            // Note the T-SQL specific syntax if needed, though basic SELECT works on both
            using var command = new SqlCommand("SELECT Id, Name, CreatedAt, Balance FROM Users", connection);
            using var reader = command.ExecuteReader();

            while (reader.Read())
            {
                var record = new UserRecord
                {
                    Id = reader.GetInt32(0),
                    Name = reader.GetString(1),
                    CreatedAt = reader.GetDateTime(2),
                    Balance = reader.GetDecimal(3)
                };
                data[record.Id] = record;
            }
            return data;
        }

        public static Dictionary<int, UserRecord> FetchFromPostgreSql()
        {
            var data = new Dictionary<int, UserRecord>();
            using var connection = new NpgsqlConnection(PostgreSqlConn);
            connection.Open();

            using var command = new NpgsqlCommand("SELECT id, name, created_at, balance FROM users", connection);
            using var reader = command.ExecuteReader();

            while (reader.Read())
            {
                var record = new UserRecord
                {
                    Id = reader.GetInt32(0),
                    Name = reader.GetString(1),
                    CreatedAt = reader.GetDateTime(2),
                    Balance = reader.GetDecimal(3)
                };
                data[record.Id] = record;
            }
            return data;
        }

        public static void ValidateData(Dictionary<int, UserRecord> source, Dictionary<int, UserRecord> target)
        {
            foreach (var sourceKey in source.Keys)
            {
                if (!target.TryGetValue(sourceKey, out var targetRecord))
                {
                    Console.WriteLine($"❌ Error: Record ID {sourceKey} is missing entirely from PostgreSQL!");
                    continue;
                }

                var srcRecord = source[sourceKey];

                // 1. Case Sensitivity & Trim validation
                if (srcRecord.Name != targetRecord.Name)
                {
                    Console.WriteLine($"⚠️ Mismatch ID {srcRecord.Id} (Name): SQL Server='{srcRecord.Name}' vs Postgres='{targetRecord.Name}'");
                }

                // 2. Datetime Precision validation (ignoring milliseconds if they diverge)
                if (Math.Abs((srcRecord.CreatedAt - targetRecord.CreatedAt).TotalSeconds) > 1)
                {
                    Console.WriteLine($"⚠️ Mismatch ID {srcRecord.Id} (CreatedAt): SQL Server={srcRecord.CreatedAt} vs Postgres={targetRecord.CreatedAt}");
                }

                // 3. Decimal/Rounding validation
                if (srcRecord.Balance != targetRecord.Balance)
                {
                    Console.WriteLine($"⚠️ Mismatch ID {srcRecord.Id} (Balance): SQL Server={srcRecord.Balance} vs Postgres={targetRecord.Balance}");
                }
            }

            // Check for orphaned rows that exist only in Postgres
            foreach (var targetKey in target.Keys)
            {
                if (!source.ContainsKey(targetKey))
                {
                    Console.WriteLine($"❌ Error: Orphaned Record ID {targetKey} exists in PostgreSQL but not SQL Server!");
                }
            }
        }

        public class UserRecord
        {
            public int Id { get; set; }
            public string Name { get; set; } = string.Empty;
            public DateTime CreatedAt { get; set; }
            public decimal Balance { get; set; }
        }

        public sealed class FetchResult<TKey, T> where TKey : notnull
        {
            public Dictionary<TKey, T> Rows { get; } = new();
            public List<T> Duplicates { get; } = new();   // rows whose key was already seen
        }

        // Strongly-typed model representing your merged schema layout
        public class MergedOrderRow
        {
            public int order_id { get; set; }
            public string customer_id { get; set; } = string.Empty;
            public int product_id { get; set; }
            public decimal freight { get; set; }
        }

        /************************************************************************************/


    }
}
