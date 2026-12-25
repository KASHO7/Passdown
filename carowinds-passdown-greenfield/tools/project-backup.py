#!/usr/bin/env python3
"""Backs up this project to an external drive and proves the copy. macOS. Started by the owner, normally by double-clicking
"Start Project Backup.command", because macOS lets the Terminal, not Claude, open external drives.

  tools/project-backup.py                          asks for everything
  tools/project-backup.py small|full --to /Volumes/<drive>      add --plan to see only what would be copied
  tools/project-backup.py verify <backup folder>   checks an existing backup again

small  Git history, unpublished and unique working files, project notes, evidence; no program packages
full   the same and all release and test packages

Each run makes ONE new folder on the drive, named ....INCOMPLETE until every file was read back and the Git history was restored
from it. It never lists, opens, changes or deletes anything else there, never deletes an older backup, and changes nothing in the
project. Files that look like keys, credentials or databases are left out without being opened. See docs/storage-and-backup.md.
"""
import datetime, errno, fcntl, fnmatch, hashlib, json, os, plistlib, re, shutil, signal, subprocess, sys, tempfile, zipfile, zlib

CHUNK = 1 << 22
SPARE = 256 << 20                # kept free beside the calculated need
# Never opened: the name alone is enough to leave them out.
SECRET = ("*.pem", "*.key", "*.pfx", "*.p12", "*.p8", "*.snk", "*.jks", "*.keystore", "*.keychain*", "*.kdbx", "id_rsa*", "id_dsa*", "id_ecdsa*",
          "id_ed25519*", ".env", ".env.*", "*.env", ".netrc", ".npmrc", ".git-credentials", "credentials*", "secrets*", ".mcp.json", "settings.local.json",
          "nuget.config")
OPERATIONAL = ("*.db", "*.db-*", "*.sqlite", "*.sqlite-*", "*.sqlite3", "*.sqlite3-*", "*-wal", "*-shm", "*.dmp")
PROGRAMS = ("*.zip", "*.exe", "*.dll", "*.pdb", "*.so", "*.dylib", "*.nupkg", "*.pkg", "*.dmg")
KEY_TEXT = re.compile(rb"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY(?: BLOCK)?-----(?:\\[nr]|\s)+[A-Za-z0-9+/=]{4}")


class Failure(Exception):
    """Ends the run with a clear message."""


def matches(name, patterns):
    return any(fnmatch.fnmatchcase(name.lower(), p) for p in patterns)


def git(folder, *arguments, data=None, binary=False):
    environment = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
    environment.update(GIT_OPTIONAL_LOCKS="0", LC_ALL="C")
    done = subprocess.run(["git", "-C", folder, *arguments], input=data, capture_output=True, env=environment)
    if done.returncode:
        raise Failure(f"git {arguments[0]}: {done.stderr.decode(errors='replace').strip()[-300:] or 'failed'}")
    return done.stdout if binary else done.stdout.decode(errors="surrogateescape")


# ---- the destination -------------------------------------------------------------------------------------------------------

def disk_facts(path):
    """What macOS says about the disk that is mounted at path. Reads no file on it."""
    done = subprocess.run(["diskutil", "info", "-plist", path], capture_output=True)
    try:
        facts = plistlib.loads(done.stdout)
    except Exception:
        facts = {}
    if done.returncode or "MountPoint" not in facts:
        raise Failure(f"macOS does not know a disk at {path}")
    return facts


def external_drives():
    done = subprocess.run(["diskutil", "list", "-plist", "external"], capture_output=True)
    try:
        listed = plistlib.loads(done.stdout)["AllDisksAndPartitions"]
    except Exception:
        return []
    mounts = [v.get("MountPoint") for d in listed for v in [d] + d.get("Partitions", []) + d.get("APFSVolumes", [])]
    found = []
    for mount in dict.fromkeys(m for m in mounts if m and os.path.dirname(m) == "/Volumes"):
        try:
            found.append((mount, check_destination(mount, None)))
        except Failure:
            pass
    return found


