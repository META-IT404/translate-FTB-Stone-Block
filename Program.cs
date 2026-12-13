using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace translate_FTB_Stone_Block
{
    // =====================================================================
    //  Провайдеры перевода
    // =====================================================================

    public class TranslationResult
    {
        public bool Success { get; set; }
        public string Text { get; set; } = "";
        public bool RateLimited { get; set; }   // true, если провайдер явно сказал 429 / quota
        public string ProviderName { get; set; } = "";
    }

    public abstract class TranslationProvider
    {
        public string Name { get; }
        protected readonly HttpClient Http;

        public DateTime CooldownUntil { get; set; } = DateTime.MinValue;
        public bool IsCoolingDown => DateTime.UtcNow < CooldownUntil;

        protected TranslationProvider(string name, HttpClient http)
        {
            Name = name;
            Http = http;
        }

        public abstract Task<TranslationResult> TranslateAsync(string text, string targetLang);

        public void ApplyCooldown(TimeSpan duration)
            => CooldownUntil = DateTime.UtcNow + duration;
    }

    // ------------------------- Google (clients5) -------------------------
    public class GoogleClients5Provider : TranslationProvider
    {
        public GoogleClients5Provider(HttpClient http) : base("Google(clients5)", http) { }

        public override async Task<TranslationResult> TranslateAsync(string text, string targetLang)
        {
            try
            {
                var url = "https://clients5.google.com/translate_a/t" +
                          $"?client=dict-chrome-ex&sl=auto&tl={Uri.EscapeDataString(targetLang)}" +
                          $"&q={Uri.EscapeDataString(text)}";

                var response = await Http.GetAsync(url);
                var status = (int)response.StatusCode;

                if (status == 429 || status == 403)
                    return new TranslationResult { Success = false, RateLimited = true, ProviderName = Name };

                if (!response.IsSuccessStatusCode)
                    return new TranslationResult { Success = false, ProviderName = Name };

                var raw = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;

                // clients5 может вернуть ["перевод"] или [["перевод"]]
                if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
                {
                    var first = root[0];
                    if (first.ValueKind == JsonValueKind.String)
                        return new TranslationResult { Success = true, Text = first.GetString()!, ProviderName = Name };

                    if (first.ValueKind == JsonValueKind.Array &&
                        first.GetArrayLength() > 0 &&
                        first[0].ValueKind == JsonValueKind.String)
                        return new TranslationResult { Success = true, Text = first[0].GetString()!, ProviderName = Name };
                }

                return new TranslationResult { Success = false, ProviderName = Name };
            }
            catch
            {
                return new TranslationResult { Success = false, ProviderName = Name };
            }
        }
    }

    // ------------------------------ MyMemory ------------------------------
    public class MyMemoryProvider : TranslationProvider
    {
        // ВАЖНО: замените на реальный email, чтобы поднять лимит с 5 000 до 50 000 символов/день.
        // Оставьте пустым, если не хотите передавать email (тогда лимит 5 000).
        private const string OptionalEmail = "";

        public MyMemoryProvider(HttpClient http) : base("MyMemory", http) { }

        public override async Task<TranslationResult> TranslateAsync(string text, string targetLang)
        {
            try
            {
                // MyMemory: q не должен превышать 500 UTF-8 байт. Если превышает — обрезаем.
                // (Для SNBT-строк 500 байт хватает почти всегда; длинные описания лучше резать отдельно.)
                if (Encoding.UTF8.GetByteCount(text) > 500)
                    text = text.Substring(0, Math.Min(text.Length, 240));

                var url = "https://api.mymemory.translated.net/get" +
                          $"?q={Uri.EscapeDataString(text)}" +
                          $"&langpair=en|{Uri.EscapeDataString(targetLang)}";

                if (!string.IsNullOrEmpty(OptionalEmail))
                    url += $"&de={Uri.EscapeDataString(OptionalEmail)}";

                var response = await Http.GetAsync(url);
                var status = (int)response.StatusCode;

                if (status == 429)
                    return new TranslationResult { Success = false, RateLimited = true, ProviderName = Name };

                if (!response.IsSuccessStatusCode)
                    return new TranslationResult { Success = false, ProviderName = Name };

                var raw = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;

                if (root.TryGetProperty("responseStatus", out var rs) &&
                    rs.ValueKind == JsonValueKind.Number &&
                    rs.GetInt32() == 200 &&
                    root.TryGetProperty("responseData", out var data) &&
                    data.TryGetProperty("translatedText", out var translated) &&
                    translated.ValueKind == JsonValueKind.String)
                {
                    return new TranslationResult { Success = true, Text = translated.GetString()!, ProviderName = Name };
                }

                // quotaFinished == true — тоже сигнал «лимит исчерпан»
                if (root.TryGetProperty("quotaFinished", out var q) && q.ValueKind == JsonValueKind.True)
                    return new TranslationResult { Success = false, RateLimited = true, ProviderName = Name };

                return new TranslationResult { Success = false, ProviderName = Name };
            }
            catch
            {
                return new TranslationResult { Success = false, ProviderName = Name };
            }
        }
    }

    // --------------------------- LibreTranslate ---------------------------
    public class LibreTranslateProvider : TranslationProvider
    {
        // Можно заменить на другой публичный инстанс, например "https://translate.terraprint.co"
        private const string BaseUrl = "https://libretranslate.com";

        public LibreTranslateProvider(HttpClient http) : base("LibreTranslate", http) { }

        public override async Task<TranslationResult> TranslateAsync(string text, string targetLang)
        {
            try
            {
                var payload = JsonSerializer.Serialize(new
                {
                    q = text,
                    source = "auto",
                    target = targetLang,
                    format = "text"
                });

                using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                var response = await Http.PostAsync($"{BaseUrl}/translate", content);
                var status = (int)response.StatusCode;

                if (status == 429 || status == 403)
                    return new TranslationResult { Success = false, RateLimited = true, ProviderName = Name };

                if (!response.IsSuccessStatusCode)
                    return new TranslationResult { Success = false, ProviderName = Name };

                var raw = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;

                if (root.TryGetProperty("translatedText", out var translated) &&
                    translated.ValueKind == JsonValueKind.String)
                    return new TranslationResult { Success = true, Text = translated.GetString()!, ProviderName = Name };

                return new TranslationResult { Success = false, ProviderName = Name };
            }
            catch
            {
                return new TranslationResult { Success = false, ProviderName = Name };
            }
        }
    }

    // =====================================================================
    //  Менеджер ротации провайдеров
    // =====================================================================

    public class RotatingTranslator
    {
        private readonly List<TranslationProvider> _providers;
        private readonly TimeSpan _cooldown = TimeSpan.FromMinutes(10); // «остывание» после 429

        public RotatingTranslator(HttpClient http)
        {
            _providers = new List<TranslationProvider>
            {
                new GoogleClients5Provider(http),
                new MyMemoryProvider(http),
                new LibreTranslateProvider(http),
            };
        }

        public async Task<TranslationResult> TranslateAsync(string text, string targetLang = "ru")
        {
            // Пытаемся по очереди: сначала «свежие», потом (если все остывают) — самые ранние.
            foreach (var provider in _providers.Where(p => !p.IsCoolingDown))
            {
                var result = await provider.TranslateAsync(text, targetLang);

                if (result.Success)
                    return result;

                if (result.RateLimited)
                {
                    provider.ApplyCooldown(_cooldown);
                    Console.WriteLine($"   🧊 {provider.Name} остывает до {provider.CooldownUntil:HH:mm:ss}");
                }
                else
                {
                    Console.WriteLine($"   ⚠️ {provider.Name} вернул ошибку");
                }

                await Task.Delay(200); // небольшая пауза между провайдерами
            }

            // Все провайдеры в кулдауне — ждём, пока самый ранний освободится, и пробуем его.
            var next = _providers.OrderBy(p => p.CooldownUntil).First();
            var wait = next.CooldownUntil - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                Console.WriteLine($"   ⏳ Все провайдеры остывают. Ждём {wait.TotalSeconds:F0}с до {next.Name}...");
                await Task.Delay(wait);
            }

            // Финальная попытка через первый провайдер (уже должен быть «свежим»)
            var final = await _providers[0].TranslateAsync(text, targetLang);
            return final;
        }
    }

    // =====================================================================
    //  Основной класс перевода SNBT
    // =====================================================================

    public class SmartTranslator
    {
        private readonly HttpClient _httpClient;
        private readonly RotatingTranslator _rotator;

        public SmartTranslator()
        {
            _httpClient = new HttpClient();
            _httpClient.Timeout = TimeSpan.FromSeconds(20);
            _httpClient.DefaultRequestHeaders.Add("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
                "(KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
            _httpClient.DefaultRequestHeaders.Add("Accept", "application/json, text/plain, */*");
            _httpClient.DefaultRequestHeaders.Add("Accept-Language", "en-US,en;q=0.9");
            _httpClient.DefaultRequestHeaders.Add("Referer", "https://translate.google.com/");

            _rotator = new RotatingTranslator(_httpClient);
        }

        public async Task<string> TranslateSnbtFileAsync(string filePath, string targetLang = "ru")
        {
            var fileInfo = new FileInfo(filePath);
            Console.WriteLine($"🧠 ПЕРЕВОД ФАЙЛА: {fileInfo.Name}");
            Console.WriteLine(new string('=', 50));

            string content = await File.ReadAllTextAsync(filePath, Encoding.UTF8);

            var textPattern = new Regex("\"([^\"\\n]+)\"");
            var matches = textPattern.Matches(content);

            Console.WriteLine($"📊 Найдено текстовых блоков: {matches.Count}");
            Console.WriteLine("🔄 Начинаю перевод с ротацией провайдеров...");
            Console.WriteLine();

            int translatedCount = 0;
            int skippedCount = 0;
            int failedCount = 0;

            var result = new StringBuilder(content.Length);
            int lastEnd = 0;

            for (int i = 0; i < matches.Count; i++)
            {
                var match = matches[i];
                string originalText = match.Groups[1].Value.Trim();
                string fullMatch = match.Value;

                bool shouldSkip =
                    originalText.Length < 2 ||
                    originalText.StartsWith("{") ||
                    originalText.StartsWith("[") ||
                    originalText.StartsWith("]") ||
                    originalText.Contains("quest.") ||
                    originalText.Contains("minecraft:") ||
                    Regex.IsMatch(originalText, @"^[a-f0-9-]{36}$") ||
                    Regex.IsMatch(originalText, @"^[0-9a-fA-F]{8}-") ||
                    (originalText.Contains(":") && originalText.Length < 15);

                result.Append(content, lastEnd, match.Index - lastEnd);

                if (shouldSkip)
                {
                    result.Append(fullMatch);
                    skippedCount++;
                    lastEnd = match.Index + match.Length;
                    continue;
                }

                if (i % 20 == 0)
                    Console.WriteLine($"📈 Обработано: {i}/{matches.Count}, Переведено: {translatedCount}, Ошибок: {failedCount}");

                Console.WriteLine($"   [{i + 1}] Исходный: {Truncate(originalText, 60)}...");

                var translation = await _rotator.TranslateAsync(originalText, targetLang);

                if (translation.Success &&
                    !string.IsNullOrEmpty(translation.Text) &&
                    translation.Text != originalText)
                {
                    var translated = translation.Text.Replace("\"", "\\\"").Replace("\n", "\\n");
                    result.Append('"').Append(translated).Append('"');
                    translatedCount++;
                    Console.WriteLine($"      ✅ [{translation.ProviderName}] {Truncate(translated, 60)}...");
                }
                else if (translation.Success && translation.Text == originalText)
                {
                    result.Append(fullMatch);
                    skippedCount++;
                    Console.WriteLine("      ⏩ Пропуск (перевод не изменился)");
                }
                else
                {
                    result.Append(fullMatch);
                    failedCount++;
                    Console.WriteLine("      ❌ Все провайдеры не смогли перевести — оставлен оригинал");
                }

                lastEnd = match.Index + match.Length;

                // Пауза после каждого запроса (снижает шанс нового 429)
                await Task.Delay(400);
            }

            if (lastEnd < content.Length)
                result.Append(content, lastEnd, content.Length - lastEnd);

            string outputFile = Path.Combine(
                fileInfo.DirectoryName ?? ".",
                $"{Path.GetFileNameWithoutExtension(fileInfo.Name)}_TRANSLATED_RU{fileInfo.Extension}");

            await File.WriteAllTextAsync(outputFile, result.ToString(), new UTF8Encoding(false));

            Console.WriteLine();
            Console.WriteLine("🎉 ПЕРЕВОД ЗАВЕРШЕН!");
            Console.WriteLine($"✅ Успешно переведено: {translatedCount} элементов");
            Console.WriteLine($"⏩ Пропущено: {skippedCount} элементов");
            Console.WriteLine($"❌ Не удалось перевести: {failedCount} элементов");
            Console.WriteLine($"💾 Файл сохранен: {Path.GetFileName(outputFile)}");
            return outputFile;
        }

        private static string Truncate(string s, int max)
            => s.Length <= max ? s : s.Substring(0, max);
    }

    // =====================================================================
    //  Точка входа
    // =====================================================================

    public static class Program
    {
        [STAThread]
        public static async Task Main()
        {
            Console.OutputEncoding = Encoding.UTF8;

            Console.WriteLine("🚀 ПЕРЕВОДЧИК ДЛЯ MINECRAFT (ротация провайдеров)");
            Console.WriteLine(new string('=', 50));

            var translator = new SmartTranslator();

            string? filePath = ShowOpenFileDialog();

            if (string.IsNullOrEmpty(filePath))
            {
                Console.WriteLine("⚠️ Файл не выбран, ищу стандартные пути...");
                var possiblePaths = new[]
                {
                    @"C:\Users\nikit\AppData\Roaming\.minecraft\config\ftbquests\quests\lang\en_us.snbt",
                    @"config\ftbquests\quests\lang\en_us.snbt",
                    @".minecraft\config\ftbquests\quests\lang\en_us.snbt",
                };

                filePath = possiblePaths.FirstOrDefault(File.Exists);

                if (filePath is null)
                {
                    Console.WriteLine("❌ Файл не найден! Укажите путь вручную при следующем запуске.");
                    Console.WriteLine("Нажмите Enter для выхода...");
                    Console.ReadLine();
                    return;
                }
            }

            if (!File.Exists(filePath))
            {
                Console.WriteLine($"❌ Файл не найден: {filePath}");
                Console.WriteLine("Нажмите Enter для выхода...");
                Console.ReadLine();
                return;
            }

            Console.WriteLine($"📁 Файл: {filePath}");
            Console.WriteLine("🎯 Начинаю перевод...");

            var startTime = DateTime.Now;
            string outputFile = await translator.TranslateSnbtFileAsync(filePath);
            var elapsed = DateTime.Now - startTime;

            Console.WriteLine($"⏱️ Время выполнения: {elapsed.TotalSeconds:F1} секунд");
            Console.WriteLine();
            Console.WriteLine("🚀 ИНСТРУКЦИЯ ПО АКТИВАЦИИ:");
            Console.WriteLine($"1. Переименуй файл: \"{Path.GetFileName(outputFile)}\" → \"ru_ru.snbt\"");
            Console.WriteLine($"2. Замени старый ru_ru.snbt в папке: {Path.GetDirectoryName(outputFile)}");
            Console.WriteLine("3. В Minecraft переключи язык на Русский (Options → Language)");
            Console.WriteLine("4. Перезапусти Minecraft");
            Console.WriteLine();
            Console.WriteLine("🎮 Приятной игры!");
            Console.WriteLine("Нажмите Enter для выхода...");
            Console.ReadLine();
        }

        private static string? ShowOpenFileDialog()
        {
            string? result = null;

            var thread = new Thread(() =>
            {
                using var dlg = new OpenFileDialog
                {
                    Title = "Выберите en_us.snbt",
                    Filter = "SNBT файлы (*.snbt)|*.snbt|Все файлы (*.*)|*.*",
                    InitialDirectory = @"C:\Users\nikit\AppData\Roaming\.minecraft\config\ftbquests\quests\lang",
                };

                if (dlg.ShowDialog() == DialogResult.OK)
                    result = dlg.FileName;
            });

            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            return result;
        }
    }
}