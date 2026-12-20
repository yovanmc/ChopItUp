#!/bin/bash
# Builds Chop It Up.app, signs it ad-hoc, checks the staged copy, and installs it.
#
#   tools/deploy-mac.sh                      build, check, install into ~/Agent Projects/ChopItUp
#   tools/deploy-mac.sh --stage-only         build and check only; print the staging folder
#   tools/deploy-mac.sh --target <dir>       install somewhere else (a scratch folder for a dry run)
#   tools/deploy-mac.sh --restore-from <dir> put back the app from a backup folder this script wrote
#
# The installed layout is <target>/ChopItUp.app with <target>/data/ beside it. The hub lives inside
# the bundle at Contents/Resources/hub/ChopItUp.Hub with its wwwroot/ beside it.
#
# Guarantees:
# - Never reads or writes <target>/data. The app creates it on first launch.
# - Refuses to run, before touching anything, while any process runs from inside <target>.
# - The staged app's own hub must answer /health and serve the UI from a scratch data folder before
#   anything is installed.
# - The previous app is copied aside to a sibling <target>.backup-YYYYMMDD-HHMMSS before it is
#   replaced, and the swap is a rename, so an interrupted deploy never leaves half an app.
# - Backups are never deleted. Prune them by hand.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
TARGET="$HOME/Agent Projects/ChopItUp"
STAGING=""
STAGE_ONLY=0
RESTORE_FROM=""

while [[ $# -gt 0 ]]; do
  case "$1" in
    --target) TARGET="$2"; shift 2 ;;
    --staging) STAGING="$2"; shift 2 ;;
    --stage-only) STAGE_ONLY=1; shift ;;
    --restore-from) RESTORE_FROM="$2"; shift 2 ;;
    -h|--help) sed -n '2,20p' "$0"; exit 0 ;;
    *) echo "deploy: unknown argument '$1'" >&2; exit 2 ;;
  esac
done

fail() { echo "deploy: $*" >&2; exit 1; }
step() { echo "==> $*"; }

[[ "$(uname -s)" == "Darwin" && "$(uname -m)" == "arm64" ]] || fail "this deploys an Apple silicon Mac app; run it on one"
TARGET="${TARGET%/}"
APP_NAME="ChopItUp.app"

running_from_target() {
  # Full command lines, matched on the target folder, so a path with spaces still matches.
  ps -axww -o pid=,command= | grep -F -- "$TARGET/" | grep -v -F -- "$0" | grep -v "grep -F" || true
}

check_not_running() {
  local found
  found="$(running_from_target)"
  [[ -z "$found" ]] || fail "processes are running from $TARGET; quit Chop It Up first:
$found"
}

verify_signature() {
  codesign --verify --deep --strict "$1" || fail "signature check failed for $1"
}

# A hub from the staged bundle, on a scratch data folder and a free port, must answer /health and
# serve the UI. It makes no model calls and sees no real data.
self_check() {
  local app="$1" scratch port pid ok=0
  scratch="$(mktemp -d "${TMPDIR:-/tmp}/chopitup-deploy-check.XXXXXX")"
  port="$(python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1",0)); print(s.getsockname()[1]); s.close()')"
  "$app/Contents/Resources/hub/ChopItUp.Hub" --data "$scratch/data" --port "$port" --rooms-root "$scratch/rooms" \
    >"$scratch/hub.log" 2>&1 &
  pid=$!
  for _ in $(seq 1 80); do
    if curl -s --noproxy '*' "http://127.0.0.1:$port/health" | grep -q '"ok":true'; then ok=1; break; fi
    sleep 0.25
  done
  if [[ $ok == 1 ]] && ! curl -s --noproxy '*' "http://127.0.0.1:$port/" | grep -qi '<div id="root"'; then ok=2; fi
  kill "$pid" 2>/dev/null || true
  wait "$pid" 2>/dev/null || true
  case $ok in
    1) echo "self-check: /health ok and the UI is served"; rm -rf "$scratch" ;;
    2) fail "self-check: /health answered but / did not serve the UI (log: $scratch/hub.log)" ;;
    *) fail "self-check: the staged hub did not answer /health in 20 s (log: $scratch/hub.log)" ;;
  esac
}

