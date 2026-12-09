using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Convai.Api.Transport;

namespace Convai.Tests.EditMode.Fixtures
{
    internal sealed class RecordingApiTransport : IConvaiApiTransport
    {
        public RecordingApiTransport(string responseBody = "{}") => ResponseBody = responseBody;

        public readonly List<ConvaiApiRequest> Requests = new();
        public ConvaiApiRequest LastRequest { get { lock (Requests) return Requests.Count == 0 ? null : Requests[Requests.Count - 1]; } }
        public string ResponseBody;
        public int StatusCode = 200;
        public int DisposeCount;
        public CancellationToken LastCancellationToken;
        public Dictionary<string, string> ResponseHeaders = new();
        public Func<ConvaiApiRequest, CancellationToken, Task<ConvaiApiResponse>> Handler;
        /// <summary>Answers synchronously; an exception it throws faults the send.</summary>
        public Func<ConvaiApiRequest, ConvaiApiResponse> Respond;
        public ConvaiApiTransportCapabilities Capabilities => new(false);
        public int RequestCount { get { lock (Requests) return Requests.Count; } }

        public static ConvaiApiResponse Reply(ConvaiApiRequest request, string body, int statusCode = 200,
            IReadOnlyDictionary<string, string> headers = null) =>
            new(request.Uri, statusCode, ConvaiApiRequest.Utf8(body), "application/json", headers);

        public static string BodyText(ConvaiApiRequest request) =>
            request.Body == null ? null : Encoding.UTF8.GetString(request.Body);

        public Task<ConvaiApiResponse> SendAsync(ConvaiApiRequest request, CancellationToken cancellationToken = default)
        {
            lock (Requests) Requests.Add(request);
            LastCancellationToken = cancellationToken;
            if (Respond != null)
            {
                try
                {
                    return Task.FromResult(Respond(request));
                }
                catch (Exception exception)
                {
                    return Task.FromException<ConvaiApiResponse>(exception);
                }
            }
            return Handler?.Invoke(request, cancellationToken) ?? Task.FromResult(new ConvaiApiResponse(
                request.Uri, StatusCode, ConvaiApiRequest.Utf8(ResponseBody), "application/json", ResponseHeaders));
        }

        public Task SendSseAsync(ConvaiApiRequest request, Action<ConvaiApiSseEvent> onEvent,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async Task<byte[]> DownloadBytesAsync(Uri uri, CancellationToken cancellationToken = default)
        {
            ConvaiApiResponse response = await SendAsync(
                new ConvaiApiRequest(uri, ConvaiApiHttpMethod.Get, accept: "*/*"), cancellationToken);
            if (!response.IsSuccess) throw ConvaiApiException.FromResponse(response);
            return response.Body;
        }

        public void Dispose() => DisposeCount++;
    }
}
