using static DataValidation.Core.Configuration.WarehouseOptions;
using static DataValidation.Core.Data.SqlModels;
using static SalesDW.Generator.SqlServerDdl;

namespace SalesDW.Generator
{
    public static class SQLTemplates
    {
        private static readonly ColumnDef[] ValidationRunColumns = new ColumnDef[]
        {
            new("RunId",       "NVARCHAR(100)", Nullable: false),   // e.g. 20261029_091402_local-dev
            new("RunName",     "NVARCHAR(100)", Nullable: false),
            new("RandomMode",  "VARCHAR(20)",   Nullable: false),
            new("Seed",        "INT",           Nullable: true),
            new("StartedAt",   "DATETIME2(3)",  Nullable: false, DefaultSql: "SYSUTCDATETIME()"),
            new("FinishedAt",  "DATETIME2(3)"),
            new("Status",      "VARCHAR(20)",   Nullable: false, DefaultSql: "'RUNNING'"),  // RUNNING / PASSED / FAILED / ERROR
            new("LogFile",     "NVARCHAR(400)")
        };

        private static readonly ColumnDef[] ValidationResultColumns = new ColumnDef[]
        {
            new("ResultId",    "INT",           Nullable: false, Identity: true),
            new("RunId",       "NVARCHAR(100)", Nullable: false),
            new("TableName",   "NVARCHAR(128)", Nullable: false),
            new("RuleName",    "NVARCHAR(100)", Nullable: false),
            new("FailingRows", "INT",           Nullable: false),
            new("RecordedAt",  "DATETIME2(3)",  Nullable: false, DefaultSql: "SYSUTCDATETIME()")
        };

        private static readonly ColumnDef[] FactOrderLineColumns = new ColumnDef[]
        {
            new("OrderID",              "INT",           Nullable: false),
            new("ProductID",            "INT",           Nullable: false),
            new("CustomerID",           "NCHAR(5)"),
            new("CustomerName",         "NVARCHAR(40)",  Nullable: false),
            new("CustomerCountry",      "NVARCHAR(15)",  Nullable: false),
            new("ProductName",          "NVARCHAR(40)",  Nullable: false),
            new("CategoryName",         "NVARCHAR(15)",  Nullable: false),
            new("EmployeeName",         "NVARCHAR(31)",  Nullable: false),
            new("ShipperName",          "NVARCHAR(40)",  Nullable: false),
            new("OrderDate",            "DATETIME2(3)"),
            new("OrderDateKey",         "INT"),
            new("RequiredDate",         "DATE"),
            new("ShippedDate",          "DATE"),
            new("ShipStatus",           "VARCHAR(11)",   Nullable: false),   // NOT SHIPPED / LATE / ON TIME
            new("DaysToShip",           "INT"),
            new("Quantity",             "SMALLINT",      Nullable: false),
            new("UnitPrice",            "DECIMAL(10,2)", Nullable: false),
            new("ListPrice",            "DECIMAL(10,2)"),
            new("DiscountPct",          "DECIMAL(5,2)",  Nullable: false),
            new("GrossAmount",          "DECIMAL(12,2)", Nullable: false),
            new("NetAmount",            "DECIMAL(12,2)", Nullable: false),
            new("OrderCreatedAt",       "DATETIME2(3)"),
            new("OrderModifiedAt",      "DATETIME2(3)"),
            new("LineCreatedAt",        "DATETIME2(3)"),
            new("CustomerCreatedAt",    "DATETIME2(3)"),
            new("ProductModifiedAt",    "DATETIME2(3)"),
            new("SourceLastModifiedAt", "DATETIME2(3)"),
            new("LoadBatchId",          "INT",           Nullable: false),
            new("LoadedAt",             "DATETIME2(3)")
        };

