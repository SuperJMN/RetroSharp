#!/usr/bin/env bash
# Builds the RetroSharp.AI image in the cluster of kubectl's current context and runs it (docs/AIKubernetes.md):
# BuildKit, in the namespace retrosharp-ai, builds deploy/ai/Dockerfile on the node's own architecture and pushes
# localhost:30500/retrosharp-ai:latest to the registry beside it, which the node pulls from. Needs only kubectl.
# From the repository's root:
#
#   deploy/ai/build.sh
set -euo pipefail
cd "$(dirname "$0")/../.."
namespace=retrosharp-ai
k() { kubectl -n "$namespace" "$@"; }

kubectl apply -f deploy/ai/kubernetes/namespace.yaml

# The registry's login, with a random password, the first time: the registry's user, and the same login as a
# Docker config.json for BuildKit's pushes (retrosharp-ai-registry:5000) and the node's pulls (localhost:30500).
if ! k get secret retrosharp-ai-registry >/dev/null 2>&1; then
  password=$(openssl rand -hex 24)
  auth=$(printf 'retrosharp:%s' "$password" | base64 | tr -d '\n')
  k create secret generic retrosharp-ai-registry --type=kubernetes.io/dockerconfigjson \
    --from-literal=username=retrosharp --from-literal=password="$password" \
    --from-literal=.dockerconfigjson="{\"auths\":{\"localhost:30500\":{\"auth\":\"$auth\"},\"retrosharp-ai-registry:5000\":{\"auth\":\"$auth\"}}}"
fi

k apply -f deploy/ai/kubernetes/build.yaml
k rollout status deployment/retrosharp-ai-registry --timeout=5m
k rollout status deployment/retrosharp-ai-buildkit --timeout=5m

# The build context: the paths .dockerignore lets through, and the Dockerfile.
k exec deployment/retrosharp-ai-buildkit -- rm -rf /tmp/context
k exec deployment/retrosharp-ai-buildkit -- mkdir -p /tmp/context
# shellcheck disable=SC2046 # one path per line, none with a space
tar -c --exclude=bin --exclude=obj .dockerignore deploy/ai/Dockerfile $(sed -n 's/^!//p' .dockerignore) |
  k exec -i deployment/retrosharp-ai-buildkit -- tar -x -C /tmp/context

k exec deployment/retrosharp-ai-buildkit -- buildctl build \
  --frontend dockerfile.v0 \
  --local context=/tmp/context \
  --local dockerfile=/tmp/context/deploy/ai \
  --output type=image,name=retrosharp-ai-registry:5000/retrosharp-ai:latest,push=true,registry.insecure=true

# The registry restarts, and as it starts, drops the earlier builds' layers, which no image uses any more.
k rollout restart deployment/retrosharp-ai-registry
k rollout status deployment/retrosharp-ai-registry --timeout=5m

# What runs the image pulls the new build as it restarts.
k get deployment -l 'app in (retrosharp-ai, retrosharp-ai-companion)' -o name | while read -r deployment; do
  k rollout restart "$deployment"
done
