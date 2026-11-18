-- File: 0028_Ref_EnvironmentPromotionReview.sql
-- Says, per environment, whether a promotion or rollback there must be approved by someone other
-- than the version's author. Dev is off so developers are not blocked waiting for each other, because
-- Dev is where a change gets tried; Staging and Prod are on. Changing the rule is an UPDATE here and
-- needs no deployment.
--
-- It defaults to on so an environment added later is reviewed unless someone decides otherwise.
-- registry.TenantPromotionPolicy still applies on top: a tenant with RequireMakerChecker = 0 has no
-- review in any environment. See EfPromotionPolicyProvider for how the two combine.

ALTER TABLE ref.EnvironmentCodes ADD
    RequiresSeparateApprover BIT NOT NULL CONSTRAINT DF_EnvironmentCodes_RequiresSeparateApprover DEFAULT 1;
GO

UPDATE ref.EnvironmentCodes SET RequiresSeparateApprover = 0 WHERE EnvironmentCode = 'Dev';
GO
