# Copies finished behavior sessions from harp\ to Google Drive (G:\My Drive\behavior data\<mouse>\...).
#
# A session counts as finished once Bonsai has closed its trials file, its licks file and its
# video_frames file. Copied per session (same layout as the manual copies):
#   <task>_trials_<ID>_<time>.csv, <task>_events_<ID>_<time>.csv -> trials\
#   <task>_licks<runtime>.csv                                     -> licks\
#   <task>_video_frames<runtime>.csv                              -> video\
#   mice\<ID>_<task>.txt                                          -> settings\
# Videos (.avi) are never copied (Drive is small). Sessions without a mouse ID like A4438
# (noID, test, ...) are skipped. A file is copied again only if the Drive copy is missing,
# a different size, or older than the rig's.
#
#   SyncToDrive.ps1            one pass, then exit
#   SyncToDrive.ps1 -Loop      a pass every IntervalSeconds, forever (what the logon task runs)
# Only sessions started on or after -Since are considered (default 2026-12-20, when this
# routine was set up, so older history is not re-sent). Copies and problems go to drive_sync.log.
param(
    [switch]$Loop,
    [int]$IntervalSeconds = 120,
    [datetime]$Since = '2026-12-20',
    [string]$Harp = (Split-Path $PSScriptRoot -Parent),
    [string]$DriveRoot = 'G:\My Drive\behavior data'
)

$logFile = Join-Path $PSScriptRoot 'drive_sync.log'
function Write-SyncLog([string]$msg) {
    $line = (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + '  ' + $msg
    Add-Content -LiteralPath $logFile -Value $line
    Write-Output $line
}

function Test-Closed([string]$path) {
    try { $f = [IO.File]::Open($path, 'Open', 'Read', 'None'); $f.Close(); return $true } catch { return $false }
}

function Copy-IfNeeded([string]$src, [string]$dstDir) {
    if (-not (Test-Path -LiteralPath $dstDir)) { New-Item -ItemType Directory -Force -Path $dstDir | Out-Null }
    $s = Get-Item -LiteralPath $src
    $dst = Join-Path $dstDir $s.Name
    if (Test-Path -LiteralPath $dst) {
        $d = Get-Item -LiteralPath $dst
        if ($d.Length -eq $s.Length -and $s.LastWriteTime -le $d.LastWriteTime.AddSeconds(2)) { return }
    }
    $drive = Get-PSDrive ($DriveRoot.Substring(0, 1)) -ErrorAction SilentlyContinue
    if ($drive -and $drive.Free -lt $s.Length + 50MB) { Write-SyncLog "SKIP (Drive nearly full) $($s.Name)"; return }
    try {
        Copy-Item -LiteralPath $src -Destination $dst -Force -ErrorAction Stop
        $n = (Get-Item -LiteralPath $dst).Length
        if ($n -eq $s.Length) { Write-SyncLog ("copied  {0,-46} {1,12:N0} B  -> {2}" -f $s.Name, $n, $dstDir) }
        else { Write-SyncLog "SIZE MISMATCH $($s.Name): rig $($s.Length) B, Drive $n B" }
    } catch { Write-SyncLog "FAILED $($s.Name): $($_.Exception.Message)" }
}

function Invoke-SyncPass {
    if (-not (Test-Path -LiteralPath $DriveRoot)) { return }   # Google Drive not mounted
    $runRx = '^(?<task>.*?)_?(?<kind>licks|video_frames)(?<t>\d{4}-\d{2}-\d{2}T\d{2}_\d{2}_\d{2})\.csv$'
    $runs = @(Get-ChildItem -LiteralPath $Harp -File -Filter '*.csv' | ForEach-Object {
        $m = [regex]::Match($_.Name, $runRx)
        if ($m.Success) {
            New-Object psobject -Property @{ Task = $m.Groups['task'].Value; Kind = $m.Groups['kind'].Value; Path = $_.FullName
                Start = [datetime]::ParseExact($m.Groups['t'].Value, 'yyyy-MM-ddTHH_mm_ss', $null) }
        } })
    $trialRx = '^(?:(?<task>\w+?)_)?trials_(?<id>[^_]+)_(?<t>\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2})\.csv$'
    foreach ($tf in Get-ChildItem -LiteralPath $Harp -File -Filter '*trials_*.csv') {
        $m = [regex]::Match($tf.Name, $trialRx)
        if (-not $m.Success) { continue }
        $id = $m.Groups['id'].Value.ToUpper()
        if ($id -notmatch '^A\d+$') { continue }                      # noID / test sessions
        $start = [datetime]::ParseExact($m.Groups['t'].Value, 'yyyy-MM-dd_HH-mm-ss', $null)
        if ($start -lt $Since) { continue }
        $task = $m.Groups['task'].Value
        # the Bonsai run this session belongs to: latest licks/video_frames file of the same task started before it
        $own = @{}
        foreach ($k in 'licks', 'video_frames') {
            $own[$k] = $runs | Where-Object { $_.Task -eq $task -and $_.Kind -eq $k -and $_.Start -le $start } |
                Sort-Object Start | Select-Object -Last 1
        }
        $events = Join-Path $Harp ($tf.Name -replace 'trials_', 'events_')
        $toCheck = @($tf.FullName) + @($own.Values | Where-Object { $_ } | ForEach-Object { $_.Path })
        if (@($toCheck | Where-Object { -not (Test-Closed $_) }).Count -gt 0) { continue }   # still running
        $dest = Join-Path $DriveRoot $id
        Copy-IfNeeded $tf.FullName (Join-Path $dest 'trials')
        if (Test-Path -LiteralPath $events) { Copy-IfNeeded $events (Join-Path $dest 'trials') }
        if ($own['licks']) { Copy-IfNeeded $own['licks'].Path (Join-Path $dest 'licks') }
        if ($own['video_frames']) { Copy-IfNeeded $own['video_frames'].Path (Join-Path $dest 'video') }
        $settings = Join-Path $Harp $(if ($task) { "mice\{0}_{1}.txt" -f $id, $task } else { "mice\$id.txt" })
        if (Test-Path -LiteralPath $settings) { Copy-IfNeeded $settings (Join-Path $dest 'settings') }
    }
}

if ($Loop) {
    $created = $false
    $mutex = New-Object Threading.Mutex($true, 'Global\HarpSyncToDrive', [ref]$created)
    if (-not $created) { return }   # another copy is already running
    Write-SyncLog "started (every $IntervalSeconds s, sessions since $($Since.ToString('yyyy-MM-dd')))"
    while ($true) {
        try { Invoke-SyncPass } catch { Write-SyncLog "ERROR $($_.Exception.Message)" }
        Start-Sleep -Seconds $IntervalSeconds
    }
} else {
    Invoke-SyncPass
}
