using SalesDW.Generator;
using static SalesDW.Generator.DataHelpers;

namespace DataValidation.Tests
{
    public class Tests
    {
        [SetUp]
        public async Task SetupAsync()
        {
            Console.WriteLine("Deleting the Northwind database...");
            DeleteNorthwindDatabase();

            Console.WriteLine("Resetting the Northwind database...");
            ResetNorthwindDatabaseWithSMO();
        }

        [Test]
        public async Task SameSeed_ProducesIdenticalBaselinesAsync()
        {
            var first = await BuildAndHash(42);
            var second = await BuildAndHash(42);
            Assert.That(BaselineHashes.Equal(first, second));
        }

        [Test]
        public async Task DifferentSeeds_ProduceDifferentBaselinesAsync()
        {
            var a = await BuildAndHash(42);
            var b = await BuildAndHash(43);
            Assert.That(b, Is.Not.EqualTo(a));
        }

        ////[Test]
        ////public async Task Test010101()
        ////{
        ////    var finalStatus = RunStatus.Error;

        ////    // Initialize Serilog logging and record the run in the database
        ////    Console.WriteLine("Reading the configuration file.");
        ////    var settings = SettingsLoader.Load();
        ////    var runId = await SerilogLogging.InitializeLoggingAsync();
        ////    Log.Information("RandomMode {Mode}, seed {Seed}", settings.Run.RandomMode, settings.Run.EffectiveSeed);

        ////    Console.WriteLine("Verify the QA Database and Tables exist. Otherwise, create them.");
        ////    await CreateQADatabaseAndTable();


        ////    try
        ////    {
        ////        Console.WriteLine("Deleting the Northwind database...");
        ////        DeleteNorthwindDatabase();

        ////        Console.WriteLine("Resetting the Northwind database...");
        ////        ResetNorthwindDatabaseWithSMO();

        ////        Console.WriteLine("Insert columns in selected tables of the Northwind database...");
        ////        await InsertColumnsIntoTables();

        ////        Console.WriteLine("Create And Populate Flat Validation Table...");
        ////        await CreateAndPopulateFlatValidationTable();

        ////        await DataCreation_GrainCheck_Verification();
        ////        await DataCreation_LookupDefaults_Verification();

        ////        finalStatus = RunStatus.Completed;
        ////    }
        ////    catch (Exception ex)
        ////    {
        ////        Log.Fatal(ex, "Run failed");
        ////        finalStatus = RunStatus.Error;
        ////        Environment.ExitCode = 1;
        ////    }
        ////    finally
        ////    {
        ////        try
        ////        {
        ////            await Logger.CloseRun(finalStatus);
        ////            Log.Information("Run {RunId} closed with status {Status}", runId, finalStatus);
        ////        }
        ////        catch (Exception ex)
        ////        {
        ////            Log.Error(ex, "Could not record final status for run {RunId}", runId);
        ////        }

        ////        await Log.CloseAndFlushAsync();
        ////    }
        ////}
    }
}
