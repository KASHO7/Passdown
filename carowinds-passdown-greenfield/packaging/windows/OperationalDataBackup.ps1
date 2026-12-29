<#
.SYNOPSIS
    Backs up the operational data of Carowinds Operations to a separate drive, and restores it.
.DESCRIPTION
    Started by "Back Up Operational Data.cmd" and "Restore Operational Data.cmd". Works in Windows PowerShell 5.1, installs nothing and
    needs no administrator rights. It never deletes anything: unfinished backups keep a name that says so, and a restore moves the present
    data aside. Without -Action it only defines its functions (used by the automated tests).
    Owner's guide: docs/operational-data-backup.md.
#>
param([ValidateSet('', 'Backup', 'Restore')][string]$Action = '')

$ErrorActionPreference = 'Stop'
$DatabaseName = 'carowinds-passdown.db'
$KnownDatabaseVersion = 19 # the newest database this helper knows; a test compares it with the app
$BackupFolderName = 'Carowinds Operations Backups'
$InfoName = 'backup-info.json'
$InfoCheckName = 'backup-info.sha256'
$Unfinished = 'INCOMPLETE '
$NotNeededFolders = 'logs', 'backups'                                   # diagnostics; the app's own database copies
$NotNeededFiles = 'weather-cache.json', "$DatabaseName-shm"             # loaded again by the app
$UtcFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'"
$Culture = [Globalization.CultureInfo]::InvariantCulture

function Stop-Here([string]$Text) { throw "STOP: $Text" }

# ---------------------------------------------------------------- places

function Get-LiveFolder { return (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Carowinds Passdown') }
function Get-VolumeOf([string]$Path) { return [IO.Path]::GetPathRoot([IO.Path]::GetFullPath($Path)) }
function Get-ComputerName { return ([Environment]::MachineName -replace '[^A-Za-z0-9-]', '-') }
function Get-Now { return [DateTime]::Now }

function Test-Within([string]$Path, [string]$Folder) {
    $separators = [char[]]'\/'
    $inner = [IO.Path]::GetFullPath($Path).TrimEnd($separators) + [IO.Path]::DirectorySeparatorChar
    $outer = [IO.Path]::GetFullPath($Folder).TrimEnd($separators) + [IO.Path]::DirectorySeparatorChar
    return $inner.StartsWith($outer, [StringComparison]::OrdinalIgnoreCase)
}

# Places where a copy of the data must never go: beside or inside the app's data, and folders that are sent to other computers.
function Get-ForbiddenPlaces([string]$Live) {
    $places = @([IO.Path]::GetDirectoryName($Live))
    foreach ($name in 'OneDrive', 'OneDriveCommercial', 'OneDriveConsumer') { $places += [Environment]::GetEnvironmentVariable($name) }
    foreach ($pair in @('sync-config.json', 'SyncRootPath'), @('placement-sync.json', 'Folder')) {
        try { $places += (Get-Content -LiteralPath (Join-Path $Live $pair[0]) -Raw -Encoding UTF8 | ConvertFrom-Json).($pair[1]) } catch { }
    }
    return @($places | Where-Object { $_ -is [string] -and $_.Trim() })
}

function Assert-Place([string]$Path, [string]$Live) {
    $places = @(Get-ForbiddenPlaces $Live)
    foreach ($place in $places) {
        $isWithin = $true
        try { $isWithin = Test-Within $Path $place } catch { $isWithin = $false }
        if ($isWithin) { Stop-Here "This place can't be used: $Path`nIt is inside the app's own data or inside a folder that is shared with other computers." }
    }
}

# ---------------------------------------------------------------- the app is closed

function Get-AppProcess { return @(Get-Process -Name 'Carowinds.Passdown.Desktop', 'Carowinds.Passdown.Updater' -ErrorAction SilentlyContinue) }

function Assert-AppClosed {
    if (@(Get-AppProcess).Count -gt 0) {
        Stop-Here 'Carowinds Operations is running. Close it, also in other Windows accounts on this computer, and start again. Around 6:00 AM the daily refresh may be running: wait a few minutes.'
    }
}

# Holds what the app needs: its two locks (daily refresh, Personal Sync) and the database, which stays readable. The app can't work with the data meanwhile.
function Open-Guards([string]$Live) {
    $held = New-Object Collections.ArrayList
    try {
        foreach ($name in 'scheduled-refresh.lock', 'personal-sync.lock') {
            [void]$held.Add([IO.File]::Open((Join-Path $Live $name), 'OpenOrCreate', 'ReadWrite', 'None'))
        }
        $database = Join-Path $Live $DatabaseName
        if ([IO.File]::Exists($database)) { [void]$held.Add([IO.File]::Open($database, 'Open', 'Read', 'Read')) }
    }
    catch {
        Close-Guards $held
        Stop-Here "The data is in use by Carowinds Operations or another program. Close it and start again.`n($($_.Exception.Message))"
    }
    return , $held
}

function Close-Guards($Held) { foreach ($stream in @($Held)) { if ($stream) { $stream.Dispose() } } }

# ---------------------------------------------------------------- the database

function Get-SqliteLibrary { if ($env:OS -eq 'Windows_NT') { return 'winsqlite3' } else { return 'sqlite3' } } # winsqlite3.dll is part of Windows

function Initialize-Sqlite {
    if ('CarowindsBackup.Sqlite' -as [type]) { return }
    $code = @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
namespace CarowindsBackup
{
    public static class Sqlite
    {
        const string Library = "@@LIBRARY@@";
        [DllImport(Library)] static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(Library)] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int length, out IntPtr statement, IntPtr tail);
        [DllImport(Library)] static extern int sqlite3_step(IntPtr statement);
        [DllImport(Library)] static extern IntPtr sqlite3_column_text(IntPtr statement, int column);
        [DllImport(Library)] static extern int sqlite3_column_bytes(IntPtr statement, int column);
        [DllImport(Library)] static extern int sqlite3_finalize(IntPtr statement);
        [DllImport(Library)] static extern int sqlite3_close(IntPtr db);
        static byte[] Utf8(string text) { return Encoding.UTF8.GetBytes(text + "\0"); }

        // The first column of every row. Opens read-only and "immutable": nothing is ever written beside the file.
        public static string[] Read(string uri, string sql)
        {
            IntPtr db; IntPtr statement = IntPtr.Zero;
            int result = sqlite3_open_v2(Utf8(uri), out db, 0x1 | 0x40, IntPtr.Zero);
            try
            {
                if (result != 0) throw new InvalidOperationException("the database can't be opened (" + result + ")");
                result = sqlite3_prepare_v2(db, Utf8(sql), -1, out statement, IntPtr.Zero);
                if (result != 0) throw new InvalidOperationException("the database can't be read (" + result + ")");
                var rows = new List<string>();
                while ((result = sqlite3_step(statement)) == 100)
                {
                    IntPtr text = sqlite3_column_text(statement, 0);
                    var bytes = new byte[text == IntPtr.Zero ? 0 : sqlite3_column_bytes(statement, 0)];
                    if (bytes.Length > 0) Marshal.Copy(text, bytes, 0, bytes.Length);
                    rows.Add(Encoding.UTF8.GetString(bytes));
                }
                if (result != 101) throw new InvalidOperationException("the database is damaged (" + result + ")");
                return rows.ToArray();
            }
            finally
            {
                if (statement != IntPtr.Zero) sqlite3_finalize(statement);
                if (db != IntPtr.Zero) sqlite3_close(db);
            }
        }
    }
}
'@
    Add-Type -TypeDefinition $code.Replace('@@LIBRARY@@', (Get-SqliteLibrary))
}

