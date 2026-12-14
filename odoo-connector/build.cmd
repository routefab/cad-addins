@echo off
rem Builds RouteFab.Connector.exe (WinForms, .NET Framework 4.x) with the C# compiler that ships with Windows.
rem Shares Http.cs / Settings.cs / SettingsForm.cs with the SolidWorks add-in (same settings file, keys entered once).
setlocal
cd /d "%~dp0"
set CSC=%windir%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%windir%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo C# compiler not found: install .NET Framework 4.8 ^(Windows Update^) and retry.
  exit /b 1
)
rem The 3D view inside the window is drawn by the Microsoft Edge WebView2 control: lib\webview2 holds its files
rem (see lib\README.txt for where they come from).
if not exist lib\webview2\Microsoft.Web.WebView2.WinForms.dll (
  echo lib\webview2 is empty: see lib\README.txt
  exit /b 1
)
if not exist bin mkdir bin
"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /win32icon:..\branding\ucase.ico /out:bin\RouteFab.Connector.exe ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.Security.dll ^
  /r:lib\webview2\Microsoft.Web.WebView2.Core.dll /r:lib\webview2\Microsoft.Web.WebView2.WinForms.dll ^
  ..\solidworks\addin\src\Http.cs ..\solidworks\addin\src\Settings.cs ..\solidworks\addin\src\AppFolders.cs ..\solidworks\addin\src\SettingsForm.cs ..\solidworks\addin\src\Branding.cs ..\solidworks\addin\src\UpdateCheck.cs ^
  ..\solidworks\addin\src\Vault.cs ..\solidworks\addin\src\VaultAdmin.cs ..\solidworks\addin\src\VaultAttach.cs ..\solidworks\addin\src\VaultDialogs.cs ..\solidworks\addin\src\VaultFeature.cs ..\solidworks\addin\src\WindowPlace.cs ^
  /recurse:src\*.cs
if errorlevel 1 (
  echo BUILD FAILED
  exit /b 1
)
rem the control's files stand beside the program, the way the setup installs them
copy /y lib\webview2\Microsoft.Web.WebView2.Core.dll bin\ >nul
copy /y lib\webview2\Microsoft.Web.WebView2.WinForms.dll bin\ >nul
for %%A in (x64 x86) do (
  if not exist bin\webview2\%%A mkdir bin\webview2\%%A
  copy /y lib\webview2\%%A\WebView2Loader.dll bin\webview2\%%A\ >nul
)
if "%ROUTEFAB_SIGN%"=="1" if exist "%~dp0..\tools\sign.cmd" (
  call "%~dp0..\tools\sign.cmd" bin\RouteFab.Connector.exe || exit /b 1
)
echo.
echo Built bin\RouteFab.Connector.exe
