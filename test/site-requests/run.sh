#!/usr/bin/env bash
# Requests through a built app's Worker, in workerd: what Hedge.Site.createWorker does with a
# request, which nothing else in the test suite sends. (The scaffold step builds the app and
# checks the files exist; packages/hedge/lib/tenant.mjs needs HTMLRewriter, so node cannot run it.)
#
#   test/site-requests/run.sh <app directory>     # a scaffolded app after `npm run build`
#
# Two runs of `wrangler dev`, both local and both stopped here: the site as scaffolded (settings
# from package.json), and the same build given a title, slug, feature, stylesheet and base path
# as a deployment would give them in its vars. One build, two sites.
set -uo pipefail
here=$(cd "$(dirname "$0")" && pwd)
app=$(cd "$1" && pwd)
port=${SITE_REQUESTS_PORT:-8797}
log=$(mktemp)
server=""
# wrangler refuses a bucket name that starts with an underscore, and the test suite's app is
# called _test-app: serve it from a copy of its settings with that underscore dropped.
config="$app/.site-requests.toml"
sed -E 's/"_([A-Za-z0-9-]+)"/"\1"/g' "$app/wrangler.toml" > "$config"
# Two files the scaffold does not have, added to the built site for the length of the check: a
# stylesheet for one site to name as its own, and a page that is the app's rather than a shell.
sheet="$app/_site/site-requests.css"; page="$app/_site/own-page.html"
printf 'body { outline: 0 }\n' > "$sheet"
printf '<!DOCTYPE html><html><head><title>Its own title</title><script src="/lib/guest-session.js"></script></head><body></body></html>\n' > "$page"
stop() { [ -n "$server" ] && kill "$server" 2>/dev/null && wait "$server" 2>/dev/null; server=""; }
trap 'stop; rm -f "$log" "$config" "$sheet" "$page"' EXIT

serve() {   # serve <path that answers when ready> [--var NAME:value ...]
    local ready=$1; shift
    (cd "$app" && WRANGLER_HIDE_BANNER=true WRANGLER_SEND_METRICS=false exec node node_modules/wrangler/bin/wrangler.js dev \
        --config "$config" --port "$port" --inspector-port $((port + 1)) --show-interactive-dev-session=false "$@") >"$log" 2>&1 &
    server=$!
    for _ in $(seq 1 90); do
        curl -s -o /dev/null "http://127.0.0.1:$port$ready" && return 0
        kill -0 "$server" 2>/dev/null || break
        sleep 1
    done
    echo "!!! FAIL: wrangler dev did not come up on port $port"; cat "$log"; exit 1
}

check() {   # check <label> [--var ...]: the assertions are in requests.mjs
    local label=$1 ready=$2; shift 2
    serve "$ready" "$@"
    node "$here/requests.mjs" "$label" "http://127.0.0.1:$port" "$app" || { echo "--- wrangler dev said:"; tail -30 "$log"; exit 1; }
    stop
}

check scaffolded /
check mounted /st/ --var SITE_TITLE:"Smoke Site" --var ADMIN_TITLE:"Smoke Desk" --var SITE_SLUG:smoke \
    --var SITE_FEATURES:bigText --var BASE_PATH:/st --var SITE_STYLESHEET:/site-requests.css \
    --var SITE_INFO_LABEL:"About this site" --var PRIVATE_NOTE:not-for-any-page
echo "--- site requests OK (one build served as scaffolded, and as a titled site under /st) ---"
