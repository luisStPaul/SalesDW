/* =====================================================================
   MAPPING SPEC v1 - dbo.FactOrderLine  (flat validation target)
   =====================================================================
   Purpose : one flat table combining orders, lines, customers, products
             and their audit columns - the first target to validate.
   Grain   : ONE ROW PER ORDER LINE  ->  business key (OrderID, ProductID)
   Sources : dbo.Orders_Baseline, dbo.OrderDetails_Baseline,
             dbo.Customers_Baseline, dbo.Products_Baseline  (this database)
             Northwind.dbo.Categories, .Employees, .Shippers  (lookups, not copied)
   Rule    : every line in OrderDetails_Baseline produces exactly one target row.
             Lookups never drop a line (LEFT JOIN + defaults).

   ---------------------------------------------------------------------
   #  TARGET COLUMN          TYPE            SOURCE / RULE
   ---------------------------------------------------------------------
   KEYS
   1  OrderID                INT             OrderDetails.OrderID
   2  ProductID              INT             OrderDetails.ProductID

   CUSTOMER
   3  CustomerID             NCHAR(5)        Orders.CustomerID
   4  CustomerName           NVARCHAR(40)    UPPER(TRIM(Customers.CompanyName)); 'UNKNOWN' if no match
   5  CustomerCountry        NVARCHAR(15)    Customers.Country; 'UNKNOWN' if NULL/no match

   PRODUCT
   6  ProductName            NVARCHAR(40)    TRIM(Products.ProductName)
   7  CategoryName           NVARCHAR(15)    Categories.CategoryName; 'UNCATEGORIZED' if NULL/no match

   ORDER
   8  EmployeeName           NVARCHAR(31)    Employees.FirstName + ' ' + LastName; 'UNASSIGNED' if no match
   9  ShipperName            NVARCHAR(40)    Shippers.CompanyName (via Orders.ShipVia); 'UNKNOWN' if no match
   10 OrderDate              DATETIME2(3)    Orders.OrderDate (date + time)
   11 OrderDateKey           INT             OrderDate as YYYYMMDD
   12 RequiredDate           DATE            CAST(Orders.RequiredDate AS DATE)
   13 ShippedDate            DATE            CAST(Orders.ShippedDate AS DATE); NULL if not shipped
   14 ShipStatus             VARCHAR(11)     'NOT SHIPPED' if ShippedDate IS NULL
                                             'LATE'        if ShippedDate > RequiredDate
                                             'ON TIME'     otherwise
   15 DaysToShip             INT             DATEDIFF(DAY, OrderDate, ShippedDate); NULL if not shipped

   AMOUNTS (decimal math - Discount is REAL in the source, cast before use)
   16 Quantity               SMALLINT        OrderDetails.Quantity
   17 UnitPrice              DECIMAL(10,2)   OrderDetails.UnitPrice (price at time of sale)
   18 ListPrice              DECIMAL(10,2)   Products.UnitPrice (current catalog price)
   19 DiscountPct            DECIMAL(5,2)    OrderDetails.Discount * 100
   20 GrossAmount            DECIMAL(12,2)   UnitPrice * Quantity
   21 NetAmount              DECIMAL(12,2)   ROUND(UnitPrice * Quantity * (1 - Discount), 2)

   AUDIT / LINEAGE (copied from sources)
   22 OrderCreatedAt         DATETIME2(3)    Orders.CreatedAt
   23 OrderModifiedAt        DATETIME2(3)    Orders.ModifiedAt
   24 LineCreatedAt          DATETIME2(3)    OrderDetails.CreatedAt
   25 CustomerCreatedAt      DATETIME2(3)    Customers.CreatedAt
   26 ProductModifiedAt      DATETIME2(3)    Products.ModifiedAt
   27 SourceLastModifiedAt   DATETIME2(3)    GREATEST(OrderModifiedAt, LineCreatedAt, ProductModifiedAt)
                                             -> watermark for future incremental loads

   LOAD METADATA (set by the load, NOT by the mapping -> excluded from comparisons)
   28 LoadBatchId            INT             supplied by the load process
   29 LoadedAt               DATETIME2(3)    SYSUTCDATETIME() at insert
   ===================================================================== */


/* ---------------------------------------------------------------------
   1. TARGET TABLE
   --------------------------------------------------------------------- */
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
CREATE INDEX IX_FactOrderLine_Key ON dbo.FactOrderLine (OrderID, ProductID);
GO


/* ---------------------------------------------------------------------
   2. THE MAPPING AS SQL (= "expected target")
   --------------------------------------------------------------------- */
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
LEFT JOIN Northwind.dbo.Shippers   s   ON s.ShipperID    = o.ShipVia;
GO

