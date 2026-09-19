# versions.tf: Terraform/provider version pins and the tool-choice record for
# this chunk's IaC deliverable. Kept as its own file (rather than folded into
# main.tf, which doesn't exist here on purpose - see the per-resource-type
# split below) because a provider/version bump is a distinct kind of change
# from a resource definition change, and reviewing them together makes both
# harder to read.
#
# Tool choice: Terraform, not Bicep (component-technical-specification.md's
# devops chunk says "pick one, standardize"). Bicep only targets Azure
# Resource Manager resources; this platform's compute target is OCP
# (OpenShift - Kubernetes-API-shaped namespaces, NetworkPolicies, and
# workloads, confirmed against orchestration-platform-blueprint.html's
# references to "OCP pods"/"OCP namespace"), which isn't an ARM resource type
# Bicep can express directly. Terraform's kubernetes provider talks to any
# Kubernetes-API-compatible cluster (OCP included), and its azurerm provider
# still covers the Azure-hosted pieces this platform's own chat-decision
# record implies (Azure Service Bus named as the future pub/sub option in
# build-web-api-gateway/SKILL.md) - one tool covers both halves of this
# chunk's infrastructure scope; Bicep would only cover one.
#
# Project layout, split by resource concern rather than one main.tf, mirrors
# the spirit of the component spec's "segregate by artifact kind" convention
# applied to IaC instead of C#:
#   versions.tf    - this file
#   variables.tf   - inputs shared across the other files
#   namespaces.tf  - OCP/Kubernetes namespaces and their segment labels
#   network-policy.tf - the Credential Broker isolation policy (the
#                    non-negotiable network-isolation requirement)
#   sql-server.tf  - the platform's SQL Server instance per environment
#   vault.tf       - the Vault workload the Credential Broker's ISecretBackend
#                    adapter talks to
#   outputs.tf     - values other chunks' CD steps or docs reference

terraform {
  required_version = ">= 1.5.0"

  required_providers {
    kubernetes = {
      source  = "hashicorp/kubernetes"
      version = "~> 2.31"
    }
    azurerm = {
      source  = "hashicorp/azurerm"
      version = "~> 3.116"
    }
  }
}

# The kubernetes provider is pointed at whichever OCP cluster's kubeconfig
# context is active for the environment being applied (see
# environments/*.tfvars for the config_context value per environment) -
# deliberately not hardcoded to a single cluster, since Dev/Staging/Prod are
# separate OCP clusters/projects per the blueprint's environment-level
# deployment model.
provider "kubernetes" {
  config_path    = var.kube_config_path
  config_context = var.kube_config_context
}

provider "azurerm" {
  features {}
  subscription_id = var.azure_subscription_id
}