def check_destination(path, project, facts_of=disk_facts):
    """Accepts only the top of a writable external drive. Everything uncertain is refused."""
    if not path or not os.path.isabs(path) or os.path.realpath(path) != path:
        raise Failure("name the drive itself, like /Volumes/<name>; links and relative paths are refused")
    if not os.path.ismount(path):
        raise Failure(f"no drive is connected at {path}")
    facts = facts_of(path)
    if facts["MountPoint"] != path:
        raise Failure(f"{path} is not the top of a drive")
    if facts.get("Internal") is not False:
        raise Failure(f"{path} is on the internal disk; a copy there is not a backup")
    if facts.get("BusProtocol") in (None, "", "Disk Image"):
        raise Failure(f"{path} is a disk image or of unknown kind, not an external drive")
    if not facts.get("WritableVolume"):
        raise Failure(f"{path} is read-only")
    if project and os.stat(path).st_dev == os.stat(project).st_dev:
        raise Failure(f"{path} is the disk the project is on")
    return facts


def encrypted(facts):
    return bool(facts.get("Encryption") or facts.get("FileVault"))


# ---- what to copy ----------------------------------------------------------------------------------------------------------

class Plan:
    def __init__(self):
        self.files, self.left_out, self.warnings, self.taken = [], [], [], set()

    def add(self, source, target, size):
        key = target.lower()     # most external drives do not tell upper and lower case apart
        if key in self.taken:
            raise Failure(f"two files would get the same name on the drive: {target}")
        self.taken.add(key)
        self.files.append((source, target, size))

    def leave(self, target, why, size=0):
        self.left_out.append((why, target, size))


def zip_contents(path, cache):
    if path not in cache:
        try:
            with zipfile.ZipFile(path) as archive:
                cache[path] = {(os.path.basename(i.filename), i.file_size, i.CRC) for i in archive.infolist() if not i.is_dir()}
        except (OSError, zipfile.BadZipFile):
            cache[path] = set()  # proves nothing, so the unpacked files are copied
    return cache[path]


def checksum(path):
    value = 0
    with open(path, "rb") as stream:
        while block := stream.read(CHUNK):
            value = zlib.crc32(block, value)
    return value


def unpacked_from(artifacts, parts):
    """The ZIPs that may hold the same content as this file of an unpacked package; None for any other file."""
    if parts[0] == "release-staging" and len(parts) > 2:
        found = [os.path.join(artifacts, "releases", parts[1] + ".zip")]
    elif parts[0] == "local-test" and len(parts) > 3 and parts[2] in ("publish", "staging"):
        folder = os.path.join(artifacts, *parts[:2])
        found = [os.path.join(folder, f) for f in sorted(os.listdir(folder)) if f.endswith(".zip")]
    else:
        return None
    return [f for f in found if os.path.isfile(f)]


def consider(plan, source, target, relative, kind, ignored, cache, application=""):
    """Decides about one file. Anything not named here is copied."""
    name = os.path.basename(source)
    if name == ".DS_Store" or name.startswith("._"):
        return
    try:
        if os.path.islink(source):
            return plan.leave(target, "link, not followed")
        if not os.path.isfile(source):
            return plan.leave(target, "not a normal file, or gone")
        size = os.path.getsize(source)
    except OSError as error:
        raise Failure(f"cannot read {source}: {error.strerror}")
    if matches(name, SECRET + OPERATIONAL) and not ignored:
        plan.warnings.append(f"not saved because of its name, although Git does not ignore it: {target}")
    if matches(name, SECRET):
        return plan.leave(target, "may be a key or credentials (not opened)", size)
    if matches(name, OPERATIONAL):
        return plan.leave(target, "database or memory dump, may hold real data (not opened)", size)
    prefix = os.path.join(application, "artifacts") + os.sep if application else "artifacts" + os.sep
    if relative.startswith(prefix):
        parts = relative[len(prefix):].split(os.sep)
        root = source[:len(source) - len(relative) + len(prefix) - 1]
        zips = unpacked_from(root, parts)
        if kind == "small":
            if zips is not None or matches(name, PROGRAMS) or parts[0] in ("placement-sync-check", "placement-sync-preview"):
                return plan.leave(target, "program package (in the full backup)", size)
        elif zips and any((name, size, checksum(source)) in zip_contents(z, cache) for z in zips):
            return plan.leave(target, "unpacked copy; the same content is in its ZIP, which is copied", size)
    elif ignored and {"bin", "obj"} & set(relative.split(os.sep)[:-1]):
        return plan.leave(target, "build output, can be built again", size)
    elif ignored and kind == "small" and matches(name, PROGRAMS):
        return plan.leave(target, "program package (in the full backup)", size)
    plan.add(source, target, size)


