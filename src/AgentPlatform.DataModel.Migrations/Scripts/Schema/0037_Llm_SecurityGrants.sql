-- File: 0037_Llm_SecurityGrants.sql
-- Schema-wide grant for the new llm schema (0011 granted only the schemas that existed then), the same
-- shape as 0033_Agents_SecurityGrants.sql. "SecurityGrants" sorts after "RoutingKeysAndUsageAttribution".

GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::llm TO app_role;
GO
