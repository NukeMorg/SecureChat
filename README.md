# SecureChat Enterprise

Корпоративный мессенджер со сквозным шифрованием (E2E): личные чаты (Direct) и групповые каналы с распределением группового ключа через 1-1 E2E и Sender Keys ratchet. WPF-клиент (Windows) + сервер на ASP.NET Core (SignalR) + SQLite.

- **Транспорт:** SignalR (`/hub`), авто-реконнект 1с→30с, статусы `Sent → Delivered → Read`
- **Крипто-стек (единый, без внешних крипто-библиотек):** RSA-2048 + AES-256-GCM + HMAC-SHA256
- **Роли:** `Admin` / `Employee` (создание чатов доступно всем; каналы-трансляции публикуют владелец и админы канала)
- **Логи:** всегда English, `InvariantCulture`, ISO 8601 UTC; аудит — файл + таблица `AuditLog` (append-only)
- **Документация:** только этот `README.md`

---

## 1. Архитектура

```
SecureChat.slnx
├── src/
│   ├── SecureChat.Core/          # Контракты протокола (Contracts/), ProtocolLimits, Validators,
│   │                             #   TextNormalizer, FileSizeFormatter, PathSanitizer
│   ├── SecureChat.Crypto/        # Криптография E2E: CryptoService (RSA-2048/AES-GCM), ChannelCrypto (ratchet)
│   ├── SecureChat.Export/        # Экспорт и агрегация: ChatAggregator, IStatsRenderer, Excel/Word/Text рендеры
│   ├── SecureChat.Security/      # PasswordHasher (BCrypt 12 + легаси PBKDF2), PiiMasker
│   ├── SecureChat.Server/        # ASP.NET Core: Hubs/ (ChatHub), Auth/ (JWT, сессии, коды),
│   │                             #   Data/ (SqliteConnectionFactory + репозитории), Services/
│   └── SecureChat.Client/        # WPF MVVM + DI: Views/, ViewModels/, Models/, Services/,
│                                 #   Helpers/, Printing/, Themes/, Resources/
└── tests/
    └── SecureChat.Tests/         # xUnit (Core/, Crypto/, Export/, Security/, Server/, Client/, Fixtures/)
```

- **Клиент** — WPF MVVM (`CommunityToolkit.Mvvm`, `ObservableObject`/`RelayCommand`) **с DI-контейнером** (`Microsoft.Extensions.DependencyInjection`): сервисы — singleton'ы, окна и ViewModel'и собираются контейнером; ViewModel не знает о представлениях — окна создаёт `WindowFactory` через `IWindowFactory`, диалоги идут через `IDialogService`. Сессия (`UserSession` с JWT и ключами) живёт в `ISessionContext` и передаётся ViewModel через конструктор. Крипто-оркестрация вынесена из ViewModel в тестируемые сервисы: `DirectMessageService` (композиция/расшифровка Direct), `ChannelKeyService` (ротация/приём GroupKey, расшифровка канала), `ContactPublicKeyService` (кэш ключей собеседников); нейтральные тексты — `ChatTexts`. Тёмная/светлая темы (`Themes/*.xaml`, `DynamicResource`).
- **Сервер** — `WebApplication` + `MapHub<ChatHub>("/hub")`; SQLite через `Microsoft.Data.Sqlite` (параметризованные запросы); SMTP-коды подтверждения (dev-режим — код в лог). Доступ к данным — репозитории по доменам за узкими интерфейсами (`IUserRepository`, `IThrottleRepository`, `IMessageRepository`, `IChannelRepository`, `IAuditRepository`); строку подключения и схему/миграции знает только `SqliteConnectionFactory` (`IDbConnectionFactory`). Прочие зависимости через DI (`IEmailService`, `IJwtTokenService`, `ISessionRepository`, `IVerificationCodeStore`, `RateLimiter`).
- **Единый список чатов**: контакты и каналы в одном списке (как в Telegram), шаблоны через `ChatItemTemplateSelector`.

### Модель E2E

**Direct:** сессионный AES-ключ диалога шифруется RSA-2048 получателю (`EncryptedKey`) и себе (`EncryptedKeySelf` — расшифровка своей истории). Сообщение — AES-256-GCM.

