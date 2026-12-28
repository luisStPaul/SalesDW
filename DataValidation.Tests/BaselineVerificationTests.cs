using DataValidation.Core.Configuration;
using DataValidation.Core.Utilities;
using SalesDW.Generator.DefectInjection;
using Serilog;
using System.Text.Json;
using System.Text.Json.Serialization;
using static SalesDW.Generator.DataHelpers;
using static SalesDW.Validation.DataValidationQuery;

namespace SalesDW.Validation
{
    public class BaselineVerificationTests
    {
        // Filled once by the loop: (iteration, type) -> (expected, found)
        private static readonly Dictionary<(int, DefectType), (int Expected, int Found)> Results = new();

        [OneTimeSetUp]
        public async Task RunStaggeredLoopAsync()
        {
            // read the config and create a manifest of defects to inject
            var settings = SettingsLoader.Load();
            var connString = settings.Connections;
            var defectInjectionSettings = settings.DefectSpecifications;
            var manifest = new DefectManifest(settings.Run.Seed);
            //var DefectLog = Log.ForContext("DefectSpec", true);
            int iterations = settings.Run.Iterations;

            var rng = new Random(settings.Run.Seed);           // create once, at the top of the run

            //var runId = await InitializeLoggingAsync();
            var DefectLog = Log.ForContext("DefectSpec", true);
            Log.Information("RandomMode: {Mode} - Seed: {Seed}", settings.Run.RandomMode, settings.Run.EffectiveSeed);

            DefectInjector defectInjector = new DefectInjector(settings.Run.EffectiveSeed, connString.Master, settings.WarehouseOptions.QualifiedTargetTable);

            // recreate the Northwind database and tables, and populate them with data
            Console.WriteLine("Deleting the Northwind database...");
            DeleteNorthwindDatabase();

            Console.WriteLine("Resetting the Northwind database...");
            ResetNorthwindDatabaseWithSMO();

            // Add timestamp columns to the Northwind tables, so we can verify that the defects are injected in the correct order
            Console.WriteLine("Insert columns in selected tables of the Northwind database...");
            await InsertColumnsIntoTablesAsync();

            Console.WriteLine("Create And Populate Flat Validation Table...");
            await CreateAndPopulateFlatValidationTableAsync();

            // Copy and deterministically shuffle the pre-sorted keys (Fisher-Yates)
            var compositeKeys = await GetCompositeKeys_FromFactOrderLineAsync();
            compositeKeys.Shuffle(rng);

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

            foreach (DefectType type in Enum.GetValues<DefectType>())
            {
                int found = await ErrorsFound_InTarget_CountAsync(type);
                Results[(0, type)] = (defectManifest.DefectCount(type), found);
            }

            // Track the running total of all injected defects across passes
            List<DefectSpecification> cumulativeSpecs = DefectSpecifications.MergeDefectCounts(defectInjectionSettings.DefectSpecs, null);

            // Subsequent Iterative Passes            
            for (int round = 1; round < iterations; round++)
            {
                // Generate a fresh batch of random defects based on the config template
                List<DefectSpecification> newBatch = DefectSpecifications.GenerateRandomFromTemplate(defectInjectionSettings.DefectSpecs, rng, minValue: 1, maxValue: 5);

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

                foreach (DefectType type in Enum.GetValues<DefectType>())
                {
                    int found = await ErrorsFound_InTarget_CountAsync(type);
                    Results[(round, type)] = (defectManifest.DefectCount(type), found);
                }
            }

            var options = new JsonSerializerOptions
            {
                Converters = { new JsonStringEnumConverter() },
                WriteIndented = true
            };
            DefectLog.Information("\n\n{DefectManifest}", JsonSerializer.Serialize(defectManifest.DefectList, options));
        }

        /***********************************************************************************************/

        // Must be static and can't depend on setup, so it reads the iteration count from config
        private static IEnumerable<TestCaseData> Cases()
        {
            int iterations = SettingsLoader.Load().Run.Iterations;
            for (int i = 0; i < iterations; i++)
                foreach (DefectType type in Enum.GetValues<DefectType>())
                    yield return new TestCaseData(i, type).SetName($"Iteration {i:00} - {type}");
        }

        [TestCaseSource(nameof(Cases))]
        public void DefectsDetected(int iteration, DefectType type)
        {
            var (expected, found) = Results[(iteration, type)];
            Assert.That(found, Is.EqualTo(expected), $"Iteration {iteration}, {type}");
        }
    }
}
