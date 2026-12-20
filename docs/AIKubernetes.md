# The RetroSharp.AI service in Kubernetes

[The service](AIMcpServer.md#the-service) and each console's companion, [the runner](AIRunner.md), can run
always on in a Kubernetes cluster of your local network, so that opening a game with `RetroSharp.AI` on the
handheld is all it takes: the service serves the game the handheld's RetroArch runs, and the companion plays
it. One image holds both, `deploy/ai/build.sh` builds it in the cluster itself, and `deploy/ai/kubernetes/`
holds the manifests:

| File | What it runs |
| --- | --- |
| `kustomization.yaml`, `namespace.yaml`, `service.yaml`, `service.json` | The service in the namespace `retrosharp-ai`: its [configuration file](AIMcpServer.md#the-configuration-file) `service.json` (the consoles), a volume for its data (each user's games and memory) and its port 8080 on the local network. |
| `build.yaml` | The image's build: a rootless BuildKit, and a registry behind a user and password that the nodes pull the image from as `localhost:30500/retrosharp-ai:latest`. |
| `companion-claude-code.yaml` | The brain of the console `handheld` on your Claude subscription: the runner with `--provider claude-code` ([Your subscription](AIRunner.md#your-subscription-claude-code-or-codex)). |
| `companion-api-key.yaml` | The same brain on an Anthropic API key: the runner with `--provider anthropic`. |

The tokens and the keys stay out of the repository: the manifests read them from Secrets that you create.
The service speaks plain HTTP for a trusted local network ([Users and tokens](AIMcpServer.md#users-and-tokens)):
nothing here exposes it outside it.

## 1. Create the tokens

```sh
kubectl apply -f deploy/ai/kubernetes/namespace.yaml

# The user's bearer token: the service's, the companion's and retrosharp-ai-mcp deploy's
openssl rand -hex 32 > owner.token
kubectl -n retrosharp-ai create secret generic retrosharp-ai-users --from-file=owner.token

# The subscription brain: the token `claude setup-token` prints, run once on any machine with Claude Code,
# written with no line break after it
claude setup-token
printf %s '<the token it printed>' > claude.token
kubectl -n retrosharp-ai create secret generic retrosharp-ai-claude-code --from-file=oauth-token=claude.token

# Or the API key brain
printf %s "$ANTHROPIC_API_KEY" > anthropic.key
kubectl -n retrosharp-ai create secret generic retrosharp-ai-anthropic --from-file=api-key=anthropic.key
```

Keep `owner.token`: `retrosharp-ai-mcp deploy` sends it with each game. Delete the other files once their Secrets
exist. Another user is one more file in `retrosharp-ai-users` and one more entry in `service.json`'s `users`.

## 2. Build the image

From the repository's root, with only `kubectl` and its context on your cluster:

```sh
deploy/ai/build.sh
```

It applies `build.yaml`, sends the build context to BuildKit, builds `deploy/ai/Dockerfile` on the node's own
architecture (arm64 on a Raspberry Pi), pushes the image to the registry and restarts what runs it, which
pulls the new build. The first time, it creates the registry's login, the Secret `retrosharp-ai-registry`,
with a random password; port 30500 of each node is open on your network, behind that login. Run it again
after each change of the service or the runner. The first build takes a while on a Raspberry Pi: it
downloads the .NET SDK, which BuildKit keeps for the next ones while its pod lives. After each push, the
registry deletes the layers no image uses any more.

The image holds `retrosharp-ai-mcp`, `retrosharp-ai-runner` and Claude Code, which the build installs with its
official installer, and runs as a user that is not root.

## 3. Set the handheld's address and apply

In `deploy/ai/kubernetes/service.json`, write the handheld's IP address in the console `handheld`. Another
console is one more entry in `consoles`, with a name of its own. Then:

```sh
kubectl apply -k deploy/ai/kubernetes
kubectl apply -f deploy/ai/kubernetes/companion-claude-code.yaml   # or companion-api-key.yaml
kubectl -n retrosharp-ai get service retrosharp-ai                 # EXTERNAL-IP: the service's address
```

- Each console has one brain, in either form: both files make the Deployment of the console `handheld`, so
  applying the other replaces it. For another console, copy a companion file and change `handheld` in its
  `metadata.name`, its `console` labels and its `--mcp` URL.
- `?role=CompanionActions` in `--mcp` scopes the companion to the actor of that name, Lyra in Emberwick AI:
  set the actor your games declare ([The endpoints](AIMcpServer.md#the-endpoints)).
- After an edit of `service.json`, `kubectl apply -k deploy/ai/kubernetes` again restarts the service on it.
  The games and the memory stay on the volume `retrosharp-ai-data`, which a restart of the pod keeps.
- The service's address comes from the cluster's load balancer: k3s's own, or MetalLB. Without one, set the
  Service's `type` to `NodePort` and use a node's address with the port `kubectl get service` shows.

## 4. Register a game

From your checkout, with the service's address and the user's token, build each game with `retrosharp` and
register and send it with [`retrosharp-ai-mcp deploy`](AIMcpServer.md#deploying-a-game-to-a-handheld):

```sh
export RETROSHARP_AI_SERVICE=http://<EXTERNAL-IP>:8080
export RETROSHARP_AI_MCP_TOKEN=$(cat owner.token)
retrosharp --target gb game.retrosharp.json
retrosharp-ai-mcp deploy --adb /sdcard/ROMs bin/game.gb
```

## 5. On the handheld

- On Android, install the RetroArch nightly (`com.retroarch.aarch64`): the Play Store's RetroArch and the
  stable APK serve no network commands ([Consoles that are off](AIMcpServer.md#consoles-that-are-off)).
- In RetroArch, turn on Settings > Network > Network Commands, on port 55355 (the console's `port` in
  `service.json` otherwise).
- For a NES, Master System or Game Gear game, whose cores give no video memory, also turn on Settings > AI Service
  with `ai_service_url` naming the service and the console's `framePort` of `service.json`, and
  `ai_service_pause` off ([The console's frame](AIMcpServer.md#the-consoles-frame)); the Service must expose that TCP
  port too. Without it, a look shows the scene drawn from its map, with no sprite.
- Give the handheld a fixed IP address, the one in `service.json`: a reservation in your router's DHCP, or a
  static address in the device's Wi-Fi settings.

Then open the game in RetroArch: the service serves it and the companion plays it.

## When the companion does not answer

- `kubectl -n retrosharp-ai logs deployment/retrosharp-ai-companion-handheld` shows the runner's log: a
  Claude Code that is not signed in says so and names the token to set.
- The service reaches the console with UDP from its pod, which the default egress of most clusters lets out
  to the local network. When `game://state` reads `"connected": false` with the game running, the cluster's
  network does not reach the handheld: add `hostNetwork: true` and `dnsPolicy: ClusterFirstWithHostNet` to
  the service's pod spec in `service.yaml`, so its UDP leaves from the node itself, and set its Service's
  `type` to `ClusterIP`: a load balancer such as k3s's would hold port 8080 on the node, where the pod now
  listens. The companions still reach the service by name, and `RETROSHARP_AI_SERVICE` is then the node's
  address on port 8080.
