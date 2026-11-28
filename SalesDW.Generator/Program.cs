using DataValidation.Core.Configuration;
using DataValidation.Core.Logging;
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

                await DataCreation_GrainCheck_VerificationAsync();
                await DataCreation_LookupDefaults_VerificationAsync();

                ////await MissingRows_InSourceNotInTarget_VerificationAsync(expectedResults: 0);
                ////await DuplicateRows_InTarget_VerificationAsync(expectedResults: 0);
                ////await ExtraRows_InTarget_VerificationAsync(expectedResults: 0);
                ////await RoundingErrors_InTarget_VerificationAsync(expectedResults: 0);
                ////await NumericDrift_InTarget_VerificationAsync(0);
                ////await Truncation_InTarget_VerificationAsync(0);
                ////await StringFormat_InTarget_VerificationAsync(0);
                ////await UnexpectedNull_InTarget_VerificationAsync(0);
                ////await DefaultSubstitution_InTarget_VerificationAsync(0);
                ////await WrongLookup_InTarget_VerificationAsync(0);
                ////await OrphanedChild_InTarget_VerificationAsync(0);
                ////await DateShift_InTarget_VerificationAsync(0);
                ////await ColumnSwap_InTarget_VerificationAsync(0);
                ////await RuleViolation_InTarget_VerificationAsync(0);

                await Defects_InTarget_VerificationAsync();

                var defectManifest = await defectInjector.InjectDefectsAsync(
                    compositeKeys,
                    defectInjectionSettings.DefectSpecs,
                    settings.Run.EffectiveSeed);

                ////await MissingRows_InSourceNotInTarget_VerificationAsync(defectManifest.DefectCount(DefectType.MissingRows));
                ////await DuplicateRows_InTarget_VerificationAsync(defectManifest.DefectCount(DefectType.DuplicateRows));
                ////await ExtraRows_InTarget_VerificationAsync(defectManifest.DefectCount(DefectType.ExtraRows));
                ////await RoundingErrors_InTarget_VerificationAsync(defectManifest.DefectCount(DefectType.Rounding));
                ////await NumericDrift_InTarget_VerificationAsync(defectManifest.DefectCount(DefectType.NumericDrift));
                ////await Truncation_InTarget_VerificationAsync(defectManifest.DefectCount(DefectType.Truncation));
                ////await StringFormat_InTarget_VerificationAsync(defectManifest.DefectCount(DefectType.StringFormat));
                ////await UnexpectedNull_InTarget_VerificationAsync(defectManifest.DefectCount(DefectType.UnexpectedNull));
                ////await DefaultSubstitution_InTarget_VerificationAsync(defectManifest.DefectCount(DefectType.DefaultSubstitution));
                ////await WrongLookup_InTarget_VerificationAsync(defectManifest.DefectCount(DefectType.WrongLookup));
                ////await OrphanedChild_InTarget_VerificationAsync(defectManifest.DefectCount(DefectType.OrphanedChild));
                ////await DateShift_InTarget_VerificationAsync(defectManifest.DefectCount(DefectType.DateShift));
                ////await ColumnSwap_InTarget_VerificationAsync(defectManifest.DefectCount(DefectType.ColumnSwap));
                ////await RuleViolation_InTarget_VerificationAsync(defectManifest.DefectCount(DefectType.RuleViolation));

                await Defects_InTarget_VerificationAsync(defectManifest);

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
