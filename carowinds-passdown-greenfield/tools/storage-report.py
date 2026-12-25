#!/usr/bin/env python3
"""Shows where the storage of this project goes. macOS only, read-only: it changes nothing and has no option to delete.

  tools/storage-report.py               the report (a few seconds)

It looks at the main checkout with its worktrees, and at the temporary copies named in the inventory
(artifacts/maintenance/temporary-copies.tsv in the main checkout). Nothing else on the computer is scanned, and no other file is
opened: sizes come from file information only. Lines of the inventory: date, task, absolute path, kind (copy, dump or other), note;
separated by tabs, "#" starts a comment.

Sizes, never to be mixed:
  apparent     length of the files
  allocated    what `du` adds up; blocks shared by APFS clones count once per file
  counted once the same, with every clone family counted once
  recoverable  only families whose files are ALL in the group; the rest would stay in use elsewhere
Files with the same content do NOT share blocks by themselves; only clones do. All sizes except free space are estimates.
See docs/storage-and-backup.md.
"""
import collections, ctypes, datetime, json, os, stat, struct, subprocess, sys

GB = 1 << 30
LARGE = GB                       # a single file worth naming
WARN_FREE, WARN_PROJECT, WARN_COPIES, WARN_DAYS = 40 * GB, 20 * GB, 2, 30
TEMPORARY = ("copy", "dump", "build", "unpacked")
LABELS = {
    "copy": "Temporary items in the inventory", "dump": "Memory dumps", "build": "Build output (bin, obj)",
    "unpacked": "Unpacked packages that also have a ZIP", "packages": "Release and test packages", "evidence": "Evidence and other artifacts",
    "worktrees": "Source of the extra worktrees", "git": "Git history", "source": "Source and documents of the main folder"}


class _List(ctypes.Structure):
    _fields_ = [("count", ctypes.c_ushort), ("reserved", ctypes.c_uint16)] + [(n, ctypes.c_uint32) for n in ("common", "volume", "directory", "file", "fork")]


def _libc():
    try:
        library = ctypes.CDLL(None, use_errno=True)
        return library if sys.platform == "darwin" and hasattr(library, "getattrlist") else None
    except OSError:
        return None


LIBC = _libc()


def clone_facts(path):
    """(bytes only this file uses, clone family, members of the family), or None when macOS does not say."""
    if LIBC is None:
        return None
    # ATTR_CMNEXT_PRIVATESIZE 0x8, CLONEID 0x100, CLONE_REFCNT 0x1000; FSOPT_NOFOLLOW 0x1, FSOPT_ATTR_CMN_EXTENDED 0x20.
    wanted, buffer = _List(5, 0, 0, 0, 0, 0, 0x8 | 0x100 | 0x1000), ctypes.create_string_buffer(64)
    if LIBC.getattrlist(os.fsencode(path), ctypes.byref(wanted), buffer, 64, 0x21):
        return None
    length, private, family, members = struct.unpack_from("<IqQI", buffer)
    return (private, family, members) if length >= 24 and private >= 0 and family else None


class Entry:
    __slots__ = ("path", "group", "apparent", "allocated", "private", "family", "members", "links", "changed")


def measure(path, group, info):
    entry, facts = Entry(), clone_facts(path)
    entry.path, entry.group, entry.changed = path, group, info.st_mtime
    entry.apparent, entry.allocated = info.st_size, info.st_blocks * 512
    entry.links = (info.st_dev, info.st_ino, info.st_nlink)
    entry.private, entry.family, entry.members = facts or (None, None, None)
    return entry


def walk(folder, group_of, entries, problems, skip=()):
    """Collects every file below folder. Links are not followed and other disks are not entered."""
    try:
        device = os.lstat(folder).st_dev
    except OSError as error:
        problems.append(f"not readable: {folder} ({error.strerror})")
        return
    stack = [folder]
    while stack:
        current = stack.pop()
        try:
            with os.scandir(current) as found:
                children = list(found)
        except OSError as error:
            problems.append(f"not readable: {current} ({error.strerror})")
            continue
        for child in children:
            try:
                info = child.stat(follow_symlinks=False)
            except OSError:
                continue  # removed meanwhile
            if stat.S_ISDIR(info.st_mode):
                if child.path not in skip and info.st_dev == device:
                    stack.append(child.path)
            elif stat.S_ISREG(info.st_mode):
                entries.append(measure(child.path, group_of(child.path), info))