        public static readonly SqlStep[] resultsSchema = new SqlStep[]
        {
            SqlServerDdl.CreateTable("dbo.ValidationRun", ValidationRunColumns,
            primaryKey: new[] { "RunId" }, ifExists: IfTableExists.Skip),

            SqlServerDdl.CreateTable("dbo.ValidationResult", ValidationResultColumns,
            primaryKey: new[] { "ResultId" }, ifExists: IfTableExists.Skip)
        };

        public static readonly SqlStep[] factOrderLineSchema = new SqlStep[]
        {
            SqlServerDdl.CreateTable("dbo.FactOrderLine", FactOrderLineColumns,
            primaryKey: null, ifExists: IfTableExists.Skip)
        };

        public static SqlStep[] GetFactOrderLineTableSchema(string qualifiedName)
        {
            string schema = GetSchema(qualifiedName);

            return new SqlStep[]
            {
                SqlServerDdl.EnsureSchema(schema),

                SqlServerDdl.CreateTable(qualifiedName, FactOrderLineColumns, primaryKey: null, ifExists: IfTableExists.Skip)
            };
        }

        /// <summary>
        /// Terminates active connections to the specified database, restores multi-user mode,
        /// and drops the database.
        /// </summary>
        public const string KillDatabaseWithExtremePrejudice_Script = @"
            USE master;
            GO

            -- 1. Kill any active connections to the database
            DECLARE @killSessions VARCHAR(8000) = '';
            SELECT @killSessions = @killSessions + 'KILL ' + CONVERT(VARCHAR(5), spid) + ';' 
            FROM master..sysprocesses 
            WHERE dbid = DB_ID('{0}');

            IF @killSessions <> ''
                EXEC(@killSessions);
            GO

            -- 2. Change the database back to multi-user mode
            ALTER DATABASE [{0}] SET MULTI_USER WITH ROLLBACK IMMEDIATE;
            GO

            -- 3. Drop the database (only if you intend to delete it)
            DROP DATABASE [{0}];
            GO";

        public const string Drop_NorthwindDatabase_Script = @"
            IF EXISTS (SELECT * FROM sys.databases WHERE name = 'Northwind')
            BEGIN
                -- Kill all active connections immediately by forcing single-user mode
                ALTER DATABASE Northwind SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                
                -- Drop the database safely
                DROP DATABASE Northwind;
            END";

        public const string Create_Database_Script = @"
            IF DB_ID('{0}') IS NOT NULL
            BEGIN
                ALTER DATABASE {0} SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                DROP DATABASE {0};
            END;
            CREATE DATABASE {0};";

        public const string Create_NorthwindDatabase_Script = @"
            IF DB_ID('Northwind') IS NOT NULL
            BEGIN
                ALTER DATABASE Northwind SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                DROP DATABASE Northwind;
            END;
            CREATE DATABASE Northwind;";

        public const string Set_Customers_CreatedAt_Template = @"
            UPDATE b
            SET b.{1} = DATEADD(SECOND,
                            -(1 + ABS(CAST(CHECKSUM(b.CustomerID, {3}, {4}) AS BIGINT)) % @maxSeconds),
                            COALESCE(f.FirstOrderDate, @fallback))
            FROM {0} b
            LEFT JOIN (SELECT CustomerID, MIN(OrderDate) AS FirstOrderDate
                       FROM {2} GROUP BY CustomerID) f
                   ON f.CustomerID = b.CustomerID;";

        public const string Set_Orders_CreatedAt_Template = @"
            UPDATE b
            SET b.{1} = DATEADD(MILLISECOND,
                            ABS(CAST(CHECKSUM(b.OrderID, {2}, {3}) AS BIGINT)) % 86400000,
                            CAST(CAST(b.{2} AS date) AS datetime))
            FROM {0} b";

        public const string Set_Orders_ModifiedAt_Template = @"
            UPDATE b
            SET b.{1} = DATEADD(MILLISECOND,
                            ABS(CAST(CHECKSUM(b.OrderID, {2}, {3}) AS BIGINT)) % @maxSeconds,
                            b.[CreatedAt])
            FROM {0} b";

