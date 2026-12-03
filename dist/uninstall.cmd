@echo off
rem uninstall.cmd: unregisters the Fastener Stack Builder add-in (regasm /u) and removes its load-at-startup flag.
rem Close SolidWorks first. Run it from the install folder, with the same DLL that install.cmd registered.
setlocal
set "GUID={7003A2F4-998D-40C9-852C-B7D220D4D3AD}"
set "HERE=%~dp0"
set "DLL=%~dp0FsbSolidWorksAddin.dll"
set "REGASM=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\regasm.exe"
rem regasm runs outside SolidWorks and must load the SolidWorks interop assemblies (not in the GAC on every install).
rem They are taken from the folder of the SLDWORKS.exe registered for SldWorks.Application, whatever its version.
set "SWDIR="
for /f "usebackq delims=" %%D in (`powershell -NoProfile -ExecutionPolicy Bypass -Command "try { $id = (Get-Item 'Registry::HKEY_CLASSES_ROOT\SldWorks.Application\CLSID').GetValue(''); $exe = (Get-Item ('Registry::HKEY_CLASSES_ROOT\CLSID\' + $id + '\LocalServer32')).GetValue(''); Split-Path ($exe.Split([char]34, [StringSplitOptions]::RemoveEmptyEntries)[0].Trim() -replace '\s+/.*$', '') } catch { }"`) do set "SWDIR=%%D"
if /i "%~1"=="/elevated" goto unregister

echo Fastener Stack Builder: uninstalling from %~dp0
if not exist "%DLL%" (
  echo FAILED: FsbSolidWorksAddin.dll is not next to uninstall.cmd. Put it back, or run uninstall.cmd from the install folder.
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

rem The startup flag of the user who started this script (the elevated step can only reach its own account's HKCU).
reg delete "HKCU\Software\SolidWorks\AddInsStartup\%GUID%" /f >nul 2>&1

net session >nul 2>&1
if not errorlevel 1 (
  call :unregister
  goto result
)
echo Unregistering needs Administrator rights: accept the Windows prompt.
set "FSB_SELF=%~f0"
powershell -NoProfile -ExecutionPolicy Bypass -Command "try { $p = Start-Process -FilePath $env:FSB_SELF -ArgumentList '/elevated' -Verb RunAs -Wait -PassThru; exit $p.ExitCode } catch { Write-Host $_.Exception.Message; exit 1223 }"
goto result

:unregister
rem Runs elevated: removes the COM classes and the HKLM Tools > Add-Ins entry.
if not exist "%SWDIR%\SolidWorks.Interop.swpublished.dll" (
  echo SolidWorks interop assemblies not found.
  if /i "%~1"=="/elevated" pause
  exit /b 1
)
rem regasm accepts /asmpath only with /regfile, so the interop assemblies are copied beside the DLL for this one call
rem and deleted again (see install.cmd).
for %%F in (sldworks swconst swpublished) do copy /y "%SWDIR%\SolidWorks.Interop.%%F.dll" "%HERE%" >nul
"%REGASM%" /u "%DLL%"
set "RC=%errorlevel%"
for %%F in (sldworks swconst swpublished) do del /q "%HERE%SolidWorks.Interop.%%F.dll" 2>nul
if not "%RC%"=="0" (
  echo regasm /u failed.
  if /i "%~1"=="/elevated" pause
  exit /b 1
)
exit /b 0

:result
if errorlevel 1 (
  echo FAILED: regasm /u did not unregister the add-in, exit code %errorlevel%. If you declined the prompt, run uninstall.cmd again.
  goto failed
)
echo.
echo SUCCESS: the add-in is unregistered. This folder can now be deleted or moved.
echo.
pause
exit /b 0

:failed
echo.
echo Uninstall failed.
echo.
pause
exit /b 1
