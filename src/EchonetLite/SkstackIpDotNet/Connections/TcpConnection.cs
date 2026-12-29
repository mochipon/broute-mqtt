using Microsoft.Extensions.Logging;
using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace SkstackIpDotNet.Connections
{
    /// <summary>
    /// シリアルポートをTCPで公開するブリッジ(ser2net 等)への接続
    /// </summary>
    internal sealed class TcpConnection : SKConnection
    {
        private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

        private readonly DnsEndPoint _endPoint;
        private readonly ILogger _logger;
        private readonly TcpClient _client;
        private readonly NetworkStream _stream;

        public TcpConnection(DnsEndPoint endPoint, Action<SKConnection, string> lineReceived, ILogger logger)
            : base((connection, line) =>
            {
                //1行の処理の失敗で受信ループを止めない
                try
                {
                    lineReceived(connection, line);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "受信した行の処理で例外");
                }
            })
        {
            _endPoint = endPoint;
            _logger = logger;
            _client = Connect(endPoint);
            _stream = _client.GetStream();
            _ = Task.Run(ReceiveAsync);
        }

        public static bool IsTcpUrl(string port)
        {
            return port is not null
                && (port.StartsWith("socket://", StringComparison.OrdinalIgnoreCase)
                    || port.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase));
        }

        public static DnsEndPoint ParseUrl(string port)
        {
            if (!Uri.TryCreate(port, UriKind.Absolute, out var uri)
                || uri.DnsSafeHost.Length == 0
                || uri.Port is < 1 or > 65535
                || uri.UserInfo.Length > 0
                || uri.AbsolutePath is not ("" or "/")
                || uri.Query.Length > 0
                || uri.Fragment.Length > 0)
            {
                throw new ArgumentException($"TCP接続先は socket://host:port または tcp://host:port の形式で指定してください: {port}", nameof(port));
            }
            return new DnsEndPoint(uri.DnsSafeHost, uri.Port);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> data, TimeSpan timeout)
        {
            using var cancellation = new CancellationTokenSource(timeout);
            try
            {
                await _stream.WriteAsync(data, cancellation.Token).AsTask().WaitAsync(cancellation.Token);
            }
            catch (OperationCanceledException ex)
            {
                //コマンドの途中まで送信した可能性があるため、この接続は使い続けない
                _client.Dispose();
                throw new TimeoutException($"{_endPoint.Host}:{_endPoint.Port} への書き込みが {timeout.TotalSeconds} 秒以内に完了しませんでした", ex);
            }
        }

        protected override void CloseCore() => _client.Dispose();

        private static TcpClient Connect(DnsEndPoint endPoint)
        {
            using var timeout = new CancellationTokenSource(ConnectTimeout);
            var client = new TcpClient();
            try
            {
                //実行中の名前解決はトークンでは中断されないため、待機側も WaitAsync で打ち切る
                client.ConnectAsync(endPoint.Host, endPoint.Port, timeout.Token).AsTask()
                    .WaitAsync(timeout.Token).GetAwaiter().GetResult();
                client.NoDelay = true;
                return client;
            }
            catch (OperationCanceledException ex)
            {
                client.Dispose();
                throw new TimeoutException($"{endPoint.Host}:{endPoint.Port} へのTCP接続が {ConnectTimeout.TotalSeconds} 秒以内に完了しませんでした", ex);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        private async Task ReceiveAsync()
        {
            var buffer = new byte[4096];
            Exception error = null;
            try
            {
                int count;
                while ((count = await _stream.ReadAsync(buffer)) > 0)
                {
                    OnReceived(buffer, count);
                }
            }
            catch (Exception ex)
            {
                error = ex;
            }
            if (!IsClosed)
            {
                _logger.LogError(error, "{Host}:{Port} とのTCP接続が切断されました", _endPoint.Host, _endPoint.Port);
            }
            _client.Dispose();
        }
    }
}
