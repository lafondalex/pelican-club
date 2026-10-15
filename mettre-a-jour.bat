@echo off
REM Met PellicanLock a jour depuis GitHub puis le relance.
REM Fermer d abord l ecran de verrouillage (Ctrl+Alt+Q ou 5 clics sur l horloge).
cd /d "%~dp0"
echo Fermeture de PellicanLock...
taskkill /IM PellicanLock.exe /F >nul 2>&1
timeout /t 2 /nobreak >nul
echo Telechargement de la derniere version...
git pull --ff-only
if errorlevel 1 (
  echo.
  echo ERREUR : la mise a jour a echoue. PellicanLock n a pas ete relance.
  pause
  exit /b 1
)
echo Relance de PellicanLock...
start "" "%~dp0PellicanLock.exe"
