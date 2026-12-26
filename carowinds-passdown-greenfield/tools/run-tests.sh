#!/usr/bin/env bash
# The one way to run builds, tests and other heavy commands on macOS and Linux: one at a time per computer and user.
#
#   tools/run-tests.sh all [--clean]        every partition; phase close uses --clean (complete rebuild)
#   tools/run-tests.sh changed [<commit>]   only what edits since <commit> (default HEAD) can affect; development only
#   tools/run-tests.sh <partition>...       guards domain application infrastructure documents ui
#   tools/run-tests.sh only <Class[.Method]>...  while working: builds that test project, runs just these tests
#   tools/run-tests.sh locked <build|test|render|package|other> -- <command>...   any other heavy command
#   tools/run-tests.sh status               does a complete passing run exist for the current source? recent records
#   tools/run-tests.sh --dry-run ...        print the selection and stop
#
# Rules, limits of the protection and the record format: docs/architecture/testing-and-performance.md.
set -uo pipefail

ui_alone="OperationsCalendarViewTests Phase15ERealWindowLayoutTests RealWindowStartupTimingTests SpellCheckNavigationLifecycleTests Phase21DMathEditorWindowTests Phase33PreviewWindowTests"

# Which partitions a changed file can affect. The first match wins; an unknown path selects everything.
# TestRunnerSelectionTests checks the src lines against the real project references.
partitions_for() {
  case "$1" in
    *.csproj|*.props|*.targets|*.slnx|*.rsp|tools/run-tests*) echo "domain application infrastructure documents ui" ;;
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

die() { echo "run-tests: $1" >&2; exit "${2:-2}"; }

changed_files() { # both sides of a rename, staged and unstaged edits, new files; outside this folder as ../
  git rev-parse --verify --quiet "$1^{commit}" >/dev/null || return 2
  local prefix; prefix="$(git rev-parse --show-prefix)"
  { git -c core.quotePath=false diff --name-only --no-renames "$1" -- &&
    git -c core.quotePath=false ls-files --others --exclude-standard --full-name -- ':/'
  } | awk -v p="$prefix" '{ if (index($0, p) == 1) print substr($0, length(p) + 1); else print "../" $0 }' | sort -u
}

# Identifies the content that a test result belongs to: every file Git would track, committed or not, plus SDK and
# system. Left out is prose under docs/ only; instructions, the specification and the testing guide count as source.
source_id() {
  local dir index objects id
  dir="$(mktemp -d)" || return 1
  index="$(git rev-parse --git-path index)"; objects="$(cd "$(git rev-parse --git-path objects)" && pwd)"
  mkdir "$dir/objects" && cp "$index" "$dir/index" &&
  id="$(export GIT_INDEX_FILE="$dir/index" GIT_OBJECT_DIRECTORY="$dir/objects" GIT_ALTERNATE_OBJECT_DIRECTORIES="$objects"
    git add -A -- ':/' 2>/dev/null &&
    { git -c core.quotePath=false ls-files -s --full-name -- ':/' |
        awk -v p="$(git rev-parse --show-prefix)docs/" -F '\t' \
          '!(index($2, p) == 1 && $2 ~ /\.md$/ && $2 != p "architecture/testing-and-performance.md")'
      dotnet --version; uname -sm; } | git hash-object --stdin)"
  local ok=$?
  rm -rf "$dir"
  [ $ok -eq 0 ] && echo "${id:0:12}"
}

# --- lock -----------------------------------------------------------------------------------------------------------
# An flock on descriptor 9. Child processes inherit it, so the lock lasts until this script AND everything it started
# have ended, however they end. There is no lock state to clean up. Never delete the lock file while something runs.
acquire_lock() {
  if [ "${CAROWINDS_TEST_LOCK_HELD:-}" = "$lock_file" ] && { true >&9; } 2>/dev/null; then nested=yes; return; fi
  command -v perl >/dev/null || die "needs perl for the lock"
  exec 9>>"$lock_file" || die "cannot open $lock_file"
  local waited=0
  until perl -e 'use Fcntl ":flock"; open(F, ">&=9") or exit 2; exit(flock(F, LOCK_EX | LOCK_NB) ? 0 : 1)'; do
    [ $waited -eq 0 ] && echo "run-tests: waiting for: $(cat "$state/current" 2>/dev/null || echo 'another heavy command')"
    if [ $waited -ge "$lock_wait" ]; then
      echo "run-tests: still busy after ${waited}s; nothing was run. Processes holding the lock:" >&2
      lsof -t "$lock_file" 2>/dev/null | grep -vx "$$" | tr '\n' ' ' >&2; echo >&2
      exit 75
    fi
    sleep 1; waited=$((waited + 1))
  done
  export CAROWINDS_TEST_LOCK_HELD="$lock_file"
}

