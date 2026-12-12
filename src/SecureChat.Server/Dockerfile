# Контекст сборки — корень репозитория (в docker-compose.yml: context: .).
# Server ссылается на проекты Core и Security, поэтому их исходники должны попадать в контекст.
# ---------- Сборка ----------
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

# слой restore: csproj-файлы редко меняются — NuGet-пакеты кэшируются
COPY src/SecureChat.Server/SecureChat.Server.csproj src/SecureChat.Server/
COPY src/SecureChat.Core/SecureChat.Core.csproj src/SecureChat.Core/
COPY src/SecureChat.Security/SecureChat.Security.csproj src/SecureChat.Security/
RUN dotnet restore src/SecureChat.Server/SecureChat.Server.csproj

COPY src/SecureChat.Server/ src/SecureChat.Server/
COPY src/SecureChat.Core/ src/SecureChat.Core/
COPY src/SecureChat.Security/ src/SecureChat.Security/
RUN dotnet publish src/SecureChat.Server/SecureChat.Server.csproj -c Release -o /app/publish --no-restore

# ---------- Рантайм ----------
FROM mcr.microsoft.com/dotnet/aspnet:9.0
WORKDIR /app

# curl для HEALTHCHECK (в aspnet-образе его нет — без него контейнер вечно unhealthy)
RUN apt-get update && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

# Непривилегированный пользователь: процесс сервера и docker exec — не root.
# /data (bind-mount) должен быть доступен uid 1000 на запись: на Docker Desktop
# (Windows/macOS) монтируется доступным для всех, на Linux-хосте — chown -R 1000 ./data.
RUN useradd --system --uid 1000 --shell /usr/sbin/nologin securechat

COPY --from=build /app/publish .

USER securechat

# БД (server.db + WAL), логи и аватары пишутся в CWD процесса:
# в docker-compose CWD = /data (том), конфиг читается из /app (ContentRoot зафиксирован в Program.cs).
EXPOSE 9000

HEALTHCHECK --interval=30s --timeout=5s --start-period=15s --retries=3 \
    CMD ["/bin/sh", "-c", "curl -fsS http://localhost:9000/health || exit 1"]

# абсолютный путь: CWD контейнера = /data (том данных), dll живёт в /app
ENTRYPOINT ["dotnet", "/app/Server.dll"]
