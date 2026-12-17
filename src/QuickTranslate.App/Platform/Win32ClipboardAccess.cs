using System.Runtime.InteropServices;
using System.Text;
using QuickTranslate.App.Core.Contracts;
using QuickTranslate.App.Core.Policies;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Memory;

namespace QuickTranslate.App.Platform;

/// <summary>
/// 按需 Win32 剪贴板访问与安全快照恢复实现：
/// - 严禁使用常驻剪贴板监听；
/// - 严格在 GlobalSize/GlobalLock 前拦截 GDI/Owner/CF_HDROP/非白名单/延迟渲染对象；
/// - 恢复快照时注入 Win+V 与云同步屏蔽标记。
/// </summary>
public sealed class Win32ClipboardAccess : IClipboardAccess
{
    public uint GetSequenceNumber() => PInvoke.GetClipboardSequenceNumber();

    public unsafe bool TryReadText(out string? text)
    {
        text = null;
        if (!TryOpenClipboardWithRetry())
        {
            return false;
        }

        try
        {
            var handle = PInvoke.GetClipboardData(ClipboardSafetyPolicy.CfUnicodeText);
            if (handle.IsNull)
            {
                return false;
            }

            var hMem = new HGLOBAL((void*)handle.Value);
            var size = (ulong)PInvoke.GlobalSize(hMem);
            if (size == 0 || size > ClipboardSafetyPolicy.MaxFormatBytes)
            {
                return false;
            }

            var ptr = PInvoke.GlobalLock(hMem);
            if (ptr is null)
            {
                return false;
            }

            try
            {
                var maxChars = (int)Math.Min(size / sizeof(char), int.MaxValue);
                text = ReadNullTerminatedUnicode((char*)ptr, maxChars);
                return text is not null;
            }
            finally
            {
                PInvoke.GlobalUnlock(hMem);
            }
        }
        finally
        {
            PInvoke.CloseClipboard();
        }
    }

    public bool TryWriteText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (!TryOpenClipboardWithRetry())
        {
            return false;
        }

