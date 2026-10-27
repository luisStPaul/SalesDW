using Testcontainers.PostgreSql;

namespace SalesDW.Etl
{
    internal class Program
    {
        static async Task Main(string[] args)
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
                    Path.Combine(AppContext.BaseDirectory, "northwind-source.sql"),
                    "/docker-entrypoint-initdb.d/01-northwind-source.sql")
                .Build();

            await postgresContainer.StartAsync();
            Console.WriteLine("✅ Container is running dynamically!");

            string connectionString = postgresContainer.GetConnectionString();

        }
    }
}
