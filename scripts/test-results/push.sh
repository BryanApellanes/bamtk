#!/usr/bin/env bash
# Commits a result folder to the test-results repo (bamtk#306), or checks whether one is already there.
#   push.sh exists <repo-folder> <commit>          exit 0 when <repo-folder>/<commit>/ is recorded, 1 when not
#   push.sh push <src> <repo-folder> <commit>      copies <src>/* to <repo-folder>/<commit>/ and pushes
# TEST_RESULTS_URL is the repo (default git@github.com:BryanApellanes/test-results.git) and TEST_RESULTS_BRANCH its
# branch (default main). A rejected push is retried twice on a fresh clone of the new tip, TEST_RESULTS_RETRY_DELAY
# (default 5) seconds apart, then twice that. Over ssh it uses only TEST_RESULTS_KEY (a write deploy key on the publish account) and the
# pinned GitHub host keys below, never the account's own ssh config or agent. A commit already recorded is left alone,
# so a nightly re-run of the same commit changes nothing.
set -euo pipefail
# The account's own git config (url rewrites, credential helpers) must not steer the clone or the push.
export GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null
url="${TEST_RESULTS_URL:-git@github.com:BryanApellanes/test-results.git}"
branch="${TEST_RESULTS_BRANCH:-main}"
work=$(mktemp -d); trap 'rm -rf "$work"' EXIT
if [[ "$url" == git@* || "$url" == ssh://* ]]; then
    key="${TEST_RESULTS_KEY:?TEST_RESULTS_KEY must name the deploy key file}"
    [ -r "$key" ] || { echo "can't read the deploy key $key" >&2; exit 1; }
    # From `gh api meta` (2026-12-23).
    cat >"$work/known_hosts" <<'KEYS'
github.com ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl
github.com ecdsa-sha2-nistp256 AAAAE2VjZHNhLXNoYTItbmlzdHAyNTYAAAAIbmlzdHAyNTYAAABBBEmKSENjQEezOmxkZMy7opKgwFB9nkt5YRrYMjNuG5N87uRgg6CLrbo5wAdT/y6v0mKV0U2w0WZ2YB/++Tpockg=
KEYS
    export GIT_SSH_COMMAND="ssh -F /dev/null -i '$key' -o IdentitiesOnly=yes -o IdentityAgent=none -o StrictHostKeyChecking=yes -o UserKnownHostsFile='$work/known_hosts' -o GlobalKnownHostsFile=/dev/null"
fi
valid() { [[ "$1" =~ ^[A-Za-z0-9_][A-Za-z0-9._-]*$ ]]; }   # no leading . or -, so no .git, .. or option
clone() { git clone -q --depth 1 --branch "$branch" --filter=blob:none --no-checkout "$url" "$work/r"; }
verb="${1:-}"; shift || true
case "$verb" in
    exists)
        folder="${1:?}"; commit="${2:?}"; valid "$folder" && valid "$commit" || { echo "bad folder or commit" >&2; exit 2; }
        clone
        [ -n "$(git -C "$work/r" ls-tree HEAD "$folder/$commit/")" ] ;;
    push)
        src="${1:?}"; folder="${2:?}"; commit="${3:?}"; valid "$folder" && valid "$commit" || { echo "bad folder or commit" >&2; exit 2; }
        [ -d "$src" ] && [ -n "$(ls -A "$src")" ] || { echo "nothing to record in $src" >&2; exit 1; }
        for attempt in 1 2 3; do
            rm -rf "$work/r"; clone
            git -C "$work/r" sparse-checkout set --no-cone "/$folder/$commit/"
            git -C "$work/r" checkout -q "$branch"
            if [ -n "$(git -C "$work/r" ls-tree HEAD "$folder/$commit/")" ]; then echo "$folder/$commit already recorded"; exit 0; fi
            mkdir -p "$work/r/$folder/$commit"
            cp -R "$src"/. "$work/r/$folder/$commit/"
            git -C "$work/r" add --sparse -- "$folder/$commit"
            git -C "$work/r" -c user.name="bamtk test-results" -c user.email="test-results@users.noreply.github.com" \
                commit -q -m "$folder $commit"
            if git -C "$work/r" push -q origin "HEAD:$branch"; then echo "recorded $folder/$commit"; exit 0; fi
            echo "push rejected (attempt $attempt of 3)" >&2
            [ "$attempt" = 3 ] || sleep $((attempt * ${TEST_RESULTS_RETRY_DELAY:-5}))
        done
        echo "could not push $folder/$commit" >&2; exit 1 ;;
    *) echo "usage: push.sh exists <repo-folder> <commit> | push <src> <repo-folder> <commit>" >&2; exit 2 ;;
esac