**Channel:** `GroupKey` (32 байта CSPRNG) генерируется Owner локально и передаётся каждому участнику через 1-1 E2E (RSA + AES-GCM) — `GroupKeyDelivery`. Сервер хранит только RSA-блоки (`ChannelKeys`) для восстановления после перезапуска клиента, **открытый ключ серверу недоступен**. Чаты бывают двух типов (столбец `Channels.Type`): **группа** — пишут все участники, **канал** (трансляция) — публикуют только владелец и назначенные им админы канала (проверка на сервере по метаданным `SenderId`/`Role`, E2E не нарушается); состав/роли участников меняют менеджеры канала (владелец/админы) или серверный Admin — смена ролей не меняет состав, поэтому ротация ключа не требуется.

**Sender Keys ratchet (HMAC-SHA256):**
```
ChainKey₀(sender) = HMAC-SHA256(GroupKey, "chain" || senderId)
MessageKey(i)     = HMAC-SHA256(ChainKey(i), 0x02)
ChainKey(i+1)     = HMAC-SHA256(ChainKey(i), 0x01)
```
Шифрование сообщения — AES-256-GCM на `MessageKey(i)`, в сообщении — `ChainIteration`. Приём: «догон» цепочки до итерации, replay (итерация позади курсора) — reject. Ротация GroupKey — на add/remove/ban участника (backward/forward secrecy), все цепочки сбрасываются.

Сервер видит только: `ChannelId`, `SenderId`, `ChainIteration`, шифртекст, метаданные.

## 2. Схема БД (SQLite, миграции через `PRAGMA user_version`)

| Таблица | Назначение |
|---|---|
| `Clients` | Id, Email (uniq), PasswordHash (BCrypt), Salt (легаси), PublicKey, UserName, **Role** (`Admin`/`Employee`), **IsActive**, **Status**, **AvatarPath** |
| `Sessions` | Jti (ключ сессии из JWT), UserId, CreatedAt, **ExpiresAt** (7 дней) |
| `EmailRateLimits` | 3 письма / 15 мин на email |
| `LoginAttempts` | Неудачные входы: 5 / 15 мин на email ИЛИ IP |
| `Messages` | MessageId (uniq), SenderId, ReceiverId (Direct) / **ChannelId** (канал), EncryptedKey(+Self), Nonce/Ciphertext/Tag, ContentType, FileName/Size, **ChainIteration**, **ReplyToMessageId**, **IsEdited/EditedAt**, **DeletedAt**, Timestamp (ISO 8601 UTC), Status |
| `Contacts` | Симметричная пара (UserId, ContactId) |
| `Channels` / `ChannelMembers` | Id (GUID), Name (uniq), OwnerId, **Type** (`Group` — пишут все / `Channel` — трансляция: публикуют владелец и админы); участники (Role: Owner/Admin/Member) |
| `ChannelKeys` | Зашифрованные RSA-копии GroupKey per member (Version) |
| `AuditLog` | **Append-only** (триггеры запрещают UPDATE/DELETE): Timestamp UTC, ActorId, Action, TargetId, Result, IpAddress |

Миграции идемпотентны: v1 (роли/аудит), v2 (каналы), v3 (HR→Manager), v4 (сессии: plaintext-токены → JWT, ключ `jti`), v5 (роль Manager удалена → Employee; каналы различают `Group`/`Channel`), v6 (таблицы кодов подтверждения удалены — коды переехали в память, `VerificationCodeStore`). Все соединения открываются с `PRAGMA foreign_keys = ON` — внешние ключи реально действуют.

## 3. Протокол обмена (SignalR, `/hub`)

**Client → Server (хаб-методы):** `SendEmailCode`, `Login`, `RegisterAccount`, `Hello` (только по JWT), `Logout`, `SendMessage`, `Ack(Delivered/Read — только получателем)`, `GetHistory` (курсор 50), `GetContacts`, `GetPublicKey`, `GetUserInfo`, `UpdatePublicKey` (публикация ключа с нового устройства), `AddContact`, `UpdateProfile`, `UpdateStatus`, `UploadAvatar`, `GetUserProfile`, `ChangePassword`, `EditMessage` (Direct, окно 15 мин), `DeleteMessage` (soft; в каналах — также менеджеру канала), `BanUser`/`UnbanUser`/`ChangeRole`/`GetAuditLog` (Admin; бан отвязывает соединения пользователя от сессии), `CreateChannel` (любой пользователь; тип `Group`/`Channel`), `GetChannels`/`GetChannelMembers`/`JoinChannel`/`LeaveChannel`/`AddChannelMember`/`RemoveChannelMember`/`SetChannelMemberRole` (менеджеры канала: владелец/админы; серверный Admin — для починки), `SendGroupKeyDelivery`, `SendChannelKeyRotated`, `SendChannelMessage` (в `Channel` — только владелец/админы), `GetChannelHistory`. Методы требуют аутентификации (в т.ч. `GetPublicKey`/`GetUserInfo`); сообщения лимитируются 30/10 с на соединение.

