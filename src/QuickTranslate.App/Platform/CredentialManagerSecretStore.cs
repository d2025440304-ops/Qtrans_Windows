using System.Runtime.InteropServices;
using System.Text;
using QuickTranslate.App.Core.Contracts;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security.Credentials;

namespace QuickTranslate.App.Platform;

/// <summary>
/// 基于 Windows Credential Manager (CredReadW/CredWriteW/CredDeleteW) 的密钥存储。
/// API Key 仅存凭据管理器，绝不落明文文件或日志。
/// </summary>
public sealed class CredentialManagerSecretStore : ISecretStore
{
    private const int ErrorNotFound = 1168;

    public unsafe string? Load(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);

        if (!PInvoke.CredRead(key, CRED_TYPE.CRED_TYPE_GENERIC, out CREDENTIALW* pCred))
        {
            return null;
        }

        try
        {
            if (pCred is null || pCred->CredentialBlob is null || pCred->CredentialBlobSize == 0)
            {
                return null;
            }

            return Encoding.Unicode.GetString(pCred->CredentialBlob, (int)pCred->CredentialBlobSize);
        }
        finally
        {
            PInvoke.CredFree(pCred);
        }
    }

    public unsafe bool Save(string key, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(value);

        var bytes = Encoding.Unicode.GetBytes(value);
        fixed (char* pTarget = key)
        fixed (byte* pBlob = bytes)
        {
            var cred = new CREDENTIALW
            {
                Type = CRED_TYPE.CRED_TYPE_GENERIC,
                TargetName = new PWSTR(pTarget),
                CredentialBlobSize = (uint)bytes.Length,
                CredentialBlob = pBlob,
                Persist = CRED_PERSIST.CRED_PERSIST_LOCAL_MACHINE,
            };

            return PInvoke.CredWrite(in cred, 0);
        }
    }

    public bool Delete(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);

        if (PInvoke.CredDelete(key, CRED_TYPE.CRED_TYPE_GENERIC))
        {
            return true;
        }

        return Marshal.GetLastWin32Error() == ErrorNotFound;
    }
}
