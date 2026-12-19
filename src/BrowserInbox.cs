using System;
using System.Collections.Generic;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace VideoIndirici
{
    internal sealed class BrowserInbox : IDisposable
    {
        private readonly object gate = new object();
        private readonly SynchronizationContext ui;
        private readonly Func<BrowserRequest, BrowserReply> receive;
        private readonly HashSet<NamedPipeServerStream> pipes = new HashSet<NamedPipeServerStream>();
        private bool disposed;

        public BrowserInbox(SynchronizationContext ui, Func<BrowserRequest, BrowserReply> receive)
        {
            this.ui = ui;
            this.receive = receive;
            NamedPipeServerStream first = CreatePipe();
            pipes.Add(first);
            Task.Run(() => Listen(first));
        }

        private static NamedPipeServerStream CreatePipe()
        {
            var security = new PipeSecurity();
            using (var user = WindowsIdentity.GetCurrent())
            {
                security.SetAccessRuleProtection(true, false);
                security.AddAccessRule(new PipeAccessRule(user.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            }
            return new NamedPipeServerStream(BrowserProtocol.Name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, security);
        }

        private void Listen(NamedPipeServerStream server)
        {
            while (true)
            {
                try
                {
                    server.WaitForConnection();
                    NamedPipeServerStream connection = server;
                    lock (gate)
                    {
                        if (disposed)
                            return;
                        server = CreatePipe();
                        pipes.Add(server);
                    }
                    Task.Run(() => Handle(connection));
                }
                catch (Exception ex)
                {
                    if (!(ex is System.IO.IOException || ex is ObjectDisposedException || ex is UnauthorizedAccessException))
                        throw;
                    Release(server);
                    return;
                }
            }
        }

        private void Handle(NamedPipeServerStream server)
        {
            try
            {
                var input = Task.Run(() => BrowserProtocol.Read<BrowserRequest>(server));
                if (!input.Wait(3000))
                    return;
                var result = new TaskCompletionSource<BrowserReply>();
                ui.Post(_ =>
                {
                    if (result.Task.IsCompleted)
                        return;
                    try { result.TrySetResult(receive(input.Result)); }
                    catch (Exception) { result.TrySetResult(BrowserReply.Error(Ui.T("Could not add the link to the queue."))); }
                }, null);
                if (result.Task.Wait(10000))
                {
                    BrowserProtocol.Write(server, result.Task.Result);
                    server.WaitForPipeDrain();
                }
                else
                    result.TrySetCanceled();
            }
            catch (Exception)
            {
                // This client may have closed, timed out, or sent an invalid request.
            }
            finally { Release(server); }
        }

        private void Release(NamedPipeServerStream server)
        {
            lock (gate)
            {
                if (pipes.Remove(server))
                    server.Dispose();
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                foreach (NamedPipeServerStream pipe in pipes)
                    pipe.Dispose();
                pipes.Clear();
            }
        }
    }
}
