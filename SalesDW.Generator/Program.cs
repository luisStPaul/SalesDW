using DataValidation.Core.Configuration;
using DataValidation.Core.Logging;
using SalesDW.Generator.DefectInjection;
using Serilog;
using System.Text.Json;
using static SalesDW.Generator.DataHelpers;
using static SalesDW.Generator.SerilogLogging;

namespace SalesDW.Generator
{
    internal class Program
    {
        static async Task Main(string[] args)
        {
            var finalStatus = RunStatus.Error;

            // Initialize Serilog logging and record the run in the database
            Console.WriteLine("Reading the configuration file.");
            var settings = SettingsLoader.Load();
            var connString = settings.Connections;
            var defectInjectionSettings = settings.DefectSpecifications;
            var runId = await InitializeLoggingAsync();
            var DefectLog = Log.ForContext("DefectSpec", true);
            Log.Information("RandomMode: {Mode} - Seed: {Seed}", settings.Run.RandomMode, settings.Run.EffectiveSeed);
            DefectInjector defectInjector = new DefectInjector(settings.Run.EffectiveSeed, connString.Master, "[Northwind].[dbo].[FactOrderLine]");
            DefectManifest defectManifest = defectInjector.GetDefectManifest(defectInjectionSettings);
            DefectLog.Information("Defect Manifest: {DefectManifest}", JsonSerializer.Serialize(defectManifest, new JsonSerializerOptions { WriteIndented = true }));

            Console.WriteLine("Verify the QA Database and Tables exist. Otherwise, create them.");
            await CreateQADatabaseAndTableAsync();

            try
            {
                Console.WriteLine("Deleting the Northwind database...");
                DeleteNorthwindDatabase();

                Console.WriteLine("Resetting the Northwind database...");
                ResetNorthwindDatabaseWithSMO();

                Console.WriteLine("Insert columns in selected tables of the Northwind database...");
                await InsertColumnsIntoTablesAsync();

                Console.WriteLine("Create And Populate Flat Validation Table...");
                await CreateAndPopulateFlatValidationTableAsync();

                var compositeKeys = await GetCompositeKeys_FromFactOrderLineAsync();

                await DataCreation_GrainCheck_VerificationAsync();
                await DataCreation_LookupDefaults_VerificationAsync();

                await defectInjector.InjectDefectsAsync(
                    compositeKeys,
                    defectManifest);


                finalStatus = RunStatus.Completed;
            }
            catch (Exception ex)
            {
                Log.Fatal(ex, "Run failed");
                finalStatus = RunStatus.Error;
                Environment.ExitCode = 1;
            }
            finally
            {
                try
                {
                    await Logger.CloseRunAsync(finalStatus);
                    Log.Information("Run {RunId} closed with status {Status}", runId, finalStatus);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Could not record final status for run {RunId}", runId);
                }

                await Log.CloseAndFlushAsync();
            }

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