        public const string Set_OrderDetails_CreatedAt_Template = @"
            UPDATE b
               SET b.{1} = DATEADD(MILLISECOND,
                                ABS(CAST(CHECKSUM(b.OrderID, {4}, {5}) AS BIGINT)) % @maxSeconds,
                                CAST(o.{1} AS datetime))
            FROM {0} b
            JOIN {2} o
            ON o.{3} = b.{3}";

        public const string Set_Products_ModifiedAt_Template = @"
            DECLARE @anchorDate datetime2 = (SELECT MIN(OrderDate) FROM [Northwind].[dbo].[Orders]);
            UPDATE b
            SET b.{1} = DATEADD(DAY, -(1 + ABS(CAST(CHECKSUM(b.ProductID, {2}, {3}) AS BIGINT)) % 365),
                            DATEADD(MILLISECOND,
                            ABS(CAST(CHECKSUM(b.ProductID, {2}, {3}) AS BIGINT)) % @maxSeconds,
                            @anchorDate))
            FROM {0} b";

        public const string Create_FlatValidationTable_Template = @"
            DROP TABLE IF EXISTS dbo.FactOrderLine;

            CREATE TABLE dbo.FactOrderLine (
                OrderID               INT            NOT NULL,
                ProductID             INT            NOT NULL,
                CustomerID            NCHAR(5)       NULL,
                CustomerName          NVARCHAR(40)   NOT NULL,
                CustomerCountry       NVARCHAR(15)   NOT NULL,
                ProductName           NVARCHAR(40)   NOT NULL,
                CategoryName          NVARCHAR(15)   NOT NULL,
                EmployeeName          NVARCHAR(31)   NOT NULL,
                ShipperName           NVARCHAR(40)   NOT NULL,
                OrderDate             DATETIME2(3)   NULL,
                OrderDateKey          INT            NULL,
                RequiredDate          DATE           NULL,
                ShippedDate           DATE           NULL,
                ShipStatus            VARCHAR(11)    NOT NULL,
                DaysToShip            INT            NULL,
                Quantity              SMALLINT       NOT NULL,
                UnitPrice             DECIMAL(10,2)  NOT NULL,
                ListPrice             DECIMAL(10,2)  NULL,
                DiscountPct           DECIMAL(5,2)   NOT NULL,
                GrossAmount           DECIMAL(12,2)  NOT NULL,
                NetAmount             DECIMAL(12,2)  NOT NULL,
                OrderCreatedAt        DATETIME2(3)   NULL,
                OrderModifiedAt       DATETIME2(3)   NULL,
                LineCreatedAt         DATETIME2(3)   NULL,
                CustomerCreatedAt     DATETIME2(3)   NULL,
                ProductModifiedAt     DATETIME2(3)   NULL,
                SourceLastModifiedAt  DATETIME2(3)   NULL,
                LoadBatchId           INT            NOT NULL,
                LoadedAt              DATETIME2(3)   NOT NULL
                    CONSTRAINT DF_FactOrderLine_LoadedAt DEFAULT SYSUTCDATETIME()
                -- No PRIMARY KEY on purpose: a real buggy load could insert duplicates,
                -- and the validation must be able to SEE them. (Add an index instead:)
            );
            CREATE INDEX IX_FactOrderLine_Key ON dbo.FactOrderLine (OrderID, ProductID);";

        public const string Create_FactOrderLine_StagingTable_Script = @"
            CREATE OR ALTER VIEW dbo.vw_Map_FactOrderLine AS
            SELECT
                od.OrderID,
                od.ProductID,

                o.CustomerID,
                ISNULL(UPPER(TRIM(c.CompanyName)), N'UNKNOWN')                       AS CustomerName,
                ISNULL(c.Country, N'UNKNOWN')                                        AS CustomerCountry,

                TRIM(p.ProductName)                                                  AS ProductName,
                ISNULL(cat.CategoryName, N'UNCATEGORIZED')                           AS CategoryName,

