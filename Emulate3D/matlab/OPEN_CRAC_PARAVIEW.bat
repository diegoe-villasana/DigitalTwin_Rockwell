@echo off
wsl.exe -d Ubuntu-24.04 -u cfduser -- bash -lc "cd /home/cfduser/OpenFOAM/cfduser-14/run/ProjectOlympus_CRAC_RaisedFloor_Step_V2_20260908 && paraview --state=ProjectOlympus_CRAC_RAISED_FLOOR_25s.pvsm"
