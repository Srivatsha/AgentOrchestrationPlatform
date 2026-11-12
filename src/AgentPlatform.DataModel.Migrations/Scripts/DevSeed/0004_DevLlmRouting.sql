-- File: 0004_DevLlmRouting.sql
-- build-llm-provider-settings. Seeds the dev tenant's LLM routing table (llm.Routes and
-- llm.RouteChainEntries, created by Schema/0037) from the values the hosts carried in appsettings
-- (LlmRouting:*) before routing moved into the database:
--   ComplexityHint classification  -> anthropic / claude-haiku-5-5    (Web API Gateway appsettings.Development.json)
--   ComplexityHint deep-reasoning  -> anthropic / claude-sonnet-5-5   (Web API Gateway appsettings.Development.json)
--   ComplexityHint default         -> fake-provider / fake-model-v1   (Agent Runner appsettings.json catch-all)
--   Alias standard                 -> anthropic / claude-sonnet-5-5   (alias names from the Web API Gateway
--   Alias high-accuracy            -> anthropic / claude-sonnet-5-5    AgentCatalog:ModelAliases; no appsettings
--                                                                      chain existed for them, so both start on
--                                                                      the frontier tier and an Admin can switch them)
-- Prices per 1,000 tokens are the per-million rate card in AnthropicMessagesLlmProviderClient divided by 1,000
-- (sonnet 3.00 and 15.00, haiku 0.80 and 4.00 per million). The fake provider has no price (NULL).
-- Context window is NULL: no value exists in code or configuration today.
-- Idempotent: a route or chain entry that already exists is left alone, so an Admin's edits survive a re-seed.

DECLARE @Dev UNIQUEIDENTIFIER = '11111111-1111-1111-1111-111111111111';

IF EXISTS (SELECT 1 FROM tenancy.Tenants WHERE TenantId = @Dev)
BEGIN
    INSERT INTO llm.Routes (TenantId, RouteKey, RouteKind)
    SELECT @Dev, v.RouteKey, v.RouteKind
    FROM (VALUES ('classification', 'ComplexityHint'), ('deep-reasoning', 'ComplexityHint'), ('default', 'ComplexityHint'),
                 ('standard', 'Alias'), ('high-accuracy', 'Alias')) AS v(RouteKey, RouteKind)
    WHERE NOT EXISTS (SELECT 1 FROM llm.Routes r WHERE r.TenantId = @Dev AND r.RouteKind = v.RouteKind AND r.RouteKey = v.RouteKey);

    INSERT INTO llm.RouteChainEntries (RouteId, Ordinal, ProviderId, ModelId, InputPricePer1KUsd, OutputPricePer1KUsd)
    SELECT r.RouteId, 1, v.ProviderId, v.ModelId, v.InPrice, v.OutPrice
    FROM (VALUES
            ('classification', 'ComplexityHint', 'anthropic',     'claude-haiku-5-5',  CAST(0.000800 AS DECIMAL(18,6)), CAST(0.004000 AS DECIMAL(18,6))),
            ('deep-reasoning', 'ComplexityHint', 'anthropic',     'claude-sonnet-5-5', CAST(0.003000 AS DECIMAL(18,6)), CAST(0.015000 AS DECIMAL(18,6))),
            ('default',        'ComplexityHint', 'fake-provider', 'fake-model-v1',     CAST(NULL AS DECIMAL(18,6)),     CAST(NULL AS DECIMAL(18,6))),
            ('standard',       'Alias',          'anthropic',     'claude-sonnet-5-5', CAST(0.003000 AS DECIMAL(18,6)), CAST(0.015000 AS DECIMAL(18,6))),
            ('high-accuracy',  'Alias',          'anthropic',     'claude-sonnet-5-5', CAST(0.003000 AS DECIMAL(18,6)), CAST(0.015000 AS DECIMAL(18,6)))
         ) AS v(RouteKey, RouteKind, ProviderId, ModelId, InPrice, OutPrice)
    JOIN llm.Routes r ON r.TenantId = @Dev AND r.RouteKind = v.RouteKind AND r.RouteKey = v.RouteKey
    WHERE NOT EXISTS (SELECT 1 FROM llm.RouteChainEntries e WHERE e.RouteId = r.RouteId AND e.Ordinal = 1);
END
GO
