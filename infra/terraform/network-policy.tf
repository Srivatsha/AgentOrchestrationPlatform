# network-policy.tf: the actual enforcement of build-devops-infrastructure's
# non-negotiable - "the Credential Broker must be reachable only from the
# execution-plane segment, never from the same ingress as the public-facing
# Web API." This file is the one piece of this chunk's IaC that a reviewer
# should read most skeptically: everything else here is standard provisioning,
# this is the platform's stated top blast-radius control.
#
# Design: default-deny everything inbound to the execution-plane namespace,
# then explicitly allow only traffic whose source is (a) inside a namespace
# labeled segment=execution-plane AND (b) from a pod labeled
# network-segment=execution-plane. Kubernetes NetworkPolicy `from` entries
# with both a namespaceSelector and a podSelector in the same list item are
# ANDed together (not OR'd) - this is deliberate here, not an oversight: a
# pod merely living in an execution-plane-labeled namespace isn't enough, and
# neither is a pod merely carrying the label in the wrong namespace. Both
# must hold. Since the Web API Gateway's own namespace carries
# segment=web-tier (see namespaces.tf), no pod there can ever satisfy this
# rule, however it's labeled.
#
# (Zones: the Platform API replaced the Gateway, Registry and Approvals hosts; see the web-zone
# policies at the end of this file and docs/network-isolation-design.md.)
#
# Architecturally this also matches how the platform actually talks between
# tiers: per build-web-api-gateway/SKILL.md's chat decision, the Web API
# dispatches runs via the Durable Task Framework client directly against the
# shared SQL Server task hub, not via a synchronous HTTP call into the Runner/
# Runtime - so the Web API genuinely never needs a network path into the
# execution-plane namespace at all. This policy expresses that as an
# enforced rule instead of an assumption baked only into how the Web API
# happens to be coded today.

# Baseline: with no rule at all, Kubernetes allows all traffic. This resource
# flips the execution-plane namespace to deny-by-default for ingress, so the
# allow rule below is additive and explicit rather than one exception among
# an otherwise-open namespace.
resource "kubernetes_network_policy_v1" "execution_plane_default_deny" {
  metadata {
    name      = "default-deny-ingress"
    namespace = kubernetes_namespace.execution_plane.metadata[0].name
  }
  spec {
    pod_selector {}
    policy_types = ["Ingress"]
    # No `ingress` block at all = deny everything not otherwise permitted by
    # another NetworkPolicy selecting the same pods.
  }
}

# Allows same-segment traffic (Runner <-> Runtime <-> Broker, health checks,
# etc.) so the execution plane's own components can still talk to each other -
# without this, the default-deny above would also cut off legitimate
# in-segment traffic, and someone would "fix" that by loosening the policy
# instead of scoping it correctly.
resource "kubernetes_network_policy_v1" "execution_plane_allow_same_segment" {
  metadata {
    name      = "allow-execution-plane-internal"
    namespace = kubernetes_namespace.execution_plane.metadata[0].name
  }
  spec {
    pod_selector {}
    policy_types = ["Ingress"]
    ingress {
      from {
        namespace_selector {
          match_labels = {
            segment = "execution-plane"
          }
        }
        pod_selector {
          match_labels = {
            "network-segment" = "execution-plane"
          }
        }
      }
    }
  }
}

# The Credential Broker-specific rule: even within the execution plane, only
# the Broker's own declared port is reachable, and only from execution-plane
# pods - defense in depth on top of the namespace-wide rule above, per
# devops-agent.md's least-privilege framing (the same posture security-agent
# holds the Broker's own code to).
resource "kubernetes_network_policy_v1" "credential_broker_isolation" {
  metadata {
    name      = "credential-broker-isolation"
    namespace = kubernetes_namespace.execution_plane.metadata[0].name
  }
  spec {
    pod_selector {
      match_labels = {
        app = "credential-broker"
      }
    }
    policy_types = ["Ingress"]
    ingress {
      from {
        namespace_selector {
          match_labels = {
            segment = "execution-plane"
          }
        }
        pod_selector {
          match_labels = {
            "network-segment" = "execution-plane"
          }
        }
      }
      ports {
        protocol = "TCP"
        port     = var.credential_broker_port
      }
    }
  }
}

# ---------------------------------------------------------------------------------------------
# Web zone (build-platform-api-consolidation): the Platform API is the only workload here and the
# only thing public ingress reaches. Three trust zones: web (Platform API), execution (Agent Runner
# Worker) and isolated (Credential Broker, the credential_broker_isolation rule above).
#
# What this adds: default-deny ingress for the web-tier namespace, then one allow rule for port 5000
# (the Platform API's single port) from (a) the ingress controller's namespace and (b) execution-zone
# pods, which is the Runner calling the internal routes under /internal/v1.
# What it cannot do: a NetworkPolicy matches addresses and ports, not URL paths. Keeping /internal/v1
# off the public internet is the allow-list Ingress in infra/k8s/base/webtier/ingress.yaml (it never
# routes that prefix), proved by infra/network-policy-test/test-internal-route-isolation.sh. The host
# also refuses user tokens on /internal/v1.
# The web-tier namespace still has no allow rule toward the Broker, so nothing changed for it: the
# Broker's ingress allow-list names execution-zone sources only.
# ---------------------------------------------------------------------------------------------
resource "kubernetes_network_policy_v1" "web_tier_default_deny" {
  metadata {
    name      = "default-deny-ingress"
    namespace = kubernetes_namespace.web_tier.metadata[0].name
  }
  spec {
    pod_selector {}
    policy_types = ["Ingress"]
  }
}

resource "kubernetes_network_policy_v1" "platform_api_ingress" {
  metadata {
    name      = "platform-api-ingress"
    namespace = kubernetes_namespace.web_tier.metadata[0].name
  }
  spec {
    pod_selector {
      match_labels = {
        app = "platform-api"
      }
    }
    policy_types = ["Ingress"]

    # (a) The ingress controller (OpenShift labels its router namespace with this key).
    ingress {
      from {
        namespace_selector {
          match_labels = {
            "policy-group.network.openshift.io/ingress" = ""
          }
        }
      }
      ports {
        protocol = "TCP"
        port     = var.platform_api_port
      }
    }

    # (b) The Agent Runner (execution zone) calling /internal/v1: same AND-ed namespace and pod
    # selector shape as the execution-zone rules above.
    ingress {
      from {
        namespace_selector {
          match_labels = {
            segment = "execution-plane"
          }
        }
        pod_selector {
          match_labels = {
            "network-segment" = "execution-plane"
          }
        }
      }
      ports {
        protocol = "TCP"
        port     = var.platform_api_port
      }
    }
  }
}