**Server → Client (только push-события):** `IncomingMessage`, `IncomingChannelMessage`, `DeliveryStatus`, `UserOnline/Offline`, `UserProfileUpdated`, `Error`, `Banned`, `GroupKeyDelivery`, `ChannelKeyRotated`, `ChannelMemberAdded/Removed/RoleChanged`, `MessageEdited`, `MessageDeleted`.

**Все запрос-ответные методы — typed invoke**: результат возвращается как значение хаб-метода (`InvokeAsync<T>` на клиенте), без событий-подтверждений и ручных таймаутов: аутентификация (`Login`, `RegisterAccount`, `Hello`, `SendEmailCode`, `Logout`), контакты (`GetContacts`, `GetPublicKey`, `GetUserInfo`, `AddContact`), история (`GetHistory`, `GetChannelHistory`), профиль (`GetUserProfile`, `UpdateProfile`, `UpdateStatus`, `UploadAvatar`, `UpdatePublicKey`, `ChangePassword`), админ (`BanUser`, `UnbanUser`, `ChangeRole`, `GetAuditLog`), каналы (все операции). Хаб разделён на домены партиалами (`ChatHub.Auth/Channels/Direct/Admin/Profile.cs`).

Валидация — на сервере (`Core/Validators`): email без ограничений домена (`RegexOptions.NonBacktracking`, ReDoS-safe), пароль ≥8 (буква+цифра), UserName 1–100, текст 1–4000, лимиты шифртекста (текст 16 500 / файл 35 000 000 base64-символов ≈ 25 МБ), запрет управляющих символов кроме `\n`/`\t`. Все лимиты длин — из единого источника `Core/ProtocolLimits`. NFC-нормализация — на клиенте до шифрования.

### Изменения поведения после ревью (2026-11-28)