/* Design notes (good interview material):
   - Base table = OrderDetails_Baseline -> guarantees the grain.
   - JOIN to Orders (every line must have an order); LEFT JOIN to lookups
     so a missing customer/product/category never silently drops a line.
   - Defaults ('UNKNOWN', 'UNCATEGORIZED') make missing lookups VISIBLE
     and countable instead of NULL.
   - Discount is REAL (float). Casting to DECIMAL before multiplying gives
     exact, repeatable rounding - float math can round 0.005 either way.
   - GREATEST (SQL Server 2022+) ignores NULLs, so one missing audit value
     doesn't make the whole watermark NULL.
   - ShipStatus compares DATES, not date+time, so an order shipped later
     on its required date counts as on time. (A spec decision - write it down.) */


/* ---------------------------------------------------------------------
   3. THE LOAD (simulated ETL)
   --------------------------------------------------------------------- */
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
FROM dbo.vw_Map_FactOrderLine;
GO


/* ---------------------------------------------------------------------
   4. SANITY CHECKS RIGHT AFTER THE LOAD (all should return 0 / PASS
      before any defects are introduced)
   --------------------------------------------------------------------- */

-- 4a. Grain: target rows = source lines, and no duplicate keys
SELECT (SELECT COUNT(*) FROM dbo.OrderDetails_Baseline) AS SourceLines,
       (SELECT COUNT(*) FROM dbo.FactOrderLine)         AS TargetRows,
       (SELECT COUNT(*) FROM (SELECT OrderID, ProductID FROM dbo.FactOrderLine
                              GROUP BY OrderID, ProductID HAVING COUNT(*) > 1) d) AS DuplicateKeys;

-- 4b. Lookup defaults used (non-zero = orphans in the source, worth investigating)
SELECT SUM(CASE WHEN CustomerName = N'UNKNOWN'       THEN 1 ELSE 0 END) AS UnknownCustomers,
       SUM(CASE WHEN CategoryName = N'UNCATEGORIZED' THEN 1 ELSE 0 END) AS Uncategorized,
       SUM(CASE WHEN EmployeeName = N'UNASSIGNED'    THEN 1 ELSE 0 END) AS Unassigned,
       SUM(CASE WHEN ShipperName  = N'UNKNOWN'       THEN 1 ELSE 0 END) AS UnknownShippers
FROM dbo.FactOrderLine;

-- 4c. Business rules inside the target (each count should be 0)
SELECT
  SUM(CASE WHEN NetAmount > GrossAmount                                   THEN 1 ELSE 0 END) AS NetAboveGross,
  SUM(CASE WHEN ShipStatus = 'NOT SHIPPED' AND ShippedDate IS NOT NULL    THEN 1 ELSE 0 END) AS StatusVsShippedDate,
  SUM(CASE WHEN ShipStatus = 'LATE' AND ShippedDate <= RequiredDate       THEN 1 ELSE 0 END) AS LateButOnTime,
  SUM(CASE WHEN DaysToShip < 0                                            THEN 1 ELSE 0 END) AS ShippedBeforeOrdered,
  SUM(CASE WHEN OrderDateKey <> CONVERT(INT, CONVERT(CHAR(8), OrderDate, 112)) THEN 1 ELSE 0 END) AS DateKeyMismatch,
  SUM(CASE WHEN OrderModifiedAt < OrderCreatedAt                          THEN 1 ELSE 0 END) AS ModifiedBeforeCreated,
  SUM(CASE WHEN OrderCreatedAt < OrderDate                                THEN 1 ELSE 0 END) AS CreatedBeforeOrdered,  -- mind UTC vs local
  SUM(CASE WHEN SourceLastModifiedAt < OrderModifiedAt                    THEN 1 ELSE 0 END) AS WatermarkTooEarly,
  SUM(CASE WHEN LoadedAt < SourceLastModifiedAt                           THEN 1 ELSE 0 END) AS LoadedBeforeModified
FROM dbo.FactOrderLine;

-- 4d. Full source-vs-target comparison (mapping columns only - metadata excluded)
SELECT COUNT(*) AS RowsDifferent
FROM (
    SELECT OrderID, ProductID, CustomerID, CustomerName, CustomerCountry, ProductName,
           CategoryName, EmployeeName, ShipperName, OrderDate, OrderDateKey, RequiredDate,
           ShippedDate, ShipStatus, DaysToShip, Quantity, UnitPrice, ListPrice, DiscountPct,
           GrossAmount, NetAmount, OrderCreatedAt, OrderModifiedAt, LineCreatedAt,
           CustomerCreatedAt, ProductModifiedAt, SourceLastModifiedAt
    FROM dbo.vw_Map_FactOrderLine
    EXCEPT
    SELECT OrderID, ProductID, CustomerID, CustomerName, CustomerCountry, ProductName,
           CategoryName, EmployeeName, ShipperName, OrderDate, OrderDateKey, RequiredDate,
           ShippedDate, ShipStatus, DaysToShip, Quantity, UnitPrice, ListPrice, DiscountPct,
           GrossAmount, NetAmount, OrderCreatedAt, OrderModifiedAt, LineCreatedAt,
           CustomerCreatedAt, ProductModifiedAt, SourceLastModifiedAt
    FROM dbo.FactOrderLine
) x;
