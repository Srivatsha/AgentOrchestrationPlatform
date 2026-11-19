-- File: 000_reset.sql. Demo lab ERP: drops the lab tables only (never the database, never other schemas).
-- Also drops the payments sink table ap.ApprovedPayments (the schema and the writer login grants stay). Run by `seed --reset` before 001_schema.sql. Dependency order: children first.
IF OBJECT_ID(N'ap.ApprovedPayments', N'U') IS NOT NULL DROP TABLE ap.ApprovedPayments;
IF OBJECT_ID(N'erp.GoodsReceiptLines', N'U') IS NOT NULL DROP TABLE erp.GoodsReceiptLines;
IF OBJECT_ID(N'erp.GoodsReceipts', N'U') IS NOT NULL DROP TABLE erp.GoodsReceipts;
IF OBJECT_ID(N'erp.Invoices', N'U') IS NOT NULL DROP TABLE erp.Invoices;
IF OBJECT_ID(N'erp.PurchaseOrderLines', N'U') IS NOT NULL DROP TABLE erp.PurchaseOrderLines;
IF OBJECT_ID(N'erp.PurchaseOrders', N'U') IS NOT NULL DROP TABLE erp.PurchaseOrders;
IF OBJECT_ID(N'erp.Vendors', N'U') IS NOT NULL DROP TABLE erp.Vendors;
