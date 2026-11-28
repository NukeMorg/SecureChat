using System;
using System.Collections.Concurrent;
using SecureChat.Core;

namespace SecureChat.Server;

/// <summary>Результат проверки кода подтверждения почты.</summary>
public enum CodeVerifyResult { Valid, Invalid, Expired, Blocked }

/// <summary>
/// Хранилище кодов подтверждения email. Реализация — в памяти процесса
/// (аналог Redis с TTL для одного инстанса): коды не пишутся в БД и не живут на диске.
/// Рестарт сервера инвалидирует невыполненные коды — незначимо при TTL 10 минут
/// (пользователь запрашивает новый). При масштабировании на 2+ инстанса
/// хранилище заменяется на Redis той же сигнатурой интерфейса.
/// </summary>
public interface IVerificationCodeStore
{
    /// <summary>Сохранить код для email (перезаписывает предыдущий — «отправить новый код»).</summary>
    void Save(string email, string code, TimeSpan ttl);

    /// <summary>
    /// Проверить и потребить код (single-use). Анти-брутфорс: каждая попытка расходует
    /// лимит <see cref="ProtocolLimits.MaxVerificationCodeAttempts"/> за окно
    /// <see cref="ProtocolLimits.CodeVerifyWindowMinutes"/>; успех сбрасывает счётчик,
    /// исчерпанный лимит — Blocked даже при верном коде.
    /// </summary>
    CodeVerifyResult VerifyAndConsume(string email, string code);

    /// <summary>Активный код для email (dev-режим и интеграционные тесты); null — кода нет или истёк.</summary>
    string? PeekCode(string email);
}

public sealed class VerificationCodeStore : IVerificationCodeStore
{
    private sealed record Entry(string Code, DateTime ExpiresAtUtc);

    private readonly ConcurrentDictionary<string, Entry> _codes = new();
    private readonly RateLimiter _rateLimiter;

    public VerificationCodeStore(RateLimiter rateLimiter) => _rateLimiter = rateLimiter;

    private static string Key(string email) => email.Trim().ToLowerInvariant();

    public void Save(string email, string code, TimeSpan ttl)
    {
        Sweep();
        _codes[Key(email)] = new Entry(code, DateTime.UtcNow.Add(ttl));
    }

    public CodeVerifyResult VerifyAndConsume(string email, string code)
    {
        Sweep();
        string key = Key(email);

        // анти-брутфорс: попытка расходует лимит; при исчерпании — Blocked до конца окна
        if (!_rateLimiter.TryAcquire("code:" + key,
                ProtocolLimits.MaxVerificationCodeAttempts,
                TimeSpan.FromMinutes(ProtocolLimits.CodeVerifyWindowMinutes)))
        {
            return CodeVerifyResult.Blocked;
        }

        // single-use атомарно: entry изымается из словаря ровно одним потоком (TryRemove),
        // двойного расхода кода при параллельных проверках нет
        if (!_codes.TryRemove(key, out var entry)) return CodeVerifyResult.Invalid;

        if (DateTime.UtcNow > entry.ExpiresAtUtc)
        {
            return CodeVerifyResult.Expired; // истёкший код изъят
        }
        if (entry.Code != code.Trim())
        {
            // неверный код: возвращаем entry, чтобы можно было повторить попытку в рамках
            // лимита; TryAdd — чтобы не затереть код, сохранённый параллельным Save
            _codes.TryAdd(key, entry);
            return CodeVerifyResult.Invalid;
        }

        _rateLimiter.Reset("code:" + key);     // успех сбрасывает счётчик неудач
        return CodeVerifyResult.Valid;
    }

    public string? PeekCode(string email) =>
        _codes.TryGetValue(Key(email), out var entry) && DateTime.UtcNow <= entry.ExpiresAtUtc
            ? entry.Code
            : null;

    /// <summary>
    /// Ленивая уборка истёкших кодов. Задержка на час после истечения TTL: код должен
    /// оставаться доступным VerifyAndConsume, чтобы неудачная проверка вернула Expired, а не Invalid.
    /// </summary>
    private static readonly TimeSpan SweepGrace = TimeSpan.FromHours(1);

    private void Sweep()
    {
        var now = DateTime.UtcNow;
        foreach (var pair in _codes)
        {
            if (now > pair.Value.ExpiresAtUtc + SweepGrace)
                _codes.TryRemove(pair.Key, out _);
        }
    }
}
