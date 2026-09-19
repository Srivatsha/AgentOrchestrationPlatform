# namespaces.tf: the two OCP namespaces (per environment) that give the
# Credential Broker's network isolation something to actually isolate along.
# Split from network-policy.tf even though they're both "networking" because
# a namespace is a long-lived structural resource or platform teams provision
# once, while the policy attached to it is expected to change more often as
# new components land in the execution plane - conflating the two would make
# every policy tweak show up as a namespace diff too.
#
# Segment split, per the blueprint's placement decision: the Web API Gateway
# (public-facing ingress) and everything reachable only from the execution
# plane (Credential Broker, Agent Runtime, Agent Runner/Executor) are never
# co-located in the same namespace. The "segment" label is what
# network-policy.tf's namespaceSelector keys off of to express that split as
# an enforceable rule instead of a deployment convention someone could
# accidentally violate.

resource "kubernetes_namespace" "web_tier" {
  metadata {
    name = "agentplatform-${var.environment}-webtier"
    labels = {
      "app.kubernetes.io/part-of" = "agentplatform"
      "environment"                = var.environment
      "segment"                    = "web-tier"
    }
  }
}

resource "kubernetes_namespace" "execution_plane" {
  metadata {
    name = "agentplatform-${var.environment}-execution"
    labels = {
      "app.kubernetes.io/part-of" = "agentplatform"
      "environment"                = var.environment
      "segment"                    = "execution-plane"
    }
  }
}
