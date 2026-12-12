# SecureChat Enterprise

Корпоративный мессенджер со сквозным шифрованием (E2EE): личные чаты (Direct), групповые чаты и каналы-трансляции с распределением группового ключа через 1-1 E2E и Sender Keys ratchet. WPF-клиент (.NET 9, Windows) + сервер на ASP.NET Core (.NET 9, SignalR) + SQLite.

- **Транспорт:** SignalR (`/hub`), авто-реконнект `1с → 2с → 4с → 8с → 16с → 30с`, статусы `◷ (Sending) → ✓ (Sent/UserOffline) → ✓✓ (Delivered) → ✓✓ акцентный (Read)` (без отката)
- **Крипто-стек (стандартная криптография .NET, без сторонних крипто-библиотек):** RSA-2048 + AES-256-GCM + HMAC-SHA256; пароли — BCrypt (work factor 12)
- **Идентификация и роли:** уникальный `@username` (поиск и добавление контактов) + `DisplayName`; роли сервера `Admin` / `Employee`, роли каналов/групп `Owner` / `Admin` / `Member`
- **Логи:** Serilog (JSON в файлы + консоль), всегда English, `InvariantCulture`, ISO 8601 UTC; аудит — `logs/audit-.log` + таблица `AuditLog` (append-only)
- **Документация:** этот `README.md` и встроенное «Руководство пользователя» в клиенте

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
│   ├── SecureChat.Server/        # ASP.NET Core: Hubs/ (ChatHub.*), Auth/ (JWT, сессии, коды),
│   │                             #   Data/ (SqliteConnectionFactory + репозитории), Services/
│   └── SecureChat.Client/        # WPF MVVM + DI: Views/, ViewModels/, Models/, Services/,
│                                 #   Helpers/, Printing/, Themes/, Resources/, Images/
└── tests/
    └── SecureChat.Tests/         # xUnit (Core/, Crypto/, Export/, Security/, Server/, Client/, Fixtures/)