function Read-Database([string]$Path, [string]$Sql) {
    $parts = [IO.Path]::GetFullPath($Path).Replace('\', '/').Split('/') | ForEach-Object { if ($_ -match '^[A-Za-z]:$') { $_ } else { [Uri]::EscapeDataString($_) } }
    $uri = 'file:' + $(if ($parts[0] -eq '') { '//' } else { '///' }) + ($parts -join '/') + '?immutable=1'
    return , [CarowindsBackup.Sqlite]::Read($uri, $Sql)
}

# The whole database is read and checked. Returns its version and the number of rows of every table.
function Test-Database([string]$Path) {
    try { Initialize-Sqlite } catch { Stop-Here "The database can't be checked: this computer doesn't allow the check to run.`n($($_.Exception.Message))" }
    try {
        $result = Read-Database $Path 'PRAGMA integrity_check;'
        if ($result.Count -ne 1 -or $result[0] -cne 'ok') { throw 'its content is damaged' }
        $version = [int](Read-Database $Path 'PRAGMA user_version;')[0]
        $rows = [ordered]@{}
        $tables = Read-Database $Path "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name;"
        foreach ($table in $tables) {
            $rows[$table] = [long](Read-Database $Path ('SELECT COUNT(*) FROM "' + $table.Replace('"', '""') + '";'))[0]
        }
    }
    catch {
        $reason = $_.Exception; while ($reason.InnerException) { $reason = $reason.InnerException }
        Stop-Here "The database check failed: $($reason.Message)`n$Path"
    }
    foreach ($table in 'associate_drafts', 'finalized_passdowns', 'operational_notes') {
        if (-not $rows.Contains($table)) { Stop-Here "This isn't a complete Carowinds Operations database: $Path" }
    }
    return [pscustomobject]@{ Version = $version; Rows = $rows }
}

function Get-Compatibility([int]$Version) {
    if ($Version -gt $KnownDatabaseVersion) { return "version $Version, made by a newer version of the app than this helper knows" }
    if ($Version -eq 19) { return 'version 19: needs 0.1.0-rc.18 or newer. RC.17 and older cannot open it' }
    if ($Version -eq 18) { return 'version 18: opens in RC.11 to RC.17. RC.18 and newer upgrade it at the first start, after a checked copy' }
    return "version ${Version}: from before RC.11. Newer versions upgrade it at the first start, after a checked copy"
}

# ---------------------------------------------------------------- files

function Get-Sha256([string]$Path) {
    $sha = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::Open($Path, 'Open', 'Read', 'Read')
    try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '').ToLowerInvariant() } finally { $stream.Dispose(); $sha.Dispose() }
}

