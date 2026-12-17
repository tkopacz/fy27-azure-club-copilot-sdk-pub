#!/usr/bin/env bash
# Punkt wejścia workera: klonuje lokalne repo demonstracyjne (bundle w /seed), tworzy gałąź zadania
# i uruchamia runtime Copilot jako serwer TCP. Żadnego dostępu do GitHuba w trybie pushu.
set -euo pipefail

: "${USLUGA:?brak USLUGA}"
: "${ZADANIE_ID:?brak ZADANIE_ID}"
: "${COPILOT_CONNECTION_TOKEN:?brak COPILOT_CONNECTION_TOKEN}"

BUNDLE="${SEED_BUNDLE:-/seed/repo.bundle}"
REPO_DIR="${REPO_DIR:-/work/repo}"
BRANCH="fabryka/${USLUGA}-${ZADANIE_ID}"

if [ ! -d "${REPO_DIR}/.git" ]; then
  git clone --quiet "${BUNDLE}" "${REPO_DIR}"
fi

cd "${REPO_DIR}"
git config user.name "Fabryka poprawek"
git config user.email "fabryka@contoso.example"
git config core.autocrlf false
git checkout --quiet -b "${BRANCH}"
git remote remove origin 2>/dev/null || true

# Token GitHub (COPILOT_SDK_AUTH_TOKEN) i token połączenia (COPILOT_CONNECTION_TOKEN) pochodzą wyłącznie
# ze środowiska kontenera; skrypt ich nie zapisuje ani nie wypisuje. Te same flagi i zmienną stosuje SDK,
# gdy samo uruchamia runtime (--auth-token-env COPILOT_SDK_AUTH_TOKEN --no-auto-login).
echo "worker gotowy: usluga=${USLUGA} galaz=${BRANCH} port=${PORT_RUNTIME:-4321}"

exec copilot-runtime --headless --no-auto-update --no-auto-login \
  --auth-token-env COPILOT_SDK_AUTH_TOKEN \
  --host 0.0.0.0 --port "${PORT_RUNTIME:-4321}" --log-level info
