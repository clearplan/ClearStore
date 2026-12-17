-- 010: FedEx shipping labels. ADDITIVE. (FedEx credentials live in StoreSetting rows, secret encrypted by the app.)
SET XACT_ABORT ON;

IF COL_LENGTH('dbo.ProductOrder','ShipWeightLbs') IS NULL
    ALTER TABLE dbo.ProductOrder ADD ShipWeightLbs decimal(6,2) NULL;   -- per-order override of the default weight

IF OBJECT_ID('dbo.OrderShipment') IS NULL
BEGIN
    CREATE TABLE dbo.OrderShipment (
        OrderShipmentId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_OrderShipment PRIMARY KEY,
        ProductOrderId  int NOT NULL,
        [Status]        nvarchar(20) NOT NULL,          -- Pending | Active | Voided
        Carrier         nvarchar(20) NOT NULL CONSTRAINT DF_OrderShipment_Carrier DEFAULT 'FedEx',
        Environment     nvarchar(20) NULL,              -- sandbox | production
        ServiceType     nvarchar(60) NULL,
        WeightLbs       decimal(6,2) NOT NULL,
        TrackingNumber  nvarchar(60) NULL,
        LabelPdf        varbinary(max) NULL,
        CreatedBy       nvarchar(256) NULL,
        CreatedDate     datetime2 NOT NULL CONSTRAINT DF_OrderShipment_Created DEFAULT SYSUTCDATETIME(),
        VoidedBy        nvarchar(256) NULL,
        VoidedDate      datetime2 NULL
    );
    CREATE INDEX IX_OrderShipment_Order ON dbo.OrderShipment (ProductOrderId);
    -- at most one live label per order (blocks double-clicks creating two FedEx shipments)
    CREATE UNIQUE INDEX UX_OrderShipment_Live ON dbo.OrderShipment (ProductOrderId) WHERE [Status] IN ('Pending','Active');
END