Total = collections.namedtuple("Total", "files apparent allocated once recoverable unknown")


def total(entries):
    """Adds up a group. `recoverable` counts a clone family only when all its members, and a hard link only when all its names, are here."""
    names = collections.Counter(e.links[:2] for e in entries if e.links[2] > 1)
    seen, families, apparent, allocated, once, gain, unknown = set(), {}, 0, 0, 0, 0, 0
    for e in entries:
        if e.links[2] > 1:
            if e.links[:2] in seen:
                continue
            seen.add(e.links[:2])
        apparent += e.apparent
        allocated += e.allocated
        complete = e.links[2] == 1 or names[e.links[:2]] == e.links[2]
        if e.family is None:             # macOS does not say whether it is shared: in use, but never promised as recoverable
            unknown += 1
            once += e.allocated
            continue
        family = families.setdefault(e.family, [0, 0, 0, e.members, True])
        family[0] = max(family[0], e.allocated)
        family[1] += e.private
        family[2] += 1
        family[4] = family[4] and complete
    for largest, private, found, members, complete in families.values():
        once += max(largest, private)
        if complete:
            gain += max(largest, private) if found >= members else private
    return Total(len(entries), apparent, allocated, once, gain, unknown)


def git(folder, *arguments):
    environment = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
    environment["GIT_OPTIONAL_LOCKS"] = "0"
    done = subprocess.run(["git", "-C", folder, *arguments], capture_output=True, text=True, env=environment, timeout=60)
    if done.returncode:
        raise RuntimeError(done.stderr.strip() or "git failed")
    return done.stdout


def layout(start):
    """(top folder of the main checkout, application folder in it, other worktrees)"""
    lines = git(start, "worktree", "list", "--porcelain").splitlines()
    trees = [line[9:] for line in lines if line.startswith("worktree ")]
    nested = os.path.join(trees[0], "carowinds-passdown-greenfield")
    return trees[0], nested if os.path.isdir(nested) else trees[0], trees[1:]


def grouping(top, application, trees):
    artifacts, inside, known = os.path.join(application, "artifacts") + os.sep, [t + os.sep for t in trees], {}

    def has_zip(kind, name):
        """An unpacked package without its ZIP is the only copy: it counts as a package to keep."""
        if (kind, name) not in known:
            folder = artifacts + "releases" if kind == "release-staging" else artifacts + os.path.join(kind, name)
            try:
                found = [f for f in os.listdir(folder) if f.endswith(".zip")]
            except OSError:
                found = []
            known[kind, name] = name + ".zip" in found if kind == "release-staging" else bool(found)
        return known[kind, name]

    def group_of(path):
        if path.endswith(".dmp"):
            return "dump"
        if path.startswith(artifacts):
            parts = path[len(artifacts):].split(os.sep)
            if parts[0] == "release-staging" or (parts[0] == "local-test" and len(parts) > 3 and parts[2] in ("publish", "staging")):
                return "unpacked" if has_zip(parts[0], parts[1]) else "packages"
            return "packages" if parts[0] in ("releases", "release-candidates", "local-test", "placement-sync-check", "placement-sync-preview",
                                              "updater-test", "updater-test-offline") else "evidence"
        folders = path[len(top):].split(os.sep)[:-1]
        if "bin" in folders or "obj" in folders:
            return "build"
        if folders[1:2] == [".git"]:
            return "git"
        return "worktrees" if any(path.startswith(t) for t in inside) else "source"
    return group_of


def allowed_temporary(path, top):
    """Only temporary folders and the project itself; the inventory must not lead the report to personal files."""
    real = os.path.realpath(path)
    roots = [os.path.realpath(p) for p in ("/private/tmp", os.environ.get("TMPDIR") or "/private/tmp")] + [os.path.realpath(top)]
    return os.path.isabs(path) and any(real.startswith(root + os.sep) for root in roots)


