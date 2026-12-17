-- 011: FedEx pickup requests (one per pickup day) and the link from a label to its pickup. ADDITIVE.
SET XACT_ABORT ON;

IF OBJECT_ID('dbo.PickupRequest') IS NULL
BEGIN
    CREATE TABLE dbo.PickupRequest (
        PickupRequestId  int IDENTITY(1,1) NOT NULL CONSTRAINT PK_PickupRequest PRIMARY KEY,
        PickupDate       date NOT NULL,
        ReadyTime        nvarchar(20) NULL,
        CloseTime        nvarchar(20) NULL,
        ConfirmationCode nvarchar(60) NULL,
        [Location]       nvarchar(60) NULL,
        [Status]         nvarchar(20) NOT NULL,          -- Pending | Active | Cancelled
        Environment      nvarchar(20) NULL,
        CreatedBy        nvarchar(256) NULL,
        CreatedDate      datetime2 NOT NULL CONSTRAINT DF_PickupRequest_Created DEFAULT SYSUTCDATETIME(),
        CancelledBy      nvarchar(256) NULL,
        CancelledDate    datetime2 NULL
    );
    -- one live pickup per day per environment: later labels for that day simply join it
    CREATE UNIQUE INDEX UX_PickupRequest_Live ON dbo.PickupRequest (PickupDate, Environment) WHERE [Status] IN ('Pending','Active');
END

IF COL_LENGTH('dbo.OrderShipment','PickupRequestId') IS NULL
    ALTER TABLE dbo.OrderShipment ADD PickupRequestId int NULL;
