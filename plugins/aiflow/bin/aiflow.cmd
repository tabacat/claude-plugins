@echo off
rem aiflow launcher for cmd and PowerShell: the engine (python or dotnet) is chosen in lib\engine.cmd.
rem No `call`: control goes to engine.cmd for good, and its exit code is this command's.
"%~dp0..\lib\engine.cmd" %*
