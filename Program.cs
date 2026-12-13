using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace translate_FTB_Stone_Block
{
    public class SmartTranslator
    {
        private readonly HttpClient _httpClient;

        public SmartTranslator()
        {
            _httpClient = new HttpClient();
            _httpClient.Timeout = TimeSpan.FromSeconds(10);
            _httpClient.DefaultRequestHeaders.Add("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
            _httpClient.DefaultRequestHeaders.Add("Accept",
                "application/json, text/plain, */*");
        }

        public async Task<string> TranslateGoogleAsync(string text, string targetLang = "ru")
        {
            try
            {
                var url = "https://translate.googleapis.com/translate_a/single" +
                          $"?client=gtx&sl=auto&tl={Uri.EscapeDataString(targetLang)}" +
                          $"&dt=t&q={Uri.EscapeDataString(text)}";

                var response = await _httpClient.GetAsync(url);
                if (!response.IsSuccessStatusCode) return text;

                var json = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                // data[0][0][0]
                if (root.ValueKind == JsonValueKind.Array &&
                    root[0].ValueKind == JsonValueKind.Array &&
                    root[0].GetArrayLength() > 0)
                {
                    var firstChunk = root[0][0];
                    if (firstChunk.ValueKind == JsonValueKind.Array &&
                        firstChunk.GetArrayLength() > 0)
                    {
                        var translated = firstChunk[0];
                        if (translated.ValueKind == JsonValueKind.String)
                            return translated.GetString() ?? text;
                    }
                }
                return text;
            }
            catch
            {
                return text;
            }
        }

        public async Task<string> TranslateSnbtFileAsync(string filePath, string targetLang = "ru")
        {
            var fileInfo = new FileInfo(filePath);
            Console.WriteLine($"🧠 ПЕРЕВОД ФАЙЛА: {fileInfo.Name}");
            Console.WriteLine(new string('=', 50));

            string content = await File.ReadAllTextAsync(filePath, Encoding.UTF8);

            // Регулярное выражение для текстов в кавычках
            var textPattern = new Regex("\"([^\"\\n]+)\"");
            var matches = textPattern.Matches(content);

            Console.WriteLine($"📊 Найдено текстовых блоков: {matches.Count}");
            Console.WriteLine("🔄 Начинаю перевод...");
            Console.WriteLine();

            int translatedCount = 0;
            int skippedCount = 0;

            // Собираем результат вручную через StringBuilder + индексы,
            // чтобы не сломать позиции при замене (в отличие от str.replace в Python).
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

                // Добавляем всё, что было до текущего совпадения
                result.Append(content, lastEnd, match.Index - lastEnd);

                if (shouldSkip)
                {
                    result.Append(fullMatch);
                    skippedCount++;
                    lastEnd = match.Index + match.Length;
                    continue;
                }

                if (i % 20 == 0)
                    Console.WriteLine($"📈 Обработано: {i}/{matches.Count}, Переведено: {translatedCount}");

                Console.WriteLine($"   [{i + 1}] Исходный: {Truncate(originalText, 60)}...");

                string translatedText = await TranslateGoogleAsync(originalText, targetLang);

                if (translatedText != originalText)
                {
                    // Экранируем кавычки/переносы, если они вдруг появились
                    translatedText = translatedText.Replace("\"", "\\\"").Replace("\n", "\\n");
                    result.Append('"').Append(translatedText).Append('"');
                    translatedCount++;
                    Console.WriteLine($"      ✅ Перевод: {Truncate(translatedText, 60)}...");
                }
                else
                {
                    result.Append(fullMatch);
                    Console.WriteLine("      ⏩ Пропуск (перевод не изменился)");
                    skippedCount++;
                }

                lastEnd = match.Index + match.Length;

                if (i % 10 == 0)
                    await Task.Delay(300);
            }

            // Добавляем остаток
            if (lastEnd < content.Length)
                result.Append(content, lastEnd, content.Length - lastEnd);

            string outputFile = Path.Combine(
                fileInfo.DirectoryName ?? ".",
                $"{Path.GetFileNameWithoutExtension(fileInfo.Name)}_TRANSLATED_RU{fileInfo.Extension}");

            await File.WriteAllTextAsync(outputFile, result.ToString(), new UTF8Encoding(false));

            Console.WriteLine();
            Console.WriteLine("🎉 ПЕРЕВОД ЗАВЕРШЕН!");
            Console.WriteLine($"✅ Успешно переведено: {translatedCount} элементов");
            Console.WriteLine($"⏩ Пропущено: {skippedCount} технических элементов");
            Console.WriteLine($"💾 Файл сохранен: {Path.GetFileName(outputFile)}");
            return outputFile;
        }

        private static string Truncate(string s, int max)
            => s.Length <= max ? s : s.Substring(0, max);
    }

    public static class Program
    {
        [STAThread]
        public static async Task Main()
        {
            Console.OutputEncoding = Encoding.UTF8;

            Console.WriteLine("🚀 ПЕРЕВОДЧИК ДЛЯ MINECRAFT");
            Console.WriteLine(new string('=', 50));

            var translator = new SmartTranslator();

            // Диалог выбора файла — на отдельном STA-потоке.
            // Так он работает независимо от того, на каком потоке
            // мы находимся (после await поток становится MTA).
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
            Console.WriteLine("3. Перезапусти Minecraft");
            Console.WriteLine();
            Console.WriteLine("🎮 Приятной игры!");
            Console.WriteLine("Нажмите Enter для выхода...");
            Console.ReadLine();
        }

        /// <summary>
        /// Показывает диалог выбора файла на выделенном STA-потоке.
        /// Возвращает путь или null, если пользователь отменил выбор.
        /// </summary>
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