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

    /// <summary>Попытка получить «токен»: true — действие разрешено (счётчик увеличен), false — лимит исчерпан.</summary>
    public bool TryAcquire(string key, int limit, TimeSpan window)
    {
        var now = DateTime.UtcNow;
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
}
