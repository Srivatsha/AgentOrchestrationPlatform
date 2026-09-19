# vault.tf: the Vault workload the Credential Broker's `ISecretBackend`
# adapter issues dynamic secrets against (component-technical-specification.md
# §11). Split from namespaces.tf/network-policy.tf for the same
# provider-grouping reason as sql-server.tf, and split from sql-server.tf
# because this resource targets the kubernetes provider, not azurerm.
#
# Honest scope note: this deploys Vault in its own dev-mode server (single
# replica, in-memory storage, auto-unsealed) into the execution-plane
# namespace - correct for Dev and for exercising the Credential Broker's
# integration locally/in CI, but explicitly NOT what Staging/Prod should run.
# A production Vault needs HA storage (Consul/Integrated Storage raft),
# real auto-unseal (cloud KMS), and its own hardening - that is out of this
# chunk's scope to design (devops-agent.md: "provision infrastructure ...
# not the application code," and standing up a production secret-management
# cluster is its own significant undertaking, not an IaC afterthought). The
# `vault_image`/`vault_ha_enabled` variables exist so Staging/Prod
# environments plug in a real image and enable HA rather than silently
# inheriting the dev-mode shape.

variable "vault_ha_enabled" {
  description = "Whether Vault runs as a multi-replica HA deployment. Must be true for staging/prod once a real backing store is provisioned - left false by default because this chunk only stands up the dev-mode single-node shape end to end."
  type        = bool
  default     = false
}

resource "kubernetes_deployment_v1" "vault" {
  metadata {
    name      = "vault"
    namespace = kubernetes_namespace.execution_plane.metadata[0].name
    labels = {
      app              = "vault"
      "network-segment" = "execution-plane"
    }
  }

  spec {
    replicas = var.vault_ha_enabled ? 3 : 1

    selector {
      match_labels = { app = "vault" }
    }

    template {
      metadata {
        labels = {
          app              = "vault"
          "network-segment" = "execution-plane"
        }
      }

      spec {
        container {
          name  = "vault"
          image = var.vault_image

          # Dev-mode only: real deployments must not pass VAULT_DEV_ROOT_TOKEN_ID
          # or -dev at all. Guarded by environment in docs/local-development.md
          # and the vault_ha_enabled flag above, not by anything Terraform can
          # enforce on the image's own entrypoint.
          dynamic "env" {
            for_each = var.vault_ha_enabled ? [] : [1]
            content {
              name  = "VAULT_DEV_LISTEN_ADDRESS"
              value = "0.0.0.0:8200"
            }
          }

          port {
            container_port = 8200
            name           = "vault-api"
          }

          readiness_probe {
            http_get {
              path = "/v1/sys/health"
              port = 8200
            }
            initial_delay_seconds = 5
            period_seconds         = 10
          }
        }
      }
    }
  }
}

resource "kubernetes_service_v1" "vault" {
  metadata {
    name      = "vault"
    namespace = kubernetes_namespace.execution_plane.metadata[0].name
  }
  spec {
    selector = { app = "vault" }
    port {
      port        = 8200
      target_port = 8200
    }
    type = "ClusterIP"
  }
}
