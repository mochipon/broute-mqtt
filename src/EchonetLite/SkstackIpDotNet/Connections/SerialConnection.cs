using System;
using System.IO.Ports;
using System.Threading.Tasks;

namespace SkstackIpDotNet.Connections
{
    /// <summary>
    /// シリアルポートによる接続
    /// </summary>
    internal sealed class SerialConnection : SKConnection
    {
        private readonly SerialPort _serialPort;

        public SerialConnection(string port, int baud, int data, Parity parity, StopBits stopbits, Action<SKConnection, string> lineReceived)
            : base(lineReceived)
        {
            _serialPort = new SerialPort(port, baud, parity, data, stopbits);
            _serialPort.DataReceived += DataReceived;
            try
            {
                _serialPort.Open();
            }
            catch
            {
                _serialPort.Dispose();
                throw;
            }
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> data, TimeSpan timeout) => _serialPort.BaseStream.WriteAsync(data);

        protected override void CloseCore() => _serialPort.Dispose();

        //SerialPort は DataReceived を排他制御して1件ずつ呼び出す
        private void DataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            byte[] buffer;
            int count;
            try
            {
                buffer = new byte[_serialPort.BytesToRead];
                count = _serialPort.Read(buffer, 0, buffer.Length);
            }
            catch (Exception) when (IsClosed)
            {
                //読み取りの途中で接続が閉じられた
                return;
            }
            OnReceived(buffer, count);
        }
    }
}
