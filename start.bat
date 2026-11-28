@echo off
rem SecureChat: запуск сервера одной командой (двойной клик тоже работает)
chcp 65001 >nul
cd /d "%~dp0"

if not exist .env (
    copy .env.example .env >nul
    echo.
    echo [!] Файл .env создан из шаблона. Заполните JWT_SECRET ^(и SMTP_* для реальной почты^), затем запустите снова.
    echo.
    pause
    exit /b 1
)

echo Запуск сервера...
docker compose up -d --build
if errorlevel 1 (
    echo.
    echo [!] Ошибка запуска docker compose — проверьте, что Docker Desktop работает.
    pause
    exit /b 1
)

echo.
echo Статус:
docker compose ps
echo.
echo Локально:  http://localhost:9000/health
echo Клиент:    адрес сервера ws://localhost:9000/ (или домен за reverse-proxy)
echo Остановить: stop.bat
pause
