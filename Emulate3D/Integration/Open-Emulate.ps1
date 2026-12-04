param([switch]$LiveCFD, [string]$RuntimeDirectory)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$projectRuntime=Join-Path $root 'emulate3d/runtime'
if (!$RuntimeDirectory) {
    $RuntimeDirectory = if (Test-Path -LiteralPath (Join-Path $projectRuntime 'Demo3D.exe')) {
        $projectRuntime
    } else {
        Join-Path ${env:ProgramFiles(x86)} 'Emulate3D 2026'
    }
}
$runtime=$RuntimeDirectory
$model=Join-Path $root 'emulate3d/ProjectOlympus_DataCenterRoom.demo3d'
$component=Join-Path $projectRuntime 'Olympus.Room.Component.dll'
$stateRoot = if($env:OLYMPUS_STATE_ROOT){$env:OLYMPUS_STATE_ROOT}else{Join-Path $env:LOCALAPPDATA 'ProjectOlympus'}
$opcState=Join-Path $stateRoot 'opcua'
New-Item -ItemType Directory -Path $stateRoot,$opcState -Force | Out-Null
$env:OLYMPUS_STATE_ROOT=$stateRoot
$pendingComponent=Join-Path $root 'work/optix-opcua/Olympus.Room.Component.pending.dll'
if(Test-Path -LiteralPath $pendingComponent){
    if(Get-Process -Name Demo3D -ErrorAction SilentlyContinue){
        throw 'Close the current Emulate3D window before loading the staged OPC UA component.'
    }
    Copy-Item -LiteralPath $pendingComponent -Destination $component -Force
    Remove-Item -LiteralPath $pendingComponent
}
foreach($path in @($model,(Join-Path $runtime 'Demo3D.exe'),$component)){
    if(!(Test-Path -LiteralPath $path)){throw "Missing Olympus file: $path"}
}
$env:DOTNET_STARTUP_HOOKS=$component
$env:OLYMPUS_NATIVE_LOG=Join-Path $stateRoot 'emulate_session.log'
$env:OLYMPUS_ROOT=$root
$env:OLYMPUS_OPTIX_SNAPSHOT=Join-Path $opcState 'telemetry.json'
Remove-Item Env:OLYMPUS_VERIFY_MODE -ErrorAction SilentlyContinue
Remove-Item Env:OLYMPUS_VERIFY_ROOM -ErrorAction SilentlyContinue
Remove-Item Env:OLYMPUS_VERIFY_REPLAY -ErrorAction SilentlyContinue
Remove-Item Env:OLYMPUS_VERIFY_EXTERNAL -ErrorAction SilentlyContinue
Remove-Item Env:OLYMPUS_VERIFY_LOCAL -ErrorAction SilentlyContinue
Remove-Item Env:OLYMPUS_CLI_TEST -ErrorAction SilentlyContinue
Remove-Item Env:OLYMPUS_BUILD_OUTPUT -ErrorAction SilentlyContinue
if($LiveCFD){& (Join-Path $PSScriptRoot 'Start-Olympus.ps1')}
Start-Process -FilePath (Join-Path $runtime 'Demo3D.exe') -ArgumentList ('"'+$model+'"') -WorkingDirectory $runtime
Write-Host 'Opening Olympus DC-01. Press Play for the offline Emulate3D room simulation. For Echo control set Local_Test_Control=false and External_Control=true before Play.'
Write-Host 'Select Olympus_Controller in Hierarchy and set Interior_Cutaway=true to inspect the enclosed room. Show_Heat_And_Flow controls live heat colors and airflow indicators.'
Write-Host 'Select equipment in the room or Hierarchy and open Properties > 01 Operating data. Select Facility_PUE_Meter for energy measurements and Outdoor_Weather_Station for climate inputs.'
Write-Host 'For offline testing, set Olympus_Controller > 01 Local test > Local_Test_Control=true before Play. Use Local scenario inputs to simulate power loss.'
Write-Host 'For the historical replay set External_Control=false and Operational_Replay=true before Play.'
if($LiveCFD){Write-Host 'Live Ubuntu/MATLAB services are ready; set External_Control=false and Operational_Replay=false before Play for the one-CRAC CFD path.'}