- **Порядок Login/Hello**: с typed-invoke ответ приходит после push-событий (`IncomingMessage`/`UserOnline`). Недоставленные при первом входе pending-сообщения клиент добирает загрузкой истории при открытии диалога; на сервере они остаются `Status='Sent'` до Ack и повторно пушатся при следующем реконнекте.
- **Повтор с тем же MessageId — первая запись выигрывает** (`ON CONFLICT DO NOTHING`, закреплено тестом `SaveMessage_DuplicateId_DoesNotOverwrite`): повтор/подделка с существующим id не затирает сохранённое сообщение; клиент при ретрае генерирует новый id.
- **Коды подтверждения email живут в памяти процесса** (`VerificationCodeStore`): рестарт сервера инвалидирует невыполненные коды (TTL 10 мин — пользователь запрашивает новый); при 2+ инстансах за балансировщиком регистрацию нужно переводить на Redis. Одно-использование кода атомарно.
- **Серверный Admin без членства в канале**: может смотреть состав (`GetChannelMembers`), добавлять и удалять участников, менять роли и удалять сообщения — но удалить владельца (`CannotRemoveOwner`) и назначить роль `Owner` (`InvalidRole`) не может никто.
- **Лимит создания каналов**: 10 успешных созданий в час на пользователя (`RateLimit`) — анти-сквоттинг глобально уникальных имён.
- **Канал-трансляция**: публикация не-менеджером больше не отбрасывается молча — клиент получает `Error {Forbidden}`.
- **Logout** выводит соединение из групп каналов (после него групповые push'и в закрывающееся соединение не уходят); при бане соединения снимаются с групп до анрегистрации из реестра.

## 4. Запуск

**Dev:**
```
dotnet run --project src/SecureChat.Server        # http://*:9000, /health → Healthy
dotnet run --project src/SecureChat.Client        # WPF-клиент
dotnet test tests/SecureChat.Tests/SecureChat.Tests.csproj
```
Конфигурация `appsettings.json` (Client и Server) хранится в репозитории и не содержит секретов. Секреты — только через user-secrets:
```
cd src/SecureChat.Server && dotnet user-secrets set "Smtp:SenderPassword" "..."
cd src/SecureChat.Server && dotnet user-secrets set "Jwt:Secret" "<минимум 32 символа>"
```
Без `Jwt:Secret` подпись JWT — встроенный dev-секрет (с предупреждением в логе, только для локальных экспериментов). Без реального SMTP (`UseRealSmtp: false`) код подтверждения печатается в лог сервера (dev-режим).

### Запуск в Docker

Сервер упакован в контейнер (`src/SecureChat.Server/Dockerfile`, многоэтапная сборка); `docker-compose.yml` поднимает его с томом под данные и конфигурацией через переменные окружения.

```
cp .env.example .env          # заполнить JWT_SECRET (>=32 символов) и SMTP_* (опционально)
docker compose up --build -d  # http://localhost:9000/health -> Healthy
```

- Данные: том `./data` — `server.db` (+WAL), логи, аватары. CWD процесса = `/data`, конфиг читается из `/app` (ContentRoot зафиксирован в `Program.cs`).
- **Non-root**: процесс в контейнере работает от пользователя `securechat` (uid 1000), `docker exec` тоже попадает под ним. На Docker Desktop (Windows/macOS) bind-mount доступен ему сразу; на Linux-хосте при первом запуске выполните `chown -R 1000:1000 ./data`, иначе SQLite ответит `attempt to write a readonly database`.
- **Конфигурация вне кода (задание 1.3)**: порт — `SERVER_BASE_URL` (`Server__BaseUrl`), URL БД — `DATABASE_CONNECTION_STRING` (`Database__ConnectionString`, по умолчанию файл в томе `/data`), секреты — `JWT_SECRET`, `SMTP_*` (двойное подчёркивание = разделитель секций). Пустой `JWT_SECRET` — встроенный dev-секрет с предупреждением в логе.
- Доступ — по локальной сети (`9000:9000`); хост-часть маппинга задаётся `CHAT_BIND` в `.env` (`127.0.0.1:9000` — доступ только с той же машины).
- Персистентность: `docker compose down && docker compose up -d` — аккаунты и сообщения сохраняются.

### Деплой на VPS: клиенты из разных сетей

Сценарий «скачал клиент → сразу пользуется»: IP сервера вшивается в клиент, пользователи ничего не настраивают.

**1. Сервер на VPS** (Linux + Docker):

```
cp .env.example .env          # JWT_SECRET (>=32 симв.) — обязательно; SMTP_* — реальный SMTP
docker compose up --build -d  # на Linux-хосте при первом запуске: chown -R 1000:1000 ./data
```

Проверка: `curl http://localhost:9000/health` → `Healthy`. Откройте порт 9000 в firewall (`ufw allow 9000/tcp`) и убедитесь, что снаружи отвечает `http://<IP-VPS>:9000/health`.

**2. Адрес сервера в клиенте** — одна строка в `src/SecureChat.Client/appsettings.json`:

```
"Server": { "Url": "ws://<IP-VPS>:9000/" }
```

Приоритет адреса на клиенте: ключ `ServerUrl` в `%APPDATA%\SecureChat\config.json` (ручной override без пересборки) → `Server:Url` из `appsettings.json` → `ws://localhost:9000/` (dev-fallback). Схема `ws://`/`wss://` конвертируется автоматически (`NetworkService.NormalizeHubUrl`). Если основной адрес недоступен, клиент автоматически подключается на `ws://localhost:9000/` (fallback в `NetworkService.ConnectAsync`), и сессия привязывается к фактически работающему серверу — локальный сервер продолжает работать при недоступном VPS.

**3. Релиз клиента** — самодостаточная папка, .NET Runtime на машине пользователя не требуется:

```
dotnet publish src/SecureChat.Client -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish/client
```

Содержимое `publish/client` (крупный `Client.exe` + нативные WPF-dll + `appsettings.json`) запаковывается в zip и раздаётся пользователям: при запуске клиент сразу подключается к вшитому адресу, дальше — регистрация (код на email) и вход. `appsettings.json` лежит рядом с exe — адрес сервера можно поменять на конкретной машине без пересборки.

> По IP транспорт не шифрованный (`ws://`): E2E-контент сообщений защищён шифрованием на клиенте, но токен сессии и метаданные идут в открытом виде. Для TLS нужен домен — см. раздел ниже.

### Публикация в интернете (reverse-proxy с TLS)

Для TLS нужен домен (Let's Encrypt не выпускает сертификаты на голый IP). Встроен reverse-proxy Caddy с автоматическими сертификатами — сервис под compose-профилем `tls`:

```
# .env: DOMAIN=chat.example.com, ACME_EMAIL=you@example.com, CHAT_BIND=127.0.0.1:9000
docker compose --profile tls up -d
```

Caddy слушает 80/443 (HTTP-01 challenge, редирект на HTTPS, WebSocket `/hub` — без доп. настройки) и проксирует на `server:9000`. Затем пересоберите клиент с `wss://домен/` в `src/SecureChat.Client/appsettings.json` (раздел «Деплой на VPS», шаги 2–3). Альтернатива — любой внешний reverse-proxy (nginx/traefik) перед портом 9000.

```
start.bat            # Windows: поднять сервер (эквивалент docker compose up -d --build)
stop.bat             # остановить (данные в ./data сохраняются)
```

### Жизненный цикл образа (задание 1.4)

Тег версии задаётся в `.env` (`SERVER_IMAGE=<ваш-логин>/securechat-server:1.0.0`) — `docker compose build` присваивает его образу.

```
docker compose build          # сборка + тег версии из SERVER_IMAGE
docker login                  # ваш аккаунт Docker Hub
docker compose push           # публикация: <ваш-логин>/securechat-server:1.0.0
```

Запуск на другой машине из реестра:

```
docker pull <ваш-логин>/securechat-server:1.0.0
SERVER_IMAGE=<ваш-логин>/securechat-server:1.0.0 docker compose up -d
```

Новая версия приложения → поднять тег в `.env` (например, `1.1.0`) → `docker compose build` → `docker compose push`; `latest`-тег поддерживать не обязательно.

## 5. Сборка инсталлятора (Inno Setup)

```
dotnet publish src/SecureChat.Client -c Release -r win-x64 --self-contained
```
Пакет Inno Setup (установка в Program Files, ярлыки, деинсталлятор) собирается по опубликованному выводу; сам `.iss`-скрипт в репозитории не хранится. Code signing — самоподписанный сертификат для демо (`signtool sign /f cert.pfx`).

## 6. Локализация и интернационализация (i18n/L10n)

Проект разделён два процесса в соответствии с индустриальной методологией:

**Интернационализация (i18n, инженерная база — сделана разработчиком):**
- все строки UI вынесены из кода в ресурсы: `src/SecureChat.Client/Resources/Strings.resx` (нейтральные, RU) + `Strings.en.resx` (культура `en`);
- доступ из XAML — `{Binding [Ключ], Source={x:Static local:LocalizationSource.Instance}}`, из кода — `LocalizationSource.Get("Ключ")`; смена языка на лету — `LocalizationSource.Refresh()` (INPC по `Item[]`);
- Unicode/UTF-8 повсеместно; NFC-нормализация текста до шифрования;
- форматы абстрагированы от кода: даты/числа — через `CultureInfo`/`DateTimeFormatInfo`/`NumberFormatInfo` текущей культуры потока; WPF-привязки культуро-зависимы (`FrameworkElement.Language` метаданные);
- единицы измерения — из ресурсов (`UnitBytes/UnitKilobytes/UnitMegabytes`), число — `FileSizeFormatter` (покрыт тестами на `ru-RU`/`en-US`);
- гибкий UI: авто-размеры, `TextWrapping`, `TextTrimming` — рассчитаны на разную длину перевода.

**Локализация (L10n, наполнение):**
- переводы живут только в ресурсных файлах — добавление языка = копия `Strings.resx` с суффиксом культуры (`Strings.de.resx`) + перевод значений, код не меняется;
- локаль хранится в полном формате ISO 639 + ISO 3166: **`ru-RU`, `en-US`** (`config.json → Language`), выбор — Вид → Настройки, применяется на лету (`CurrentCulture` + `CurrentUICulture` потока);
- конвенция семантических ключей: `Menu*` — корневые меню, `Mi*` — пункты меню, `Select*`/`Message*`/`No*` — тексты сообщений и состояний, `Unit*` — единицы измерения;
- логи и аудит **не локализуются** (всегда English, InvariantCulture, ISO 8601 UTC);
- форматирование данных (даты `g`, числа `N0`, размеры файлов) — только на отображении; на проводе и в БД — ISO 8601 UTC / InvariantCulture.

## 7. Политики

- **Пароли:** BCrypt, work factor 12, уникальная соль. Легаси-PBKDF2 (10 000, SHA-256) проверяется и прозрачно обновляется до BCrypt при первом успешном входе. Смена пароля отзывает все сессии.
- **Сессии:** JWT HS256 (`Jwt:Secret`, ≥32 символа), claims `sub`/`jti`; строка сессии (`jti`) хранится в `Sessions`, TTL — `Jwt:LifetimeDays` (7 дней), clock skew — 30 с. `Hello` строго по JWT: подпись и срок проверяются криптографически, состояние сессии и активность пользователя — хранилищем. `Logout` — удаление сессии; бан/смена пароля — удаление всех сессий пользователя. Автологин («Запомнить меня»): закрытие окна не отзывает сессию — следующий запуск входит по сохранённому JWT; без «Запомнить меня» и при «Сменить аккаунт» сессия отзывается.
- **Rate limiting:** логин 5/15 мин (email OR IP), письма 3/15 мин, проверка кода 5 попыток/10 мин (анти-брутфорс, in-memory `RateLimiter`), сообщения 30/10 с на соединение, размер — лимит шифртекста.
- **Коды подтверждения** — в памяти процесса (`VerificationCodeStore`, TTL 10 мин, single-use, в БД не пишутся). Рестарт сервера инвалидирует невыполненные коды; при масштабировании на 2+ инстанса хранилище заменяется на Redis той же сигнатурой `IVerificationCodeStore`.
- **DPAPI:** токен и приватный ключ в `%APPDATA%\SecureChat\config.json` шифруются `ProtectedData` (CurrentUser, префикс `dpapi:`).
- **Логи:** Serilog; файл JSON (10 МБ × 14, `logs/server-.log`), аудит отдельным файлом + `AuditLog`; всё English/UTC; PII маскируется (`PiiMasker`).
- **Экспорт/печать (только клиент):** результат статистики чата (`ChatAggregator`) во всех формах — красивый вывод в консоль (`TextStatsRenderer` + `AllocConsole`), сохранение в текстовый файл (.txt, UTF-8), Excel (ClosedXML, formula-injection префикс `'`, даты/числа `CurrentCulture`, ≤50 000 строк), Word (OpenXML, XXE: `DtdProcessing.Prohibit`+`XmlResolver=null`), печать (FlowDocument, номера страниц, водяной знак «Конфиденциально», опция «без вложений», XPS как PDF-альтернатива). Агрегаты — один `ChatAggregator`, рендеры `IStatsRenderer`.

## 8. Модель угроз и остаточные риски

**Обеспечивается:** E2E Direct и Channel (сервер не видит plaintext и ключи); распределение/ротация GroupKey только через 1-1; replay-защита ratchet; брутфорс-защита (логин, письма, проверка кода); append-only аудит; секреты вне репо; DPAPI для локальных секретов; серверная валидация; файлы вложений сохраняются с санитизацией имени (только в Downloads, без перезаписи).

**Остаточные риски (осознанные ограничения):**
- Публичные ключи собираются с сервера без сверке отпечатков (TOFU): злонамеренный сервер может подменить ключ собеседника (MITM). Следующий шаг — UI-сверка отпечатков ключей.
- Нет post-compromise security для Direct-чатов (долгоживущий сессионный ключ) и для каналов (не полный Double Ratchet); компрометация GroupKey раскрывает сообщения текущей версии ключа.
- Ротация GroupKey — только на add/remove/ban, не по расписанию; если Owner офлайн в момент бана — ротация при его возвращении.
- Транспорт по умолчанию `ws://` без шифрования (доступ по IP с VPS): токен сессии и метаданные видны в пути; E2E-контент защищён. TLS появляется после привязки домена (compose-профиль `tls`, Caddy — см. раздел «Публикация в интернете»); HSTS — на прокси.
- RSA-паддинг PKCS#1 v1.5 (не OAEP) — сохранено для совместимости со старой историей.
- Редактирование сообщений — только Direct (ratchet каналов не позволяет перешифровать старую итерацию); файлы в каналах — только живые (история — по имени).
- Нет антивирус-скана вложений; серверная модерация отсутствует (E2E).
- Один инстанс сервера, без горизонтального масштабирования; SQLite (в проде — PostgreSQL); rate-limiter и коды подтверждения — in-memory per-instance (при 2+ инстансах — Redis).
- Экспорт/печать — только клиент; серверный экспорт — метаданные (Admin).
- Автологин хранит зашифрованный DPAPI-токен; компрометация учётной записи Windows раскрывает его.