# --- records --------------------------------------------------------------------------------------------------------
# Tab-separated, local, newest 500 lines: UTC time, run, kind, step, result, seconds, peak MB, source, repeated.
# Only these fixed words and numbers: no paths, branch names, commands, test output or user names.
record() { # <step> <result> <seconds> <peak MB> <repeated>
  [ "$nested" = yes ] && return 0
  { printf '%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$run_id" "$kind" "$1" "$2" "$3" "$4" "$source" "$5" >> "$records" &&
    if [ "$(wc -l < "$records")" -gt 500 ]; then tail -n 500 "$records" > "$records.new" && mv "$records.new" "$records"; fi
  } 2>/dev/null || echo "run-tests: note: could not write the compute record" >&2
  return 0
}

begin_run() {
  mkdir -p "$state/logs" 2>/dev/null
  if [ "$nested" = no ]; then
    # Still there: the previous run was killed before it could finish its record.
    if [ -f "$state/current" ]; then
      local saved_run="$run_id" saved_kind="$kind" saved_source="$source"
      read -r run_id kind _ < "$state/current"; source=-; record run interrupted - - -
      run_id="$saved_run"; kind="$saved_kind"; source="$saved_source"
    fi
    echo "$run_id $kind since $(date +%H:%M:%S)" > "$state/current" 2>/dev/null
  fi
  trap 'cancel INT 130' INT; trap 'cancel TERM 143' TERM; trap 'cancel HUP 129' HUP
}

end_run() { [ "$nested" = yes ] || rm -f "$state/current"; }

stop_child() { # everything the step started is in its own process group
  [ -n "$child" ] || return 0
  kill -TERM -- "-$child" 2>/dev/null || return 0
  local i; for i in 1 2 3 4 5 6 7 8 9 10; do kill -0 -- "-$child" 2>/dev/null || return 0; sleep 0.5; done
  kill -KILL -- "-$child" 2>/dev/null
}

cancel() {
  trap '' INT TERM HUP
  echo "run-tests: CANCELLED ($1) during ${step:-start}; stopping what it started" >&2
  stop_child
  record "${step:-start}" cancelled $((SECONDS - step_start)) - -
  end_run
  exit "$2"
}

run_step() { # <step> <quiet|show> <command>...: sets $status and $result
  step="$1"; local output="$2"; shift 2
  local log="$state/logs/$step.log" usage="$state/logs/$step.usage" repeated=- peak=-
  if [ "$kind" != locked ] && [ "$source" != - ] &&
     awk -F '\t' -v s="$step" -v id="$source" '$4 == s && $8 == id && $5 == "passed" { f = 1 } END { exit !f }' "$records" 2>/dev/null; then repeated=yes; fi
  local measure=""
  rm -f "$usage"
  case "$(uname -s)" in
    Darwin) measure="/usr/bin/time -l -o $usage" ;;
    Linux) [ -x /usr/bin/time ] && measure="/usr/bin/time -v -o $usage" ;;
  esac
  case "$usage" in *[[:space:]]*) measure="" ;; esac
  step_start=$SECONDS
  set -m
  if [ "$output" = quiet ]; then $measure "$@" > "$log" 2>&1 < /dev/null & else $measure "$@" < /dev/null & fi
  child=$!
  set +m
  wait "$child"; status=$?
  stop_child; child=""
  result=passed
  [ $status -eq 0 ] || result=failed
  if [ "$output" = quiet ]; then
    if grep -q 'inactivity time of .* has elapsed' "$log"; then result=timeout; [ $status -ne 0 ] || status=1; fi
    # A filter that matches nothing also exits with 0.
    if [ $status -eq 0 ] && [ "${step%build}" = "$step" ] && ! grep -qE 'Passed! .*Passed: +[1-9]' "$log"; then result=failed; status=1; echo "run-tests: $step ran no tests"; fi
  fi
  if [ -f "$usage" ]; then
    peak="$(awk '/maximum resident set size/ { printf "%d", $1 / 1048576 } /Maximum resident set size/ { printf "%d", $NF / 1024 }' "$usage")"
  fi
  record "$step" "$result" $((SECONDS - step_start)) "${peak:--}" $repeated
  [ $repeated = yes ] && repeats="$repeats $step"
  if [ "$output" = quiet ]; then
    echo "$result $step: $((SECONDS - step_start))s, peak ${peak:--} MB$(grep -E '(Passed|Failed)! ' "$log" | sed -E 's/.*(Failed: +[0-9]+), Passed: +([0-9]+), Skipped: +([0-9]+).*/, \1, passed \2, skipped \3/')$([ "${step%build}" != "$step" ] && grep -E '^ +[0-9]+ Warning' "$log" | sed 's/^ */, /')"
    if [ $status -ne 0 ]; then
      grep -nE '^ +Failed |Error Message|error |inactivity time|running when the crash|^Carowinds.*Tests\.' "$log" | cut -c1-300 | head -40
      cp "$log" "$state/logs/last-failure-$step.log"
      echo "  full log: $state/logs/last-failure-$step.log"
    fi
  fi
}

