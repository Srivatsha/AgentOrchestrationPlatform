-- File: 001_schema.sql. Demo lab ERP schema (simulated data only). Idempotent: every object is created only when missing.
-- Runs in whatever database the connection names; it never creates the database itself.
IF SCHEMA_ID(N'erp') IS NULL EXEC (N'CREATE SCHEMA erp');
GO

IF OBJECT_ID(N'erp.Vendors', N'U') IS NULL
CREATE TABLE erp.Vendors (
    VendorId      INT            NOT NULL CONSTRAINT PK_erp_Vendors PRIMARY KEY,
    Code          NVARCHAR(20)   NOT NULL,
    Name          NVARCHAR(120)  NOT NULL,
    TaxId         NVARCHAR(30)   NOT NULL,
    AddressLine1  NVARCHAR(120)  NOT NULL,
    City          NVARCHAR(60)   NOT NULL,
    PostalCode    NVARCHAR(20)   NOT NULL,
    Country       CHAR(2)        NOT NULL,
    Currency      CHAR(3)        NOT NULL,
    PaymentTerms  NVARCHAR(30)   NOT NULL,
    Status        NVARCHAR(10)   NOT NULL CONSTRAINT CK_erp_Vendors_Status CHECK (Status IN (N'Active', N'Blocked')),
    Industry      NVARCHAR(40)   NOT NULL,
    BankName      NVARCHAR(80)   NOT NULL,
    Iban          NVARCHAR(40)   NULL,
    AccountNumber NVARCHAR(30)   NULL,
    RoutingNumber NVARCHAR(30)   NULL,
    CONSTRAINT UQ_erp_Vendors_Code UNIQUE (Code)
);
GO

IF OBJECT_ID(N'erp.PurchaseOrders', N'U') IS NULL
CREATE TABLE erp.PurchaseOrders (
    PoId      INT           NOT NULL CONSTRAINT PK_erp_PurchaseOrders PRIMARY KEY,
    PoNumber  NVARCHAR(20)  NOT NULL,
    VendorId  INT           NOT NULL CONSTRAINT FK_erp_PO_Vendor REFERENCES erp.Vendors (VendorId),
    PoDate    DATE          NOT NULL,
    Currency  CHAR(3)       NOT NULL,
    Status    NVARCHAR(20)  NOT NULL CONSTRAINT CK_erp_PO_Status CHECK (Status IN (N'Open', N'PartiallyReceived', N'Closed')),
    Buyer     NVARCHAR(60)  NOT NULL,
    CONSTRAINT UQ_erp_PO_Number UNIQUE (PoNumber)
);
GO

IF OBJECT_ID(N'erp.PurchaseOrderLines', N'U') IS NULL
CREATE TABLE erp.PurchaseOrderLines (
    PoLineId    INT            NOT NULL CONSTRAINT PK_erp_PurchaseOrderLines PRIMARY KEY,
    PoId        INT            NOT NULL CONSTRAINT FK_erp_POL_PO REFERENCES erp.PurchaseOrders (PoId),
    [LineNo]    INT            NOT NULL,
    ItemCode    NVARCHAR(30)   NOT NULL,
    Description NVARCHAR(120)  NOT NULL,
    QtyOrdered  DECIMAL(18,3)  NOT NULL,
    UnitPrice   DECIMAL(18,4)  NOT NULL,
    Uom         NVARCHAR(10)   NOT NULL,
    TaxRate     DECIMAL(5,2)   NOT NULL,
    CONSTRAINT UQ_erp_POL_PoLine UNIQUE (PoId, [LineNo])
);
GO

IF OBJECT_ID(N'erp.GoodsReceipts', N'U') IS NULL
CREATE TABLE erp.GoodsReceipts (
    ReceiptId    INT           NOT NULL CONSTRAINT PK_erp_GoodsReceipts PRIMARY KEY,
    ReceiptNo    NVARCHAR(20)  NOT NULL,
    PoId         INT           NOT NULL CONSTRAINT FK_erp_GR_PO REFERENCES erp.PurchaseOrders (PoId),
    ReceiptDate  DATE          NOT NULL,
    CONSTRAINT UQ_erp_GR_Number UNIQUE (ReceiptNo)
);
GO

IF OBJECT_ID(N'erp.GoodsReceiptLines', N'U') IS NULL
CREATE TABLE erp.GoodsReceiptLines (
    ReceiptLineId INT            NOT NULL CONSTRAINT PK_erp_GoodsReceiptLines PRIMARY KEY,
    ReceiptId     INT            NOT NULL CONSTRAINT FK_erp_GRL_GR REFERENCES erp.GoodsReceipts (ReceiptId),
    PoLineId      INT            NOT NULL CONSTRAINT FK_erp_GRL_POL REFERENCES erp.PurchaseOrderLines (PoLineId),
    QtyReceived   DECIMAL(18,3)  NOT NULL
);
GO

IF OBJECT_ID(N'erp.Invoices', N'U') IS NULL
CREATE TABLE erp.Invoices (
    InvoiceId      INT            NOT NULL CONSTRAINT PK_erp_Invoices PRIMARY KEY,
    VendorId       INT            NOT NULL CONSTRAINT FK_erp_Inv_Vendor REFERENCES erp.Vendors (VendorId),
    InvoiceNumber  NVARCHAR(40)   NOT NULL,
    PoId           INT            NULL CONSTRAINT FK_erp_Inv_PO REFERENCES erp.PurchaseOrders (PoId),
    InvoiceDate    DATE           NOT NULL,
    Amount         DECIMAL(18,2)  NOT NULL,
    Currency       CHAR(3)        NOT NULL,
    Status         NVARCHAR(10)   NOT NULL CONSTRAINT CK_erp_Inv_Status CHECK (Status IN (N'Posted', N'Paid', N'OnHold')),
    CONSTRAINT UQ_erp_Inv_VendorNumber UNIQUE (VendorId, InvoiceNumber)
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_erp_GRL_PoLine' AND object_id = OBJECT_ID(N'erp.GoodsReceiptLines'))
    CREATE INDEX IX_erp_GRL_PoLine ON erp.GoodsReceiptLines (PoLineId) INCLUDE (QtyReceived);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_erp_PO_Vendor' AND object_id = OBJECT_ID(N'erp.PurchaseOrders'))
    CREATE INDEX IX_erp_PO_Vendor ON erp.PurchaseOrders (VendorId);
GO
