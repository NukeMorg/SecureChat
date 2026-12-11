using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureChat.Client.Services;
using SecureChat.Core;
using SecureChat.Crypto;
using Serilog;

namespace SecureChat.Client.ViewModels;

/// <summary>
/// ViewModel окна входа/регистрации: валидация полей, 3 шага регистрации
/// (учётные данные → код из письма → подтверждение), вход по email/паролю,
/// индикатор надёжности пароля. Результат аутентификации читает App после
/// закрытия окна через свойства <see cref="AuthenticatedUserId"/> и т.д.
/// </summary>
public partial class LoginViewModel : ObservableObject
{
    private static readonly ILogger Log = Serilog.Log.ForContext<LoginViewModel>();

    private readonly INetworkService _network;
    private readonly IConfigService _config;
    private readonly ISessionContext _sessions;
    private readonly CryptoService _crypto = new();
    private readonly IDialogService _dialogs;

    // ----- Результат аутентификации (наружу для App/MainWindow) -----
    public int AuthenticatedUserId { get; private set; }
    public string AuthenticatedUsername { get; private set; } = "";
    public string AuthenticatedUserName { get; private set; } = "User";
    public string AuthenticatedUserRole { get; private set; } = "Employee";
    public string Token { get; private set; } = "";
    public string PublicKeyPem { get; private set; } = "";
    public string PrivateKeyPem { get; private set; } = "";

    // ----- Поля ввода -----
    [ObservableProperty] private string _loginEmail = "";
    [ObservableProperty] private string _loginPassword = "";
    [ObservableProperty] private string _regEmail = "";
    [ObservableProperty] private string _regUsername = "";
    [ObservableProperty] private string _regName = "";
    [ObservableProperty] private string _regPassword = "";
    [ObservableProperty] private string _code = "";
    [ObservableProperty] private bool _rememberMe;

