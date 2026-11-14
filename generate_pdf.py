import os
from reportlab.lib.pagesizes import letter
from reportlab.lib import colors
from reportlab.platypus import SimpleDocTemplate, Paragraph, Spacer, Table, TableStyle, Preformatted, KeepTogether
from reportlab.lib.styles import getSampleStyleSheet, ParagraphStyle
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont

def build_pdf():
    pdf_path = r"C:\Users\MSI\Downloads\SecureChat_Architecture_and_Labs_Report.pdf"
    
    # Register fonts for Cyrillic support
    arial_path = r"C:\Windows\Fonts\arial.ttf"
    arial_bold_path = r"C:\Windows\Fonts\arialbd.ttf"
    
    pdfmetrics.registerFont(TTFont('Arial', arial_path))
    pdfmetrics.registerFont(TTFont('Arial-Bold', arial_bold_path))
    
    doc = SimpleDocTemplate(
        pdf_path,
        pagesize=letter,
        rightMargin=40, leftMargin=40,
        topMargin=40, bottomMargin=40
    )
    
    styles = getSampleStyleSheet()
    
    # Custom styles
    title_style = ParagraphStyle(
        'DocTitle',
        fontName='Arial-Bold',
        fontSize=20,
        leading=24,
        textColor=colors.HexColor('#1a365d'),
        spaceAfter=15
    )
    
    h1_style = ParagraphStyle(
        'Heading1',
        fontName='Arial-Bold',
        fontSize=14,
        leading=18,
        textColor=colors.HexColor('#2b6cb0'),
        spaceBefore=15,
        spaceAfter=8
    )
    
    h2_style = ParagraphStyle(
        'Heading2',
        fontName='Arial-Bold',
        fontSize=11,
        leading=15,
        textColor=colors.HexColor('#2d3748'),
        spaceBefore=10,
        spaceAfter=4
    )
    
    body_style = ParagraphStyle(
        'Body',
        fontName='Arial',
        fontSize=9,
        leading=13,
        textColor=colors.HexColor('#1a202c'),
        spaceAfter=6
    )
    
    code_style = ParagraphStyle(
        'CodeSnippet',
        fontName='Courier',
        fontSize=8,
        leading=10,
        textColor=colors.HexColor('#2d3748'),
        backColor=colors.HexColor('#f7fafc'),
        borderColor=colors.HexColor('#e2e8f0'),
        borderWidth=1,
        borderPadding=6,
        spaceAfter=8,
        spaceBefore=4
    )
    
    story = []
    
    # Title
    story.append(Paragraph("SecureChat Enterprise: Архитектура, Код и Лабораторные Работы (КПО)", title_style))
    story.append(Paragraph("Комплексный технический отчет: архитектура, клиент-серверное взаимодействие, криптография и закрытие лабораторных работ (Части 2–3).", body_style))
    story.append(Spacer(1, 10))
    
    # Section 1
    story.append(Paragraph("1. Архитектура и клиент-серверное взаимодействие", h1_style))
    story.append(Paragraph(
        "Решение SecureChat Enterprise построено на модульной архитектуре (.slnx): <b>Core</b> (доменная логика, криптография, рендеры), "
        "<b>Security</b> (BCrypt, PII), <b>Server</b> (ASP.NET Core, SignalR ChatHub, SQLite) и <b>Client</b> (WPF MVVM, DPAPI, WindowFactory).",
        body_style
    ))
    story.append(Paragraph(
        "<b>Транспорт (SignalR /hub):</b> Обмен сообщениями, статусами (Sent → Delivered → Read) и управление каналами происходит в реальном времени через SignalR. "
        "Авторизация выполняется по JWT-токенам (HS256). Сервер сопоставляет ConnectionId с UserId через ConnectionRegistry.",
        body_style
    ))
    
    # Section 2
    story.append(Paragraph("2. Криптографическая модель (E2E и Sender Keys Ratchet)", h1_style))
    story.append(Paragraph(
        "• <b>Direct-чаты:</b> Сессионный AES-ключ шифруется RSA-2048 получателю и себе (EncryptedKey / EncryptedKeySelf). Сообщения защищены AES-256-GCM.<br/>"
        "• <b>Групповые каналы:</b> Общий GroupKey (32 байта CSPRNG) передается участникам через 1-1 E2E. Сервер хранит только зашифрованные RSA-копии (ChannelKeys) и не имеет доступа к plaintext.<br/>"
        "• <b>Sender Keys Ratchet (HMAC-SHA256):</b> Цепочки ключей сообщений (ChainKey / MessageKey) с защитой от replay-атак (проверка итераций) и ротацией при изменении состава участников.",
        body_style
    ))
    
    # Section 3
    story.append(Paragraph("3. Безопасность и хранение данных", h1_style))
    story.append(Paragraph(
        "• <b>Пароли:</b> Хеширование BCrypt (work factor 12) с бесшовной миграцией старых хэшей PBKDF2 при первом входе.<br/>"
        "• <b>Сессии:</b> JWT-токены привязаны к таблице Sessions по jti, что позволяет мгновенно отзывать сессии.<br/>"
        "• <b>Локальные секреты:</b> Клиент шифрует токены и ключи в %APPDATA% через Windows DPAPI.<br/>"
        "• <b>Аудит:</b> Неизменяемый журнал AuditLog в SQLite (append-only, триггеры запрещают UPDATE/DELETE).",
        body_style
    ))
    
    # Section 4
    story.append(Paragraph("4. Реализация лабораторных работ (Части 2–3 КПО)", h1_style))
    
    labs = [
        ("ЛР №21. Сериализация данных приложения", 
         "Сохранение состояния и автологин в JSON через System.Text.Json. Защита секретов через Windows DPAPI.",
         "public static void SaveSession(AutoLoginSession session, bool rememberMe, string? login)\n{\n    var cfg = new Dictionary<string, string>\n    {\n        [\"ClientId\"] = session.UserId.ToString(),\n        [\"Token\"] = SecretProtector.Protect(session.Token),\n        [\"PrivateKey\"] = SecretProtector.Protect(session.PrivateKey)\n    };\n    File.WriteAllText(ConfigFile, JsonSerializer.Serialize(cfg));\n}"),
        
        ("ЛР №22. Импорт-экспорт в Excel и Word", 
         "Использование ClosedXML (Excel) и Open XML SDK (Word) с единым агрегатором ChatAggregator. Защита от Formula Injection (CellText.Sanitize) и XXE.",
         "public class ExcelStatsRenderer : IStatsRenderer {\n    public void Render(ChatStats stats, string filePath) {\n        using var workbook = new XLWorkbook();\n        var ws = workbook.Worksheets.Add(\"Экспорт\");\n        ws.Cell(1, 1).Value = \"SecureChat Enterprise — экспорт чата\";\n        ws.Cell(5, 2).Value = CellText.Sanitize(stats.TopUser);\n        workbook.SaveAs(filePath);\n    }\n}"),
        
        ("ЛР №23. Вывод данных на печать", 
         "Трехэтапный WPF-пайплайн печати: FlowDocument, PrintDialog, XpsDocumentWriter. Диагональный водяной знак («Конфиденциально») и нумерация страниц.",
         "public FlowDocument BuildDocument(string chatTitle, IReadOnlyList<ChatExportRow> rows, string? watermarkText) {\n    var doc = new FlowDocument { PagePadding = new Thickness(60) };\n    if (!string.IsNullOrEmpty(watermarkText))\n        doc.Background = CreateWatermarkBrush(watermarkText);\n    doc.Blocks.Add(new Paragraph(new Run($\"SecureChat Enterprise — {chatTitle}\")) { FontWeight = FontWeights.Bold });\n    return doc;\n}"),
        
        ("ЛР №24. Журналирование (логирование)", 
         "Serilog с JSON-форматированием (CompactJsonFormatter), ротацией файлов (10 МБ, 14 дней), отдельным файлом и таблицей БД для аудита (append-only), маскирование PII.",
         "\"Serilog\": {\n  \"WriteTo\": [\n    {\n      \"Name\": \"File\",\n      \"Args\": {\n        \"path\": \"logs/server-.log\",\n        \"rollingInterval\": \"Day\",\n        \"fileSizeLimitBytes\": 10485760\n      }\n    }\n  ]\n}"),
        
        ("ЛР №25. Локализация и i18n", 
         "Вынос строк в Strings.resx / Strings.en.resx. Класс LocalizationSource реализует INotifyPropertyChanged для смены языка на лету без перезапуска.",
         "public class LocalizationSource : INotifyPropertyChanged {\n    public static LocalizationSource Instance { get; } = new();\n    private static readonly ResourceManager Rm = new(\"SecureChat.Client.Resources.Strings\", typeof(LocalizationSource).Assembly);\n    public string this[string key] => Rm.GetString(key, CultureInfo.CurrentUICulture) ?? key;\n    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(\"Item[]\"));\n    public event PropertyChangedEventHandler? PropertyChanged;\n}"),
        
        ("ЛР №26. RegEx и валидация данных", 
         "Серверная валидация. Регулярные выражения скомпилированы через [GeneratedRegex] с RegexOptions.NonBacktracking для защиты от ReDoS.",
         "public static partial class Validators {\n    [GeneratedRegex(@\"^[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\\.[A-Za-z]{2,}$\", RegexOptions.NonBacktracking)]\n    private static partial Regex EmailRegex();\n    public static bool IsValidEmail(string? email) => !string.IsNullOrWhiteSpace(email) && EmailRegex().IsMatch(email);\n}"),
        
        ("ЛР №27. Документация проекта", 
         "Документация как код (SSOT): README.md содержит полную архитектуру, схему БД и инструкции. Все методы снабжены XML-комментариями ///.",
         "/// <summary>\n/// Экспорт чата в Word (OpenXML SDK).\n/// XXE-защита: DtdProcessing.Prohibit и XmlResolver=null.\n/// </summary>\npublic class WordStatsRenderer : IStatsRenderer { ... }"),
        
        ("ЛР №28. TDD и модульные тесты", 
         "отдельный тестовый проект Tests/SecureChat.Tests.csproj на xUnit (198 тест-кейсов), покрывающий валидацию, криптографию, сессии и экспорт.",
         "[Theory]\n[InlineData(\"user@gmail.com\")]\n[InlineData(\"invalid@@at.com\")]\npublic void IsValidEmail_Tests(string email) { ... }"),
        
        ("ЛР №31. Сборка настольных приложений", 
         "Самодостаточная публикация dotnet publish -c Release -r win-x64 --self-contained, исключающая DLL Hell, упаковка в инсталлятор Inno Setup.",
         "dotnet publish Client -c Release -r win-x64 --self-contained\nsigntool sign /f cert.pfx SecureChat.exe"),
        
        ("ЛР №32. Конфигурирование приложения", 
         "Иерархия конфигураций (appsettings.json -> user-secrets -> переменные окружения), шифрование секретов через DPAPI.",
         "builder.Configuration.AddUserSecrets<Program>(optional: true);\nbuilder.Configuration.AddEnvironmentVariables();"),
        
        ("ЛР №33. Контейнеризация и оркестрация", 
         "Многоэтапный (multi-stage) Dockerfile для сервера, docker-compose.yml со стеком server + cloudflared (Cloudflare Tunnel для доступа из интернета).",
         "FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build\nWORKDIR /src\nCOPY Server/ Server/\nRUN dotnet publish Server/Server.csproj -c Release -o /app/publish\nFROM mcr.microsoft.com/dotnet/aspnet:9.0\nCOPY --from=build /app/publish .\nENTRYPOINT [\"dotnet\", \"/app/Server.dll\"]"),
        
        ("ЛР №33. Реинжиниринг приложений", 
         "Рефакторинг MVVM, введение фабрики окон IWindowFactory для развязки View и ViewModel, бесшовная миграция старых хэшей PBKDF2 в BCrypt.",
         "public static bool VerifyAny(string password, string storedHash, string storedSalt, out string? newHash) {\n    newHash = null;\n    if (IsLegacyHash(storedHash)) {\n        if (!VerifyLegacy(password, storedHash, storedSalt)) return false;\n        newHash = Hash(password); // Миграция в BCrypt\n        return true;\n    }\n    return Verify(password, storedHash);\n}")
    ]
    
    for title, desc, code in labs:
        story.append(Paragraph(title, h2_style))
        story.append(Paragraph(desc, body_style))
        story.append(Preformatted(code, code_style))
        story.append(Spacer(1, 4))
        
    doc.build(story)
    print("PDF generated successfully.")

if __name__ == '__main__':
    build_pdf()
