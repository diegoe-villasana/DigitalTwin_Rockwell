param([switch]$Check,[ValidateRange(30,300)][int]$StartupTimeoutSeconds=180)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$logs=if($env:OLYMPUS_STATE_ROOT){$env:OLYMPUS_STATE_ROOT}else{Join-Path $env:LOCALAPPDATA 'ProjectOlympus'}
New-Item -ItemType Directory -Path $logs -Force | Out-Null
function Query-Olympus([int]$Port) {
    $client=[Net.Sockets.TcpClient]::new()
    try {
        if (-not $client.ConnectAsync('127.0.0.1',$Port).Wait(1500)) { throw 'Connection timeout' }
        $client.ReceiveTimeout=2000
        $stream=$client.GetStream()
        $writer=[IO.StreamWriter]::new($stream)
        $writer.AutoFlush=$true
        $reader=[IO.StreamReader]::new($stream)
        $writer.WriteLine('{"Command":"ping"}')
        return ($reader.ReadLine() | ConvertFrom-Json)
    } finally { $client.Dispose() }
}
function Ensure-Olympus([int]$Port,[string]$Identity,[scriptblock]$Launch) {
    try { $status=Query-Olympus $Port } catch { $status=$null }
    if ($status) {
        if ($status.Service -ne $Identity) { throw "Port $Port belongs to another service." }
        return $status
    }
    if ($Check) { throw "$Identity is not responding on $Port." }
    # An occupied port is not proof of a running Olympus service.
    $occupied=Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue
    if ($occupied) { throw "Port $Port is occupied or the solver is busy. No process was stopped. Try -Check after the current CFD interval." }
    $launched=& $Launch
    $deadline=(Get-Date).AddSeconds($StartupTimeoutSeconds)
    do {
        Start-Sleep -Milliseconds 750
        try { $status=Query-Olympus $Port } catch { $status=$null }
        if ($status -and $status.Service -eq $Identity) { return $status }
        if ($launched -is [Diagnostics.Process] -and $launched.HasExited) {
            throw "$Identity exited during startup (code $($launched.ExitCode)). Read logs in $logs."
        }
    } while ((Get-Date) -lt $deadline)
    throw "$Identity did not become ready. Read logs in $logs."
}
$linuxRoot='/mnt/'+$root.Substring(0,1).ToLower()+$root.Substring(2).Replace('\','/')
$floor=Ensure-Olympus 55000 'ProjectOlympus.Ubuntu.OpenFOAM14' {
    Start-Process -FilePath 'wsl.exe' -WindowStyle Hidden -ArgumentList @('-d','Ubuntu-24.04','-u','cfduser','--','python3',"$linuxRoot/integration/ubuntu_cfd_worker.py") -RedirectStandardOutput (Join-Path $logs 'ubuntu_service.log') -RedirectStandardError (Join-Path $logs 'ubuntu_service_error.log') -PassThru
}
$matlab=Ensure-Olympus 55001 'ProjectOlympus.MATLAB' {
    $folder=(Join-Path $root 'matlab/ProjectOlympus').Replace("'","''")
    $batch="cd('$folder');start_olympus_tcp_server(55001,inf,'cfd')"
    Start-Process -FilePath 'C:/Program Files/MATLAB/R2026a/bin/matlab.exe' -WindowStyle Hidden -ArgumentList @('-wait','-batch',('"'+$batch+'"'),'-logfile',('"'+(Join-Path $logs 'matlab_live_server.log')+'"')) -RedirectStandardOutput (Join-Path $logs 'matlab_startup_stdout.log') -RedirectStandardError (Join-Path $logs 'matlab_startup_stderr.log') -PassThru
}
if ($matlab.Mode -ne 'cfd') { throw 'Existing MATLAB service is in ROM mode. This is not the live CFD connection.' }
if (-not $matlab.SupportsFourRacks) { throw 'An older Olympus MATLAB bridge is running. Restart that bridge with the current start_olympus_tcp_server before opening the four-rack model.' }
if ($floor.CalibrationVersion -ne 'V9_20260928' -or $floor.ProjectRoot -ne $linuxRoot) {
    throw "Ubuntu service does not belong to the updated project at $root. Stop the older Olympus service before opening Emulate3D."
}
$expectedRoot=[IO.Path]::GetFullPath($root).TrimEnd('\')
if ($matlab.CalibrationVersion -ne 'V9_20260928' -or -not $matlab.ProjectRoot -or
    [IO.Path]::GetFullPath([string]$matlab.ProjectRoot).TrimEnd('\') -ine $expectedRoot) {
    throw "MATLAB service does not belong to the updated project at $root. Stop the older Olympus service before opening Emulate3D."
}
Write-Host "Ubuntu CFD ready, saved simulation time $($floor.CFD_time_s) s."
Write-Host 'MATLAB bridge ready on 55001, CFD mode.'
Write-Host 'Services ready. OPEN_OLYMPUS.bat opens the repaired native Emulate model.'