    // ----- Состояние формы -----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SubmitButtonText))]
    private bool _isRegisterMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SubmitButtonText))]
    private bool _isCodeStep;

    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private Brush _statusBrush = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50));
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmit))]
    private bool _isBusy;

    // ----- Ошибки полей (inline) -----
    [ObservableProperty] private string _loginEmailError = "";
    [ObservableProperty] private string _loginPasswordError = "";
    [ObservableProperty] private string _regEmailError = "";
    [ObservableProperty] private string _regUsernameError = "";
    [ObservableProperty] private string _regDisplayNameError = "";
    [ObservableProperty] private string _regPasswordError = "";

    // ----- Индикатор надёжности пароля -----
    [ObservableProperty] private double _strengthPercent;
    [ObservableProperty] private Brush _strengthBrush = new SolidColorBrush(Color.FromRgb(0xF4, 0x43, 0x36));
    [ObservableProperty] private string _strengthHint = "";

    [ObservableProperty] private string _codeInfoText = "";

    /// <summary>Текст кнопки подтверждения в зависимости от режима.</summary>
    public string SubmitButtonText => !IsRegisterMode ? "Войти" : IsCodeStep ? "Зарегистрироваться" : "Получить код";

    /// <summary>Кнопка подтверждения доступна, когда не идёт сетевая операция.</summary>
    public bool CanSubmit => !IsBusy;

    /// <summary>Представление закрывает окно с DialogResult=true.</summary>
    public event EventHandler? CloseRequested;

    private string _pendingEmail = "";
    private string _pendingUsername = "";
    private string _pendingName = "";
    private string _pendingPassword = "";

    private readonly Action<string> _errorHandler;

    public LoginViewModel(INetworkService network, IDialogService dialogs,
        IConfigService config, ISessionContext sessions)
    {
        _network = network;
        _config = config;
        _sessions = sessions;
        _dialogs = dialogs;

        _errorHandler = err => _dialogs.ShowError($"Ошибка сети: {err}");
        _network.OnError += _errorHandler;
    }

    /// <summary>Отписка от событий сети (при закрытии окна).</summary>
    public void Detach() => _network.OnError -= _errorHandler;

    /// <summary>Предзаполнение из config.json: ключи шифрования и «Запомнить меня».</summary>
    public void LoadSavedCredentials(SavedCredentials saved)
    {
        PublicKeyPem = saved.PublicKeyPem;
        PrivateKeyPem = saved.PrivateKeyPem;
        RememberMe = saved.RememberMe;
        if (saved.RememberMe && !string.IsNullOrWhiteSpace(saved.Login))
            LoginEmail = saved.Login;
    }

    private void SetMode(bool isRegister)
    {
        IsRegisterMode = isRegister;
        if (!isRegister) IsCodeStep = false;
        StatusText = "";
        ClearAllFieldErrors();
    }

    [RelayCommand]
    private void SetLoginMode() => SetMode(false);

    [RelayCommand]
    private void SetRegisterMode() => SetMode(true);

    [RelayCommand]
    private void Back()
    {
        IsCodeStep = false;
        StatusText = "";
    }

    [RelayCommand]
    private async Task SubmitAsync()
    {
        if (IsRegisterMode)
        {
            if (!IsCodeStep) await StartRegistrationAsync();
            else await ConfirmRegistrationAsync();
        }
        else
        {
            await LoginAsync();
        }
    }

    [RelayCommand]
    private async Task ResendCodeAsync()
    {
        if (string.IsNullOrEmpty(_pendingEmail)) return;

        try
        {
            if (!_network.IsConnected)
                await _network.ConnectAsync(_config.ServerUrl, ConfigService.DefaultServerUrl);

            var resp = await _network.SendEmailCodeAsync(
                new SendEmailCodePayload { Email = _pendingEmail, Purpose = "Register" });

            if (resp == null)
            {
                _dialogs.ShowError("Сервер не ответил. Попробуйте ещё раз.");
                return;
            }
            if (resp.Status == "Ok")
            {
                Log.Information("Code resent");
                StatusBrush = Brushes.LimeGreen;
                StatusText = "Новый код отправлен.";
            }
            else
            {
                Log.Warning("ResendCode rejected status={Status}", resp.Status);
                _dialogs.ShowError(resp.Message);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error in ResendCode");
            _dialogs.ShowError($"Ошибка: {ex.Message}");
        }
    }

    private async Task LoginAsync()
    {
        ClearAllFieldErrors();

        string email = LoginEmail.Trim();
        string password = LoginPassword;

        var emailErr = ValidateEmail(email);
        if (emailErr != null) { LoginEmailError = emailErr; return; }
        if (string.IsNullOrEmpty(password))
        {
            LoginPasswordError = "Введите пароль.";
            return;
        }

        IsBusy = true;
        StatusBrush = Brushes.Gray;
        StatusText = "Подключение к серверу...";

        try
        {
            if (!_network.IsConnected)
                await _network.ConnectAsync(_config.ServerUrl, ConfigService.DefaultServerUrl);

            var resp = await _network.LoginAsync(new LoginPayload { Email = email, Password = password });
            if (resp == null)
            {
                Log.Warning("Login: no response from server");
                StatusText = "";
                _dialogs.ShowError("Сервер не ответил. Проверьте подключение и попробуйте ещё раз.");
                return;
            }

            if (resp.Status == "Ok")
            {
                AuthenticatedUserId = resp.UserId;
                AuthenticatedUsername = resp.Username;
                AuthenticatedUserName = string.IsNullOrWhiteSpace(resp.DisplayName) ? resp.Username : resp.DisplayName;
                AuthenticatedUserRole = string.IsNullOrEmpty(resp.Role) ? "Employee" : resp.Role;
                Token = resp.Token;

                if (string.IsNullOrEmpty(PublicKeyPem) || string.IsNullOrEmpty(PrivateKeyPem))
                {
                    _dialogs.ShowWarning(
                        "На этом устройстве не найдены ключи шифрования.\n\n" +
                        "Будет создана новая пара ключей и опубликована на сервере: " +
                        "новые сообщения будут шифроваться под неё. Историю, сохранённую " +
                        "на сервере под СТАРЫМ ключом, расшифровать не удастся.\n\n" +
                        "Чтобы восстановить доступ к старой истории — войдите с того устройства, " +
                        "где ранее выполнялся вход, или восстановите файл config.json.",
                        "Внимание: история недоступна");

                    var keys = _crypto.GenerateRsaKeyPair();
                    PublicKeyPem = keys.publicKey;
                    PrivateKeyPem = keys.privateKey;
                    Log.Warning("New keys generated for userId={UserId} (history unavailable)", resp.UserId);

                    // публикуем новый публичный ключ на сервере: без этого контакты продолжили бы
                    // шифровать сообщения под старый ключ, и новое устройство их не расшифрует
                    var keyResp = await _network.UpdatePublicKeyAsync(
                        new UpdatePublicKeyPayload { PublicKey = PublicKeyPem });
                    if (keyResp?.Status != "Ok")
                        Log.Warning("UpdatePublicKey rejected status={Status}", keyResp?.Status ?? "timeout");
                }

                Log.Information("Login successful userId={UserId}", resp.UserId);
                Log.ForContext("Audit", true).Information("AUDIT {Action} userId={UserId} success=true", "Login", resp.UserId);

                _config.SaveSession(
                    new AutoLoginSession(AuthenticatedUserId, AuthenticatedUsername, AuthenticatedUserName, Token,
                        PublicKeyPem, PrivateKeyPem, AuthenticatedUserRole),
                    rememberMe: RememberMe, login: email);

                // сессия уходит в контекст: App/WindowFactory собирают MainWindow из DI без параметров
                _sessions.Set(new UserSession(AuthenticatedUserId, AuthenticatedUsername, AuthenticatedUserName, Token,
                    _network.ActiveServerUrl, PublicKeyPem, PrivateKeyPem, AuthenticatedUserRole));

                Detach();
                CloseRequested?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                Log.Warning("Login rejected status={Status}", resp.Status);
                StatusText = "";
                _dialogs.ShowError(resp.Status switch
                {
                    "InvalidCredentials" => "Неверная почта или пароль.",
                    "RateLimited" => "Слишком много попыток входа. Попробуйте через 15 минут.",
                    "Banned" => "Аккаунт заблокирован администратором.",
                    _ => "Пользователь не найден."
                });
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error in LoginAsync");
            StatusText = "";
            _dialogs.ShowError($"Ошибка: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task StartRegistrationAsync()
    {
        ClearAllFieldErrors();

        string email = RegEmail.Trim();
        string username = Validators.NormalizeUsername(RegUsername);
        string displayName = RegName.Trim();
        string password = RegPassword;

        var emailErr = ValidateEmail(email);
        if (emailErr != null) { RegEmailError = emailErr; return; }

        var usernameErr = ValidateUsernameInput(username);
        if (usernameErr != null) { RegUsernameError = usernameErr; return; }

        if (!string.IsNullOrEmpty(displayName) && !Validators.IsValidDisplayName(displayName))
        {
            RegDisplayNameError = "Отображаемое имя: 1–100 символов, без управляющих символов.";
            return;
        }

        var pwdErr = ValidatePassword(password);
        if (pwdErr != null) { RegPasswordError = pwdErr; return; }

        IsBusy = true;
        StatusBrush = Brushes.Gray;
        StatusText = "Отправка проверочного кода...";

        try
        {
            if (!_network.IsConnected)
                await _network.ConnectAsync(_config.ServerUrl, ConfigService.DefaultServerUrl);

            var resp = await _network.SendEmailCodeAsync(
                new SendEmailCodePayload { Email = email, Purpose = "Register" });
            if (resp == null)
            {
                Log.Warning("Code send: no response from server");
                StatusText = "";
                _dialogs.ShowError("Сервер не ответил. Попробуйте ещё раз.");
                return;
            }

            if (resp.Status != "Ok")
            {
                Log.Warning("SendEmailCode rejected status={Status}", resp.Status);
                StatusText = "";
                _dialogs.ShowError(resp.Message);
                return;
            }

            _pendingEmail = email;
            _pendingUsername = username;
            _pendingName = string.IsNullOrWhiteSpace(displayName) ? username : displayName;
            _pendingPassword = password;

            IsCodeStep = true;
            CodeInfoText = $"Код подтверждения отправлен на {email}. Проверьте почту или консоль сервера.";
            StatusText = "";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error in StartRegistrationAsync");
            StatusText = "";
            _dialogs.ShowError($"Ошибка: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ConfirmRegistrationAsync()
    {
        ClearAllFieldErrors();

        string code = Code.Trim();
        if (code.Length != 6 || !code.All(char.IsDigit))
        {
            _dialogs.ShowError("Введите 6-значный код из письма.");
            return;
        }

        IsBusy = true;
        StatusBrush = Brushes.Gray;
        StatusText = "Регистрация...";

        try
        {
            if (!_network.IsConnected)
                await _network.ConnectAsync(_config.ServerUrl, ConfigService.DefaultServerUrl);

            if (string.IsNullOrEmpty(PublicKeyPem) || string.IsNullOrEmpty(PrivateKeyPem))
            {
                var keys = _crypto.GenerateRsaKeyPair();
                PublicKeyPem = keys.publicKey;
                PrivateKeyPem = keys.privateKey;
            }

            var resp = await _network.RegisterAccountAsync(new RegisterAccountPayload
            {
                Email = _pendingEmail,
                Code = code,
                Password = _pendingPassword,
                Username = _pendingUsername,
                DisplayName = _pendingName,
                PublicKey = PublicKeyPem
            });

            if (resp == null)
            {
                Log.Warning("Registration: no response from server");
                StatusText = "";
                _dialogs.ShowError("Сервер не ответил. Попробуйте ещё раз.");
                return;
            }

            if (resp.Status == "Ok")
            {
                AuthenticatedUserId = resp.AssignedId;
                AuthenticatedUsername = string.IsNullOrWhiteSpace(resp.Username) ? _pendingUsername : resp.Username;
                AuthenticatedUserName = string.IsNullOrWhiteSpace(resp.DisplayName) ? _pendingName : resp.DisplayName;
                AuthenticatedUserRole = string.IsNullOrEmpty(resp.Role) ? "Employee" : resp.Role;
                Token = resp.Token;

                Log.Information("Registration successful userId={UserId} username={Username}", resp.AssignedId, AuthenticatedUsername);
                Log.ForContext("Audit", true).Information("AUDIT {Action} userId={UserId} success=true", "Register", resp.AssignedId);

                _config.SaveSession(
                    new AutoLoginSession(AuthenticatedUserId, AuthenticatedUsername, AuthenticatedUserName, Token,
                        PublicKeyPem, PrivateKeyPem, AuthenticatedUserRole),
                    rememberMe: false, login: _pendingEmail);

                _sessions.Set(new UserSession(AuthenticatedUserId, AuthenticatedUsername, AuthenticatedUserName, Token,
                    _network.ActiveServerUrl, PublicKeyPem, PrivateKeyPem, AuthenticatedUserRole));

                Detach();
                CloseRequested?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                Log.Warning("Registration rejected status={Status}", resp.Status);
                StatusText = "";
                _dialogs.ShowError(resp.Status switch
                {
                    "InvalidCode" => "Неверный код подтверждения.",
                    "CodeLocked" => "Слишком много неверных попыток. Запросите новый код через 10 минут.",
                    "CodeExpired" => "Срок действия кода истёк. Запросите новый.",
                    "UserExists" => "Пользователь с такой почтой уже существует.",
                    "UsernameTaken" => "Этот Username уже занят. Выберите другой.",
                    "InvalidEmail" => "Неверный формат почты. Пример: example@gmail.com",
                    "WeakPassword" => "Пароль: минимум 8 символов, хотя бы одна буква и одна цифра.",
                    "InvalidUsername" => "Некорректный Username: 3–32 символа (a-z, 0-9, _), не только цифры.",
                    "InvalidDisplayName" => "Некорректное отображаемое имя.",
                    _ => $"Ошибка регистрации: {resp.Status}"
                });
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error in ConfirmRegistrationAsync");
            StatusText = "";
            _dialogs.ShowError($"Ошибка: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ----- Валидация и индикатор надёжности пароля -----

    private static bool IsValidEmail(string email) =>
        Validators.IsValidEmail(email);

    private static string? ValidateEmail(string email)
    {
        if (string.IsNullOrWhiteSpace(email)) return "Введите email. Пример: example@gmail.com";
        if (!IsValidEmail(email)) return "Неверный формат почты. Пример: example@gmail.com";
        return null;
    }

    private static string? ValidateUsernameInput(string normalizedUsername)
    {
        if (string.IsNullOrEmpty(normalizedUsername)) return "Введите Username.";
        if (!Validators.ValidateUsername(normalizedUsername))
            return "Username: 3–32 символа (латиница a-z, цифры 0-9, _), не может состоять только из цифр.";
        return null;
    }

    private static string? ValidatePassword(string password)
    {
        if (string.IsNullOrEmpty(password)) return "Введите пароль.";
        if (password.Length < 8) return "Пароль должен содержать минимум 8 символов.";
        if (!password.Any(char.IsUpper)) return "Пароль должен содержать хотя бы одну заглавную букву.";
        if (!password.Any(char.IsLower)) return "Пароль должен содержать хотя бы одну строчную букву.";
        if (!password.Any(char.IsDigit)) return "Пароль должен содержать хотя бы одну цифру.";
        return null;
    }

    /// <summary>Пересчёт индикатора надёжности пароля (вызывает представление при изменении пароля).</summary>
    public void UpdatePasswordStrength()
    {
        string pwd = RegPassword;
        if (string.IsNullOrEmpty(pwd))
        {
            StrengthPercent = 0;
            StrengthHint = "";
            return;
        }

        int score = 0;
        if (pwd.Length >= 8) score++;
        if (pwd.Length >= 12) score++;
        if (pwd.Any(char.IsUpper)) score++;
        if (pwd.Any(char.IsLower)) score++;
        if (pwd.Any(char.IsDigit)) score++;
        if (pwd.Any(c => !char.IsLetterOrDigit(c))) score++;

        StrengthPercent = Math.Min(100, score * 100.0 / 6.0);
        if (score <= 2)
        {
            StrengthBrush = new SolidColorBrush(Color.FromRgb(0xF4, 0x43, 0x36));
            StrengthHint = "Слабый пароль";
        }
        else if (score <= 4)
        {
            StrengthBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xB3, 0x00));
            StrengthHint = "Средний пароль";
        }
        else
        {
            StrengthBrush = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50));
            StrengthHint = "Надёжный пароль";
        }
    }

    private void ClearAllFieldErrors()
    {
        LoginEmailError = "";
        LoginPasswordError = "";
        RegEmailError = "";
        RegUsernameError = "";
        RegDisplayNameError = "";
        RegPasswordError = "";
    }
}
