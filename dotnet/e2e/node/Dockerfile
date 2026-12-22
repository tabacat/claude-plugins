# A headless aiflow node and a stub project. Two targets, picked by run.py through E2E_NODE_ENGINE:
#   dotnet        — the .NET build of dotnet/src/Aiflow of the working tree, as the installed app: the binary on PATH.
#                   The image has no Python.
#   python-legacy — an old node: plugins/aiflow/ of the last commit with the Python engine, from the build context
#                   `legacy` that run.py makes with `git archive`. Protocol v1 still has to serve it.
# Build context: the repository root (Dockerfile.dockerignore next to this file lets in only the build inputs of the app and
# the entrypoint). Both targets keep git and openssl: the certs service runs this image and make-certs.sh needs openssl.

# The page of the panel (panel/). Its files are the same for every platform.
FROM --platform=$BUILDPLATFORM node:24-slim AS panel
WORKDIR /panel
COPY panel/package.json panel/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY panel/ ./
RUN npm run build

# The executable as the publish job builds it: self-contained single file for the platform of the image.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS dotnet-build
ARG TARGETARCH
WORKDIR /src/dotnet
COPY dotnet/global.json dotnet/Directory.Build.props dotnet/Directory.Packages.props ./
COPY dotnet/src/ src/
COPY plugins/aiflow/agents/ /src/plugins/aiflow/agents/
COPY plugins/aiflow/skills/ /src/plugins/aiflow/skills/
COPY plugins/aiflow/cli/ /src/plugins/aiflow/cli/
COPY --from=panel /panel/dist/ /panel-dist/
RUN case "${TARGETARCH:-amd64}" in arm64) rid=linux-arm64 ;; *) rid=linux-x64 ;; esac \
    && dotnet publish src/Aiflow/Aiflow.csproj -c Release -r "$rid" -p:PanelDist=/panel-dist -o /out

FROM debian:bookworm-slim AS dotnet
RUN apt-get update \
    && apt-get install -y --no-install-recommends git openssl ca-certificates jq \
    && rm -rf /var/lib/apt/lists/*

# The installed app: the single-file binary on PATH, as install.sh puts it.
COPY --from=dotnet-build /out/aiflow /usr/local/bin/aiflow
RUN chmod 755 /usr/local/bin/aiflow

ENV AIFLOW_LANG=en

# The stub project: a git repository with one commit, no remote, set up by the plugin's own init.
# tick_seconds is the shortest the service allows, so the test sees queue passes quickly. It is a setting of the
# service: it goes into the service file ~/.aiflow/config.json, not into the project.
WORKDIR /work/webshop
RUN git config --global user.name "aiflow e2e" \
    && git config --global user.email "e2e@example.invalid" \
    && git config --global init.defaultBranch main \
    && git init -q . \
    && printf '# webshop\n' > README.md \
    && git add README.md \
    && git commit -qm "Initial commit" \
    && aiflow init \
    && mkdir -p "$HOME/.aiflow" \
    && if [ -f "$HOME/.aiflow/config.json" ]; then cfg="$HOME/.aiflow/config.json"; else echo '{}' > /tmp/empty.json; cfg=/tmp/empty.json; fi \
    && jq '.tick_seconds = 10' "$cfg" > /tmp/config.json \
    && mv /tmp/config.json "$HOME/.aiflow/config.json" \
    && git add -A \
    && git commit -qm "aiflow init"

COPY dotnet/e2e/node/entrypoint.sh /usr/local/bin/entrypoint.sh
ENTRYPOINT ["sh", "/usr/local/bin/entrypoint.sh"]

FROM python:3.12-slim AS python-legacy
RUN apt-get update \
    && apt-get install -y --no-install-recommends git openssl ca-certificates \
    && rm -rf /var/lib/apt/lists/*

COPY --from=legacy plugins/aiflow /opt/aiflow/plugins/aiflow
RUN printf '#!/bin/sh\nexec /opt/aiflow/plugins/aiflow/bin/aiflow "$@"\n' > /usr/local/bin/aiflow \
    && chmod 755 /usr/local/bin/aiflow /opt/aiflow/plugins/aiflow/bin/aiflow

ENV AIFLOW_LANG=en \
    AIFLOW_ENGINE=python \
    PYTHONUNBUFFERED=1

WORKDIR /work/webshop
RUN git config --global user.name "aiflow e2e" \
    && git config --global user.email "e2e@example.invalid" \
    && git config --global init.defaultBranch main \
    && git init -q . \
    && printf '# webshop\n' > README.md \
    && git add README.md \
    && git commit -qm "Initial commit" \
    && aiflow init \
    && : "the old engine reads tick_seconds from the project file" \
    && python3 -c "import json, pathlib; p = pathlib.Path('.aiflow/config.json'); c = json.loads(p.read_text()); c['tick_seconds'] = 10; p.write_text(json.dumps(c, indent=2))" \
    && git add -A \
    && git commit -qm "aiflow init"

COPY dotnet/e2e/node/entrypoint.sh /usr/local/bin/entrypoint.sh
ENTRYPOINT ["sh", "/usr/local/bin/entrypoint.sh"]
