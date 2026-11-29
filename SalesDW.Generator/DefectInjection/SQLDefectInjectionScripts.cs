namespace SalesDW.Generator.DefectInjection
{
    public static class SQLDefectInjectionScripts
    {
        /*************************** Row Level Defects ***************************/

        public const string MakeColumnNullable_Template = @"
            DECLARE @sql nvarchar(max);
            SELECT @sql = N'ALTER TABLE {0} ALTER COLUMN ' + QUOTENAME(c.name) + N' '
                        + TYPE_NAME(c.user_type_id)
                        + CASE WHEN TYPE_NAME(c.user_type_id) IN ('nvarchar','nchar')
                               THEN '(' + CASE WHEN c.max_length = -1 THEN 'max' ELSE CAST(c.max_length/2 AS varchar) END + ')'
                               WHEN TYPE_NAME(c.user_type_id) IN ('varchar','char')
                               THEN '(' + CASE WHEN c.max_length = -1 THEN 'max' ELSE CAST(c.max_length AS varchar) END + ')'
                               ELSE '' END
                        + N' NULL;'
            FROM [Northwind].sys.columns c
            WHERE c.object_id = OBJECT_ID('{0}') AND c.name = PARSENAME(@ColumnName, 1);
            IF @sql IS NULL
                THROW 50001, 'MakeNullable: column not found on tgt.FactOrderLine.', 1;
            EXEC sys.sp_executesql @sql;
            ";

        /*************************** Row Level Defects ***************************/
        public const string RowLevel_MissingRows_Template = @"
            DELETE FROM {0} WHERE OrderID = @OrderId AND ProductID = @ProductId;";

        public const string RowLevel_DuplicateRows_Template = @"
            INSERT INTO {0} SELECT * FROM {0} WHERE OrderID = @OrderId AND ProductID = @ProductId;";

        public static string MissingRowsComparison_Script(string source, string target)
        {
            return $@"
            SELECT s.OrderID, s.ProductID
            FROM {source} s
            WHERE NOT EXISTS (SELECT 1
                              FROM {target} t
                              WHERE t.OrderID = s.OrderID AND t.ProductID = s.ProductID);
            ";
        }

        public static string ExtraRowsComparison_Script(string source, string target)
        {
            return $@"
            SELECT t.OrderID, t.ProductID
            FROM {target} t
            WHERE NOT EXISTS (SELECT 1 FROM {source} s
                  WHERE s.OrderID = t.OrderID AND s.ProductID = t.ProductID);;
            ";
        }

        public static string DuplicateRows_Script(string table)
        {
            return $@"
            SELECT OrderID, ProductID, COUNT(*) AS Cnt
            FROM {table}
            GROUP BY OrderID, ProductID
            HAVING COUNT(*) > 1;
            ";
        }

        public static string RoundingRows_Scripts(string source, string target)
        {
            return $@"
                SELECT s.OrderID, s.ProductID, v.Col AS AffectedColumn, v.S AS SourceValue, v.T AS TargetValue
                FROM {source} s
                JOIN {target} t 
                ON t.OrderID = s.OrderID AND t.ProductID = s.ProductID
                CROSS APPLY (VALUES ('UnitPrice', s.UnitPrice, t.UnitPrice), ('ListPrice', s.ListPrice, t.ListPrice),
                                    ('GrossAmount', s.GrossAmount, t.GrossAmount), ('NetAmount', s.NetAmount, t.NetAmount)) v(Col, S, T)
                WHERE v.T <> v.S AND v.T = ROUND(v.S, 0);";
        }

        public static string NumericDrift_Scripts(string source, string target)
        {
            return $@"
                SELECT s.OrderID, s.ProductID, v.Col AS AffectedColumn, v.S AS SourceValue, v.T AS TargetValue
                FROM {source} s
                JOIN {target} t 
                ON t.OrderID = s.OrderID AND t.ProductID = s.ProductID
                CROSS APPLY (VALUES ('UnitPrice', s.UnitPrice, t.UnitPrice), ('ListPrice', s.ListPrice, t.ListPrice),
                                    ('GrossAmount', s.GrossAmount, t.GrossAmount), ('NetAmount', s.NetAmount, t.NetAmount)) v(Col, S, T)
                WHERE v.T <> v.S AND v.T <> ROUND(v.S, 0);";
        }

        public static string Truncation_Script(string source, string target)
        {
            return $@"
                SELECT s.OrderID, s.ProductID, v.Col AS AffectedColumn, v.S AS SourceValue, v.T AS TargetValue
                FROM {source} s
                JOIN {target} t ON t.OrderID = s.OrderID AND t.ProductID = s.ProductID
                CROSS APPLY (VALUES ('CustomerName', s.CustomerName, t.CustomerName), ('ProductName', s.ProductName, t.ProductName),
                                    ('EmployeeName', s.EmployeeName, t.EmployeeName), ('CategoryName', s.CategoryName, t.CategoryName),
                                    ('ShipperName', s.ShipperName, t.ShipperName), ('CustomerCountry', s.CustomerCountry, t.CustomerCountry)) v(Col, S, T)
                WHERE LEN(v.T) < LEN(v.S) AND LEFT(v.S, LEN(v.T)) = v.T;
                ";
        }

        public static string StringFormat_Script(string source, string target)
        {
            return $@"
                SELECT s.OrderID, s.ProductID, v.Col AS AffectedColumn, v.S AS SourceValue, v.T AS TargetValue
                FROM {source} s
                JOIN {target} t ON t.OrderID = s.OrderID AND t.ProductID = s.ProductID
                CROSS APPLY (VALUES ('CustomerName', s.CustomerName, t.CustomerName), ('ProductName', s.ProductName, t.ProductName),
                                    ('EmployeeName', s.EmployeeName, t.EmployeeName), ('CategoryName', s.CategoryName, t.CategoryName),
                                    ('ShipperName', s.ShipperName, t.ShipperName), ('CustomerCountry', s.CustomerCountry, t.CustomerCountry)) v(Col, S, T)
                WHERE v.T <> v.S
                    AND UPPER(TRIM(REPLACE(v.T, '_', ' '))) = UPPER(TRIM(v.S));
                ";
        }

        public static string UnexpectedNull_Script(string source, string target)
        {
            return $@"
                SELECT s.OrderID, s.ProductID, v.Col AS AffectedColumn, v.S AS SourceValue, v.T AS TargetValue
                FROM {source} s
                JOIN {target} t ON t.OrderID = s.OrderID AND t.ProductID = s.ProductID
                CROSS APPLY (VALUES ('CustomerName', s.CustomerName, t.CustomerName), ('ProductName', s.ProductName, t.ProductName),
                                    ('EmployeeName', s.EmployeeName, t.EmployeeName), ('CategoryName', s.CategoryName, t.CategoryName),
                                    ('ShipperName', s.ShipperName, t.ShipperName), ('CustomerCountry', s.CustomerCountry, t.CustomerCountry)) v(Col, S, T)
                WHERE v.T IS NULL AND v.S IS NOT NULL;
                ";
        }

        public static string DefaultSubstitution_Script(string source, string target)
        {
            return $@"
                SELECT s.OrderID, s.ProductID, v.Col AS AffectedColumn, v.S AS SourceValue, v.T AS TargetValue
                FROM {source} s
                JOIN {target} t ON t.OrderID = s.OrderID AND t.ProductID = s.ProductID
                CROSS APPLY (VALUES ('CustomerName', s.CustomerName, t.CustomerName), ('ProductName', s.ProductName, t.ProductName),
                                    ('EmployeeName', s.EmployeeName, t.EmployeeName), ('CategoryName', s.CategoryName, t.CategoryName),
                                    ('ShipperName', s.ShipperName, t.ShipperName), ('CustomerCountry', s.CustomerCountry, t.CustomerCountry)) v(Col, S, T)
                WHERE v.T IN ('UNKNOWN', 'N/A', 'DEFAULT', '') AND v.S <> v.T;
                ";
        }

        public static string WrongLookup_Script(string source, string target)
        {
            return $@"
                SELECT s.OrderID, s.ProductID, 'CustomerName' AS AffectedColumn, s.CustomerName AS SourceValue, t.CustomerName AS TargetValue
                FROM {source} s
                JOIN {target} t ON t.OrderID = s.OrderID AND t.ProductID = s.ProductID
                WHERE t.CustomerName <> s.CustomerName
                  AND EXISTS (SELECT 1 FROM {source} x
                              WHERE x.CustomerName = t.CustomerName AND x.CustomerID <> t.CustomerID);
                ";
        }

        public static string OrphanedChild_Script(string source, string target)
        {
            return $@"
                SELECT t.OrderID, t.ProductID, 'EmployeeName' AS AffectedColumn, s.EmployeeName AS SourceValue, t.EmployeeName AS TargetValue
                FROM {target} t
                JOIN {source} s ON s.OrderID = t.OrderID AND s.ProductID = t.ProductID
                WHERE t.EmployeeName IS NOT NULL
                  AND t.EmployeeName NOT IN ('UNKNOWN', 'N/A', 'DEFAULT', '')
                  AND NOT EXISTS (SELECT 1 FROM dbo.Employees e
                                  WHERE e.FirstName + ' ' + e.LastName = t.EmployeeName);
                ";
        }

        public static string DateShift_Script(string source, string target)
        {
            return $@"
                SELECT s.OrderID, s.ProductID, v.Col AS AffectedColumn, v.S AS SourceValue, v.T AS TargetValue
                FROM {source} s
                JOIN {target} t ON t.OrderID = s.OrderID AND t.ProductID = s.ProductID
                CROSS APPLY (VALUES ('OrderDate', s.OrderDate, t.OrderDate), ('RequiredDate', s.RequiredDate, t.RequiredDate),
                                    ('ShippedDate', s.ShippedDate, t.ShippedDate), ('OrderCreatedAt', s.OrderCreatedAt, t.OrderCreatedAt),
                                    ('OrderModifiedAt', s.OrderModifiedAt, t.OrderModifiedAt), ('LineCreatedAt', s.LineCreatedAt, t.LineCreatedAt),
                                    ('CustomerCreatedAt', s.CustomerCreatedAt, t.CustomerCreatedAt), ('ProductModifiedAt', s.ProductModifiedAt, t.ProductModifiedAt)) v(Col, S, T)
                WHERE v.T <> v.S
                AND CAST(v.T AS time) = CAST(v.S AS time)
                AND DATEDIFF(day, v.S, v.T) <> 0;
                ";
        }

        public static string ColumnSwap_Script(string source, string target)
        {
            return $@"
                SELECT s.OrderID, s.ProductID, a.Col AS SourceColumn, b.Col AS TargetColumn, a.S AS SourceValue, a.T AS TargetValue
                FROM {source} s
                JOIN {target} t ON t.OrderID = s.OrderID AND t.ProductID = s.ProductID
                CROSS APPLY (VALUES ('OrderDate', s.OrderDate, t.OrderDate), ('RequiredDate', s.RequiredDate, t.RequiredDate),
                                    ('ShippedDate', s.ShippedDate, t.ShippedDate), ('OrderCreatedAt', s.OrderCreatedAt, t.OrderCreatedAt),
                                    ('OrderModifiedAt', s.OrderModifiedAt, t.OrderModifiedAt), ('LineCreatedAt', s.LineCreatedAt, t.LineCreatedAt),
                                    ('CustomerCreatedAt', s.CustomerCreatedAt, t.CustomerCreatedAt), ('ProductModifiedAt', s.ProductModifiedAt, t.ProductModifiedAt)) a(Col, S, T)
                CROSS APPLY (VALUES ('OrderDate', s.OrderDate, t.OrderDate), ('RequiredDate', s.RequiredDate, t.RequiredDate),
                                    ('ShippedDate', s.ShippedDate, t.ShippedDate), ('OrderCreatedAt', s.OrderCreatedAt, t.OrderCreatedAt),
                                    ('OrderModifiedAt', s.OrderModifiedAt, t.OrderModifiedAt), ('LineCreatedAt', s.LineCreatedAt, t.LineCreatedAt),
                                    ('CustomerCreatedAt', s.CustomerCreatedAt, t.CustomerCreatedAt), ('ProductModifiedAt', s.ProductModifiedAt, t.ProductModifiedAt)) b(Col, S, T)
                WHERE a.Col < b.Col
                AND a.S <> b.S
                AND a.T = b.S AND b.T = a.S;
                ";
        }

        public static string RuleViolation_Script(string source, string target)
        {
            return $@"
                SELECT OrderID, ProductID, Quantity, UnitPrice, DiscountPct
                FROM {target}
                WHERE Quantity <= 0
                   OR UnitPrice < 0
                   OR DiscountPct NOT BETWEEN 0 AND 100;
                ";
        }

        /*************************** Numerical Defects ***************************/

        public const string Numeric_NumericDrift_Template = @"
            UPDATE {0} SET NetAmount = NetAmount * 1.05 WHERE OrderID = @OrderId AND ProductID = @ProductId;";

        public const string Numeric_Rounding_Template = @"
            UPDATE {0} SET UnitPrice = ROUND(UnitPrice, 0) WHERE OrderID = @OrderId AND ProductID = @ProductId;";

        /*************************** String Defects ******************************/

        public const string String_Truncation_Template = @"
            UPDATE {0} SET {1} = LEFT({1}, LEN({1}) - 3) WHERE OrderID = @OrderId AND ProductID = @ProductId;";

        public const string String_StringFormat_Template = @"
            UPDATE {0} SET {1} = REPLACE({1}, ' ', '_') WHERE OrderID = @OrderId AND ProductID = @ProductId;";

        /*************************** Date Defects ********************************/

        public const string Date_DateShift_Template = @"
            UPDATE {0} SET {1} = DATEADD(DAY, 7, {1}) WHERE OrderID = @OrderId AND ProductID = @ProductId;";

        /*************************** Structural Defects **************************/

        public const string Structural_ColumnSwap_Template = @"
            UPDATE {0} SET {1} = {2}, {2} = {1} WHERE OrderID = @OrderId AND ProductID = @ProductId;";

        /*************************** Nullability Defects **************************/

        public const string Nullability_UnexpectedNull_Template = @"
            UPDATE {0} SET {1} = @NewValue WHERE OrderID = @OrderId AND ProductID = @ProductId;";

        public const string Nullability_DefaultSubstitution_Template = @"
            UPDATE {0} SET CustomerName = 'DEFAULT' WHERE OrderID = @OrderId AND ProductID = @ProductId;";

        /*************************** Relational Defects *************************/

        public const string Relational_OrphanedChild_Template = @"
            UPDATE {0} SET {1} = @EmployeeName WHERE OrderID = @OrderId AND ProductID = @ProductId;";

        public const string BusinessLogic_OrphanedChild_Template = @"
            SELECT COUNT(*) AS ExistingCount FROM Employees WHERE FirstName + ' ' + LastName = '@EmployeeName';";

        public static string Relational_WrongLookup_Template = @"
            UPDATE {0} SET {1} = @CustomerName WHERE OrderID = @OrderId AND ProductID = @ProductId;";

        public const string BusinessLogic_RandomCustomerName_Template = @"SELECT TOP 1 CustomerName
            FROM (SELECT DISTINCT CustomerID, CustomerName FROM [Northwind].[src].[FactOrderLine]) c
            WHERE CustomerID <> @CustomerID
            ORDER BY HASHBYTES('SHA2_256', CONCAT(CustomerID, '|', @Seed));";

        /*************************** Business Logic Defects *********************/

        public const string BusinessLogic_RuleViolation_Template = @"
            UPDATE {0} SET {1} = -1 WHERE OrderID = @OrderId AND ProductID = @ProductId;";

    }
}
