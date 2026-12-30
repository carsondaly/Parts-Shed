IF DB_ID(N'FarmInventory') IS NULL CREATE DATABASE FarmInventory;
GO
USE FarmInventory;
GO
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.Part', N'U') IS NULL
BEGIN
    BEGIN TRANSACTION;
    CREATE TABLE dbo.Part (
        Id int IDENTITY PRIMARY KEY,
        Number nvarchar(100) NOT NULL UNIQUE,
        Description nvarchar(250) NOT NULL,
        Bin nvarchar(100) NOT NULL,
        ReorderLevel int NOT NULL CHECK (ReorderLevel >= 0),
        SupplierUrl nvarchar(2048) NOT NULL
    );
    CREATE TABLE dbo.Equipment (
        Id int IDENTITY PRIMARY KEY,
        Name nvarchar(100) NOT NULL UNIQUE,
        Make nvarchar(100) NOT NULL,
        Model nvarchar(100) NOT NULL
    );
    CREATE TABLE dbo.Fitment (
        PartId int NOT NULL REFERENCES dbo.Part(Id),
        EquipmentId int NOT NULL REFERENCES dbo.Equipment(Id),
        PRIMARY KEY (PartId, EquipmentId)
    );
    CREATE TABLE dbo.Movement (
        Id bigint IDENTITY PRIMARY KEY,
        PartId int NOT NULL REFERENCES dbo.Part(Id),
        EquipmentId int NULL REFERENCES dbo.Equipment(Id),
        Quantity int NOT NULL CHECK (Quantity <> 0),
        RecordedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_Movement_Part ON dbo.Movement(PartId, Id);
    CREATE ROLE InventoryViewer;
    GRANT SELECT ON dbo.Part TO InventoryViewer;
    GRANT SELECT ON dbo.Equipment TO InventoryViewer;
    GRANT SELECT ON dbo.Fitment TO InventoryViewer;
    GRANT SELECT ON dbo.Movement TO InventoryViewer;
    CREATE ROLE InventoryEditor;
    ALTER ROLE InventoryViewer ADD MEMBER InventoryEditor;
    GRANT INSERT, UPDATE ON dbo.Part TO InventoryEditor;
    GRANT INSERT, UPDATE ON dbo.Equipment TO InventoryEditor;
    GRANT INSERT, DELETE ON dbo.Fitment TO InventoryEditor;
    GRANT INSERT ON dbo.Movement TO InventoryEditor;
    COMMIT;
END;
GO
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH(N'dbo.Part', N'Barcode') IS NULL
    ALTER TABLE dbo.Part ADD Barcode nvarchar(100) NOT NULL CONSTRAINT DF_Part_Barcode DEFAULT N'';
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Part') AND name = N'UX_Part_Barcode')
    EXEC sys.sp_executesql N'CREATE UNIQUE INDEX UX_Part_Barcode ON dbo.Part(Barcode) WHERE Barcode <> N''''';
COMMIT;
GO
IF COL_LENGTH(N'dbo.Part', N'IsConsumable') IS NULL
    ALTER TABLE dbo.Part ADD IsConsumable bit NOT NULL
        CONSTRAINT DF_Part_IsConsumable DEFAULT 0;
GO
SET XACT_ABORT ON;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Equipment') AND name = N'UX_Equipment_Name')
BEGIN
    BEGIN TRANSACTION;
    DECLARE @nameConstraint sysname = (
        SELECT kc.name FROM sys.key_constraints kc
        JOIN sys.index_columns ic ON ic.object_id = kc.parent_object_id AND ic.index_id = kc.unique_index_id
        JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE kc.parent_object_id = OBJECT_ID(N'dbo.Equipment') AND kc.type = 'UQ' AND c.name = N'Name'
    );
    IF @nameConstraint IS NOT NULL
    BEGIN
        DECLARE @dropNameConstraint nvarchar(400) =
            N'ALTER TABLE dbo.Equipment DROP CONSTRAINT ' + QUOTENAME(@nameConstraint);
        EXEC sys.sp_executesql @dropNameConstraint;
    END;
    CREATE UNIQUE INDEX UX_Equipment_Name ON dbo.Equipment(Name) WHERE Name <> N'';
    COMMIT;
END;
GO
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH(N'dbo.Part', N'IsArchived') IS NULL
    ALTER TABLE dbo.Part ADD IsArchived bit NOT NULL CONSTRAINT DF_Part_IsArchived DEFAULT 0;
IF COL_LENGTH(N'dbo.Equipment', N'IsArchived') IS NULL
    ALTER TABLE dbo.Equipment ADD IsArchived bit NOT NULL CONSTRAINT DF_Equipment_IsArchived DEFAULT 0;
IF OBJECT_ID(N'dbo.MobileStockBatch', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.MobileStockBatch (RequestId uniqueidentifier PRIMARY KEY);
    GRANT SELECT, INSERT ON dbo.MobileStockBatch TO InventoryEditor;
END;
COMMIT;
