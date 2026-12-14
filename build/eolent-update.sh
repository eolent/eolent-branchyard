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

newest=$(printf '%s\n%s\n' "$current" "$target" | sort -V | tail -1)
if [ "$target" = "$current" ] || [ "$newest" != "$target" ]; then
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
sed -i.bak "s/Eolent\.Cli@$esc/Eolent.Cli@$target/" .mcp.json
sed -i.bak -E "s/(\"eolentVersion\": \")$esc\"/\1$target\"/" eolent.json
rm -f Directory.Packages.props.bak web/package.json.bak .mcp.json.bak eolent.json.bak
for f in Directory.Packages.props web/package.json .mcp.json eolent.json; do
  grep -q -- "$target" "$f" || { echo "ERROR: $f does not name $target after the edit." >&2; exit 1; }
  ! grep -q -- "$current" "$f" || { echo "ERROR: $f still names $current." >&2; exit 1; }
done

dotnet restore --force-evaluate -v q
(cd web && npm install --package-lock-only --no-audit --no-fund >/dev/null)
out changed true
