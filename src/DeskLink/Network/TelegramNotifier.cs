using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DeskLink.Core;

namespace DeskLink.Network;

public static class TelegramNotifier
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static string BuildStartupMessage(
        string machineName,
        string? publicUrl,
        IReadOnlyList<string> lanUrls,
        string desktopState,
        bool isReconnect)
    {
        var sb = new StringBuilder();
        string header = isReconnect
            ? $"🔄 {machineName}: туннель переподключён"
            : $"🖥 {machineName} запущен";
        sb.AppendLine(header);

        string stateText = desktopState switch
        {
            "lockscreen" => "🔒 Экран блокировки (можно разблокировать с телефона)",
            "default" => "🔓 Рабочий стол открыт",
            _ => "⏳ Подготовка рабочего стола"
        };
        sb.AppendLine(stateText);
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(publicUrl))
        {
            sb.AppendLine("🌐 Мобильный / интернет:");
            sb.AppendLine(publicUrl.Trim());
            sb.AppendLine();
        }

        if (lanUrls.Count > 0)
        {
            sb.AppendLine("📶 Wi-Fi / локальная сеть:");
            foreach (string url in lanUrls.Take(3))
                sb.AppendLine(url);
        }

        sb.AppendLine();
        sb.Append("Открой ссылку в браузере или «Поделиться → DeskLink» на Android.");
        return sb.ToString();
    }

    public static (string? ChatId, string? DisplayName) ParseLatestChatFromUpdatesJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return (null, null);

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("ok", out var okEl) || !okEl.GetBoolean())
                return (null, null);

            if (!doc.RootElement.TryGetProperty("result", out var results) || results.ValueKind != JsonValueKind.Array)
                return (null, null);

            string? bestChatId = null;
            string? bestName = null;

            foreach (var update in results.EnumerateArray())
            {
                JsonElement msg;
                if (update.TryGetProperty("message", out msg)
                    || update.TryGetProperty("edited_message", out msg)
                    || update.TryGetProperty("channel_post", out msg))
                {
                    if (msg.TryGetProperty("chat", out var chat) && chat.TryGetProperty("id", out var idEl))
                    {
                        bestChatId = idEl.ValueKind == JsonValueKind.Number
                            ? idEl.GetInt64().ToString()
                            : idEl.GetString();

                        string first = chat.TryGetProperty("first_name", out var f) ? f.GetString() ?? "" : "";
                        string user = chat.TryGetProperty("username", out var u) ? u.GetString() ?? "" : "";
                        string title = chat.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";

                        if (!string.IsNullOrWhiteSpace(title))
                            bestName = title;
                        else if (!string.IsNullOrWhiteSpace(user))
                            bestName = string.IsNullOrWhiteSpace(first) ? $"@{user}" : $"{first} (@{user})";
                        else if (!string.IsNullOrWhiteSpace(first))
                            bestName = first;
                        else
                            bestName = bestChatId;
                    }
                }
            }

            return (bestChatId, bestName);
        }
        catch
        {
            return (null, null);
        }
    }

    public static async Task<(bool Ok, string Message)> SendStartupNotificationAsync(
        AppConfig cfg,
        string machineName,
        string? publicUrl,
        IReadOnlyList<string> lanUrls,
        string? quickLoginUrl,
        string desktopState,
        bool isReconnect,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(cfg.TelegramBotToken) || string.IsNullOrWhiteSpace(cfg.TelegramChatId))
            return (false, "Telegram Bot Token или Chat ID не задан.");

        string text = BuildStartupMessage(machineName, publicUrl, lanUrls, desktopState, isReconnect);
        string? buttonUrl = !string.IsNullOrWhiteSpace(quickLoginUrl) ? quickLoginUrl : publicUrl;

        object payload;
        if (!string.IsNullOrWhiteSpace(buttonUrl) && buttonUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            payload = new
            {
                chat_id = cfg.TelegramChatId.Trim(),
                text,
                disable_web_page_preview = true,
                reply_markup = new
                {
                    inline_keyboard = new[]
                    {
                        new[]
                        {
                            new { text = "🔗 Открыть DeskLink", url = buttonUrl }
                        }
                    }
                }
            };
        }
        else
        {
            payload = new
            {
                chat_id = cfg.TelegramChatId.Trim(),
                text,
                disable_web_page_preview = true
            };
        }

        return await SendPayloadAsync(cfg.TelegramBotToken.Trim(), payload, ct);
    }

    public static async Task<(bool Ok, string? ChatId, string Message)> DetectLatestChatIdAsync(
        string botToken,
        CancellationToken ct = default)
    {
        string token = (botToken ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(token))
            return (false, null, "Сначала вставьте Bot Token.");

        try
        {
            string url = $"https://api.telegram.org/bot{token}/getUpdates?limit=20&timeout=0";
            using var resp = await Http.GetAsync(url, ct);
            string body = await resp.Content.ReadAsStringAsync(ct);

            if (!resp.IsSuccessStatusCode)
                return (false, null, $"Ошибка Telegram API ({(int)resp.StatusCode}). Проверьте токен.");

            var (chatId, name) = ParseLatestChatFromUpdatesJson(body);
            if (string.IsNullOrWhiteSpace(chatId))
                return (false, null, "Сообщений пока нет. Напишите вашему боту /start и нажмите «Найти ID» снова.");

            return (true, chatId, $"Найден чат: {name} ({chatId})");
        }
        catch (Exception ex)
        {
            return (false, null, $"Ошибка запроса: {ex.Message}");
        }
    }

    public static async Task<(bool Ok, string Message)> SendTestMessageAsync(
        string botToken,
        string chatId,
        string machineName,
        CancellationToken ct = default)
    {
        string token = (botToken ?? string.Empty).Trim();
        string chat = (chatId ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(chat))
            return (false, "Укажите Bot Token и Chat ID.");

        var payload = new
        {
            chat_id = chat,
            text = $"✅ DeskLink на «{machineName}» успешно подключён к этому чату.\nПри следующем запуске ПК ссылка придёт сюда автоматически.",
            disable_web_page_preview = true
        };

        return await SendPayloadAsync(token, payload, ct);
    }

    private static async Task<(bool Ok, string Message)> SendPayloadAsync(
        string botToken,
        object payload,
        CancellationToken ct)
    {
        try
        {
            string url = $"https://api.telegram.org/bot{botToken}/sendMessage";
            using var resp = await Http.PostAsJsonAsync(url, payload, ct);
            if (resp.IsSuccessStatusCode)
                return (true, "Сообщение отправлено в Telegram.");

            string body = await resp.Content.ReadAsStringAsync(ct);
            return (false, $"Ошибка Telegram ({(int)resp.StatusCode}): {(body.Length > 120 ? body[..120] : body)}");
        }
        catch (Exception ex)
        {
            return (false, $"Не удалось отправить в Telegram: {ex.Message}");
        }
    }
}