def read_inventory(path, top, problems):
    found = []
    try:
        with open(path, encoding="utf-8") as stream:
            lines = stream.read().splitlines()
    except FileNotFoundError:
        problems.append("no inventory of temporary copies yet; copies outside the project are therefore not counted")
        return found
    except (OSError, UnicodeDecodeError) as error:
        problems.append(f"inventory not readable: {error}")
        return found
    for number, line in enumerate(lines, 1):
        if not line.strip() or line.startswith("#"):
            continue
        parts = line.split("\t")
        if len(parts) < 4 or parts[3] not in ("copy", "dump", "other"):
            problems.append(f"inventory line {number} is not understood")
        elif not allowed_temporary(parts[2], top):
            problems.append(f"inventory line {number} is outside the temporary folders and the project: not scanned")
        else:
            found.append((parts[0], parts[1], os.path.realpath(parts[2]), parts[3]))
    return found


def read_backups(path, problems):
    """Newest attempt, and the newest verified backup of each kind, from the record the backup program writes."""
    last, verified = None, {}
    try:
        with open(path, encoding="utf-8") as stream:
            for line in stream:
                try:
                    item = json.loads(line)
                    datetime.datetime.fromisoformat(item["time"])
                    item["result"], item["kind"], item["folder"]
                except (ValueError, KeyError, TypeError):
                    problems.append("the backup record has a line that is not understood")
                    continue
                last = item
                if item["result"] == "verified":
                    verified[item["kind"]] = item
    except FileNotFoundError:
        pass
    except (OSError, UnicodeDecodeError) as error:
        problems.append(f"backup record not readable: {error}")
    return last, verified


def describe_backup(last, verified, refs, entries, now):
    """Compares only what is cheap and certain: branches, tags, newest stash, and the dates of files in artifacts."""
    lines = [] if verified else ["UNAVAILABLE: no verified backup is on record on this computer"]
    for kind in sorted(verified):
        item = verified[kind]
        made = datetime.datetime.fromisoformat(item["time"])
        days = (now - made).days
        reasons = [f"{days} days old"] if days > WARN_DAYS else []
        saved = item.get("refs")
        if not isinstance(saved, dict):
            reasons.append("branches of that backup unknown")
        else:
            differing = {n for n in set(refs) | set(saved) if n.startswith(("refs/heads/", "refs/tags/", "refs/stash")) and saved.get(n) != refs.get(n)}
            if differing:
                reasons.append(f"{len(differing)} branches, tags or stashes changed since")
        newer = sum(e.group in ("evidence", "packages") and e.changed > made.timestamp() for e in entries)
        if newer:
            reasons.append(f"{newer} files in artifacts are newer")
        lines.append(f"{kind}, {made:%Y-%m-%d %H:%M}, {os.path.basename(item['folder'])}: " + ("STALE: " + "; ".join(reasons) if reasons else
                     "branches, stashes and artifacts unchanged since"))
    if verified:
        lines.append("not compared: edited files, project notes and the drive itself")
    if last is not None and last["result"] != "verified":
        lines.append(f"newest attempt, {last['time'][:16].replace('T', ' ')}: {last['result'].upper()}, not a usable backup")
    return lines


def size(value):
    return f"{value / GB:.1f}" if value >= GB / 20 or value == 0 else "<0.1"


def snapshots():
    try:
        done = subprocess.run(["tmutil", "listlocalsnapshots", "/"], capture_output=True, text=True, timeout=5)
        return sum(line.startswith("com.apple.") for line in done.stdout.splitlines()) if done.returncode == 0 else None
    except (OSError, subprocess.TimeoutExpired):
        return None


def state_folder():
    return os.environ.get("CAROWINDS_STATE_DIR") or os.path.expanduser("~/.cache/carowinds-passdown")


