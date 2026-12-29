using System.Runtime.InteropServices;
using WinForms = System.Windows.Forms;

namespace DeskLink.Native;

public sealed class ClipboardService
{
    private const int MaxRetries = 3;
    private const int RetryDelayMs = 30;
    private const int JoinTimeoutMs = 2000;

    public string GetText()
    {
        string result = string.Empty;
        RunOnSta(() =>
        {
            for (int attempt = 0; attempt < MaxRetries; attempt++)
            {
                try
                {
                    result = WinForms.Clipboard.ContainsText() ? WinForms.Clipboard.GetText() : string.Empty;
                    return;
                }
                catch (ExternalException) when (attempt < MaxRetries - 1)
                {
                    Thread.Sleep(RetryDelayMs);
                }
            }
        });
        return result;
    }

    public void SetText(string text)
    {
        string value = text ?? string.Empty;
        RunOnSta(() =>
        {
            for (int attempt = 0; attempt < MaxRetries; attempt++)
            {
                try
                {
                    if (value.Length == 0)
                        WinForms.Clipboard.Clear();
                    else
                        WinForms.Clipboard.SetText(value, WinForms.TextDataFormat.UnicodeText);
                    return;
                }
                catch (ExternalException) when (attempt < MaxRetries - 1)
                {
                    Thread.Sleep(RetryDelayMs);
                }
            }
        });
    }

    private static void RunOnSta(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        })
        {
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(JoinTimeoutMs))
            throw new TimeoutException("Таймаут доступа к буферу обмена.");
        if (captured is not null)
            throw captured;
    }
}
