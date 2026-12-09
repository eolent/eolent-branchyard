#!/usr/bin/env bash
# Deploys infra/bicep/main.bicep into a resource group.
#
#   10-deploy.sh <resource-group> <parameters-file> [--what-if]
#
# The resource group is created in AZURE_LOCATION (default germanywestcentral) if it does not exist. With --what-if
# nothing is changed; Azure only reports what would be. You must be signed in (`az login`) with a role that can
# create resources in the subscription you selected (`az account set`).
set -euo pipefail

if [ "$#" -lt 2 ] || [ "$#" -gt 3 ]; then
  sed -n "2,8p" "$0" | sed 's/^# \{0,1\}//'
  exit 2
fi

group="$1"
params="$2"
mode="${3:-}"
location="${AZURE_LOCATION:-germanywestcentral}"
here="$(cd "$(dirname "$0")" && pwd)"
template="$here/../bicep/main.bicep"

[ -f "$params" ] || { echo "Parameters file not found: $params" >&2; exit 1; }
az account show --query '{subscription:name, user:user.name}' -o tsv >/dev/null \
  || { echo "Not signed in: run 'az login' first." >&2; exit 1; }
echo "Subscription: $(az account show --query name -o tsv)"

if [ "$(az group exists --name "$group")" != "true" ]; then
  if [ "$mode" = "--what-if" ]; then
    echo "Resource group $group does not exist yet; it would be created in $location."
  else
    az group create --name "$group" --location "$location" -o none
    echo "Created resource group $group in $location."
  fi
fi

if [ "$mode" = "--what-if" ]; then
  if [ "$(az group exists --name "$group")" = "true" ]; then
    az deployment group what-if --resource-group "$group" --template-file "$template" --parameters "$params"
  fi
  exit 0
elif [ -n "$mode" ]; then
  echo "Unknown option: $mode" >&2
  exit 2
fi

az deployment group create --resource-group "$group" --template-file "$template" --parameters "$params" \
  --query 'properties.outputs' -o jsonc