test_step() { # <step> <project> <filter>
  run_step "$1" quiet dotnet test "tests/Carowinds.Passdown.$2.Tests/Carowinds.Passdown.$2.Tests.csproj" -c Release --no-build \
    --filter "$3" --blame-hang-timeout 60s --blame-hang-dump-type none
  [ $status -eq 0 ] || failed="$failed $1"
}

# The test project that declares each class, as "<project> <class[.method]>" lines. A class name can exist in two projects.
find_tests() {
  local name found
  for name in "$@"; do
    [[ "$name" =~ ^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)?$ ]] || { echo "run-tests: '$name' is not a class or Class.Method" >&2; return 1; }
    found="$(grep -rlE --include='*.cs' --exclude-dir=bin --exclude-dir=obj "class ${name%%.*}([^A-Za-z0-9_]|\$)" tests |
      sed -nE 's|^tests/Carowinds\.Passdown\.([A-Za-z]+)\.Tests/.*|\1|p' | sort -u)"
    [ -n "$found" ] || { echo "run-tests: no test project declares class '${name%%.*}'" >&2; return 1; }
    sed "s/\$/ $name/" <<< "$found"
  done
}

run_only() { # one process per class, because the real-window classes may not share one; no source record, so never a repeat
  local tests project name built=""
  tests="$(find_tests "$@" | sort -u; exit "${PIPESTATUS[0]}")" || exit 2
  echo "run-tests: $(echo "$tests" | tr '\n' ';') (PARTIAL: these tests only)"
  [ $dry_run = yes ] && exit 0
  acquire_lock; begin_run
  local started=$SECONDS
  while read -r project name <&3; do
    if [ "$project" != "$built" ]; then
      run_step only-build quiet dotnet build "tests/Carowinds.Passdown.$project.Tests/Carowinds.Passdown.$project.Tests.csproj" -c Release
      [ $status -eq 0 ] || { failed="$failed $project-build"; break; }
      built="$project"
    fi
    case "$name" in *.*) ;; *) name="$name." ;; esac
    test_step only "$project" "Category!=LiveSmoke&FullyQualifiedName~.$name"
  done 3<<< "$tests"
  step=run; result=passed; [ -z "$failed" ] || result=failed
  record run $result $((SECONDS - started)) - -
  end_run
  [ -z "$failed" ] || { echo "run-tests: FAILED:$failed"; exit 1; }
  echo "run-tests: passed (PARTIAL: only the named tests, $((SECONDS - started))s)"
}

show_status() {
  local id; id="$(source_id)" || die "cannot identify the source"
  local hit; hit="$(awk -F '\t' -v id="$id" '$3 == "full" && $4 == "run" && $5 == "passed" && $8 == id { t = $1 } END { print t }' "$records" 2>/dev/null)"
  if [ -n "$hit" ]; then echo "source $id: complete run passed at $hit. After documentation edits still run: tools/run-tests.sh guards"
  else echo "source $id: NO complete passing run on record; run: tools/run-tests.sh all"; fi
  echo "recent (UTC time, run, kind, step, result, seconds, peak MB, source, repeated):"
  tail -n 12 "$records" 2>/dev/null
  [ -n "$hit" ]
}

