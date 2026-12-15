@echo off
rem aiflow launcher for cmd and PowerShell: lib\engine.cmd finds, downloads and runs the .NET build aiflow.exe.
rem No `call`: control goes to engine.cmd for good, and its exit code is this command's.
"%~dp0..\lib\engine.cmd" %*
