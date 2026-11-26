@echo off
cd /d "%~dp0"
git status --porcelain | findstr . >nul
if %errorlevel% neq 0 (
    echo Nenhuma alteracao encontrada.
    timeout /t 3 >nul
    exit /b 0
)
git pull --rebase
git add .
for /f "tokens=1-3 delims=/ " %%a in ("%date%") do set data=%%c-%%b-%%a
git commit -m "Update automatico: %data% %time:~0,5%"
git push
if %errorlevel% neq 0 (
    color 0C
    echo.
    echo ERRO AO ENVIAR PARA O GITHUB! Verifique a mensagem acima.
    pause
    exit /b 1
)
color 0A
echo.
echo Sincronizado com sucesso com SmartHidro-V2!
timeout /t 3 >nul
