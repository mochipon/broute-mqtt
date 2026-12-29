using Microsoft.Extensions.Logging;
using System;
using System.IO.Ports;
using System.Text;
using System.Threading.Tasks;

namespace SkstackIpDotNet.Connections
{
    /// <summary>
    /// SK コマンドのデバイスへの1本の接続。受信したデータをCRLFで分割し、1行ずつ通知します
    /// </summary>
    /// <param name="lineReceived">受信した1行の処理。受信した接続と行を渡します</param>
    internal abstract class SKConnection(Action<SKConnection, string> lineReceived) : IDisposable
    {
        /// <summary>受信途中(前回CRLFで終わっていない行)のバッファ</summary>
        private string _receiveBuffer = string.Empty;

        private volatile bool _closed;

        /// <summary>こちらから接続を閉じたか</summary>
        protected bool IsClosed => _closed;

        /// <summary>
        /// 接続を開きます。socket:// または tcp:// で始まる場合はTCP、それ以外はシリアルポートとして扱います
        /// </summary>
        public static SKConnection Open(string port, int baud, int data, Parity parity, StopBits stopbits, Action<SKConnection, string> lineReceived, ILogger logger)
        {
            return TcpConnection.IsTcpUrl(port)
                ? new TcpConnection(TcpConnection.ParseUrl(port), lineReceived, logger)
                : new SerialConnection(port, baud, data, parity, stopbits, lineReceived);
        }

        /// <summary>
        /// データを書き込みます
        /// </summary>
        /// <param name="data">書き込むデータ</param>
        /// <param name="timeout">書き込みの期限。TCP接続だけに適用し、過ぎると接続を閉じて <see cref="TimeoutException"/> とします</param>
        public abstract ValueTask WriteAsync(ReadOnlyMemory<byte> data, TimeSpan timeout);

        public void Dispose()
        {
            _closed = true;
            CloseCore();
        }

        protected abstract void CloseCore();

        /// <summary>
        /// 受信したデータを行に分割して通知します。派生クラスは、この処理を並行して呼び出しません
        /// </summary>
        protected void OnReceived(byte[] buffer, int count)
        {
            var lines = (_receiveBuffer + Encoding.ASCII.GetString(buffer, 0, count)).Split("\r\n");
            //最終行のみ次の受信までデータを引き継ぐ(CRLFで終わっている場合は空文字)
            _receiveBuffer = lines[^1];
            foreach (var line in lines[..^1])
            {
                if (_closed)
                {
                    return;
                }
                lineReceived(this, line);
            }
        }
    }
}