build_app() {
  local stage="$1" app="$1/$APP_NAME"
  export DOTNET_CLI_TELEMETRY_OPTOUT=1
  if [[ -x "$HOME/.dotnet/dotnet" ]]; then export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}" PATH="$HOME/.dotnet:$PATH"; fi
  command -v dotnet >/dev/null || fail "dotnet not found"
  command -v swift >/dev/null || fail "swift not found (install the Xcode command line tools)"
  command -v node >/dev/null || fail "node not found: the hub would publish with no UI"

  step "Publishing the hub (Release, osx-arm64) into $stage/hub"
  dotnet publish "$ROOT/src/ChopItUp.Hub/ChopItUp.Hub.csproj" -c Release -o "$stage/hub" -v minimal >"$stage/publish.log" 2>&1 \
    || { tail -30 "$stage/publish.log"; fail "dotnet publish failed (log: $stage/publish.log)"; }

  [[ -f "$stage/hub/wwwroot/index.html" ]] \
    || { tail -30 "$stage/publish.log"; node --version || true; fail "the hub was published with no UI (log: $stage/publish.log)"; }

  step "Building the shell (swift, release)"
  swift build ${CHOPITUP_SWIFT_FLAGS:-} -c release --package-path "$ROOT/src/ChopItUp.Mac" >"$stage/swift.log" 2>&1 \
    || { tail -30 "$stage/swift.log"; fail "swift build failed (log: $stage/swift.log)"; }
  local bin
  bin="$(swift build ${CHOPITUP_SWIFT_FLAGS:-} -c release --package-path "$ROOT/src/ChopItUp.Mac" --show-bin-path)/ChopItUp"

  step "Assembling $APP_NAME"
  rm -rf "$app"
  mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources/hub"
  cp "$bin" "$app/Contents/MacOS/ChopItUp"
  cp "$ROOT/src/ChopItUp.Mac/Resources/AppIcon.icns" "$app/Contents/Resources/"
  cp "$stage/hub/ChopItUp.Hub" "$app/Contents/Resources/hub/"
  cp -R "$stage/hub/wwwroot" "$app/Contents/Resources/hub/wwwroot"
  local count sha
  count="$(git -C "$ROOT" rev-list --count HEAD)"
  sha="$(git -C "$ROOT" rev-parse --short HEAD)"
  sed -e "s/__VERSION__/1.0.$count/" -e "s/__BUILD__/$count/" "$ROOT/src/ChopItUp.Mac/Resources/Info.plist" >"$app/Contents/Info.plist"
  plutil -lint "$app/Contents/Info.plist" >/dev/null || fail "Info.plist is not valid"
  echo "$sha" >"$app/Contents/Resources/commit.txt"

  step "Sanity-checking the staged app"
  local hub_size
  hub_size="$(stat -f %z "$app/Contents/Resources/hub/ChopItUp.Hub")"
  (( hub_size > 30000000 )) || fail "the hub is only $hub_size bytes; a self-contained single-file hub is over 30 MB"
  [[ -f "$app/Contents/Resources/hub/wwwroot/index.html" ]] || fail "wwwroot/index.html is missing"
  [[ -n "$(ls -A "$app/Contents/Resources/hub/wwwroot/assets" 2>/dev/null)" ]] || fail "wwwroot/assets is empty"

  step "Signing ad-hoc"
  codesign --force --sign - --timestamp=none "$app/Contents/Resources/hub/ChopItUp.Hub"
  codesign --force --sign - --timestamp=none "$app"
  verify_signature "$app"

  self_check "$app"
}

install_app() {
  local source_app="$1" backup=""
  check_not_running
  mkdir -p "$TARGET"
  if [[ -d "$TARGET/$APP_NAME" ]]; then
    backup="$TARGET.backup-$(date +%Y%m%d-%H%M%S)"
    step "Backing up the current app to $backup"
    mkdir -p "$backup"
    ditto "$TARGET/$APP_NAME" "$backup/$APP_NAME"
  fi
  step "Installing into $TARGET"
  rm -rf "$TARGET/$APP_NAME.new" "$TARGET/$APP_NAME.old"
  ditto "$source_app" "$TARGET/$APP_NAME.new"
  verify_signature "$TARGET/$APP_NAME.new"
  check_not_running
  [[ -d "$TARGET/$APP_NAME" ]] && mv "$TARGET/$APP_NAME" "$TARGET/$APP_NAME.old"
  mv "$TARGET/$APP_NAME.new" "$TARGET/$APP_NAME"
  rm -rf "$TARGET/$APP_NAME.old"
  local backups
  backups="$(find "$(dirname "$TARGET")" -maxdepth 1 -name "$(basename "$TARGET").backup-*" | wc -l | tr -d ' ')"
  echo "DEPLOY_RESULT: {\"target\":\"$TARGET/$APP_NAME\",\"backup_dir\":\"$backup\",\"backups_beside_target\":$backups,\"commit\":\"$(cat "$TARGET/$APP_NAME/Contents/Resources/commit.txt" 2>/dev/null)\"}"
}

if [[ -n "$RESTORE_FROM" ]]; then
  RESTORE_FROM="${RESTORE_FROM%/}"
  [[ -d "$RESTORE_FROM/$APP_NAME" ]] || fail "$RESTORE_FROM has no $APP_NAME"
  verify_signature "$RESTORE_FROM/$APP_NAME"
  install_app "$RESTORE_FROM/$APP_NAME"
  exit 0
fi

[[ $STAGE_ONLY == 1 ]] || check_not_running
[[ -n "$STAGING" ]] || STAGING="$(mktemp -d "${TMPDIR:-/tmp}/chopitup-stage.XXXXXX")"
mkdir -p "$STAGING"
echo "staging: $STAGING"
build_app "$STAGING"
if [[ $STAGE_ONLY == 1 ]]; then
  echo "STAGED: $STAGING/$APP_NAME"
  exit 0
fi
install_app "$STAGING/$APP_NAME"