main() {
  cd "$(dirname "$0")/.." || exit 2
  # The two overrides exist for tools/run-tests.selftest.sh only.
  lock_file="${CAROWINDS_TEST_LOCK_FILE:-/tmp/carowinds-passdown-tests-$(id -u).lock}"
  state="${CAROWINDS_TEST_STATE:-$HOME/.cache/carowinds-passdown}"
  lock_wait="${CAROWINDS_TEST_LOCK_WAIT:-1800}"
  records="$state/compute.tsv"
  run_id="$(date +%s)-$$"; kind=targeted; source=-; nested=no; child=""; step=""; step_start=0; failed=""; repeats=""
  # No build server may outlive its command: it would keep the lock and about 4 GB of memory.
  export MSBUILDDISABLENODEREUSE=1 UseSharedCompilation=false DOTNET_CLI_USE_MSBUILD_SERVER=0
  # Nothing started here finds the app's real data folder (.NET asks for it through this). The test projects also replace
  # it themselves, which counts when they are started another way and on Windows.
  mkdir -p "artifacts/test-user-home/Library/Application Support"
  case "$(uname -s)" in
    Darwin) export CFFIXED_USER_HOME="$PWD/artifacts/test-user-home" ;;
    *) export XDG_DATA_HOME="$PWD/artifacts/test-user-home" ;;
  esac

  local dry_run=no wanted selected="" p c files f
  if [ "${1:-}" = --dry-run ]; then dry_run=yes; shift; fi
  [ $# -gt 0 ] || { sed -n '2,13p' tools/run-tests.sh; exit 2; }

  local build="dotnet build CarowindsPassdown.slnx -c Release"
  case "$1" in
    status) show_status; exit $? ;;
    locked)
      case "${2:-}" in build|test|render|package|other) ;; *) die "locked needs build, test, render, package or other" ;; esac
      [ "${3:-}" = -- ] && [ $# -gt 3 ] || die "usage: locked $2 -- <command>..."
      local label="$2"; shift 3
      [ $dry_run = yes ] && { echo "run-tests: would run under the lock: $label"; exit 0; }
      kind=locked; acquire_lock; begin_run; run_step "$label" show "$@"; end_run; exit $status ;;
    only)
      [ $# -gt 1 ] || die "usage: only <Class[.Method]>..."
      shift; run_only "$@"; exit 0 ;;
    all)
      [ $# -eq 1 ] || { [ $# -eq 2 ] && [ "$2" = --clean ]; } || die "usage: all [--clean]"
      [ $# -eq 2 ] && build="$build --no-incremental"
      wanted="domain application infrastructure documents ui"; kind=full ;;
    changed)
      [ $# -le 2 ] || die "usage: changed [<commit>]"
      files="$(changed_files "${2:-HEAD}")" || die "cannot compare with '${2:-HEAD}'"
      [ -n "$files" ] || die "nothing changed since ${2:-HEAD}, so nothing was tested; for committed work pass its base commit"
      wanted="$(while IFS= read -r f; do partitions_for "$f"; done <<< "$files")" ;;
    *) wanted="$*" ;;
  esac
  for p in $wanted; do
    case " guards domain application infrastructure documents ui " in *" $p "*) ;; *) die "unknown partition '$p'" ;; esac
  done
  for p in guards domain application infrastructure documents ui; do
    case " $(echo $wanted) " in *" $p "*) selected="$selected $p" ;; esac
  done
  # The guards are part of the infrastructure partition.
  case "$selected" in *" infrastructure"*) selected="${selected/ guards/}" ;; esac
  echo "run-tests: selected$selected$([ $kind = full ] || echo ' (PARTIAL: phase close and releases need all --clean)')"
  [ $dry_run = yes ] && exit 0

  acquire_lock
  source="$(source_id)" || source=-
  begin_run
  local started=$SECONDS
  run_step build quiet $build
  if [ $status -ne 0 ]; then failed=" build"; selected=""; fi
  for p in $selected; do
    case "$p" in
      guards) test_step guards Infrastructure "FullyQualifiedName~.RepositoryGuards.|FullyQualifiedName~.RepositoryContainsNoPrivateKeyMaterial" ;;
      domain) test_step domain Domain "Category!=LiveSmoke" ;;
      application) test_step application Application "Category!=LiveSmoke" ;;
      infrastructure) test_step infrastructure Infrastructure "Category!=LiveSmoke" ;;
      documents) test_step documents Documents "Category!=LiveSmoke" ;;
      ui)
        local mixed="Category!=LiveSmoke"
        for c in $ui_alone; do mixed="$mixed&FullyQualifiedName!~.$c."; done
        test_step ui-mixed Ui "$mixed"
        for c in $ui_alone; do test_step "$c" Ui "FullyQualifiedName~.$c."; done ;;
    esac
  done

  step=run; result=passed; [ -z "$failed" ] || result=failed
  if [ $result = passed ] && [ "$source" != - ] && [ "$(source_id)" != "$source" ]; then
    result=source-changed; failed=" (files were edited during the run, so it proves nothing; run it again)"
  fi
  record run $result $((SECONDS - started)) - -
  end_run
  [ -z "$repeats" ] || echo "run-tests: note: already passed for this exact source, run again:$repeats"
  if [ -n "$failed" ]; then echo "run-tests: FAILED:$failed"; exit 1; fi
  echo "run-tests: passed ($([ $kind = full ] && echo 'all partitions' || echo "PARTIAL:$selected"), $((SECONDS - started))s)"
}

# Read completely before running, so that editing or checking out this file cannot change a run in progress.
main "$@"; exit