def report(start, now=None):
    now = now or datetime.datetime.now()
    problems, entries, warnings = [], [], []
    top, application, trees = layout(start)
    group_of = grouping(top, application, trees)
    walk(top, group_of, entries, problems)
    for tree in trees:
        if not tree.startswith(top + os.sep):
            walk(tree, lambda p: "build" if {"bin", "obj"} & set(p.split(os.sep)[:-1]) else "worktrees", entries, problems)
    listed = read_inventory(os.path.join(application, "artifacts", "maintenance", "temporary-copies.tsv"), top, problems)
    copies, seen = [], []
    for date, task, path, kind in listed:
        if not os.path.lexists(path):
            continue
        if any(path == s or path.startswith(s + os.sep) or s.startswith(path + os.sep) for s in seen):
            problems.append("two inventory lines name the same or nested folders; counted once")
            continue
        seen.append(path)
        if path.startswith(os.path.realpath(top) + os.sep):
            continue  # already in the project
        before = len(entries)
        group = lambda p: "dump" if p.endswith(".dmp") or kind == "dump" else "copy"
        if os.path.isdir(path):
            walk(path, group, entries, problems)
        elif os.path.isfile(path):
            entries.append(measure(path, group(path), os.lstat(path)))
        copies.append((date, task, path, kind, total(entries[before:])))

    disk = os.statvfs(top)
    free, everything = disk.f_bavail * disk.f_frsize, total(entries)
    groups = collections.defaultdict(list)
    for entry in entries:
        groups[entry.group].append(entry)
    print(f"Storage report, {now:%Y-%m-%d %H:%M} (read-only; sizes in GB; everything except free space is an estimate)\n")
    print(f"Free on this disk             {size(free)}")
    print(f"Project, apparent             {size(everything.apparent)}")
    print(f"Project, allocated like `du`  {size(everything.allocated)}")
    low, high = sorted((everything.recoverable, everything.once))
    print(f"Project, physical             about {size(low)} to {size(high)} (the higher figure includes blocks shared with files elsewhere)")
    print(f"Shared by APFS clones         about {size(max(0, everything.allocated - everything.once))}\n")
    print(f"{'Category':<40}{'files':>8}{'allocated':>11}{'counted once':>14}{'recoverable':>13}")
    for key in LABELS:
        if groups[key]:
            t = total(groups[key])
            print(f"{LABELS[key]:<40}{t.files:>8}{size(t.allocated):>11}{size(t.once):>14}{size(t.recoverable) if key in TEMPORARY else 'kept':>13}")
    removable = [e for key in TEMPORARY for e in groups[key]]
    gain = total(removable)
    print(f"\nRecoverable from temporary copies, dumps, build output and unpacked packages together: about {size(gain.recoverable)}")
    print("(an estimate, not a permission: every deletion needs the owner's approval)")
    print("\nTemporary items in the inventory")
    for date, task, path, kind, t in copies:
        print(f"  {date}  {kind:<5} {size(t.allocated):>5} allocated, {size(t.recoverable):>4} recoverable  {task}: {path}")
    if not copies:
        print("  none present")
    large = sorted((e for e in entries if e.allocated >= LARGE or e.group == "dump"), key=lambda e: -e.allocated)
    print("\nMemory dumps and files above 1 GB")
    for e in large[:10]:
        print(f"  {size(e.allocated)}  {e.path}")
    if not large:
        print("  none")
    refs = dict(reversed(line.split(" ", 1)) for line in git(top, "for-each-ref", "--format=%(objectname) %(refname)", "refs/heads", "refs/tags", "refs/stash").splitlines())
    last, verified = read_backups(os.path.join(state_folder(), "backups.jsonl"), problems)
    status = describe_backup(last, verified, refs, entries, now)
    print("\nLast verified backups")
    for line in status:
        print("  " + line)

    if free < WARN_FREE:
        warnings.append("less than 40 GB free on this disk")
    if everything.once > WARN_PROJECT:
        warnings.append("the project uses more than 20 GB")
    if large:
        warnings.append("memory dumps or files above 1 GB exist")
    if sum(kind == "copy" for _, _, _, kind, _ in copies) > WARN_COPIES:
        warnings.append("more than two temporary test copies exist")
    if any("STALE:" in line or "UNAVAILABLE" in line for line in status):
        warnings.append("the backup is stale or not on record")
    print("\nWarnings: " + ("; ".join(warnings) if warnings else "none"))
    print("\nLimits of this report")
    if everything.unknown:
        print(f"  {everything.unknown} files: macOS does not say whether they are shared; not counted as recoverable")
    print("  Partly changed clones make shared and recoverable sizes approximate. Only free space before and after a deletion is proof.")
    count = snapshots()
    if count is None or count:
        print("  Local snapshots " + ("could not be checked" if count is None else f"exist ({count})") + "; they can keep deleted space in use.")
    for problem in list(dict.fromkeys(problems))[:12]:
        print("  " + problem)
    return 0


if __name__ == "__main__":
    if len(sys.argv) > 1:
        print(__doc__)
        sys.exit(0 if sys.argv[1] in ("-h", "--help") else 2)
    try:
        sys.exit(report(os.path.dirname(os.path.abspath(__file__))))
    except (RuntimeError, OSError, subprocess.TimeoutExpired) as error:
        print(f"storage-report: {error}", file=sys.stderr)
        sys.exit(2)