        try
        {
            if (!PInvoke.EmptyClipboard())
            {
                return false;
            }

            var byteCount = Encoding.Unicode.GetByteCount(text) + sizeof(char);
            var bytes = new byte[byteCount];
            Encoding.Unicode.GetBytes(text, 0, text.Length, bytes, 0);

            return TrySetClipboardBytes(ClipboardSafetyPolicy.CfUnicodeText, bytes);
        }
        finally
        {
            PInvoke.CloseClipboard();
        }
    }

    public unsafe ClipboardSnapshot? CaptureSafeSnapshot(int maxBytesPerFormat)
    {
        var effectiveMaxBytes = maxBytesPerFormat > 0
            ? Math.Min(maxBytesPerFormat, ClipboardSafetyPolicy.MaxFormatBytes)
            : ClipboardSafetyPolicy.MaxFormatBytes;

        if (!TryOpenClipboardWithRetry())
        {
            return null;
        }

        try
        {
            var seq = PInvoke.GetClipboardSequenceNumber();
            var entries = new List<ClipboardFormatData>();
            var skippedNonWhitelisted = false;
            var hasSafeText = false;
            uint format = 0;

            while (true)
            {
                format = PInvoke.EnumClipboardFormats(format);
                if (format == 0)
                {
                    break;
                }

                string? formatName = null;
                if (format >= 0xC000)
                {
                    formatName = GetRegisteredFormatName(format);
                }

                // GDI/Owner/文件格式立即中止，绝不触碰或覆盖用户的图片/文件剪贴板
                if (ClipboardSafetyPolicy.IsGdiOrOwnerFormat(format) ||
                    ClipboardSafetyPolicy.IsFileDropFormat(format))
                {
                    return null;
                }

                // 非白名单格式（含系统 Win+V 隐私标记、浏览器/VS Code/微信附加的 OLE 元数据）跳过读取（不调用 GetClipboardData/GlobalSize/GlobalLock）
                if (!ClipboardSafetyPolicy.IsSafeWhitelistedFormat(format, formatName))
                {
                    if (!IsKnownBenignClipboardMarker(formatName))
                    {
                        skippedNonWhitelisted = true;
                    }
                    continue;
                }

                var dataHandle = PInvoke.GetClipboardData(format);
                if (dataHandle.IsNull)
                {
                    // 延迟渲染（hData == 0）直接放弃，避免触发源应用耗时/阻塞渲染
                    return null;
                }

                var hMem = new HGLOBAL((void*)dataHandle.Value);
                var rawSize = PInvoke.GlobalSize(hMem);
                if (rawSize == 0 || (ulong)rawSize > (ulong)effectiveMaxBytes)
                {
                    return null;
                }

                var ptr = PInvoke.GlobalLock(hMem);
                if (ptr is null)
                {
                    return null;
                }

                try
                {
                    var buffer = new byte[(int)rawSize];
                    Marshal.Copy((IntPtr)ptr, buffer, 0, buffer.Length);
                    entries.Add(new ClipboardFormatData(format, formatName, buffer));
                    if (format is ClipboardSafetyPolicy.CfUnicodeText or ClipboardSafetyPolicy.CfText or ClipboardSafetyPolicy.CfOemText)
                    {
                        hasSafeText = true;
                    }
                }
                finally
                {
                    PInvoke.GlobalUnlock(hMem);
                }
            }

            // 若剪贴板仅包含未知自定义格式且没有任何安全文本，保守放弃回退以免丢失源应用专有对象
            if (skippedNonWhitelisted && !hasSafeText)
            {
                return null;
            }

            return new ClipboardSnapshot(entries, seq);
        }
        finally
        {
            PInvoke.CloseClipboard();
        }
    }

    public bool TryRestoreSnapshotWithPrivacyMarkers(ClipboardSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (!TryOpenClipboardWithRetry())
        {
            return false;
        }

        try
        {
            if (!PInvoke.EmptyClipboard())
            {
                return false;
            }

            foreach (var entry in snapshot.Entries)
            {
                var formatId = entry.FormatId;
                if (!string.IsNullOrEmpty(entry.FormatName))
                {
                    var registered = PInvoke.RegisterClipboardFormat(entry.FormatName);
                    if (registered == 0)
                    {
                        continue;
                    }
                    formatId = registered;
                }

                TrySetClipboardBytes(formatId, entry.Data);
            }

            foreach (var (formatName, dwordValue) in ClipboardSafetyPolicy.PrivacyMarkers)
            {
                var markerFormat = PInvoke.RegisterClipboardFormat(formatName);
                if (markerFormat != 0)
                {
                    var bytes = BitConverter.GetBytes(dwordValue);
                    TrySetClipboardBytes(markerFormat, bytes);
                }
            }

            return true;
        }
        finally
        {
            PInvoke.CloseClipboard();
        }
    }

    private static bool IsKnownBenignClipboardMarker(string? formatName)
    {
        if (string.IsNullOrEmpty(formatName))
        {
            return false;
        }

        return formatName is
            ClipboardSafetyPolicy.CanIncludeInClipboardHistoryFormat or
            ClipboardSafetyPolicy.CanUploadToCloudClipboardFormat or
            ClipboardSafetyPolicy.ExcludeFromMonitorProcessingFormat or
            "DataObject" or
            "Ole Private Data";
    }

    private static bool TryOpenClipboardWithRetry()
    {
        for (var attempt = 0; attempt < ClipboardSafetyPolicy.OpenRetryCount; attempt++)
        {
            if (PInvoke.OpenClipboard(HWND.Null))
            {
                return true;
            }

            if (attempt + 1 < ClipboardSafetyPolicy.OpenRetryCount)
            {
                Thread.Sleep(ClipboardSafetyPolicy.OpenRetryDelayMs);
            }
        }

        return false;
    }

    private static unsafe bool TrySetClipboardBytes(uint formatId, byte[] data)
    {
        var allocSize = (nuint)Math.Max(data.Length, 1);
        var hGlobal = PInvoke.GlobalAlloc(GLOBAL_ALLOC_FLAGS.GMEM_MOVEABLE | GLOBAL_ALLOC_FLAGS.GMEM_ZEROINIT, allocSize);
        if (hGlobal.Value == null)
        {
            return false;
        }

        var ptr = PInvoke.GlobalLock(hGlobal);
        if (ptr is null)
        {
            PInvoke.GlobalFree(hGlobal);
            return false;
        }

        try
        {
            if (data.Length > 0)
            {
                Marshal.Copy(data, 0, (IntPtr)ptr, data.Length);
            }
        }
        finally
        {
            PInvoke.GlobalUnlock(hGlobal);
        }

        var result = PInvoke.SetClipboardData(formatId, new HANDLE((nint)hGlobal.Value));
        if (result.IsNull)
        {
            PInvoke.GlobalFree(hGlobal);
            return false;
        }

        return true;
    }

    private static unsafe string? GetRegisteredFormatName(uint format)
    {
        var buffer = stackalloc char[256];
        var len = PInvoke.GetClipboardFormatName(format, new PWSTR(buffer), 256);
        return len > 0 ? new string(buffer, 0, len) : null;
    }

    private static unsafe string? ReadNullTerminatedUnicode(char* ptr, int maxChars)
    {
        var length = 0;
        while (length < maxChars && ptr[length] != '\0')
        {
            length++;
        }

        return new string(ptr, 0, length);
    }
}
