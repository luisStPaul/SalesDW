using DataValidation.Core.Configuration;
using Serilog;
using static SalesDW.Generator.DataHelpers;
using static SalesDW.Generator.SerilogLogging;

namespace SalesDW.Validation
{
    [SetUpFixture]
    public class GlobalSetup
    {
        [OneTimeSetUp]
        public async Task InitAsync()
        {
            // Initialize Serilog logging and record the run in the database
            Console.WriteLine("Reading the configuration file.");
            var settings = SettingsLoader.Load();
            var runId = await InitializeLoggingAsync();
            Log.Information("RandomMode {Mode}, seed {Seed}", settings.Run.RandomMode, settings.Run.EffectiveSeed);

            //await EnsureDockerRunningAsync(TimeSpan.FromMinutes(2));

            Console.WriteLine("Verify the QA Database and Tables exist. Otherwise, create them.");
            await CreateQADatabaseAndTableAsync();

        }
    }
}
