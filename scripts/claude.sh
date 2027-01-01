#!/usr/bin/env bash
# Runs Claude Code on this repo with Opus 5.6. The project's context comes along by itself: CLAUDE.md pulls in AGENTS.md and docs/handoff.md.
#   scripts/claude.sh "task"                  one task without questions, prints the answer (what Hermes uses)
#   scripts/claude.sh --continue "more"       goes on with the last conversation in this repo
#   scripts/claude.sh --resume ID "more"      goes on with that one
#   scripts/claude.sh --push "task"           may also push to main, which makes a pre-release (without it: commits only)
#   scripts/claude.sh --json "task"           answer as JSON, with the session's id
#   scripts/claude.sh                         a normal conversation in this terminal
#   scripts/claude.sh --check                 is everything here?
# CLAUDE_MODEL picks another model. Another folder Claude may read, such as an unpacked report: CLAUDE_DIR=/path
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."
model=${CLAUDE_MODEL:-claude-opus-5-6}
needs=2.1.354 # first Claude Code with Opus 5.6

die() { echo "error: $*" >&2; exit 1; }
args=() push='' check=''
while [[ $# -gt 0 ]]; do
  case $1 in
    -h|--help) sed -n '2,10p' "$0" | sed 's/^# \?//'; exit 0;;
    --continue) args+=(--continue);;
    --resume) [[ $# -ge 2 ]] || die "--resume needs a session id"; args+=(--resume "$2"); shift;;
    --push) push=1;;
    --json) args+=(--output-format json);;
    --check) check=1;;
    --) shift; break;;
    -*) die "unknown option $1 (see --help)";;
    *) break;;
  esac
  shift
done

command -v claude >/dev/null || die "Claude Code isn't installed: https://code.claude.com/docs/en/setup"
version=$(claude --version | awk '{ print $1 }')
[[ $(printf '%s\n' "$needs" "$version" | sort -V | head -1) == "$needs" ]] || die "Claude Code $version is too old for Opus 5.6, it needs $needs: claude update"
if [[ $check ]]; then
  echo "Claude Code $version, model $model"
  for f in CLAUDE.md AGENTS.md docs/handoff.md TASKS.md TESTING.md; do [[ -f $f ]] && echo "ok       $f" || echo "MISSING  $f"; done
  command -v dotnet >/dev/null && echo "ok       .NET SDKs: $(dotnet --list-sdks | awk '{ printf "%s ", $1 }')" || echo "MISSING  dotnet"
  command -v python3 >/dev/null && echo "ok       python3" || echo "MISSING  python3"
  exit
fi
[[ -n ${CLAUDE_DIR:-} ]] && args+=(--add-dir "$CLAUDE_DIR")
if [[ $# -eq 0 ]]; then exec claude --model "$model" "${args[@]}"; fi

# Nobody is there to answer a permission question, so what the work needs is allowed here, and all else is refused.
allowed=(Read Edit Write Glob Grep WebFetch WebSearch
  "Bash(dotnet *)" "Bash(python3 scripts/bsp.py *)" "Bash(scripts/check.sh)" "Bash(scripts/replay.sh *)" "Bash(scripts/test-plugin.sh *)"
  "Bash(git status *)" "Bash(git diff *)" "Bash(git log *)" "Bash(git show *)" "Bash(git add *)" "Bash(git commit *)"
  "Bash(ls *)" "Bash(grep *)" "Bash(wc *)")
note="You were started without a person at the keyboard: don't wait for an answer. If something can only be decided by the owner, do the rest and put the question at the end."
if [[ $push ]]; then
  allowed+=("Bash(git pull --rebase)" "Bash(git push)" "Bash(git push origin main)" "Bash(gh run list *)" "Bash(gh run view *)" "Bash(gh release view *)")
  note+=" You may push to main after scripts/check.sh passes."
else
  note+=" Commit on the current branch, but don't push; say which commits are waiting."
fi
exec claude -p "$*" --model "$model" --permission-mode acceptEdits --allowedTools "${allowed[@]}" --append-system-prompt "$note" "${args[@]}" </dev/null
