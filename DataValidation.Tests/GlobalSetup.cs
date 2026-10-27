using static SalesDW.Generator.DockerHelper;

namespace DataValidation.Tests
{
    [SetUpFixture]
    public class GlobalSetup
    {
        [OneTimeSetUp]
        public async Task Init() =>
            await EnsureDockerRunningAsync(TimeSpan.FromMinutes(2));
    }
}
