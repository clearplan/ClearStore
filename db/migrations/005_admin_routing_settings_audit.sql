-- 005: store admin capabilities, notification routing, settings, audit log.
-- ADDITIVE; safe while the previous build is live (it never touches these tables).
SET XACT_ABORT ON;

IF OBJECT_ID('dbo.StoreAdmin') IS NULL
CREATE TABLE dbo.StoreAdmin (
    StoreAdminId        int IDENTITY(1,1) CONSTRAINT PK_StoreAdmin PRIMARY KEY,
    UserPrincipalName   nvarchar(256) NOT NULL,
    ObjectId            nvarchar(64)  NULL,
    DisplayName         nvarchar(256) NULL,
    IsActive            bit NOT NULL CONSTRAINT DF_StoreAdmin_IsActive DEFAULT 1,
    CanManageCatalog    bit NOT NULL CONSTRAINT DF_StoreAdmin_Catalog DEFAULT 0,
    CanApproveOrders    bit NOT NULL CONSTRAINT DF_StoreAdmin_Approve DEFAULT 0,
    CanProcessOrders    bit NOT NULL CONSTRAINT DF_StoreAdmin_Process DEFAULT 0,
    CanReconcileInvoices bit NOT NULL CONSTRAINT DF_StoreAdmin_Invoices DEFAULT 0,
    CanViewReports      bit NOT NULL CONSTRAINT DF_StoreAdmin_Reports DEFAULT 0,
    CanManageAdmins     bit NOT NULL CONSTRAINT DF_StoreAdmin_Admins DEFAULT 0,
    CanManageSettings   bit NOT NULL CONSTRAINT DF_StoreAdmin_Settings DEFAULT 0,
    AddedBy             nvarchar(256) NULL,
    AddedDate           datetime2 NOT NULL CONSTRAINT DF_StoreAdmin_Added DEFAULT SYSUTCDATETIME(),
    ModifiedBy          nvarchar(256) NULL,
    ModifiedDate        datetime2 NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_StoreAdmin_Upn')
    CREATE UNIQUE INDEX UX_StoreAdmin_Upn ON dbo.StoreAdmin (UserPrincipalName);

IF OBJECT_ID('dbo.NotificationRoute') IS NULL
CREATE TABLE dbo.NotificationRoute (
    NotificationRouteId int IDENTITY(1,1) CONSTRAINT PK_NotificationRoute PRIMARY KEY,
    EventType     nvarchar(50)  NOT NULL,   -- OrderSubmitted, OrderApproved, OrderRejected, OrderShipped, VendorOrderSent, LowStock
    RecipientType nvarchar(10)  NOT NULL,   -- Address | Group
    Recipient     nvarchar(256) NOT NULL,   -- email address, or Entra group object id
    Label         nvarchar(256) NULL,       -- friendly name shown in the UI
    IsActive      bit NOT NULL CONSTRAINT DF_NotificationRoute_Active DEFAULT 1,
    AddedBy       nvarchar(256) NULL,
    AddedDate     datetime2 NOT NULL CONSTRAINT DF_NotificationRoute_Added DEFAULT SYSUTCDATETIME()
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_NotificationRoute_Event')
    CREATE INDEX IX_NotificationRoute_Event ON dbo.NotificationRoute (EventType);

IF OBJECT_ID('dbo.StoreSetting') IS NULL
CREATE TABLE dbo.StoreSetting (
    SettingKey   nvarchar(100) NOT NULL CONSTRAINT PK_StoreSetting PRIMARY KEY,
    SettingValue nvarchar(max) NULL,
    ModifiedBy   nvarchar(256) NULL,
    ModifiedDate datetime2 NULL
);

IF OBJECT_ID('dbo.AuditLog') IS NULL
CREATE TABLE dbo.AuditLog (
    AuditLogId bigint IDENTITY(1,1) CONSTRAINT PK_AuditLog PRIMARY KEY,
    EventDate  datetime2 NOT NULL CONSTRAINT DF_AuditLog_Date DEFAULT SYSUTCDATETIME(),
    [User]     nvarchar(256) NULL,
    Entity     nvarchar(100) NOT NULL,
    EntityId   nvarchar(100) NULL,
    Action     nvarchar(100) NOT NULL,
    Detail     nvarchar(max) NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_AuditLog_Entity')
    CREATE INDEX IX_AuditLog_Entity ON dbo.AuditLog (Entity, EntityId, EventDate DESC);

-- Preserve today's behaviour: order notices go to the existing Entra group until an admin changes routing.
EXEC('IF NOT EXISTS (SELECT 1 FROM dbo.NotificationRoute WHERE EventType = ''OrderSubmitted'')
      INSERT dbo.NotificationRoute (EventType, RecipientType, Recipient, Label, AddedBy)
      VALUES (''OrderSubmitted'', ''Group'', ''009818de-b8ca-4a9e-a5d6-411a09ce8fec'', ''Web store order recipients (Entra group)'', ''migration'')');
