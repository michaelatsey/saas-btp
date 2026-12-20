#!/usr/bin/env bash
# Tests the agent-delivery plugin's identity/github-app-token.sh and identity/bin/gh (issue #459): the
# agents' GitHub App tokens. A throwaway RSA key, a fake Doppler and a fake GitHub (a `curl`
# that checks the JWT's signature with the key's public half) live under mktemp -d; nothing
# reaches Doppler or GitHub.
#
#   bash plugins/agent-delivery/identity/github-app-token.test.sh   # from the repository root
set -u
ID_DIR="$(cd "$(dirname "$(realpath "$0")")" && pwd)"
HELPER="$ID_DIR/github-app-token.sh"
SHIM="$ID_DIR/bin/gh"
W="$(mktemp -d)"; trap 'rm -rf "$W"' EXIT
pass=0; fail=0
expect() { if [ "$2" = "$3" ]; then echo "PASS $1 (exit $3)"; pass=$((pass+1)); else echo "FAIL $1 (expected $2, got $3)"; fail=$((fail+1)); fi; }
ok() { if eval "$2"; then echo "PASS $1"; pass=$((pass+1)); else echo "FAIL $1"; fail=$((fail+1)); fi; }

# The App's secrets, as Doppler would serve them
mkdir -p "$W/secrets" "$W/bin" "$W/gh-state"
openssl genrsa -out "$W/secrets/GITHUB_APP_PRIVATE_KEY" 2048 2>/dev/null
openssl rsa -in "$W/secrets/GITHUB_APP_PRIVATE_KEY" -pubout -out "$W/app.pub" 2>/dev/null
printf 'Iv23testclientid' > "$W/secrets/GITHUB_APP_CLIENT_ID"
printf '194648659' > "$W/secrets/GITHUB_APP_INSTALLATION_ID"
key_line="$(sed -n 2p "$W/secrets/GITHUB_APP_PRIVATE_KEY")"

# Fake Doppler: `doppler secrets get NAME --plain`, logged
cat > "$W/bin/doppler" <<EOF
#!/usr/bin/env bash
echo "\$*" >> "$W/doppler.calls"
[ "\$1 \$2" = "secrets get" ] && [ "\${4:-}" = "--plain" ] || { echo "fake doppler: unexpected \$*" >&2; exit 9; }
f="$W/secrets/\$3"; [ -f "\$f" ] || { echo "Doppler Error: Could not find requested secret: \$3" >&2; exit 1; }
cat "\$f"
EOF

# Fake GitHub: a curl that reads its headers (with @file), body (@file), method and URL,
# checks the JWT (RS256, signed by the App's key, iss the client ID, at most 10 minutes),
# and answers the body then the status code on a last line.
cat > "$W/bin/curl" <<'EOF'
#!/usr/bin/env bash
S="$FAKE_GH"; method=GET; url=""; body=""; auth=""
while [ $# -gt 0 ]; do
  case "$1" in
    -X) method="$2"; shift ;;
    -H) h="$2"; [ "${h#@}" != "$h" ] && h="$(cat "${h#@}")"
        case "$h" in Authorization:*) auth="${h#Authorization: }" ;; esac; shift ;;
    --data|--data-binary) body="$2"; [ "${body#@}" != "$body" ] && body="$(cat "${body#@}")"; shift ;;
    -w|-o) shift ;;
    -*) ;;
    *) url="$1" ;;
  esac; shift
