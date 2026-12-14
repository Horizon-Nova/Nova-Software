@echo off
rem VNCSCP terminal wrapper. Keep this file ASCII only: cmd loses its place in a batch file that has
rem multi-byte characters once the code page changes below. What it does is described in VncscpLogic.Command.
rem VNCSCP uploads this file with command.txt and cwd.txt (both UTF-8) into one folder and asks the desktop to run it.

rem Remember the machine's own code page, then read the two UTF-8 files into variables (read as is, nothing is interpreted).
for /f "tokens=2 delims=:." %%C in ('chcp') do set /a CP=%%C
chcp 65001 >nul
setlocal EnableDelayedExpansion
echo %~dp0 started| clip
set "LINE="
set /p LINE=<"%~dp0command.txt"
set "START="
set /p START=<"%~dp0cwd.txt"

rem Back to the machine's code page: the command then prints what it would print in a console opened on the machine.
rem codepage.txt tells VNCSCP how to read output.txt.
chcp %CP% >nul
>"%~dp0codepage.txt" echo %CP%
>"%~dp0command.run" echo(!LINE!
cd /d "!START!"

rem Run the line in another command prompt the way typed input is run; output and errors go to output.txt.
rem The prompt is a recognizable line: the last one tells VNCSCP which folder the command ended in.
set "PROMPT=$_#vncscp-cwd#$P#$_"
cmd /d < "%~dp0command.run" > "%~dp0output.txt" 2>&1

echo %~dp0 done| clip
