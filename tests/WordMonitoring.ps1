#requires -Version 7.0
# Run after dotnet build -c Release. Uses an isolated content root, database and account.
param([string]$Dotnet = 'dotnet')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$dll = (Resolve-Path (Join-Path $root 'bin/Release/net10.0/AN_NINH_MANG.dll')).Path
$work = (New-Item -ItemType Directory -Path (Join-Path $root "obj/word-test-$([guid]::NewGuid())")).FullName
$source = (New-Item -ItemType Directory -Path (Join-Path $work 'source')).FullName
$original = Join-Path $source 'Bản gốc.docx'
$log = Join-Path $work 'server.log'

function Write-TestDocument([string]$Path, [string]$Text) {
    Copy-Item -LiteralPath (Join-Path $root 'templates/blank.docx') -Destination $Path -Force
    $zip = [IO.Compression.ZipFile]::Open($Path, 'Update')
    try {
        $zip.GetEntry('word/document.xml').Delete()
        $writer = [IO.StreamWriter]::new($zip.CreateEntry('word/document.xml').Open())
        try {
            $writer.Write('<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>' + $Text + '</w:t></w:r></w:p></w:body></w:document>')
        } finally { $writer.Dispose() }
    } finally { $zip.Dispose() }
}

function Invoke-TestApi([string]$Route, $Body) {
    $argsForApi = @{ Uri = "$url/api/$Route"; WebSession = $session; TimeoutSec = 10 }
    if ($null -ne $Body) {
        $argsForApi.Method = 'Post'
        $argsForApi.ContentType = 'application/json'
        $argsForApi.Body = ConvertTo-Json $Body
    }
    Invoke-RestMethod @argsForApi
}

function Wait-WordChange([string]$Path, [string]$Before, [string]$After) {
    for ($i = 0; $i -lt 40; $i++) {
        $doc = (Invoke-TestApi 'word-changes') | Where-Object path -eq $Path
        if ($doc -and $doc.changes[0].before -eq $Before -and $doc.changes[0].after -eq $After) {
            Write-Output "PASS $Before -> $After"
            return
        }
        Start-Sleep -Milliseconds 200
    }
    throw "Missing Word alert for $Path"
}

function Wait-PathAlert([int]$FolderId, [string]$OldPath, [string]$NewPath, [string]$Kind) {
    for ($i = 0; $i -lt 50; $i++) {
        $alerts = @((Invoke-TestApi 'alerts') | Where-Object folderId -eq $FolderId)
        if ($alerts.Count -eq 1 -and $alerts[0].kind -eq $Kind -and $alerts[0].previousPath -ceq $OldPath -and $alerts[0].path -ceq $NewPath) {
            $files = Invoke-TestApi "files?folderId=$FolderId"
            if ($files.Count -ne 1 -or $files[0].status -ne $Kind -or $files[0].path -cne $NewPath) { throw 'Stale or duplicate file row' }
            $detail = Invoke-TestApi "inspect?folderId=$FolderId&path=$([uri]::EscapeDataString($OldPath))"
            if ($detail.previousPath -cne $OldPath -or $detail.path -cne $NewPath -or $detail.status -ne $Kind) { throw 'Invalid detail view' }
            return $alerts[0]
        }
        Start-Sleep -Milliseconds 200
    }
    throw "No $Kind alert for $OldPath -> $NewPath. Alerts: $(ConvertTo-Json $alerts -Compress)"
}