```

- **Клиент** — WPF MVVM (`CommunityToolkit.Mvvm`, `ObservableObject`/`RelayCommand`) **с DI-контейнером** (`Microsoft.Extensions.DependencyInjection`): сервисы — singleton'ы, окна и ViewModel'и собираются контейнером; ViewModel не зависит от представлений — окна создаёт `WindowFactory` через `IWindowFactory`, диалоги идут через `IDialogService`. Сессия (`UserSession` с JWT и ключами) хранится в `ISessionContext` и передаётся ViewModel через конструктор. Крипто-оркестрация вынесена из ViewModel в тестируемые сервисы: `DirectMessageService` (композиция/расшифровка Direct), `ChannelKeyService` (ротация/приём GroupKey, расшифровка канала), `ContactPublicKeyService` (кэш ключей собеседников); нейтральные тексты и маппинг статусов — `ChatTexts`. Тёмная/светлая темы (`Themes/*.xaml`, `DynamicResource`), локализация RU/EN (`Resources/Strings*.resx`).
- **Сервер** — `WebApplication` + `MapHub<ChatHub>("/hub")` + `GET /health` (`Healthy`); SQLite через `Microsoft.Data.Sqlite` (параметризованные запросы); SMTP-коды подтверждения через MailKit (dev-режим — код печатается в лог). Доступ к данным — репозитории по доменам за узкими интерфейсами (`IUserRepository`, `IThrottleRepository`, `IMessageRepository`, `IChannelRepository`, `IAuditRepository`); строку подключения и схему знает только `SqliteConnectionFactory` (`IDbConnectionFactory`). Прочие зависимости через DI (`IEmailService`, `IJwtTokenService`, `ISessionRepository`, `IVerificationCodeStore`, `ConnectionRegistry`, `RateLimiter`).
- **Единый список чатов**: контакты и каналы/группы в одном списке (`CompositeCollection`, выбор шаблона через `ChatItemTemplateSelector`, бейдж непрочитанных `● N` с сокращением `99+`). Поиск контактов и добавление по `@username + Enter` объединены в едином поле над списком; создание канала/группы — кнопка `+` в нижней части левой панели.

### Модель E2E

**Direct:** сессионный AES-ключ диалога (32 байта CSPRNG) шифруется RSA-2048 получателю (`EncryptedKey`) и себе (`EncryptedKeySelf` — расшифровка своей истории). Сообщение и вложения шифруются AES-256-GCM.

**Каналы и группы:** `GroupKey` (32 байта CSPRNG) генерируется локально и передаётся каждому участнику через 1-1 E2E (RSA + AES-GCM) — `GroupKeyDelivery`. Сервер хранит только RSA-блоки (`ChannelKeys`) для восстановления после перезапуска клиента, **открытый ключ серверу недоступен**. Чаты бывают двух типов (столбец `Channels.Type`):
- **`Group` (группа)** — пишут все участники;
- **`Channel` (канал-трансляция)** — публикуют только владелец (`Owner`) и назначенные им админы канала (`Admin`, проверка на сервере по метаданным `SenderId`/`Role`, E2E не нарушается).

Состав/роли участников меняют менеджеры канала (владелец/админы, причём назначать/снимать админов может только владелец или серверный `Admin`) или серверный `Admin` — смена ролей не меняет состав и применяется на клиенте сразу по событию `ChannelMemberRoleChanged`, поэтому ротация ключа не требуется.

**Sender Keys ratchet (HMAC-SHA256):**
```
ChainKey₀(sender) = HMAC-SHA256(GroupKey, "chain" || senderId)
MessageKey(i)     = HMAC-SHA256(ChainKey(i), 0x02)
ChainKey(i+1)     = HMAC-SHA256(ChainKey(i), 0x01)
```
Шифрование сообщения/файла — AES-256-GCM на `MessageKey(i)`, в сообщении передаётся `ChainIteration`. Приём живых сообщений: «догон» цепочки до итерации (ограничен `MaxCatchUpIterations = 10_000`), replay (итерация позади курсора) — reject. При загрузке истории курсор сдвигается (`AdvanceCursorPast`), чтобы после перезапуска клиента новые сообщения не повторяли старые итерации. Ротация `GroupKey` — при добавлении/удалении/бане участника (backward/forward secrecy), все цепочки канала сбрасываются.

Сервер видит только: `ChannelId`, `SenderId`, `ChainIteration`, шифртекст и метаданные.

## 2. Схема БД (SQLite)

| Таблица | Назначение |
|---|---|
| `Clients` | `Id`, `Email` (uniq), `PasswordHash` (BCrypt), `Salt` (легаси), `PublicKey`, **`Username`** (уникальный индекс `NOCASE`), **`DisplayName`**, **`Role`** (`Admin`/`Employee`, служебная строка `Id=0` с `Role='System'`), **`IsActive`**, **`Status`**, **`AvatarPath`** |
| `Sessions` | `Jti` (ключ сессии из JWT), `UserId`, `CreatedAt`, **`ExpiresAt`** (7 дней) |
| `EmailRateLimits` | 3 письма / 15 мин на email |
| `LoginAttempts` | Неудачные входы: 5 / 15 мин на email ИЛИ IP |
| `Messages` | `MessageId` (uniq), `SenderId`, `ReceiverId` (Direct) / **`ChannelId`** (канал), `EncryptedKey`(+`Self`), `Nonce`/`Ciphertext`/`Tag`, `ContentType`, `FileName`/`FileSize`/`FileTransferId`, **`ChainIteration`**, **`ReplyToMessageId`**, **`IsEdited`/`EditedAt`**, **`DeletedAt`**, `Timestamp` (ISO 8601 UTC), `Status` |
| `Contacts` | Симметричная пара (`UserId`, `ContactId`) |
| `Channels` / `ChannelMembers` | `Id` (GUID), `Name` (uniq), `OwnerId`, **`Type`** (`Group` / `Channel`), `CreatedAt`; участники (`Role`: `Owner`/`Admin`/`Member`, `JoinedAt`) |
| `ChannelKeys` | Зашифрованные RSA-копии `GroupKey` per member (`Version`) |
| `AuditLog` | **Append-only** (триггеры запрещают `UPDATE`/`DELETE`): `Timestamp` UTC, `ActorId`, `Action`, `TargetId`, `Result`, `IpAddress`, `UserAgent` |

Все соединения открываются с `PRAGMA foreign_keys = ON` и `WAL`.

## 3. Протокол обмена (SignalR, `/hub`)

**Client → Server (хаб-методы):**
- **Аутентификация:** `SendEmailCode`, `Login`, `RegisterAccount`, `Hello` (только по JWT), `Logout`, `ChangePassword`.
- **Direct и контакты:** `SendMessage`, `Ack` (`Delivered`/`Read` — только получателем), `GetHistory` (курсор 50), `ClearDirectHistory`, `EditMessage` (только Direct, окно 15 мин), `DeleteMessage` (soft-delete; автор, серверный `Admin` или менеджер канала), `GetContacts`, `GetPublicKey`, `GetUserInfo`, `UpdatePublicKey` (публикация ключа с нового устройства), `AddContact` (по `@username`), `RemoveContact` (с опцией `DeleteHistory`).
- **Профиль:** `UpdateProfile` (смена `DisplayName`), `UpdateStatus`, `UploadAvatar`, `GetUserProfile`.
- **Администрирование (`Admin`):** `BanUser` (отзывает сессии, отвязывает соединения, удаляет из каналов), `UnbanUser`, `ChangeRole` (`Admin`/`Employee`), `GetAuditLog` (до 200/500 записей).
- **Каналы и группы:** `CreateChannel` (`Group`/`Channel`, лимит 10/час), `GetChannels`, `GetChannelMembers`, `JoinChannel`, `LeaveChannel`, `ExitChannel` (выход участника), `DeleteChannel` (удаление для всех владельцем или `Admin`), `AddChannelMember` (по `@username`), `RemoveChannelMember`, `SetChannelMemberRole` (`Admin`/`Member`), `SendGroupKeyDelivery`, `SendChannelKeyRotated`, `SendChannelMessage` (в `Channel` — только `Owner`/`Admin`), `GetChannelHistory` (курсор 50).

Методы требуют аутентификации (в т.ч. `GetPublicKey`/`GetUserInfo`); отправка сообщений (Direct и каналы) лимитируется `30 / 10 с` на соединение.

**Server → Client (только push-события):** `IncomingMessage`, `IncomingChannelMessage`, `DeliveryStatus`, `UserOnline`, `UserOffline`, `UserProfileUpdated`, `Error`, `Banned`, `GroupKeyDelivery`, `ChannelKeyRotated`, `ChannelMemberAdded`, `ChannelMemberRemoved`, `ChannelMemberRoleChanged`, `ChannelDeleted`, `MessageEdited`, `MessageDeleted`.

**Все запрос-ответные методы — typed invoke**: результат возвращается как значение хаб-метода (`InvokeAsync<T>` на клиенте), без событий-подтверждений и ручных таймаутов. Хаб разделён на домены партиалами (`ChatHub.Auth/Channels/Direct/Admin/Profile.cs`).

Валидация — на сервере (`Core/Validators`) по единым константам `Core/ProtocolLimits`:
- `Email` ≤ 254 (`RegexOptions.NonBacktracking`, ReDoS-safe);
- `Username` 3–32 символа (`a-z`, `0-9`, `_`, не только цифры, приводится к нижнему регистру, без `@`);
- `DisplayName` 1–100 символов, `Status` ≤ 100, `ChannelName` 1–100, `BanReason` ≤ 200 (запрет управляющих символов кроме `\n`/`\t`);
- пароль ≥ 8 символов (на сервере: буква + цифра; в форме регистрации клиента также требуются заглавная, строчная и цифра);
- текст сообщения 1–4000 символов (NFC-нормализация на клиенте до шифрования);
- файл ≤ 25 МБ (лимиты шифртекста: текст 16 500 / файл 35 000 000 base64-символов);
- аватар PNG ≤ 2 МБ (base64 ≤ 2 800 000 символов, проверка PNG-сигнатуры на сервере).

### Поведенческие гарантии протокола

- **Порядок `Login`/`Hello`:** с typed-invoke ответ приходит после push-событий (`IncomingMessage`/`UserOnline`). Недоставленные при первом входе pending-сообщения клиент добирает загрузкой истории при открытии диалога; на сервере они остаются `Status='Sent'` до `Ack` и повторно пушатся при следующем реконнекте.
- **Повтор с тем же `MessageId` — первая запись выигрывает** (`ON CONFLICT DO NOTHING`): повтор/подделка с существующим id не затирает сохранённое сообщение; клиент при повторе генерирует новый id.
- **Коды подтверждения email живут в памяти процесса** (`VerificationCodeStore`): рестарт сервера инвалидирует невыполненные коды (TTL 10 мин — пользователь запрашивает новый); при 2+ инстансах за балансировщиком регистрацию нужно переводить на Redis. Одно-использование кода атомарно.
- **Серверный `Admin` без членства в канале:** может смотреть состав (`GetChannelMembers`), добавлять/удалять участников, менять роли и удалять канал/сообщения — но удалить владельца (`CannotRemoveOwner`) и назначить роль `Owner` (`InvalidRole`) не может никто.
- **Лимит создания каналов:** 10 успешных созданий в час на пользователя (`RateLimit`) — анти-сквоттинг глобально уникальных имён.
- **Канал-трансляция:** публикация не-менеджером больше не отбрасывается молча — клиент получает `Error {Forbidden}`.
- **`Logout`** выводит соединение из групп каналов (после него групповые push'и в закрывающееся соединение не уходят); при бане соединения снимаются с групп до анрегистрации из реестра.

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

Сервер упакован в контейнер (`src/SecureChat.Server/Dockerfile`, многоэтапная сборка, ASP.NET Core 9); `docker-compose.yml` поднимает его с томом под данные и конфигурацией через переменные окружения.

```
cp .env.example .env          # заполнить JWT_SECRET (>=32 символов) и SMTP_* (опционально)
docker compose up --build -d  # http://localhost:9000/health -> Healthy
```

- Данные: том `./data` — `server.db` (+WAL), логи, аватары. CWD процесса = `/data`, конфиг читается из `/app` (ContentRoot зафиксирован в `Program.cs`).
- **Non-root:** процесс в контейнере работает от пользователя `securechat` (uid 1000), `docker exec` тоже попадает под ним. На Docker Desktop (Windows/macOS) bind-mount доступен ему сразу; на Linux-хосте при первом запуске выполните `chown -R 1000:1000 ./data`, иначе SQLite ответит `attempt to write a readonly database`.
- **Конфигурация вне кода:** порт — `SERVER_BASE_URL` (`Server__BaseUrl`), URL БД — `DATABASE_CONNECTION_STRING` (`Database__ConnectionString`, по умолчанию файл в томе `/data`), секреты — `JWT_SECRET`, `SMTP_*` (двойное подчёркивание = разделитель секций). Пустой `JWT_SECRET` — встроенный dev-секрет с предупреждением в логе.
- Доступ — по локальной сети (`9000:9000`); хост-часть маппинга задаётся `CHAT_BIND` в `.env` (`127.0.0.1:9000` — доступ только с той же машины).
- Персистентность: `docker compose down && docker compose up -d` — аккаунты и сообщения сохраняются.

### Жизненный цикл образа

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

Проект разделён на два процесса в соответствии с индустриальной методологией:

**Интернационализация (i18n, инженерная база):**
- строки меню, диалога создания канала, окна «О программе» и единиц измерения вынесены в ресурсы: `src/SecureChat.Client/Resources/Strings.resx` (нейтральные, RU) + `Strings.en.resx` (культура `en`);
- доступ из XAML — `{Binding [Ключ], Source={x:Static local:LocalizationSource.Instance}}`, из кода — `LocalizationSource.Get("Ключ")`; смена языка на лету — `LocalizationSource.Refresh()` (INPC по `Item[]`);
- Unicode/UTF-8 повсеместно; NFC-нормализация текста до шифрования (`TextNormalizer.NormalizeToNfc`);
- форматы абстрагированы от кода: даты/числа — через `CultureInfo`/`DateTimeFormatInfo`/`NumberFormatInfo` текущей культуры потока; WPF-привязки культуро-зависимы (`FrameworkElement.Language` метаданные);
- единицы измерения — из ресурсов (`UnitBytes/UnitKilobytes/UnitMegabytes`), форматирование — `FileSizeFormatter` (покрыт тестами на `ru-RU`/`en-US`);
- гибкий UI: авто-размеры, `TextWrapping`, `TextTrimming`.

**Локализация (L10n, наполнение):**
- переводы живут только в ресурсных файлах — добавление языка = копия `Strings.resx` с суффиксом культуры (`Strings.de.resx`) + перевод значений, код не меняется (паритет ключей проверяется тестом `LocalizationTests`);
- локаль хранится в полном формате ISO 639 + ISO 3166: **`ru-RU`, `en-US`** (`%APPDATA%\SecureChat\config.json → Language`), выбор — `Вид → Настройки...`, применяется на лету (`CurrentCulture` + `CurrentUICulture` потока);
- конвенция семантических ключей: `Menu*` — корневые меню, `Mi*` — пункты меню, `Cm*` — контекстные меню, `Select*`/`Message*`/`No*` — тексты сообщений и состояний, `Unit*` — единицы измерения;
- логи и аудит **не локализуются** (всегда English, `InvariantCulture`, ISO 8601 UTC);
- форматирование данных (даты `g`, числа `N0`, размеры файлов) — только на отображении; на проводе и в БД — ISO 8601 UTC / `InvariantCulture`.

## 7. Политики

- **Пароли:** BCrypt, work factor 12, уникальная соль. Легаси-PBKDF2 (10 000, SHA-256) проверяется и прозрачно обновляется до BCrypt при первом успешном входе. Смена пароля (`ChangePassword`) отзывает все сессии.
- **Сессии:** JWT HS256 (`Jwt:Secret`, ≥32 символа), claims `sub`/`jti`; строка сессии (`jti`) хранится в `Sessions`, TTL — `Jwt:LifetimeDays` (7 дней), clock skew — 30 с. `Hello` строго по JWT: подпись и срок проверяются криптографически, состояние сессии и активность пользователя — хранилищем. `Logout` — удаление сессии; бан/смена пароля — удаление всех сессий пользователя. Автологин («Запомнить меня»): закрытие окна не отзывает сессию — следующий запуск входит по сохранённому JWT; без «Запомнить меня» и при «Сменить учетную запись» сессия отзывается.
- **Rate limiting:** логин 5 / 15 мин (email OR IP), письма 3 / 15 мин, проверка кода 5 попыток / 10 мин (in-memory `RateLimiter`), сообщения 30 / 10 с на соединение, создание каналов 10 / 60 мин на пользователя, размер — лимит шифртекста.
- **Коды подтверждения** — в памяти процесса (`VerificationCodeStore`, TTL 10 мин, single-use, в БД не пишутся). Рестарт сервера инвалидирует невыполненные коды; при масштабировании на 2+ инстанса хранилище заменяется на Redis с тем же интерфейсом `IVerificationCodeStore`.
- **DPAPI:** токен и приватный ключ в `%APPDATA%\SecureChat\config.json` шифруются `ProtectedData` (`DataProtectionScope.CurrentUser`, префикс `dpapi:`).
- **Логи:** Serilog; файл JSON (10 МБ × 14, `logs/server-.log` и `logs/client-.log`), аудит отдельным файлом (`logs/audit-.log`, хранение 365 дней) + таблица `AuditLog`; всё English/UTC; PII маскируется (`PiiMasker`).
- **Экспорт и печать (только клиент):**
  - Экспорт текущего чата (`Экспорт → Excel / Word`): единый агрегатор `ChatAggregator` и рендеры `IStatsRenderer` — Excel (`ExcelStatsRenderer`, ClosedXML, защита от formula injection префиксом `'` в `CellText.Sanitize`, даты/числа `CurrentCulture`, статистика по часам, ≤50 000 строк) и Word (`WordStatsRenderer`, OpenXML SDK, XXE-защита `DtdProcessing.Prohibit` + `XmlResolver = null`).
  - Печать чата (`Файл → Печать чата...`, `PrintService`): поток «настройки (`PrintOptionsWindow`) → предпросмотр (`PrintPreviewWindow` с кнопкой «Назад») → печать на принтер / сохранение в `.xps` (PDF-альтернатива)». Поддерживаются: `FlowDocument` с нумерацией страниц (`PageNumberPaginator`), опция включения имён вложений, настраиваемый водяной знак (`WatermarkOptions`: «Конфиденциально», шаблоны `{user}`, `{date}`, `{chat}`, цвет, размер шрифта, прозрачность, угол — сохраняются в `%APPDATA%\SecureChat\watermark.json`), а также автоматический вывод текстового отчёта статистики (`TextStatsRenderer` → `ConsoleOutput`, в stdout и Serilog-лог без `AllocConsole`).
