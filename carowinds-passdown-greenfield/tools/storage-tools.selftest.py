#!/usr/bin/env python3
"""Checks tools/storage-report.py and tools/project-backup.py with made-up files, repositories and a small virtual drive.

  tools/storage-tools.selftest.py      macOS, about 20 seconds; never touches a real external drive or the real project files
"""
import concurrent.futures, contextlib, datetime, hashlib, importlib.util, io, json, os, plistlib, shutil, subprocess, sys, tempfile, unittest, zipfile
from unittest import mock

HERE = os.path.dirname(os.path.abspath(__file__))


def load(name):
    spec = importlib.util.spec_from_file_location(name.replace("-", "_"), os.path.join(HERE, name + ".py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


sys.dont_write_bytecode = True
report, backup = load("storage-report"), load("project-backup")
MB = 1 << 20
KEY = "-----BEGIN " + "PRIVATE KEY-----\n"      # put together here, so that no scan mistakes this file for a key


def run(*command, **options):
    return subprocess.run(command, check=True, capture_output=True, **options)


def write(path, data=b"x"):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as stream:
        stream.write(data if isinstance(data, bytes) else data.encode())
    return path


def read(path, *mode):
    with open(path, *(mode or ("rb",))) as stream:
        return stream.read()


def text(path):
    return read(path).decode()


def tree(folder):
    """Every file with content, size and times: any change shows."""
    found = {}
    for root, folders, files in os.walk(folder):
        for name in files + folders:
            path = os.path.join(root, name)
            info = os.lstat(path)
            data = hashlib.sha256(read(path)).hexdigest() if os.path.isfile(path) and not os.path.islink(path) and os.access(path, os.R_OK) else ""
            found[os.path.relpath(path, folder)] = (info.st_mode, info.st_size, info.st_mtime_ns, data)
    return found


class Base(unittest.TestCase):
    def setUp(self):
        holder = tempfile.TemporaryDirectory(prefix="storage-selftest-", dir="/private/tmp")
        self.addCleanup(holder.cleanup)
        self.work = holder.name
        self.state = os.path.join(self.work, "state")
        patch = mock.patch.dict(os.environ, CAROWINDS_STATE_DIR=self.state, GIT_CONFIG_GLOBAL="/dev/null", GIT_CONFIG_SYSTEM="/dev/null", HOME=self.work)
        patch.start()
        self.addCleanup(patch.stop)

    def git(self, *arguments, at=None):
        return run("git", "-c", "user.name=Synthetic", "-c", "user.email=synthetic@example.invalid", "-c", "commit.gpgsign=false",
                   "-C", at or self.top, *arguments).stdout.decode().strip()

    def project(self):
        """Main folder with application folder, a worktree, unpublished work of every kind, and packages."""
        self.top = os.path.join(self.work, "p")
        os.mkdir(self.top)
        self.app = os.path.join(self.top, "carowinds-passdown-greenfield")
        run("git", "init", "-q", "-b", "main", self.top)
        write(self.top + "/.gitignore", "artifacts/\nbin/\nobj/\n.claude/\n*.log\n")
        write(self.app + "/src/a.cs", "one")
        write(self.app + "/src/staged.cs", "one")
        self.git("add", "-A")
        self.git("commit", "-qm", "first")
        self.git("branch", "unpublished")
        self.git("tag", "v1")
        self.side = self.app + "/.claude/worktrees/side"
        self.git("worktree", "add", "-q", "-b", "side", self.side)
        write(self.side + "/new-in-side.txt", "side work")
        write(self.side + "/carowinds-passdown-greenfield/src/bin/out.dll", b"b" * 100)
        write(self.app + "/src/stash.cs", "stash me")
        self.git("add", "-A")
        self.git("stash", "-q")
        write(self.app + "/src/stash2.cs", "stash me too")
        self.git("add", "-A")
        self.git("stash", "-q")
        write(self.app + "/src/staged.cs", "staged version")
        self.git("add", "-A")
        write(self.app + "/src/staged.cs", "later version")
        write(self.app + "/src/a.cs", "edited, not committed")
        write(self.app + "/docs/Grüße neu.md", "never added")
        write(self.app + "/src/obj/cache.bin", b"c" * 100)
        write(self.app + "/notes.log", "ignored but unique")
        a = self.app + "/artifacts"
        write(a + "/review/shot.png", b"p" * 5000)
        write(a + "/maintenance/evidence.md", "evidence")
        for label in ("WITH-ZIP", "ONLY-COPY"):
            write(f"{a}/local-test/{label}/publish/app.exe", b"program" * 1000)
            write(f"{a}/local-test/{label}/CHECKLIST.md", "checks")
        write(a + "/local-test/WITH-ZIP/publish/extra.txt", "not in the zip")
        with zipfile.ZipFile(a + "/local-test/WITH-ZIP/p.zip", "w") as z:
            z.write(a + "/local-test/WITH-ZIP/publish/app.exe", "p/app.exe")
        write(a + "/releases/r.zip", b"release" * 100)
        for name in ("signing.pem", "x.key", ".env", "carowinds.db", "carowinds.db-wal", "hang.dmp"):
            write(a + "/review/" + name, "SECRET-CONTENT")
        write(a + "/review/hidden-key.txt", KEY + "QUJDREVG\n")
        os.symlink("/etc/hosts", a + "/review/link")
        self.notes = os.path.join(self.work, "notes")
        write(self.notes + "/MEMORY.md", "note")


# ---- report ----------------------------------------------------------------------------------------------------------------

class Report(Base):
    def measure(self, *folders):
        entries, problems = [], []
        for folder in folders:
            report.walk(folder, lambda p: "copy", entries, problems)
        self.assertEqual([], problems)
        return report.total(entries)

    def near(self, expected, value):
        self.assertAlmostEqual(expected, value / MB, delta=0.6)

    def test_independent_copies_clones_and_hard_links(self):
        data = os.urandom(20 * MB)
        one, two, three, four = (os.path.join(self.work, n) for n in ("one", "two", "three", "four"))
        write(one + "/f", data)
        write(two + "/f", data)                                   # same content, written on its own: not shared
        t = self.measure(one, two)
        self.near(40, t.allocated), self.near(40, t.once), self.near(40, t.recoverable)
        os.mkdir(three)
        run("/bin/cp", "-c", one + "/f", three + "/f")            # a clone: shared
        self.near(40, self.measure(one, three).allocated)
        self.near(20, self.measure(one, three).once)
        self.near(20, self.measure(one, three).recoverable)
        self.near(20, self.measure(three).once)
        self.near(0, self.measure(three).recoverable)             # the original keeps the blocks
        os.mkdir(four)
        os.link(two + "/f", four + "/f")                          # one file with two names
        self.near(20, self.measure(two, four).allocated)
        self.near(20, self.measure(two, four).recoverable)
        self.near(0, self.measure(four).recoverable)

    def test_partly_changed_clone_is_between_the_bounds(self):
        one, two = os.path.join(self.work, "one"), os.path.join(self.work, "two")
        write(one + "/f", os.urandom(20 * MB))
        os.mkdir(two)
        run("/bin/cp", "-c", one + "/f", two + "/f")
        with open(two + "/f", "r+b") as stream:
            stream.write(os.urandom(5 * MB))
        os.sync()
        t = self.measure(two)
        self.assertLessEqual(t.recoverable / MB, 21)
        self.assertGreaterEqual(t.recoverable / MB, 4)            # its own changed part comes free

    def test_unknown_sharing_is_never_promised(self):
        write(self.work + "/one/f", os.urandom(2 * MB))
        with mock.patch.object(report, "clone_facts", return_value=None):
            t = self.measure(self.work + "/one")
        self.assertEqual((1, 0), (t.unknown, t.recoverable))
        self.near(2, t.once)

    def output(self, **options):
        shown = io.StringIO()
        with contextlib.redirect_stdout(shown):
            self.assertEqual(0, report.report(self.app, **options))
        return shown.getvalue()

    def test_report_reads_only_and_opens_no_project_file(self):
        self.project()
        write(self.state + "/backups.jsonl", "")
        before, before_open, names = tree(self.work), open, []
        with mock.patch("builtins.open", side_effect=lambda p, *a, **k: names.append((str(p), a)) or before_open(p, *a, **k)):
            shown = self.output()
        self.assertEqual(before, tree(self.work))
        self.assertEqual({"backups.jsonl", "temporary-copies.tsv"}, {os.path.basename(p) for p, _ in names})
        self.assertTrue(all(not a or a[0] == "r" for _, a in names))
        self.assertIn("Memory dumps", shown)
        self.assertIn("UNAVAILABLE", shown)

    def test_only_copy_without_zip_is_kept(self):
        self.project()
        group = report.grouping(self.top, self.app, [self.side])
        a = self.app + "/artifacts/local-test/"
        self.assertEqual("unpacked", group(a + "WITH-ZIP/publish/app.exe"))
        self.assertEqual("packages", group(a + "ONLY-COPY/publish/app.exe"))
        self.assertEqual("packages", group(a + "WITH-ZIP/p.zip"))
        self.assertEqual("build", group(self.side + "/carowinds-passdown-greenfield/src/bin/out.dll"))
        self.assertEqual("worktrees", group(self.side + "/new-in-side.txt"))
        self.assertEqual("source", group(self.app + "/src/a.cs"))
        self.assertEqual("git", group(self.top + "/.git/index"))

    def test_missing_folders_and_inventory(self):
        self.project()
        shutil.rmtree(self.app + "/artifacts")
        shutil.rmtree(self.side)
        self.assertIn("no inventory of temporary copies yet", self.output())
        copy = os.path.join(self.work, "copy")
        write(copy + "/f", b"z" * MB)
        write(self.app + "/artifacts/maintenance/temporary-copies.tsv", "# date\ttask\tpath\tkind\n"
              f"2026-01-01\ttest\t{copy}\tcopy\n2026-01-01\tgone\t{self.work}/gone\tcopy\n2026-01-01\thome\t/Users/Shared/Documents\tcopy\nnonsense\n")
        real, walked = report.walk, []
        with mock.patch.object(report, "walk", side_effect=lambda f, *a, **k: walked.append(f) or real(f, *a, **k)):
            shown = self.output()
        self.assertEqual([self.top, copy], walked)
        self.assertIn("test: " + copy, shown)
        self.assertIn("line 4 is outside", shown)
        self.assertIn("line 5 is not understood", shown)

    def test_single_dump_file_in_the_inventory(self):
        self.project()
        dump = write(self.work + "/hang.dmp", os.urandom(80 * MB))
        write(self.app + "/artifacts/maintenance/temporary-copies.tsv", f"2026-01-01\ttest\t{dump}\tdump\tnote\n")
        shown = self.output()
        self.assertRegex(shown, r"dump +0\.1 allocated, +0\.1 recoverable")
        self.assertRegex(shown, r"0\.1  " + dump)

    def test_unreadable_folder_is_named(self):
        self.project()
        locked = self.app + "/artifacts/locked"
        os.mkdir(locked, 0)
        self.addCleanup(os.chmod, locked, 0o700)
        self.assertIn("not readable: " + locked, self.output())

    def test_backup_status(self):
        now = datetime.datetime(2026, 6, 1, 12)
        refs = {"refs/heads/main": "1"}
        good = dict(time="2026-05-30T12:00:00", kind="full", folder="/Volumes/gone/b", result="verified", refs=refs)
        say = lambda last, ok, r=refs: " | ".join(report.describe_backup(last, {"full": ok} if ok else {}, r, [], now))
        self.assertIn("UNAVAILABLE", say(None, None))
        self.assertIn("unchanged since", say(good, good))
        both = " | ".join(report.describe_backup(good, {"full": {**good, "time": "2026-03-31T12:00:00"}, "small": {**good, "kind": "small"}}, refs, [], now))
        self.assertIn("full, 2026-03-31 12:00, b: STALE", both)
        self.assertIn("small, 2026-05-30 12:00, b: branches", both)
        self.assertIn("1 branches, tags or stashes", say(good, good, {**refs, "refs/heads/new": "2"}))
        self.assertIn("62 days old", say(good, {**good, "time": "2026-03-31T12:00:00"}))
        for result in ("failed", "interrupted", "started"):
            self.assertIn(result.upper() + ", not a usable", say({**good, "result": result}, good))
        path, problems = write(self.work + "/r.jsonl", json.dumps(good) + "\nbroken\n[]\n"), []
        self.assertEqual((good, {"full": good}), report.read_backups(path, problems))
        self.assertEqual(2, len(problems))
        self.assertEqual((None, {}), report.read_backups(self.work + "/none", []))


# ---- backup ----------------------------------------------------------------------------------------------------------------

class Drive:
    """A small virtual ExFAT drive. Real facts say "Disk Image", which the program refuses; tests that need a drive replace that."""
    def __init__(self, test, megabytes=60):
        self.image = os.path.join(test.work, f"drive-{megabytes}.dmg")
        run("hdiutil", "create", "-size", f"{megabytes}m", "-fs", "ExFAT", "-volname", "SELFTEST", "-layout", "NONE", self.image)
        done = plistlib.loads(run("hdiutil", "attach", "-plist", "-nobrowse", self.image).stdout)
        entry = next(e for e in done["system-entities"] if e.get("mount-point"))
        self.path, self.device = entry["mount-point"], entry["dev-entry"]
        test.addCleanup(self.detach)

    def detach(self):
        subprocess.run(["hdiutil", "detach", "-force", self.device], capture_output=True)

    def facts(self, path):
        return {**backup.disk_facts(path), "BusProtocol": "USB", "Internal": False}


class Backup(Base):
    def setUp(self):
        super().setUp()
        self.project()
        self.minute = 0

    def make(self, drive, kind="full", **options):
        self.minute += 1
        with contextlib.redirect_stdout(io.StringIO()) as shown:
            try:
                return backup.back_up(kind, drive.path, self.app, facts_of=drive.facts, notes=self.notes, spare=0,
                                      now=datetime.datetime(2026, 1, 1, 0, self.minute), **options)
            finally:
                self.shown = shown.getvalue()

    def results(self):
        return [json.loads(line)["result"] for line in text(self.state + "/backups.jsonl").splitlines()]

    def files(self, folder):
        return {os.path.relpath(os.path.join(r, f), folder) for r, _, fs in os.walk(folder) for f in fs if not f.startswith("._")}

    def test_full_and_small_backup_restore_everything(self):
        self.git("checkout", "-q", "--detach", at=self.side)
        self.git("commit", "-q", "--allow-empty", "-m", "on no branch", at=self.side)
        lonely = self.git("rev-parse", "HEAD", at=self.side)
        stashes = self.git("stash", "list", "--format=%H").split()
        before = tree(self.top)
        drive = Drive(self)
        write(drive.path + "/private.key", "OWNER KEY")
        full, small = self.make(drive), self.make(drive, "small")
        self.assertEqual(before, tree(self.top), "the project was changed")
        self.assertEqual(["started", "verified"] * 2, self.results())
        self.assertEqual("OWNER KEY", text(drive.path + "/private.key"))
        m, a = "files/main-folder/carowinds-passdown-greenfield/", "files/main-folder/carowinds-passdown-greenfield/artifacts/"
        both = {m + "src/a.cs", m + "src/staged.cs", m + "notes.log", "files/side/new-in-side.txt", a + "review/shot.png", a + "maintenance/evidence.md",
                a + "local-test/WITH-ZIP/CHECKLIST.md", a + "local-test/ONLY-COPY/CHECKLIST.md", "project-notes/MEMORY.md",
                "history.bundle", "staged-main-folder.patch", "refs.txt", "worktrees.txt", "left-out.txt", "README.txt", "SHA256SUMS.txt", "RESULT.txt"}
        packages = {a + "local-test/WITH-ZIP/p.zip", a + "local-test/WITH-ZIP/publish/extra.txt", a + "local-test/ONLY-COPY/publish/app.exe", a + "releases/r.zip"}
        plain = lambda folder: {f for f in self.files(folder) if "neu.md" not in f}
        self.assertEqual(both | packages, plain(full))
        self.assertEqual(both, plain(small))
        self.assertEqual(1, sum("neu.md" in f for f in self.files(small)))
        self.assertEqual("edited, not committed", text(f"{small}/{m}src/a.cs"))
        self.assertIn("staged version", text(small + "/staged-main-folder.patch"))
        for folder in (full, small):
            for name in self.files(folder):
                self.assertNotIn(b"SECRET-CONTENT", read(os.path.join(folder, name)), name)
            left = text(folder + "/left-out.txt")
            for name in ("signing.pem", "x.key", ".env", "carowinds.db", "hang.dmp", "hidden-key.txt", "link", "cache.bin", "out.dll"):
                self.assertIn(name, left)
            self.assertIn("RESULT: VERIFIED", text(folder + "/RESULT.txt"))
        restored = os.path.join(self.work, "restored")
        run("git", "clone", "-q", "--mirror", small + "/history.bundle", restored)
        refs = self.git("for-each-ref", "--format=%(objectname) %(refname)", at=restored)
        for line in self.git("for-each-ref", "--format=%(objectname) %(refname)", "refs/heads", "refs/tags").splitlines():
            self.assertIn(line, refs)
        for commit in stashes + [lonely]:
            self.assertIn(commit, refs)
        self.assertEqual("stash me", self.git("show", stashes[1] + ":carowinds-passdown-greenfield/src/stash.cs", at=restored))
        with contextlib.redirect_stdout(io.StringIO()):
            backup.verify(full)

    def test_secret_names_are_never_opened(self):
        seen, real = [], open
        with mock.patch("builtins.open", side_effect=lambda p, *a, **k: seen.append(os.path.basename(str(p))) or real(p, *a, **k)):
            self.make(Drive(self))
        for name in ("signing.pem", "x.key", ".env", "carowinds.db", "carowinds.db-wal", "hang.dmp"):
            self.assertNotIn(name, seen)

    def test_staged_key_is_left_out_with_a_warning(self):
        write(self.app + "/src/real.pem", "SECRET-CONTENT")
        write(self.app + "/src/note.txt", "x\n" + KEY + "QUJDREVG\n")
        self.git("add", "-A")
        made = self.make(Drive(self), "small")
        self.assertIn("WARNING", text(made + "/RESULT.txt"))
        self.assertFalse(any(b"SECRET-CONTENT" in read(os.path.join(made, f)) for f in self.files(made)))
        self.assertIn("staged-main-folder.patch", text(made + "/left-out.txt"))

    def names(self, made):
        return text(made + "/SHA256SUMS.txt")

    def test_unreadable_folder_stops_the_run(self):
        write(self.app + "/artifacts/locked/unique.txt", "unique")
        os.chmod(self.app + "/artifacts/locked", 0)
        self.addCleanup(os.chmod, self.app + "/artifacts/locked", 0o700)
        self.refused("cannot be read", self.make, Drive(self))

    def test_marked_deleted_and_odd_files(self):
        for name in ("m1.cs", "m2.cs", "gone.cs"):
            write(f"{self.app}/src/{name}", "one")
        self.git("add", self.app + "/src/m1.cs", self.app + "/src/m2.cs", self.app + "/src/gone.cs")
        self.git("commit", "-qm", "more", "--", self.app + "/src/m1.cs", self.app + "/src/m2.cs", self.app + "/src/gone.cs")
        self.git("update-index", "--skip-worktree", self.app + "/src/m1.cs")
        self.git("update-index", "--assume-unchanged", self.app + "/src/m2.cs")
        write(self.app + "/src/m1.cs", "edited"), write(self.app + "/src/m2.cs", "edited")
        os.remove(self.app + "/src/gone.cs")
        write(self.app + "/src/line\nbreak.txt", "odd")
        write(self.app + "/src/credentials-x.cs", "staged only")
        self.git("add", self.app + "/src/credentials-x.cs")
        os.remove(self.app + "/src/credentials-x.cs")
        made = self.make(Drive(self), "small")
        self.assertIn("src/m1.cs", self.names(made)), self.assertIn("src/m2.cs", self.names(made))
        self.assertIn("line\\nbreak.txt", self.names(made))
        self.assertIn("src/gone.cs", text(made + "/deleted.txt"))
        self.assertIn("credentials-x.cs", text(made + "/RESULT.txt"))
        self.assertNotIn(b"staged only", read(made + "/staged-main-folder.patch"))
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertTrue(backup.verify(made))
        run("shasum", "-a", "256", "-c", "SHA256SUMS.txt", cwd=made)

    def test_worktree_without_commits(self):
        self.git("worktree", "add", "-q", "--orphan", "-b", "empty", self.app + "/.claude/worktrees/empty")
        write(self.app + "/.claude/worktrees/empty/first.txt", "first")
        self.assertIn("files/empty/first.txt", self.names(self.make(Drive(self), "small")))

    def test_what_is_not_saved_is_said(self):
        other = self.app + "/.claude/worktrees/other"
        self.git("worktree", "add", "-q", "-b", "other", other)
        self.git("worktree", "add", "-q", "-b", "third", self.app + "/.claude/worktrees/third")
        write(other + "/unique.txt", "unique")
        os.remove(other + "/.git")
        shutil.rmtree(self.app + "/.claude/worktrees/third")
        run("git", "init", "-q", self.work + "/sub")
        self.git("commit", "-q", "--allow-empty", "-m", "sub", at=self.work + "/sub")
        self.git("-c", "protocol.file.allow=always", "submodule", "add", "-q", self.work + "/sub", "module")
        self.notes += "-missing"
        result = text(self.make(Drive(self), "small") + "/RESULT.txt")
        for words in ("lost its connection", "folder is missing", "(submodule) is NOT", "notes of Claude Code were not found"):
            self.assertIn(words, result)

    def test_personal_git_settings_do_not_spoil_the_patch(self):
        for name, value in (("diff.noprefix", "true"), ("color.ui", "always"), ("diff.up.textconv", "tr a-z A-Z <")):
            self.git("config", name, value)
        write(self.top + "/.git/info/attributes", "*.cs diff=up\n")
        made = self.make(Drive(self), "small")
        self.assertIn("staged version", text(made + "/staged-main-folder.patch"))
        with mock.patch.object(backup, "staged_patch", return_value=b"diff --git a/x b/x\nnot a patch\n"):
            self.refused("git apply", self.make, Drive(self, 61))

    def test_keys_in_unpublished_history_stop_the_run(self):
        drive = Drive(self)
        write(self.app + "/src/signing2.pem", "SECRET-CONTENT")
        self.git("stash", "-q", "-u", "--", self.app + "/src/signing2.pem")
        self.refused("looks like a key", self.make, drive)
        self.refused("signing2.pem (commit or stash " + self.git("rev-parse", "--short", "stash"), self.make, drive)
        self.git("stash", "drop", "-q")
        for content in ("x\n" + KEY + "QUJDREVG\n", ("x\n" + KEY + "QUJDREVG\n").encode("utf-16")):
            write(self.app + "/src/innocent.txt", content)
            self.git("stash", "-q", "-u", "--", self.app + "/src/innocent.txt")
            self.refused("private key text", self.make, drive)
            self.git("stash", "drop", "-q")
        self.assertEqual([], [n for n in os.listdir(drive.path) if not n.startswith(".")])

    def test_published_file_with_a_key_like_name_is_no_reason_to_stop(self):
        base = self.git("rev-parse", "HEAD")
        write(self.top + "/public.key", "published")
        self.git("add", "public.key")
        self.git("commit", "-qm", "published", "--", "public.key")
        self.git("update-ref", "refs/remotes/origin/main", "HEAD")
        write(self.top + "/loose.txt", "loose")
        self.git("stash", "-q", "-u", "--", "loose.txt")
        tree_of_merge = self.git("rev-parse", "HEAD^{tree}")
        feature = self.git("commit-tree", base + "^{tree}", "-p", base, "-m", "feature")
        self.git("branch", "merged", self.git("commit-tree", tree_of_merge, "-p", feature, "-p", "HEAD", "-m", "merge main"))
        self.assertNotIn("WARNING", text(self.make(Drive(self), "small") + "/RESULT.txt"))

    def test_key_name_with_the_content_of_another_file(self):
        write(self.app + "/src/b.txt", "same"), write(self.app + "/src/z.p12", "same")
        self.git("stash", "-q", "-u", "--", self.app + "/src/b.txt", self.app + "/src/z.p12")
        self.refused("z.p12", self.make, Drive(self))

    def test_failing_cleanup_does_not_spoil_a_finished_backup(self):
        before = backup.signal.getsignal(backup.signal.SIGINT)
        real = shutil.rmtree

        def fail(path, ignore_errors=False, **k):
            real(path, ignore_errors=True)
            if not ignore_errors:
                raise OSError(1, "cleanup failed")
        write(self.notes + "/obj/kept.md", "note")
        with mock.patch.object(backup.shutil, "rmtree", side_effect=fail):
            made = self.make(Drive(self), "small")
        self.assertEqual(["started", "verified"], self.results())
        self.assertIn("project-notes/obj/kept.md", self.names(made))
        self.assertEqual(before, backup.signal.getsignal(backup.signal.SIGINT))

    def test_test_restore_reads_from_the_drive(self):
        dropped, real = [], backup.forget_cached
        real_git = backup.git

        def watch(folder, *a, **k):
            if a[0] == "clone":
                self.assertEqual("history.bundle", dropped[-1])
                dropped.append("clone")
            return real_git(folder, *a, **k)
        with mock.patch.object(backup, "forget_cached", side_effect=lambda p: dropped.append(os.path.basename(p)) or real(p)), \
                mock.patch.object(backup, "git", side_effect=watch):
            work = os.path.join(self.work, "w")
            os.mkdir(work)
            self.git("bundle", "create", "-q", self.work + "/history.bundle", "--all")
            backup.restore_history(self.work + "/history.bundle", {}, work)
        self.assertEqual(["history.bundle", "clone"], dropped)

    def test_backup_of_a_restored_project(self):
        self.git("update-ref", "refs/backup/stash-0", "HEAD")
        refs = text(self.make(Drive(self), "small") + "/refs.txt")
        self.assertIn("refs/backup/stash-0", refs)
        self.assertIn("refs/backup-2/stash-1", refs)

    def test_changed_file_beside_its_zip_is_copied(self):
        changed = self.app + "/artifacts/local-test/WITH-ZIP/publish/app.exe"
        write(changed, b"PROGRAM" * 1000)       # same name and size as in the ZIP
        self.assertIn("WITH-ZIP/publish/app.exe", self.names(self.make(Drive(self))))

    def test_reading_back_comes_from_the_drive(self):
        drive = Drive(self)
        for number, action in enumerate((backup.copy_file, shutil.copyfile)):       # as the program writes, and as Git writes
            data = os.urandom(MB)
            source, target = write(f"{self.work}/data{number}", data), f"{drive.path}/data{number}"
            action(source, target)
            os.sync()
            self.assertEqual(hashlib.sha256(data).hexdigest(), backup.read_hash(target))
            self.assertEqual(data, read(target))            # now surely in memory
            place = read(drive.image).find(data[:4096])
            self.assertGreater(place, 0)
            with open(drive.image, "r+b") as stream:
                stream.seek(place)
                stream.write(b"damaged!")
            self.assertNotEqual(hashlib.sha256(data).hexdigest(), backup.read_hash(target))

    def test_every_proof_is_needed(self):
        drive, real_check, real_stat, real_git, calls = Drive(self), backup.check_files, os.stat, backup.git, []
        with mock.patch.object(backup, "check_files", side_effect=lambda f, s: dict(list(real_check(f, s).items())[1:])):
            self.refused("not the one that was written", self.make, drive)

        def other_drive(path, *a, **k):
            info = real_stat(path, *a, **k)
            calls.append(path)
            return mock.Mock(st_dev=-1) if path == drive.path and calls.count(path) > 6 else info
        with mock.patch.object(backup.os, "stat", side_effect=other_drive):
            self.refused("disconnected", self.make, drive)

        def broken(folder, *a, **k):
            if a[0] == "fsck":
                raise backup.Failure("git fsck: broken")
            return real_git(folder, *a, **k)
        with mock.patch.object(backup, "git", side_effect=broken):
            self.refused("git fsck", self.make, drive)

    def test_older_backup_is_only_partly_checked(self):
        made = self.make(Drive(self), "small")
        os.remove(self.state + "/backups.jsonl")
        lines = [x for x in text(made + "/SHA256SUMS.txt").splitlines(True) if "refs.txt" not in x]
        write(made + "/SHA256SUMS.txt", "".join(lines))
        write(made + "/RESULT.txt", "RESULT: OK\n")
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertFalse(backup.verify(made))
        os.remove(made + "/RESULT.txt")
        self.refused("RESULT.txt is missing", backup.verify, made)
        write(made + "/SHA256SUMS.txt", "".join(x for x in lines if "worktrees.txt" not in x))
        os.remove(made + "/refs.txt"), os.remove(made + "/worktrees.txt")
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertFalse(backup.verify(made))

    def test_interrupt_at_the_last_moment(self):
        drive, real = Drive(self), os.rename

        def rename(a, b):
            real(a, b)
            os.kill(os.getpid(), backup.signal.SIGINT)
        with mock.patch.object(backup.os, "rename", side_effect=rename):
            self.assertTrue(os.path.isdir(self.make(drive, "small")))
        self.assertEqual(["started", "verified"], self.results())

    def test_key_text_far_inside_a_file(self):
        for place in (0, backup.CHUNK - 10, backup.CHUNK + 5):
            source, target = write(self.work + "/big.txt", b"." * place + KEY.encode() + b"QUJDREVG"), self.work + "/target.txt"
            self.assertIsNone(backup.copy_file(source, target))
            self.assertFalse(os.path.exists(target))
        self.assertIsNotNone(backup.copy_file(write(self.work + "/plain", b"." * (backup.CHUNK * 2 + 3)), target))
        self.assertEqual(backup.CHUNK * 2 + 3, os.path.getsize(target))

    def refused(self, words, action, *arguments, **options):
        with self.assertRaises(backup.Failure) as caught, contextlib.redirect_stdout(io.StringIO()):
            action(*arguments, **options)
        self.assertIn(words, str(caught.exception))

    def test_wrong_destinations(self):
        drive = Drive(self, 20)
        check = backup.check_destination
        self.refused("disk image", check, drive.path, self.top)                       # real facts: a disk image is no backup
        self.refused("internal disk", check, "/", self.top)
        self.refused("no drive is connected", check, "/Volumes/not-connected-selftest", self.top)
        self.refused("no drive is connected", check, self.work, self.top)            # a plain folder
        self.refused("name the drive itself", check, "relative", self.top)
        os.mkdir(drive.path + "/folder")
        self.refused("no drive is connected", check, drive.path + "/folder", self.top)
        link = self.work + "/link"
        os.symlink(drive.path, link)
        self.refused("links", check, link, self.top, drive.facts)
        self.refused("read-only", check, drive.path, self.top, lambda p: {**drive.facts(p), "WritableVolume": False})
        self.refused("internal disk", check, drive.path, self.top, lambda p: {k: v for k, v in drive.facts(p).items() if k != "Internal"})
        self.refused("the disk the project is on", check, drive.path, drive.path, drive.facts)
        self.assertEqual({"folder"}, {n for n in os.listdir(drive.path) if not n.startswith(".")})
        self.assertFalse(os.path.exists(self.state))

    def test_not_enough_space_writes_nothing(self):
        write(self.app + "/artifacts/review/large.bin", os.urandom(25 * MB))
        drive = Drive(self, 20)
        self.refused("not enough space", self.make, drive)
        self.assertEqual([], [n for n in os.listdir(drive.path) if not n.startswith(".")])

    def failing(self, drive, words, first):
        """A run that fails must leave the earlier backup as it was and must not look finished."""
        before = tree(first)
        self.refused(words, self.make, drive)
        self.assertEqual(before, tree(first))
        with contextlib.redirect_stdout(io.StringIO()):
            backup.verify(first)
        finished = [n for n in os.listdir(drive.path) if n.startswith("Passdown-Backup") and not n.endswith(".INCOMPLETE")]
        self.assertEqual([os.path.basename(first)], finished)

    def test_failures_keep_the_earlier_backup(self):
        drive = Drive(self)
        first = self.make(drive)
        real = backup.copy_file

        def fill_up(source, target):
            if "shot.png" in source:
                raise OSError(backup.errno.ENOSPC, "No space left on device", target)
            return real(source, target)

        def interrupt(source, target):
            if "shot.png" in source:
                raise KeyboardInterrupt
            return real(source, target)

        def damage(source, target):
            value = real(source, target)
            if "shot.png" in source:
                with open(target, "r+b") as stream:
                    stream.write(b"!")
            return value
        for words, action in (("the drive is full", fill_up), ("interrupted", interrupt), ("damaged or missing", damage)):
            with mock.patch.object(backup, "copy_file", side_effect=action):
                self.failing(drive, words, first)
        real_bundle = backup.write_bundle

        def forget(top, refs, target, work):
            real_bundle(top, {n: v for n, v in refs.items() if n != "refs/heads/side"}, target, work)

        def cut(top, refs, target, work):
            real_bundle(top, refs, target, work)
            os.truncate(target, os.path.getsize(target) - 30)

        def commit(top, refs, target, work):
            real_bundle(top, refs, target, work)
            self.git("branch", "while-running")
        for words, action in (("not complete", forget), ("git clone", cut), ("changed while the backup ran", commit)):
            with mock.patch.object(backup, "write_bundle", side_effect=action):
                self.failing(drive, words, first)
        self.assertEqual(["started", "verified"] + ["started", "failed"] + ["started", "interrupted"] + ["started", "failed"] * 4, self.results())

    def test_drive_pulled_out(self):
        drive, real, calls = Drive(self), backup.copy_file, []

        def pull(source, target):
            calls.append(source)
            if len(calls) == 4:
                drive.detach()
            return real(source, target)
        with mock.patch.object(backup, "copy_file", side_effect=pull):
            self.refused("NOT usable", self.make, drive)
        self.assertFalse(os.path.exists(drive.path), "something was written to the internal disk instead")
        self.assertEqual(["started", "failed"], self.results())

    def test_existing_folder_is_never_reused(self):
        drive = Drive(self)
        for ending in ("", ".INCOMPLETE"):
            name = f"{drive.path}/Passdown-Backup-2026-01-01-000100-full{ending}"
            os.mkdir(name)
            self.minute = 0
            self.refused("exists; nothing was changed", self.make, drive)
            self.assertEqual([], [n for n in os.listdir(name) if not n.startswith("._")])
            os.rmdir(name)

    def test_damaged_backup_is_found(self):
        drive = Drive(self)
        made = self.make(drive, "small")
        shot = next(os.path.join(made, f) for f in self.files(made) if f.endswith("shot.png"))
        data = read(shot)
        write(shot, data[:-1] + b"?")
        self.refused("damaged or missing", backup.verify, made)
        os.remove(shot)
        self.refused("damaged or missing", backup.verify, made)
        write(shot, data)
        with contextlib.redirect_stdout(io.StringIO()):
            backup.verify(made)
        whole = text(made + "/SHA256SUMS.txt")
        for shorter in (whole[:-20], "".join(whole.splitlines(True)[:-1])):
            write(made + "/SHA256SUMS.txt", shorter)
            self.refused("damaged", backup.verify, made)
        write(made + "/SHA256SUMS.txt", "nonsense\n")
        self.refused("damaged", backup.verify, made)
        os.remove(made + "/SHA256SUMS.txt")
        self.refused("cannot be read", backup.verify, made)
        self.refused("is the drive connected", backup.verify, "/Volumes/not-connected-selftest/x")
        os.rename(made, made + ".INCOMPLETE")
        self.refused("never finished", backup.verify, made + ".INCOMPLETE")

    def test_question_plan_and_warnings(self):
        drive = Drive(self)
        inner = self.app + "/src/inner"
        run("git", "init", "-q", inner)
        write(inner + "/f", "x")
        self.refused("stopped by you", self.make, drive, ask=lambda: False)
        self.assertIsNone(self.make(drive, plan_only=True))
        self.assertIn("another Git repository", self.shown)
        self.assertEqual([], [n for n in os.listdir(drive.path) if not n.startswith(".")])
        self.assertIn("another Git repository", text(self.make(drive, "small") + "/RESULT.txt"))

    def test_a_file_that_keeps_changing_stops_the_run(self):
        source, real = write(self.work + "/busy", b"1"), os.fsync

        def edit(number):
            with open(source, "ab") as stream:
                stream.write(b"1")
            real(number)
        with mock.patch.object(backup.os, "fsync", side_effect=edit):
            self.refused("keeps changing", backup.copy_file, source, self.work + "/t")


class Conversation(Base):
    def talk(self, *answers, drives=(("/Volumes/One", {"FilesystemName": "ExFAT"}),)):
        shown = io.StringIO()
        with mock.patch("builtins.input", side_effect=list(answers)), mock.patch.object(backup, "external_drives", return_value=list(drives)), \
                mock.patch.object(backup, "back_up", return_value="/Volumes/One/b") as made, mock.patch.object(backup, "verify") as checked, \
                mock.patch.object(backup.signal, "signal"), contextlib.redirect_stdout(shown):
            return backup.main([]), made.call_args, checked.call_args, shown.getvalue()

    def test_double_click_dialog(self):
        code, made, _, shown = self.talk("2", "1")
        self.assertEqual((0, ("full", "/Volumes/One")), (code, made.args[:2]))
        self.assertIn("NOT encrypted", shown)
        self.assertIn("RESULT: OK", shown)
        for answers in ((""), ("1", ""), ("9",), ("1", "2")):
            code, made, _, shown = self.talk(*(answers or ("",)))
            self.assertEqual((1, None), (code, made))
            self.assertIn("RESULT: FAILED", shown)
        self.assertIn("no external drive is connected", self.talk("1", drives=())[3])
        self.assertIn("no finished backup is on record", self.talk("3")[3])
        write(self.state + "/backups.jsonl", '{"folder": "/Volumes/One/old", "result": "verified"}\n{"folder": "/Volumes/One/new", "result": "failed"}\n')
        self.assertEqual("/Volumes/One/old", self.talk("3")[2].args[0])

    def test_only_real_external_drives_are_offered(self):
        listed = {"AllDisksAndPartitions": [{"Partitions": [{"MountPoint": "/Volumes/Usb"}, {}]}, {"APFSVolumes": [{"MountPoint": "/Volumes/Image"}]},
                                            {"MountPoint": "/private/var/run/simulator"}]}

        def check(path, project):
            if path != "/Volumes/Usb":
                raise backup.Failure("no")
            return {}
        with mock.patch.object(backup.subprocess, "run", return_value=mock.Mock(stdout=plistlib.dumps(listed))), \
                mock.patch.object(backup, "check_destination", side_effect=check) as checked:
            self.assertEqual([("/Volumes/Usb", {})], backup.external_drives())
        self.assertNotIn("/private/var/run/simulator", [c.args[0] for c in checked.call_args_list])


def everything():
    """Each test in its own process, four at a time: most of the time is spent waiting for virtual drives."""
    names = [f"{case.__name__}.{name}" for case in (Report, Backup, Conversation) for name in unittest.defaultTestLoader.getTestCaseNames(case)]
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        done = list(pool.map(lambda n: subprocess.run([sys.executable, __file__, n], capture_output=True, text=True), names))
    failed = [(n, d) for n, d in zip(names, done) if d.returncode or "Ran 1 test" not in d.stderr]
    for name, result in failed:
        print(f"FAILED {name}\n{result.stdout}{result.stderr}")
    print(f"storage-tools selftest: {len(names) - len(failed)} of {len(names)} passed")
    return 1 if failed else 0


if __name__ == "__main__":
    if sys.platform != "darwin":
        sys.exit("storage-tools selftest: macOS only")
    if len(sys.argv) == 1:
        sys.exit(everything())
    unittest.main()
