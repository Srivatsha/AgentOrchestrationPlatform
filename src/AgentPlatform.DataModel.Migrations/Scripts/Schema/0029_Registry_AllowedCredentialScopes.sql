-- File: 0029_Registry_AllowedCredentialScopes.sql
-- The credential scopes a workflow may ask for. Promotion declares whatever scope a version's nodes
-- name, and the Credential Broker then authorizes it, so without a list here an author could grant
-- their workflow any scope by typing its name. Promotion refuses a scope not listed.
--
-- Data rather than code, so adding a scope is an INSERT with no deployment. Platform-wide for now:
-- a scope names what a connector can do, not anything specific to one tenant. Rows already declared
-- on a promoted version are unaffected, so removing a scope stops new promotions only.

CREATE TABLE registry.AllowedCredentialScopes (
    TargetType  NVARCHAR(50) NOT NULL,
    ScopeName   NVARCHAR(100) NOT NULL,
    PRIMARY KEY (TargetType, ScopeName)
);
GO

INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES ('HttpApi', 'invoke');
GO
