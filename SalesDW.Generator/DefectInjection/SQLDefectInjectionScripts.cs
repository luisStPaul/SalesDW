namespace SalesDW.Generator.DefectInjection
{
    public static class SQLDefectInjectionScripts
    {
        /*************************** Row Level Defects ***************************/
        public const string RowLevel_MissingRows_Template = @"
            DELETE FROM {0}WHERE OrderID = @OrderId AND ProductID = @ProductId;";

        public const string RowLevel_DuplicateRows_Template = @"
            INSERT INTO {0} SELECT * FROM {0} WHERE OrderID = @OrderId AND ProductID = @ProductId;";

        public const string RowLevel_ExtraRows_Template = @"
            INSERT INTO {0} (...) VALUES (@syntheticOid, @syntheticPid, ...) (use negative or 999000+ IDs);";


        /*************************** Numerical Defects ***************************/

        public const string Numeric_NumericDrift_Template = @"
            DELETE FROM {0} WHERE OrderID = @OrderId AND ProductID = @ProductId;";

        public const string Numeric_Rounding_Template = @"
            UPDATE {0} SET UnitPrice = ROUND(UnitPrice, 0) WHERE OrderID = @OrderId AND ProductID = @ProductId;";


        /*************************** String Defects ******************************/

        public const string String_Truncation_Template = @"
            UPDATE {0} SET ProductName = LEFT(ProductName, LEN(ProductName) - 3) WHERE OrderID = @OrderId AND ProductID = @ProductId;";

        public const string String_StringFormat_Template = @"
            UPDATE {0} SET ProductName = REPLACE(ProductName, ' ', '_') WHERE OrderID = @OrderId AND ProductID = @ProductId;";


        /*************************** Date Defects ********************************/

        public const string Date_DateShift_Template = @"
            UPDATE {0} SET OrderDate = DATEADD(DAY, 7, OrderDate) WHERE OrderID = @OrderId AND ProductID = @ProductId;";


        /*************************** Structural Defects **************************/

        public const string Structural_ColumnSwap_Template = @"
            UPDATE {0} SET OrderDate = ShipDate, ShipDate = OrderDate WHERE OrderID = @OrderId AND ProductID = @ProductId;";


        /*************************** Nullability Defects **************************/

        public const string Nullability_UnexpectedNull_Template = @"
            UPDATE {0} SET ShipRegion = NULL WHERE OrderID = @OrderId AND ProductID = @ProductId;";

        public const string Nullability_DefaultSubstitution_Template = @"
            UPDATE {0} SET ShipRegion = 'DEFAULT' WHERE OrderID = @OrderId AND ProductID = @ProductId;";


        /*************************** Relational Defects *************************/

        public const string Relational_OrphanedChild_Template = @"
            UPDATE {0} SET CustomerID = 'INVALID' WHERE OrderID = @OrderId AND ProductID = @ProductId;";

        public const string Relational_WrongLookup_Template = @"
            UPDATE {0} SET CustomerID = 'WRONG' WHERE OrderID = @OrderId AND ProductID = @ProductId;";


        /*************************** Business Logic Defects *********************/

        public const string BusinessLogic_RuleViolation_Template = @"
            UPDATE {0} SET Freight = -1 WHERE OrderID = @OrderId AND ProductID = @ProductId;";


    }
}
