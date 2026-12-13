// Copyright (c) Bili Copilot. All rights reserved.

using System.Security.Cryptography;
using System.Text.Json;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;

namespace BiliCopilot.UI.Services.AI;

/// <summary>Keep the credential and its endpoint in the same atomic, Windows user-protected document.</summary>
internal sealed class AccountModelStore(long accountId) : IModelStore
{
    private readonly string _path = Path.Combine(Microsoft.Windows.Storage.ApplicationData.GetDefault().LocalFolder.Path,
        FormattableString.Invariant($"models-{accountId}.dat"));

    public async Task<ModelDocument> ReadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_path))
        {
            return ModelDocument.Empty;
        }

        try
        {
            var bytes = await File.ReadAllBytesAsync(_path, cancellationToken).ConfigureAwait(false);
            var buffer = await new DataProtectionProvider().UnprotectAsync(CryptographicBuffer.CreateFromByteArray(bytes));
            CryptographicBuffer.CopyToByteArray(buffer, out var plaintext);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return JsonSerializer.Deserialize(plaintext, ModelJson.Default.ModelDocument) ?? throw new InvalidDataException();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException("无法读取此账户的模型配置，已保留原文件。");
        }
    }

    public async Task WriteAsync(ModelDocument document, CancellationToken cancellationToken)
    {
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(document, ModelJson.Default.ModelDocument);
        var temporary = _path + ".tmp";
        try
        {
            var buffer = await new DataProtectionProvider("LOCAL=user").ProtectAsync(CryptographicBuffer.CreateFromByteArray(plaintext));
            CryptographicBuffer.CopyToByteArray(buffer, out var encrypted);
            await File.WriteAllBytesAsync(temporary, encrypted, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException("无法安全保存模型设置，请检查磁盘和 Windows 用户权限。");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }
}
