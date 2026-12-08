#!/bin/sh
# The aiflow service in the foreground. The node is not joined yet: e2e/run.py runs `aiflow node join`,
# and the running service picks the join up without a restart.
set -eu
cd /work/webshop
exec aiflow up --foreground
