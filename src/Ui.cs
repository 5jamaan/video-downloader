using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace VideoIndirici
{
    internal static class Ui
    {
        private static readonly Dictionary<string, string> Turkish = ReadCatalog();
        private static readonly Dictionary<string, string> English = Turkish.ToDictionary(pair => pair.Value, pair => pair.Key);
        public static string Language = "en";

        private static Dictionary<string, string> ReadCatalog()
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("VideoIndirici.tr.json"))
            {
                if (stream == null)
                    return new Dictionary<string, string>();
                using (var reader = new StreamReader(stream))
                    return new JavaScriptSerializer().Deserialize<Dictionary<string, string>>(reader.ReadToEnd());
            }
        }

        public static string T(string english)
        {
            string translated;
            return Language == "tr" && Turkish.TryGetValue(english, out translated) ? translated : english;
        }

        // Previously stored status text and browser replies may come from another language.
        public static string InLanguage(string text, string language)
        {
            if (String.IsNullOrEmpty(text))
                return text;
            var catalog = language == "tr" ? Turkish : English;
            string translated;
            if (catalog.TryGetValue(text, out translated))
                return translated;
            Match count = Regex.Match(text, @"^\d+(?= )");
            if (count.Success && catalog.TryGetValue(text.Substring(count.Length), out translated))
                return count.Value + translated;
            int detail = text.IndexOf(" · ", StringComparison.Ordinal);
            if (detail > 0 && catalog.TryGetValue(text.Substring(0, detail), out translated))
                return translated + " · " + InLanguage(text.Substring(detail + 3), language);
            return text;
        }
    }
}
