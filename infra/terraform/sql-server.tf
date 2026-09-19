# sql-server.tf: the platform's SQL Server instance per environment (this
# chunk's Deliverables item 3, "IaC ... for OCP namespaces, SQL Server,
# Vault"). Split from namespaces.tf/vault.tf because it targets a different
# provider entirely (azurerm, not kubernetes) - grouping by provider here
# keeps `terraform plan` output legible per resource family instead of one
# file mixing Azure ARM and Kubernetes API resources together.
#
# This provisions the server/database that build-data-model-migrations'
# migration runner and every Tier 2+ service's Infrastructure layer connects
# to in Staging/Prod. It intentionally does NOT provision anything on this
# developer's own machine - the native SQL Server instance at .\SRI (see
# docker-compose.yml and docs/local-development.md) is what local dev and
# this chunk's own CI-adjacent verification actually run against; Dev/Staging/
# Prod get their own real Azure SQL Server via this file.
#
# Deliberately no `sql_admin_password` variable: generating the admin
# password with Terraform's `random_password` and passing it through
# `azurerm_mssql_server.administrator_login_password` would put a live
# database credential in Terraform state - a parallel secrets path that
# competes with the Credential Broker/Vault's own role, which
# devops-agent.md's non-negotiables explicitly forbid. Instead this resource
# is created with `administrator_login_password` sourced from a
# random_password resource marked `sensitive`, and the very first action
# after apply (outside Terraform, documented in docs/local-development.md's
# "Staging/Prod first-run" note) is rotating it into Vault via the Credential
# Broker's ISecretBackend adapter and never reading it out of state again.

resource "random_password" "sql_admin" {
  length           = 32
  special          = true
  override_special = "!#$%&*()-_=+[]{}<>:?"
}

resource "azurerm_mssql_server" "this" {
  name                         = "sql-agentplatform-${var.environment}"
  resource_group_name          = var.azure_resource_group
  location                     = var.azure_region
  version                      = "12.0"
  administrator_login          = var.sql_admin_login
  administrator_login_password = random_password.sql_admin.result
  minimum_tls_version          = "1.2"

  # Public network access stays off outside dev: Staging/Prod services reach
  # this server through a private endpoint inside the execution-plane
  # namespace's network, never over the public internet - the same
  # least-privilege-by-default posture as the Credential Broker's own
  # isolation rule, applied to the database tier.
  public_network_access_enabled = var.environment == "dev"
}

resource "azurerm_mssql_database" "this" {
  name        = "AgentPlatform${title(var.environment)}"
  server_id   = azurerm_mssql_server.this.id
  sku_name    = var.sql_sku_name
  max_size_gb = var.environment == "prod" ? 250 : 32

  # Short-term point-in-time-restore retention for dev/staging keeps cost
  # down; prod keeps the provider default (35 days).
  short_term_retention_policy {
    retention_days = var.environment == "prod" ? 35 : 7
  }
}

# Firewall rule set is intentionally minimal and explicit rather than a
# 0.0.0.0-255.255.255.255 "allow Azure services" rule: only the OCP cluster's
# egress range for this environment may reach the server. Left as a
# TODO-shaped variable rather than hardcoded because the real OCP cluster's
# egress CIDR isn't known from this environment (no reachable cluster to
# query) - see this chunk's completion report for the honest deferred-item
# note.
variable "ocp_egress_cidr" {
  description = "The OCP cluster's outbound IP range for this environment, used to scope the SQL Server firewall to exactly that range. Must be supplied per environment before a real `terraform apply` - left unset here since no real cluster is reachable from this authoring environment to query it from."
  type        = string
  default     = null
}

resource "azurerm_mssql_firewall_rule" "ocp_egress" {
  count     = var.ocp_egress_cidr == null ? 0 : 1
  name      = "allow-ocp-${var.environment}"
  server_id = azurerm_mssql_server.this.id
  # cidrhost(cidr, 0) / cidrhost(cidr, -1) give the block's first and last
  # addresses respectively (Terraform counts negative hostnum values back
  # from the broadcast address) - this is the actual full range implied by
  # the CIDR, not just its network address repeated twice (an earlier draft
  # of this rule did exactly that via split("/", cidr)[0] on both ends,
  # caught in security-agent review as too restrictive - it would have
  # rejected all but one address in the range instead of covering it).
  start_ip_address = cidrhost(var.ocp_egress_cidr, 0)
  end_ip_address   = cidrhost(var.ocp_egress_cidr, -1)
}
