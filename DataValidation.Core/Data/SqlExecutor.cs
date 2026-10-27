namespace DataValidation.Core.Data
{
    public class SqlExecutor
    {
        /// <summary>
        /// 
        /// </summary>
        /// <param name="Description"></param>
        /// <param name="Sql"></param>
        /// <param name="Parameters"></param>
        public sealed record SqlStep(
           string Description,
           string Sql,
           IReadOnlyDictionary<string, object?>? Parameters = null);

        /// <summary>
        ///  
        /// </summary>
        /// <param name="Description"></param>
        /// <param name="RowsAffected"></param>
        public sealed record StepResult(string Description, int RowsAffected);
    }
}
