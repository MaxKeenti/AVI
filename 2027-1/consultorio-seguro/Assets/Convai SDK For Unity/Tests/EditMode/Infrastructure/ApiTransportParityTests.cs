using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Convai.Api.Transport;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     Drives the HttpClient and UnityWebRequest transports against one loopback listener, so the
    ///     WebGL transport is held to the same status and download contract as the native one.
    /// </summary>
    public sealed class ApiTransportParityTests
    {
        private static readonly byte[] FileBytes = { 0x89, 0x50, 0x4E, 0x47, 0x00, 0xFF };

        [Test]
        public Task SendAsync_ReturnsNonSuccessResponseInsteadOfThrowing_HttpClient() =>
            SendAsync_ReturnsNonSuccessResponseInsteadOfThrowing(false);

        [UnityTest]
        public IEnumerator SendAsync_ReturnsNonSuccessResponseInsteadOfThrowing_UnityWebRequest() =>
            OnEditorLoop(() => SendAsync_ReturnsNonSuccessResponseInsteadOfThrowing(true));

        [Test]
        public Task DownloadBytesAsync_ReturnsBodyWithoutCredentials_HttpClient() =>
            DownloadBytesAsync_ReturnsBodyWithoutCredentials(false);

        [UnityTest]
        public IEnumerator DownloadBytesAsync_ReturnsBodyWithoutCredentials_UnityWebRequest() =>
            OnEditorLoop(() => DownloadBytesAsync_ReturnsBodyWithoutCredentials(true));

        [Test]
        public Task DownloadBytesAsync_NonSuccessThrowsApiExceptionWithStatus_HttpClient() =>
            DownloadBytesAsync_NonSuccessThrowsApiExceptionWithStatus(false);

        [UnityTest]
        public IEnumerator DownloadBytesAsync_NonSuccessThrowsApiExceptionWithStatus_UnityWebRequest() =>
            OnEditorLoop(() => DownloadBytesAsync_NonSuccessThrowsApiExceptionWithStatus(true));

        /// <summary>
        ///     UnityWebRequest must be polled and read on the main thread, which an async test blocks while
        ///     it waits. A coroutine test yields editor ticks instead, so the transport's continuations
        ///     resume on the main thread, as they do in a WebGL player.
        /// </summary>
        private static IEnumerator OnEditorLoop(Func<Task> body)
        {
            Task task = body();
            while (!task.IsCompleted) yield return null;
            task.GetAwaiter().GetResult();
        }

        private static async Task SendAsync_ReturnsNonSuccessResponseInsteadOfThrowing(bool unityWebRequest)
        {
            using var server = new LoopbackServer();
            using IConvaiApiTransport transport = Create(unityWebRequest);

            Task<ConvaiApiResponse> sending = transport.SendAsync(
                new ConvaiApiRequest(server.Uri("missing"), ConvaiApiHttpMethod.Get));
            await AsyncTestDeadline.WithinAsync(sending, "The transport never completed the request.");
            ConvaiApiResponse response = await sending;

            Assert.That(response.StatusCode, Is.EqualTo(404));
            Assert.That(response.IsSuccess, Is.False);
            Assert.That(response.BodyText, Is.EqualTo("{\"detail\":\"Character not found\"}"));
            Assert.That(response.Header("x-request-id"), Is.EqualTo("trace-404"));
            Assert.That(ConvaiApiException.FromResponse(response).Category,
                Is.EqualTo(ConvaiApiErrorCategory.NotFound));
        }

        private static async Task DownloadBytesAsync_ReturnsBodyWithoutCredentials(bool unityWebRequest)
        {
            using var server = new LoopbackServer();
            using IConvaiApiTransport transport = Create(unityWebRequest);

            Task<byte[]> downloading = transport.DownloadBytesAsync(server.Uri("file"));
            await AsyncTestDeadline.WithinAsync(downloading, "The transport never completed the download.");

            Assert.That(await downloading, Is.EqualTo(FileBytes));
            Assert.That(server.CredentialHeaders, Is.Empty);
        }

        private static async Task DownloadBytesAsync_NonSuccessThrowsApiExceptionWithStatus(bool unityWebRequest)
        {
            using var server = new LoopbackServer();
            using IConvaiApiTransport transport = Create(unityWebRequest);

            Task<byte[]> downloading = transport.DownloadBytesAsync(server.Uri("missing"));
            ConvaiApiException error = await AsyncTestDeadline.ThrowsWithinAsync<ConvaiApiException>(
                downloading, "A failed download must surface as ConvaiApiException.");

            Assert.That(error.StatusCode, Is.EqualTo(404));
            Assert.That(error.Category, Is.EqualTo(ConvaiApiErrorCategory.NotFound));
            Assert.That(error.RequestUri, Is.EqualTo(server.Uri("missing")));
        }

        private static IConvaiApiTransport Create(bool unityWebRequest) => unityWebRequest
            ? new UnityWebRequestApiTransport(TimeSpan.FromSeconds(5))
            : new HttpClientApiTransport(TimeSpan.FromSeconds(5));

        private sealed class LoopbackServer : IDisposable
        {
            private readonly HttpListener _listener = new();
            private readonly string _baseUrl;
            private volatile bool _stopping;

            public ConcurrentQueue<string> CredentialHeaders { get; } = new();

            public LoopbackServer()
            {
                var reservation = new TcpListener(IPAddress.Loopback, 0);
                reservation.Start();
                int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
                reservation.Stop();
                _baseUrl = "http://127.0.0.1:" + port + "/";
                _listener.Prefixes.Add(_baseUrl);
                _listener.Start();
                _ = Task.Run(ServeAsync);
            }

            public Uri Uri(string path) => new(_baseUrl + path);

            private async Task ServeAsync()
            {
                try
                {
                    while (!_stopping)
                    {
                        HttpListenerContext context = await _listener.GetContextAsync().ConfigureAwait(false);
                        foreach (string name in new[] { "CONVAI-API-KEY", "X-API-KEY", "Authorization" })
                        {
                            string value = context.Request.Headers[name];
                            if (value != null) CredentialHeaders.Enqueue(name);
                        }

                        byte[] body;
                        if (context.Request.Url.AbsolutePath == "/file")
                        {
                            context.Response.ContentType = "application/octet-stream";
                            body = FileBytes;
                        }
                        else
                        {
                            context.Response.StatusCode = 404;
                            context.Response.ContentType = "application/json";
                            context.Response.Headers["x-request-id"] = "trace-404";
                            body = Encoding.UTF8.GetBytes("{\"detail\":\"Character not found\"}");
                        }

                        context.Response.ContentLength64 = body.Length;
                        await context.Response.OutputStream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
                        context.Response.Close();
                    }
                }
                catch (HttpListenerException) when (_stopping) { }
                catch (ObjectDisposedException) when (_stopping) { }
            }

            public void Dispose()
            {
                _stopping = true;
                _listener.Close();
            }
        }
    }
}