$server = Start-Process -FilePath $Dotnet -WorkingDirectory $work -ArgumentList @('"' + $dll + '"', '--urls', 'http://127.0.0.1:0') -WindowStyle Hidden -PassThru -RedirectStandardOutput $log -RedirectStandardError (Join-Path $work 'error.log')
try {
    for ($i = 0; $i -lt 60; $i++) {
        if ($server.HasExited) { throw (Get-Content (Join-Path $work 'error.log') -Raw) }
        if ((Get-Content $log -Raw) -match 'Now listening on: (http://127\.0\.0\.1:\d+)') { $url = $Matches[1]; break }
        Start-Sleep -Milliseconds 200
    }
    if (!$url) { throw 'Startup timeout' }
    $session = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
    $null = Invoke-TestApi 'auth/register' @{ name = 'word-test'; email = 'word.test@gmail.com'; password = [guid]::NewGuid().ToString() }
    Write-TestDocument $original 'Ban đầu'
    Write-TestDocument (Join-Path $source 'other.docx') 'Bên cạnh'
    foreach ($route in 'upload','uploads/folder','uploads/new','uploads/file') {
        $method = if ($route -eq 'uploads/file') { 'Delete' } else { 'Post' }
        $response = Invoke-WebRequest "$url/api/$route" -Method $method -WebSession $session -SkipHttpErrorCheck
        if ($response.StatusCode -ne 404) { throw "Unexpected route: $route" }
    }
    $empty = New-Item -ItemType File -Path (Join-Path $work 'empty.docx')
    $legacy = Invoke-TestApi 'folders' @{path = $empty.FullName; isFile = $true}
    if ((Invoke-TestApi "files?folderId=$($legacy.id)")[0].status -ne 'empty' -or (Invoke-TestApi 'dashboard').emptyWordFiles -ne 1) {
        throw 'An empty Word baseline was reported as intact'
    }
    Write-Output 'PASS removed upload endpoints, flagged empty baseline'
    $watch = Invoke-TestApi 'folders' @{ path = $original; isFile = $true }
    if (!$watch.isFile -or $watch.fileCount -ne 1 -or (Invoke-TestApi 'alerts').Count) { throw 'Invalid file scope or baseline' }
    $temp = Join-Path $source 'word.tmp'
    Write-TestDocument $temp 'Lần một'
    [IO.File]::Move($temp, $original, $true)
    Wait-WordChange $original 'Ban đầu' 'Lần một'
    if ((Invoke-TestApi 'alerts').Count -ne 1) { throw 'Unrelated file changed' }
    $tracked = Invoke-TestApi "files?folderId=$($watch.id)"
    if ($tracked.Count -ne 1 -or $tracked[0].path -ne $original -or $tracked[0].status -ne 'modified') { throw 'Missing original change' }
    Write-TestDocument $original 'Lần hai'
    Wait-WordChange $original 'Ban đầu' 'Lần hai'
    $alerts = Invoke-TestApi 'alerts'
    if ($alerts.Count -ne 1) { throw 'Duplicate alerts' }
    $alert = $alerts | Where-Object path -eq $original
    $null = Invoke-TestApi "alerts/$($alert.id)/accept" @{}
    Write-TestDocument $original 'Lần ba'
    Wait-WordChange $original 'Lần hai' 'Lần ba'
    $renamed = Join-Path $source 'Tên mới.docx'
    [IO.File]::Move($original, $renamed)
    $rename = Wait-PathAlert $watch.id $original $renamed 'renamed'
    if ((Invoke-TestApi "folders/$($watch.id)").path -cne $original) { throw 'Changed the registration before acceptance' }
    $null = Invoke-TestApi "alerts/$($rename.id)/accept" @{}
    if ((Invoke-TestApi "folders/$($watch.id)").path -cne $renamed) { throw 'Registration did not follow rename' }
    Wait-WordChange $renamed 'Lần hai' 'Lần ba'
    $modified = (Invoke-TestApi 'alerts') | Where-Object path -eq $renamed
    $null = Invoke-TestApi "alerts/$($modified.id)/accept" @{}
    $destination = (New-Item -ItemType Directory -Path (Join-Path $work 'Vị trí mới')).FullName
    $moved = Join-Path $destination 'Tên mới.docx'
    [IO.File]::Move($renamed, $moved)
    $move = Wait-PathAlert $watch.id $renamed $moved 'moved'
    $null = Invoke-TestApi 'scan' @{}
    $null = Invoke-TestApi "alerts/$($move.id)/accept" @{}
    $tracked = Invoke-TestApi "files?folderId=$($watch.id)"
    if ($tracked.Count -ne 1 -or $tracked[0].path -cne $moved -or $tracked[0].status -ne 'intact' -or
        (Invoke-TestApi "folders/$($watch.id)").path -cne $moved) { throw 'Move was not accepted' }
    Write-TestDocument $moved 'Lần bốn'
    Wait-WordChange $moved 'Lần ba' 'Lần bốn'
    Write-Output 'PASS live rename and move, original hash retained, watcher follows accepted path'
    $saved = [IO.File]::ReadAllBytes($moved)
    [IO.File]::Delete($moved)
    $null = Invoke-TestApi 'scan' @{}
    if (!((Invoke-TestApi 'alerts') | Where-Object { $_.path -eq $moved -and $_.kind -eq 'deleted' })) { throw 'Missing deletion alert' }
    [IO.File]::WriteAllBytes($moved, $saved)
    Wait-WordChange $moved 'Lần ba' 'Lần bốn'
    $tree = (New-Item -ItemType Directory -Path (Join-Path $work 'Theo dõi')).FullName
    $sub = (New-Item -ItemType Directory -Path (Join-Path $tree 'Con')).FullName
    $one = Join-Path $tree 'a.docx'
    $two = Join-Path $tree 'b.docx'
    Write-TestDocument $one 'Trùng nội dung'
    Copy-Item -LiteralPath $one -Destination $two
    $folder = Invoke-TestApi 'folders' @{path = $tree; includeSubdirectories = $true}
    $newOne = Join-Path $sub 'z.docx'
    $newTwo = Join-Path $tree 'c.docx'
    [IO.File]::Move($one,$newOne)
    [IO.File]::Move($two,$newTwo)
    $null = Invoke-TestApi 'scan' @{}
    $pair = @((Invoke-TestApi 'alerts') | Where-Object folderId -eq $folder.id)
    if ($pair.Count -ne 2 -or !($pair | Where-Object { $_.path -eq $newOne -and $_.previousPath -eq $one -and $_.kind -eq 'moved' }) -or
        !($pair | Where-Object { $_.path -eq $newTwo -and $_.previousPath -eq $two -and $_.kind -eq 'renamed' })) { throw 'Wrong identity match for duplicate contents' }
    foreach ($a in $pair) { $null = Invoke-TestApi "alerts/$($a.id)/accept" @{} }
    $outside = Join-Path $destination 'ngoài.docx'
    [IO.File]::Move($newOne, $outside)
    $null = Invoke-TestApi 'scan' @{}
    $external = (Invoke-TestApi 'alerts') | Where-Object path -eq $outside
    if ($external.kind -ne 'moved' -or $external.previousPath -ne $newOne) { throw 'Move outside tree missed' }
    $null = Invoke-TestApi "alerts/$($external.id)/accept" @{}
    $standalone = (Invoke-TestApi 'folders') | Where-Object path -eq $outside
    if (!$standalone.isFile -or (Invoke-TestApi "folders/$($folder.id)").path -ne $tree) { throw 'Lost directory registration' }
    Write-TestDocument $outside 'Theo dõi riêng'
    Wait-WordChange $outside 'Trùng nội dung' 'Theo dõi riêng'
    Write-Output 'PASS matching duplicates by ID, moves inside and outside original tree'

    # Simulate a cross-volume move where the destination gets a new file ID.
    $relocate = Join-Path $source 'source.txt'
    $newLocation = Join-Path $destination 'target.txt'
    [IO.File]::WriteAllText($relocate,'relocate')
    $manual = Invoke-TestApi 'folders' @{path = $relocate; isFile = $true}
    Copy-Item -LiteralPath $relocate -Destination $newLocation
    [IO.File]::Delete($relocate)
    $null = Invoke-TestApi 'scan' @{}
    $missing = (Invoke-TestApi 'alerts') | Where-Object folderId -eq $manual.id
    if ($missing.kind -ne 'deleted') { throw 'Unrelated copy was selected automatically' }
    $wrong = Invoke-WebRequest "$url/api/alerts/$($missing.id)/locate" -WebSession $session -Method Post -ContentType application/json -Body (ConvertTo-Json @{path=$outside}) -SkipHttpErrorCheck
    if ($wrong.StatusCode -ne 409) { throw 'Accepted a wrong file' }
    $null = Invoke-TestApi "alerts/$($missing.id)/locate" @{path=$newLocation}
    $manualMove = Wait-PathAlert $manual.id $relocate $newLocation 'moved'
    $null = Invoke-TestApi "alerts/$($manualMove.id)/accept" @{}
    if ((Invoke-TestApi "folders/$($manual.id)").path -ne $newLocation) { throw 'Manual path was not saved' }
    Write-Output 'PASS manual location with hash verification'
    $again = Join-Path $destination 'another.txt'
    [IO.File]::Move($newLocation, $again)
    $stale = Wait-PathAlert $manual.id $newLocation $again 'renamed'
    $final = Join-Path $source 'final.txt'
    [IO.File]::Move($again, $final)
    $response = Invoke-WebRequest "$url/api/alerts/$($stale.id)/accept" -WebSession $session -Method Post -SkipHttpErrorCheck
    if ($response.StatusCode -ne 409) { throw 'Stale rename accepted' }
    $latest = Wait-PathAlert $manual.id $newLocation $final 'moved'
    $null = Invoke-TestApi "alerts/$($latest.id)/accept" @{}
    Write-Output 'PASS move before previous alert accepted, stale acceptance rejected'
    $server.Kill()
    $server.WaitForExit()
    $afterRestart = Join-Path $destination 'Sau khởi động.txt'
    [IO.File]::Move($final, $afterRestart)
    $secondLog = Join-Path $work 'restart.log'
    $server = Start-Process -FilePath $Dotnet -WorkingDirectory $work -ArgumentList @('"' + $dll + '"', '--urls', $url) -WindowStyle Hidden -PassThru -RedirectStandardOutput $secondLog -RedirectStandardError (Join-Path $work 'restart-error.log')
    for ($i = 0; $i -lt 60; $i++) {
        if ((Get-Content $secondLog -Raw) -match 'Now listening on:') { break }
        Start-Sleep -Milliseconds 200
    }
    $null = Invoke-TestApi 'auth/register' @{ name = 'word-restart'; email = 'word.restart@gmail.com'; password = [guid]::NewGuid().ToString() }
    $pending = Wait-PathAlert $manual.id $final $afterRestart 'moved'
    $null = Invoke-TestApi "alerts/$($pending.id)/accept" @{}
    if ((Invoke-TestApi "folders/$($manual.id)").path -ne $afterRestart) { throw 'Lost identity after restart' }
    Write-Output 'PASS restart, offline move and rename'
    if (Test-Path -LiteralPath (Join-Path $work 'uploads')) { throw 'Unexpected uploads directory' }
    Write-Output 'PASS original only, replace, repeat save, accept, delete and restore'
} finally {
    if (!$server.HasExited) { $server.Kill(); $server.WaitForExit() }
}
