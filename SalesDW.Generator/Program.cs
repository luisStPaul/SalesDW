using static SalesDW.Generator.DataHelpers;

namespace SalesDW.Generator
{
    internal class Program
    {
        static async Task Main(string[] args)
        {
            Console.WriteLine("Deleting the Northwind database...");
            DeleteNorthwindDatabase();

            Console.WriteLine("Resetting the Northwind database...");
            ResetDatabaseWithSMO();



            /****************************************************************************/

            /*
               Console.WriteLine("Spinning up PostgreSQL container...");
               await SpinUpPostgreSQL();


               Console.WriteLine("Fetching data from SQL Server...");
               var sqlServerData = FetchFromSqlServer();

               Console.WriteLine("Fetching data from PostgreSQL...");
               var postgresData = FetchFromPostgreSql();

               Console.WriteLine("\n--- Starting Data Validation ---\n");
               ValidateData(sqlServerData, postgresData);
               */
        }
    }
}
