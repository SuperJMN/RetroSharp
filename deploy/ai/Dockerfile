# The RetroSharp.AI service and its companion in one image (docs/AIKubernetes.md): retrosharp-ai-mcp, retrosharp-ai-runner
# and Claude Code, the `claude` the runner's claude-code provider runs. deploy/ai/build.sh builds it in the cluster.

# The tools, compiled on the build machine's own platform for the image's.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src
COPY Directory.Build.props Directory.Build.targets NuGet.Config ./
COPY src/Directory.Packages.props src/
COPY src/RetroSharp.AI.Host/ src/RetroSharp.AI.Host/
COPY src/RetroSharp.AI.Mcp/ src/RetroSharp.AI.Mcp/
COPY src/RetroSharp.AI.Runner/ src/RetroSharp.AI.Runner/
RUN dotnet publish src/RetroSharp.AI.Mcp -c Release -a $TARGETARCH --self-contained false -o /out/mcp \
 && dotnet publish src/RetroSharp.AI.Runner -c Release -a $TARGETARCH --self-contained false -o /out/runner

# Claude Code, by its official installer, on the image's platform.
FROM buildpack-deps:trixie-curl AS claude
RUN curl -fsSL https://claude.ai/install.sh | bash \
 && cp -L /root/.local/bin/claude /claude

FROM mcr.microsoft.com/dotnet/aspnet:10.0
COPY --from=build /out /opt/retrosharp-ai
COPY --from=claude /claude /usr/local/bin/claude
RUN ln -s /opt/retrosharp-ai/mcp/RetroSharp.AI.Mcp /usr/local/bin/retrosharp-ai-mcp \
 && ln -s /opt/retrosharp-ai/runner/RetroSharp.AI.Runner /usr/local/bin/retrosharp-ai-runner
# A container is replaced by a new image, never updated in place.
ENV DISABLE_AUTOUPDATER=1
# The image's non-root user, app, by its number, which runAsNonRoot can check.
USER $APP_UID
WORKDIR /home/app
EXPOSE 8080
CMD ["retrosharp-ai-mcp", "serve", "/etc/retrosharp-ai/service.json"]
