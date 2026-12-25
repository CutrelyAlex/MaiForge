@echo off
setlocal
rem Prefer a user-local .NET 10 SDK when an older system host shadows it.
if exist "%USERPROFILE%\.dotnet\sdk\10.0.*" (
  set "DOTNET_ROOT=%USERPROFILE%\.dotnet"
  set "PATH=%USERPROFILE%\.dotnet;%PATH%"
)
pushd "%~dp0" || exit /b 1
dotnet %*
set "RESULT=%ERRORLEVEL%"
popd
exit /b %RESULT%