done
echo "$method $url" >> "$S/calls"
b64d() { local s; s="$(printf '%s' "$1" | tr '_-' '/+')"; while [ $(( ${#s} % 4 )) -ne 0 ]; do s="$s="; done; printf '%s' "$s" | base64 -d 2>/dev/null; }
answer() { printf '%s\n%s\n' "$2" "$1"; exit 0; }
check_jwt() {
  local jwt="${auth#Bearer }" h p sg now
  IFS=. read -r h p sg <<<"$jwt"
  [ -n "$sg" ] || answer 401 '{"message":"A JSON web token could not be decoded"}'
  printf '%s' "$h.$p" > "$S/signed"; b64d "$sg" > "$S/sig"
  openssl dgst -sha256 -verify "$FAKE_PUB" -signature "$S/sig" "$S/signed" >/dev/null 2>&1 \
    || answer 401 '{"message":"bad signature"}'
  b64d "$h" | jq -e '.alg == "RS256"' >/dev/null || answer 401 '{"message":"alg"}'
  b64d "$p" > "$S/claims"; now=$(date +%s)
  jq -e --arg iss "$FAKE_ISS" --argjson now "$now" \
    '.iss == $iss and .exp > $now and .exp - .iat <= 660 and .exp <= $now + 600 and .iat <= $now' "$S/claims" >/dev/null \
    || answer 401 '{"message":"claims"}'
}
case "$method $url" in
  "POST https://api.github.com/app/installations/194648659/access_tokens")
    check_jwt
    printf '%s' "$body" > "$S/last-body"
    [ -e "$S/fail" ] && answer 500 '{"message":"down"}'
    n=$(( $(cat "$S/minted" 2>/dev/null || echo 0) + 1 )); echo "$n" > "$S/minted"
    tok="ghs_6290214_eyJfake$n.eyJpayload$n.sig$n"; echo "$tok" > "$S/token"
    exp="$(date -u -d "@$(( $(date +%s) + ${FAKE_EXPIRES_IN:-3600} ))" +%Y-%m-%dT%H:%M:%SZ)"
    repos='[{"name":"cloud-platform","full_name":"atseandco/cloud-platform"}]'
    [ -n "${FAKE_REPOS:-}" ] && repos="$FAKE_REPOS"
    answer 201 "{\"token\":\"$tok\",\"expires_at\":\"$exp\",\"permissions\":{\"contents\":\"write\",\"issues\":\"write\",\"metadata\":\"read\",\"pull_requests\":\"write\",\"workflows\":\"write\"},\"repository_selection\":\"selected\",\"repositories\":$repos}" ;;
  "GET https://api.github.com/app")
    check_jwt; answer 200 '{"id":6290214,"slug":"atseandco-dev-agents"}' ;;
  "GET https://api.github.com/users/atseandco-dev-agents%5Bbot%5D")
    [ "$auth" = "Bearer $(cat "$S/token" 2>/dev/null)" ] || answer 401 '{"message":"Bad credentials"}'
    answer 200 '{"login":"atseandco-dev-agents[bot]","id":987654,"type":"Bot"}' ;;
  *) answer 404 '{"message":"Not Found"}' ;;
esac
EOF

# Fake gh, found after the shim on PATH: reports the token it was given
mkdir -p "$W/realbin"
printf '#!/usr/bin/env bash\necho "gh got: ${GH_TOKEN:-none} args: $*"\n' > "$W/realbin/gh"
chmod +x "$W/bin/doppler" "$W/bin/curl" "$W/realbin/gh"
export PATH="$W/bin:$W/realbin:$PATH" FAKE_GH="$W/gh-state" FAKE_PUB="$W/app.pub" FAKE_ISS="Iv23testclientid"
export AGENT_APP_TOKEN_CACHE="$W/cache"

# The agents' work tree
WT="$W/cloud-platform"; git init -q -b main "$WT"
git -C "$WT" remote add origin https://github.com/atseandco/cloud-platform.git
run() { local rc=0; ( cd "$WT" && bash "$HELPER" "$@" ) > "$W/out" 2> "$W/err" || rc=$?; cat "$W/out" "$W/err" >> "$W/all-output"; echo "$rc"; }

# 1. token: minted for the work tree's repository, printed alone on stdout
expect "token" 0 "$(run token)"
ok "token: the minted token is printed" '[ "$(cat "$W/out")" = "$(cat "$W/gh-state/token")" ]'
ok "token: one token minted" '[ "$(cat "$W/gh-state/minted")" = 1 ]'
ok "token: restricted to the repository and the five permissions" \
  '[ "$(jq -c "{repositories, permissions}" "$W/gh-state/last-body")" = "{\"repositories\":[\"cloud-platform\"],\"permissions\":{\"contents\":\"write\",\"issues\":\"write\",\"metadata\":\"read\",\"pull_requests\":\"write\",\"workflows\":\"write\"}}" ]'
ok "token: the secrets were read from Doppler" 'grep -qF "secrets get GITHUB_APP_PRIVATE_KEY --plain" "$W/doppler.calls"'
# 2. cache: reused while valid, mode 0600 in a directory 0700, outside the work tree
expect "token again" 0 "$(run token)"
ok "cache: no second token minted" '[ "$(cat "$W/gh-state/minted")" = 1 ]'
cf="$(ls "$W/cache"/*.json 2>/dev/null | head -1)"
ok "cache: one file for the repository" '[ -n "$cf" ] && [ "$(basename "$cf")" = "atseandco__cloud-platform.json" ]'
ok "cache: file mode 0600" '[ "$(stat -c %a "$cf")" = 600 ]'
ok "cache: directory mode 0700" '[ "$(stat -c %a "$W/cache")" = 700 ]'
rc=0; ( cd "$WT" && AGENT_APP_TOKEN_CACHE="$WT/.cache-in-tree" bash "$HELPER" token ) >/dev/null 2>"$W/err" || rc=$?
expect "cache inside the work tree refused" 2 "$rc"
# 3. renewal: a token with less than 10 minutes left is replaced
rm -f "$W/cache"/*.json
FAKE_EXPIRES_IN=300 run token >/dev/null
expect "token near its expiry" 0 "$(run token)"
ok "renewal: a new token was minted" '[ "$(cat "$W/gh-state/minted")" = 3 ]'
ok "renewal: the new token is printed" '[ "$(cat "$W/out")" = "$(cat "$W/gh-state/token")" ]'
# 4. a failed mint never falls back to an expired or near-expired token
rm -f "$W/cache"/*.json; FAKE_EXPIRES_IN=300 run token >/dev/null
touch "$W/gh-state/fail"
ok "failed mint: exits non-zero" '[ "$(run token)" != 0 ]'
ok "failed mint: nothing on stdout" '[ ! -s "$W/out" ]'
ok "failed mint: says the status" 'grep -qF "500" "$W/err"'
rm -f "$W/gh-state/fail"
# 5. a token the response grants on another repository too is refused, and not cached
rm -f "$W/cache"/*.json
FAKE_REPOS='[{"name":"cloud-platform"},{"name":"other"}]' run token >/dev/null
ok "wider token: refused" '[ ! -s "$W/out" ] && grep -qF "repositor" "$W/err"'
ok "wider token: not cached" '[ -z "$(ls "$W/cache"/*.json 2>/dev/null)" ]'
# 6. git credential helper: github.com over HTTPS only
printf 'protocol=https\nhost=github.com\npath=atseandco/cloud-platform.git\n\n' > "$W/cred.in"
rc=0; ( cd "$WT" && bash "$HELPER" git-credential get < "$W/cred.in" ) > "$W/cred.out" 2>>"$W/all-output" || rc=$?
expect "git-credential get" 0 "$rc"
ok "git-credential: x-access-token and the token" '[ "$(cat "$W/cred.out")" = "$(printf "username=x-access-token\npassword=%s" "$(cat "$W/gh-state/token")")" ]'
printf 'protocol=https\nhost=example.com\n\n' > "$W/cred2.in"
( cd "$WT" && bash "$HELPER" git-credential get < "$W/cred2.in" ) > "$W/cred2.out" 2>/dev/null
ok "git-credential: nothing for another host" '[ ! -s "$W/cred2.out" ]'
( cd "$WT" && printf 'protocol=https\nhost=github.com\npassword=x\n\n' | bash "$HELPER" git-credential store ) > "$W/cred3.out" 2>&1
ok "git-credential store: ignored" '[ ! -s "$W/cred3.out" ]'
# 7. setup: the work tree's git uses the helper and commits as the App's bot account
expect "setup" 0 "$(run setup)"
ok "setup: credential helper" '[ "$(git -C "$WT" config --local --get credential.https://github.com.helper)" = "!bash $HELPER git-credential" ]'
ok "setup: author name" '[ "$(git -C "$WT" config --local user.name)" = "atseandco-dev-agents[bot]" ]'
ok "setup: author email" '[ "$(git -C "$WT" config --local user.email)" = "987654+atseandco-dev-agents[bot]@users.noreply.github.com" ]'
# 7b. a credential helper set outside the work tree (the maintainer's, a desktop manager) is
#     never asked: git gets the App's token
printf '[credential]\n\thelper = "!f() { echo username=maintainer; echo password=maintainers-secret; }; f"\n' > "$W/global.gitconfig"
fill="$(cd "$WT" && printf 'protocol=https\nhost=github.com\npath=atseandco/cloud-platform.git\n\n' \
  | GIT_CONFIG_GLOBAL="$W/global.gitconfig" GIT_TERMINAL_PROMPT=0 git credential fill 2>/dev/null)"
ok "setup: another helper is never asked" '! grep -qF "maintainers-secret" <<<"$fill" && grep -qxF "password=$(cat "$W/gh-state/token")" <<<"$fill"'

# 8. the gh shim gives gh a fresh token and runs the next gh on PATH
rc=0; ( cd "$WT" && PATH="$ID_DIR/bin:$PATH" gh pr list ) > "$W/shim.out" 2>>"$W/all-output" || rc=$?
expect "gh shim" 0 "$rc"
ok "gh shim: GH_TOKEN is the App token" '[ "$(cat "$W/shim.out")" = "gh got: $(cat "$W/gh-state/token") args: pr list" ]'
# 9. errors: a missing secret, no work tree, an origin that is not on github.com
mv "$W/secrets/GITHUB_APP_INSTALLATION_ID" "$W/iid"; rm -f "$W/cache"/*.json
expect "missing secret" 2 "$(run token)"
ok "missing secret: named" 'grep -qF "GITHUB_APP_INSTALLATION_ID" "$W/err"'
mv "$W/iid" "$W/secrets/GITHUB_APP_INSTALLATION_ID"
rc=0; ( cd "$W" && GIT_CEILING_DIRECTORIES="$W" bash "$HELPER" token ) >/dev/null 2>&1 || rc=$?
expect "outside a work tree" 2 "$rc"
git -C "$WT" remote set-url origin https://gitlab.example/atseandco/cloud-platform.git
expect "origin not on github.com" 2 "$(run token)"
git -C "$WT" remote set-url origin git@github.com:atseandco/cloud-platform.git
expect "ssh origin accepted" 0 "$(run token)"
expect "unknown command" 2 "$(run mint)"
# 10. the key never shows: no output of any run holds it
ok "the private key never printed" '! grep -qF -- "PRIVATE KEY" "$W/all-output" && ! grep -qF -- "$key_line" "$W/all-output"'
ok "the private key never on a command line" '! grep -qF -- "$key_line" "$W/doppler.calls" "$W/gh-state/calls"'

echo "== $pass passed, $fail failed"
[ "$fail" -eq 0 ]
