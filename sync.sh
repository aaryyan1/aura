#!/bin/bash
# Keeps the Mac and Windows copies of Aura in step through GitHub. On Windows it runs in Git Bash (sync.cmd does that).
#   sync.sh start            get the latest, and list changes from the other computer not handled here yet
#   sync.sh save "message"   commit everything, get the latest, push (writes a handoff note if there isn't one)
#   sync.sh pending          only list the notes not handled here yet
#   sync.sh done <note>      mark a note from the other computer as handled here
set -uo pipefail
cd "$(dirname "$0")" || exit 1

case "${AURA_PLATFORM:-$(uname -s)}" in
  mac|Darwin) ME=mac; OTHER=windows ;;
  windows|MINGW*|MSYS*|CYGWIN*) ME=windows; OTHER=mac ;;
  *) echo "sync: unknown system. Set AURA_PLATFORM to mac or windows."; exit 1 ;;
esac
DONE="handoff/done-on-$ME.txt"
STAMP="????-??-??-??????"   # notes are handoff/YYYY-MM-DD-HHMMSS-<mac|windows>-<title>.md

has_remote() { git remote get-url origin >/dev/null 2>&1; }
remote_has_main() { git rev-parse -q --verify refs/remotes/origin/main >/dev/null; }

need_main() {
  local b; b=$(git symbolic-ref --short -q HEAD)
  [ "$b" = main ] || { echo "sync: you are on '${b:-no branch}', not main. Nothing was synced."; return 1; }
}

pending() {
  local found=0 f n
  for f in handoff/$STAMP-"$OTHER"-*.md; do
    [ -e "$f" ] || continue
    n=$(basename "$f")
    if [ -f "$DONE" ] && tr -d '\r' < "$DONE" | grep -qxF "$n"; then continue; fi
    [ $found = 0 ] && echo "Changes from $OTHER not handled on $ME yet (oldest first):"
    found=1
    echo "  - handoff/$n: $(head -1 "$f" | tr -d '\r' | sed 's/^# *//')"
  done
  [ $found = 1 ] || echo "No changes from $OTHER waiting for $ME."
}

start() {
  echo "Aura sync: this is the $ME computer. Its app is in $ME/; the other app is in $OTHER/."
  # Never stop to ask for a login while a session is opening.
  export GIT_TERMINAL_PROMPT=0 GCM_INTERACTIVE=never
  if ! has_remote; then
    echo "GitHub is not connected yet, so nothing was pulled."
  elif need_main; then
    if ! git fetch -q origin 2>/dev/null; then
      echo "Could not reach GitHub (offline or not signed in). Working from the local copy, which may be old."
    elif remote_has_main; then
      if git merge --ff-only -q origin/main >/dev/null 2>&1; then
        echo "Up to date with GitHub."
      else
        echo "WARNING: could not update by itself, because of unsaved or unpushed work here. Run: bash sync.sh save \"message\""
      fi
    fi
  fi
  [ -z "$(git status --porcelain)" ] || echo "There are unsaved changes here from earlier."
  pending
}

# Refuse to upload things that should not be on GitHub.
check_staged() {
  local bad=0 f size
  while IFS= read -r -d '' f; do
    case "$(basename "$f" | tr '[:upper:]' '[:lower:]')" in
      .env|.env.*|*.pem|*.pfx|*.p12|id_rsa*|id_ed25519*|*credentials*.json)
        echo "sync: '$f' looks like a secret."; bad=1 ;;
    esac
    size=$(git cat-file -s ":$f" 2>/dev/null || echo 0)
    [ "$size" -le 95000000 ] || { echo "sync: '$f' is over 95 MB, and GitHub refuses files over 100 MB."; bad=1; }
  done < <(git diff --cached --name-only --diff-filter=ACMR -z)
  [ $bad = 0 ] || { git reset -q; echo "Nothing was committed. Add those files to .gitignore, or remove them."; return 1; }
}

save() {
  local msg="${1:-}" note slug
  [ -n "$msg" ] || { echo 'Usage: sync.sh save "what changed"'; return 1; }
  need_main || return 1
  if [ -d "$(git rev-parse --git-path rebase-merge)" ] || [ -f "$(git rev-parse --git-path MERGE_HEAD)" ]; then
    echo "sync: a merge is half finished. Finish it first."; return 1
  fi
  [ -n "$(git config user.name)" ] && [ -n "$(git config user.email)" ] || {
    echo "sync: git does not know who you are in this repo. Set user.name and user.email first."; return 1; }

  git add -A || return 1
  check_staged || return 1
  # App changes always travel with a note, so the other computer knows what happened.
  if ! git diff --cached --quiet -- "$ME" docs &&
     [ -z "$(git diff --cached --name-only --diff-filter=A -- "handoff/$STAMP-$ME-*.md")" ]; then
    slug=$(printf %s "$msg" | head -1 | tr '[:upper:]' '[:lower:]' | LC_ALL=C sed 's/[^a-z0-9][^a-z0-9]*/-/g; s/^-//' | cut -c1-40 | sed 's/-$//')
    note="handoff/$(date +%Y-%m-%d-%H%M%S)-$ME-${slug:-update}.md"
    { echo "# $msg"; echo
      echo "Written by sync.sh, because no note was written by hand. Read the diff of the commit that added this file for the details."; echo
      echo "## Files changed"; echo
      git -c core.quotepath=off diff --cached --name-status -- "$ME" docs | head -60 | sed 's/^/    /'
    } > "$note"
    git add "$note"
    echo "Wrote $note"
  fi
  if git diff --cached --quiet; then echo "No new changes to commit."
  else git commit -q -m "$msg" || return 1; echo "Committed: $msg"; fi

  has_remote || { echo "GitHub is not connected yet, so this is saved only on this computer."; return 0; }
  local try
  for try in 1 2; do
    git fetch -q origin || { echo "sync: could not reach GitHub. Your work is committed here, not pushed. Run save again later."; return 1; }
    if remote_has_main && ! git rebase -q origin/main >/dev/null 2>&1; then
      echo "sync: both computers changed the same lines:"
      git diff --name-only --diff-filter=U | sed 's/^/  /'
      git rebase --abort
      echo "Your work is committed here, not pushed. Run 'git rebase origin/main', settle those files keeping both sides' intent, then save again."
      return 1
    fi
    if git push -q -u origin main; then echo "Pushed to GitHub."; return 0; fi
  done
  echo "sync: the push failed. Your work is committed here, not pushed."; return 1
}

mark_done() {
  local n; n=$(basename "${1:-}")
  case "$n" in $STAMP-"$OTHER"-*.md) ;; *) echo "Usage: sync.sh done <note from $OTHER>"; return 1 ;; esac
  [ -f "handoff/$n" ] || { echo "sync: no such note: handoff/$n"; return 1; }
  if [ -f "$DONE" ] && tr -d '\r' < "$DONE" | grep -qxF "$n"; then echo "Already marked."; return 0; fi
  echo "$n" >> "$DONE"; echo "Marked as handled on $ME: $n"
}

# In braces so bash has read it all before a pull can replace this file.
{
case "${1:-}" in
  start) start ;;
  save) shift; save "$*" ;;
  pending) pending ;;
  done) mark_done "${2:-}" ;;
  *) sed -n '2,6p' "$0" | sed 's/^# \{0,1\}//'; exit 1 ;;
esac
exit
}
