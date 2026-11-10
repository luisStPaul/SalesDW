namespace DataValidation.Tests
{
    public class Tests
    {
        [SetUp]
        public void Setup()
        {
        }

        [Test]
        public void Test1()
        {
            Assert.Pass();


            /*
                -- Rules that should always hold
                SELECT * FROM Orders_Baseline WHERE ModifiedAt < CreatedAt;               -- modified before created?
                SELECT * FROM Orders_Baseline WHERE CreatedAt < OrderDate;                -- created before ordered? (allow time-zone tolerance)
                SELECT * FROM Orders_Baseline WHERE ShippedDate IS NOT NULL
                AND ModifiedAt < ShippedDate;             -- shipped but never updated?
            */

        }
    }
}
