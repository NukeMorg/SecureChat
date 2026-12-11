using SecureChat.Core;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Согласованность лимитов протокола: лимит base64-шифртекста файлового сообщения
/// обязан покрывать максимальный размер файла (base64: 4 символа на 3 байта),
/// иначе сервер отбросит файл на грани допустимого размера.
/// </summary>
public class ProtocolLimitsTests
{
    [Fact]
    public void MaxCipherBase64File_CoversMaxFileBytes()
    {
        long base64Length = 4 * ((ProtocolLimits.MaxFileBytes + 2) / 3);
        Assert.True(ProtocolLimits.MaxCipherBase64File >= base64Length,
            $"MaxCipherBase64File ({ProtocolLimits.MaxCipherBase64File}) должен покрывать " +
            $"base64-длину файла {ProtocolLimits.MaxFileBytes} байт ({base64Length} символов)");
    }
}
