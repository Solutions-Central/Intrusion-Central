using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using XpIntrusion.Core.Events;

namespace XpIntrusion.Core.Link
{
    /// <summary>A client's end of a search by date and time: asks the Event Server, which keeps the whole history, and waits for what it finds.</summary>
    public sealed class RemoteEventSearch : IEventSearch, IDisposable
    {
        private readonly IMessageChannel _channel;
        private readonly TimeSpan _timeout;
        private readonly ConcurrentDictionary<string, TaskCompletionSource<EventSearchResult>> _pending = new ConcurrentDictionary<string, TaskCompletionSource<EventSearchResult>>();

        public RemoteEventSearch(IMessageChannel channel, TimeSpan? timeout = null)
        {
            _channel = channel ?? throw new ArgumentNullException(nameof(channel));
            _timeout = timeout ?? TimeSpan.FromSeconds(30);
            _channel.Received += OnReceived;
        }

        public async Task<EventSearchResult> SearchAsync(EventQuery query, CancellationToken cancellationToken)
        {
            if (query is null) throw new ArgumentNullException(nameof(query));

            string requestId = Guid.NewGuid().ToString("N");
            var waiter = new TaskCompletionSource<EventSearchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[requestId] = waiter;
            try
            {
                try
                {
                    _channel.Send(LinkIds.EventSearchRequest, LinkJson.WriteEventSearchRequest(requestId, query));
                }
                catch (LinkRefusedException ex)
                {
                    throw new InvalidOperationException("XProtect is refusing this client. Sign out of XProtect and sign in again.", ex);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("The search could not be sent to the Event Server. " + ex.Message, ex);
                }

                Task finished = await Task.WhenAny(waiter.Task, Task.Delay(_timeout, cancellationToken)).ConfigureAwait(false);
                if (finished == waiter.Task) return await waiter.Task.ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                throw new InvalidOperationException("The Event Server did not answer.");
            }
            finally
            {
                _pending.TryRemove(requestId, out _);
            }
        }

        public void Dispose() => _channel.Received -= OnReceived;

        private void OnReceived(object? sender, LinkMessage message)
        {
            if (message.Id != LinkIds.EventSearchReply) return;
            try
            {
                EventSearchResult? found = LinkJson.ReadEventSearchReply(message.Text, out string requestId, out string problem);
                if (!_pending.TryGetValue(requestId, out TaskCompletionSource<EventSearchResult>? waiter)) return;
                if (found != null) waiter.TrySetResult(found);
                else waiter.TrySetException(new InvalidOperationException(problem));
            }
            catch (Exception)
            {
                // Text that is not an answer this version understands answers nothing. The search times out.
            }
        }
    }
}
