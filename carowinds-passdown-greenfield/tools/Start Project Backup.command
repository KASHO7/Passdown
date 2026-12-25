#!/bin/zsh
# Double-click to back up the project to an external drive. See docs/storage-and-backup.md.
# caffeinate keeps the Mac awake until the backup has ended.
/usr/bin/caffeinate -i /usr/bin/python3 "${0:A:h}/project-backup.py"
echo
echo "You can close this window now."
