using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace VideoIndirici
{
    internal sealed class DownloadPreferences
    {
        public string Folder { get; set; }
        public int ParallelDownloads { get; set; }
        public bool FolderPerItem { get; set; }
        public string Language { get; set; }
        public int BrowserTabs { get; set; }

        public static string DefaultPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "VideoIndirici", "ayarlar.json");
        }

        public static DownloadPreferences Load(string path)
        {
            if (path != null && File.Exists(path))
            {
                try
                {
                    return new JavaScriptSerializer().Deserialize<DownloadPreferences>(File.ReadAllText(path))
                        ?? new DownloadPreferences();
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }
            return new DownloadPreferences();
        }

        public void Save(string path)
        {
            if (path == null)
                return;
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(this), new UTF8Encoding(false));
                if (File.Exists(path))
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
