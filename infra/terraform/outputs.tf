# outputs.tf: values downstream consumers (CD workflow steps, docs, a human
# running `terraform output` before configuring the Credential Broker's own
# deployment) need without re-deriving them from resource blocks scattered
# across the other files in this module.

output "web_tier_namespace" {
  description = "Name of the public-ingress-facing OCP namespace for this environment."
  value       = kubernetes_namespace.web_tier.metadata[0].name
}

output "execution_plane_namespace" {
  description = "Name of the execution-plane OCP namespace (Agent Runner Worker, Credential Broker, Vault) for this environment."
  value       = kubernetes_namespace.execution_plane.metadata[0].name
}

output "sql_server_fqdn" {
  description = "Fully-qualified domain name of this environment's SQL Server, for connection-string configuration."
  value       = azurerm_mssql_server.this.fully_qualified_domain_name
}

output "sql_database_name" {
  description = "Name of this environment's AgentPlatform database."
  value       = azurerm_mssql_database.this.name
}

output "vault_service_dns" {
  description = "In-cluster DNS name for the Vault service, for the Credential Broker's ISecretBackend adapter configuration."
  value       = "${kubernetes_service_v1.vault.metadata[0].name}.${kubernetes_namespace.execution_plane.metadata[0].name}.svc.cluster.local"
}
