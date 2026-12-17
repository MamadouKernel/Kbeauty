@echo off
rem Runs Keke Beauty without Docker: the API and the website in two windows, with the local PostgreSQL.
rem First time only: powershell -ExecutionPolicy Bypass -File scripts\setup-local.ps1
setlocal
cd /d "%~dp0"

netstat -ano | findstr /r /c:":8080 .*LISTENING" /c:":4200 .*LISTENING" >nul
if not errorlevel 1 (
  echo Le port 8080 ou 4200 est deja pris. Si Keke Beauty tourne dans Docker, lancez stop.cmd d'abord.
  exit /b 1
)

if not exist src\frontend\keke-beauty-web\node_modules (
  pushd src\frontend\keke-beauty-web
  call npm ci
  popd
)

start "Keke Beauty - API" cmd /k dotnet run --project src\backend\src\KekeBeauty.Api --launch-profile http
start "Keke Beauty - Site" /d src\frontend\keke-beauty-web cmd /k npm start

echo.
echo Les deux fenetres se lancent. Au bout d'une minute environ :
echo   Site   http://localhost:4200
echo   API    http://localhost:8080/scalar
echo E-mails : envoyes pour de vrai si un compte SMTP est configure, sinon affiches dans la fenetre de l'API.
echo Pour arreter : fermez les deux fenetres. Les donnees sont conservees.
endlocal
