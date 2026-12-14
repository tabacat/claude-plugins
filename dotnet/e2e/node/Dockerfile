# A headless aiflow node: the plugin from plugins/aiflow/ of the working tree and a stub project.
# Build context: the repository root (Dockerfile.dockerignore next to this file lets in only the plugin and the
# .NET sources). Two targets, picked by run.py through E2E_NODE_ENGINE:
#   python — the Python engine of the plugin (the default);
#   dotnet — the same image with the .NET build of dotnet/src/Aiflow where the plugin wrapper looks for it in a
#            working copy (dotnet/artifacts/aiflow/aiflow beside dotnet/src/Aiflow/), and AIFLOW_ENGINE=dotnet.
# Both keep git and openssl: the certs service runs this image and make-certs.sh needs openssl.
FROM python:3.12-slim AS base

RUN apt-get update \
    && apt-get install -y --no-install-recommends git openssl ca-certificates \
    && rm -rf /var/lib/apt/lists/*

COPY plugins/aiflow /opt/aiflow/plugins/aiflow
# A shim, not a symlink: the wrapper finds lib/ and the working copy from its own folder.
RUN printf '#!/bin/sh\nexec /opt/aiflow/plugins/aiflow/bin/aiflow "$@"\n' > /usr/local/bin/aiflow \
    && chmod 755 /usr/local/bin/aiflow /opt/aiflow/plugins/aiflow/bin/aiflow

ENV AIFLOW_LANG=en \
    PYTHONUNBUFFERED=1

# The stub project: a git repository with one commit, no remote, set up by the plugin's own init (Python engine).
# tick_seconds is the shortest the service allows, so the test sees queue passes quickly.
WORKDIR /work/webshop
RUN git config --global user.name "aiflow e2e" \
    && git config --global user.email "e2e@example.invalid" \
    && git config --global init.defaultBranch main \
    && git init -q . \
    && printf '# webshop\n' > README.md \
    && git add README.md \
    && git commit -qm "Initial commit" \
    && AIFLOW_ENGINE=python aiflow init \
    && python3 -c "import json, pathlib; p = pathlib.Path('.aiflow/config.json'); c = json.loads(p.read_text()); c['tick_seconds'] = 10; p.write_text(json.dumps(c, indent=2))" \
    && git add -A \
    && git commit -qm "aiflow init"

COPY dotnet/e2e/node/entrypoint.sh /usr/local/bin/entrypoint.sh
ENTRYPOINT ["sh", "/usr/local/bin/entrypoint.sh"]

FROM base AS python
ENV AIFLOW_ENGINE=python

# The executable as the publish job builds it: self-contained single file for the platform of the image.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS dotnet-build
ARG TARGETARCH
WORKDIR /src/dotnet
COPY dotnet/global.json dotnet/Directory.Build.props dotnet/Directory.Packages.props ./
COPY dotnet/src/ src/
COPY plugins/aiflow/scripts/ui.html /src/plugins/aiflow/scripts/ui.html
COPY plugins/aiflow/scripts/mcp_app.html /src/plugins/aiflow/scripts/mcp_app.html
COPY plugins/aiflow/web/ /src/plugins/aiflow/web/
COPY plugins/aiflow/lib/launcher.py.tmpl plugins/aiflow/lib/mcp_launcher.py.tmpl /src/plugins/aiflow/lib/
RUN case "${TARGETARCH:-amd64}" in arm64) rid=linux-arm64 ;; *) rid=linux-x64 ;; esac \
    && dotnet publish src/Aiflow/Aiflow.csproj -c Release -r "$rid" -o /out

FROM base AS dotnet
RUN mkdir -p /opt/aiflow/dotnet/src/Aiflow
COPY --from=dotnet-build /out/aiflow /opt/aiflow/dotnet/artifacts/aiflow/aiflow
ENV AIFLOW_ENGINE=dotnet
