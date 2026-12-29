using Microsoft.Extensions.Logging;
using SkstackIpDotNet.Commands;
using SkstackIpDotNet.Connections;
using SkstackIpDotNet.Events;
using System;
using System.IO.Ports;
using System.Threading;
using System.Threading.Tasks;

namespace SkstackIpDotNet
{
    /// <summary>
    /// SK コマンドのデバイスに共通する、接続の管理・受信行のイベント通知・コマンドの実行
    /// </summary>
    public abstract class SKDeviceBase : IDisposable
    {
        private readonly ILogger _logger;
        private readonly bool _isBP35C0;
        private readonly SemaphoreSlim _commandSemaphore = new(1, 1);
        private SKConnection _connection;
        private volatile bool _disposed;

        private protected SKDeviceBase(ILogger logger, bool isBP35C0)
        {
            _logger = logger;
            _isBP35C0 = isBP35C0;
        }

        /// <summary>
        /// 接続を開きます。すでに開いている接続は閉じます
        /// </summary>
        /// <param name="port">
        /// The name of the COM port, such as "COM1" or "COM33",
        /// or the URL of a TCP serial bridge, such as "socket://host:port" or "tcp://host:port".
        /// The other parameters are ignored for a URL.
        /// </param>
        /// <param name="baud">The baud rate that is passed to the underlying driver.</param>
        /// <param name="data">
        /// The number of data bits. This is checked that the driver supports the data bits
        /// provided. The special type 16X is not supported.
        /// </param>
        /// <param name="parity">The parity for the data stream.</param>
        /// <param name="stopbits">Number of stop bits.</param>
        public void Open(string port, int baud, int data, Parity parity, StopBits stopbits)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Close();
            _logger.LogInformation("Open");
            var connection = SKConnection.Open(port, baud, data, parity, stopbits, OnLineReceived, _logger);
            Interlocked.Exchange(ref _connection, connection)?.Dispose();
            if (_disposed)
            {
                //接続を開いている間に破棄された
                Close();
                throw new ObjectDisposedException(GetType().FullName);
            }
        }

        /// <summary>
        /// 接続を閉じます
        /// </summary>
        public void Close()
        {
            var connection = Interlocked.Exchange(ref _connection, null);
            if (connection is not null)
            {
                _logger.LogInformation("Close");
                connection.Dispose();
            }
        }

        /// <summary>
        /// デバイスを破棄します
        /// </summary>
        public void Dispose()
        {
            _logger.LogTrace("Dispose");
            _disposed = true;
            Close();
            GC.SuppressFinalize(this);
        }

        private void OnLineReceived(SKConnection connection, string data)
        {
            _logger.LogTrace("<<{data}", data);
            //1行をイベント処理へ
            OnSerialReceived?.Invoke(connection, data);
            if (data.StartsWith("EVENT"))
            {
                OnEVENTReceived?.Invoke(this, new EVENT(data, _isBP35C0));
            }
            else if (data.StartsWith("ERXTCP"))
            {
                OnERXTCPReceived?.Invoke(this, new ERXTCP(data));
            }
            else if (data.StartsWith("ERXUDP"))
            {
                OnERXUDPReceived?.Invoke(this, new ERXUDP(data, _isBP35C0));
            }
            else if (data.StartsWith("ETCP"))
            {
                OnETCPReceived?.Invoke(this, new ETCP(data));
            }
        }

        private event EventHandler<string> OnSerialReceived;
        /// <summary>
        /// EVENT
        /// </summary>
        public event EventHandler<EVENT> OnEVENTReceived;
        /// <summary>
        /// TCP でデータを受信すると通知されます。
        /// </summary>
        public event EventHandler<ERXTCP> OnERXTCPReceived;
        /// <summary>
        /// 自端末宛ての UDP（マルチキャスト含む）を受信すると通知されます。
        /// </summary>
        public event EventHandler<ERXUDP> OnERXUDPReceived;
        /// <summary>
        /// TCP の接続、切断処理が発生すると通知されます。
        /// </summary>
        public event EventHandler<ETCP> OnETCPReceived;

        private protected async Task<TResponse> ExecuteSKCommandAsync<TResponse>(AbstractSKCommand<TResponse> command) where TResponse : class
        {
            //ほかのコマンドとの排他制御
            await _commandSemaphore.WaitAsync();

            var connection = _connection;
            var taskCompletionSource = new TaskCompletionSource<TResponse>();
            command.TaskCompletionSource = taskCompletionSource;
            //開き直した別の接続で受信した行を、このコマンドの応答として扱わない
            void ReceiveHandler(object sender, string data)
            {
                if (sender == connection)
                {
                    command.ReceiveHandler(sender, data);
                }
            }
            OnSerialReceived += ReceiveHandler;
            try
            {
                if (connection is null)
                {
                    throw new InvalidOperationException("接続が開かれていません");
                }
                //コマンド書き込み
                var commandBytes = command.GetCommandWithArgument();
                _logger.LogTrace(">>{Command}", command.GetCommandLogString());
                await connection.WriteAsync(commandBytes, TimeSpan.FromMilliseconds(command.Timeout));

                //タイムアウト or コンプリート
                if (await Task.WhenAny(taskCompletionSource.Task, Task.Delay(command.Timeout)) == taskCompletionSource.Task)
                {
                    if (command.HasEchoback)
                    {
                        _logger.LogTrace("<<ECHO:{Command}", command.EchobackCommand);
                    }
                    return taskCompletionSource.Task.Result;
                }
                else
                {
                    if (command.HasEchoback)
                    {
                        _logger.LogTrace("<<ECHO:{Command}", command.EchobackCommand);
                    }
                    throw new TimeoutException("Timeout has expired");
                }
            }
            finally
            {
                OnSerialReceived -= ReceiveHandler;
                _commandSemaphore.Release();
            }
        }
    }
}
