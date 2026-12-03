@echo off
rem install.cmd: registers the Fastener Stack Builder add-in for SolidWorks 2021 and later on this PC.
rem regasm /codebase records this folder as the DLL's location, so this folder IS the install folder: do not move or
rem rename it after installing. To move it: run uninstall.cmd, move the folder, run install.cmd again.
setlocal
set "GUID={7003A2F4-998D-40C9-852C-B7D220D4D3AD}"
set "HERE=%~dp0"
set "DLL=%~dp0FsbSolidWorksAddin.dll"
set "REGASM=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\regasm.exe"
rem regasm runs outside SolidWorks and must load the SolidWorks interop assemblies (not in the GAC on every install).
rem They are taken from the folder of the SLDWORKS.exe registered for SldWorks.Application, whatever its version.
set "SWDIR="
for /f "usebackq delims=" %%D in (`powershell -NoProfile -ExecutionPolicy Bypass -Command "try { $id = (Get-Item 'Registry::HKEY_CLASSES_ROOT\SldWorks.Application\CLSID').GetValue(''); $exe = (Get-Item ('Registry::HKEY_CLASSES_ROOT\CLSID\' + $id + '\LocalServer32')).GetValue(''); Split-Path ($exe.Split([char]34, [StringSplitOptions]::RemoveEmptyEntries)[0].Trim() -replace '\s+/.*$', '') } catch { }"`) do set "SWDIR=%%D"
if /i "%~1"=="/elevated" goto register

echo Fastener Stack Builder: installing from %~dp0
if not exist "%DLL%" (
  echo FAILED: FsbSolidWorksAddin.dll is not next to install.cmd.
  goto failed
)
if not exist "%REGASM%" (
  echo FAILED: the 64-bit .NET Framework 4 regasm.exe was not found at %REGASM%
  goto failed
)
if not exist "%SWDIR%\SolidWorks.Interop.swpublished.dll" (
  echo FAILED: SolidWorks was not found on this PC: SldWorks.Application is not registered, or its folder has no interop assemblies.
  goto failed
)

rem Load at startup for the user who started this script. It is written before elevation so it goes to this user's
rem HKCU, even when the Administrator prompt is answered with a different account.
reg add "HKCU\Software\SolidWorks\AddInsStartup\%GUID%" /ve /t REG_DWORD /d 1 /f >nul
if errorlevel 1 (
  echo FAILED: could not write HKCU\Software\SolidWorks\AddInsStartup\%GUID%
  goto failed
)

rem regasm writes HKLM, so it needs Administrator rights. "net session" only succeeds when already elevated.
net session >nul 2>&1
if not errorlevel 1 (
  call :register
  goto result
)
echo Registering needs Administrator rights: accept the Windows prompt.
rem The script path goes through an environment variable, so an apostrophe or space in the folder name cannot break it.
set "FSB_SELF=%~f0"
powershell -NoProfile -ExecutionPolicy Bypass -Command "try { $p = Start-Process -FilePath $env:FSB_SELF -ArgumentList '/elevated' -Verb RunAs -Wait -PassThru; exit $p.ExitCode } catch { Write-Host $_.Exception.Message; exit 1223 }"
goto result

:register
rem Runs elevated: registers the COM classes (CLSID, ProgId, codebase) and the HKLM Tools > Add-Ins entry.
if not exist "%SWDIR%\SolidWorks.Interop.swpublished.dll" (
  echo SolidWorks interop assemblies not found.
  if /i "%~1"=="/elevated" pause
  exit /b 1
)
rem regasm accepts /asmpath only with /regfile, so the three interop assemblies are copied beside the DLL for this one
rem call (regasm resolves them from the add-in's folder) and deleted again. They are never shipped: SolidWorks loads
rem its own copies at run time.
for %%F in (sldworks swconst swpublished) do copy /y "%SWDIR%\SolidWorks.Interop.%%F.dll" "%HERE%" >nul
"%REGASM%" /codebase "%DLL%"
set "RC=%errorlevel%"
for %%F in (sldworks swconst swpublished) do del /q "%HERE%SolidWorks.Interop.%%F.dll" 2>nul
if not "%RC%"=="0" (
  echo regasm failed.
  if /i "%~1"=="/elevated" pause
  exit /b 1
)
exit /b 0

:result
if errorlevel 1 (
  echo FAILED: regasm did not register the add-in, exit code %errorlevel%. If you declined the prompt, run install.cmd again.
  reg delete "HKCU\Software\SolidWorks\AddInsStartup\%GUID%" /f >nul 2>&1
  goto failed
)
echo.
echo SUCCESS: the add-in is registered.
echo Start or restart SolidWorks: "Fastener Stack Builder" is listed in Tools ^> Add-Ins and its Task Pane tab loads at startup.
echo Install folder: %~dp0
echo Keep this folder where it is. To move it, run uninstall.cmd first, then install.cmd in the new place.
echo.
pause
exit /b 0

:failed
echo.
echo Installation failed. Nothing was registered for SolidWorks.
echo.
pause
exit /b 1
