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

$server = Start-Process -FilePath $Dotnet -WorkingDirectory $work -ArgumentList @('"' + $dll + '"', '--urls', 'http://127.0.0.1:0') -WindowStyle Hidden -PassThru -RedirectStandardOutput $log -RedirectStandardError (Join-Path $work 'error.log')
try {
    for ($i = 0; $i -lt 60; $i++) {
        if ($server.HasExited) { throw (Get-Content (Join-Path $work 'error.log') -Raw) }
        if ((Get-Content $log -Raw) -match 'Now listening on: (http://127\.0\.0\.1:\d+)') { $url = $Matches[1]; break }
        Start-Sleep -Milliseconds 200
    }
    if (!$url) { throw 'Startup timeout' }
    $session = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
    $null = Invoke-TestApi 'auth/register' @{ name = 'word-test'; password = [guid]::NewGuid().ToString() }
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
    [IO.File]::Move($original, $temp)
    $null = Invoke-TestApi 'scan' @{}
    if (!((Invoke-TestApi 'alerts') | Where-Object { $_.path -eq $original -and $_.kind -eq 'deleted' })) { throw 'Missing deletion alert' }
    [IO.File]::Move($temp, $original)
    Wait-WordChange $original 'Lần hai' 'Lần ba'
    if (Test-Path -LiteralPath (Join-Path $work 'uploads')) { throw 'Unexpected uploads directory' }
    Write-Output 'PASS original only, replace, repeat save, accept, delete and restore'
} finally {
    if (!$server.HasExited) { $server.Kill(); $server.WaitForExit() }
}
