# A headless aiflow node: the plugin from the pinned commit (vendor/aiflow-plugin/VERSION) and a stub project.
FROM python:3.12-slim

RUN apt-get update \
    && apt-get install -y --no-install-recommends git openssl ca-certificates \
    && rm -rf /var/lib/apt/lists/*

ARG PLUGIN_COMMIT
ARG PLUGIN_REPO=tabacat/claude-plugins
RUN test -n "$PLUGIN_COMMIT" || (echo "PLUGIN_COMMIT is required" >&2; exit 1)

# The same tarball as scripts/fetch-plugin.sh: codeload serves any commit of a public repository.
ADD https://codeload.github.com/${PLUGIN_REPO}/tar.gz/${PLUGIN_COMMIT} /tmp/plugin.tgz
RUN mkdir -p /opt/aiflow \
    && tar -xzf /tmp/plugin.tgz -C /opt/aiflow --strip-components=1 \
    && rm /tmp/plugin.tgz \
    && printf '#!/bin/sh\nexec python3 /opt/aiflow/plugins/aiflow/scripts/aiflow.py "$@"\n' > /usr/local/bin/aiflow \
    && chmod 755 /usr/local/bin/aiflow

ENV AIFLOW_LANG=en \
    PYTHONUNBUFFERED=1

# The stub project: a git repository with one commit, no remote, set up by the plugin's own init.
# tick_seconds is the shortest the service allows, so the test sees queue passes quickly.
WORKDIR /work/webshop
RUN git config --global user.name "aiflow e2e" \
    && git config --global user.email "e2e@example.invalid" \
    && git config --global init.defaultBranch main \
    && git init -q . \
    && printf '# webshop\n' > README.md \
    && git add README.md \
    && git commit -qm "Initial commit" \
    && aiflow init \
    && python3 -c "import json, pathlib; p = pathlib.Path('.aiflow/config.json'); c = json.loads(p.read_text()); c['tick_seconds'] = 10; p.write_text(json.dumps(c, indent=2))" \
    && git add -A \
    && git commit -qm "aiflow init"

COPY entrypoint.sh /usr/local/bin/entrypoint.sh
ENTRYPOINT ["sh", "/usr/local/bin/entrypoint.sh"]
