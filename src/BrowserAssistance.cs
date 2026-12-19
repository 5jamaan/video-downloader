using System;
using System.Collections.Generic;
using System.Linq;

namespace VideoIndirici
{
    internal sealed partial class MainForm
    {
        private const int MaxAssistTabs = 8;
        private static readonly TimeSpan AssistDisconnectDelay = TimeSpan.FromSeconds(25);

        private sealed class BrowserLease
        {
            public readonly string Id = Guid.NewGuid().ToString("N");
            public DateTime LastSeen = DateTime.UtcNow;
            public int Focus;
            public bool Serving;
            public IList<BrowserSource> OriginalSources;
        }

        private static string AssistClientId(string value)
        {
            Guid id;
            return Guid.TryParse(value, out id) ? id.ToString("N") : null;
        }

        private static bool IsWaitingForAssist(Job job)
        {
            return job.State == State.BrowserPending || job.State == State.BrowserManual;
        }

        private static string AssistStatus(Job job)
        {
            if (job.Options.Folder == null)
                return Ui.T("Waiting for folder");
            if (job.State == State.BrowserPending)
                return job.AssistLease == null ? Ui.T("Waiting for a browser slot") : Ui.T("Preparing in browser");
            if (job.AssistIssue == "permission")
                return Ui.T("Site permission required");
            if (job.AssistIssue == "disconnect")
                return Ui.T("Browser disconnected");
            if (job.AssistIssue == "transfer")
                return Ui.T("Browser source could not be downloaded");
            return Ui.T("Play manually in browser");
        }

        private static string AssistButton(Job job)
        {
            return job.AssistIssue == "permission" ? Ui.T("Allow access in browser") : Ui.T("Open in browser and play");
        }

        private static void ReleaseAssist(Job job)
        {
            if (job.AssistLease != null && job.AssistLease.OriginalSources != null)
            {
                job.Sources = job.AssistLease.OriginalSources;
                job.RelayHeartbeat = null;
            }
            job.AssistLease = null;
            job.AssistOpen = false;
        }

        private void BeginAssist(Job job, string issue = null)
        {
            ReleaseAssist(job);
            job.AssistAgain = true;
            job.AssistIssue = issue;
            job.State = issue == null ? State.BrowserPending : State.BrowserManual;
            RefreshReadyRow(job);
        }

        private void ExpireAssistLeases()
        {
            DateTime now = DateTime.UtcNow;
            bool changed = false;
            foreach (Job job in jobs.Where(job => job.AssistLease != null &&
                now - job.AssistLease.LastSeen > AssistDisconnectDelay).ToArray())
            {
                if (job.Cancellation == null)
                {
                    BeginAssist(job, "disconnect");
                    changed = true;
                }
                else
                    InterruptAssistTransfer(job);
            }
            if (changed)
                SaveQueue();
        }

