using DataValidation.Core.Configuration;
using DataValidation.Core.Logging;
using DataValidation.Core.Utilities;
using SalesDW.Generator.DefectInjection;
using Serilog;
using System.Text.Json;
using System.Text.Json.Serialization;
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
            //var temp = JsonSerializer.Serialize(defectInjectionSettings, new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() }, WriteIndented = true });
            var runId = await InitializeLoggingAsync();
            var DefectLog = Log.ForContext("DefectSpec", true);
            Log.Information("RandomMode: {Mode} - Seed: {Seed}", settings.Run.RandomMode, settings.Run.EffectiveSeed);
            var targetTable = settings.WarehouseOptions.TargetSchema + "." + settings.WarehouseOptions.FactTable;
            DefectInjector defectInjector = new DefectInjector(settings.Run.EffectiveSeed, connString.Master, settings.WarehouseOptions.QualifiedTargetTable);
            DefectLog.Information("Defect Injection Settings: {defectInjectionSettings}", JsonSerializer.Serialize(defectInjectionSettings,
                new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() }, WriteIndented = true }));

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

                // Copy and deterministically shuffle the pre-sorted keys (Fisher-Yates)
                compositeKeys.Shuffle(settings.Run.EffectiveSeed);

                // Verify the number of rows in the target table matches the number of composite keys
                await DataCreation_GrainCheck_VerificationAsync();
                await DataCreation_LookupDefaults_VerificationAsync();

                // verify there are no defects detected BEFORE they are injected
                await Defects_InTarget_CountVerificationAsync();

                // First Pass - Inject defects into the target table
                var defectManifest = await defectInjector.InjectDefectsAsync(
                    compositeKeys,
                    defectInjectionSettings.DefectSpecs,
                    settings.Run.EffectiveSeed);

                // verify the count of each one of the injected defects on the target database
                await Defects_InTarget_CountVerificationAsync(defectManifest);

                // Track the running total of all injected defects across passes
                List<DefectSpecification> cumulativeSpecs = DefectSpecifications.MergeDefectCounts(defectInjectionSettings.DefectSpecs, null);

                // 2. Subsequent Iterative Passes
                int numberOfRounds = 3;
                for (int round = 1; round <= numberOfRounds; round++)
                {
                    // Generate a fresh batch of random defects based on the config template
                    List<DefectSpecification> newBatch = DefectSpecifications.GenerateRandomFromTemplate(defectInjectionSettings.DefectSpecs, minValue: 1, maxValue: 5);

                    // New Pass - Inject defects into the target table
                    var newDefectManifest = await defectInjector.InjectDefectsAsync(
                    compositeKeys,
                    newBatch,
                    settings.Run.EffectiveSeed);

                    defectManifest.AddManifest(newDefectManifest);

                    // Update the running total (Expected = Previous Total + New Batch)
                    cumulativeSpecs = DefectSpecifications.MergeDefectCounts(cumulativeSpecs, newBatch);

                    // verify the count of each one of the injected defects on the target database
                    await Defects_InTarget_CountVerificationAsync(defectManifest);

                }

                var options = new JsonSerializerOptions
                {
                    Converters = { new JsonStringEnumConverter() },
                    WriteIndented = true
                };
                DefectLog.Information("\n\n{DefectManifest}", JsonSerializer.Serialize(defectManifest.DefectList, options));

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
