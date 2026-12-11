using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using SecureChat.Core;
using SecureChat.Crypto;
using Serilog;

namespace SecureChat.Client.Services;

public class FileTransferManager
{
    private readonly CryptoService _crypto;
    private readonly INetworkService _network;
    private static readonly ILogger Log = Serilog.Log.ForContext<FileTransferManager>();

    public FileTransferManager(CryptoService crypto, INetworkService network)
    {
        _crypto = crypto;
        _network = network;
    }

    /// <summary>Возвращает MessageId, отправленный на сервер (нужен для связи с DeliveryStatus).</summary>
    public async Task<string> SendFileAsync(int receiverId, string filePath, byte[] sessionKey,
        string? encKeyBase64, string? encKeySelfBase64, string? messageId = null)
    {
        var sw = Stopwatch.StartNew();

        var fileInfo = new FileInfo(filePath);
        if (fileInfo.Length > ProtocolLimits.MaxFileBytes)
            throw new InvalidOperationException(
                $"Файл слишком большой ({ChatTexts.FormatFileSize(fileInfo.Length)}). Максимум: {ProtocolLimits.MaxFileBytes / (1024 * 1024)} МБ.");

        byte[] fileData = await File.ReadAllBytesAsync(filePath);
        var (ciphertextB64, nonceB64, tagB64) = await Task.Run(() =>
        {
            var (ct, n, t) = _crypto.AesGcmEncrypt(sessionKey, fileData);
            return (Convert.ToBase64String(ct), Convert.ToBase64String(n), Convert.ToBase64String(t));
        });

        string transferId = Guid.NewGuid().ToString();
        var msgId = string.IsNullOrEmpty(messageId) ? Guid.NewGuid().ToString() : messageId;

        await _network.SendMessageAsync(new SendMessagePayload
        {
            ReceiverId = receiverId,
            MessageId = msgId,
            EncryptedKey = encKeyBase64,
            EncryptedKeySelf = encKeySelfBase64,
            EncryptedData = new EncryptedData
            {
                Nonce = nonceB64,
                Ciphertext = ciphertextB64,
                Tag = tagB64
            },
            ContentType = "File",
            FileName = Path.GetFileName(filePath),
            FileSize = fileData.Length,
            FileTransferId = transferId
        });

        sw.Stop();
        var level = sw.ElapsedMilliseconds > 1000 ? Serilog.Events.LogEventLevel.Warning : Serilog.Events.LogEventLevel.Information;
        Log.Write(level, "File sent {FileName} ({Size}B) → userId={ReceiverId} in {DurationMs}ms messageId={MessageId}",
            Path.GetFileName(filePath), fileData.Length, receiverId, sw.ElapsedMilliseconds, msgId);

        return msgId;
    }

    public void HandleIncomingFile(IncomingMessagePayload msg, byte[] sessionKey, Action<string> onComplete)
    {
        if (msg.ContentType != "File" || msg.EncryptedData == null) return;

        var sw = Stopwatch.StartNew();
        byte[] nonce = Convert.FromBase64String(msg.EncryptedData.Nonce);
        byte[] cipher = Convert.FromBase64String(msg.EncryptedData.Ciphertext);
        byte[] tag = Convert.FromBase64String(msg.EncryptedData.Tag);
        byte[] plain = _crypto.AesGcmDecrypt(sessionKey, nonce, cipher, tag);

        string path = SaveToDownloads(plain, msg.FileName);

        sw.Stop();
        var level = sw.ElapsedMilliseconds > 1000 ? Serilog.Events.LogEventLevel.Warning : Serilog.Events.LogEventLevel.Information;
        Log.Write(level, "File received {FileName} ({Size}B) from userId={SenderId} in {DurationMs}ms messageId={MessageId}",
            msg.FileName, plain.Length, msg.SenderId, sw.ElapsedMilliseconds, msg.MessageId);

        onComplete?.Invoke(path);
    }

    /// <summary>
    /// Сохранение полученного файла в Downloads. Имя приходит от отправителя
    /// (недоверенный источник): PathSanitizer.GetSafeFileName отсекает путь
    /// и зарезервированные символы — запись возможна только в Downloads.
    /// Существующие файлы не перезаписываются — добавляется суффикс «(n)».
    /// </summary>
    public static string SaveToDownloads(byte[] data, string? fileName)
    {
        string downloads = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        Directory.CreateDirectory(downloads);

        string safeName = PathSanitizer.GetSafeFileName(fileName);
        string path = Path.Combine(downloads, safeName);
        for (int i = 1; File.Exists(path); i++)
        {
            path = Path.Combine(downloads,
                $"{Path.GetFileNameWithoutExtension(safeName)} ({i}){Path.GetExtension(safeName)}");
        }

        File.WriteAllBytes(path, data);
        return path;
    }
}
