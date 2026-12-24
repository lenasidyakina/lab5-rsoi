#!/usr/bin/env bash
# Runs the course Postman collection: ./scripts/test-script.sh [variant] [environment file]
set -e

path=$(dirname "$0")
variant=${1:-v2}
environment=${2:-$path/environment.json}

# The collection in <variant>/postman stays as in the template. Its token request is not standard OAuth2:
# the provider expects client_id / client_secret, and Keycloak has its own token path.
collection=".collection.tmp.json"
trap 'rm -f "$collection"' EXIT
node - "$variant/postman/collection.json" "$collection" <<'JS'
const fs = require('fs');
const [, , source, target] = process.argv;
const collection = JSON.parse(fs.readFileSync(source, 'utf8'));

const all = items => items.flatMap(i => (i.item ? all(i.item) : [i]));
const token = all(collection.item).find(i => i.name === '[auth] Get Token').request;
const names = { clientId: 'client_id', clientSecret: 'client_secret' };
token.body.urlencoded.forEach(p => { p.key = names[p.key] ?? p.key; });
token.url = '{{identityProviderUrl}}/protocol/openid-connect/token';

fs.writeFileSync(target, JSON.stringify(collection));
JS

newman run --delay-request=100 --environment "$environment" "$collection"
