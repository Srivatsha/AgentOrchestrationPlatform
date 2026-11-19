// File: OpenApiDocument.cs. Hand-written OpenAPI 3.0 document of the mock ERP API, with the X-Api-Key security scheme
// and response schemas matching the record types in ErpRepository.cs. Served at /openapi.json. Development only.
namespace AgentPlatform.DemoLab.ErpApi;

/// <summary>Builds the OpenAPI document as plain dictionaries (serialised by System.Text.Json).</summary>
public static class OpenApiDocument
{
    /// <summary>Every route the API maps, as OpenAPI path templates; a test checks these against the endpoint table.</summary>
    public static readonly string[] Paths =
    {
        "/api/v1/health", "/api/v1/vendors", "/api/v1/vendors/{code}", "/api/v1/purchase-orders",
        "/api/v1/purchase-orders/{poNumber}", "/api/v1/purchase-orders/{poNumber}/receipts", "/api/v1/receipts/{receiptNo}",
        "/api/v1/invoices/lookup", "/api/v1/payments", "/api/v1/payments/{idempotencyKey}",
    };

    private static Dictionary<string, object> Ref(string name) => new() { ["$ref"] = $"#/components/schemas/{name}" };
    private static Dictionary<string, object> Str(bool nullable = false) => nullable ? new() { ["type"] = "string", ["nullable"] = true } : new() { ["type"] = "string" };
    private static Dictionary<string, object> Num() => new() { ["type"] = "number" };
    private static Dictionary<string, object> Int() => new() { ["type"] = "integer" };
    private static Dictionary<string, object> DateTimeSchema() => new() { ["type"] = "string", ["format"] = "date-time" };
    private static Dictionary<string, object> Date() => new() { ["type"] = "string", ["format"] = "date" };
    private static Dictionary<string, object> Arr(object items) => new() { ["type"] = "array", ["items"] = items };

    /// <summary>Builds an object schema with the given properties, all required.</summary>
    private static Dictionary<string, object> Obj(params (string Name, object Schema)[] props) => new()
    {
        ["type"] = "object",
        ["required"] = props.Where(p => !(p.Schema is Dictionary<string, object> d && d.ContainsKey("nullable"))).Select(p => p.Name).ToArray(),
        ["properties"] = props.ToDictionary(p => p.Name, p => p.Schema),
    };

    /// <summary>Builds a response entry that returns JSON of the given schema.</summary>
    private static Dictionary<string, object> Json(string description, object schema) => new()
    {
        ["description"] = description,
        ["content"] = new Dictionary<string, object> { ["application/json"] = new Dictionary<string, object> { ["schema"] = schema } },
    };

    /// <summary>Builds a problem+json response entry.</summary>
    private static Dictionary<string, object> Problem(string description) => new()
    {
        ["description"] = description,
        ["content"] = new Dictionary<string, object> { ["application/problem+json"] = new Dictionary<string, object> { ["schema"] = Ref("Problem") } },
    };

    /// <summary>Builds a query or path parameter.</summary>
    private static Dictionary<string, object> Param(string name, string where, bool required, object schema, string description) => new()
    {
        ["name"] = name, ["in"] = where, ["required"] = required, ["schema"] = schema, ["description"] = description,
    };

    /// <summary>Builds a GET operation.</summary>
    private static Dictionary<string, object> Get(string id, string summary, object[] parameters, object ok, bool secured = true, bool notFound = false)
    {
        var responses = new Dictionary<string, object> { ["200"] = ok };
        responses["400"] = Problem("Invalid request");
        if (secured) responses["401"] = Problem("Missing or invalid X-Api-Key");
        if (notFound) responses["404"] = Problem("Not found");
        var op = new Dictionary<string, object> { ["operationId"] = id, ["summary"] = summary, ["parameters"] = parameters, ["responses"] = responses };
        op["security"] = secured ? new object[] { new Dictionary<string, object> { ["apiKey"] = Array.Empty<string>() } } : Array.Empty<object>();
        return new Dictionary<string, object> { ["get"] = op };
    }