        private BrowserReply ReceiveAssistance(BrowserRequest request)
        {
            string client = AssistClientId(request.assistClient);
            if (client == null)
                return BrowserReply.Error(Ui.T("The browser profile could not be verified."));
            if (request.assist == "poll")
                return PollAssistance(client);
            Job job = jobs.FirstOrDefault(item => !item.ExcludedFromQueue && item.AssistClient == client &&
                item.AssistLease != null && item.AssistLease.Id == request.assistId);
            if (job == null)
                return BrowserReply.Error(Ui.T("This download no longer needs a browser tab."));
            if (request.assist == "status")
                return UpdateAssistance(job, request.assistIssue);
            if (request.assist == "access")
            {
                var origin = new Uri(job.Address).GetLeftPart(UriPartial.Authority);
                foreach (Job waiting in jobs.Where(item => item != job && item.AssistClient == client &&
                    item.AssistLease == null && item.State == State.BrowserManual && item.AssistIssue == "permission" &&
                    new Uri(item.Address).GetLeftPart(UriPartial.Authority) == origin).ToArray())
                    BeginAssist(waiting);
                SaveQueue();
                return new BrowserReply { ok = true };
            }
            if (request.assist != "resolved" || request.sessionCookies != null)
                return BrowserReply.Error(Ui.T("Invalid browser source report."));
            if (job.AssistLease.Serving)
                return new BrowserReply { ok = true };
            if (!IsWaitingForAssist(job))
                return BrowserReply.Error(Ui.T("The download state has changed."));

            IList<BrowserSource> sources = BrowserProtocol.GetSources(request);
            if (sources.Count == 0)
                return BrowserReply.Error(Ui.T("The browser could not find the video URL."));
            Uri heartbeat = request.abyssRelay ? RelayHeartbeat(sources[0].url, request.displayUrl) : null;
            if (request.abyssRelay && heartbeat == null)
                return BrowserReply.Error(Ui.T("The player connection could not be verified."));

            State previous = job.State;
            job.AssistLease.OriginalSources = job.Sources;
            job.AssistLease.Serving = true;
            job.Sources = sources;
            job.RelayHeartbeat = heartbeat;
            job.State = State.Waiting;
            if (!SaveQueue())
            {
                job.Sources = job.AssistLease.OriginalSources;
                job.AssistLease.OriginalSources = null;
                job.AssistLease.Serving = false;
                job.RelayHeartbeat = null;
                job.State = previous;
                return BrowserReply.Error(Ui.T("Could not save the queue."));
            }
            AddLog(job, Ui.T("The browser found the video source."));
            RefreshReadyRow(job);
            RunQueue();
            return new BrowserReply { ok = true };
        }

        private BrowserReply UpdateAssistance(Job job, string issue)
        {
            if (issue != "permission" && issue != "play" && issue != "closed" && issue != "transfer")
                return BrowserReply.Error(Ui.T("Invalid browser download status."));
            if (job.Cancellation != null)
            {
                if (issue == "closed")
                    InterruptAssistTransfer(job);
                return new BrowserReply { ok = true };
            }
            if (issue == "play" && job.AssistLease.Focus > 0 && !job.AssistLease.Serving)
            {
                job.State = State.BrowserManual;
                job.AssistIssue = issue;
                RefreshReadyRow(job);
            }
            else
                BeginAssist(job, issue);
            SaveQueue();
            return new BrowserReply { ok = true };
        }

        private void InterruptAssistTransfer(Job job)
        {
            if (job.RelayHeartbeat == null || job.Stopping != null)
                return;
            job.AssistInterrupted = true;
            StopJob(job);
        }

        private BrowserReply PollAssistance(string client)
        {
            foreach (Job job in jobs.Where(job => job.AssistClient == client && job.AssistLease != null))
                job.AssistLease.LastSeen = DateTime.UtcNow;
            ExpireAssistLeases();
            int slots = BrowserTabLimit - jobs.Count(job => job.AssistLease != null);
            foreach (Job job in jobs.Where(job => !job.ExcludedFromQueue && job.AssistClient == client &&
                job.Cancellation == null && job.AssistLease == null && job.Options.Folder != null &&
                (job.State == State.BrowserPending || job.State == State.BrowserManual && job.AssistOpen))
                .OrderByDescending(job => job.AssistOpen).Take(Math.Max(0, slots)).ToArray())
            {
                job.AssistLease = new BrowserLease { Focus = job.AssistOpen ? 1 : 0 };
                job.AssistOpen = false;
                RefreshReadyRow(job);
            }
            return new BrowserReply {
                ok = true, tasks = jobs.Where(job => job.AssistClient == client && job.AssistLease != null)
                    .Select(job => new BrowserAssistTask {
                        id = job.AssistLease.Id, url = job.Address, focus = job.AssistLease.Focus, serving = job.AssistLease.Serving
                    }).ToArray()
            };
        }

        private static State StoredState(Job job)
        {
            if (job.PauseRequested)
                return State.Paused;
            if (job.AssistLease != null && job.AssistLease.Serving && (job.State == State.Waiting || job.State == State.Running))
                return State.BrowserPending;
            return job.State;
        }
    }
}