def worktrees(start):
    """Main checkout first: (path, short name, commit, branch or None)."""
    found, item = [], {}
    for line in git(start, "worktree", "list", "--porcelain", "-z").split("\0"):
        if line:
            key, _, value = line.partition(" ")
            item[key] = value
        elif item:
            found.append(item)
            item = {}
    result, used = [], set()
    for i, w in enumerate(found):
        name = "main-folder" if i == 0 else re.sub(r"[^A-Za-z0-9._-]", "_", os.path.basename(w["worktree"]))
        while name.lower() in used:
            name += "_"
        used.add(name.lower())
        result.append((w["worktree"], name, w.get("HEAD"), w.get("branch"), "prunable" in w))
    return result


def make_plan(top, trees, kind, notes):
    plan, cache = Plan(), {}
    registered = {os.path.realpath(t[0]) for t in trees}
    for path, name, _, _, gone in trees:
        if gone or not os.path.isdir(path):
            plan.warnings.append(f"worktree {name} is registered but its folder is missing; its branch is in the Git history")
            continue
        application = "carowinds-passdown-greenfield" if os.path.isdir(os.path.join(path, "carowinds-passdown-greenfield")) else ""
        listed = lambda *a: [x for x in git(path, *a).split("\0") if x]
        ignored = set(listed("ls-files", "-z", "-o", "-i", "--exclude-standard"))
        changed = listed("diff", "--name-only", "-z", "--no-renames", "--diff-filter=d", "HEAD")
        # A file staged but then removed or edited exists only in the index; the staged patch keeps that version.
        for relative in dict.fromkeys(changed + listed("ls-files", "-z", "-o")):
            source = os.path.join(path, relative)
            if relative.endswith("/"):
                if os.path.realpath(source) not in registered:
                    plan.warnings.append(f"another Git repository inside {name} is NOT backed up: {relative}")
                    plan.leave(f"files/{name}/{relative}", "another Git repository")
                continue
            consider(plan, source, f"files/{name}/{relative}", relative, kind, relative in ignored, cache, application)
    if notes and os.path.isdir(notes):
        for folder, folders, files in os.walk(notes, onerror=stop_unreadable):
            folders[:] = sorted(f for f in folders if not os.path.islink(os.path.join(folder, f)))
            for f in sorted(files):
                source = os.path.join(folder, f)
                relative = os.path.relpath(source, notes)
                consider(plan, source, f"project-notes/{relative}", relative, kind, False, cache)
    return plan


def stop_unreadable(error):
    raise Failure(f"cannot read {error.filename}: {error.strerror}")


# ---- Git history -----------------------------------------------------------------------------------------------------------

def references(repository):
    lines = git(repository, "for-each-ref", "--format=%(objectname) %(refname) %(symref)").splitlines()
    return {parts[1]: parts[0] for parts in (line.split(" ") for line in lines) if len(parts) < 3 or not parts[2]}


def write_bundle(top, trees, target, work):
    """Bundles all refs, and also every stash entry and every commit a worktree stands on without a branch. The project is only read."""
    common = os.path.realpath(os.path.join(top, git(top, "rev-parse", "--git-common-dir").strip()))
    if os.path.exists(os.path.join(common, "shallow")):
        raise Failure("this repository holds only part of its history (shallow clone)")
    helper = os.path.join(work, "helper.git")
    git(work, "init", "-q", "--bare", helper)
    with open(os.path.join(helper, "objects", "info", "alternates"), "w") as stream:
        stream.write(os.path.join(common, "objects") + "\n")
    refs = references(top)
    refs.pop("refs/stash", None)
    for number, commit in enumerate(git(top, "stash", "list", "--format=%H").split()):
        refs[f"refs/backup/stash-{number}"] = commit
    for _, name, commit, branch, _ in trees:
        if commit and not branch and set(commit) != {"0"}:
            refs[f"refs/backup/worktree-{name}"] = commit
    if not refs:
        raise Failure("the repository has no commits")
    git(helper, "update-ref", "--stdin", data="".join(f"create {n} {v}\n" for n, v in refs.items()).encode(errors="surrogateescape"))
    git(helper, "bundle", "create", "-q", target, "--all")
    return refs


