#!/usr/bin/env bash
# Runs the deterministic test partitions one at a time, under a lock shared by every checkout on this computer.
#
#   tools/run-tests.sh all                  every partition: required at phase close and before a release
#   tools/run-tests.sh changed [<commit>]   only what the edits since <commit> (default HEAD) can affect; development only
#   tools/run-tests.sh <partition>...       guards domain application infrastructure documents ui
#   tools/run-tests.sh --dry-run ...        print the selection and stop
#
# Builds the solution once, then tests without rebuilding. See docs/architecture/testing-and-performance.md.
set -euo pipefail
cd "$(dirname "$0")/.."

lock_file="/tmp/carowinds-passdown-tests-$(id -u).lock"
lock_wait_seconds="${CAROWINDS_TEST_LOCK_WAIT:-1800}"

ui_alone="OperationsCalendarViewTests Phase15ERealWindowLayoutTests RealWindowStartupTimingTests SpellCheckNavigationLifecycleTests Phase21DMathEditorWindowTests Phase33PreviewWindowTests"

# Which partitions a changed file can affect. The first match wins and an unknown path selects everything.
# TestRunnerSelectionTests checks the src lines against the real project references.
partitions_for() {
  case "$1" in
    src/Carowinds.Passdown.Domain/*)         echo "domain application infrastructure documents ui" ;;
    src/Carowinds.Passdown.Application/*)    echo "application infrastructure documents ui" ;;
    src/Carowinds.Passdown.Infrastructure/*) echo "infrastructure ui" ;;
    src/Carowinds.Passdown.Documents/*)      echo "infrastructure documents ui" ;;
    src/Carowinds.Passdown.Desktop/*)        echo "infrastructure ui" ;;
    src/Carowinds.Passdown.Updater/*)        echo "infrastructure ui" ;;
    tests/Carowinds.Passdown.Domain.Tests/*)         echo "guards domain" ;;
    tests/Carowinds.Passdown.Application.Tests/*)    echo "guards application" ;;
    tests/Carowinds.Passdown.Infrastructure.Tests/*) echo "infrastructure" ;;
    tests/Carowinds.Passdown.Documents.Tests/*)      echo "guards documents" ;;
    tests/Carowinds.Passdown.Ui.Tests/*)             echo "guards ui" ;;
    tools/*|packaging/*)                     echo "infrastructure ui" ;;
    docs/*.md|.claude/*.md|CLAUDE.md|AGENT_BUILD_SPEC.md) echo "guards" ;;
    *)                                       echo "guards domain application infrastructure documents ui" ;;
  esac
}

changed_files() {
  # Both sides of a rename, staged and unstaged edits, and new files; paths relative to this directory,
  # with anything outside it kept as ../ so that it selects everything.
  git rev-parse --verify --quiet "$1^{commit}" >/dev/null || { echo "run-tests: unknown commit '$1'" >&2; return 2; }
  local prefix; prefix="$(git rev-parse --show-prefix)"
  { git -c core.quotePath=false diff --name-only --no-renames "$1" --
    git -c core.quotePath=false ls-files --others --exclude-standard --full-name -- ':/'
  } | awk -v p="$prefix" '{ if (index($0, p) == 1) print substr($0, length(p) + 1); else print "../" $0 }' | sort -u
}

dry_run=no
if [ "${1:-}" = "--dry-run" ]; then dry_run=yes; shift; fi
[ $# -gt 0 ] || { sed -n '2,10p' "$0"; exit 2; }

partial=yes
case "$1" in
  all) wanted="domain application infrastructure documents ui"; partial=no ;;
  changed)
    files="$(changed_files "${2:-HEAD}")"
    if [ -z "$files" ]; then echo "run-tests: nothing changed since ${2:-HEAD}; for committed work pass its base commit"; exit 0; fi
    wanted="$(while IFS= read -r f; do partitions_for "$f"; done <<< "$files")" ;;
  *) wanted="$*" ;;
esac

selected=""
for p in guards domain application infrastructure documents ui; do
  case " $(echo $wanted) " in *" $p "*) selected="$selected $p" ;; esac
done
# The guards are part of the infrastructure partition.
case "$selected" in *" infrastructure"*) selected="${selected/ guards/}" ;; esac
for p in $wanted; do
  case " guards domain application infrastructure documents ui " in *" $p "*) ;; *) echo "run-tests: unknown partition '$p'" >&2; exit 2 ;; esac
done

if [ -z "${CAROWINDS_TEST_LOCK_HELD:-}" ]; then
  echo "run-tests: selected$selected"
  if [ "$partial" = yes ]; then echo "run-tests: PARTIAL run; phase close and releases need 'all'"; fi
fi
if [ "$dry_run" = yes ]; then exit 0; fi

# The system releases this lock when the holder ends, however it ends, so it can never go stale.
if [ "${CAROWINDS_TEST_LOCK_HELD:-}" != "$lock_file" ]; then
  export CAROWINDS_TEST_LOCK_HELD="$lock_file"
  echo "run-tests: waiting for any other test run on this computer (up to ${lock_wait_seconds}s)"
  if command -v lockf >/dev/null; then exec lockf -k -t "$lock_wait_seconds" "$lock_file" "$BASH" "tools/run-tests.sh" "$@"
  elif command -v flock >/dev/null; then exec flock -w "$lock_wait_seconds" "$lock_file" "$BASH" "tools/run-tests.sh" "$@"
  else echo "run-tests: needs lockf (macOS) or flock (Linux)" >&2; exit 2; fi
fi

failed=""
run() { # <name> <project> <filter>
  echo "== $1"
  dotnet test "tests/Carowinds.Passdown.$2.Tests/Carowinds.Passdown.$2.Tests.csproj" -c Release --no-build \
    --filter "$3" --blame-hang-timeout 60s --blame-hang-dump-type none || failed="$failed $1"
}

# Build processes exit with the build instead of holding memory for 15 minutes.
dotnet build CarowindsPassdown.slnx -c Release -nodeReuse:false

for p in $selected; do
  case "$p" in
    guards) run guards Infrastructure "FullyQualifiedName~.RepositoryGuards.|FullyQualifiedName~.RepositoryContainsNoPrivateKeyMaterial" ;;
    domain) run domain Domain "Category!=LiveSmoke" ;;
    application) run application Application "Category!=LiveSmoke" ;;
    infrastructure) run infrastructure Infrastructure "Category!=LiveSmoke" ;;
    documents) run documents Documents "Category!=LiveSmoke" ;;
    ui)
      mixed="Category!=LiveSmoke"
      for c in $ui_alone; do mixed="$mixed&FullyQualifiedName!~.$c."; done
      run ui-mixed Ui "$mixed"
      for c in $ui_alone; do run "$c" Ui "FullyQualifiedName~.$c."; done ;;
  esac
done

if [ -n "$failed" ]; then echo "run-tests: FAILED:$failed"; exit 1; fi
if [ "$partial" = yes ]; then echo "run-tests: passed (PARTIAL:$selected)"; else echo "run-tests: passed (all partitions)"; fi