                ISNULL(e.FirstName + N' ' + e.LastName, N'UNASSIGNED')               AS EmployeeName,
                ISNULL(s.CompanyName, N'UNKNOWN')                                    AS ShipperName,
                CAST(o.OrderDate AS DATETIME2(3))                                    AS OrderDate,
                CONVERT(INT, CONVERT(CHAR(8), o.OrderDate, 112))                     AS OrderDateKey,
                CAST(o.RequiredDate AS DATE)                                         AS RequiredDate,
                CAST(o.ShippedDate  AS DATE)                                         AS ShippedDate,
                CASE WHEN o.ShippedDate IS NULL                              THEN 'NOT SHIPPED'
                     WHEN CAST(o.ShippedDate AS DATE) > CAST(o.RequiredDate AS DATE) THEN 'LATE'
                     ELSE 'ON TIME' END                                              AS ShipStatus,
                DATEDIFF(DAY, o.OrderDate, o.ShippedDate)                            AS DaysToShip,

                od.Quantity,
                CAST(od.UnitPrice AS DECIMAL(10,2))                                  AS UnitPrice,
                CAST(p.UnitPrice  AS DECIMAL(10,2))                                  AS ListPrice,
                CAST(CAST(od.Discount AS DECIMAL(9,4)) * 100 AS DECIMAL(5,2))        AS DiscountPct,
                CAST(od.UnitPrice * od.Quantity AS DECIMAL(12,2))                    AS GrossAmount,
                CAST(ROUND(CAST(od.UnitPrice AS DECIMAL(19,4)) * od.Quantity
                           * (1 - CAST(od.Discount AS DECIMAL(9,4))), 2) AS DECIMAL(12,2)) AS NetAmount,

                CAST(o.CreatedAt  AS DATETIME2(3))                                   AS OrderCreatedAt,
                CAST(o.ModifiedAt AS DATETIME2(3))                                   AS OrderModifiedAt,
                CAST(od.CreatedAt AS DATETIME2(3))                                   AS LineCreatedAt,
                CAST(c.CreatedAt  AS DATETIME2(3))                                   AS CustomerCreatedAt,
                CAST(p.ModifiedAt AS DATETIME2(3))                                   AS ProductModifiedAt,
                CAST(GREATEST(o.ModifiedAt, od.CreatedAt, p.ModifiedAt) AS DATETIME2(3)) AS SourceLastModifiedAt
            FROM dbo.OrderDetails_Baseline od
            JOIN      dbo.Orders_Baseline    o   ON o.OrderID      = od.OrderID
            LEFT JOIN dbo.Customers_Baseline c   ON c.CustomerID   = o.CustomerID
            LEFT JOIN dbo.Products_Baseline  p   ON p.ProductID    = od.ProductID
            LEFT JOIN Northwind.dbo.Categories cat ON cat.CategoryID = p.CategoryID
            LEFT JOIN Northwind.dbo.Employees  e   ON e.EmployeeID   = o.EmployeeID
            LEFT JOIN Northwind.dbo.Shippers   s   ON s.ShipperID    = o.ShipVia;";

        public const string Load_FactOrderLine_From_Staging_Script2 = @"
            DECLARE @LoadBatchId INT = 1;

            INSERT INTO dbo.FactOrderLine (
                OrderID, ProductID, CustomerID, CustomerName, CustomerCountry,
                ProductName, CategoryName, EmployeeName, ShipperName,
                OrderDate, OrderDateKey, RequiredDate, ShippedDate, ShipStatus, DaysToShip,
                Quantity, UnitPrice, ListPrice, DiscountPct, GrossAmount, NetAmount,
                OrderCreatedAt, OrderModifiedAt, LineCreatedAt, CustomerCreatedAt,
                ProductModifiedAt, SourceLastModifiedAt,
                LoadBatchId)                                   -- LoadedAt comes from the DEFAULT
            SELECT
                OrderID, ProductID, CustomerID, CustomerName, CustomerCountry,
                ProductName, CategoryName, EmployeeName, ShipperName,
                OrderDate, OrderDateKey, RequiredDate, ShippedDate, ShipStatus, DaysToShip,
                Quantity, UnitPrice, ListPrice, DiscountPct, GrossAmount, NetAmount,
                OrderCreatedAt, OrderModifiedAt, LineCreatedAt, CustomerCreatedAt,
                ProductModifiedAt, SourceLastModifiedAt,
                @LoadBatchId
            FROM dbo.vw_Map_FactOrderLine;";

