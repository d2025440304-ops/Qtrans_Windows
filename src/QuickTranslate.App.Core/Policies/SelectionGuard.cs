namespace QuickTranslate.App.Core.Policies;

/// <summary>
/// 划词选区回填与降级护栏（对齐 macOS SelectionFillTests + Windows 双阶段安全边界）。
/// </summary>
public static class SelectionGuard
{
    public const int MaxSelectionLength = 5000;
    public static readonly TimeSpan MaxSelectionAge = TimeSpan.FromSeconds(1.5);

    /// <summary>
    /// 截断过长选区，避免从中间劈开 UTF-16 代理对。
    /// </summary>
    public static string Truncate(string? text, int maxLength = MaxSelectionLength)
    {
        if (string.IsNullOrEmpty(text) || maxLength <= 0)
        {
            return string.Empty;
        }

        if (text.Length <= maxLength)
        {
            return text;
        }

        var end = maxLength;
        if (char.IsHighSurrogate(text[end - 1]))
        {
            end--;
        }

        return text[..end];
    }

    /// <summary>
    /// 仅当当前输入框仍为空白且选区年龄不超过 1.5s 时允许自动填充。
    /// </summary>
    public static bool ShouldFillSelection(
        string? currentInput,
        TimeSpan age,
        TimeSpan? maxAge = null)
    {
        return string.IsNullOrWhiteSpace(currentInput) && age <= (maxAge ?? MaxSelectionAge);
    }

    /// <summary>
    /// Stage 2 剪贴板回退准入条件：全部护栏均通过且 Stage 1 UIA 返回为空时才允许执行。
    /// </summary>
    public static bool CanRunClipboardFallback(
        bool autoReadSelection,
        bool enableClipboardFallback,
        bool isElevatedTarget,
        bool isDenyListedProcess,
        string? uiaText)
    {
        return autoReadSelection
               && enableClipboardFallback
               && !isElevatedTarget
               && !isDenyListedProcess
               && string.IsNullOrWhiteSpace(uiaText);
    }
}
