# Storage and backup of the development computer

**Current.** Owner-approved 2026-12-25. About the development Mac only; nothing here changes the application or its data.

## Rules

1. **At most two temporary built copies** of the repository at a time. Work in an existing worktree; make a fresh copy only where a rule asks for one (phase close, release, independent review).
   Registered worktrees and unpublished development folders do not count, and never have to go because of this limit.
2. **One heavy command at a time**, through `tools/run-tests.sh`, as before ([testing-and-performance.md](architecture/testing-and-performance.md)).
3. **No memory dumps by default** (`--blame-hang-dump-type none`). A large diagnostic dump needs the owner's approval first. For a hang keep the useful evidence: the name of the test in
   progress, the log, the stack text, commit and time.
4. **One inventory per computer, grouped by task:** `artifacts/maintenance/temporary-copies.tsv` in the main checkout (ignored by Git). Add a line when a copy or dump is made; go through the
   task's lines when the task closes; tell the owner what could go and what it would really free.
5. **Nothing is deleted without the owner's approval of the exact paths**, after unique files were saved. "Ignored by Git" does not mean disposable. No wildcards, no `git clean`, no `git gc`.
6. **Kept:** local test ZIPs, checklists, checksums, screenshots, logs, audit evidence, releases, and unpacked builds that have no ZIP (`RC14-Phase35A-LOCALTEST`, `RC14-Phase35B-LOCALTEST`).
7. **Build output of inactive worktrees stays** unless the owner approves its removal separately; it frees little.
8. **There is no cleanup command.** Reconsider one only when the report shows more than about 10 GB that is really recoverable *and* the need keeps coming back.

## Storage report

```bash
tools/storage-report.py
```

Run it at phase close and before a release, not after ordinary work. It takes a few seconds, reads file information only and cannot delete anything. It looks at the main checkout, its worktrees and
the inventory, and at nothing else.

| Size | Meaning |
|---|---|
| Apparent | Length of the files |
| Allocated | What `du` adds up; blocks shared by clones count once per file |
| Counted once | The same with each clone family counted once: the upper estimate of real use |
| Recoverable | Only families whose files are all in the group: what deleting that group should free |

Files with equal content do **not** share space by themselves. Only APFS clones do (`cp -c`, Finder and some build steps make them), until one of them is changed. All sizes except free space are
estimates; the proof is free space before and after. Local snapshots can hold deleted space back.

## Backup

It supplements a regular system backup such as Time Machine and does not replace it: it holds this project only.

1. Connect the external drive.
2. In Finder, double-click `tools/Start Project Backup.command`. If macOS asks whether Terminal may use a removable volume, allow it.
3. Choose *small* or *full*, then the drive, then type `yes`.
4. Wait for `RESULT: OK - complete and verified`. Then eject the drive.

The owner starts it, because macOS may refuse external drives to other programs. The same without questions: `tools/project-backup.py small --to "/Volumes/<drive>"`; with `--plan` it only shows what it
would copy.

| | Small | Full |
|---|---|---|
| When | Before a merge, integration, cleanup or format change | After a release; before packages are removed |
| Git history: all branches, tags, all stashes, commits of worktrees without a branch | yes | yes |
| Edited, staged, new and ignored files of every worktree | yes | yes |
| Project notes of Claude Code for this project | yes | yes |
| Evidence, screenshots, logs, checklists in `artifacts/` | yes | yes |
| ZIPs and programs in the release and test package folders | no | yes |

**Left out of both**, and listed in `left-out.txt`: build output (`bin`, `obj`, ignored by Git); unpacked packages when the same content is in the ZIP beside them; links (their target is noted); Finder
information; other Git repositories and submodules inside the project (with a warning). By name, without being opened: possible keys and credentials, databases and memory dumps. By content: files with
private key text. The Git history is one piece, so nothing can be left out of it: a commit or stash that is not on GitHub and holds a key file or key text stops the backup (ask Claude then; do not
delete the commit or stash yourself); other sensitive names give a
warning. **Not included and not listed:** Git settings and hooks, commits that no branch, tag, stash or worktree holds, executable marks of files, application data, packages of other tools, and anything
outside the project. A name cannot show whether a screenshot or text contains work records: keep the backup private.

**Safety.** The drive must be chosen and is refused when it is internal, a disk image, read-only, a plain folder, or too small. Each run makes one new folder, called `….INCOMPLETE` until every file
was read back from the drive (not from memory) and compared, and the Git history was restored from it into a temporary folder. A failed or interrupted run leaves that folder and all earlier backups as they are. The
program never lists other content of the drive and never deletes a backup; removing old ones is the owner's step (suggestion: keep the last three and one per release).

**Check an old backup:** choose *Check the last finished backup again*, or `tools/project-backup.py verify "<backup folder>"`. For the first backup, made before this program, the result is
*partly checked*: its files are compared, but it cannot prove that its list is complete. **Restore:** the `README.txt` in the backup says how.

**Encryption.** The program says whether the drive is encrypted and never changes it. ExFAT drives are not. Recommended: a separate drive, or a separate encrypted APFS volume or partition, set up by the
owner in Disk Utility, its password kept in a password manager and not on the drive. Never reformat a drive that holds something else. A second copy in another place protects against losing both.

Each attempt is recorded on this computer (`backups.jsonl` beside the test records in `~/.cache/carowinds-passdown`); the storage report uses it to say whether the last verified backups are
stale. It compares branches, tags, stashes and dates in `artifacts/`, not edited files or notes.

## After changing the tools

```bash
tools/storage-tools.selftest.py
```

About 20 seconds, macOS only, with made-up repositories and virtual drives.