# Every file below the folder as "sub/name". A link is refused: what it points to would be missing in the backup.
function Get-Files([string]$Folder) {
    $found = New-Object Collections.ArrayList
    $open = New-Object Collections.Stack
    $open.Push(@($Folder, ''))
    while ($open.Count -gt 0) {
        $at, $prefix = $open.Pop()
        foreach ($item in (New-Object IO.DirectoryInfo $at).GetFileSystemInfos()) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { Stop-Here "A link can't be included: $($item.FullName)" }
            if ($item -is [IO.DirectoryInfo]) { $open.Push(@($item.FullName, "$prefix$($item.Name)/")) }
            else { [void]$found.Add([pscustomobject]@{ Path = "$prefix$($item.Name)"; Length = $item.Length; Changed = $item.LastWriteTimeUtc.Ticks }) }
        }
    }
    return , @($found | Sort-Object Path)
}

# Everything the app keeps, also files this helper has never heard of. Left out is only what is known not to be needed.
function Get-DataFiles([string]$Live) {
    $journals = "$DatabaseName-journal", "$DatabaseName-wal"
    $files = Get-Files $Live
    foreach ($file in $files) {
        if ($journals -contains $file.Path -and $file.Length -gt 0) {
            Stop-Here 'Carowinds Operations did not end normally last time. Open the app once, close it again, and then start again.'
        }
    }
    return , @($files | Where-Object {
            $NotNeededFolders -notcontains $_.Path.Split('/')[0] -and $NotNeededFiles -notcontains $_.Path -and $journals -notcontains $_.Path -and -not ($_.Path -like '*.lock' -and $_.Path -notlike '*/*')
        })
}

# Copies one file to a new place, writes it through to the drive and returns the checksum of what was read.
function Copy-One([string]$Source, [string]$Target) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Target))
    $sha = [Security.Cryptography.SHA256]::Create()
    $from = [IO.File]::Open($Source, 'Open', 'Read', 'Read')
    try {
        $to = [IO.File]::Open($Target, 'CreateNew', 'Write', 'None')
        try {
            $buffer = New-Object byte[] 1048576
            while (($count = $from.Read($buffer, 0, $buffer.Length)) -gt 0) {
                $to.Write($buffer, 0, $count)
                [void]$sha.TransformBlock($buffer, 0, $count, $null, 0)
            }
            [void]$sha.TransformFinalBlock($buffer, 0, 0)
            $to.Flush($true)
        }
        finally { $to.Dispose() }
        [IO.File]::SetLastWriteTimeUtc($Target, [IO.File]::GetLastWriteTimeUtc($Source))
        return [BitConverter]::ToString($sha.Hash).Replace('-', '').ToLowerInvariant()
    }
    finally { $from.Dispose(); $sha.Dispose() }
}

function Assert-Space([string]$Folder, [long]$Bytes) {
    $free = (New-Object IO.DriveInfo ([IO.Path]::GetPathRoot([IO.Path]::GetFullPath($Folder)))).AvailableFreeSpace
    if ($free -lt $Bytes + 50MB) { Stop-Here "There isn't enough room on $(Get-VolumeOf $Folder). Needed: $([Math]::Ceiling(($Bytes + 50MB) / 1MB)) MB." }
}

function Get-Total($Files) { return [long](@($Files) | Measure-Object -Property Length -Sum).Sum }

# The folder holds exactly the listed files with the listed content, and a sound database.
function Test-Content([string]$Folder, $Info) {
    $here = @{}
    $files = Get-Files $Folder
    foreach ($file in $files) { $here[$file.Path] = $file.Length }
    foreach ($file in $Info.Files) {
        if (-not $here.ContainsKey($file.Path)) { Stop-Here "A file is missing: $($file.Path)" }
        if ($here[$file.Path] -ne $file.Length -or (Get-Sha256 (Join-Path $Folder $file.Path)) -cne $file.Sha256) { Stop-Here "A file is damaged: $($file.Path)" }
        $here.Remove($file.Path)
    }
    if ($here.Count -gt 0) { Stop-Here "There is a file that doesn't belong here: $(@($here.Keys)[0])" }
    return (Test-Database (Join-Path $Folder $DatabaseName))
}