    /// <summary>
    /// Builds the whole document.
    /// Steps: describe schemas that mirror the C# records, then each path with its parameters and responses, then the
    /// apiKey security scheme (header X-Api-Key) applied globally except on health.
    /// </summary>
    public static Dictionary<string, object> Build(string serverUrl)
    {
        var paging = new object[]
        {
            Param("page", "query", false, new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 1, ["default"] = 1 }, "1-based page number"),
            Param("pageSize", "query", false, new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 100, ["default"] = 25 }, "Items per page (max 100)"),
        };
        object Page(string item) => Obj(("items", Arr(Ref(item))), ("pageNumber", Int()), ("pageSize", Int()), ("total", Int()));

        var schemas = new Dictionary<string, object>
        {
            ["Problem"] = Obj(("type", Str()), ("title", Str()), ("status", Int()), ("detail", Str(true))),
            ["BankDetails"] = Obj(("bankName", Str()), ("iban", Str(true)), ("accountNumber", Str(true)), ("routingNumber", Str(true))),
            ["Address"] = Obj(("line1", Str()), ("city", Str()), ("postalCode", Str()), ("country", Str())),
            ["Vendor"] = Obj(("code", Str()), ("name", Str()), ("taxId", Str()), ("address", Ref("Address")), ("currency", Str()),
                ("paymentTerms", Str()), ("status", new Dictionary<string, object> { ["type"] = "string", ["enum"] = new[] { "Active", "Blocked" } }),
                ("industry", Str()), ("bank", Ref("BankDetails"))),
            ["VendorPage"] = Page("Vendor"),
            ["PurchaseOrderSummary"] = Obj(("poNumber", Str()), ("vendorCode", Str()), ("vendorName", Str()), ("poDate", Date()), ("currency", Str()),
                ("status", new Dictionary<string, object> { ["type"] = "string", ["enum"] = new[] { "Open", "PartiallyReceived", "Closed" } }),
                ("buyer", Str()), ("lineCount", Int()), ("netTotal", Num())),
            ["PurchaseOrderSummaryPage"] = Page("PurchaseOrderSummary"),
            ["PurchaseOrderLine"] = Obj(("lineNo", Int()), ("itemCode", Str()), ("description", Str()), ("qtyOrdered", Num()), ("qtyReceived", Num()),
                ("unitPrice", Num()), ("uom", Str()), ("taxRate", Num())),
            ["PurchaseOrder"] = Obj(("poNumber", Str()), ("vendorCode", Str()), ("vendorName", Str()), ("poDate", Date()), ("currency", Str()),
                ("status", Str()), ("buyer", Str()), ("lines", Arr(Ref("PurchaseOrderLine")))),
            ["ReceiptLine"] = Obj(("poLineNo", Int()), ("itemCode", Str()), ("qtyReceived", Num())),
            ["Receipt"] = Obj(("receiptNo", Str()), ("poNumber", Str()), ("receiptDate", Date()), ("lines", Arr(Ref("ReceiptLine")))),
            ["InvoiceLookup"] = Obj(("vendorCode", Str()), ("invoiceNumber", Str()), ("poNumber", Str(true)), ("invoiceDate", Date()),
                ("amount", Num()), ("currency", Str()), ("status", Str())),
            ["Payment"] = Obj(("invoiceNumber", Str()), ("vendorCode", Str()), ("poNumber", Str(true)), ("amount", Num()), ("currency", Str()),
                ("decision", new Dictionary<string, object> { ["type"] = "string", ["enum"] = new[] { "auto_approved", "approved_after_review" } }),
                ("decidedBy", Str()), ("decidedAt", DateTimeSchema()), ("runId", Str()), ("idempotencyKey", Str()), ("recordedAt", DateTimeSchema())),
            ["PaymentPage"] = Page("Payment"),
            ["Health"] = Obj(("status", Str()), ("database", Str())),
        };

        var paths = new Dictionary<string, object>
        {
            ["/api/v1/health"] = Get("getHealth", "Liveness and database reachability (anonymous)", Array.Empty<object>(), Json("Healthy", Ref("Health")), secured: false),
            ["/api/v1/vendors"] = Get("listVendors", "List vendors",
                paging.Append(Param("q", "query", false, Str(), "Matches vendor code or name (contains)")).ToArray(), Json("A page of vendors", Ref("VendorPage"))),
            ["/api/v1/vendors/{code}"] = Get("getVendor", "Get a vendor by code",
                new object[] { Param("code", "path", true, Str(), "Vendor code, e.g. V1001") }, Json("The vendor", Ref("Vendor")), notFound: true),
            ["/api/v1/purchase-orders"] = Get("listPurchaseOrders", "List purchase orders",
                paging.Concat(new object[]
                {
                    Param("vendor", "query", false, Str(), "Vendor code filter"),
                    Param("status", "query", false, new Dictionary<string, object> { ["type"] = "string", ["enum"] = new[] { "Open", "PartiallyReceived", "Closed" } }, "Status filter"),
                }).ToArray(), Json("A page of purchase orders", Ref("PurchaseOrderSummaryPage"))),
            ["/api/v1/purchase-orders/{poNumber}"] = Get("getPurchaseOrder", "Get a purchase order with lines and received quantities",
                new object[] { Param("poNumber", "path", true, Str(), "PO number, e.g. PO-100001") }, Json("The purchase order", Ref("PurchaseOrder")), notFound: true),
            ["/api/v1/purchase-orders/{poNumber}/receipts"] = Get("listPurchaseOrderReceipts", "List goods receipts of a purchase order",
                new object[] { Param("poNumber", "path", true, Str(), "PO number") }, Json("Receipts (empty when none)", Arr(Ref("Receipt"))), notFound: true),
            ["/api/v1/receipts/{receiptNo}"] = Get("getReceipt", "Get a goods receipt",
                new object[] { Param("receiptNo", "path", true, Str(), "Receipt number, e.g. GR-200001") }, Json("The receipt", Ref("Receipt")), notFound: true),
            ["/api/v1/invoices/lookup"] = Get("lookupInvoice", "Find an existing posted invoice by vendor code and invoice number",
                new object[] { Param("vendor", "query", true, Str(), "Vendor code"), Param("number", "query", true, Str(), "Invoice number") },
                Json("The existing invoice", Ref("InvoiceLookup")), notFound: true),
            ["/api/v1/payments"] = Get("listPayments", "List approved payments written by the AP workflow (read only)",
                paging.Append(Param("vendor", "query", false, Str(), "Vendor code filter")).ToArray(), Json("A page of approved payments", Ref("PaymentPage"))),
            ["/api/v1/payments/{idempotencyKey}"] = Get("getPayment", "Get one approved payment by its idempotency key",
                new object[] { Param("idempotencyKey", "path", true, Str(), "Idempotency key the writer used (at most 100 characters)") }, Json("The approved payment", Ref("Payment")), notFound: true),
        };

        return new Dictionary<string, object>
        {
            ["openapi"] = "3.0.3",
            ["info"] = new Dictionary<string, object> { ["title"] = "Demo Lab ERP API", ["version"] = "1.0.0",
                ["description"] = "Simulated read-only ERP for the AP demo lab. Development only; all data is fake." },
            ["servers"] = new object[] { new Dictionary<string, object> { ["url"] = serverUrl } },
            ["security"] = new object[] { new Dictionary<string, object> { ["apiKey"] = Array.Empty<string>() } },
            ["paths"] = paths,
            ["components"] = new Dictionary<string, object>
            {
                ["securitySchemes"] = new Dictionary<string, object> { ["apiKey"] = new Dictionary<string, object> { ["type"] = "apiKey", ["in"] = "header", ["name"] = "X-Api-Key" } },
                ["schemas"] = schemas,
            },
        };
    }
}
