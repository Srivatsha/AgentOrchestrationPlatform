# variables.tf: every input the other .tf files in this module take. Kept
# separate from the resources that consume them so a reviewer can see the
# module's whole public surface (what varies per environment) in one place
# before reading how each value is used.

variable "environment" {
  description = "Deployment environment name: dev, staging, or prod. Drives namespace names, SQL Server SKU sizing, and Vault replica count."
  type        = string
  validation {
    condition     = contains(["dev", "staging", "prod"], var.environment)
    error_message = "environment must be one of: dev, staging, prod."
  }
}

variable "kube_config_path" {
  description = "Path to the kubeconfig file for the OCP cluster this environment deploys to. Never a committed value - supplied per apply via -var or a *.tfvars file kept out of git (see environments/*.tfvars.example)."
  type        = string
  default     = "~/.kube/config"
}

variable "kube_config_context" {
  description = "kubeconfig context name selecting which OCP cluster/project this apply targets."
  type        = string
}

variable "azure_subscription_id" {
  description = "Azure subscription hosting this environment's SQL Server. Supplied per apply, never committed."
  type        = string
  sensitive   = true
}

variable "azure_resource_group" {
  description = "Resource group the environment's Azure SQL Server and its supporting resources live in."
  type        = string
}

variable "azure_region" {
  description = "Azure region for the environment's SQL Server."
  type        = string
  default     = "eastus2"
}

variable "sql_admin_login" {
  description = "SQL Server administrator login name. The password is deliberately not a Terraform variable - see sql-server.tf's header comment for why it's generated and stored in Vault instead of passing through Terraform state."
  type        = string
  default     = "agentplatform_admin"
}

variable "sql_sku_name" {
  description = "Azure SQL Database SKU per environment (e.g. Basic for dev, S1 for staging, S3+ for prod). Left as an explicit per-environment input rather than a hardcoded default so a prod-sized SKU is never accidentally applied to dev."
  type        = string
}

variable "credential_broker_port" {
  description = "TCP port the Credential Broker service listens on inside the execution-plane namespace. Used by network-policy.tf to scope the isolation rule to exactly this port rather than allowing all traffic between execution-plane pods."
  type        = number
  default     = 8443
}

variable "vault_image" {
  description = "Container image reference for the Vault workload deployed into the execution-plane namespace. Defaults to the official HashiCorp dev-mode image for Dev; Staging/Prod environments must override this to a real, unseal-managed Vault (or CyberArk-fronted equivalent) image - see vault.tf's header comment."
  type        = string
  default     = "hashicorp/vault:1.17"
}

variable "platform_api_port" {
  description = "TCP port the Platform API listens on in the web-tier namespace (one port for the whole host). Used by network-policy.tf to scope the web-zone allow rule."
  type        = number
  default     = 5000
}
