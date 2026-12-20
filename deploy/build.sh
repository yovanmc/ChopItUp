#!/bin/bash
# The build step of a deploy: deploy/build.sh DIR puts a signed ChopItUp.app into the folder DIR and installs nothing. The shared
# deploy helper (agent-deploy) runs it on a clean clone of a commit, in a sandbox that writes only DIR, the temporary folder and
# the package caches.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
# One MSBuild process: several talk through sockets in /tmp, which that sandbox closes. SwiftPM's own sandbox cannot start
# inside another one, and its newer build system links in the shared temporary folder, which that sandbox closes too.
export DOTNET_PROCESSOR_COUNT=1 CHOPITUP_SWIFT_FLAGS="--disable-sandbox --build-system native"
# The web page is built here and the publish only picks it up: MSBuild cannot start Node when the temporary folder has a space in
# its path, as the deploy helper's has.
(cd "$root/src/ChopItUp.Hub/client" && npm ci --no-audit --no-fund && npm run build)
exec /bin/bash "$root/tools/deploy-mac.sh" --stage-only --staging "$1"