        public static string Load_FactOrderLine_From_Staging_Script(string destinationTable)
        {
            return $@"
            DECLARE @LoadBatchId INT = 1;

            INSERT INTO {destinationTable} (
                OrderID, ProductID, CustomerID, CustomerName, CustomerCountry,
                ProductName, CategoryName, EmployeeName, ShipperName,
                OrderDate, OrderDateKey, RequiredDate, ShippedDate, ShipStatus, DaysToShip,
                Quantity, UnitPrice, ListPrice, DiscountPct, GrossAmount, NetAmount,
                OrderCreatedAt, OrderModifiedAt, LineCreatedAt, CustomerCreatedAt,
                ProductModifiedAt, SourceLastModifiedAt,
                LoadBatchId)                                   -- LoadedAt comes from the DEFAULT
            SELECT
                OrderID, ProductID, CustomerID, CustomerName, CustomerCountry,
                ProductName, CategoryName, EmployeeName, ShipperName,
                OrderDate, OrderDateKey, RequiredDate, ShippedDate, ShipStatus, DaysToShip,
                Quantity, UnitPrice, ListPrice, DiscountPct, GrossAmount, NetAmount,
                OrderCreatedAt, OrderModifiedAt, LineCreatedAt, CustomerCreatedAt,
                ProductModifiedAt, SourceLastModifiedAt,
                @LoadBatchId
            FROM dbo.vw_Map_FactOrderLine;";
        }

        public static string GrainCheck_Script(string table)
        {
            return $@"
            SELECT (SELECT COUNT(*) FROM dbo.OrderDetails_Baseline) AS SourceLines,
            (SELECT COUNT(*) FROM {table})         AS TargetRows,
            (SELECT COUNT(*) FROM (SELECT OrderID, ProductID FROM {table}
            GROUP BY OrderID, ProductID HAVING COUNT(*) > 1) d) AS DuplicateKeys;";
        }

        public static string LookupDefaults_Script(string table)
        {
            return $@"
            SELECT SUM(CASE WHEN CustomerName = N'UNKNOWN'       THEN 1 ELSE 0 END) AS UnknownCustomers,
                    SUM(CASE WHEN CategoryName = N'UNCATEGORIZED' THEN 1 ELSE 0 END) AS Uncategorized,
                    SUM(CASE WHEN EmployeeName = N'UNASSIGNED'    THEN 1 ELSE 0 END) AS Unassigned,
                    SUM(CASE WHEN ShipperName  = N'UNKNOWN'       THEN 1 ELSE 0 END) AS UnknownShippers
            FROM {table};";
        }

        public static string Get_CompositeKeys_Script(string table)
        {
            return $@"
                SELECT OrderID, ProductID
                FROM {table}
                ORDER BY OrderID, ProductID;";
        }

        public const string HashSql = """
            SELECT
              (SELECT CHECKSUM_AGG(CHECKSUM(*)) FROM dbo.Customers_Baseline)    AS Customers,
              (SELECT CHECKSUM_AGG(CHECKSUM(*)) FROM dbo.OrderDetails_Baseline) AS OrderDetails,
              (SELECT CHECKSUM_AGG(CHECKSUM(*)) FROM dbo.Orders_Baseline)       AS Orders,
              (SELECT CHECKSUM_AGG(CHECKSUM(*)) FROM dbo.Products_Baseline)     AS Products
            """;


    }
}