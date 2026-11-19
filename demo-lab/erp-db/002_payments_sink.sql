-- File: 002_payments_sink.sql. Demo lab result sink: schema ap and the table ap.ApprovedPayments that the AP workflow's governed
-- tool writes its final record to (the platform tool is built later; the lab only provides the table and a restricted login).
-- Idempotent. The ERP's own erp.* tables stay read-only; nothing here touches them. Simulated data only.
IF SCHEMA_ID(N'ap') IS NULL EXEC (N'CREATE SCHEMA ap');
GO

IF OBJECT_ID(N'ap.ApprovedPayments', N'U') IS NULL
CREATE TABLE ap.ApprovedPayments (
    PaymentId       BIGINT         NOT NULL IDENTITY(1,1) CONSTRAINT PK_ap_ApprovedPayments PRIMARY KEY,
    InvoiceNumber   NVARCHAR(40)   NOT NULL,
    VendorCode      NVARCHAR(20)   NOT NULL,
    PoNumber        NVARCHAR(20)   NULL,
    Amount          DECIMAL(18,2)  NOT NULL,
    Currency        CHAR(3)        NOT NULL,
    Decision        NVARCHAR(30)   NOT NULL CONSTRAINT CK_ap_ApprovedPayments_Decision CHECK (Decision IN (N'auto_approved', N'approved_after_review')),
    DecidedBy       NVARCHAR(100)  NOT NULL,
    DecidedAtUtc    DATETIME2(0)   NOT NULL,
    RunId           NVARCHAR(64)   NOT NULL,
    IdempotencyKey  NVARCHAR(100)  NOT NULL,
    RecordedAtUtc   DATETIME2(3)   NOT NULL CONSTRAINT DF_ap_ApprovedPayments_Recorded DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT UQ_ap_ApprovedPayments_Idempotency UNIQUE (IdempotencyKey)
);
GO
