#!/usr/bin/env bash
# Hands the host's GitHub CLI login to the dev container. Runs inside the container on every start
# (postStartCommand in devcontainer.json); invoked through bash because a Windows checkout does not
# keep the executable bit.
#
# Before every start, initializeCommand runs `gh auth token` on the host and writes the token to
# .devcontainer/.gh-token (git-ignored). This script:
#   1. installs /etc/profile.d/github-token.sh, which exports GITHUB_TOKEN and
#      GITHUB_PERSONAL_ACCESS_TOKEN (GitHub MCP server) from the container's gh login, so clients
#      other than gh get the token too. It reads `gh auth token` in every new shell, so a later
#      `gh auth login` inside the container is picked up as well. VS Code reads its environment
#      from a login shell, which is why devcontainer.json sets "waitFor": "postStartCommand".
#   2. signs the container's gh in with the host token, then deletes the handoff file.
# When the host has no gh login the file is empty: the container still starts, and you can run
# `gh auth login` inside it.
#
# The container shares the host's token: do not run a plain `gh auth logout` in it. Since gh 2.106
# logout revokes the token on GitHub, which signs the host out too; use `gh auth logout --no-revoke`.
set -euo pipefail

devcontainer_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
token_file="$devcontainer_dir/.gh-token"
trap 'rm -f -- "$token_file"' EXIT

profile_script=/etc/profile.d/github-token.sh
sudo tee "$profile_script" >/dev/null <<'EOF'
# Installed by .devcontainer/github-auth.sh: exposes the GitHub CLI login to other clients.
if command -v gh >/dev/null 2>&1; then
  _gh_token="$(env -u GH_TOKEN -u GITHUB_TOKEN gh auth token 2>/dev/null)" || _gh_token=""
  if [ -n "$_gh_token" ]; then
    export GITHUB_TOKEN="$_gh_token"
    export GITHUB_PERSONAL_ACCESS_TOKEN="$_gh_token"
  fi
  unset _gh_token
fi
EOF
# Interactive non-login bash shells read /etc/bash.bashrc, not /etc/profile.d.
grep -qsF "$profile_script" /etc/bash.bashrc \
  || echo "[ -r $profile_script ] && . $profile_script" | sudo tee -a /etc/bash.bashrc >/dev/null

token=""
[ -f "$token_file" ] && token="$(tr -d '\r\n' < "$token_file")"
if [ -z "$token" ]; then
  echo "github-auth: no GitHub token from the host (is gh installed and logged in there?)." >&2
  echo "github-auth: sign in inside the container with: env -u GITHUB_TOKEN gh auth login" >&2
  exit 0
fi

printf '%s\n' "$token" \
  | env -u GH_TOKEN -u GITHUB_TOKEN gh auth login --hostname github.com --with-token
echo "github-auth: signed in to GitHub CLI with the host's token."
