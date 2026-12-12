#!/usr/bin/env bash
# INV-90: `docker compose up` from the repo root works with no .env. This is the single definition of the
# `compose-smoke` CI job; run it locally when compose, a Dockerfile, nginx.conf, configuration defaults or a
# module schema changed. A local .env is moved aside for the run and restored afterwards.
# Probes: reset email via Mailpit, Host on :8080, web client on :8081 (SPA, API proxy, hub negotiate 401, WebSocket upgrade 101
# from the web client's Origin and 403 from another,
# custom header on non-JSON POSTs, upload and JSON body limits), six schemas.
# The run uses its own compose project (`chat-smoke`), so its teardown (`down --volumes`) can never delete the volumes of the
# developer's `online-chat` stack (database, uploads). The host ports are shared, so the dev stack must be stopped first.
set -uo pipefail
cd "$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
export COMPOSE_PROJECT_NAME=chat-smoke

moved_env=0
cleanup() {
  local code=$?
  if [ "$code" -ne 0 ]; then
    echo "--- docker compose logs (tail) ---" >&2
    docker compose logs --no-color --tail 60 >&2 || true
  fi
  docker compose down --volumes >/dev/null 2>&1 || true
  if [ "$moved_env" -eq 1 ]; then mv .env.smoke-backup .env; fi
  exit "$code"
}
trap cleanup EXIT

fail() { echo "FAIL  $*" >&2; exit 1; }
ok() { echo "ok    $*"; }

docker info >/dev/null 2>&1 || fail "Docker is not running; INV-90 NOT verified"

if [ -n "$(COMPOSE_PROJECT_NAME=online-chat docker compose ps --quiet 2>/dev/null)" ]; then
  fail "the dev stack (project online-chat) is running and holds ports 8080, 8081 and 8025; run 'docker compose stop' first (its data is kept)"
fi

if [ -e .env ]; then
  mv .env .env.smoke-backup
  moved_env=1
fi
test ! -e .env || fail ".env is present"

docker compose up --build --detach --wait --wait-timeout 180 >/dev/null 2>&1 || fail "docker compose up --wait did not become healthy"
ok "stack up with no .env"

curl --fail --silent --show-error http://localhost:8080/health/ready >/dev/null || fail "/health/ready on :8080"
curl --fail --silent --show-error http://localhost:8080/api/rooms/_ping >/dev/null || fail "/api/rooms/_ping on :8080"
ok "Host health and ping on :8080"

schemas=$(docker compose exec -T postgres psql -U chat -d chat -tAc \
  "select schema_name from information_schema.schemata where schema_name in ('identity','social','rooms','messaging','attachments','presence') order by 1")
test "$(echo "$schemas" | wc -l | tr -d ' ')" -eq 6 || fail "expected the six module schemas, got: $(echo "$schemas" | tr '\n' ' ')"
ok "six module schemas exist"

