#!/usr/bin/env python3
"""Proves that files did not change: SHA-256 of every byte of every file, read again each time. Nothing is cached.

  tools/file-fingerprint.py save  <list> [folder]   write the list (default folder: artifacts)
  tools/file-fingerprint.py check <list> [folder]   compare; names every changed, missing and added file
  tools/file-fingerprint.py selftest                check this tool in a temporary folder

check exits with 1 when a file changed or is missing. Added files are named but allowed, because a new package adds some.
The list has the usual "<hash>  <path>" form, so `shasum -a 256 -c <list>` run in the folder reads it as well.
.DS_Store and symbolic links are left out; links are counted. Keep the list outside the folder.
"""
import concurrent.futures, hashlib, os, sys, tempfile


def fail(message):
    print(f"file-fingerprint: {message}", file=sys.stderr)
    sys.exit(2)


def digest(path):
    value, buffer = hashlib.sha256(), memoryview(bytearray(1 << 20))
    with open(path, "rb", buffering=0) as stream:
        while count := stream.readinto(buffer):
            value.update(buffer[:count])
    return value.hexdigest()


def scan(folder):
    """Relative path -> hash. Any folder or file that cannot be read ends the run: a partial result proves nothing."""
    if not os.path.isdir(folder):
        fail(f"no such folder: {folder}")
    paths, links = [], 0

    def unreadable(error):
        raise error

    try:
        for root, folders, files in os.walk(folder, onerror=unreadable):
            links += sum(os.path.islink(os.path.join(root, name)) for name in folders)
            for name in files:
                path = os.path.join(root, name)
                if os.path.islink(path):
                    links += 1
                elif name != ".DS_Store":
                    paths.append(path)
        # hashlib releases the interpreter lock, so threads really run side by side. Eight is where the gain ends.
        with concurrent.futures.ThreadPoolExecutor(min(8, os.cpu_count() or 1)) as pool:
            hashes = list(pool.map(digest, paths))
    except OSError as error:
        fail(f"cannot read everything, so nothing is proven: {error}")
    result = {os.path.relpath(p, folder).replace(os.sep, "/"): h for p, h in zip(paths, hashes)}
    odd = next((p for p in result if "\n" in p or "\r" in p), None)
    if odd is not None:
        fail(f"unsupported file name: {odd!r}")
    return result, links


def save(list_path, folder):
    if os.path.exists(list_path):
        fail(f"{list_path} exists; an earlier fingerprint is not overwritten")
    if os.path.realpath(list_path).startswith(os.path.realpath(folder) + os.sep):
        fail("keep the list outside the folder")
    found, links = scan(folder)
    if not found:
        fail(f"no files in {folder}")
    with open(list_path, "x", encoding="utf-8", newline="\n") as stream:
        stream.writelines(f"{found[path]}  {path}\n" for path in sorted(found))
    print(f"saved {len(found)} files" + (f"; {links} links left out" if links else ""))
    return 0


def check(list_path, folder):
    saved = {}
    try:
        with open(list_path, encoding="utf-8", newline="\n") as stream:
            for line in stream:
                value, separator, path = line.rstrip("\n").partition("  ")
                if len(value) != 64 or not separator or not path:
                    fail(f"not a fingerprint list: {list_path}")
                saved[path] = value
    except OSError as error:
        fail(str(error))
    if not saved:
        fail(f"empty list: {list_path}")
    found, links = scan(folder)
    changed = sorted(p for p in saved if p in found and found[p] != saved[p])
    missing = sorted(p for p in saved if p not in found)
    added = sorted(p for p in found if p not in saved)
    for label, paths in (("CHANGED", changed), ("MISSING", missing), ("added", added)):
        for path in paths[:20]:
            print(f"{label}  {path}")
        if len(paths) > 20:
            print(f"{label}  ... and {len(paths) - 20} more")
    print(f"{len(saved) - len(changed) - len(missing)} unchanged, {len(changed)} changed, {len(missing)} missing, "
          f"{len(added)} added" + (f"; {links} links left out" if links else ""))
    return 1 if changed or missing else 0


def selftest():
    def write(path, data):
        with open(path, "wb") as stream:
            stream.write(data)

    def refused(action, *arguments):
        try:
            action(*arguments)
        except SystemExit as stop:
            return stop.code == 2
        return False

    with tempfile.TemporaryDirectory() as work:
        folder, saved = os.path.join(work, "f"), os.path.join(work, "list")
        os.makedirs(os.path.join(folder, "sub"))
        big = bytearray(os.urandom((3 << 20) + 7))
        write(os.path.join(folder, "big"), big)
        write(os.path.join(folder, "empty"), b"")
        write(os.path.join(folder, "sub", "Grüße 1.txt"), b"abc")
        assert save(saved, folder) == 0 and check(saved, folder) == 0
        assert digest(os.path.join(folder, "sub", "Grüße 1.txt")) == hashlib.sha256(b"abc").hexdigest()
        assert refused(save, saved, folder), "overwrote a list"
        assert refused(save, os.path.join(folder, "list"), folder), "list inside the folder"
        write(os.path.join(folder, "new"), b"n")
        assert check(saved, folder) == 0, "an added file is allowed"
        # Same size and same times, one bit different in the last byte: only reading the content can notice it.
        path = os.path.join(folder, "big")
        times = os.stat(path)
        big[-1] ^= 1
        write(path, big)
        os.utime(path, ns=(times.st_atime_ns, times.st_mtime_ns))
        assert check(saved, folder) == 1, "missed a changed file"
        big[-1] ^= 1
        write(path, big)
        os.remove(os.path.join(folder, "empty"))
        assert check(saved, folder) == 1, "missed a missing file"
        write(saved, b"nonsense\n")
        assert refused(check, saved, folder), "accepted a broken list"
        if hasattr(os, "geteuid") and os.geteuid() != 0:
            os.chmod(path, 0)
            assert refused(save, saved + "2", folder), "ignored an unreadable file"
            os.chmod(path, 0o600)
    print("file-fingerprint selftest: passed")
    return 0


if __name__ == "__main__":
    arguments = sys.argv[1:]
    if arguments == ["selftest"]:
        sys.exit(selftest())
    if len(arguments) not in (2, 3) or arguments[0] not in ("save", "check"):
        print(__doc__)
        sys.exit(2)
    sys.exit((save if arguments[0] == "save" else check)(arguments[1], arguments[2] if len(arguments) == 3 else "artifacts"))
