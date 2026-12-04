// A WebSocket's frames on ASP.NET Core's WebSocket (HttpContext.WebSockets.AcceptWebSocketAsync) where IIS's WebSocket module
// had them (WebSocketPipe on IIS's unmanaged context): AspNetWebSocket, the application's WebSocket, is .NET Framework's over it
// (its states, its close handshake), as it was over IIS's.

#if NETCOREAPP

namespace System.Web.WebSockets {
    using System;
    using System.Net.WebSockets;
    using System.Threading;
    using System.Threading.Tasks;

    internal sealed class CoreWebSocketPipe : IWebSocketPipe {

        private readonly WebSocket _webSocket;

        public CoreWebSocketPipe(WebSocket webSocket) {
            _webSocket = webSocket;
        }

        public void CloseTcpConnection() {
            _webSocket.Abort();
        }

        public Task<WebSocketReceiveResult> ReadFragmentAsync(ArraySegment<byte> buffer) {
            return _webSocket.ReceiveAsync(buffer, CancellationToken.None);
        }

        public Task WriteCloseFragmentAsync(WebSocketCloseStatus closeStatus, string statusDescription) {
            return _webSocket.CloseOutputAsync(closeStatus, statusDescription, CancellationToken.None);
        }

        public Task WriteFragmentAsync(ArraySegment<byte> buffer, bool isUtf8Encoded, bool isFinalFragment) {
            return _webSocket.SendAsync(buffer, isUtf8Encoded ? WebSocketMessageType.Text : WebSocketMessageType.Binary, isFinalFragment, CancellationToken.None);
        }
    }
}

#endif
