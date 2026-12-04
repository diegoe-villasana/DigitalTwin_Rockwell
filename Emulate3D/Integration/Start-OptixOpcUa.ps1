param(
    [string]$Address='127.0.0.1',
    [ValidateRange(1,65535)][int]$Port=4842,
    [string]$Certificate,
    [string]$PrivateKey,
    [string]$TrustedClient
)
$ErrorActionPreference='Stop'
$stateRoot=if($env:OLYMPUS_STATE_ROOT){$env:OLYMPUS_STATE_ROOT}else{Join-Path $env:LOCALAPPDATA 'ProjectOlympus'}
$work=Join-Path $stateRoot 'opcua'
$config=Join-Path $work 'python_runtime.txt'
$python=if(Test-Path -LiteralPath $config){(Get-Content -LiteralPath $config -Raw).Trim()}
if(!$python){$python=(Get-Command python.exe -ErrorAction Stop).Source}
if($Address -eq '192.168.10.10' -and !($Certificate -or $PrivateKey -or $TrustedClient)){
    $Certificate=Join-Path $work 'Olympus_OPC_UA_Server.der'
    $PrivateKey=Join-Path $work 'server-private.pem'
    $TrustedClient=Join-Path $work 'trusted-optix'
}
if(!(Test-Path -LiteralPath (Join-Path $work 'deps/asyncua'))){
    throw ("Instala la dependencia en esta PC con: & '{0}' -m pip install --target '{1}' asyncua==1.1.8" -f $python,(Join-Path $work 'deps'))
}
$options=@('--address',$Address,'--port',$Port,'--snapshot',(Join-Path $work 'telemetry.json'))
if($Certificate){$options+=@('--certificate',$Certificate)}
if($PrivateKey){$options+=@('--private-key',$PrivateKey)}
if($TrustedClient){$options+=@('--trusted-client',$TrustedClient)}
$previousPythonPath=$env:PYTHONPATH
try {
    $env:PYTHONPATH=(@((Join-Path $work 'deps'),$previousPythonPath) | Where-Object {$_}) -join [IO.Path]::PathSeparator
    & $python (Join-Path $PSScriptRoot 'optix_opcua.py') @options
    exit $LASTEXITCODE
} finally {
    $env:PYTHONPATH=$previousPythonPath
}
