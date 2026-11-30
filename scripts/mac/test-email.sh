#!/usr/bin/env zsh
# Envía un código de muestra con el remitente configurado en .env.mac.local.
# Uso: scripts/mac/test-email.sh destinatario@dominio
set -e
ROOT="${0:A:h}/../.."
cd "$ROOT"
export PATH="$HOME/.dotnet:$HOME/.dotnet/tools:$PATH"
export DOTNET_ROOT="$HOME/.dotnet"
if [[ -z "$1" ]]; then
  echo "Uso: scripts/mac/test-email.sh destinatario@dominio" >&2
  exit 2
fi
[[ -f .env.mac.local ]] && source .env.mac.local
exec dotnet run --project src/Univalle.Emergencias.Api --launch-profile http -- --send-test-email "$1"