# ADR-0016: the UI on :8081 serves the SPA, falls back to index.html for client routes, and proxies to the API.
page=$(curl --fail --silent --show-error http://localhost:8081/) || fail "GET / on :8081"
grep -q '<div id="root">' <<<"$page" || fail "/ is not the SPA page"
deep=$(curl --fail --silent --show-error "http://localhost:8081/reset-password?token=probe") || fail "GET /reset-password on :8081"
grep -q '<div id="root">' <<<"$deep" || fail "/reset-password is not the SPA page"
# A body check, because a broken proxy block would fall through to the SPA page (200, HTML).
api=$(curl --fail --silent --show-error http://localhost:8081/api/rooms/_ping) || fail "GET /api/rooms/_ping on :8081"
grep -q '"module"' <<<"$api" || fail "/api on :8081 is not proxied to Host"
# The hub is proxied too: an anonymous negotiate reaches Host and is refused there.
hub=$(curl --silent --output /dev/null --write-out '%{http_code}' -X POST "http://localhost:8081/hubs/chat/negotiate?negotiateVersion=1")
test "$hub" = "401" || fail "anonymous negotiate answered $hub, expected 401"
ok "web client on :8081 (SPA, deep link, API proxy, hub 401)"

# The WebSocket upgrade must survive the proxy too. An anonymous upgrade is refused with 401 whether or not the
# Upgrade/Connection map in nginx.conf works, so sign in and expect 101 Switching Protocols.
jar=$(mktemp)
user="smoke$RANDOM"
curl --fail --silent --show-error -c "$jar" -H 'Content-Type: application/json' \
  -d "{\"email\":\"$user@example.com\",\"username\":\"$user\",\"password\":\"Passw0rd!Passw0rd\"}" \
  http://localhost:8081/api/identity/register --output /dev/null || fail "register"
curl --fail --silent --show-error -b "$jar" -c "$jar" -H 'Content-Type: application/json' \
  -d "{\"email\":\"$user@example.com\",\"password\":\"Passw0rd!Passw0rd\"}" \
  http://localhost:8081/api/identity/sign-in --output /dev/null || fail "sign-in"
token=$(curl --fail --silent --show-error -b "$jar" -X POST "http://localhost:8081/hubs/chat/negotiate?negotiateVersion=1" \
  | sed -n 's/.*"connectionToken":"\([^"]*\)".*/\1/p')
test -n "$token" || fail "signed-in negotiate returned no connectionToken"
# curl never completes a WebSocket session, so it ends on --max-time; the status line is already written.
upgrade() {
  curl --silent --output /dev/null --write-out '%{http_code}' --max-time 5 -b "$jar" -H "Origin: $1" \
    -H 'Connection: Upgrade' -H 'Upgrade: websocket' -H 'Sec-WebSocket-Version: 13' \
    -H 'Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==' "http://localhost:8081/hubs/chat?id=$token" || true
}
# INV-24, ADR-0036: nginx passes Origin on, and Host refuses a handshake from another origin of the same site (#48).
# The refusal comes first: it happens before the connection token is used, so the same token still opens below.
foreign=$(upgrade 'http://localhost:9000')
test "$foreign" = "403" || fail "WebSocket upgrade from a foreign Origin answered $foreign, expected 403"
# A doubled slash is merged by nginx when it picks the location but forwarded as sent; the guard must still apply (#48 audit).
slashes=$(curl --silent --output /dev/null --write-out '%{http_code}' --max-time 5 --path-as-is -X POST \
  -H 'Origin: http://localhost:9000' "http://localhost:8081//hubs/chat/negotiate?negotiateVersion=1" || true)
test "$slashes" = "403" || fail "negotiate on //hubs/chat from a foreign Origin answered $slashes, expected 403"
ws=$(upgrade 'http://localhost:8081')
rm -f "$jar"
test "$ws" = "101" || fail "WebSocket upgrade answered $ws, expected 101"
ok "WebSocket upgrade through the proxy (101 from the web client's origin, 403 from another)"

# INV-24, ADR-0033: a POST that is not JSON needs `X-Requested-With: chat-web`, and nginx must pass it on. A form posted without it
# (what another port of the same site could send with the cookie) is refused and changes nothing; with it, join, accept and sign-out work.
register_and_sign_in() { # name jar
  curl --fail --silent --show-error -H 'Content-Type: application/json' \
    -d "{\"email\":\"$1@example.com\",\"username\":\"$1\",\"password\":\"Passw0rd!Passw0rd\"}" \
    http://localhost:8081/api/identity/register --output /dev/null || fail "register $1"
  curl --fail --silent --show-error -c "$2" -H 'Content-Type: application/json' \
    -d "{\"email\":\"$1@example.com\",\"password\":\"Passw0rd!Passw0rd\"}" \
    http://localhost:8081/api/identity/sign-in --output /dev/null || fail "sign-in $1"
}
status_of() { curl --silent --output /dev/null --write-out '%{http_code}' "$@"; }
owner="own$RANDOM"; guest="gst$RANDOM"
ownerjar=$(mktemp); guestjar=$(mktemp)
register_and_sign_in "$owner" "$ownerjar"
register_and_sign_in "$guest" "$guestjar"
room=$(curl --fail --silent --show-error -b "$ownerjar" -H 'Content-Type: application/json' \
  -d "{\"name\":\"smoke-$RANDOM\",\"description\":\"d\",\"visibility\":\"public\"}" http://localhost:8081/api/rooms) || fail "create room"
room_id=$(sed -n 's/.*"id":"\([^"]*\)".*/\1/p' <<<"$room" | head -1)
test -n "$room_id" || fail "create room returned no id"
joined=$(status_of -b "$guestjar" -X POST --data '' "http://localhost:8081/api/rooms/$room_id/join")
test "$joined" = "400" || fail "a join form post without the header answered $joined, expected 400"
members() { docker compose exec -T postgres psql -U chat -d chat -tAc "select count(*) from rooms.room_members where room_id = '$room_id'"; }
test "$(members)" = "1" || fail "the refused join still made the guest a member"
joined=$(status_of -b "$guestjar" -X POST -H 'X-Requested-With: chat-web' "http://localhost:8081/api/rooms/$room_id/join")
test "$joined" = "204" || fail "join with the header answered $joined, expected 204 (does nginx pass the header?)"
test "$(members)" = "2" || fail "the join with the header did not add the guest"
request=$(curl --fail --silent --show-error -b "$ownerjar" -H 'Content-Type: application/json' \
  -d "{\"username\":\"$guest\"}" http://localhost:8081/api/social/friend-requests) || fail "send friend request"
request_id=$(sed -n 's/.*"id":"\([^"]*\)".*/\1/p' <<<"$request" | head -1)
test -n "$request_id" || fail "friend request returned no id"
accepted=$(status_of -b "$guestjar" -X POST --data '' "http://localhost:8081/api/social/friend-requests/$request_id/accept")
test "$accepted" = "400" || fail "an accept form post without the header answered $accepted, expected 400"
accepted=$(status_of -b "$guestjar" -X POST -H 'X-Requested-With: chat-web' "http://localhost:8081/api/social/friend-requests/$request_id/accept")
test "$accepted" = "204" || fail "accept with the header answered $accepted, expected 204"
out=$(status_of -b "$guestjar" -X POST --data '' http://localhost:8081/api/identity/sign-out)
test "$out" = "400" || fail "a sign-out form post without the header answered $out, expected 400"
out=$(status_of -b "$guestjar" -c "$guestjar" -X POST -H 'X-Requested-With: chat-web' http://localhost:8081/api/identity/sign-out)
test "$out" = "204" || fail "sign-out with the header answered $out, expected 204"
ok "custom header: form posts refused, join, accept and sign-out work with it through the proxy"

# INV-12, INV-13: the body limits hold end to end through nginx (client_max_body_size, unbuffered upload) and real Kestrel.
conversation=$(curl --fail --silent --show-error -b "$ownerjar" -X PUT "http://localhost:8081/api/messaging/rooms/$room_id/conversation") \
  || fail "open the room conversation"
conversation_id=$(sed -n 's/.*"id":"\([^"]*\)".*/\1/p' <<<"$conversation" | head -1)
test -n "$conversation_id" || fail "the room conversation has no id"
files=$(mktemp -d)
head -c 20971520 /dev/zero >"$files/exact.bin"   # Limits.MaxFileBytes
head -c 20971521 /dev/zero >"$files/over.bin"    # one byte more: refused by the Host while streaming
head -c 23068672 /dev/zero >"$files/huge.bin"    # 22 MiB: past nginx's 21m, refused before it reaches the Host
upload() { status_of -b "$ownerjar" -H 'X-Requested-With: chat-web' -F "file=@$1;type=application/octet-stream" \
  "http://localhost:8081/api/attachments/conversations/$conversation_id"; }
sent=$(upload "$files/exact.bin")
test "$sent" = "201" || fail "a 20 MB upload through the proxy answered $sent, expected 201"
sent=$(upload "$files/over.bin")
test "$sent" = "413" || fail "a 20 MB + 1 byte upload through the proxy answered $sent, expected 413"
sent=$(upload "$files/huge.bin")
test "$sent" = "413" || fail "a 22 MiB upload through the proxy answered $sent, expected 413"
rm -rf "$files"
big=$(head -c 70000 /dev/zero | tr '\0' 'a')
signin=$(status_of -H 'Content-Type: application/json' -d "{\"email\":\"x@example.com\",\"password\":\"$big\"}" http://localhost:8081/api/identity/sign-in)
test "$signin" = "413" || fail "a 70 KB anonymous sign-in body answered $signin, expected 413"
rm -f "$ownerjar" "$guestjar"
ok "body limits through the proxy: 20 MB upload 201, larger 413, 70 KB JSON 413"

# ADR-0028, INV-99: a reset request is queued in the database and sent over SMTP to the bundled Mailpit, with an absolute link.
mail="reset$RANDOM@example.com"
curl --fail --silent --show-error -H 'Content-Type: application/json' \
  -d "{\"email\":\"$mail\",\"username\":\"reset$RANDOM\",\"password\":\"Passw0rd!Passw0rd\"}" \
  http://localhost:8081/api/identity/register --output /dev/null || fail "register for reset"
curl --fail --silent --show-error -H 'Content-Type: application/json' -d "{\"email\":\"$mail\"}" \
  http://localhost:8081/api/identity/password-reset/request --output /dev/null || fail "password-reset request"
body=""
for _ in $(seq 1 30); do
  body=$(curl --silent "http://localhost:8025/api/v1/search?query=to:$mail" || true)
  grep -q '"messages_count":1' <<<"$body" && break
  sleep 1
done
grep -q '"messages_count":1' <<<"$body" || fail "no reset email reached Mailpit within 30 s"
id=$(sed -n 's/.*"ID":"\([^"]*\)".*/\1/p' <<<"$body" | head -1)
text=$(curl --fail --silent --show-error "http://localhost:8025/api/v1/message/$id") || fail "read the reset email"
grep -q 'http://localhost:8081/reset-password?token=' <<<"$text" || fail "the reset email has no absolute link"
ok "reset email delivered to Mailpit with an absolute link"

echo "compose smoke passed"