def restore_history(bundle, refs, work):
    """Clones from the bundle on the drive into a temporary folder and compares. Returns the number of commits."""
    clone = os.path.join(work, "restored.git")
    git(work, "clone", "-q", "--mirror", bundle, clone)
    git(clone, "fsck", "--full", "--no-dangling")
    restored = references(clone)
    wrong = [n for n, v in refs.items() if restored.get(n) != v]
    if wrong:
        raise Failure(f"Git history on the drive is not complete: {', '.join(wrong[:5])}")
    return int(git(clone, "rev-list", "--all", "--count"))


# ---- copying and proving ---------------------------------------------------------------------------------------------------

def copy_file(source, target):
    """Copies one file and returns its hash; None when it holds private key text, in which case nothing is written."""
    for attempt in range(2):
        value = hashlib.sha256()
        with open(source, "rb") as reading:
            before, tail = os.fstat(reading.fileno()), b""
            block = reading.read(CHUNK)
            if KEY_TEXT.search(block):
                return None
            with open(target, "xb" if attempt == 0 else "wb") as writing:
                while block:
                    value.update(block)
                    writing.write(block)
                    tail, block = block[-200:], reading.read(CHUNK)
                    if KEY_TEXT.search(tail + block[:CHUNK]):
                        writing.truncate(0)
                        break
                else:
                    tail = None
                writing.flush()
                os.fsync(writing.fileno())
            if tail is not None and block:
                os.remove(target)   # the file this very run has just begun
                return None
            after = os.stat(source)
        if (before.st_size, before.st_mtime_ns, before.st_ino) == (after.st_size, after.st_mtime_ns, after.st_ino):
            return value.hexdigest()
    raise Failure(f"{source} keeps changing while it is copied; close what is writing to it and start again")


def read_hash(path):
    value = hashlib.sha256()
    with open(path, "rb") as stream:
        if hasattr(fcntl, "F_NOCACHE"):
            fcntl.fcntl(stream.fileno(), fcntl.F_NOCACHE, 1)
        elif sys.platform == "darwin":
            fcntl.fcntl(stream.fileno(), 48, 1)  # read from the drive, not from memory
        while block := stream.read(CHUNK):
            value.update(block)
    return value.hexdigest()


def check_files(folder, say):
    """Reads every listed file back from the drive. Returns their number."""
    listed = {}
    try:
        with open(os.path.join(folder, "SHA256SUMS.txt"), encoding="utf-8", errors="surrogateescape", newline="\n") as stream:
            for line in stream.read().split("\n")[:-1]:
                value, separator, name = line.partition("  ")
                if not re.fullmatch("[0-9a-f]{64}", value) or not separator or name.startswith("/") or ".." in name.split("/"):
                    raise Failure("the list SHA256SUMS.txt is damaged")
                listed[name] = value
    except OSError as error:
        raise Failure(f"the list SHA256SUMS.txt cannot be read: {error.strerror}")
    wrong = []
    for number, (name, value) in enumerate(listed.items(), 1):
        try:
            if read_hash(os.path.join(folder, name)) != value:
                wrong.append(f"DIFFERENT {name}")
        except FileNotFoundError:
            wrong.append(f"MISSING {name}")
        if number % 1000 == 0:
            print(f"  checked {number} of {len(listed)}", flush=True)
    for line in wrong[:20]:
        say("  " + line)
    if wrong:
        raise Failure(f"{len(wrong)} of {len(listed)} files on the drive are damaged or missing")
    if not listed:
        raise Failure("the list SHA256SUMS.txt is empty")
    return listed


