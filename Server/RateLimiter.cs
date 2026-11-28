using System;
using System.Collections.Concurrent;

namespace SecureChat.Server;

/// <summary>
/// Простой in-memory rate limiter с фиксированным окном на ключ (connectionId, действие).
/// Защита от спама сообщениями: превысил лимит — запрос отклоняется до конца окна.
/// Состояние локально для процесса: при нескольких инстансах лимит действует per-instance.
/// </summary>
public sealed class RateLimiter
{
    private sealed class Bucket
    {
        public int Count;
        public DateTime WindowStart;
    }

    private readonly ConcurrentDictionary<string, Bucket> _buckets = new();

    // Чистка простаивающих бакетов: без неё ключи msg:{connectionId} живут вечно
    // (отключившееся соединение свой бакет не сбрасывает) — медленная утечка памяти.
    private static readonly TimeSpan BucketIdleTtl = TimeSpan.FromHours(1); // больше любого окна лимитов
    private static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(10);
    private DateTime _lastSweepUtc = DateTime.UtcNow;

    /// <summary>Попытка получить «токен»: true — действие разрешено (счётчик увеличен), false — лимит исчерпан.</summary>
    public bool TryAcquire(string key, int limit, TimeSpan window)
    {
        var now = DateTime.UtcNow;
        MaybeSweep(now);
        var bucket = _buckets.GetOrAdd(key, _ => new Bucket { WindowStart = now });

        lock (bucket)
        {
            if (now - bucket.WindowStart >= window)
            {
                // новое окно
                bucket.WindowStart = now;
                bucket.Count = 1;
                return true;
            }
            if (bucket.Count >= limit) return false;
            bucket.Count++;
            return true;
        }
    }

    /// <summary>Сброс лимита для ключа (например, при успешном входе).</summary>
    public void Reset(string key) => _buckets.TryRemove(key, out _);

    /// <summary>
    /// Ленивая чистка бакетов, простаивающих дольше <see cref="BucketIdleTtl"/> (нет новых
    /// запросов — окно давно истекло, бакет мёртв). Гонка с параллельным GetOrAdd безвредна:
    /// в худшем случае на одно окно действует свежий бакет вместо удаляемого орфанного.
    /// </summary>
    private void MaybeSweep(DateTime now)
    {
        if (now - _lastSweepUtc < SweepInterval) return;
        _lastSweepUtc = now;
        foreach (var pair in _buckets)
        {
            if (now - pair.Value.WindowStart >= BucketIdleTtl)
                _buckets.TryRemove(pair.Key, out _);
        }
    }
}
