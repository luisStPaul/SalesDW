using SalesDW.Generator;
using static SalesDW.Generator.DataHelpers;

namespace SalesDW.Validation
{
    public class BaselineVerificationTests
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
            var first = await BuildAndHashAsync(42);
            var second = await BuildAndHashAsync(42);
            Assert.That(BaselineHashes.Equal(first, second));
        }

        [Test]
        public async Task DifferentSeeds_ProduceDifferentBaselinesAsync()
        {
            var a = await BuildAndHashAsync(42);
            var b = await BuildAndHashAsync(43);
            Assert.That(b, Is.Not.EqualTo(a));
        }
    }
}