def verify(folder, say=print):
    """Checks an existing backup. Reads only."""
    folder = os.path.abspath(folder)
    if not os.path.isdir(folder):
        raise Failure(f"no backup folder at {folder}; is the drive connected?")
    if folder.endswith(".INCOMPLETE"):
        raise Failure("this backup was never finished")
    listed = check_files(folder, say)
    bundles = [n for n in listed if "/" not in n and n.endswith(".bundle")]
    if len(bundles) != 1:
        raise Failure("the backup has no Git history")
    refs = {}
    if "refs.txt" in listed:
        with open(os.path.join(folder, "refs.txt"), encoding="utf-8", errors="surrogateescape") as stream:
            refs = dict(reversed(line.split(" ", 1)) for line in stream.read().splitlines())
    else:
        say("  this older backup has no list of branches; the history is checked without comparing it")
    with tempfile.TemporaryDirectory(prefix="passdown-restore-") as work:
        commits = restore_history(os.path.join(folder, bundles[0]), refs, work)
    say(f"read back and equal: {len(listed)} files; Git history restored: {commits} commits")
    return len(listed), commits


def state_folder():
    return os.environ.get("CAROWINDS_STATE_DIR") or os.path.expanduser("~/.cache/carowinds-passdown")


def record(**item):
    """One line per attempt on this computer; tools/storage-report.py reads it. A backup does not fail because of it."""
    try:
        os.makedirs(state_folder(), exist_ok=True)
        with open(os.path.join(state_folder(), "backups.jsonl"), "a", encoding="utf-8") as stream:
            stream.write(json.dumps(item) + "\n")
    except OSError as error:
        print(f"note: the record on this computer could not be written: {error.strerror}")


