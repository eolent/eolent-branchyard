#!/usr/bin/env bash
# Raises this application to the newest Eolent release, in every place that names the version at once:
# EolentVersion in Directory.Packages.props, the @eolent/* packages in web/package.json, .mcp.json and eolent.json;
# then the lock files (dotnet restore --force-evaluate, npm install --package-lock-only).
#
#   build/eolent-update.sh            # the newest release on nuget.org (prereleases included: Eolent is in alpha)
#   build/eolent-update.sh <version>  # a given one
#
# Prints "current=<v>" and "target=<v>" (and appends them to $GITHUB_OUTPUT when set). Changes nothing when the
# target is not newer, or when the npm side of the release is not published yet (the next run tries again).
set -euo pipefail
cd "$(dirname "$0")/.."

current=$(sed -nE 's#.*<EolentVersion>([^<]+)</EolentVersion>.*#\1#p' Directory.Packages.props)
target=${1:-$(curl -fsS https://api.nuget.org/v3-flatcontainer/eolent.kernel/index.json | jq -r '.versions[-1]')}
out() { echo "$1=$2"; [ -z "${GITHUB_OUTPUT:-}" ] || echo "$1=$2" >> "$GITHUB_OUTPUT"; }
[[ $target =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.]+)?$ ]] || { echo "ERROR: '$target' is not a version." >&2; exit 1; }
out current "$current"
out target "$target"

# Semver order, in two steps so that it does not depend on how a platform's sort -V treats suffixes: the base versions
# first; with equal bases, a final release is newer than any of its prereleases (0.2.0-alpha.9 < 0.2.0), and two
# prereleases compare by their tags (alpha.9 < alpha.10 < beta.1).
newer() { # newer <a> <b>: true when b is newer than a
  local a=$1 b=$2 ab=${1%%-*} bb=${2%%-*} ap= bp=
  [[ $a == *-* ]] && ap=${a#*-}
  [[ $b == *-* ]] && bp=${b#*-}
  if [ "$ab" != "$bb" ]; then [ "$(printf '%s\n%s\n' "$ab" "$bb" | sort -V | tail -1)" = "$bb" ]; return; fi
  [ "$ap" != "$bp" ] || return 1
  [ -n "$ap" ] || return 1
  [ -n "$bp" ] || return 0
  [ "$(printf '%s\n%s\n' "$ap" "$bp" | sort -V | tail -1)" = "$bp" ]
}
if ! newer "$current" "$target"; then
  echo "Eolent $current is current; nothing to do."; out changed false; exit 0
fi
# One version for all of Eolent (hub ADR 0024): the web kit of the same release must exist too.
for pkg in $(jq -r '.dependencies + .devDependencies | keys[] | select(startswith("@eolent/"))' web/package.json); do
  if ! npm view "$pkg@$target" version >/dev/null 2>&1; then
    echo "$pkg $target is not on npm yet; trying again next time."; out changed false; exit 0
  fi
done

echo "Raising Eolent $current -> $target."
esc=${current//./\\.}
sed -i.bak "s/<EolentVersion>$esc</<EolentVersion>$target</" Directory.Packages.props
sed -i.bak -E "s/(\"@eolent\/[a-z-]+\": \")$esc\"/\1$target\"/" web/package.json
sed -i.bak "s/Eolent\.Cli@$esc\"/Eolent.Cli@$target\"/" .mcp.json
sed -i.bak -E "s/(\"eolentVersion\": \")$esc\"/\1$target\"/" eolent.json
rm -f Directory.Packages.props.bak web/package.json.bak .mcp.json.bak eolent.json.bak
# Each place, read back exactly: every one must name the target now.
check() { [ "$2" = "$target" ] || { echo "ERROR: $1 is '$2' after the edit, not $target." >&2; exit 1; }; }
check EolentVersion "$(sed -nE 's#.*<EolentVersion>([^<]+)</EolentVersion>.*#\1#p' Directory.Packages.props)"
for pkg in $(jq -r '.dependencies + .devDependencies | keys[] | select(startswith("@eolent/"))' web/package.json); do
  check "$pkg in web/package.json" "$(jq -r --arg p "$pkg" '(.dependencies + .devDependencies)[$p]' web/package.json)"
done
check ".mcp.json" "$(grep -oE 'Eolent\.Cli@[^"]+' .mcp.json | sed 's/^Eolent\.Cli@//')"
check "eolentVersion in eolent.json" "$(jq -r .eolentVersion eolent.json)"

dotnet restore --force-evaluate -v q
(cd web && npm install --package-lock-only --no-audit --no-fund >/dev/null)
out changed true
