using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace VideoIndirici
{
    internal sealed class StoredDownload
    {
        public string Address { get; set; }
        public string Title { get; set; }
        public string WorkKey { get; set; }
        public string RequestId { get; set; }
        public string ReviewGroup { get; set; }
        public bool UncertainLink { get; set; }
        public bool Started { get; set; }
        public bool ResumeRequested { get; set; }
        public string State { get; set; }
        public string Status { get; set; }
        public DownloadOptions Options { get; set; }
        public BrowserSource[] Sources { get; set; }
        public string[] Files { get; set; }
        public bool Relay { get; set; }
        public bool BrowserSession { get; set; }
        public string AssistClient { get; set; }
        public bool AssistAllowed { get; set; }
        public bool AssistAgain { get; set; }
        public string AssistIssue { get; set; }
    }

    internal sealed class QueueSnapshot
    {
        public List<StoredDownload> Jobs { get; set; }
        public List<string> Completed { get; set; }
    }

    internal static class QueueStorage
    {
        private static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
        }

        public static QueueSnapshot Load(string path)
        {
            if (path == null || !File.Exists(path))
                return new QueueSnapshot();
            QueueSnapshot snapshot = Serializer().Deserialize<QueueSnapshot>(File.ReadAllText(path, Encoding.UTF8));
            if (snapshot == null || snapshot.Jobs == null)
                throw new InvalidDataException(Ui.T("Could not read the queue file."));
            return snapshot;
        }

        public static void Save(string path, QueueSnapshot snapshot)
        {
            if (path == null)
                return;
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] data = Encoding.UTF8.GetBytes(Serializer().Serialize(snapshot));
                    stream.Write(data, 0, data.Length);
                    stream.Flush(true);
                }
                if (File.Exists(path))
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