def needed_space(plan, history, unit):
    return sum((size + unit - 1) // unit * unit + unit for _, _, size in plan.files) + history + SPARE


def summarize(plan, kind):
    print(f"\n{kind.capitalize()} backup: {len(plan.files)} files, {sum(s for _, _, s in plan.files) / (1 << 30):.2f} GB, and the complete Git history")
    reasons = {}
    for why, _, size in plan.left_out:
        count, bytes_ = reasons.get(why, (0, 0))
        reasons[why] = (count + 1, bytes_ + size)
    for why, (count, bytes_) in sorted(reasons.items()):
        print(f"  left out: {count} files, {bytes_ / (1 << 30):.2f} GB: {why}")
    for warning in plan.warnings:
        print("  WARNING: " + warning)


def back_up(kind, drive, start, facts_of=disk_facts, notes=None, now=None, ask=None, plan_only=False, spare=None):
    now = now or datetime.datetime.now()
    trees = worktrees(start)
    top = trees[0][0]
    facts = check_destination(drive, top, facts_of)
    if notes is None:
        notes = os.path.expanduser("~/.claude/projects/" + re.sub(r"[^A-Za-z0-9]", "-", top) + "/memory")
    print("Looking at the project ...", flush=True)
    plan = make_plan(top, trees, kind, notes)
    summarize(plan, kind)
    if not encrypted(facts):
        print("  NOTE: this drive is not encrypted. Anyone who has it can read the backup.")
    history = sum(os.path.getsize(os.path.join(r, f)) for r, _, fs in os.walk(os.path.join(git(top, "rev-parse", "--absolute-git-dir").strip(), "objects")) for f in fs)
    disk = os.statvfs(drive)
    need = needed_space(plan, history, max(disk.f_frsize, disk.f_bsize if disk.f_bsize <= 1 << 20 else 0, 4096)) - SPARE + (SPARE if spare is None else spare)
    free = disk.f_bavail * disk.f_frsize
    print(f"  needs at most about {need / (1 << 30):.1f} GB; free on the drive: {free / (1 << 30):.1f} GB")
    if need > free:
        raise Failure("not enough space on the drive; nothing was written. Older backups are never deleted by this program")
    if plan_only:
        return None
    if ask and not ask():
        raise Failure("stopped by you; nothing was written")
    final = os.path.join(drive, f"Passdown-Backup-{now:%Y-%m-%d-%H%M%S}-{kind}")
    folder = final + ".INCOMPLETE"
    if os.path.lexists(final) or os.path.lexists(folder):
        raise Failure("a backup with this name exists; nothing was changed. Try again")
    check_destination(drive, top, facts_of)     # still the same drive after the question
    device = os.stat(drive).st_dev
    base = dict(time=now.isoformat(timespec="seconds"), kind=kind, folder=final)
    record(**base, result="started")
    outcome, text = "failed", []

    def say(line):
        print(line, flush=True)
        text.append(line)

    try:
        with tempfile.TemporaryDirectory(prefix="passdown-backup-") as work:
            os.mkdir(folder)
            sums, made, copied, held = {}, {folder}, 0, []

            def write(name, content):
                data = content.encode("utf-8", "surrogateescape")
                with open(os.path.join(folder, name), "xb") as stream:
                    stream.write(data)
                    stream.flush()
                    os.fsync(stream.fileno())
                sums[name] = hashlib.sha256(data).hexdigest()

            print("Copying ...", flush=True)
            for number, (source, target, _) in enumerate(plan.files, 1):
                if os.stat(drive).st_dev != device:
                    raise Failure("the drive was disconnected")
                path = os.path.join(folder, target)
                if os.path.dirname(path) not in made:
                    os.makedirs(os.path.dirname(path), exist_ok=True)
                    made.add(os.path.dirname(path))
                value = copy_file(source, path)
                if value is None:
                    held.append(("contains private key text", target, 0))
                else:
                    sums[target], copied = value, copied + 1
                if number % 500 == 0:
                    print(f"  copied {number} of {len(plan.files)}", flush=True)
            for path, name, _, _, gone in trees:
                if not gone and os.path.isdir(path):
                    patch = git(path, "diff", "--cached", "--binary", "--no-ext-diff", "--", ".",
                                *(f":(exclude,icase,glob)**/{p}" for p in SECRET + OPERATIONAL), binary=True)
                    if patch and KEY_TEXT.search(patch.replace(b"\n+", b"\n")):
                        held.append(("contains private key text", f"staged-{name}.patch", 0))
                    elif patch:
                        write(f"staged-{name}.patch", patch.decode("utf-8", "surrogateescape"))
            print("Saving the Git history ...", flush=True)
            refs = write_bundle(top, trees, os.path.join(folder, "history.bundle"), work)
            sums["history.bundle"] = read_hash(os.path.join(folder, "history.bundle"))
            write("refs.txt", "".join(f"{v} {n}\n" for n, v in sorted(refs.items())))
            write("worktrees.txt", "".join(f"{name}\t{commit}\t{branch or 'no branch'}\t{path}\n" for path, name, commit, branch, _ in trees))
            write("left-out.txt", "".join(f"{why}\t{size}\t{target}\n" for why, target, size in sorted(plan.left_out + held)))
            write("README.txt", README)
            with open(os.path.join(folder, "SHA256SUMS.txt"), "x", encoding="utf-8", errors="surrogateescape", newline="\n") as stream:
                stream.writelines(f"{v}  {n}\n" for n, v in sorted(sums.items()))
                stream.flush()
                os.fsync(stream.fileno())
            os.sync()
            print("Reading everything back from the drive ...", flush=True)
            listed = check_files(folder, say)
            if listed != sums:
                raise Failure("the list on the drive is not the one that was written")
            commits = restore_history(os.path.join(folder, "history.bundle"), refs, work)
            if references(top) != {n: v for n, v in refs.items() if not n.startswith("refs/backup/")} | ({"refs/stash": refs["refs/backup/stash-0"]} if "refs/backup/stash-0" in refs else {}):
                raise Failure("a branch changed while the backup ran; start again when nothing else works on the project")
            say(f"{kind} backup of {now:%Y-%m-%d %H:%M}: {copied} project files; {len(listed)} files read back and equal; Git history restored from the drive: {len(refs)} refs, {commits} commits")
            for why, target, _ in held:
                say(f"left out, {why}: {target}")
            for warning in plan.warnings:
                say("WARNING: " + warning)
            with open(os.path.join(folder, "RESULT.txt"), "x", encoding="utf-8") as stream:
                stream.write("\n".join(text) + "\nRESULT: VERIFIED\n")
                stream.flush()
                os.fsync(stream.fileno())
            if os.path.lexists(final):
                raise Failure("a backup with the final name appeared meanwhile")
            os.rename(folder, final)
            os.sync()
            if not os.path.isfile(os.path.join(final, "RESULT.txt")):
                raise Failure("the finished backup cannot be found under its final name")
        outcome = "verified"
        record(**base, result=outcome, files=len(listed), commits=commits, refs={n: v for n, v in refs.items() if not n.startswith("refs/backup/")}, warnings=len(plan.warnings))
        return final
    except KeyboardInterrupt:
        outcome = "interrupted"
        raise Failure("interrupted. " + LEFTOVER)
    except Failure as failure:
        raise Failure(f"{failure}. {LEFTOVER}")
    except OSError as error:
        reason = "the drive is full" if error.errno == errno.ENOSPC else f"{error.strerror} ({error.filename or drive})"
        raise Failure(f"{reason}. {LEFTOVER}")
    finally:
        if outcome != "verified":
            record(**base, result=outcome)


LEFTOVER = "This backup is NOT usable. What was copied stays in a folder ending in .INCOMPLETE, which you may delete yourself. Earlier backups were not touched"

README = """Backup of the Passdown project, made by tools/project-backup.py.

history.bundle   the complete Git history:    git clone --mirror history.bundle passdown.git
                 refs/backup/... hold stashes and worktree commits without a branch
files/           files Git does not hold, and edited files, one folder per worktree
staged-*.patch   changes that were staged:    git apply --index <file>
project-notes/   working notes
worktrees.txt    which worktree stood on which commit;   left-out.txt   what is not here, and why

Check every file:   shasum -a 256 -c SHA256SUMS.txt
Only a folder with RESULT.txt and without .INCOMPLETE in its name is complete.
The backup may contain work records: keep it private.
"""


# ---- talking to the owner --------------------------------------------------------------------------------------------------

def choose(question, options):
    print("\n" + question)
    for number, option in enumerate(options, 1):
        print(f"  {number}  {option}")
    answer = input("Type the number and press Return (anything else stops): ").strip()
    if not answer.isdigit() or not 1 <= int(answer) <= len(options):
        raise Failure("stopped by you; nothing was written")
    return int(answer) - 1


def interactive(start):
    print("Passdown project backup\n\nIt makes one new folder on the drive you choose and touches nothing else there.")
    what = choose("What do you want to do?", ["Small backup: history, unpublished work, notes, evidence (before a merge or cleanup)",
                                              "Full backup: the same and all packages (after a release)", "Check the last finished backup again"])
    if what == 2:
        try:
            with open(os.path.join(state_folder(), "backups.jsonl"), encoding="utf-8") as stream:
                folders = [i["folder"] for i in map(json.loads, stream) if i["result"] == "verified"]
        except (OSError, ValueError, KeyError):
            folders = []
        if not folders:
            raise Failure("no finished backup is on record on this computer")
        print(f"Checking {folders[-1]} ...", flush=True)
        verify(folders[-1])
        return
    drives = external_drives()
    if not drives:
        raise Failure("no external drive is connected; nothing was written")
    chosen = choose("Which drive?", [f"{os.path.basename(m)}: {f.get('FilesystemName') or f.get('FilesystemType')}, {'encrypted' if encrypted(f) else 'NOT encrypted'}" for m, f in drives])
    print("\nBackup folder: " + str(back_up(("small", "full")[what], drives[chosen][0], start, ask=lambda: input("\nType yes to start: ").strip().lower() == "yes")))


def main(arguments):
    def stop(*_):
        raise KeyboardInterrupt
    for name in (signal.SIGTERM, signal.SIGHUP):
        signal.signal(name, stop)
    start = os.path.dirname(os.path.abspath(__file__))
    try:
        if not arguments:
            interactive(start)
        elif arguments[0] == "verify" and len(arguments) == 2:
            verify(arguments[1])
        elif arguments[0] in ("small", "full") and arguments[1:2] == ["--to"] and len(arguments) in (3, 4) and arguments[3:] in ([], ["--plan"]):
            made = back_up(arguments[0], arguments[2], start, plan_only=arguments[3:] == ["--plan"])
            if made is None:
                print("\nPlan only: nothing was written.")
                return 0
            print("\nBackup folder: " + made)
        else:
            print(__doc__)
            return 2
    except (Failure, OSError, KeyboardInterrupt, EOFError) as problem:
        print(f"\nRESULT: FAILED - {problem if str(problem) else 'interrupted; nothing was finished'}")
        return 1
    print("RESULT: OK - complete and verified")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
