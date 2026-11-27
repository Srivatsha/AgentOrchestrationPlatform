// File: SqlServerMetadataQueries.cs
// The FIXED, engine-authored metadata and permission queries of the adapter (threat model R8, R17, R18, R41, R43). They are constants in code (never built
// from caller text; values reach them only as bound parameters) and they read METADATA only: no data rows of a user table, no column defaults, no computed-column
// or view or procedure source, no statistics, no row counts and, in this release, no extended properties (comments are never read, R18). They run inside the
// always-rolled-back transaction of the call, so even a mistake here could not change the customer's database. None of them returns more than the bound asks.

namespace AgentPlatform.RelationalEngine.SqlServer;

/// <summary>The constant statements.</summary>
internal static class SqlServerMetadataQueries
{
    /// <summary>The live columns of one declared object (R8 schema-drift check and R17 describe): name, type name, nullability, in column order. Filtered by bound schema and name and by OBJECT_ID of the bound quoted two-part name; tables and views only. S2 runtime backstop (W36): a Microsoft-shipped or system-schema object yields no rows, so a declared system object is SCHEMA_DRIFT and nothing is read.</summary>
    public const string ObjectColumns = @"
SELECT c.name, ty.name AS type_name, c.is_nullable
FROM sys.objects o
JOIN sys.schemas s ON s.schema_id = o.schema_id
JOIN sys.columns c ON c.object_id = o.object_id
JOIN sys.types ty ON ty.user_type_id = c.user_type_id
WHERE o.object_id = OBJECT_ID(@twoPartName) AND s.name = @schema AND o.name = @object AND o.type IN ('U', 'V')
  AND o.object_id > 0 AND o.is_ms_shipped = 0 AND s.name NOT IN (N'sys', N'INFORMATION_SCHEMA')
ORDER BY c.column_id;";

    /// <summary>SE-B12: the type of the object a bound name resolves to (U table, V view, SN synonym, ...); no row when the name resolves to nothing the login can see. Engine-authored; the name is a bound parameter.</summary>
    public const string ObjectTypeByName = "SELECT o.type FROM sys.objects o WHERE o.object_id = OBJECT_ID(@name) AND o.object_id > 0;";

    /// <summary>Introspection: tables and views the login can see, with their readable-or-not columns and a primary-key flag, bounded by a bound TOP and ordered for stable output. Metadata views only; system schemas excluded.</summary>
    public const string Introspection = @"
WITH objs AS (
    SELECT TOP (@objectLimit) o.object_id, s.name AS schema_name, o.name AS object_name, o.type AS object_type
    FROM sys.objects o
    JOIN sys.schemas s ON s.schema_id = o.schema_id
    WHERE o.type IN ('U', 'V') AND o.is_ms_shipped = 0 AND s.schema_id < 16384 AND s.name NOT IN ('sys', 'INFORMATION_SCHEMA')
    ORDER BY s.name, o.name
)
SELECT objs.schema_name, objs.object_name, objs.object_type, c.name AS column_name, ty.name AS type_name, c.is_nullable,
       CASE WHEN pk.column_id IS NULL THEN 0 ELSE 1 END AS is_key,
       CASE WHEN objs.object_type = 'V' AND EXISTS (SELECT 1 FROM sys.indexes xi WHERE xi.object_id = objs.object_id AND xi.index_id = 1) THEN 1 ELSE 0 END AS is_indexed_view
FROM objs
JOIN sys.columns c ON c.object_id = objs.object_id
JOIN sys.types ty ON ty.user_type_id = c.user_type_id
LEFT JOIN (
    SELECT i.object_id, ic.column_id
    FROM sys.indexes i
    JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
    WHERE i.is_primary_key = 1
) pk ON pk.object_id = c.object_id AND pk.column_id = c.column_id
ORDER BY objs.schema_name, objs.object_name, c.column_id;";

    /// <summary>The fixed post-login identity query of the platform-database guard (S1, W35). Engine-authored constant, run before anything else on a new connection; it names no caller text. SERVERPROPERTY needs no permission and a login always sees its current database's sys.databases row.</summary>
    public const string PlatformIdentity = @"
SELECT CONVERT(nvarchar(128), SERVERPROPERTY('MachineName')) AS MachineName,
       CONVERT(nvarchar(128), ISNULL(SERVERPROPERTY('InstanceName'), N'MSSQLSERVER')) AS InstanceName,
       d.service_broker_guid AS DatabaseGuid, d.group_database_id AS GroupDatabaseId, DB_NAME() AS DatabaseName
FROM sys.databases AS d WHERE d.database_id = DB_ID();";

    /// <summary>Write-right detection (R41): role membership, database-wide permission checks, a COUNT of objects with object-level write permission, the server-level CONTROL check and a COUNT of other user databases the login can reach. Returns numbers only, never object names; attempts and creates nothing.</summary>
    public const string WriteRights = @"
SELECT
    ISNULL(CAST(IS_SRVROLEMEMBER('sysadmin') AS int), 0) AS is_sysadmin,
    ISNULL(CAST(IS_ROLEMEMBER('db_owner') AS int), 0) AS is_db_owner,
    ISNULL(CAST(IS_ROLEMEMBER('db_datawriter') AS int), 0) AS is_datawriter,
    ISNULL(CAST(IS_ROLEMEMBER('db_ddladmin') AS int), 0) AS is_ddladmin,
    ISNULL(CAST(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'INSERT') AS int), 0) AS can_insert,
    ISNULL(CAST(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'UPDATE') AS int), 0) AS can_update,
    ISNULL(CAST(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'DELETE') AS int), 0) AS can_delete,
    ISNULL(CAST(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'ALTER') AS int), 0) AS can_alter,
    ISNULL(CAST(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'CREATE TABLE') AS int), 0) AS can_create_table,
    ISNULL(CAST(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'EXECUTE') AS int), 0) AS can_execute,
    ISNULL(CAST(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'CONTROL') AS int), 0) AS can_control,
    (SELECT COUNT(*) FROM sys.objects o
      WHERE o.type IN ('U', 'V')
        AND (HAS_PERMS_BY_NAME(QUOTENAME(SCHEMA_NAME(o.schema_id)) + '.' + QUOTENAME(o.name), 'OBJECT', 'INSERT') = 1
          OR HAS_PERMS_BY_NAME(QUOTENAME(SCHEMA_NAME(o.schema_id)) + '.' + QUOTENAME(o.name), 'OBJECT', 'UPDATE') = 1
          OR HAS_PERMS_BY_NAME(QUOTENAME(SCHEMA_NAME(o.schema_id)) + '.' + QUOTENAME(o.name), 'OBJECT', 'DELETE') = 1)) AS writable_objects,
    ISNULL(CAST(HAS_PERMS_BY_NAME(NULL, NULL, 'CONTROL SERVER') AS int), 0) AS can_control_server,
    (SELECT COUNT(*) FROM sys.databases d WHERE d.database_id > 4 AND d.name <> DB_NAME() AND HAS_DBACCESS(d.name) = 1) AS other_databases;";
}