# ---------------------------------------------------------------- backup

# Returns the folder of the finished backup, or stops. What was begun then stays under a name that begins with INCOMPLETE.
function Write-Flushed([string]$Path, [string]$Text) {
    $bytes = (New-Object Text.UTF8Encoding $false).GetBytes($Text)
    $stream = [IO.File]::Open($Path, 'CreateNew', 'Write', 'None')
    try { $stream.Write($bytes, 0, $bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
}

function New-Backup([string]$Live, [string]$Root) {
    if (-not [IO.File]::Exists((Join-Path $Live $DatabaseName))) { Stop-Here "There is no Carowinds Operations data for this Windows account: $Live" }
    Assert-Place $Root $Live
    if ((Get-VolumeOf $Root) -eq (Get-VolumeOf $Live)) { Stop-Here 'The backup must go to another drive than the one with the app''s data. If this drive fails, both would be lost.' }
    Assert-AppClosed
    $guards = Open-Guards $Live
    try {
        $before = Get-DataFiles $Live
        $computer = Get-ComputerName
        $now = Get-Now
        $name = "$($now.ToString('yyyy-MM-dd HHmmss', $Culture)) $computer"
        $work = Join-Path $Root "$Unfinished$name"
        $final = Join-Path $Root $name
        [void][IO.Directory]::CreateDirectory($Root)
        Assert-Space $Root (Get-Total $before)
        if ([IO.Directory]::Exists($work) -or [IO.Directory]::Exists($final)) { Stop-Here 'A backup with this name exists already. Wait a moment and start again.' }
        [void][IO.Directory]::CreateDirectory($work)
        Write-Host "Copying $($before.Count) files, $([Math]::Ceiling((Get-Total $before) / 1MB)) MB ..."
        $list = @(foreach ($file in $before) {
                $sum = Copy-One (Join-Path $Live $file.Path) (Join-Path (Join-Path $work 'Data') $file.Path)
                [ordered]@{ Path = $file.Path; Length = $file.Length; Sha256 = $sum }
            })
        $after = Get-DataFiles $Live
        if (@(Compare-Object @($before | ForEach-Object { "$($_.Path)|$($_.Length)|$($_.Changed)" }) @($after | ForEach-Object { "$($_.Path)|$($_.Length)|$($_.Changed)" })).Count -gt 0) {
            Stop-Here 'The data changed while it was copied. Close every program that uses it and start again.'
        }
        Write-Host 'Checking the copy on the drive ...'
        $database = Test-Database (Join-Path (Join-Path $work 'Data') $DatabaseName)
        $identity = Join-Path $Live 'device-id.txt'
        $info = [ordered]@{
            Format = 'carowinds-operational-data-backup'; FormatVersion = 1
            Made = $now.ToString('yyyy-MM-dd HH:mm', $Culture) + ' (local time)'; Computer = $computer
            DeviceId = $(if ([IO.File]::Exists($identity)) { [IO.File]::ReadAllText($identity).Trim() } else { '' })
            DatabaseVersion = $database.Version; Rows = $database.Rows; Files = $list
        }
        Write-Flushed (Join-Path $work $InfoName) ($info | ConvertTo-Json -Depth 5)
        Write-Flushed (Join-Path $work $InfoCheckName) (Get-Sha256 (Join-Path $work $InfoName))
        [void](Read-Backup $work)
        Assert-AppClosed # opened meanwhile, it could only read its data and must be started again
        Move-Folder $work $final
        return $final
    }
    finally { Close-Guards $guards }
}

# Checks the description, every file and the database of a backup. Returns the description.
function Read-Backup([string]$Folder) {
    $path = Join-Path $Folder $InfoName
    $check = Join-Path $Folder $InfoCheckName
    if (-not [IO.File]::Exists($path) -or -not [IO.File]::Exists($check)) { Stop-Here "This backup was not finished: $Folder" }
    if ((Get-Sha256 $path) -cne [IO.File]::ReadAllText($check).Trim()) { Stop-Here "The description of this backup is damaged: $Folder" }
    $info = [IO.File]::ReadAllText($path) | ConvertFrom-Json
    if ($info.Format -cne 'carowinds-operational-data-backup' -or $info.FormatVersion -ne 1) { Stop-Here "This backup was made by a newer helper. Use the one of that version: $Folder" }
    $database = Test-Content (Join-Path $Folder 'Data') $info
    if ($database.Version -ne $info.DatabaseVersion) { Stop-Here "The database isn't the one this backup describes: $Folder" }
    return $info
}

function Get-Backups([string]$Root) {
    if (-not [IO.Directory]::Exists($Root)) { return @() }
    return @([IO.Directory]::GetDirectories($Root) | ForEach-Object { [pscustomobject]@{ Path = $_; Name = [IO.Path]::GetFileName($_) } } |
            Where-Object { $_.Name -match '^(INCOMPLETE )?\d{4}-\d{2}-\d{2} \d{6} ' } | Sort-Object { $_.Name -replace '^INCOMPLETE ', '' } -Descending)
}

# ---------------------------------------------------------------- restore

# Tells the app (RC.18 and newer) that this data is older than what the sync folder may hold. It then finalizes no past date by itself
# until one complete sync has brought the original records back. Only this one entry of the settings is changed.
function Set-RecoveryMark([string]$Folder) {
    $path = Join-Path $Folder 'sync-config.json'
    if (-not [IO.File]::Exists($path)) { return 'off' }
    $text = [IO.File]::ReadAllText($path)
    try { $settings = $text | ConvertFrom-Json } catch { return 'unreadable' }
    if ($settings -isnot [pscustomobject]) { return 'unreadable' }
    $value = '"RecoverUntilUtc": "' + [DateTime]::UtcNow.ToString($UtcFormat, $Culture) + '"'
    $entry = New-Object Text.RegularExpressions.Regex '"RecoverUntilUtc"\s*:\s*(null|"[^"]*")'
    if ($entry.IsMatch($text)) { $new = $entry.Replace($text, $value, 1) }
    else { $new = (New-Object Text.RegularExpressions.Regex '\{').Replace($text, '{ ' + $value + $(if (@($settings.PSObject.Properties).Count -gt 0) { ',' } else { ' ' }), 1) }
    if (-not ($new | ConvertFrom-Json).RecoverUntilUtc) { Stop-Here 'The sync settings could not be prepared. Nothing was changed.' }
    [IO.File]::WriteAllText("$path.new", $new)
    [IO.File]::Replace("$path.new", $path, [NullString]::Value)
    return $(if ($settings.PersonalSyncEnabled -eq $true) { 'on' } else { 'off' })
}

# A copy of the backup in a new folder of its own, fully checked. Nothing else is touched.
function Restore-Test([string]$Backup, [string]$Target, [string]$Live) {
    $info = Read-Backup $Backup
    Assert-Place $Target $Live
    if ([IO.Directory]::Exists($Target) -or [IO.File]::Exists($Target)) { Stop-Here "This folder exists already: $Target" }
    Assert-Space $Target (Get-Total $info.Files)
    foreach ($file in $info.Files) { [void](Copy-One (Join-Path (Join-Path $Backup 'Data') $file.Path) (Join-Path $Target $file.Path)) }
    [void](Test-Content $Target $info)
    return $info
}

# Tries again for a few seconds: a virus scanner or the search index may hold a new file for a moment.
function Move-Folder([string]$From, [string]$To) {
    for ($try = 1; ; $try++) {
        try { [IO.Directory]::Move($From, $To); return }
        catch { if ($try -ge 4) { throw }; Start-Sleep -Seconds 1 }
    }
}

# Puts a prepared folder in the place of the app's data. The present data is only renamed, and comes back if the second step fails.
# Returns where the present data is now, or an empty text if there was none.
function Switch-Data([string]$New, [string]$Live) {
    Assert-AppClosed
    $aside = ''
    if ([IO.Directory]::Exists($Live)) {
        Close-Guards (Open-Guards $Live)
        $aside = "$Live before restore $((Get-Now).ToString('yyyy-MM-dd HHmmss', $Culture))"
        if ([IO.Directory]::Exists($aside)) { Stop-Here 'Wait a moment and start again. Nothing was changed.' }
        try { Move-Folder $Live $aside }
        catch { Stop-Here "The present data could not be set aside, so nothing was changed. Close every window that shows this folder.`n($($_.Exception.Message))" }
    }
    try { Move-Folder $New $Live }
    catch {
        $reason = $_.Exception.Message
        if (-not $aside) { Stop-Here "The restore did not finish. There was no data here before.`n($reason)" }
        try { Move-Folder $aside $Live }
        catch { Stop-Here "The restore did not finish. Your data is complete in this folder: $aside`nDon't open the app. Start this helper again and choose `"Put back`".`n($reason)" }
        Stop-Here "The restore did not finish. Your present data is back in its place, unchanged.`n($reason)"
    }
    return $aside
}

# Restores a backup for the app. Everything is prepared and checked beside the present data before that is touched.
function Restore-Data([string]$Backup, [string]$Live) {
    $info = Read-Backup $Backup
    if ($info.DatabaseVersion -gt $KnownDatabaseVersion) { Stop-Here "This backup can't be restored with this helper: database $(Get-Compatibility $info.DatabaseVersion)." }
    Assert-AppClosed
    Assert-Space $Live (Get-Total $info.Files)
    $ready = "$Live restoring $((Get-Now).ToString('yyyy-MM-dd HHmmss', $Culture))"
    if ([IO.Directory]::Exists($ready)) { Stop-Here 'Wait a moment and start again. Nothing was changed.' }
    Write-Host 'Preparing and checking the data. Your present data is not touched yet ...'
    foreach ($file in $info.Files) { [void](Copy-One (Join-Path (Join-Path $Backup 'Data') $file.Path) (Join-Path $ready $file.Path)) }
    [void](Test-Content $ready $info)
    $sync = Set-RecoveryMark $ready
    $aside = Switch-Data $ready $Live
    return [pscustomobject]@{ Aside = $aside; Sync = $sync; Info = $info }
}

function Get-SetAside([string]$Live) {
    $parent = [IO.Path]::GetDirectoryName($Live)
    if (-not [IO.Directory]::Exists($parent)) { return @() }
    return @([IO.Directory]::GetDirectories($parent, "$([IO.Path]::GetFileName($Live)) before restore *") | Sort-Object -Descending)
}

# Undoes a restore: the data set aside goes back, and what is there now is set aside in turn.
function Restore-SetAside([string]$Aside, [string]$Live) {
    Assert-AppClosed
    if (@(Get-SetAside $Live) -notcontains $Aside) { Stop-Here "This folder wasn't set aside by a restore: $Aside" }
    $sync = Set-RecoveryMark $Aside
    return [pscustomobject]@{ Aside = (Switch-Data $Aside $Live); Sync = $sync }
}

# ---------------------------------------------------------------- the windows

function Ask([string]$Text) { return ([string](Read-Host $Text)).Trim() }

function Select-One([string]$Text, $Names) {
    for ($i = 0; $i -lt $Names.Count; $i++) { Write-Host "  $($i + 1). $($Names[$i])" }
    $answer = Ask "$Text (number, or Enter to stop)"
    $number = 0
    if (-not [int]::TryParse($answer, [ref]$number) -or $number -lt 1 -or $number -gt $Names.Count) { Stop-Here 'Nothing was chosen. Nothing was changed.' }
    return $number - 1
}

function Confirm-Word([string]$Text, [string]$Word) {
    if ((Ask "$Text Type $Word to go on") -cne $Word) { Stop-Here 'Not confirmed. Nothing was changed.' }
}

function Get-Drives([string]$Live) {
    return @([IO.DriveInfo]::GetDrives() | Where-Object {
            $_.IsReady -and @('Fixed', 'Removable') -contains "$($_.DriveType)" -and $_.Name -ne (Get-VolumeOf $Live) -and $_.Name -ne (Get-VolumeOf ([Environment]::SystemDirectory))
        })
}

# What Windows itself says about BitLocker on the drive: yes, no or unknown (also for encryption by another program).
function Get-Encryption([string]$Drive) {
    try { $state = (New-Object -ComObject Shell.Application).NameSpace($Drive).Self.ExtendedProperty('System.Volume.BitLockerProtection') } catch { $state = $null }
    if ($state -eq 1) { return 'yes' } # only completely on: not while encrypting, decrypting or suspended
    if ($state -eq 2) { return 'no' }
    return 'unknown'
}

function Select-Drive([string]$Live) {
    $drives = @(Get-Drives $Live)
    if ($drives.Count -eq 0) { Stop-Here 'No separate drive was found. Connect the backup drive, unlock it, and start again.' }
    $encryption = @($drives | ForEach-Object { Get-Encryption $_.Name })
    $names = @(for ($i = 0; $i -lt $drives.Count; $i++) { "$($drives[$i].Name) $($drives[$i].VolumeLabel), $([Math]::Floor($drives[$i].AvailableFreeSpace / 1GB)) GB free, encrypted: $($encryption[$i])" })
    $chosen = Select-One 'Which drive?' $names
    return [pscustomobject]@{ Root = (Join-Path $drives[$chosen].Name $BackupFolderName); Encrypted = $encryption[$chosen] }
}

# After an interrupted restore the app, opened by mistake, starts with an empty database. That must not pass for the data.
function Test-Interrupted([string]$Live) {
    if (@(Get-SetAside $Live).Count -eq 0) { return $false }
    $database = Join-Path $Live $DatabaseName
    if (-not [IO.File]::Exists($database)) { return $true }
    try { $rows = (Test-Database $database).Rows } catch { return $false } # damaged is another matter, reported elsewhere
    return ([int]$rows['finalized_passdowns'] + [int]$rows['associate_drafts'] + [int]$rows['operational_notes']) -eq 0
}

function Test-SyncOn([string]$Folder) {
    $file = Join-Path $Folder 'sync-config.json'
    if (-not [IO.File]::Exists($file)) { return $false }
    try { return ([IO.File]::ReadAllText($file) | ConvertFrom-Json).PersonalSyncEnabled -eq $true } catch { return $false }
}

# Said before anything is confirmed.
function Show-OlderData([string]$Folder, [string]$Live) {
    if (-not (Test-SyncOn $Folder)) {
        Write-Host 'WARNING: Personal Sync is OFF in this data. The app will not wait for original records: past days that are unfinished in it are finalized as they are.'
        if (Test-SyncOn $Live) { Write-Host 'Personal Sync is ON now. If there is a backup from after you switched it on, use that one.' }
    }
    Write-Host 'WARNING: do not open it with RC.17 or older if a day has ended since it was made. They could finalize that day again from an unfinished text. Use RC.18 or newer.'
}

function Show-Rows($Rows) {
    $value = { param($name) if ($Rows -is [Collections.IDictionary]) { $Rows[$name] } else { $Rows.$name } }
    return "$([int](& $value 'finalized_passdowns')) finalized records, $([int](& $value 'associate_drafts')) saved days, $([int](& $value 'operational_notes')) notes"
}

function Show-SyncNote([string]$Sync) {
    if ($Sync -eq 'on') {
        Write-Host 'NEXT: make sure the sync folder is there (OneDrive running), then open Carowinds Operations and choose Settings, Personal Sync, Sync Now.'
        Write-Host 'Until that sync is complete, RC.18 and newer finalize no past day of this data by themselves, so the original records can come back first.'
    }
    elseif ($Sync -eq 'unreadable') { Write-Host 'NOTE: the sync settings in this data can''t be read. Personal Sync is off until you set it up again in Settings.' }
    else { Write-Host 'NOTE: Personal Sync is off in this data. Past days are finalized from it as it is. If you switch sync on later, records that differ are shown for review.' }
}

function Start-Backup {
    $live = Get-LiveFolder
    Write-Host "BACK UP OPERATIONAL DATA`n"
    Write-Host "From: $live"
    Assert-AppClosed
    if (Test-Interrupted $live) { Stop-Here 'A restore was interrupted, and the app has no records now. Start "Restore Operational Data" and choose "Put back" first.' }
    $drive = Select-Drive $live
    if ($drive.Encrypted -ne 'yes') {
        Write-Host "`nThis drive is not known to be encrypted with BitLocker. A backup holds employee names and notes; anyone who finds the drive could read them."
        Confirm-Word 'Use it only if it is encrypted in another way.' 'ENCRYPTED'
    }
    Write-Host "`nDo not open Carowinds Operations until this is done.`n"
    $made = New-Backup $live $drive.Root
    $all = @(Get-Backups $drive.Root)
    Write-Host "`nRESULT: OK - complete and checked"
    Write-Host "Backup: $made"
    Write-Host "Holds:  $(Show-Rows ([IO.File]::ReadAllText((Join-Path $made $InfoName)) | ConvertFrom-Json).Rows)"
    Write-Host "This drive now holds $(@($all | Where-Object { -not $_.Name.StartsWith($Unfinished) }).Count) finished backups. Nothing is ever removed by itself."
    Write-Host 'Eject the drive in Windows before you unplug it, and keep it away from this computer.'
}

function Start-Restore {
    $live = Get-LiveFolder
    Write-Host "RESTORE OPERATIONAL DATA`n"
    $aside = @(Get-SetAside $live)
    $isInterrupted = Test-Interrupted $live
    if ($isInterrupted) { Write-Host "A restore was interrupted. Your earlier data is complete in:`n  $($aside[0])`nChoose `"Put back`" to use it again.`n" }
    $what = @('Test a backup: copy it to a new folder and check it. The app''s data is not touched', 'Restore a backup for the app')
    if ($aside.Count -gt 0) { $what += 'Put back data that an earlier restore set aside' }
    $chosen = Select-One 'What do you want to do?' $what

    if ($chosen -eq 2) {
        $folder = $aside[(Select-One 'Which one?' @($aside | ForEach-Object { [IO.Path]::GetFileName($_) }))]
        Assert-AppClosed
        try { $old = Test-Database (Join-Path $folder $DatabaseName); Write-Host "It holds: $(Show-Rows $old.Rows)`nDatabase: $(Get-Compatibility $old.Version)`nLast changed: $([IO.File]::GetLastWriteTime((Join-Path $folder $DatabaseName)).ToString('yyyy-MM-dd HH:mm', $Culture))" }
        catch { Write-Host "WARNING: the database in it is damaged or missing. $($_.Exception.Message)" }
        Write-Host 'The data the app uses now, if any, is set aside in the same way.'
        Write-Host 'WARNING: everything changed since then is missing afterwards. Only what was already sent through Personal Sync comes back.'
        Show-OlderData $folder $live
        Confirm-Word 'Put it back?' 'RESTORE'
        $result = Restore-SetAside $folder $live
        Write-Host "`nRESULT: OK - put back"
        if ($result.Aside) { Write-Host "What was there until now: $($result.Aside)" }
        Show-SyncNote $result.Sync
        return
    }

    $drive = Select-Drive $live
    $backups = @(Get-Backups $drive.Root | Where-Object { -not $_.Name.StartsWith($Unfinished) })
    if ($backups.Count -eq 0) { Stop-Here "No finished backup was found in $($drive.Root)" }
    $backup = $backups[(Select-One 'Which backup? The newest is first.' @($backups | ForEach-Object { $_.Name }))].Path
    Write-Host "`nChecking the whole backup ..."
    $info = Read-Backup $backup
    Write-Host "`nBackup:   $($info.Made), computer $($info.Computer)"
    Write-Host "Holds:    $(Show-Rows $info.Rows)"
    Write-Host "Database: $(Get-Compatibility $info.DatabaseVersion)"

    if ($chosen -eq 0) {
        $target = Join-Path ([Environment]::GetFolderPath('UserProfile')) "Carowinds Operations Test Restore $((Get-Now).ToString('yyyy-MM-dd HHmmss', $Culture))"
        [void](Restore-Test $backup $target $live)
        Write-Host "`nRESULT: OK - the backup can be restored. Every file and the database are complete."
        Write-Host "The copy is in: $target`nIt holds the same confidential data. Delete this folder yourself when you have looked at it."
        return
    }

    Write-Host "Goes to:  $live`n"
    Write-Host 'Which case is it?'
    $case = Select-One 'Which case?' @(
        'The same computer: its data is damaged, or you go back after a failed update',
        'A replacement: this computer takes the place of one that will NEVER be used with the app again',
        'An additional computer: the other one stays in use')
    if ($case -eq 2) {
        Stop-Here "Don't restore on an additional computer. Both would then act as the same computer, and changes could be missed.`nInstall the app there and switch on Personal Sync with the same folder: the shared records arrive by themselves. Nothing was changed."
    }
    $identity = Join-Path $live 'device-id.txt'
    if ([IO.File]::Exists($identity)) { $isOther = [IO.File]::ReadAllText($identity).Trim() -ne $info.DeviceId }
    else { $isOther = $info.Computer -ne (Get-ComputerName) } # the app was never opened here, or its data is gone
    if ($isOther -and $case -eq 0) { Stop-Here 'This backup was made on another computer or in another Windows account. If this computer replaces that one, start again and choose "A replacement". Nothing was changed.' }
    if ($case -eq 1) { Confirm-Word 'The old computer must never open the app again, because this one takes over its identity.' 'REPLACE' }

    if ([IO.Directory]::Exists($live)) {
        $database = Join-Path $live $DatabaseName
        if ([IO.File]::Exists($database)) {
            Write-Host "`nData here now: last changed $([IO.File]::GetLastWriteTime($database).ToString('yyyy-MM-dd HH:mm', $Culture))"
            try { $now = Test-Database $database; Write-Host "Holds:         $(Show-Rows $now.Rows)`nDatabase:      $(Get-Compatibility $now.Version)" }
            catch { Write-Host 'Its database is damaged or can''t be read.' }
        }
        Write-Host 'It is kept: the restore sets it aside in a folder of its own.'
    }
    Write-Host "`nWARNING: everything changed after $($info.Made) is missing after the restore. Only what was already sent through Personal Sync comes back."
    Show-OlderData (Join-Path $backup 'Data') $live
    Confirm-Word 'Restore this backup?' 'RESTORE'
    $result = Restore-Data $backup $live
    Write-Host "`nRESULT: OK - restored and checked"
    if ($result.Aside) { Write-Host "Your data from before is here, complete: $($result.Aside)" }
    if ($case -eq 1) { Write-Host 'On this computer choose the sync folder again in Settings, Personal Sync, if its place is another one here.' }
    Show-SyncNote $result.Sync
}

if ($Action) {
    try {
        if ($Action -eq 'Backup') { Start-Backup } else { Start-Restore }
        exit 0
    }
    catch {
        Write-Host "`nRESULT: NOT OK"
        Write-Host ($_.Exception.Message -replace '^STOP: ', '')
        if ($Action -eq 'Backup') { Write-Host "No usable backup was made now. A folder that begins with INCOMPLETE is not a backup." }
        exit 1
    }
}
