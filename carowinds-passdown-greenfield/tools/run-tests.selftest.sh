#!/usr/bin/env bash
# Checks tools/run-tests.sh itself in about 30 seconds: selection, lock, cancellation, failures and records. It uses a
# stand-in for dotnet, its own lock and its own records, so it builds and tests nothing. Run it after editing the runner.
set -uo pipefail
cd "$(dirname "$0")/.." || exit 2
work="$(mktemp -d)"; trap 'rm -rf "$work"' EXIT
export CAROWINDS_TEST_LOCK_FILE="$work/lock" CAROWINDS_TEST_STATE="$work/state" CAROWINDS_TEST_LOCK_WAIT=1 PATH="$work/bin:$PATH"
unset CAROWINDS_TEST_LOCK_HELD
mkdir "$work/bin"
cat > "$work/bin/dotnet" <<'STUB'
#!/usr/bin/env bash
[ "$1" = --version ] && { echo stub; exit 0; }
[ "$1" = build ] && { echo "    0 Warning(s)"; exit "${STUB_BUILD_EXIT:-0}"; }
sleep "${STUB_SLEEP:-0}"
case "${STUB_TEST:-pass}" in
  pass) echo "Passed!  - Failed:     0, Passed:     3, Skipped:     0, Total:     3" ;;
  fail) echo "Failed!  - Failed:     1, Passed:     2, Skipped:     0, Total:     3"; exit 1 ;;
  none) echo "No test matches the given testcase filter" ;;
  hang) echo "The specified inactivity time of 60 seconds has elapsed."; exit 1 ;;
esac
STUB
chmod +x "$work/bin/dotnet"
runner=tools/run-tests.sh; bad=0
check() { if [ "$2" = "$3" ]; then echo "ok   $1"; else echo "FAIL $1: expected '$3', got '$2'"; bad=1; fi; }
last() { tail -n 1 "$work/state/compute.tsv" | cut -f "$1"; }
everything="domain application infrastructure documents ui"

eval "$(sed -n '/^partitions_for() {/,/^}/p' $runner)"
select_of() { echo $(partitions_for "$1" | sed 's/^guards \(domain app\)/\1/'); }
for f in Directory.Build.props CarowindsPassdown.slnx src/Carowinds.Passdown.Desktop/Carowinds.Passdown.Desktop.csproj \
         tools/run-tests.sh fixtures/x.json ../.gitignore .editorconfig docs/data.json unknown/file.cs \
         src/Carowinds.Passdown.New/A.cs src/Carowinds.Passdown.Domain/A.cs '"docs/odd\nname.md"'; do
  check "selects everything: $f" "$(select_of "$f")" "$everything"
done
check "documentation selects guards" "$(select_of docs/a/b.md)" guards
check "skills select guards" "$(select_of .claude/skills/x/SKILL.md)" guards

$runner domain > "$work/o"; check "passing run" "$?" 0
check "records the run" "$(last 3) $(last 4) $(last 5)" "targeted run passed"
$runner domain > "$work/o"; check "notes a repeat" "$(grep -c 'already passed.*domain' "$work/o")" 1
$runner status > /dev/null; check "targeted run is not a complete run" "$?" 1
$runner all > /dev/null; $runner status > /dev/null; check "complete run is recognized" "$?" 0
STUB_TEST=fail $runner domain > /dev/null; check "failing test" "$?" 1
STUB_TEST=none $runner domain > /dev/null; check "no tests found is a failure" "$?" 1
STUB_TEST=hang $runner domain > /dev/null; check "hang fails" "$?" 1
check "hang is recorded" "$(tail -n 2 "$work/state/compute.tsv" | head -n 1 | cut -f 5)" timeout
STUB_BUILD_EXIT=1 $runner domain > "$work/o"; check "failed build" "$? $(grep -c 'domain:' "$work/o")" "1 0"
$runner only TestRunnerSelectionTests > "$work/o"; check "only runs a class" "$? $(grep -c '^passed only: ' "$work/o")" "0 1"
check "only is a targeted run without source" "$(last 3) $(last 4) $(last 8)" "targeted run -"
check "only finds the project of a method" "$($runner --dry-run only TestRunnerSelectionTests.UnknownPaths | grep -c 'Infrastructure TestRunnerSelectionTests.UnknownPaths;')" 1
$runner only NoSuchClassAnywhere > /dev/null 2>&1; check "only refuses an unknown class" "$?" 2
$runner only 'A|B' > /dev/null 2>&1; check "only refuses a filter expression" "$?" 2
STUB_TEST=fail $runner only TestRunnerSelectionTests > /dev/null; check "only reports a failing test" "$?" 1
STUB_TEST=none $runner only TestRunnerSelectionTests > /dev/null; check "only with no tests found is a failure" "$?" 1
STUB_BUILD_EXIT=1 $runner only TestRunnerSelectionTests > "$work/o"; check "only stops when the build fails" "$? $(grep -c ' only: ' "$work/o")" "1 0"
$runner locked other -- bash -c 'exit 7'; check "locked keeps the exit code" "$?" 7
$runner locked other -- $runner domain > /dev/null; check "nested run does not deadlock" "$?" 0

$runner locked other -- sleep 3 & holder=$!; sleep 1
$runner domain > /dev/null 2>&1; check "second run is refused while busy" "$?" 75
wait $holder; $runner domain > /dev/null; check "lock is free afterwards" "$?" 0

STUB_SLEEP=31.7 $runner domain > /dev/null 2>&1 & holder=$!; sleep 1.5
kill -TERM $holder; wait $holder; check "cancelled run" "$? $(last 5)" "143 cancelled"
check "cancelled run leaves nothing running" "$(pgrep -f 'sleep 31.7' | wc -l | tr -d ' ')" 0
$runner domain > /dev/null; check "lock is free after cancelling" "$?" 0

$runner locked other -- sleep 4.3 & holder=$!; sleep 1
kill -KILL $holder; wait $holder 2>/dev/null
$runner domain > /dev/null 2>&1; check "killed runner: its surviving work keeps the lock" "$?" 75
sleep 3; $runner domain > /dev/null; check "lock is free once that work ends" "$?" 0
check "killed run is recorded" "$(grep -c "	interrupted	" "$work/state/compute.tsv")" 1

for i in $(seq 600); do echo x; done >> "$work/state/compute.tsv"; $runner domain > /dev/null
check "records stay bounded" "$([ "$(wc -l < "$work/state/compute.tsv")" -le 500 ] && echo yes)" yes
check "records hold no paths or names" "$(grep -cE "/|$(id -un)" "$work/state/compute.tsv")" 0
[ $bad -eq 0 ] && echo "run-tests.selftest: passed" || { echo "run-tests.selftest: FAILED"; exit 1; }
